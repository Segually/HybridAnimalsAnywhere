//! Accepts browsers and forwards bytes between them and the game's servers.
//!
//! The browser first sends `{"v":1,"role":"friend"|"game"|"ping"|"fetch","ip","port","session"}`
//! and gets back `{"type":"ready","session"}` or `{"type":"error","code"}`. After that,
//! binary messages are the game's own bytes, and text messages from the browser are the
//! number of bytes it has processed since its last report.
//!
//! A browser that also sends `"parts":true` gets `"parts":"<url>"` back if packed items are
//! split up. The relay then sends the text `part:<file>` before the first bytes that refer to
//! a file. If the browser can't download it, it sends `get:<file>` and receives the text
//! `data:<file>` with the contents in the next binary message.
//!
//! What follows after the role "fetch" is in `fetch.rs`.

use std::{
    collections::{HashMap, HashSet},
    io,
    net::{IpAddr, SocketAddr},
    sync::{
        Arc, Mutex,
        atomic::{AtomicUsize, Ordering},
    },
    time::Duration,
};

use futures_util::{Sink, SinkExt, Stream, StreamExt};
use serde::Deserialize;
use tokio::{
    io::{AsyncReadExt, AsyncWriteExt},
    net::{
        TcpListener, TcpStream,
        tcp::{OwnedReadHalf, OwnedWriteHalf},
    },
    sync::{Notify, Semaphore, mpsc},
    time::{Instant, MissedTickBehavior, interval, sleep, timeout},
};
use tokio_tungstenite::{
    WebSocketStream, accept_hdr_async_with_config,
    tungstenite::{
        Bytes, Error as WsError, Message,
        handshake::server::{ErrorResponse, Request, Response},
        http::StatusCode,
        protocol::WebSocketConfig,
    },
};

use crate::{
    activity::Activity,
    config::Config,
    fetch::Fetcher,
    parts,
    policy::{Grants, Sessions, resolve},
    protocol::{FriendReader, Kind},
    store::{Store, file_name},
    transform::{Content, Packer, Unpacker, Writer},
};

const VERSION: u32 = 1;
const READ_SIZE: usize = 16 * 1024;
/// The game never sends more than 8 KB at once.
const MAX_BROWSER_MESSAGE: usize = 64 * 1024;
const PING_EVERY: Duration = Duration::from_secs(20);
/// How long one write may make no progress before the other side counts as gone.
const WRITE_TIMEOUT: Duration = Duration::from_secs(120);
const CLOSE_TIMEOUT: Duration = Duration::from_secs(30);
const CLEAN_EVERY: Duration = Duration::from_secs(10 * 60);
/// More different parts than this on one connection are sent the original way.
const MAX_KNOWN_PARTS: usize = 5000;
/// A reference is much smaller than what it stands for. This limit keeps browsers from using
/// that to flood a game server.
const UNPACKED_BYTES_PER_SECOND: f64 = 2e6;

struct Relay {
    config: Arc<Config>,
    sessions: Sessions,
    per_ip: Mutex<HashMap<IpAddr, usize>>,
    store: Option<Arc<Store>>,
    fetcher: Arc<Fetcher>,
}

#[derive(Deserialize)]
struct Hello {
    v: u32,
    role: String,
    #[serde(default)]
    ip: String,
    #[serde(default)]
    port: u16,
    #[serde(default)]
    session: String,
    #[serde(default)]
    parts: bool,
}

