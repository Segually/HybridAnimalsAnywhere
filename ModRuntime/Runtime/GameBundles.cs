using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using SevenZip.Compression.LZMA;

// Mods bring asset bundles made for Android. The game in a browser doesn't accept those, although they are almost the
// same as its own, so this changes them while they load.
static class GameBundles
{
	delegate IntPtr FromMemory(IntPtr file, uint crc);
	delegate IntPtr FromFile(IntPtr path, uint crc, ulong offset);
	delegate IntPtr FromStream(IntPtr stream, uint crc, uint buffer);

	// The game looks these up by name when it first needs them, so they have to be replaced before.
	public static void Start()
	{
		foreach (string async in new[] { "", "Async" })
		{
			var memory = Replace<FromMemory>($"LoadFromMemory{async}_Internal(System.Byte[],System.UInt32)", original => (file, crc) =>
			{
				byte[] before = Bytes(file), after = before == null ? null : Convert(before);
				return after == before ? original(file, crc) : original(GameBytes(after), 0);
			});
			// Files of mods are only in .NET's memory.
			Replace<FromFile>($"LoadFromFile{async}_Internal(System.String,System.UInt32,System.UInt64)", original => (path, crc, offset) =>
			{
				string name = IL2CPP.Il2CppStringToManaged(path);
				return File.Exists(name) ? memory(GameBytes(File.ReadAllBytes(name)[(int)offset..]), crc) : original(path, crc, offset);
			});
			Replace<FromStream>($"LoadFromStream{async}Internal(System.IO.Stream,System.UInt32,System.UInt32)", _ => (stream, crc, _) => memory(ReadAll(stream), crc));
		}
	}

	static readonly List<Delegate> replaced = new(); // the game keeps only their addresses

	static T Replace<T>(string name, Func<T, T> make) where T : Delegate
	{
		name = "UnityEngine.AssetBundle::" + name;
		IntPtr original = IL2CPP.il2cpp_resolve_icall(name);
		if (original == IntPtr.Zero) return null;
		var ours = make(Marshal.GetDelegateForFunctionPointer<T>(original)); replaced.Add(ours);
		// The game asks for the whole name, and mods often for the part before the values.
		foreach (string called in new[] { name, name[..name.IndexOf('(')] })
			IL2CPP.il2cpp_add_internal_call(Marshal.StringToCoTaskMemUTF8(called), Marshal.GetFunctionPointerForDelegate(ours));
		return ours;
	}

	const int ArrayStart = 16; // what the game has before an array's values
	static byte[] Bytes(IntPtr array)
	{
		if (array == IntPtr.Zero) return null;
		var bytes = new byte[IL2CPP.il2cpp_array_length(array)]; Marshal.Copy(array + ArrayStart, bytes, 0, bytes.Length);
		return bytes;
	}

	static IntPtr GameBytes(byte[] bytes)
	{
		IntPtr array = IL2CPP.il2cpp_array_new(IL2CPP.GetIl2CppClass("mscorlib.dll", "System", "Byte"), (ulong)bytes.Length);
		Marshal.Copy(bytes, 0, array + ArrayStart, bytes.Length);
		return array;
	}

	static unsafe IntPtr ReadAll(IntPtr stream)
	{
		IntPtr type = IL2CPP.il2cpp_object_get_class(stream);
		IntPtr Call(string name, int count, void** values)
		{
			IntPtr error = IntPtr.Zero, method = IL2CPP.il2cpp_object_get_virtual_method(stream, IL2CPP.il2cpp_class_get_method_from_name(type, name, count));
			IntPtr result = GameMethods.Invoke(method, stream, values, ref error);
			Il2CppException.RaiseExceptionIfNecessary(error);
			return IL2CPP.il2cpp_object_unbox(result);
		}
		int length = (int)*(long*)Call("get_Length", 0, null);
		IntPtr all = GameBytes(new byte[length]);
		for (int at = 0, read; at < length; at += read)
		{
			int left = length - at; void** values = stackalloc void*[] { (void*)all, &at, &left };
			if ((read = *(int*)Call("Read", 3, values)) <= 0) break;
		}
		return all;
	}

	const int Browser = 20; // Unity's number for WebGL

	// Gives the same array back if the game can already load it.
	static byte[] Convert(byte[] file)
	{
		try { return Change(file); }
		catch (Exception e) { Mods.Log.LogError($"An asset bundle could not be changed for browsers: {e}"); return file; }
	}

