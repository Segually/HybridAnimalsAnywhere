//! Decides which addresses a player may connect to.

use std::{
    collections::HashMap,
    net::{IpAddr, Ipv4Addr, Ipv6Addr, SocketAddr},
    sync::{Arc, Mutex},
    time::Instant,
};

use crate::{
    config::Config,
    protocol::{Announced, Kind},
};

const MAX_GRANTS: usize = 128;

/// Addresses the friend server sent to one player, and when each stops being valid.
#[derive(Default)]
pub struct Grants {
    addresses: Mutex<Vec<(Announced, Instant)>>,
    pub seen: Mutex<Seen>,
}

/// Only filled in when the activity log is on.
#[derive(Default)]
pub struct Seen {
    pub account: Option<String>,
    pub server_name: Option<String>,
}

impl Grants {
    pub fn add(&self, announced: Vec<Announced>, expires: Instant) {
        let mut grants = self.addresses.lock().unwrap();
        let now = Instant::now();
        grants.retain(|(old, until)| *until > now && !announced.contains(old));
        grants.extend(announced.into_iter().map(|a| (a, expires)));
        let excess = grants.len().saturating_sub(MAX_GRANTS);
        grants.drain(..excess);
    }

    pub fn allows(&self, kind: Kind, host: &str, port: u16) -> bool {
        let now = Instant::now();
        self.addresses
            .lock()
            .unwrap()
            .iter()
            .any(|(a, until)| *until > now && a.kind == kind && a.port == port && a.host == host)
    }
}

/// Players currently logged in to the friend server, by their secret session token.
#[derive(Default)]
pub struct Sessions(Mutex<HashMap<String, Arc<Grants>>>);

impl Sessions {
    pub fn create(&self) -> Result<(String, Arc<Grants>), getrandom::Error> {
        let mut bytes = [0u8; 16];
        getrandom::fill(&mut bytes)?;
        let token: String = bytes.iter().map(|b| format!("{b:02x}")).collect();
        let grants = Arc::new(Grants::default());
        self.0.lock().unwrap().insert(token.clone(), grants.clone());
        Ok((token, grants))
    }

    pub fn get(&self, token: &str) -> Option<Arc<Grants>> {
        self.0.lock().unwrap().get(token).cloned()
    }

    pub fn remove(&self, token: &str) {
        self.0.lock().unwrap().remove(token);
    }
}

/// Finds the first address of `host` that the relay may connect to.
pub async fn resolve(config: &Config, host: &str, port: u16) -> Option<SocketAddr> {
    if port < 1024 {
        return None;
    }
    let addresses = tokio::net::lookup_host((host, port)).await.ok()?;
    addresses
        .map(|a| SocketAddr::new(a.ip().to_canonical(), a.port()))
        .find(|a| may_connect(config, a.ip()))
}

pub fn may_connect(config: &Config, ip: IpAddr) -> bool {
    let ip = ip.to_canonical();
    !config.blocked_ips.contains(&ip) && (config.allow_private_addresses || is_public(ip))
}

fn is_public(ip: IpAddr) -> bool {
    match ip {
        IpAddr::V4(ip) => is_public_v4(ip),
        IpAddr::V6(ip) => is_public_v6(ip),
    }
}

fn is_public_v4(ip: Ipv4Addr) -> bool {
    let [a, b, c, _] = ip.octets();
    !(ip.is_private()
        || ip.is_loopback()
        || ip.is_link_local()
        || ip.is_documentation()
        || a == 0
        || a >= 224
        || (a == 100 && (64..128).contains(&b))
        || (a == 192 && b == 0 && c == 0)
        || (a == 192 && b == 88 && c == 99)
        || (a == 198 && (b == 18 || b == 19)))
}

fn is_public_v6(ip: Ipv6Addr) -> bool {
    let s = ip.segments();
    // Only 2000::/3 is public. Inside it, skip ranges that are reserved or that
    // wrap an IPv4 address (Teredo and 6to4).
    (s[0] & 0xe000) == 0x2000
        && !(s[0] == 0x2001 && s[1] < 0x0200)
        && !(s[0] == 0x2001 && s[1] == 0x0db8)
        && s[0] != 0x2002
        && !(s[0] == 0x3fff && s[1] < 0x1000)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    #[test]
    fn private_addresses_are_not_public() {
        for ip in [
            "127.0.0.1",
            "10.1.2.3",
            "172.16.0.1",
            "192.168.1.1",
            "169.254.169.254",
            "0.0.0.0",
            "100.64.0.1",
            "224.0.0.1",
            "255.255.255.255",
            "198.18.0.1",
            "::",
            "::1",
            "fe80::1",
            "fd00::1",
            "ff02::1",
            "2001:db8::1",
            "2002:7f00:1::",
            "64:ff9b::7f00:1",
        ] {
            assert!(!is_public(ip.parse().unwrap()), "{ip}");
        }
        for ip in [
            "8.8.8.8",
            "172.32.0.1",
            "100.128.0.1",
            "2606:4700::1111",
            "2a01:4f8::1",
        ] {
            assert!(is_public(ip.parse().unwrap()), "{ip}");
        }
    }

    #[tokio::test]
    async fn resolve_applies_every_rule() {
        let mut config = Config::default();
        assert!(resolve(&config, "8.8.8.8", 7002).await.is_some());
        for port in [0, 25, 80, 465, 587, 993, 1023] {
            assert!(resolve(&config, "8.8.8.8", port).await.is_none(), "{port}");
        }
        assert!(resolve(&config, "localhost", 7002).await.is_none());
        assert!(resolve(&config, "::ffff:127.0.0.1", 7002).await.is_none());
        config.blocked_ips.insert("8.8.8.8".parse().unwrap());
        assert!(resolve(&config, "8.8.8.8", 7002).await.is_none());
        assert!(resolve(&config, "::ffff:8.8.8.8", 7002).await.is_none());
    }

    #[test]
    fn grants_match_exactly_and_expire() {
        let grants = Grants::default();
        let a = Announced {
            kind: Kind::Game,
            host: "8.8.8.8".into(),
            port: 7777,
        };
        grants.add(vec![a.clone()], Instant::now() + Duration::from_secs(60));
        assert!(grants.allows(Kind::Game, "8.8.8.8", 7777));
        assert!(!grants.allows(Kind::Ping, "8.8.8.8", 7777));
        assert!(!grants.allows(Kind::Game, "8.8.8.8", 7778));
        assert!(!grants.allows(Kind::Game, "8.8.8.9", 7777));
        grants.add(vec![a], Instant::now());
        assert!(!grants.allows(Kind::Game, "8.8.8.8", 7777));
    }
}