pub async fn serve(listener: TcpListener, config: Arc<Config>) -> io::Result<()> {
    let store = match &config.parts_directory {
        Some(directory) => Some(Arc::new(Store::open(
            directory,
            config.parts_max_bytes,
            config.parts_max_age,
        )?)),
        None => None,
    };
    if let Some(store) = store.clone() {
        tokio::spawn(async move {
            loop {
                sleep(CLEAN_EVERY).await;
                let store = store.clone();
                if let Ok(Err(error)) = tokio::task::spawn_blocking(move || store.clean()).await {
                    eprintln!("can't clean up parts: {error}");
                }
            }
        });
    }
    let slots = Arc::new(Semaphore::new(config.max_connections));
    let fetcher = Fetcher::new(config.clone()).map_err(io::Error::other)?;
    let relay = Arc::new(Relay {
        fetcher: Arc::new(fetcher),
        config,
        sessions: Sessions::default(),
        per_ip: Mutex::default(),
        store,
    });
    loop {
        let (stream, peer) = match listener.accept().await {
            Ok(accepted) => accepted,
            Err(error) => {
                // Usually out of file descriptors: wait for some to be freed.
                eprintln!("accept failed: {error}");
                sleep(Duration::from_millis(200)).await;
                continue;
            }
        };
        let Ok(slot) = slots.clone().try_acquire_owned() else {
            continue; // full: closes the connection
        };
        let relay = relay.clone();
        tokio::spawn(async move {
            relay.handle(stream, peer).await;
            drop(slot);
        });
    }
}

/// Counts one connection for an IP until dropped.
struct IpSlot {
    relay: Arc<Relay>,
    ip: IpAddr,
}

impl Drop for IpSlot {
    fn drop(&mut self) {
        let mut per_ip = self.relay.per_ip.lock().unwrap();
        if let Some(count) = per_ip.get_mut(&self.ip) {
            *count -= 1;
            if *count == 0 {
                per_ip.remove(&self.ip);
            }
        }
    }
}

/// Ends the player's session when the friend server connection closes.
struct FriendSession {
    relay: Arc<Relay>,
    token: String,
    grants: Arc<Grants>,
}

impl Drop for FriendSession {
    fn drop(&mut self) {
        self.relay.sessions.remove(&self.token);
    }
}

impl Relay {
    async fn handle(self: Arc<Self>, stream: TcpStream, peer: SocketAddr) {
        let _ = stream.set_nodelay(true);
        let limit = self.config.handshake_timeout;
        let Ok(Some((mut ws, ip_slot))) = timeout(limit, self.accept(stream, peer)).await else {
            return;
        };
        let activity = Activity::new(self.config.activity_directory.clone(), ip_slot.ip);
        let hello = match timeout(limit, ws.next()).await {
            Ok(Some(Ok(Message::Text(text)))) => serde_json::from_str::<Hello>(&text).ok(),
            _ => None,
        };
        if hello
            .as_ref()
            .is_some_and(|hello| hello.v == VERSION && hello.role == "fetch")
        {
            let reply = serde_json::json!({ "type": "ready" }).to_string();
            if let Ok(Ok(())) = timeout(limit, ws.send(Message::text(reply))).await {
                self.fetcher.serve(ws, ip_slot.ip).await;
            }
            return;
        }
        let store = self.store.as_ref().filter(|_| {
            hello
                .as_ref()
                .is_some_and(|hello| hello.parts && hello.role == "game")
        });
        let (server, session) = match self.open(hello, &activity).await {
            Ok(opened) => opened,
            Err(code) => {
                let reply = serde_json::json!({ "type": "error", "code": code });
                let _ = timeout(limit, ws.send(Message::text(reply.to_string()))).await;
                close(&mut ws).await;
                return;
            }
        };
        let token = session.as_ref().map(|s| s.token.as_str());
        let parts = store.map(|_| self.config.parts_url.as_str());
        let reply = serde_json::json!({ "type": "ready", "session": token, "parts": parts });
        if !matches!(
            timeout(limit, ws.send(Message::text(reply.to_string()))).await,
            Ok(Ok(()))
        ) {
            return;
        }
        let parts = store.map(|s| Parts::new(s));
        self.forward(ws, server, session, parts, &activity).await;
    }

