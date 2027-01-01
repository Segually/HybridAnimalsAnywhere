//! Runs the real relay between fake browsers and fake game servers.

use std::{net::SocketAddr, sync::Arc, time::Duration};

use futures_util::{SinkExt, StreamExt};
use ha_relay::{config::Config, session};
use serde_json::{Value, json};
use tokio::{
    io::{AsyncReadExt, AsyncWriteExt},
    net::{TcpListener, TcpStream},
    time::{sleep, timeout},
};
use tokio_tungstenite::{
    WebSocketStream, client_async,
    tungstenite::{Message, client::IntoClientRequest},
};

const ORIGIN: &str = "http://localhost:8001";
type Browser = WebSocketStream<TcpStream>;

async fn listen() -> (TcpListener, SocketAddr) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = listener.local_addr().unwrap();
    (listener, address)
}

async fn start(friend: SocketAddr, change: impl FnOnce(&mut Config)) -> SocketAddr {
    let mut config = Config {
        friend_server: friend.to_string(),
        allow_private_addresses: true,
        ..Config::default()
    };
    change(&mut config);
    let (listener, address) = listen().await;
    tokio::spawn(async { session::serve(listener, Arc::new(config)).await.unwrap() });
    address
}

async fn open(relay: SocketAddr, origin: &str, real_ip: &str) -> Option<Browser> {
    let mut request = format!("ws://{relay}/relay").into_client_request().unwrap();
    request
        .headers_mut()
        .insert("origin", origin.parse().unwrap());
    request
        .headers_mut()
        .insert("x-real-ip", real_ip.parse().unwrap());
    let stream = TcpStream::connect(relay).await.unwrap();
    client_async(request, stream).await.ok().map(|(ws, _)| ws)
}

async fn hello(relay: SocketAddr, hello: Value) -> (Browser, Value) {
    let mut ws = open(relay, ORIGIN, "1.2.3.4").await.unwrap();
    ws.send(Message::text(hello.to_string())).await.unwrap();
    let Message::Text(reply) = ws.next().await.unwrap().unwrap() else {
        panic!()
    };
    (ws, serde_json::from_str(&reply).unwrap())
}

async fn friend(relay: SocketAddr) -> (Browser, String) {
    let (ws, reply) = hello(relay, json!({ "v": 1, "role": "friend" })).await;
    assert_eq!(reply["type"], "ready");
    (ws, reply["session"].as_str().unwrap().into())
}

async fn game(relay: SocketAddr, role: &str, to: SocketAddr, session: &str) -> (Browser, Value) {
    let ip = to.ip().to_string();
    let request = json!({ "v": 1, "role": role, "ip": ip, "port": to.port(), "session": session });
    hello(relay, request).await
}

fn join_info(to: SocketAddr) -> Vec<u8> {
    let mut m = vec![37];
    for s in ["World", "code", &to.ip().to_string(), "ipv4"] {
        let bytes: Vec<u8> = s.encode_utf16().flat_map(u16::to_le_bytes).collect();
        m.extend((bytes.len() as i16).to_le_bytes());
        m.extend(bytes);
    }
    m.extend(to.port().to_le_bytes());
    m.push(0);
    let mut frame = ((m.len() + 9) as i16).to_le_bytes().to_vec();
    frame.extend([1, 1, 3]);
    frame.extend((m.len() as i32).to_le_bytes());
    frame.extend(m);
    frame
}

/// One message that fits in one frame.
fn message(m: &[u8]) -> Vec<u8> {
    let mut frame = ((m.len() + 9) as i16).to_le_bytes().to_vec();
    frame.extend([1, 1, 3]);
    frame.extend((m.len() as i32).to_le_bytes());
    frame.extend(m);
    frame
}

fn with_strings(command: u8, strings: &[&str]) -> Vec<u8> {
    let mut m = vec![command];
    for s in strings {
        let bytes: Vec<u8> = s.encode_utf16().flat_map(u16::to_le_bytes).collect();
        m.extend((bytes.len() as i16).to_le_bytes());
        m.extend(bytes);
    }
    message(&m)
}