	static byte[] Change(byte[] file)
	{
		if (!file.AsSpan().StartsWith("UnityFS\0"u8)) return file;
		int at = 8; uint format = U32(file, ref at);
		while (file[at++] != 0) { } while (file[at++] != 0) { }
		int sizes = at; at += 8;
		int packedInfo = (int)U32(file, ref at), infoSize = (int)U32(file, ref at); uint flags = U32(file, ref at);
		if (format >= 7) at = at + 15 & ~15;
		int infoAt = (flags & 0x80) != 0 ? file.Length - packedInfo : at;
		if ((flags & 0x80) == 0) at += packedInfo;
		if ((flags & 0x200) != 0) at = at + 15 & ~15;
		byte[] info = Unpack(file.AsSpan(infoAt, packedInfo), infoSize, flags);

		int i = 16; var blocks = new (int Size, int Packed, uint Flags, int At)[U32(info, ref i)];
		for (int b = 0; b < blocks.Length; b++)
		{
			blocks[b] = ((int)U32(info, ref i), (int)U32(info, ref i), BinaryPrimitives.ReadUInt16BigEndian(info.AsSpan(i)), at);
			i += 2; at += blocks[b].Packed;
		}
		int nodes = i; uint count = U32(info, ref i);
		var assets = new List<int>();
		for (uint n = 0; n < count; n++)
		{
			long start = BinaryPrimitives.ReadInt64BigEndian(info.AsSpan(i)); i += 16;
			if ((U32(info, ref i) & 4) != 0) assets.Add((int)start);
			while (info[i++] != 0) { }
		}
		if (assets.Count == 0) return file;

		const int Lzma = 1;
		if (assets[0] == 0 && blocks[0].Size > 256 && blocks.All(b => (b.Flags & 63) != Lzma))
		{
			var first = Unpack(file.AsSpan(blocks[0].At, blocks[0].Packed), blocks[0].Size, blocks[0].Flags);
			if (Target(first, 0).Platform == Browser) return file;
		}

		// The new one is the same, but not packed: a block with everything.
		var data = new byte[blocks.Sum(b => b.Size)]; int to = 0;
		foreach (var b in blocks) { Unpack(file.AsSpan(b.At, b.Packed), b.Size, b.Flags).CopyTo(data, to); to += b.Size; }
		foreach (int asset in assets)
		{
			var (place, little, _) = Target(data, asset);
			if (little) BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(place), Browser); else BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(place), Browser);
		}
		var made = new MemoryStream();
		void Write(long value, int size) { for (int shift = (size - 1) * 8; shift >= 0; shift -= 8) made.WriteByte((byte)(value >> shift)); }
		int newInfo = 16 + 4 + 10 + (info.Length - nodes);
		made.Write(file, 0, sizes); Write(0, 8); Write(newInfo, 4); Write(newInfo, 4); Write(0x40 | flags & 0x200, 4);
		if (format >= 7) while (made.Length % 16 != 0) made.WriteByte(0);
		made.Write(info, 0, 16); Write(1, 4); Write(data.Length, 4); Write(data.Length, 4); Write(0, 2);
		made.Write(info, nodes, info.Length - nodes);
		if ((flags & 0x200) != 0) while (made.Length % 16 != 0) made.WriteByte(0);
		made.Write(data);
		made.Position = sizes; Write(made.Length, 8);
		return made.ToArray();
	}

	static uint U32(byte[] from, ref int at) { at += 4; return BinaryPrimitives.ReadUInt32BigEndian(from.AsSpan(at - 4)); }

	// Where a file with assets says which platform it is for.
	static (int Place, bool Little, int Platform) Target(byte[] data, int start)
	{
		int at = start + 8; uint version = U32(data, ref at);
		bool little = data[start + 16] == 0;
		at = start + (version >= 22 ? 48 : 20);
		while (data[at++] != 0) { }
		return (at, little, little ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at)));
	}

	static byte[] Unpack(ReadOnlySpan<byte> packed, int size, uint flags)
	{
		switch (flags & 63)
		{
			case 0: return packed.ToArray();
			case 1:
				var decoder = new Decoder(); decoder.SetDecoderProperties(packed[..5].ToArray());
				var unpacked = new MemoryStream(size);
				decoder.Code(new MemoryStream(packed[5..].ToArray()), unpacked, packed.Length - 5, size, null);
				return unpacked.ToArray();
			case 2 or 3: return UnpackLz4(packed, size);
			default: throw new NotSupportedException($"Unknown compression {flags & 63}.");
		}
	}

	static byte[] UnpackLz4(ReadOnlySpan<byte> from, int size)
	{
		var to = new byte[size]; int at = 0, end = 0;
		int Length(ReadOnlySpan<byte> from, int length) { if (length == 15) { byte more; do length += more = from[at++]; while (more == 255); } return length; }
		while (true)
		{
			int token = from[at++], length = Length(from, token >> 4);
			from.Slice(at, length).CopyTo(to.AsSpan(end)); at += length; end += length;
			if (at >= from.Length) return to;
			int back = from[at] | from[at + 1] << 8; at += 2;
			length = Length(from, token & 15) + 4;
			if (back >= length) { to.AsSpan(end - back, length).CopyTo(to.AsSpan(end)); end += length; }
			else for (; length > 0; length--, end++) to[end] = to[end - back];
		}
	}
}