    async fn accept(
        self: &Arc<Self>,
        stream: TcpStream,
        peer: SocketAddr,
    ) -> Option<(WebSocketStream<TcpStream>, IpSlot)> {
        let mut slot = None;
        #[allow(clippy::result_large_err)]
        let check = |request: &Request, response: Response| {
            let header = |name| request.headers().get(name).and_then(|v| v.to_str().ok());
            if !header("origin").is_some_and(|o| self.config.allowed_origins.contains(o)) {
                return Err(refuse(StatusCode::FORBIDDEN));
            }
            // Only nginx on this machine may say who the player really is.
            let mut ip = peer.ip().to_canonical();
            if ip.is_loopback()
                && let Some(real) = header("x-real-ip").and_then(|v| v.parse::<IpAddr>().ok())
            {
                ip = real.to_canonical();
            }
            slot = self.count_ip(ip);
            if slot.is_none() {
                return Err(refuse(StatusCode::TOO_MANY_REQUESTS));
            }
            Ok(response)
        };
        let ws_config = WebSocketConfig::default()
            .read_buffer_size(8 * 1024)
            .write_buffer_size(0)
            .max_write_buffer_size(256 * 1024)
            .max_message_size(Some(MAX_BROWSER_MESSAGE))
            .max_frame_size(Some(MAX_BROWSER_MESSAGE));
        let ws = accept_hdr_async_with_config(stream, check, Some(ws_config))
            .await
            .ok()?;
        Some((ws, slot?))
    }

    fn count_ip(self: &Arc<Self>, ip: IpAddr) -> Option<IpSlot> {
        let mut per_ip = self.per_ip.lock().unwrap();
        let count = per_ip.entry(ip).or_default();
        if *count >= self.config.max_connections_per_ip {
            return None;
        }
        *count += 1;
        Some(IpSlot {
            relay: self.clone(),
            ip,
        })
    }

