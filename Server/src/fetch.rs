//! Makes web requests for mods that the browser isn't allowed to make itself (CORS).
//!
//! After `{"v":1,"role":"fetch"}`, the browser can send any number of
//! `{"id","method","url","headers":{},"follow"}` and gets, for each of them,
//! `{"id","status","url","headers":[[name,value]]}`, binary messages with the id as 4 bytes
//! and then a piece of the contents, and `{"id","done":true}`. If something goes wrong it
//! gets `{"id","error":"<code>"}` instead. `{"id","cancel":true}` stops a request.

use std::{
    collections::HashMap,
    net::{IpAddr, SocketAddr},
    sync::{Arc, Mutex},
    time::Duration,
};

use futures_util::{SinkExt, StreamExt};
use reqwest::{
    Client, Method, Response, Url,
    dns::{Addrs, Name, Resolve, Resolving},
    header::{self, HeaderMap, HeaderName, HeaderValue},
    redirect::Policy,
};
use serde::Deserialize;
use serde_json::json;
use tokio::{
    net::TcpStream,
    sync::{Semaphore, mpsc},
    task::{AbortHandle, JoinSet},
    time::{Instant, MissedTickBehavior, interval, timeout},
};
use tokio_tungstenite::{WebSocketStream, tungstenite::Message};

use crate::{config::Config, policy::may_connect};

const MAX_REDIRECTS: usize = 5;
const MAX_TIME: Duration = Duration::from_secs(60);
const MAX_AT_ONCE: usize = 64;
const MAX_AT_ONCE_PER_BROWSER: usize = 6;
const MAX_WAITING_PER_BROWSER: usize = 200;
const WRITE_TIMEOUT: Duration = Duration::from_secs(60);
const MINUTE: Duration = Duration::from_secs(60);
const PIECE: usize = 64 * 1024;
/// Everything else that a mod sets stays in the browser, above all cookies and logins.
const SENT_HEADERS: [HeaderName; 6] = [
    header::ACCEPT,
    header::ACCEPT_LANGUAGE,
    header::RANGE,
    header::IF_NONE_MATCH,
    header::IF_MODIFIED_SINCE,
    header::CACHE_CONTROL,
];
const HIDDEN_HEADERS: [HeaderName; 5] = [
    header::SET_COOKIE,
    header::CONNECTION,
    header::TRANSFER_ENCODING,
    header::ALT_SVC,
    header::STRICT_TRANSPORT_SECURITY,
];

#[derive(Deserialize)]
struct Request {
    id: u32,
    #[serde(default)]
    cancel: bool,
    #[serde(default)]
    method: String,
    #[serde(default)]
    url: String,
    #[serde(default)]
    headers: HashMap<String, String>,
    #[serde(default)]
    follow: bool,
}

/// Looks up names itself, so that a listed site can't lead to a private address.
struct PublicOnly(Arc<Config>);

impl Resolve for PublicOnly {
    fn resolve(&self, name: Name) -> Resolving {
        let config = self.0.clone();
        Box::pin(async move {
            let found: Vec<SocketAddr> = tokio::net::lookup_host((name.as_str(), 0))
                .await?
                .filter(|a| may_connect(&config, a.ip()))
                .collect();
            if found.is_empty() {
                return Err("no public address".into());
            }
            Ok(Box::new(found.into_iter()) as Addrs)
        })
    }
}

pub struct Fetcher {
    config: Arc<Config>,
    client: Client,
    slots: Semaphore,
    counts: Mutex<HashMap<IpAddr, (Instant, u32)>>,
}

impl Fetcher {
    pub fn new(config: Arc<Config>) -> reqwest::Result<Self> {
        let client = Client::builder()
            .dns_resolver(Arc::new(PublicOnly(config.clone())))
            .redirect(Policy::none())
            .no_proxy()
            .connect_timeout(config.connect_timeout)
            .timeout(MAX_TIME)
            .user_agent(concat!("ha-relay/", env!("CARGO_PKG_VERSION")))
            .build()?;
        Ok(Self {
            config,
            client,
            slots: Semaphore::new(MAX_AT_ONCE),
            counts: Mutex::default(),
        })
    }

