using System.Buffers.Binary;
using System.Text;
using AssetRipper.TextureDecoder.Astc;
using AssetRipper.TextureDecoder.Etc;
using AssetRipper.TextureDecoder.Rgb.Formats;

// Some things in Android's bundles don't work in browsers, so this makes them again:
// - Models that have their points in a separate part, which the game doesn't read well there. They would look torn.
// - Textures in formats that only phones can show. They would be black.
// - Shaders without a version for browsers. They only get a mark here, and the game replaces them. See ModShaders.cs.
static class GameAssets
{
	// Unity's numbers for them.
	const int Texture = 28, Model = 43, Shader = 48, Cubemap = 89;

	// Each new object, and where the list of objects says where the old one is. Other versions of Unity save them differently.
	public static List<(int Entry, byte[] Object)> Change(Span<byte> data, int start, Func<string, int> findPart)
	{
		var found = new List<(int, byte[])>();
		if (BinaryPrimitives.ReadUInt32BigEndian(data[(start + 8)..]) != 22 || data[start + 16] != 0) return found;
		long objects = start + BinaryPrimitives.ReadInt64BigEndian(data[(start + 32)..]);
		int at = start + 48;
		if (!data[at..].StartsWith("2021.3."u8)) return found;
		while (data[at++] != 0) { }
		at += 4;
		bool described = data[at++] != 0;
		var types = new int[I32(data, ref at)];
		for (int t = 0; t < types.Length; t++)
		{
			types[t] = I32(data, ref at); at += 3 + (types[t] == 114 ? 32 : 16);
			if (!described) continue;
			int nodes = I32(data, ref at), names = I32(data, ref at); at += nodes * 32 + names;
			int needs = I32(data, ref at); at += needs * 4;
		}
		for (int count = I32(data, ref at); count > 0; count--)
		{
			at = start + (at - start + 3 & ~3);
			int entry = at + 8;
			long place = objects + BinaryPrimitives.ReadInt64LittleEndian(data[entry..]);
			int size = BinaryPrimitives.ReadInt32LittleEndian(data[(entry + 8)..]), type = BinaryPrimitives.ReadInt32LittleEndian(data[(entry + 12)..]);
			at += 24;
			var old = data.Slice((int)place, size);
			if (types[type] == Shader && !ForBrowsers(old)) MarkShader(old);
			var made = types[type] switch { Model => ChangeModel(data, old, findPart), Texture or Cubemap => ChangeTexture(data, old, findPart), _ => null };
			if (made != null) found.Add((entry, made));
		}
		return found;
	}

	// Whether a shader has a version for OpenGL ES 3, which is what browsers use. Most mods only have the one for OpenGL ES 2.
	// Its versions are listed after a long description of it: their kinds, then where each starts, its size, and its size unpacked.
	static bool ForBrowsers(ReadOnlySpan<byte> shader)
	{
		const int Es3 = 9;
		for (int start = 0; start + 8 <= shader.Length; start += 4)
		{
			int at = start, count = I32(shader, ref at);
			if (count is < 1 or > 8 || at + count * 4 > shader.Length) continue;
			bool found = false, list = true;
			for (int i = 0; i < count; i++)
			{
				int kind = I32(shader, ref at);
				found |= kind == Es3; list &= kind is >= 0 and < 32;
			}
			for (int part = 0; list && part < 3; part++)
			{
				list = at + 4 <= shader.Length && I32(shader, ref at) == count;
				for (int i = 0; list && i < count; i++)
				{
					int pieces = at + 4 <= shader.Length ? I32(shader, ref at) : 0;
					list = pieces > 0 && pieces <= (shader.Length - at) / 4;
					for (; list && pieces > 0; pieces--) { int value = I32(shader, ref at); list = part == 0 ? value >= 0 : value > 0; }
				}
			}
			if (list && at + 4 <= shader.Length && I32(shader, ref at) is > 0 and var size && size <= shader.Length - at) return found;
		}
		return false;
	}

	// Changes the first letter of the first description, which nothing in a game uses.
	static void MarkShader(Span<byte> shader)
	{
		int at = 0;
		Skip(shader, ref at, 1); // name, which is empty
		for (int properties = I32(shader, ref at); properties > 0; properties--)
		{
			Skip(shader, ref at, 1);
			if (BinaryPrimitives.ReadInt32LittleEndian(shader[at..]) > 0) { shader[at + 4] = 1; return; }
			Skip(shader, ref at, 1);
			for (int attributes = I32(shader, ref at); attributes > 0; attributes--) Skip(shader, ref at, 1);
			at += 24; Skip(shader, ref at, 1); at += 4; // values
		}
	}

	// What an object has in a separate part: the place, the size and the file, which are its value at "at".
	static ReadOnlySpan<byte> Separate(ReadOnlySpan<byte> data, ReadOnlySpan<byte> from, int at, Func<string, int> findPart)
	{
		int place = (int)BinaryPrimitives.ReadInt64LittleEndian(from[at..]); at += 8;
		int size = I32(from, ref at), length = I32(from, ref at);
		if (size <= 0) return default;
		string file = Encoding.UTF8.GetString(from.Slice(at, length));
		int part = findPart(file[(file.LastIndexOf('/') + 1)..]);
		return part < 0 ? default : data.Slice(part + place, size);
	}

