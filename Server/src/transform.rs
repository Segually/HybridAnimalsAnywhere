//! Replaces the packed item parts inside the game's messages with references to files, and
//! puts them back in the other direction.
//!
//! A reference takes the place of the part's keys and values inside the item: the key
//! [`MARKER`], u8 kind, the file's id as a string, and an i16 with how many entries it
//! stands for. The item's own entry count stays as it was.

use std::collections::HashSet;

use crate::{
    parts::{Builder, Kind, Parsed, Part, parse_entry},
    protocol::Frames,
};

/// `\u{1}HAPART` the way the game writes strings.
const MARKER: &[u8] = b"\x0e\x00\x01\x00H\x00A\x00P\x00A\x00R\x00T\x00";
const ID_LENGTH: usize = 64;
/// Marker, kind, id with its length, entry count.
const REFERENCE_LENGTH: usize = MARKER.len() + 1 + 2 + ID_LENGTH * 2 + 2;
const MAX_FRAME_DATA: usize = 8000;

/// Writes one stream of a connection as valid frames.
#[derive(Default)]
pub struct Writer {
    started: [bool; 4],
}

impl Writer {
    pub fn write(&mut self, out: &mut Vec<u8>, stream: u8, data: &[u8], end: bool) {
        let mut rest = data;
        loop {
            let (now, later) = rest.split_at(rest.len().min(MAX_FRAME_DATA));
            let last = later.is_empty();
            if last && !end && now.is_empty() {
                return;
            }
            let started = &mut self.started[stream as usize];
            let status = match (*started, last && end) {
                (false, true) => 3,
                (false, false) => 2,
                (true, false) => 1,
                (true, true) => 0,
            };
            *started = !(last && end);
            out.extend((now.len() as i16 + 9).to_le_bytes());
            out.extend([1, stream, status]);
            out.extend((now.len() as i32).to_le_bytes());
            out.extend(now);
            if last {
                return;
            }
            rest = later;
        }
    }

    pub fn restart(&mut self, stream: u8) {
        self.started[stream as usize] = false;
    }
}

/// Game server to browser.
#[derive(Default)]
pub struct Packer {
    frames: Frames,
    writer: Writer,
    streams: [Scanner; 4],
}

impl Packer {
    /// `store` is asked to keep each part, and returns false to leave it in the message.
    pub fn read(&mut self, mut data: &[u8], mut store: impl FnMut(&Part) -> bool) -> Vec<u8> {
        let mut out = Vec::new();
        while let Some(frame) = self.frames.next(&mut data) {
            for piece in frame.pieces() {
                let scanner = &mut self.streams[piece.stream as usize];
                if piece.starts() {
                    *scanner = Scanner::default();
                    self.writer.restart(piece.stream);
                }
                let bytes = scanner.read(piece.data, piece.ends(), &mut store);
                self.writer
                    .write(&mut out, piece.stream, &bytes, piece.ends());
            }
        }
        // A damaged frame: hand over the rest as it is.
        out.extend(self.frames.leftover(data));
        out
    }
}

/// Finds parts in one stream, keeping back only what might still become one.
#[derive(Default)]
struct Scanner {
    held: Vec<u8>,
    /// A part being read from the start of `held`, and how far it has been read.
    part: Option<(Builder, usize)>,
}