/// A friend server that sends every player the same bytes and then stays connected.
fn friend_server(listener: TcpListener, data: Vec<u8>) {
    tokio::spawn(async move {
        loop {
            let (mut stream, _) = listener.accept().await.unwrap();
            let data = data.clone();
            tokio::spawn(async move {
                stream.write_all(&data).await.unwrap();
                let _ = stream.read_to_end(&mut Vec::new()).await;
            });
        }
    });
}

async fn receive(ws: &mut Browser, wanted: usize, report: bool) -> Vec<u8> {
    let mut all = Vec::new();
    while all.len() < wanted {
        match ws
            .next()
            .await
            .expect("closed early")
            .expect("failed early")
        {
            Message::Binary(data) => {
                all.extend_from_slice(&data);
                if report {
                    ws.send(Message::text(data.len().to_string()))
                        .await
                        .unwrap();
                }
            }
            Message::Close(_) => panic!("closed early"),
            _ => {}
        }
    }
    all
}

fn pattern(length: usize) -> Vec<u8> {
    (0..length).map(|i| (i * 31 + i / 251) as u8).collect()
}

#[tokio::test]
async fn large_chunks_arrive_unchanged_both_ways() {
    let (friend_listener, friend_address) = listen().await;
    let (game_listener, game_address) = listen().await;
    friend_server(friend_listener, join_info(game_address));
    let relay = start(friend_address, |_| {}).await;

    let (mut f, session) = friend(relay).await;
    let expected = join_info(game_address);
    assert_eq!(receive(&mut f, expected.len(), true).await, expected);

    let (mut g, reply) = game(relay, "game", game_address, &session).await;
    assert_eq!(reply["type"], "ready");
    let (mut server, _) = game_listener.accept().await.unwrap();

    let chunk = pattern(5 * 1024 * 1024);
    let sent = chunk.clone();
    let server = tokio::spawn(async move {
        server.write_all(&sent).await.unwrap();
        let mut back = vec![0; sent.len()];
        server.read_exact(&mut back).await.unwrap();
        // Losing the friend server must not end the game.
        assert_eq!(server.read_u8().await.unwrap(), 9);
        server.write_all(b"last words").await.unwrap();
        back
    });
    assert!(receive(&mut g, chunk.len(), true).await == chunk);
    for part in chunk.chunks(8192) {
        g.send(Message::binary(part.to_vec())).await.unwrap();
    }
    f.close(None).await.unwrap();
    while let Some(Ok(_)) = f.next().await {}
    sleep(Duration::from_millis(100)).await;
    g.send(Message::binary(vec![9])).await.unwrap();
    assert!(server.await.unwrap() == chunk);

    // Data sent right before the server closes still arrives, followed by a clean close.
    assert_eq!(receive(&mut g, 10, false).await, b"last words");
    assert!(matches!(g.next().await, Some(Ok(Message::Close(_)))));

    // The session ended with the friend connection.
    let (_, reply) = game(relay, "game", game_address, &session).await;
    assert_eq!(reply["code"], "not_allowed");
}

#[tokio::test]
async fn slow_browser_is_paused_and_stays_connected() {
    let (friend_listener, friend_address) = listen().await;
    let relay = start(friend_address, |_| {}).await;
    let (mut ws, _) = friend(relay).await;
    let (mut server, _) = friend_listener.accept().await.unwrap();
    let data = pattern(20 * 1024 * 1024);
    let sent = data.clone();
    tokio::spawn(async move {
        server.write_all(&sent).await.unwrap();
        sleep(Duration::from_secs(60)).await;
    });

    // Read everything that arrives without ever reporting progress.
    let mut got = Vec::new();
    while let Ok(message) = timeout(Duration::from_millis(700), ws.next()).await {
        if let Message::Binary(part) = message.unwrap().unwrap() {
            got.extend_from_slice(&part);
        }
    }
    assert!(
        (512 * 1024..=528 * 1024).contains(&got.len()),
        "{}",
        got.len()
    );

    // The rest follows once progress is reported.
    ws.send(Message::text(got.len().to_string())).await.unwrap();
    let rest = receive(&mut ws, data.len() - got.len(), true).await;
    got.extend(rest);
    assert!(got == data);
}

