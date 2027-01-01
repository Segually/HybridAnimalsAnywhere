use std::{collections::HashSet, env, net::IpAddr, path::PathBuf, str::FromStr, time::Duration};

pub struct Config {
    pub listen: String,
    /// `host:port`, looked up again for every connection.
    pub friend_server: String,
    pub allowed_origins: HashSet<String>,
    /// Addresses the relay must never connect to, such as its own public IPs.
    pub blocked_ips: HashSet<IpAddr>,
    pub max_connections: usize,
    pub max_connections_per_ip: usize,
    pub handshake_timeout: Duration,
    pub connect_timeout: Duration,
    /// How long an address sent by the friend server stays usable.
    pub grant_lifetime: Duration,
    /// Close connections that haven't answered a ping for this long.
    pub dead_after: Duration,
    /// Stop reading from the game server while this much is unprocessed by the browser.
    pub window_bytes: usize,
    /// Where to keep parts of packed items. Without it, items are sent the original way.
    pub parts_directory: Option<PathBuf>,
    /// Where browsers download them.
    pub parts_url: String,
    pub parts_max_bytes: u64,
    pub parts_max_age: Duration,
    /// Websites that mods may read through the relay, such as `example.com` or `*.example.com`.
    pub fetch_sites: HashSet<String>,
    pub fetch_max_bytes: u64,
    pub fetch_per_minute: u32,
    /// Where to log who plays and when. Without it, nothing is logged.
    pub activity_directory: Option<PathBuf>,
    /// Tests only: there is deliberately no environment variable for this.
    pub allow_private_addresses: bool,
}

impl Default for Config {
    fn default() -> Self {
        Self {
            listen: "127.0.0.1:8002".into(),
            friend_server: "hamp.erisws.com:7002".into(),
            allowed_origins: ["http://localhost:8001", "http://127.0.0.1:8001"]
                .map(String::from)
                .into(),
            blocked_ips: HashSet::new(),
            max_connections: 600,
            max_connections_per_ip: 32,
            handshake_timeout: Duration::from_secs(10),
            connect_timeout: Duration::from_secs(7),
            grant_lifetime: Duration::from_secs(60),
            dead_after: Duration::from_secs(120),
            window_bytes: 512 * 1024,
            parts_directory: None,
            activity_directory: None,
            parts_url: "/parts/".into(),
            parts_max_bytes: 2048 << 20,
            parts_max_age: Duration::from_secs(7 * 24 * 60 * 60),
            fetch_sites: ["*.erisws.com".into()].into(),
            fetch_max_bytes: 32 << 20,
            fetch_per_minute: 300,
            allow_private_addresses: false,
        }
    }
}

impl Config {
    pub fn from_env() -> Result<Self, String> {
        let mut c = Self::default();
        set(&mut c.listen, "HA_RELAY_LISTEN")?;
        set(&mut c.friend_server, "HA_RELAY_FRIEND_SERVER")?;
        set_list(&mut c.allowed_origins, "HA_RELAY_ORIGINS")?;
        set_list(&mut c.blocked_ips, "HA_RELAY_BLOCKED_IPS")?;
        set(&mut c.max_connections, "HA_RELAY_MAX_CONNECTIONS")?;
        set(
            &mut c.max_connections_per_ip,
            "HA_RELAY_MAX_CONNECTIONS_PER_IP",
        )?;
        set_seconds(&mut c.handshake_timeout, "HA_RELAY_HANDSHAKE_TIMEOUT")?;
        set_seconds(&mut c.connect_timeout, "HA_RELAY_CONNECT_TIMEOUT")?;
        set_seconds(&mut c.grant_lifetime, "HA_RELAY_GRANT_LIFETIME")?;
        set_seconds(&mut c.dead_after, "HA_RELAY_DEAD_AFTER")?;
        set_list(&mut c.fetch_sites, "HA_RELAY_FETCH_SITES")?;
        let mut megabytes = c.fetch_max_bytes >> 20;
        set(&mut megabytes, "HA_RELAY_FETCH_MAX_MB")?;
        c.fetch_max_bytes = megabytes.saturating_mul(1 << 20);
        set(&mut c.fetch_per_minute, "HA_RELAY_FETCH_PER_MINUTE")?;
        c.parts_directory = directory("HA_RELAY_PARTS_DIR");
        c.activity_directory = directory("HA_RELAY_ACTIVITY_DIR");
        set(&mut c.parts_url, "HA_RELAY_PARTS_URL")?;
        let mut megabytes = c.parts_max_bytes >> 20;
        set(&mut megabytes, "HA_RELAY_PARTS_MAX_MB")?;
        c.parts_max_bytes = megabytes.saturating_mul(1 << 20);
        let mut days: u32 = 7;
        set(&mut days, "HA_RELAY_PARTS_DAYS")?;
        c.parts_max_age = Duration::from_secs(days as u64 * 24 * 60 * 60);
        Ok(c)
    }
}

fn directory(name: &str) -> Option<PathBuf> {
    env::var_os(name)
        .filter(|d| !d.is_empty())
        .map(PathBuf::from)
}

fn read<T: FromStr>(name: &str, text: &str) -> Result<T, String> {
    text.trim()
        .parse()
        .map_err(|_| format!("{name}: invalid value {text:?}"))
}

fn set<T: FromStr>(target: &mut T, name: &str) -> Result<(), String> {
    if let Ok(text) = env::var(name) {
        *target = read(name, &text)?;
    }
    Ok(())
}

fn set_seconds(target: &mut Duration, name: &str) -> Result<(), String> {
    let mut seconds = target.as_secs();
    set(&mut seconds, name)?;
    if seconds == 0 {
        return Err(format!("{name}: must be at least 1"));
    }
    *target = Duration::from_secs(seconds);
    Ok(())
}

fn set_list<T: FromStr + Eq + std::hash::Hash>(
    target: &mut HashSet<T>,
    name: &str,
) -> Result<(), String> {
    if let Ok(text) = env::var(name) {
        *target = text
            .split(',')
            .filter(|part| !part.trim().is_empty())
            .map(|part| read(name, part))
            .collect::<Result<_, _>>()?;
    }
    Ok(())
}
