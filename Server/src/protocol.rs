//! Reads the friend server's messages to learn which addresses a player was sent.
//!
//! This only looks at a copy of the data. Nothing here changes or holds back what the
//! browser receives, so a message that can't be read is simply ignored.
//!
//! A frame is: i16 total length, u8 piece count, then per piece: u8 stream, u8 status
//! (2 start, 1 middle, 0 end, 3 complete), i32 length, data. Strings are UTF-16 with an
//! i16 byte length. All numbers are little endian.

const MAX_MESSAGE: usize = 256 * 1024;
const MAX_ADDRESSES: usize = 64;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    Game,
    Ping,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Announced {
    pub kind: Kind,
    pub host: String,
    pub port: u16,
}

#[derive(Default)]
struct Stream {
    message: Vec<u8>,
    skipping: bool,
}

#[derive(Default)]
pub struct FriendReader {
    frame: Vec<u8>,
    streams: [Stream; 4],
    broken: bool,
}

impl FriendReader {
    pub fn read(&mut self, mut data: &[u8]) -> Vec<Announced> {
        let mut found = Vec::new();
        while !self.broken && !data.is_empty() {
            let wanted = if self.frame.len() < 2 {
                2
            } else {
                let length = i16::from_le_bytes([self.frame[0], self.frame[1]]);
                if length < 3 {
                    self.give_up();
                    break;
                }
                length as usize
            };
            let take = (wanted - self.frame.len()).min(data.len());
            self.frame.extend_from_slice(&data[..take]);
            data = &data[take..];
            if self.frame.len() == wanted && wanted > 2 {
                let frame = std::mem::take(&mut self.frame);
                if self.read_frame(&frame[2..], &mut found).is_none() {
                    self.give_up();
                }
                self.frame = frame;
                self.frame.clear();
            }
        }
        found
    }

    /// Without knowing where the next frame starts there is nothing left to read.
    fn give_up(&mut self) {
        *self = Self {
            broken: true,
            ..Self::default()
        };
    }

    fn read_frame(&mut self, frame: &[u8], found: &mut Vec<Announced>) -> Option<()> {
        let mut reader = Reader(frame);
        for _ in 0..reader.byte()? {
            let stream = self.streams.get_mut(reader.byte()? as usize)?;
            let status = reader.byte()?;
            let length = usize::try_from(reader.long()?).ok()?;
            let data = reader.take(length)?;
            if status == 2 || status == 3 {
                stream.message.clear();
                stream.skipping = false;
            }
            if stream.message.len() + data.len() > MAX_MESSAGE {
                stream.message = Vec::new();
                stream.skipping = true;
            }
            if !stream.skipping {
                stream.message.extend_from_slice(data);
            }
            if status == 0 || status == 3 {
                let message = std::mem::take(&mut stream.message);
                if !stream.skipping {
                    read_message(&message, found);
                }
            }
        }
        Some(())
    }
}

fn read_message(message: &[u8], found: &mut Vec<Announced>) {
    let mut reader = Reader(message);
    // A message that ends early still counts for the addresses before that point,
    // which matches how the game reads it.
    let _ = match reader.byte() {
        Some(11) => read_login(&mut reader, found),
        Some(32) => reader
            .byte()
            .and_then(|_| read_ping_list(&mut reader, found)),
        Some(37) => read_join_info(&mut reader, found),
        _ => None,
    };
}

fn read_login(r: &mut Reader, found: &mut Vec<Announced>) -> Option<()> {
    if !matches!(r.byte()?, 1 | 2) {
        return None;
    }
    for _ in 0..r.short()? {
        r.skip_string()?;
        r.skip_string()?;
        if r.byte()? == 1 {
            r.byte()?;
            r.skip_string()?;
            r.short()?;
        } else if r.byte()? == 1 {
            r.skip_string()?;
        }
    }
    // Sent and received friend requests.
    for _ in 0..2 {
        for _ in 0..r.short()? {
            r.skip_string()?;
            r.skip_string()?;
        }
    }
    read_ping_list(r, found)
}

fn read_ping_list(r: &mut Reader, found: &mut Vec<Announced>) -> Option<()> {
    for _ in 0..r.short()? {
        r.skip_string()?;
        let host = r.string()?;
        let port = r.short()? as u16;
        add(found, Kind::Ping, host, port);
    }
    Some(())
}

fn read_join_info(r: &mut Reader, found: &mut Vec<Announced>) -> Option<()> {
    r.skip_string()?; // world name
    r.skip_string()?; // join code
    let host = r.string()?;
    r.skip_string()?; // address type
    let port = r.short()? as u16;
    add(found, Kind::Game, host, port);
    Some(())
}

fn add(found: &mut Vec<Announced>, kind: Kind, host: String, port: u16) {
    if found.len() < MAX_ADDRESSES {
        found.push(Announced { kind, host, port });
    }
}

struct Reader<'a>(&'a [u8]);

