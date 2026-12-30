//! Packed items carry their own icon, texture and mesh as thousands of small values.
//! This turns each of those into one compact file, and back into the same values.

use sha2::{Digest, Sha256};

/// Fewer values than this aren't worth a separate file.
pub const MIN_ENTRIES: usize = 32;
/// The game can't count further than this.
const MAX_INDEX: usize = i16::MAX as usize;
const MAX_IMAGE_SIDE: u32 = 1024;
const MESH_MAGIC: &[u8; 4] = b"HAM1";

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Kind {
    Icon = 0,
    Texture = 1,
    Mesh = 2,
}

impl Kind {
    pub fn from_byte(byte: u8) -> Option<Self> {
        [Kind::Icon, Kind::Texture, Kind::Mesh]
            .into_iter()
            .find(|k| *k as u8 == byte)
    }

    pub fn extension(self) -> &'static str {
        match self {
            Kind::Icon | Kind::Texture => "png",
            Kind::Mesh => "mesh",
        }
    }
}

/// Which value of a part a key refers to.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Slot {
    Counter(usize),
    Value(usize, usize),
}

const ICON: (&[&str], &[&str]) = (&["n_img_bts"], &["ib"]);
const TEXTURE: (&[&str], &[&str]) = (&["n_tex_bts"], &["Tb"]);
const MESH: (&[&str], &[&str]) = (
    &[
        "n_mesh_verts",
        "n_mesh_tris",
        "n_mesh_normals",
        "n_mesh_uvs",
    ],
    &[
        "mesh_vX", "mesh_vY", "mesh_vZ", "mesh_tri", "mesh_nX", "mesh_nY", "mesh_nZ", "mesh_uX",
        "mesh_uY",
    ],
);
/// The order the game writes a mesh in: a counter, then these values side by side.
const MESH_ORDER: [&[usize]; 4] = [&[0, 1, 2], &[3], &[4, 5, 6], &[7, 8]];

fn names(kind: Kind) -> (&'static [&'static str], &'static [&'static str]) {
    match kind {
        Kind::Icon => ICON,
        Kind::Texture => TEXTURE,
        Kind::Mesh => MESH,
    }
}

fn parse_key(key: &str) -> Option<(Kind, Slot)> {
    for kind in [Kind::Icon, Kind::Texture, Kind::Mesh] {
        let (counters, values) = names(kind);
        if let Some(i) = counters.iter().position(|name| *name == key) {
            return Some((kind, Slot::Counter(i)));
        }
        for (i, prefix) in values.iter().enumerate() {
            let Some(digits) = key.strip_prefix(prefix) else {
                continue;
            };
            let plain = digits.bytes().all(|b| b.is_ascii_digit())
                && (digits == "0" || !digits.starts_with('0'));
            return match digits.parse() {
                Ok(index) if plain && index < MAX_INDEX => Some((kind, Slot::Value(i, index))),
                _ => None,
            };
        }
    }
    None
}

pub enum Parsed {
    /// One key and value, and how many bytes they take.
    Entry(Entry, usize),
    /// Can't tell until more data arrives.
    Incomplete,
    Other,
}

#[derive(Clone, Copy)]
pub struct Entry {
    kind: Kind,
    slot: Slot,
    value: i32,
}

/// Reads one key and value at the start of `data`.
pub fn parse_entry(data: &[u8]) -> Parsed {
    const LENGTHS: std::ops::RangeInclusive<usize> = 6..=28;
    let Some(length) = data.first().map(|l| *l as usize) else {
        return Parsed::Incomplete;
    };
    if !LENGTHS.contains(&length) || length % 2 != 0 || data.get(1).is_some_and(|b| *b != 0) {
        return Parsed::Other;
    }
    if data.get(2).is_some_and(|c| !b"inTm".contains(c)) || data.get(3).is_some_and(|b| *b != 0) {
        return Parsed::Other;
    }
    let total = 2 + length + 4;
    if data.len() < total {
        return Parsed::Incomplete;
    }
    let mut key = [0u8; 14];
    for (i, unit) in data[2..2 + length].as_chunks::<2>().0.iter().enumerate() {
        if unit[1] != 0 || !unit[0].is_ascii() {
            return Parsed::Other;
        }
        key[i] = unit[0];
    }
    let Some((kind, slot)) = std::str::from_utf8(&key[..length / 2])
        .ok()
        .and_then(parse_key)
    else {
        return Parsed::Other;
    };
    let v = &data[2 + length..total];
    let value = i32::from_le_bytes([v[0], v[1], v[2], v[3]]);
    Parsed::Entry(Entry { kind, slot, value }, total)
}