impl Scanner {
    fn read(&mut self, data: &[u8], end: bool, store: &mut impl FnMut(&Part) -> bool) -> Vec<u8> {
        self.held.extend_from_slice(data);
        let held = std::mem::take(&mut self.held);
        let mut out = Vec::with_capacity(held.len());
        let mut at = 0; // everything before this is in `out`
        loop {
            if let Some((mut builder, mut length)) = self.part.take() {
                let more = loop {
                    match parse_entry(&held[at + length..]) {
                        Parsed::Entry(entry, size) if builder.add(entry) => length += size,
                        Parsed::Incomplete => break !end,
                        _ => break false,
                    }
                };
                if more {
                    self.part = Some((builder, length));
                    break;
                }
                let entries = builder.entries;
                match builder.finish().filter(|part| store(part)) {
                    Some(part) => write_reference(&mut out, &part, entries),
                    None => out.extend_from_slice(&held[at..at + length]),
                }
                at += length;
            }
            let rest = &held[at..];
            if rest.is_empty() {
                break;
            }
            if let Parsed::Entry(entry, size) = parse_entry(rest) {
                self.part = Some((Builder::new(entry), size));
                continue;
            }
            if rest.starts_with(MARKER) {
                // Someone put our marker in their item. Change it so it means nothing.
                out.extend_from_slice(&MARKER[..MARKER.len() - 2]);
                out.extend(b"_\0");
                at += MARKER.len();
                continue;
            }
            let incomplete =
                matches!(parse_entry(rest), Parsed::Incomplete) || MARKER.starts_with(rest);
            if incomplete && !end {
                break;
            }
            out.push(rest[0]);
            at += 1;
        }
        self.held = held;
        self.held.drain(..at);
        out
    }
}

fn write_reference(out: &mut Vec<u8>, part: &Part, entries: usize) {
    out.extend(MARKER);
    out.push(part.kind as u8);
    out.extend((ID_LENGTH as i16 * 2).to_le_bytes());
    out.extend(part.id.bytes().flat_map(|b| [b, 0]));
    out.extend((entries as i16).to_le_bytes());
}

#[derive(Debug, PartialEq, Eq)]
pub enum Content {
    Bytes(Vec<u8>),
    Part {
        kind: Kind,
        id: String,
        entries: usize,
    },
}

/// A piece of a message to send to the game server.
#[derive(Debug, PartialEq, Eq)]
pub struct Step {
    pub stream: u8,
    pub content: Content,
    pub end: bool,
    pub start: bool,
}

/// Browser to game server. Parts are returned as steps instead of being filled in here, so
/// that a small message can't make the relay hold a huge one in memory.
#[derive(Default)]
pub struct Unpacker {
    frames: Frames,
    held: [Vec<u8>; 4],
}

impl Unpacker {
    /// `None` means the browser sent something the game never would.
    pub fn read(&mut self, mut data: &[u8], known: &HashSet<String>) -> Option<Vec<Step>> {
        let mut steps = Vec::new();
        while let Some(frame) = self.frames.next(&mut data) {
            for piece in frame.pieces() {
                let held = &mut self.held[piece.stream as usize];
                if piece.starts() {
                    held.clear();
                }
                held.extend_from_slice(piece.data);
                let first = steps.len();
                let kept = split(held, piece.ends(), known, |content| {
                    steps.push(Step {
                        stream: piece.stream,
                        content,
                        end: false,
                        start: false,
                    });
                });
                held.drain(..held.len() - kept);
                if piece.ends() && steps.len() == first {
                    let content = Content::Bytes(Vec::new());
                    steps.push(Step {
                        stream: piece.stream,
                        content,
                        end: false,
                        start: false,
                    });
                }
                if let Some(step) = steps[first..].first_mut() {
                    step.start = piece.starts();
                }
                if let Some(step) = steps[first..].last_mut() {
                    step.end = piece.ends();
                }
            }
        }
        (!self.frames.is_broken()).then_some(steps)
    }
}

/// Returns how many bytes at the end have to wait for more data.
fn split(data: &[u8], end: bool, known: &HashSet<String>, mut add: impl FnMut(Content)) -> usize {
    let mut plain = 0; // start of the bytes that haven't been added yet
    let mut at = 0;
    while at < data.len() {
        let rest = &data[at..];
        let possible = rest.starts_with(MARKER) || MARKER.starts_with(rest);
        if possible && rest.len() < REFERENCE_LENGTH && !end {
            break;
        }
        match read_reference(rest).filter(|(_, id, _)| known.contains(id)) {
            Some((kind, id, entries)) => {
                if plain < at {
                    add(Content::Bytes(data[plain..at].to_vec()));
                }
                add(Content::Part { kind, id, entries });
                at += REFERENCE_LENGTH;
                plain = at;
            }
            None => at += 1,
        }
    }
    if plain < at {
        add(Content::Bytes(data[plain..at].to_vec()));
    }
    data.len() - at
}