    pub async fn serve(self: &Arc<Self>, mut ws: WebSocketStream<TcpStream>, ip: IpAddr) {
        let (out, mut outgoing) = mpsc::channel::<Message>(8);
        let own_slots = Arc::new(Semaphore::new(MAX_AT_ONCE_PER_BROWSER));
        let mut running = JoinSet::new();
        let mut handles: HashMap<u32, AbortHandle> = HashMap::new();
        let mut last_heard = Instant::now();
        let mut check = interval(self.config.dead_after / 3);
        check.set_missed_tick_behavior(MissedTickBehavior::Delay);
        loop {
            tokio::select! {
                _ = check.tick() => {
                    if running.is_empty() && last_heard.elapsed() > self.config.dead_after {
                        break;
                    }
                }
                Some(message) = outgoing.recv() => {
                    if !matches!(timeout(WRITE_TIMEOUT, ws.send(message)).await, Ok(Ok(()))) {
                        return;
                    }
                }
                Some(_) = running.join_next() => handles.retain(|_, handle| !handle.is_finished()),
                message = ws.next() => {
                    last_heard = Instant::now();
                    let text = match message {
                        Some(Ok(Message::Text(text))) => text,
                        Some(Ok(Message::Ping(_) | Message::Pong(_))) => continue,
                        _ => break,
                    };
                    let Ok(request) = serde_json::from_str::<Request>(&text) else { break };
                    if request.cancel {
                        if let Some(handle) = handles.remove(&request.id) {
                            handle.abort();
                        }
                        continue;
                    }
                    if running.len() >= MAX_WAITING_PER_BROWSER || handles.contains_key(&request.id) {
                        break;
                    }
                    let (id, allowed) = (request.id, self.count(ip));
                    let (fetcher, own_slots, out) = (self.clone(), own_slots.clone(), out.clone());
                    let handle = running.spawn(async move {
                        let result = if allowed {
                            let _own = own_slots.acquire().await;
                            let _slot = fetcher.slots.acquire().await;
                            timeout(MAX_TIME, fetcher.fetch(request, &out)).await.unwrap_or(Err("timeout"))
                        } else {
                            Err("too_many")
                        };
                        let end = match result {
                            Ok(()) => json!({ "id": id, "done": true }),
                            Err(code) => json!({ "id": id, "error": code }),
                        };
                        let _ = out.send(Message::text(end.to_string())).await;
                    });
                    handles.insert(id, handle);
                }
            }
        }
        let _ = timeout(WRITE_TIMEOUT, ws.close(None)).await;
    }

    /// Whether this player may make another request this minute.
    fn count(&self, ip: IpAddr) -> bool {
        let mut counts = self.counts.lock().unwrap();
        if counts.len() > 10_000 {
            counts.retain(|_, (since, _)| since.elapsed() < MINUTE);
        }
        let (since, count) = counts.entry(ip).or_insert((Instant::now(), 0));
        if since.elapsed() >= MINUTE {
            (*since, *count) = (Instant::now(), 0);
        }
        *count += 1;
        *count <= self.config.fetch_per_minute
    }