/// Collects entries of one part.
pub struct Builder {
    kind: Kind,
    counters: Vec<i32>,
    values: Vec<Vec<i32>>,
    pub entries: usize,
}

impl Builder {
    pub fn new(first: Entry) -> Self {
        let (counters, values) = names(first.kind);
        let mut builder = Self {
            kind: first.kind,
            counters: vec![0; counters.len()],
            values: vec![Vec::new(); values.len()],
            entries: 0,
        };
        builder.add(first);
        builder
    }

    /// Returns false if the entry belongs to something else.
    pub fn add(&mut self, entry: Entry) -> bool {
        if entry.kind != self.kind || self.entries >= MAX_INDEX {
            return false;
        }
        match entry.slot {
            Slot::Counter(i) => self.counters[i] = entry.value,
            Slot::Value(i, index) => {
                let values = &mut self.values[i];
                if values.len() <= index {
                    values.resize(index + 1, 0);
                }
                values[index] = entry.value;
            }
        }
        self.entries += 1;
        true
    }

    /// `None` if this isn't a complete, valid part. It should then be sent as it was.
    pub fn finish(mut self) -> Option<Part> {
        if self.entries < MIN_ENTRIES {
            return None;
        }
        for values in &mut self.values {
            while values.last() == Some(&0) {
                values.pop();
            }
        }
        let file = match self.kind {
            Kind::Icon | Kind::Texture => {
                let length = usize::try_from(self.counters[0]).ok()?;
                let values = &self.values[0];
                if length > MAX_INDEX * 4 || values.len() > length.div_ceil(4) {
                    return None;
                }
                let mut bytes: Vec<u8> = values.iter().flat_map(|v| v.to_le_bytes()).collect();
                if bytes.iter().skip(length).any(|b| *b != 0) {
                    return None;
                }
                bytes.resize(length, 0);
                is_safe_png(&bytes).then_some(bytes)?
            }
            Kind::Mesh => {
                let mut bytes = MESH_MAGIC.to_vec();
                bytes.extend(self.counters.iter().flat_map(|c| c.to_le_bytes()));
                for values in &self.values {
                    bytes.extend((values.len() as u32).to_le_bytes());
                    for value in values {
                        write_varint(&mut bytes, ((value << 1) ^ (value >> 31)) as u32);
                    }
                }
                bytes
            }
        };
        Some(Part {
            kind: self.kind,
            id: id_of(&file),
            file,
        })
    }
}

pub struct Part {
    pub kind: Kind,
    pub id: String,
    pub file: Vec<u8>,
}

fn id_of(file: &[u8]) -> String {
    Sha256::digest(file)
        .iter()
        .map(|b| format!("{b:02x}"))
        .collect()
}

