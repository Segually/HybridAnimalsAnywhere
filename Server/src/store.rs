//! Keeps parts of packed items as files, for nginx or a CDN to serve.

use std::{
    collections::HashSet,
    fs, io,
    path::{Path, PathBuf},
    sync::{
        Mutex,
        atomic::{AtomicU64, Ordering},
    },
    time::{Duration, SystemTime},
};

use crate::parts::{Kind, Part};

/// Files used this recently are never deleted to make room: a connected browser may still
/// send the item back.
const KEEP_AT_LEAST: Duration = Duration::from_secs(24 * 60 * 60);
const TOUCH_EVERY: Duration = Duration::from_secs(60 * 60);
/// Ids that must not be stored, one per line.
const BLOCKED_FILE: &str = "blocked.txt";

pub struct Store {
    directory: PathBuf,
    max_bytes: u64,
    max_age: Duration,
    used_bytes: AtomicU64,
    blocked: Mutex<HashSet<String>>,
}

pub fn file_name(kind: Kind, id: &str) -> String {
    format!("{id}.{}", kind.extension())
}

impl Store {
    pub fn open(directory: &Path, max_bytes: u64, max_age: Duration) -> io::Result<Self> {
        fs::create_dir_all(directory)?;
        let store = Self {
            directory: directory.into(),
            max_bytes,
            max_age: max_age.max(KEEP_AT_LEAST),
            used_bytes: AtomicU64::new(0),
            blocked: Mutex::default(),
        };
        store.clean()?;
        Ok(store)
    }

    /// Returns false if the part can't be stored. The item is then sent the original way.
    pub fn keep(&self, part: &Part) -> bool {
        if self.blocked.lock().unwrap().contains(&part.id) {
            return false;
        }
        let name = file_name(part.kind, &part.id);
        let path = self.directory.join(&name);
        if let Ok(found) = fs::metadata(&path) {
            return self.touch(&path, &found).is_ok();
        }
        let size = part.file.len() as u64;
        if self.used_bytes.load(Ordering::Relaxed) + size > self.max_bytes {
            return false;
        }
        // Write under another name first, so nobody can download half a file.
        static NEXT: AtomicU64 = AtomicU64::new(0);
        let number = NEXT.fetch_add(1, Ordering::Relaxed);
        let temporary = self.directory.join(format!("{name}.{number}.tmp"));
        let saved = fs::write(&temporary, &part.file).and_then(|_| fs::rename(&temporary, &path));
        if let Err(error) = &saved {
            eprintln!("can't store a part: {error}");
            let _ = fs::remove_file(&temporary);
        } else {
            self.used_bytes.fetch_add(size, Ordering::Relaxed);
        }
        saved.is_ok()
    }

    fn touch(&self, path: &Path, found: &fs::Metadata) -> io::Result<()> {
        if age(found) > TOUCH_EVERY {
            fs::File::options()
                .append(true)
                .open(path)?
                .set_modified(SystemTime::now())?;
        }
        Ok(())
    }

    /// `id` must be one the relay made itself.
    pub fn load(&self, kind: Kind, id: &str) -> Option<Vec<u8>> {
        fs::read(self.directory.join(file_name(kind, id))).ok()
    }

    /// Deletes blocked and expired files, then the least recently used if it's still too full.
    pub fn clean(&self) -> io::Result<()> {
        let blocked: HashSet<String> = fs::read_to_string(self.directory.join(BLOCKED_FILE))
            .unwrap_or_default()
            .lines()
            .map(|line| {
                line.trim()
                    .split('.')
                    .next()
                    .unwrap_or_default()
                    .to_ascii_lowercase()
            })
            .filter(|id| !id.is_empty())
            .collect();
        *self.blocked.lock().unwrap() = blocked.clone();
        let mut kept = Vec::new();
        let mut total = 0;
        for file in fs::read_dir(&self.directory)?.flatten() {
            let name = file.file_name().to_string_lossy().into_owned();
            let Ok(found) = file.metadata() else { continue };
            // Only ever delete files that look like ours.
            let Some((id, extension)) = name.split_once('.') else {
                continue;
            };
            if id.len() != 64 || !id.bytes().all(|b| b.is_ascii_hexdigit()) {
                continue;
            }
            let age = age(&found);
            let abandoned = extension.ends_with(".tmp") && age > TOUCH_EVERY;
            if (blocked.contains(id) || age > self.max_age || abandoned)
                && fs::remove_file(file.path()).is_ok()
            {
                continue;
            }
            total += found.len();
            kept.push((age, found.len(), file.path()));
        }
        // Leave some room, so this doesn't have to happen for every new file.
        let target = self.max_bytes / 10 * 9;
        kept.sort_by_key(|(age, ..)| std::cmp::Reverse(*age));
        for (age, size, path) in kept {
            if total <= target || age < KEEP_AT_LEAST {
                break;
            }
            if fs::remove_file(path).is_ok() {
                total -= size;
            }
        }
        self.used_bytes.store(total, Ordering::Relaxed);
        Ok(())
    }
}

fn age(found: &fs::Metadata) -> Duration {
    found
        .modified()
        .ok()
        .and_then(|m| m.elapsed().ok())
        .unwrap_or_default()
}

#[cfg(test)]
mod tests {
    use super::*;

    const DAY: u64 = 24 * 60 * 60;

    fn part(letter: char, size: usize) -> Part {
        Part {
            kind: Kind::Mesh,
            id: letter.to_string().repeat(64),
            file: vec![1; size],
        }
    }

    #[test]
    fn stores_expires_and_blocks() {
        let directory = std::env::temp_dir().join(format!("ha-relay-store-{}", std::process::id()));
        let _ = fs::remove_dir_all(&directory);
        let store = Store::open(&directory, 1000, Duration::from_secs(7 * DAY)).unwrap();
        let path = |p: &Part| directory.join(file_name(p.kind, &p.id));
        let make_old = |p: &Part, days: u64| {
            let file = fs::File::options().append(true).open(path(p)).unwrap();
            file.set_modified(SystemTime::now() - Duration::from_secs(days * DAY))
                .unwrap();
        };
        let [a, b, c, d] = ['a', 'b', 'c', 'd'].map(|l| part(l, 400));
        assert!(store.keep(&a) && store.keep(&a) && store.keep(&b));
        assert_eq!(store.load(a.kind, &a.id).unwrap(), a.file);
        assert!(!store.keep(&c), "full");

        // Recently used files stay even though it's nearly full.
        store.clean().unwrap();
        assert!(path(&a).exists() && path(&b).exists());

        // Using a file again keeps it from expiring.
        make_old(&a, 8);
        make_old(&b, 8);
        assert!(store.keep(&a));
        fs::write(directory.join("notes.txt"), "mine").unwrap();
        store.clean().unwrap();
        assert!(path(&a).exists() && !path(&b).exists());
        assert!(directory.join("notes.txt").exists());
        assert!(store.keep(&c));

        // Over 90% full: the oldest goes first.
        let small = part('e', 150);
        assert!(store.keep(&small));
        make_old(&a, 3);
        make_old(&c, 2);
        store.clean().unwrap();
        assert!(!path(&a).exists() && path(&c).exists() && path(&small).exists());

        fs::write(directory.join(BLOCKED_FILE), format!("{}.mesh\n", c.id)).unwrap();
        store.clean().unwrap();
        assert!(!path(&c).exists() && !store.keep(&c) && store.keep(&d));
        fs::remove_dir_all(&directory).unwrap();
    }
}