    async fn open(
        self: &Arc<Self>,
        hello: Option<Hello>,
        activity: &Activity,
    ) -> Result<(TcpStream, Option<FriendSession>), &'static str> {
        let hello = hello.ok_or("bad_request")?;
        if hello.v != VERSION {
            return Err("bad_version");
        }
        let kind = match hello.role.as_str() {
            "friend" => {
                let server = self
                    .connect(TcpStream::connect(&self.config.friend_server))
                    .await?;
                let (token, grants) = self.sessions.create().map_err(|_| "internal")?;
                activity.connected("friend", grants.clone(), server.peer_addr().ok());
                return Ok((
                    server,
                    Some(FriendSession {
                        relay: self.clone(),
                        token,
                        grants,
                    }),
                ));
            }
            "game" => Kind::Game,
            "ping" => Kind::Ping,
            _ => return Err("bad_request"),
        };
        let grants = self.sessions.get(&hello.session).ok_or("not_allowed")?;
        if !grants.allows(kind, &hello.ip, hello.port) {
            return Err("not_allowed");
        }
        let server = self
            .connect(async {
                let address = resolve(&self.config, &hello.ip, hello.port)
                    .await
                    .ok_or(io::ErrorKind::PermissionDenied)?;
                TcpStream::connect(address).await
            })
            .await?;
        let role = if kind == Kind::Game { "game" } else { "ping" };
        activity.connected(role, grants, server.peer_addr().ok());
        Ok((server, None))
    }

    async fn connect(
        &self,
        connecting: impl Future<Output = io::Result<TcpStream>>,
    ) -> Result<TcpStream, &'static str> {
        match timeout(self.config.connect_timeout, connecting).await {
            Ok(Ok(server)) => {
                let _ = server.set_nodelay(true);
                Ok(server)
            }
            _ => Err("connect_failed"),
        }
    }

    async fn forward(
        &self,
        ws: WebSocketStream<TcpStream>,
        server: TcpStream,
        session: Option<FriendSession>,
        parts: Option<Parts<'_>>,
        activity: &Activity,
    ) {
        let (mut to_browser, mut from_browser) = ws.split();
        let (from_server, to_server) = server.into_split();
        let flow = Flow::default();
        let (queue, queued) = mpsc::channel(16);
        let (request, requests) = mpsc::channel(MAX_KNOWN_PARTS);
        let parts = parts.as_ref();
        {
            let down = self.server_to_browser(
                from_server,
                &mut to_browser,
                &flow,
                session,
                parts,
                requests,
                activity,
            );
            let up = async {
                // Separate from writing, so that progress reports still arrive while the
                // server is slow to read. Otherwise both sides could wait forever.
                tokio::join!(
                    read_browser(&mut from_browser, queue, request, &flow, activity),
                    write_server(to_server, queued, parts)
                );
            };
            tokio::select! {
                _ = down => {}
                _ = up => {}
            }
        }
        // Closing with unread data would discard what the browser hasn't received yet,
        // so keep reading until it closes too.
        let _ = timeout(CLOSE_TIMEOUT, async {
            let _ = to_browser.close().await;
            while let Some(Ok(_)) = from_browser.next().await {}
        })
        .await;
    }

    #[allow(clippy::too_many_arguments)]
    async fn server_to_browser(
        &self,
        mut server: OwnedReadHalf,
        browser: &mut (impl Sink<Message, Error = WsError> + Unpin),
        flow: &Flow,
        session: Option<FriendSession>,
        parts: Option<&Parts<'_>>,
        mut requests: mpsc::Receiver<String>,
        activity: &Activity,
    ) {
        let mut packer = Packer::default();
        let mut friend_reader = session.is_some().then(FriendReader::default);
        let mut buffer = vec![0; READ_SIZE];
        let mut ping = interval(PING_EVERY.min(self.config.dead_after / 3));
        ping.set_missed_tick_behavior(MissedTickBehavior::Delay);
        loop {
            let has_room = flow.waiting.load(Ordering::Acquire) < self.config.window_bytes;
            let mut messages = Vec::new();
            tokio::select! {
                _ = ping.tick() => {
                    if flow.last_heard.lock().unwrap().elapsed() > self.config.dead_after {
                        return;
                    }
                    messages.push(Message::Ping(Bytes::new()));
                }
                _ = flow.progress.notified(), if !has_room => {}
                Some(name) = requests.recv() => {
                    let Some(file) = parts.and_then(|parts| parts.load(&name)) else {
                        return;
                    };
                    messages.push(Message::text(format!("data:{name}")));
                    messages.push(Message::binary(file));
                }
                read = server.read(&mut buffer), if has_room => {
                    let data = match read {
                        Ok(length) if length > 0 => &buffer[..length],
                        _ => return,
                    };
                    activity.sent_by_server(data);
                    // Allow the addresses before the browser can ask for them.
                    if let (Some(reader), Some(session)) = (&mut friend_reader, &session) {
                        let found = reader.read(data);
                        if !found.is_empty() {
                            let expires = std::time::Instant::now() + self.config.grant_lifetime;
                            session.grants.add(found, expires);
                        }
                    }
                    let data = match parts {
                        None => Bytes::copy_from_slice(data),
                        Some(parts) => packer
                            .read(data, |part| {
                                let name = file_name(part.kind, &part.id);
                                let keep = parts.keep(part);
                                if keep {
                                    messages.push(Message::text(format!("part:{name}")));
                                }
                                keep
                            })
                            .into(),
                    };
                    if !data.is_empty() {
                        flow.waiting.fetch_add(data.len(), Ordering::AcqRel);
                        messages.push(Message::Binary(data));
                    }
                }
            };
            for message in messages {
                if !matches!(
                    timeout(WRITE_TIMEOUT, browser.send(message)).await,
                    Ok(Ok(()))
                ) {
                    return;
                }
            }
        }
    }
}

/// The parts one browser was told about. It can only use these.
struct Parts<'a> {
    store: &'a Store,
    known: Mutex<HashSet<String>>,
}

impl<'a> Parts<'a> {
    fn new(store: &'a Store) -> Self {
        Self {
            store,
            known: Mutex::default(),
        }
    }

    fn keep(&self, part: &parts::Part) -> bool {
        let mut known = self.known.lock().unwrap();
        if known.contains(&part.id) {
            return true;
        }
        if known.len() >= MAX_KNOWN_PARTS || !self.store.keep(part) {
            return false;
        }
        known.insert(part.id.clone());
        true
    }