    async fn fetch(
        &self,
        request: Request,
        out: &mpsc::Sender<Message>,
    ) -> Result<(), &'static str> {
        let id = request.id;
        let mut response = self.send(&request).await?;
        let limit = self.config.fetch_max_bytes;
        let head = request.method == "HEAD";
        if !head && response.content_length().is_some_and(|size| size > limit) {
            return Err("too_large");
        }
        let headers: Vec<_> = response
            .headers()
            .iter()
            .filter(|(name, _)| !HIDDEN_HEADERS.contains(name))
            .filter_map(|(name, value)| Some((name.as_str(), value.to_str().ok()?)))
            .collect();
        let start = json!({
            "id": id,
            "status": response.status().as_u16(),
            "url": response.url().as_str(),
            "headers": headers,
        });
        let gone = |_| "gone";
        out.send(Message::text(start.to_string()))
            .await
            .map_err(gone)?;
        let mut size = 0;
        while let Some(data) = response.chunk().await.map_err(|_| "failed")? {
            size += data.len() as u64;
            if size > limit {
                return Err("too_large");
            }
            for piece in data.chunks(PIECE) {
                let mut message = id.to_le_bytes().to_vec();
                message.extend(piece);
                out.send(Message::binary(message)).await.map_err(gone)?;
            }
        }
        Ok(())
    }

    async fn send(&self, request: &Request) -> Result<Response, &'static str> {
        let method = match request.method.as_str() {
            "GET" => Method::GET,
            "HEAD" => Method::HEAD,
            _ => return Err("not_allowed"),
        };
        let mut headers = HeaderMap::new();
        for (name, value) in &request.headers {
            if let (Ok(name), Ok(value)) = (name.parse(), HeaderValue::from_str(value))
                && SENT_HEADERS.contains(&name)
            {
                headers.insert(name, value);
            }
        }
        let mut url = Url::parse(&request.url).map_err(|_| "not_allowed")?;
        for _ in 0..=MAX_REDIRECTS {
            if !self.is_listed(&url) {
                return Err("not_allowed");
            }
            let response = self
                .client
                .request(method.clone(), url.clone())
                .headers(headers.clone())
                .send()
                .await
                .map_err(|e| if e.is_timeout() { "timeout" } else { "failed" })?;
            let next = response
                .headers()
                .get(header::LOCATION)
                .and_then(|to| url.join(to.to_str().ok()?).ok());
            match next {
                Some(next) if request.follow && response.status().is_redirection() => url = next,
                _ => return Ok(response),
            }
        }
        Err("failed")
    }

    fn is_listed(&self, url: &Url) -> bool {
        let test = self.config.allow_private_addresses;
        let normal = url.scheme() == "https" && url.port().is_none();
        // A plain IP address never goes through the lookup that checks it.
        let named = url.domain().is_some();
        (test || normal)
            && named
            && url.username().is_empty()
            && url.password().is_none()
            && url
                .domain()
                .is_some_and(|host| self.config.fetch_sites.iter().any(|s| matches(s, host)))
    }
}

/// `*.example.com` stands for everything below example.com, but not example.com itself.
fn matches(site: &str, host: &str) -> bool {
    match site.strip_prefix('*') {
        Some(end) if end.starts_with('.') => host.len() > end.len() && host.ends_with(end),
        _ => site == host,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fetcher(sites: &[&str]) -> Fetcher {
        let config = Config {
            fetch_sites: sites.iter().map(|s| s.to_string()).collect(),
            fetch_per_minute: 2,
            ..Config::default()
        };
        Fetcher::new(Arc::new(config)).unwrap()
    }

    #[test]
    fn only_listed_sites_match() {
        let fetcher = fetcher(&["*.erisws.com", "example.com"]);
        for (url, listed) in [
            ("https://hamp-mods.erisws.com/v1/mods", true),
            ("https://HAMP-MODS.erisws.com/", true),
            ("https://a.b.erisws.com/", true),
            ("https://example.com/", true),
            ("https://erisws.com/", false),
            ("https://.erisws.com/", false),
            ("https://evilerisws.com/", false),
            ("https://erisws.com.evil.com/", false),
            ("https://evil.com/#.erisws.com", false),
            ("https://evil.com?.erisws.com", false),
            ("https://evil.com\\.erisws.com/", false),
            ("https://a.erisws.com@evil.com/", false),
            ("https://user:pass@a.erisws.com/", false),
            ("https://a.erisws.com:8443/", false),
            ("http://a.erisws.com/", false),
            ("https://www.example.com/", false),
            ("https://127.0.0.1/", false),
            ("https://[::1]/", false),
            ("file:///etc/passwd", false),
        ] {
            let is = Url::parse(url).is_ok_and(|url| fetcher.is_listed(&url));
            assert_eq!(is, listed, "{url}");
        }
    }

    #[test]
    fn requests_per_player_are_limited() {
        let fetcher = fetcher(&[]);
        let (a, b) = ("1.1.1.1".parse().unwrap(), "2.2.2.2".parse().unwrap());
        assert!(fetcher.count(a) && fetcher.count(a) && !fetcher.count(a));
        assert!(fetcher.count(b));
    }

    #[tokio::test]
    async fn names_never_lead_to_private_addresses() {
        let only = PublicOnly(Arc::new(Config::default()));
        assert!(only.resolve("localhost".parse().unwrap()).await.is_err());
    }
}