#[tokio::test]
async fn only_announced_addresses_are_allowed() {
    let (friend_listener, friend_address) = listen().await;
    let (_game_listener, game_address) = listen().await;
    let (_other_listener, other_address) = listen().await;
    let info = join_info(game_address);
    tokio::spawn(async move {
        // Only the first player is told about the game server.
        let (mut first, _) = friend_listener.accept().await.unwrap();
        first.write_all(&info).await.unwrap();
        let _second = friend_listener.accept().await.unwrap();
        sleep(Duration::from_secs(60)).await;
    });
    let relay = start(friend_address, |c| {
        c.grant_lifetime = Duration::from_secs(1)
    })
    .await;
    let (mut first, first_session) = friend(relay).await;
    receive(&mut first, join_info(game_address).len(), true).await;
    let (_second, second_session) = friend(relay).await;

    for (role, to, session, allowed) in [
        ("game", game_address, first_session.as_str(), true),
        ("game", other_address, &first_session, false),
        ("ping", game_address, &first_session, false),
        ("game", game_address, &second_session, false),
        ("game", game_address, "", false),
        ("other", game_address, &first_session, false),
    ] {
        let (_, reply) = game(relay, role, to, session).await;
        assert_eq!(reply["type"] == "ready", allowed, "{role} {to} {reply}");
    }
    sleep(Duration::from_millis(1100)).await;
    let (_, reply) = game(relay, "game", game_address, &first_session).await;
    assert_eq!(reply["code"], "not_allowed");
}

#[tokio::test]
async fn announced_private_addresses_are_still_refused() {
    let (friend_listener, friend_address) = listen().await;
    let (_game_listener, game_address) = listen().await;
    friend_server(friend_listener, join_info(game_address));
    let relay = start(friend_address, |c| c.allow_private_addresses = false).await;
    let (mut f, session) = friend(relay).await;
    receive(&mut f, join_info(game_address).len(), true).await;
    let (_, reply) = game(relay, "game", game_address, &session).await;
    assert_eq!(reply["code"], "connect_failed");
}

#[tokio::test]
async fn damaged_friend_data_is_forwarded() {
    let (friend_listener, friend_address) = listen().await;
    let mut data = vec![0xff; 100];
    data.extend(pattern(700 * 1024));
    friend_server(friend_listener, data.clone());
    let relay = start(friend_address, |_| {}).await;
    let (mut ws, _) = friend(relay).await;
    assert!(receive(&mut ws, data.len(), true).await == data);
}

#[tokio::test]
async fn limits_and_origins_are_enforced() {
    let (friend_listener, friend_address) = listen().await;
    friend_server(friend_listener, vec![]);
    let relay = start(friend_address, |c| {
        c.max_connections_per_ip = 2;
        c.handshake_timeout = Duration::from_millis(500);
    })
    .await;
    assert!(
        open(relay, "https://example.com", "1.1.1.1")
            .await
            .is_none()
    );

    let a = open(relay, ORIGIN, "1.1.1.1").await.unwrap();
    let mut b = open(relay, ORIGIN, "1.1.1.1").await.unwrap();
    assert!(open(relay, ORIGIN, "1.1.1.1").await.is_none());
    assert!(open(relay, ORIGIN, "2.2.2.2").await.is_some());
    // Connections that never say hello are closed, which frees their places.
    drop(a);
    while let Some(Ok(_)) = b.next().await {}
    sleep(Duration::from_millis(700)).await;
    assert!(open(relay, ORIGIN, "1.1.1.1").await.is_some());

    let (_, reply) = hello(relay, json!({ "v": 2, "role": "friend" })).await;
    assert_eq!(reply["code"], "bad_version");
}

