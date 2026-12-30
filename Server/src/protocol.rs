//! The game's network format, and which addresses the friend server sends to a player.
//!
//! Reading the friend server's messages only looks at a copy of the data, so a message that
//! can't be read is simply ignored.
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

/// Splits a connection's bytes into frames.
#[derive(Default)]
pub struct Frames {
    buffer: Vec<u8>,
    broken: bool,
}

pub struct Frame(Vec<u8>);

pub struct Piece<'a> {
    pub stream: u8,
    status: u8,
    pub data: &'a [u8],
}

impl Piece<'_> {
    pub fn starts(&self) -> bool {
        self.status == 2 || self.status == 3
    }

    pub fn ends(&self) -> bool {
        self.status == 0 || self.status == 3
    }
}

impl Frames {
    /// Takes the next complete frame from `data`. After a damaged frame there is no way to
    /// know where the next one starts, so nothing is returned any more.
    pub fn next(&mut self, data: &mut &[u8]) -> Option<Frame> {
        while !self.broken && !data.is_empty() {
            let wanted = match self.buffer[..] {
                [low, high, ..] => i16::from_le_bytes([low, high]) as usize,
                _ => 2,
            };
            let take = (wanted - self.buffer.len()).min(data.len());
            self.buffer.extend_from_slice(&data[..take]);
            *data = &data[take..];
            if self.buffer.len() < wanted {
                return None;
            }
            if wanted == 2 {
                self.broken = i16::from_le_bytes([self.buffer[0], self.buffer[1]]) < 3;
                continue;
            }
            let frame = Frame(std::mem::take(&mut self.buffer));
            if frame.is_valid() {
                return Some(frame);
            }
            self.buffer = frame.0;
            self.broken = true;
        }
        None
    }

    pub fn is_broken(&self) -> bool {
        self.broken
    }

    /// After a damaged frame: the bytes that weren't returned as a frame.
    pub fn leftover(&mut self, data: &[u8]) -> Vec<u8> {
        if !self.broken {
            return Vec::new();
        }
        let mut rest = std::mem::take(&mut self.buffer);
        rest.extend_from_slice(data);
        rest
    }
}

impl Frame {
    fn is_valid(&self) -> bool {
        let mut reader = Reader(&self.0[3..]);
        (0..self.0[2]).all(|_| read_piece(&mut reader).is_some())
    }

    pub fn pieces(&self) -> impl Iterator<Item = Piece<'_>> {
        let mut reader = Reader(&self.0[3..]);
        (0..self.0[2]).map_while(move |_| read_piece(&mut reader))
    }
}

fn read_piece<'a>(reader: &mut Reader<'a>) -> Option<Piece<'a>> {
    let stream = reader.byte().filter(|s| *s < 4)?;
    let status = reader.byte()?;
    let length = usize::try_from(reader.long()?).ok()?;
    Some(Piece {
        stream,
        status,
        data: reader.take(length)?,
    })
}

/// Puts a connection's messages back together.
#[derive(Default)]
pub struct Messages {
    frames: Frames,
    streams: [Stream; 4],
}

impl Messages {
    pub fn read(&mut self, mut data: &[u8], mut on_message: impl FnMut(&[u8])) {
        while let Some(frame) = self.frames.next(&mut data) {
            for piece in frame.pieces() {
                self.streams[piece.stream as usize].read(&piece, &mut on_message);
            }
        }
    }
}

#[derive(Default)]
pub struct FriendReader(Messages);

impl FriendReader {
    pub fn read(&mut self, data: &[u8]) -> Vec<Announced> {
        let mut found = Vec::new();
        self.0
            .read(data, |message| read_message(message, &mut found));
        found
    }
}

/// The name a player logs in to the friend server with, or joins a game server with.
pub fn player_name(message: &[u8], friend: bool) -> Option<String> {
    let mut reader = Reader(message);
    match (reader.byte()?, friend) {
        (11, true) => {}
        (38, false) => reader.skip_string()?, // join code
        _ => return None,
    }
    reader.string()
}

pub fn login_accepted(message: &[u8]) -> bool {
    matches!(message, [11, 1 | 2, ..])
}

/// The world a player is being sent to.
pub fn world_name(message: &[u8]) -> Option<String> {
    let mut reader = Reader(message);
    (reader.byte()? == 37).then(|| reader.string())?
}

impl Stream {
    fn read(&mut self, piece: &Piece, on_message: &mut impl FnMut(&[u8])) {
        if piece.starts() {
            self.message.clear();
            self.skipping = false;
        }
        if self.message.len() + piece.data.len() > MAX_MESSAGE {
            self.message = Vec::new();
            self.skipping = true;
        }
        if !self.skipping {
            self.message.extend_from_slice(piece.data);
        }
        if piece.ends() {
            let message = std::mem::take(&mut self.message);
            if !self.skipping {
                on_message(&message);
            }
        }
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
            assert!(reader.0.streams[1].message.len() <= MAX_MESSAGE);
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
        assert!(reader.0.frames.is_broken());
    }
}