    fn load(&self, name: &str) -> Option<Vec<u8>> {
        let (id, extension) = name.split_once('.')?;
        let kind = [parts::Kind::Icon, parts::Kind::Mesh]
            .into_iter()
            .find(|kind| kind.extension() == extension)?;
        if !self.known.lock().unwrap().contains(id) {
            return None;
        }
        self.store.load(kind, id)
    }
}

/// How far behind the browser is.
struct Flow {
    waiting: AtomicUsize,
    progress: Notify,
    last_heard: Mutex<Instant>,
}

impl Default for Flow {
    fn default() -> Self {
        Self {
            waiting: AtomicUsize::new(0),
            progress: Notify::new(),
            last_heard: Mutex::new(Instant::now()),
        }
    }
}

async fn read_browser(
    browser: &mut (impl Stream<Item = Result<Message, WsError>> + Unpin),
    queue: mpsc::Sender<Bytes>,
    requests: mpsc::Sender<String>,
    flow: &Flow,
    activity: &Activity,
) {
    while let Some(Ok(message)) = browser.next().await {
        *flow.last_heard.lock().unwrap() = Instant::now();
        match message {
            Message::Binary(data) => {
                activity.sent_by_player(&data);
                if queue.send(data).await.is_err() {
                    return;
                }
            }
            Message::Text(text) => {
                if let Some(name) = text.strip_prefix("get:") {
                    if requests.try_send(name.into()).is_err() {
                        return;
                    }
                    continue;
                }
                let Ok(processed) = text.parse::<usize>() else {
                    return;
                };
                let _ = flow
                    .waiting
                    .try_update(Ordering::AcqRel, Ordering::Acquire, |w| {
                        Some(w.saturating_sub(processed))
                    });
                flow.progress.notify_one();
            }
            Message::Close(_) => return,
            _ => {}
        }
    }
}

async fn write_server(
    mut server: OwnedWriteHalf,
    mut queue: mpsc::Receiver<Bytes>,
    parts: Option<&Parts<'_>>,
) {
    let mut unpacker = Unpacker::default();
    let mut writer = Writer::default();
    while let Some(data) = queue.recv().await {
        let Some(parts) = parts else {
            if !write(&mut server, &data).await {
                return;
            }
            continue;
        };
        let steps = unpacker.read(&data, &parts.known.lock().unwrap());
        let Some(steps) = steps else {
            return;
        };
        let mut frames = Vec::new();
        for step in steps {
            if step.start {
                writer.restart(step.stream);
            }
            match step.content {
                Content::Bytes(bytes) => {
                    writer.write(&mut frames, step.stream, &bytes, step.end);
                }
                Content::Part { kind, id, entries } => {
                    // Without the exact original values the item would be damaged, so it's
                    // better to end the connection.
                    let part = parts.store.load(kind, &id);
                    let part = part.and_then(|file| parts::unpack(kind, &file));
                    let Some((bytes, _)) = part.filter(|(_, count)| *count == entries) else {
                        eprintln!("a part went missing");
                        return;
                    };
                    writer.write(&mut frames, step.stream, &bytes, step.end);
                    if !write(&mut server, &frames).await {
                        return;
                    }
                    frames.clear();
                    let pause = bytes.len() as f64 / UNPACKED_BYTES_PER_SECOND;
                    sleep(Duration::from_secs_f64(pause)).await;
                }
            }
        }
        if !write(&mut server, &frames).await {
            return;
        }
    }
    let _ = server.shutdown().await;
}

async fn write(server: &mut OwnedWriteHalf, data: &[u8]) -> bool {
    matches!(
        timeout(WRITE_TIMEOUT, server.write_all(data)).await,
        Ok(Ok(()))
    )
}

async fn close(ws: &mut WebSocketStream<TcpStream>) {
    let _ = timeout(CLOSE_TIMEOUT, async {
        let _ = ws.close(None).await;
        while let Some(Ok(_)) = ws.next().await {}
    })
    .await;
}

fn refuse(status: StatusCode) -> ErrorResponse {
    let mut response = ErrorResponse::new(None);
    *response.status_mut() = status;
    response
}