impl<'a> Reader<'a> {
    fn take(&mut self, length: usize) -> Option<&'a [u8]> {
        let (taken, rest) = self.0.split_at_checked(length)?;
        self.0 = rest;
        Some(taken)
    }

    fn byte(&mut self) -> Option<u8> {
        self.take(1).map(|b| b[0])
    }

    fn short(&mut self) -> Option<i16> {
        self.take(2).map(|b| i16::from_le_bytes([b[0], b[1]]))
    }

    fn long(&mut self) -> Option<i32> {
        self.take(4)
            .map(|b| i32::from_le_bytes([b[0], b[1], b[2], b[3]]))
    }

    fn string_bytes(&mut self) -> Option<&'a [u8]> {
        let length = usize::try_from(self.short()?).ok()?;
        self.take(length)
    }

    fn skip_string(&mut self) -> Option<()> {
        self.string_bytes().map(|_| ())
    }

    fn string(&mut self) -> Option<String> {
        let units: Vec<u16> = self
            .string_bytes()?
            .as_chunks::<2>()
            .0
            .iter()
            .map(|b| u16::from_le_bytes(*b))
            .collect();
        Some(String::from_utf16_lossy(&units))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn text(out: &mut Vec<u8>, s: &str) {
        let bytes: Vec<u8> = s.encode_utf16().flat_map(u16::to_le_bytes).collect();
        out.extend((bytes.len() as i16).to_le_bytes());
        out.extend(bytes);
    }

    fn frame(status: u8, stream: u8, data: &[u8]) -> Vec<u8> {
        let mut out = ((data.len() + 9) as i16).to_le_bytes().to_vec();
        out.extend([1, stream, status]);
        out.extend((data.len() as i32).to_le_bytes());
        out.extend(data);
        out
    }

    fn join_info() -> Vec<u8> {
        let mut m = vec![37];
        for s in ["World", "code", "8.8.4.4", "ipv4"] {
            text(&mut m, s);
        }
        m.extend(7777i16.to_le_bytes());
        m.push(0);
        m
    }

    fn game(host: &str, port: u16) -> Announced {
        Announced {
            kind: Kind::Game,
            host: host.into(),
            port,
        }
    }

    #[test]
    fn reads_join_info_split_anywhere() {
        let m = join_info();
        let mut bytes = frame(2, 1, &m[..5]);
        bytes.extend(frame(3, 2, &[15])); // another stream in between
        bytes.extend(frame(1, 1, &m[5..9]));
        bytes.extend(frame(0, 1, &m[9..]));
        for size in 1..=bytes.len() {
            let mut reader = FriendReader::default();
            let found: Vec<_> = bytes.chunks(size).flat_map(|c| reader.read(c)).collect();
            assert_eq!(found, [game("8.8.4.4", 7777)], "chunk size {size}");
        }
    }

    #[test]
    fn reads_login_ping_list() {
        let mut m = vec![11, 1];
        m.extend(3i16.to_le_bytes());
        text(&mut m, "a");
        text(&mut m, "A");
        m.extend([1, 2]);
        text(&mut m, "server");
        m.extend(4i16.to_le_bytes());
        text(&mut m, "b");
        text(&mut m, "B");
        m.extend([0, 1]);
        text(&mut m, "2026-01-01");
        text(&mut m, "c");
        text(&mut m, "C");
        m.extend([0, 0]);
        m.extend(1i16.to_le_bytes());
        text(&mut m, "d");
        text(&mut m, "D");
        m.extend(0i16.to_le_bytes());
        m.extend(1i16.to_le_bytes());
        text(&mut m, "EU");
        text(&mut m, "ping.example.com");
        m.extend(40000u16.to_le_bytes());
        let found = FriendReader::default().read(&frame(3, 0, &m));
        let expected = Announced {
            kind: Kind::Ping,
            host: "ping.example.com".into(),
            port: 40000,
        };
        assert_eq!(found, [expected]);
    }

    #[test]
    fn skips_oversized_messages_and_keeps_reading() {
        let mut reader = FriendReader::default();
        let part = [37u8; 8000];
        assert!(reader.read(&frame(2, 1, &part)).is_empty());
        for _ in 0..100 {
            assert!(reader.read(&frame(1, 1, &part)).is_empty());
            assert!(reader.streams[1].message.len() <= MAX_MESSAGE);
        }
        assert!(reader.read(&frame(0, 1, &part)).is_empty());
        assert_eq!(
            reader.read(&frame(3, 1, &join_info())),
            [game("8.8.4.4", 7777)]
        );
    }

    #[test]
    fn survives_damaged_data() {
        // Every truncation of a real message, then pseudo-random bytes.
        let m = join_info();
        for end in 0..m.len() {
            FriendReader::default().read(&frame(3, 1, &m[..end]));
        }
        let mut seed = 1u32;
        for _ in 0..2000 {
            let bytes: Vec<u8> = (0..200)
                .map(|_| {
                    seed = seed.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
                    (seed >> 24) as u8
                })
                .collect();
            let mut reader = FriendReader::default();
            reader.read(&bytes);
            for command in [11, 32, 37] {
                let mut m = vec![command, 1];
                m.extend(&bytes);
                reader.read(&frame(3, 1, &m));
                read_message(&m, &mut Vec::new());
            }
        }
        let mut reader = FriendReader::default();
        reader.read(&[0, 0, 0]);
        assert!(reader.broken);
    }
}