/// Turns a stored file back into the game's keys and values. Also returns how many there are.
pub fn unpack(kind: Kind, file: &[u8]) -> Option<(Vec<u8>, usize)> {
    let (counter_names, value_names) = names(kind);
    let mut out = Vec::new();
    let mut entries = 0;
    let mut put = |name: &str, index: Option<usize>, value: i32| {
        if value == 0 {
            return; // the game leaves these out
        }
        let key = index.map_or_else(|| name.to_string(), |i| format!("{name}{i}"));
        out.extend((key.len() as i16 * 2).to_le_bytes());
        out.extend(key.bytes().flat_map(|b| [b, 0]));
        out.extend(value.to_le_bytes());
        entries += 1;
    };
    match kind {
        Kind::Icon | Kind::Texture => {
            put(counter_names[0], None, i32::try_from(file.len()).ok()?);
            for (i, chunk) in file.chunks(4).enumerate() {
                let mut value = [0; 4];
                value[..chunk.len()].copy_from_slice(chunk);
                put(value_names[0], Some(i), i32::from_le_bytes(value));
            }
        }
        Kind::Mesh => {
            let mut rest = file.strip_prefix(MESH_MAGIC)?;
            let mut counters = [0; 4];
            for counter in &mut counters {
                *counter = read_i32(&mut rest)?;
            }
            let mut values: Vec<Vec<i32>> = Vec::new();
            for _ in value_names {
                let length = usize::try_from(read_i32(&mut rest)?).ok()?;
                if length > MAX_INDEX {
                    return None;
                }
                let mut list = Vec::with_capacity(length);
                for _ in 0..length {
                    let v = read_varint(&mut rest)?;
                    list.push((v >> 1) as i32 ^ -((v & 1) as i32));
                }
                values.push(list);
            }
            for (section, families) in MESH_ORDER.iter().enumerate() {
                put(counter_names[section], None, counters[section]);
                let length = families.iter().map(|f| values[*f].len()).max()?;
                for i in 0..length {
                    for f in *families {
                        put(
                            value_names[*f],
                            Some(i),
                            values[*f].get(i).copied().unwrap_or(0),
                        );
                    }
                }
            }
        }
    }
    Some((out, entries))
}

fn read_i32(rest: &mut &[u8]) -> Option<i32> {
    let (bytes, after) = rest.split_first_chunk::<4>()?;
    *rest = after;
    Some(i32::from_le_bytes(*bytes))
}

fn write_varint(out: &mut Vec<u8>, mut value: u32) {
    while value >= 0x80 {
        out.push(value as u8 | 0x80);
        value >>= 7;
    }
    out.push(value as u8);
}

fn read_varint(rest: &mut &[u8]) -> Option<u32> {
    let mut value = 0;
    for shift in (0..35).step_by(7) {
        let (byte, after) = rest.split_first()?;
        *rest = after;
        value |= ((byte & 0x7f) as u32) << shift;
        if byte & 0x80 == 0 {
            return Some(value);
        }
    }
    None
}

/// Players' images end up on our domain, so only store well-formed PNGs of a sensible
/// size with nothing hidden after them.
fn is_safe_png(file: &[u8]) -> bool {
    let Some(mut rest) = file.strip_prefix(b"\x89PNG\r\n\x1a\n") else {
        return false;
    };
    let mut first = true;
    loop {
        let Some((length, after)) = rest.split_first_chunk::<4>() else {
            return false;
        };
        let length = u32::from_be_bytes(*length) as usize;
        let Some((chunk, after)) = after.split_at_checked(length.saturating_add(4)) else {
            return false;
        };
        let Some((crc, after)) = after.split_first_chunk::<4>() else {
            return false;
        };
        if crc32(chunk) != u32::from_be_bytes(*crc) {
            return false;
        }
        let (name, data) = chunk.split_at(4);
        if first {
            let side = |at: usize| {
                let bytes = data.get(at..at + 4)?.try_into().ok()?;
                Some(u32::from_be_bytes(bytes)).filter(|s| (1..=MAX_IMAGE_SIDE).contains(s))
            };
            if name != b"IHDR" || side(0).is_none() || side(4).is_none() {
                return false;
            }
            first = false;
        }
        if name == b"IEND" {
            return after.is_empty();
        }
        rest = after;
    }
}

