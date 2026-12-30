//! Optional log of who plays and when. Off unless a folder is set for it.
//!
//! One JSON object per line, in a file per day. Never holds chat, login codes or join codes.

use std::{
    fs::{DirBuilder, OpenOptions},
    io::{self, Write},
    net::{IpAddr, SocketAddr},
    os::unix::fs::{DirBuilderExt, OpenOptionsExt},
    path::PathBuf,
    sync::{Arc, Mutex},
    time::{Instant, SystemTime, UNIX_EPOCH},
};

use serde_json::{Value, json};

use crate::{
    policy::Grants,
    protocol::{self, Messages},
};

/// What's known about one connection. Writes when it ends, however that happens.
pub struct Activity {
    directory: Option<PathBuf>,
    id: String,
    ip: IpAddr,
    state: Mutex<State>,
}

#[derive(Default)]
struct State {
    role: Option<&'static str>,
    account: Option<String>,
    /// Sent by the player, but not accepted by the server yet.
    pending: Option<String>,
    player: Option<Arc<Grants>>,
    server: Option<SocketAddr>,
    server_name: Option<String>,
    joined: Option<(String, Instant)>,
    from_player: Messages,
    from_server: Messages,
}

impl Activity {
    pub fn new(directory: Option<PathBuf>, ip: IpAddr) -> Self {
        let mut id = [0; 12];
        let _ = getrandom::fill(&mut id);
        let new = Self {
            directory,
            id: id.iter().map(|b| format!("{b:02x}")).collect(),
            ip,
            state: Mutex::default(),
        };
        new.log(&new.state.lock().unwrap(), "browser-connected");
        new
    }

    pub fn connected(&self, role: &'static str, player: Arc<Grants>, server: Option<SocketAddr>) {
        if self.directory.is_none() {
            return;
        }
        let mut state = self.state.lock().unwrap();
        if role == "game" {
            state.server_name = player.seen.lock().unwrap().server_name.clone();
        }
        state.role = Some(role);
        state.player = Some(player);
        state.server = server;
        self.log(&state, "upstream-connected");
    }

    /// Only looks at a copy, so anything it can't read is still passed on.
    pub fn sent_by_player(&self, data: &[u8]) {
        if self.directory.is_none() {
            return;
        }
        let state = &mut *self.state.lock().unwrap();
        let friend = match state.role {
            Some("friend") => true,
            Some("game") if state.joined.is_none() => false,
            _ => return,
        };
        let pending = &mut state.pending;
        state.from_player.read(data, |message| {
            if let Some(name) = protocol::player_name(message, friend) {
                *pending = Some(name.chars().take(256).collect());
            }
        });
    }

    pub fn sent_by_server(&self, data: &[u8]) {
        if self.directory.is_none() {
            return;
        }
        let state = &mut *self.state.lock().unwrap();
        let friend = match state.role {
            Some("friend") => true,
            Some("game") if state.joined.is_none() => false,
            _ => return,
        };
        let (mut accepted, mut world) = (false, None);
        state.from_server.read(data, |message| {
            if friend {
                accepted |= protocol::login_accepted(message);
                world = protocol::world_name(message).or(world.take());
            } else {
                accepted |= message.first() == Some(&2);
            }
        });
        if let (Some(world), Some(player)) = (world, &state.player) {
            player.seen.lock().unwrap().server_name = Some(world);
        }
        if !accepted {
            return;
        }
        if friend {
            let Some(name) = state.pending.take() else {
                return;
            };
            if let Some(player) = &state.player {
                player.seen.lock().unwrap().account = Some(name.clone());
            }
            state.account = Some(name);
            self.log(state, "account-authenticated");
        } else {
            state.account = state.pending.take();
            state.joined = Some((now(), Instant::now()));
            self.log(state, "server-joined");
        }
    }

    fn log(&self, state: &State, event: &str) {
        let Some(directory) = &self.directory else {
            return;
        };
        let seen = state.player.as_ref().map(|p| p.seen.lock().unwrap());
        let account = state
            .account
            .as_ref()
            .or(seen.as_ref().and_then(|s| s.account.as_ref()));
        let time = now();
        let mut record = json!({
            "event": event, "connectionId": self.id, "ip": self.ip, "role": state.role,
            "account": account, "time": time,
        });
        if let Some(server) = state.server {
            record["serverIP"] = json!(server.ip().to_canonical());
            record["serverPort"] = json!(server.port());
        }
        if let Some(name) = &state.server_name {
            record["serverName"] = json!(name);
        }
        if let Some((at, since)) = &state.joined {
            record["joinedAt"] = json!(at);
            if event == "server-left" {
                record["durationMs"] = json!(since.elapsed().as_millis() as u64);
            }
        }
        if let Err(error) = write(directory, &time[..10], &record) {
            eprintln!("can't write the activity log: {error}");
        }
    }
}

impl Drop for Activity {
    fn drop(&mut self) {
        let Ok(state) = self.state.lock() else {
            return;
        };
        if state.joined.is_some() {
            self.log(&state, "server-left");
        }
        self.log(&state, "browser-disconnected");
    }
}

/// Only readable by the relay's own user and root.
fn write(directory: &PathBuf, day: &str, record: &Value) -> io::Result<()> {
    DirBuilder::new()
        .recursive(true)
        .mode(0o700)
        .create(directory)?;
    let mut file = OpenOptions::new()
        .append(true)
        .create(true)
        .mode(0o600)
        .open(directory.join(format!("activity-{day}.jsonl")))?;
    file.write_all(format!("{record}\n").as_bytes())
}

fn now() -> String {
    let since = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default();
    format_time(since.as_secs(), since.subsec_millis())
}

/// UTC, like `2026-12-30T17:20:53.123Z`.
fn format_time(seconds: u64, millis: u32) -> String {
    let (days, rest) = (seconds / 86400, seconds % 86400);
    // Counts years from March, so that a leap day is the last day of a year.
    let shifted = days + 719468;
    let (era, of_era) = (shifted / 146097, shifted % 146097);
    let year = (of_era - of_era / 1460 + of_era / 36524 - of_era / 146096) / 365;
    let of_year = of_era - (365 * year + year / 4 - year / 100);
    let from_march = (5 * of_year + 2) / 153;
    let day = of_year - (153 * from_march + 2) / 5 + 1;
    let month = if from_march < 10 {
        from_march + 3
    } else {
        from_march - 9
    };
    let year = year + era * 400 + u64::from(month <= 2);
    let (hour, minute, second) = (rest / 3600, rest / 60 % 60, rest % 60);
    format!("{year}-{month:02}-{day:02}T{hour:02}:{minute:02}:{second:02}.{millis:03}Z")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn times_are_formatted() {
        assert_eq!(format_time(0, 0), "1970-01-01T00:00:00.000Z");
        assert_eq!(format_time(951_782_400, 7), "2000-02-29T00:00:00.007Z");
        assert_eq!(format_time(1_798_675_199, 999), "2026-12-30T23:59:59.999Z");
        assert_eq!(format_time(1_798_761_600, 0), "2027-01-01T00:00:00.000Z");
    }
}