#[tokio::test]
async fn dead_browser_is_dropped() {
    let (friend_listener, friend_address) = listen().await;
    let relay = start(friend_address, |c| {
        c.dead_after = Duration::from_millis(600)
    })
    .await;
    let (ws, _) = friend(relay).await;
    let (mut server, _) = friend_listener.accept().await.unwrap();
    // `ws` is never polled, so it never answers pings.
    let ended = timeout(Duration::from_secs(5), server.read(&mut [0; 1])).await;
    assert!(matches!(ended, Ok(Ok(0) | Err(_))));
    drop(ws);
}

/// `cargo test --release -- --ignored --nocapture load`
#[tokio::test(flavor = "multi_thread")]
#[ignore = "takes a while"]
async fn load() {
    const PLAYERS: usize = 500;
    let (listener, address) = listen().await;
    tokio::spawn(async move {
        loop {
            let (mut stream, _) = listener.accept().await.unwrap();
            tokio::spawn(async move {
                // 20 KB/s of small packets, and a 1 MB chunk now and then.
                for tick in 0.. {
                    let size = if tick % 200 == 100 { 1024 * 1024 } else { 2048 };
                    if stream.write_all(&vec![7; size]).await.is_err() {
                        return;
                    }
                    sleep(Duration::from_millis(100)).await;
                }
            });
        }
    });
    let (probe, relay) = listen().await;
    drop(probe);
    let mut process = std::process::Command::new(env!("CARGO_BIN_EXE_ha-relay"))
        .env("HA_RELAY_LISTEN", relay.to_string())
        .env("HA_RELAY_FRIEND_SERVER", address.to_string())
        .env("HA_RELAY_MAX_CONNECTIONS_PER_IP", "1000")
        .spawn()
        .unwrap();
    sleep(Duration::from_millis(300)).await;
    let mut players = Vec::new();
    for _ in 0..PLAYERS {
        let (mut ws, _) = friend(relay).await;
        players.push(tokio::spawn(async move {
            let mut total = 0;
            while let Some(Ok(message)) = ws.next().await {
                if let Message::Binary(data) = message {
                    total += data.len();
                    if ws
                        .send(Message::text(data.len().to_string()))
                        .await
                        .is_err()
                    {
                        break;
                    }
                }
            }
            total
        }));
    }
    let cpu = |pid| {
        let stat = std::fs::read_to_string(format!("/proc/{pid}/stat")).unwrap();
        let f: Vec<&str> = stat
            .rsplit(')')
            .next()
            .unwrap()
            .split_whitespace()
            .collect();
        f[11].parse::<f64>().unwrap() + f[12].parse::<f64>().unwrap()
    };
    let before = cpu(process.id());
    sleep(Duration::from_secs(20)).await;
    let used = (cpu(process.id()) - before) / 100.0 / 20.0 * 100.0;
    let status = std::fs::read_to_string(format!("/proc/{}/status", process.id())).unwrap();
    let connected = players.iter().filter(|p| !p.is_finished()).count();
    process.kill().unwrap();
    process.wait().unwrap();
    let mut total = 0;
    for player in players {
        total += player.await.unwrap();
    }
    println!(
        "{connected}/{PLAYERS} connected, {used:.0}% of one core, {} MB received",
        total >> 20
    );
    println!(
        "{}",
        status
            .lines()
            .filter(|l| l.starts_with("VmHWM") || l.starts_with("VmRSS"))
            .collect::<Vec<_>>()
            .join("\n")
    );
    assert_eq!(connected, PLAYERS);
}