pub(crate) fn crc32(data: &[u8]) -> u32 {
    !data.iter().fold(!0u32, |crc, byte| {
        (0..8).fold(crc ^ *byte as u32, |c, _| {
            (c >> 1) ^ (0xedb8_8320 & (c & 1).wrapping_neg())
        })
    })
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;

    /// A valid PNG whose image data is `size` bytes of noise.
    pub fn png(size: usize) -> Vec<u8> {
        let mut out = b"\x89PNG\r\n\x1a\n".to_vec();
        let mut header = 64u32.to_be_bytes().to_vec();
        header.extend(64u32.to_be_bytes());
        header.extend([8, 6, 0, 0, 0]);
        let noise: Vec<u8> = (0..size).map(|i| (i * 37 + i / 7) as u8).collect();
        for (name, data) in [(b"IHDR", &header), (b"IDAT", &noise), (b"IEND", &vec![])] {
            out.extend((data.len() as u32).to_be_bytes());
            let mut chunk = name.to_vec();
            chunk.extend(data);
            out.extend(&chunk);
            out.extend(crc32(&chunk).to_be_bytes());
        }
        out
    }

    pub fn entry(key: &str, value: i32) -> Vec<u8> {
        let mut out = (key.len() as i16 * 2).to_le_bytes().to_vec();
        out.extend(key.bytes().flat_map(|b| [b, 0]));
        out.extend(value.to_le_bytes());
        out
    }

    /// The same way the game's SaveCustomItemMesh writes it.
    pub fn mesh_entries() -> Vec<u8> {
        let mut out = Vec::new();
        let mut put = |key: String, value: i32| {
            if value != 0 {
                out.extend(entry(&key, value));
            }
        };
        put("n_mesh_verts".into(), 50);
        for i in 0..50 {
            for (n, axis) in ["X", "Y", "Z"].iter().enumerate() {
                put(format!("mesh_v{axis}{i}"), (i * 7 - 100) * (n as i32 - 1));
            }
        }
        put("n_mesh_tris".into(), 90);
        (0..90).for_each(|i| put(format!("mesh_tri{i}"), i % 50));
        put("n_mesh_normals".into(), 50);
        for i in 0..50 {
            put(format!("mesh_nX{i}"), 100);
            put(format!("mesh_nY{i}"), -100);
            put(format!("mesh_nZ{i}"), i - 25);
        }
        put("n_mesh_uvs".into(), 50);
        for i in 0..50 {
            put(format!("mesh_uX{i}"), i * 2);
            put(format!("mesh_uY{i}"), i32::MIN + i);
        }
        out
    }

    fn build(mut data: &[u8]) -> Option<Part> {
        let mut builder: Option<Builder> = None;
        while !data.is_empty() {
            let Parsed::Entry(entry, length) = parse_entry(data) else {
                panic!("not an entry");
            };
            match &mut builder {
                Some(b) => assert!(b.add(entry)),
                None => builder = Some(Builder::new(entry)),
            }
            data = &data[length..];
        }
        builder.unwrap().finish()
    }

    #[test]
    fn images_survive_the_round_trip() {
        for size in [200, 201, 202, 203, 40_000] {
            let file = png(size);
            for kind in [Kind::Icon, Kind::Texture] {
                let (entries, count) = unpack(kind, &file).unwrap();
                let part = build(&entries).unwrap();
                assert!(part.kind == kind && part.file == file);
                assert!(count > size / 5);
            }
        }
    }

    #[test]
    fn meshes_survive_the_round_trip() {
        let original = mesh_entries();
        let part = build(&original).unwrap();
        assert!(part.file.len() * 8 < original.len());
        assert!(unpack(Kind::Mesh, &part.file).unwrap().0 == original);
        for end in 0..part.file.len() {
            assert!(unpack(Kind::Mesh, &part.file[..end]).is_none());
        }
    }

    #[test]
    fn unsafe_images_are_not_stored() {
        let good = png(500);
        assert!(is_safe_png(&good));
        let mut trailing = good.clone();
        trailing.extend(b"<script>");
        let mut damaged = good.clone();
        damaged[60] ^= 1;
        let mut huge = good.clone();
        huge[16..20].copy_from_slice(&50_000u32.to_be_bytes());
        let crc = crc32(&huge[12..29]).to_be_bytes();
        huge[29..33].copy_from_slice(&crc);
        for bad in [&trailing, &damaged, &huge, &good[..good.len() - 1].to_vec()] {
            assert!(!is_safe_png(bad));
            assert!(build(&unpack(Kind::Icon, bad).unwrap().0).is_none());
        }
    }

    #[test]
    fn only_exact_keys_match() {
        for key in [
            "ib",
            "ib01",
            "ibx",
            "Tb99999",
            "mesh_vW1",
            "ib-1",
            "n_img_btsx",
            "item_id",
        ] {
            assert!(
                !matches!(parse_entry(&entry(key, 1)), Parsed::Entry(..)),
                "{key}"
            );
        }
    }
}