fn read_reference(data: &[u8]) -> Option<(Kind, String, usize)> {
    let rest = data.get(..REFERENCE_LENGTH)?.strip_prefix(MARKER)?;
    let kind = Kind::from_byte(rest[0])?;
    let (length, rest) = rest[1..].split_at(2);
    if length != (ID_LENGTH as i16 * 2).to_le_bytes() {
        return None;
    }
    let (id, count) = rest.split_at(ID_LENGTH * 2);
    let id: String = id.iter().step_by(2).map(|b| *b as char).collect();
    let entries = i16::from_le_bytes([count[0], count[1]]);
    Some((kind, id, usize::try_from(entries).ok()?))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::parts::{
        self,
        tests::{entry, mesh_entries, png},
    };
    use std::collections::HashMap;

    type Files = HashMap<String, Vec<u8>>;

    /// A made-up message with packed items between other data.
    fn message() -> Vec<u8> {
        let mut m = vec![13, 0, 0];
        for i in 0..3 {
            m.extend(entry("custom_mesh", i));
            m.extend(parts::unpack(Kind::Icon, &png(900)).unwrap().0);
            m.extend(mesh_entries());
            m.extend(
                parts::unpack(Kind::Texture, &png(3000 + i as usize))
                    .unwrap()
                    .0,
            );
            m.extend(entry("ib5", 4)); // too few to be a part
            m.extend([14, 0, 1, 0]); // looks like the start of a marker
        }
        m
    }

    fn frames(message: &[u8], stream: u8, piece: usize) -> Vec<u8> {
        let (mut writer, mut out) = (Writer::default(), Vec::new());
        let count = message.len().div_ceil(piece);
        for (i, data) in message.chunks(piece).enumerate() {
            writer.write(&mut out, stream, data, i + 1 == count);
        }
        out
    }

    fn messages(data: &[u8]) -> Vec<(u8, Vec<u8>)> {
        let (mut frames, mut data) = (Frames::default(), data);
        let mut open: [Vec<u8>; 4] = Default::default();
        let mut done = Vec::new();
        while let Some(frame) = frames.next(&mut data) {
            for piece in frame.pieces() {
                let message = &mut open[piece.stream as usize];
                if piece.starts() {
                    message.clear();
                }
                message.extend_from_slice(piece.data);
                if piece.ends() {
                    done.push((piece.stream, std::mem::take(message)));
                }
            }
        }
        done
    }

    fn pack(data: &[u8], chunk: usize) -> (Vec<u8>, Files) {
        let (mut packer, mut files) = (Packer::default(), Files::new());
        let mut out = Vec::new();
        for part in data.chunks(chunk) {
            out.extend(packer.read(part, |part| {
                files.insert(part.id.clone(), part.file.clone());
                true
            }));
        }
        (out, files)
    }

    fn unpack(data: &[u8], chunk: usize, files: &Files) -> Vec<u8> {
        let known = files.keys().cloned().collect();
        let (mut unpacker, mut writer) = (Unpacker::default(), Writer::default());
        let mut out = Vec::new();
        for part in data.chunks(chunk) {
            for step in unpacker.read(part, &known).unwrap() {
                let bytes = match step.content {
                    Content::Bytes(bytes) => bytes,
                    Content::Part { kind, id, entries } => {
                        let (bytes, count) = parts::unpack(kind, &files[&id]).unwrap();
                        assert_eq!(count, entries);
                        bytes
                    }
                };
                writer.write(&mut out, step.stream, &bytes, step.end);
            }
        }
        out
    }

    #[test]
    fn packed_items_come_back_identical() {
        let original = message();
        for (piece, chunk) in [(8000, 16384), (8000, 1), (100, 7), (1, 50), (333, 4096)] {
            let (packed, files) = pack(&frames(&original, 1, piece), chunk);
            assert_eq!(files.len(), 5, "shared icon and mesh, three textures");
            let small = &messages(&packed)[0].1;
            assert!(
                small.len() * 20 < original.len(),
                "{} {}",
                small.len(),
                original.len()
            );
            let back = messages(&unpack(&packed, chunk, &files));
            assert!(back == [(1, original.clone())], "{piece} {chunk}");
        }
    }

    #[test]
    fn mixed_streams_and_refused_parts_stay_intact() {
        let (a, b) = (message(), vec![9; 20_000]);
        let (fa, fb) = (frames(&a, 0, 500), frames(&b, 3, 700));
        let mut mixed = Vec::new();
        let (mut fa, mut fb) = (fa.chunks(509), fb.chunks(709));
        loop {
            let (x, y) = (fa.next(), fb.next());
            if x.is_none() && y.is_none() {
                break;
            }
            mixed.extend_from_slice(x.unwrap_or_default());
            mixed.extend_from_slice(y.unwrap_or_default());
        }
        let mut out = Packer::default().read(&mixed, |_| false);
        out = messages(&out)
            .into_iter()
            .fold(Vec::new(), |mut all, (stream, m)| {
                assert!(m == if stream == 0 { a.clone() } else { b.clone() });
                all.push(stream);
                all
            });
        out.sort();
        assert_eq!(out, [0, 3]);
    }

    #[test]
    fn forged_references_mean_nothing() {
        let part = Part {
            kind: Kind::Icon,
            id: "a".repeat(64),
            file: vec![],
        };
        let mut forged = vec![1, 2, 3];
        write_reference(&mut forged, &part, 100);
        for chunk in [1, 5, 1000] {
            let (out, _) = pack(&frames(&forged, 1, 50), chunk);
            let message = &messages(&out)[0].1;
            assert_eq!(message.len(), forged.len());
            assert!(!message.windows(MARKER.len()).any(|w| w == MARKER));
        }
        // Unknown ids from a browser stay plain bytes.
        let steps = Unpacker::default()
            .read(&frames(&forged, 1, 8000), &HashSet::new())
            .unwrap();
        assert!(steps.iter().all(|s| matches!(s.content, Content::Bytes(_))));
        let bytes = unpack(&frames(&forged, 1, 20), 9, &Files::new());
        assert!(messages(&bytes) == [(1, forged)]);
    }

    #[test]
    fn damaged_frames() {
        let mut data = frames(&[1, 2, 3], 1, 10);
        let good = data.len();
        data.extend([200, 200, 200, 1, 2, 3, 4]);
        for chunk in 1..data.len() {
            let (out, _) = pack(&data, chunk);
            assert_eq!(out, data, "{chunk}");
        }
        assert!(
            Unpacker::default()
                .read(&data[good..], &HashSet::new())
                .is_none()
        );
        // Pseudo-random contents inside valid frames.
        let mut seed = 7u32;
        for size in 0..600 {
            let bytes: Vec<u8> = (0..size)
                .map(|_| {
                    seed = seed.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
                    [14, 0, 1, b'i', b'b', b'H', 6, b'0'][(seed >> 29) as usize]
                })
                .collect();
            let data = frames(&bytes, 2, 64);
            let (out, files) = pack(&data, 11);
            if size > 0 && !bytes.windows(MARKER.len()).any(|w| w == MARKER) {
                assert!(messages(&unpack(&out, 13, &files)) == [(2, bytes)]);
            }
        }
    }
}