#[tokio::test]
async fn packed_items_become_files_and_come_back() {
    let entry = |key: &str, value: i32| {
        let mut out = (key.len() as i16 * 2).to_le_bytes().to_vec();
        out.extend(key.bytes().flat_map(|b| [b, 0]));
        out.extend(value.to_le_bytes());
        out
    };
    let mut message = vec![13, 7];
    message.extend(entry("n_mesh_tris", 3000));
    for i in 0..3000 {
        message.extend(entry(&format!("mesh_tri{i}"), i % 500 + 1));
    }
    message.extend([1, 2, 3]);
    let frames = |message: &[u8]| {
        let (mut out, count) = (Vec::new(), message.len().div_ceil(8000));
        for (i, data) in message.chunks(8000).enumerate() {
            out.extend((data.len() as i16 + 9).to_le_bytes());
            let status = match (i == 0, i + 1 == count) {
                (true, true) => 3,
                (true, false) => 2,
                (false, false) => 1,
                (false, true) => 0,
            };
            out.extend([1, 1, status]);
            out.extend((data.len() as i32).to_le_bytes());
            out.extend(data);
        }
        out
    };
    let original = frames(&message);

    let directory = std::env::temp_dir().join(format!("ha-relay-parts-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&directory);
    let (friend_listener, friend_address) = listen().await;
    let (game_listener, game_address) = listen().await;
    friend_server(friend_listener, join_info(game_address));
    let relay = start(friend_address, |c| {
        c.parts_directory = Some(directory.clone())
    })
    .await;
    let (mut f, session) = friend(relay).await;
    receive(&mut f, join_info(game_address).len(), true).await;

    // A browser that doesn't ask for parts gets the original bytes.
    let (mut g, reply) = game(relay, "game", game_address, &session).await;
    assert!(reply["parts"].is_null());
    let (mut server, _) = game_listener.accept().await.unwrap();
    server.write_all(&original).await.unwrap();
    assert!(receive(&mut g, original.len(), true).await == original);

    let request = json!({ "v": 1, "role": "game", "ip": game_address.ip().to_string(),
        "port": game_address.port(), "session": session, "parts": true });
    let (mut g, reply) = hello(relay, request).await;
    assert_eq!(reply["parts"], "/parts/");
    let (mut server, _) = game_listener.accept().await.unwrap();
    server.write_all(&original).await.unwrap();

    let (mut names, mut small) = (Vec::new(), Vec::new());
    while !small.ends_with(&[1, 2, 3]) {
        match g.next().await.unwrap().unwrap() {
            Message::Text(notice) => names.push(notice.strip_prefix("part:").unwrap().to_string()),
            Message::Binary(data) => small.extend_from_slice(&data),
            _ => {}
        }
    }
    assert_eq!(names.len(), 1);
    let name = &names[0];
    assert!(small.len() < 300, "{}", small.len());

    let stored = std::fs::read(directory.join(name)).unwrap();
    g.send(Message::text(format!("get:{name}"))).await.unwrap();
    let mut answer = Vec::new();
    while answer.len() < 2 {
        match g.next().await.unwrap().unwrap() {
            Message::Ping(_) => {}
            message => answer.push(message),
        }
    }
    assert_eq!(
        answer,
        [
            Message::text(format!("data:{name}")),
            Message::binary(stored)
        ]
    );

    // Send the small version back: the game server gets the full item.
    g.send(Message::binary(small)).await.unwrap();
    let (mut got, mut data) = (Vec::new(), vec![0; 65536]);
    while !got.ends_with(&[1, 2, 3]) {
        let length = server.read(&mut data).await.unwrap();
        assert!(length > 0);
        got.extend_from_slice(&data[..length]);
    }
    let mut back = Vec::new();
    let mut rest = &got[..];
    while !rest.is_empty() {
        let length = i16::from_le_bytes([rest[0], rest[1]]) as usize;
        back.extend_from_slice(&rest[9..length]);
        rest = &rest[length..];
    }
    assert!(back == message);

    // Other files can't be requested.
    g.send(Message::text("get:../../etc/passwd")).await.unwrap();
    assert!(matches!(g.next().await, Some(Ok(Message::Close(_)))));
    std::fs::remove_dir_all(&directory).unwrap();
}

#[tokio::test]
async fn activity_is_logged_without_secrets() {
    let directory = std::env::temp_dir().join(format!("ha-relay-activity-{}", std::process::id()));
    let (game_listener, game_address) = listen().await;
    friend_server(game_listener, message(&[2, 0]));
    let (friend_listener, friend_address) = listen().await;
    tokio::spawn(async move {
        let (mut stream, _) = friend_listener.accept().await.unwrap();
        // Accepts the login only after it was sent.
        stream.read_exact(&mut [0; 20]).await.unwrap();
        stream.write_all(&message(&[11, 1])).await.unwrap();
        stream.write_all(&join_info(game_address)).await.unwrap();
        let _ = stream.read_to_end(&mut Vec::new()).await;
    });
    let relay = start(friend_address, |c| {
        c.activity_directory = Some(directory.clone());
    })
    .await;

    let (mut friend_ws, token) = friend(relay).await;
    let login = with_strings(11, &["Ann \u{1f43b}", "SECRETLOGIN"]);
    friend_ws.send(Message::binary(login)).await.unwrap();
    let wanted = message(&[11, 1]).len() + join_info(game_address).len();
    receive(&mut friend_ws, wanted, true).await;
    let (mut game_ws, reply) = game(relay, "game", game_address, &token).await;
    assert_eq!(reply["type"], "ready");
    receive(&mut game_ws, message(&[2, 0]).len(), true).await;
    game_ws.close(None).await.unwrap();
    while let Some(Ok(_)) = game_ws.next().await {}
    sleep(Duration::from_millis(300)).await;

    let file = std::fs::read_dir(&directory).unwrap().next().unwrap();
    let text = std::fs::read_to_string(file.unwrap().path()).unwrap();
    std::fs::remove_dir_all(&directory).unwrap();
    assert!(!text.contains("SECRET") && !text.contains("code"));
    let records: Vec<Value> = text
        .lines()
        .map(|l| serde_json::from_str(l).unwrap())
        .collect();
    let events: Vec<_> = records
        .iter()
        .map(|r| r["event"].as_str().unwrap())
        .collect();
    assert_eq!(
        events,
        [
            "browser-connected",
            "upstream-connected",
            "account-authenticated",
            "browser-connected",
            "upstream-connected",
            "server-joined",
            "server-left",
            "browser-disconnected",
        ]
    );
    let left = &records[6];
    assert_eq!(left["account"], "Ann \u{1f43b}");
    assert_eq!(left["ip"], "1.2.3.4");
    assert_eq!(left["role"], "game");
    assert_eq!(left["serverName"], "World");
    assert_eq!(left["serverPort"], game_address.port());
    assert!(left["durationMs"].is_u64());
}

/// A website that answers with its request, so tests can see what the relay sent.
async fn website() -> SocketAddr {
    let (listener, address) = listen().await;
    tokio::spawn(async move {
        loop {
            let (mut stream, _) = listener.accept().await.unwrap();
            tokio::spawn(async move {
                let mut request = Vec::new();
                while !request.ends_with(b"\r\n\r\n") {
                    request.push(stream.read_u8().await.unwrap());
                }
                let text = String::from_utf8(request).unwrap();
                let (status, extra, body) = match text.split(' ').nth(1).unwrap() {
                    "/away" => (
                        "302 Found",
                        "Location: http://example.com/\r\n",
                        String::new(),
                    ),
                    "/moved" => ("302 Found", "Location: /echo\r\n", String::new()),
                    "/missing" => ("404 Not Found", "", "nothing here".into()),
                    "/large" => ("200 OK", "", "x".repeat(3 << 20)),
                    "/slow" => {
                        sleep(Duration::from_secs(600)).await;
                        return;
                    }
                    _ => ("200 OK", "Set-Cookie: a=b\r\nX-Kept: yes\r\n", text.clone()),
                };
                let length = body.len();
                let head = format!(
                    "HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: {length}\r\n{extra}\r\n"
                );
                let _ = stream.write_all(head.as_bytes()).await;
                if !text.starts_with("HEAD") {
                    let _ = stream.write_all(body.as_bytes()).await;
                }
            });
        }
    });
    address
}

/// The start, the contents and the last message of one request.
async fn answer(ws: &mut Browser, id: u32) -> (Value, Vec<u8>, Value) {
    let (mut start, mut body) = (Value::Null, Vec::new());
    loop {
        match timeout(Duration::from_secs(10), ws.next())
            .await
            .unwrap()
            .unwrap()
            .unwrap()
        {
            Message::Text(text) => {
                let reply: Value = serde_json::from_str(&text).unwrap();
                assert_eq!(reply["id"], id);
                if reply.get("status").is_some() {
                    start = reply;
                } else {
                    return (start, body, reply);
                }
            }
            Message::Binary(data) => {
                assert_eq!(data[..4], id.to_le_bytes());
                body.extend(&data[4..]);
            }
            _ => {}
        }
    }
}

#[tokio::test]
async fn blocked_web_requests_are_relayed() {
    let site = website().await;
    let relay = start(site, |c| {
        c.fetch_sites = ["localhost".into()].into();
        c.fetch_max_bytes = 2 << 20;
    })
    .await;
    let (mut ws, ready) = hello(relay, json!({ "v": 1, "role": "fetch" })).await;
    assert_eq!(ready["type"], "ready");
    let mut id = 0;
    let mut ask = async |method: &str, path: &str, follow: bool| {
        id += 1;
        let url = match path.strip_prefix('/') {
            Some(_) => format!("http://localhost:{}{path}", site.port()),
            None => path.into(),
        };
        let headers =
            json!({ "Accept": "image/png", "Cookie": "secret", "Authorization": "secret" });
        let request =
            json!({ "id": id, "method": method, "url": url, "headers": headers, "follow": follow });
        ws.send(Message::text(request.to_string())).await.unwrap();
        answer(&mut ws, id).await
    };

    let (start, body, end) = ask("GET", "/echo", true).await;
    let body = String::from_utf8(body).unwrap().to_lowercase();
    assert_eq!(
        (&start["status"], &end["done"]),
        (&json!(200), &json!(true))
    );
    assert!(body.contains("accept: image/png") && !body.contains("secret"));
    let headers = start["headers"].to_string();
    assert!(headers.contains("x-kept") && !headers.contains("cookie"));

    let (start, body, _) = ask("GET", "/missing", true).await;
    assert_eq!(
        (&start["status"], &body[..]),
        (&json!(404), &b"nothing here"[..])
    );
    let (start, _, _) = ask("GET", "/moved", true).await;
    assert_eq!(start["status"], 200);
    assert!(start["url"].as_str().unwrap().ends_with("/echo"));
    let (start, _, _) = ask("GET", "/moved", false).await;
    assert_eq!(start["status"], 302);
    let (start, body, end) = ask("HEAD", "/large", true).await;
    assert_eq!(
        (&start["status"], body.len(), &end["done"]),
        (&json!(200), 0, &json!(true))
    );

    for (method, path, error) in [
        ("GET", "/away", "not_allowed"),
        ("GET", "http://example.com/", "not_allowed"),
        ("GET", "http://127.0.0.1/", "not_allowed"),
        ("POST", "/echo", "not_allowed"),
        ("GET", "/large", "too_large"),
    ] {
        let (start, _, end) = ask(method, path, true).await;
        assert!(start.is_null(), "{path}");
        assert_eq!(end["error"], error, "{path}");
    }
}

#[tokio::test]
async fn web_requests_can_be_cancelled_and_overlap() {
    let site = website().await;
    let relay = start(site, |c| c.fetch_sites = ["localhost".into()].into()).await;
    let (mut ws, _) = hello(relay, json!({ "v": 1, "role": "fetch" })).await;
    let request = |id: u32, path: &str| {
        let url = format!("http://localhost:{}{path}", site.port());
        Message::text(json!({ "id": id, "method": "GET", "url": url }).to_string())
    };
    // As many as run at once: only cancelling them makes room for the last one.
    for id in 0..6 {
        ws.send(request(id, "/slow")).await.unwrap();
    }
    ws.send(request(6, "/echo")).await.unwrap();
    assert!(
        timeout(Duration::from_millis(300), ws.next())
            .await
            .is_err()
    );
    for id in 0..6 {
        ws.send(Message::text(
            json!({ "id": id, "cancel": true }).to_string(),
        ))
        .await
        .unwrap();
    }
    assert_eq!(answer(&mut ws, 6).await.2["done"], true);
}