	static byte[] ChangeModel(ReadOnlySpan<byte> data, ReadOnlySpan<byte> model, Func<string, int> findPart)
	{
		// The last value says where the points are.
		int info = model.LastIndexOf("archive:/"u8) - 16;
		if (info < 0) return null;
		var points = Separate(data, model, info, findPart);
		if (points.IsEmpty) return null;

		int at = 0;
		Skip(model, ref at, 1); // name
		Skip(model, ref at, 48); // parts
		Skip(model, ref at, 40); Skip(model, ref at, 12); // blend shapes
		for (int channels = I32(model, ref at); channels > 0; channels--) { Skip(model, ref at, 1); at += 12; }
		Skip(model, ref at, 4);
		Skip(model, ref at, 64); Skip(model, ref at, 4); at += 4; Skip(model, ref at, 24); Skip(model, ref at, 4); // bones
		at += 8; // settings
		Skip(model, ref at, 1); // triangles
		at += 4; Skip(model, ref at, 4); // what each point has
		if (I32(model, ref at) != 0) return null;

		return Join(model[..(at - 4)], points, model[at..info]);
	}

	static byte[] ChangeTexture(ReadOnlySpan<byte> data, ReadOnlySpan<byte> texture, Func<string, int> findPart)
	{
		int at = 0;
		Skip(texture, ref at, 1); // name
		at += 8;
		int width = I32(texture, ref at), height = I32(texture, ref at), sizeAt = at; at += 8;
		int formatAt = at, format = I32(texture, ref at), levels = I32(texture, ref at); at += 8;
		int pictures = I32(texture, ref at); at += 4 + 24 + 8;
		Skip(texture, ref at, 1);
		if (!CanRead(format)) return null;

		int start = at, length = I32(texture, ref at), info = at + length + 3 & ~3;
		var pixels = length > 0 ? texture.Slice(at, length) : Separate(data, texture, info, findPart);
		if (pixels.IsEmpty) return null;
		int end = info + 12, path = I32(texture, ref end); end = end + path + 3 & ~3;

		int size = 0; for (int level = 0; level < levels; level++) size += Side(width, level) * Side(height, level) * 4;
		var made = new byte[size * pictures]; // a cubemap has 6
		for (int picture = 0; picture < pictures; picture++)
		{
			int from = pixels.Length / pictures * picture, to = size * picture;
			for (int level = 0; level < levels; level++)
			{
				int w = Side(width, level), h = Side(height, level);
				from += Read(format, pixels[from..], w, h, made.AsSpan(to, w * h * 4)); to += w * h * 4;
			}
		}
		var changed = Join(texture[..start], made, texture[end..], true);
		BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(sizeAt), size);
		BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(formatAt), 4); // RGBA32
		return changed;
	}

	static int Side(int side, int level) => Math.Max(1, side >> level);

	// Unity's numbers for ETC, ETC2 and ASTC.
	static bool CanRead(int format) => format is 34 or >= 45 and <= 59;

	static int Read(int format, ReadOnlySpan<byte> from, int width, int height, Span<byte> to)
	{
		if (format >= 48)
		{
			int block = ((ReadOnlySpan<int>)[4, 5, 6, 8, 10, 12])[(format - 48) % 6];
			return AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>(from, width, height, block, block, to);
		}
		return format switch
		{
			34 => EtcDecoder.DecompressETC<ColorRGBA<byte>, byte>(from, width, height, to),
			45 => EtcDecoder.DecompressETC2<ColorRGBA<byte>, byte>(from, width, height, to),
			46 => EtcDecoder.DecompressETC2A1<ColorRGBA<byte>, byte>(from, width, height, to),
			_ => EtcDecoder.DecompressETC2A8<ColorRGBA<byte>, byte>(from, width, height, to),
		};
	}

	// An object with these values inside. "Nothing in a separate part" is 16 zeros, which come before or after the rest.
	static byte[] Join(ReadOnlySpan<byte> before, ReadOnlySpan<byte> values, ReadOnlySpan<byte> after, bool zerosFirst = false)
	{
		int next = before.Length + 4 + (values.Length + 3 & ~3);
		var made = new byte[next + after.Length + 16];
		before.CopyTo(made);
		BinaryPrimitives.WriteInt32LittleEndian(made.AsSpan(before.Length), values.Length);
		values.CopyTo(made.AsSpan(before.Length + 4));
		after.CopyTo(made.AsSpan(zerosFirst ? next + 16 : next));
		return made;
	}

	static int I32(ReadOnlySpan<byte> from, ref int at) { at += 4; return BinaryPrimitives.ReadInt32LittleEndian(from[(at - 4)..]); }
	static void Skip(ReadOnlySpan<byte> from, ref int at, int each) { int count = I32(from, ref at); at = at + count * each + 3 & ~3; }
}
