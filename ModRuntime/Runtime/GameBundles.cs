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
	delegate IntPtr Load(IntPtr bundle, IntPtr name, IntPtr type);
	delegate IntPtr GetBundle(IntPtr request);

	// The game looks these up by name when it first needs them, so they have to be replaced before.
	public static void Start()
	{
		foreach (string async in new[] { "", "Async" })
		{
			var memory = Replace<FromMemory>($"LoadFromMemory{async}_Internal(System.Byte[],System.UInt32)", original => (file, crc) =>
			{
				IntPtr changed = Convert(file);
				return changed == file ? original(file, crc) : Remember(original(changed, 0));
			});
			// Files of mods are only in .NET's memory.
			Replace<FromFile>($"LoadFromFile{async}_Internal(System.String,System.UInt32,System.UInt64)", original => (path, crc, offset) =>
			{
				string name = IL2CPP.Il2CppStringToManaged(path);
				return File.Exists(name) ? memory(GameBytes(File.ReadAllBytes(name).AsSpan((int)offset)), crc) : original(path, crc, offset);
			});
			Replace<FromStream>($"LoadFromStream{async}Internal(System.IO.Stream,System.UInt32,System.UInt32)", _ => (stream, crc, _) => memory(ReadAll(stream), crc));
		}
		Replace<GetBundle>("get_assetBundle()", original => request => fromMods.Contains(Native(request)) ? Remember(original(request)) : original(request), "AssetBundleCreateRequest");

		// Android's bundles have their textures in a separate part, which the game reads in the background. That never
		// finishes in a browser, and everything else waits for it. So load the asset at once, and the request finds it there.
		foreach (string kind in new[] { "LoadAsset", "LoadAssetWithSubAssets" })
		{
			var load = Marshal.GetDelegateForFunctionPointer<Load>(IL2CPP.il2cpp_resolve_icall($"UnityEngine.AssetBundle::{kind}_Internal(System.String,System.Type)"));
			Replace<Load>(kind + "_Internal(System.String,System.Type)", original => (bundle, name, type) =>
			{
				return fromMods.Contains(Native(bundle)) ? LoadNow(original, bundle, name, type) : original(bundle, name, type);
			});
			Replace<Load>(kind + "Async_Internal(System.String,System.Type)", original => (bundle, name, type) =>
			{
				if (fromMods.Contains(Native(bundle))) LoadNow(load, bundle, name, type);
				return original(bundle, name, type);
			});
		}
	}

	// The game replaces the shaders that came with it at the end of the frame. See ModShaders.cs.
	static IntPtr LoadNow(Load load, IntPtr bundle, IntPtr name, IntPtr type)
	{
		IntPtr loaded = load(bundle, name, type);
		LookAtShaders();
		return loaded;
	}

	static unsafe void LookAtShaders()
	{
		IntPtr error = IntPtr.Zero;
		GameMethods.Invoke(IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.GetIl2CppClass("Assembly-CSharp.dll", "", "ModShaders"), "Look", 0), IntPtr.Zero, null, ref error);
	}

	// The bundles made for Android and the requests for them, by the engine's own address, which comes first in both.
	static readonly HashSet<IntPtr> fromMods = new();
	static unsafe IntPtr Native(IntPtr o) => o == IntPtr.Zero ? o : ((IntPtr*)o)[2];
	static IntPtr Remember(IntPtr o) { if (o != IntPtr.Zero) fromMods.Add(Native(o)); return o; }

	static readonly List<Delegate> replaced = new(); // the game keeps only their addresses

	static T Replace<T>(string name, Func<T, T> make, string type = "AssetBundle") where T : Delegate
	{
		name = $"UnityEngine.{type}::{name}";
		IntPtr original = IL2CPP.il2cpp_resolve_icall(name);
		if (original == IntPtr.Zero) return null;
		var ours = make(Marshal.GetDelegateForFunctionPointer<T>(original)); replaced.Add(ours);
		// The game asks for the whole name, and mods often for the part before the values.
		foreach (string called in new[] { name, name[..name.IndexOf('(')] })
			IL2CPP.il2cpp_add_internal_call(Marshal.StringToCoTaskMemUTF8(called), Marshal.GetFunctionPointerForDelegate(ours));
		return ours;
	}

	const int ArrayStart = 16; // what the game has before an array's values
	static unsafe Span<byte> Bytes(IntPtr array) => new((void*)(array + ArrayStart), (int)IL2CPP.il2cpp_array_length(array));
	static IntPtr NewBytes(int length) => IL2CPP.il2cpp_array_new(IL2CPP.GetIl2CppClass("mscorlib.dll", "System", "Byte"), (ulong)length);

	static IntPtr GameBytes(ReadOnlySpan<byte> bytes)
	{
		IntPtr array = NewBytes(bytes.Length); bytes.CopyTo(Bytes(array));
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
		IntPtr all = NewBytes(length);
		for (int at = 0, read; at < length; at += read)
		{
			int left = length - at; void** values = stackalloc void*[] { (void*)all, &at, &left };
			if ((read = *(int*)Call("Read", 3, values)) <= 0) break;
		}
		return all;
	}

	const int Browser = 20; // Unity's number for WebGL

	// Gives the same array back if the game can already load it.
	static IntPtr Convert(IntPtr file)
	{
		if (file == IntPtr.Zero) return file;
		try { return Change(file); }
		catch (Exception e) { Mods.Log.LogError($"An asset bundle could not be changed for browsers: {e}"); return file; }
	}

	// Bundles can be large and .NET has little memory here, so everything goes straight into the game's new array.
	static IntPtr Change(IntPtr array)
	{
		ReadOnlySpan<byte> file = Bytes(array);
		if (!file.StartsWith("UnityFS\0"u8)) return array;
		int at = 8; uint format = U32(file, ref at);
		while (file[at++] != 0) { } while (file[at++] != 0) { }
		int sizes = at; at += 8;
		int packedInfo = (int)U32(file, ref at), infoSize = (int)U32(file, ref at); uint flags = U32(file, ref at);
		int header = at;
		if (format >= 7) at = at + 15 & ~15;
		int infoAt = (flags & 0x80) != 0 ? file.Length - packedInfo : at;
		if ((flags & 0x80) == 0) at += packedInfo;
		if ((flags & 0x200) != 0) at = at + 15 & ~15;
		var info = new byte[infoSize]; Unpack(file.Slice(infoAt, packedInfo), info, flags);

		int i = 16; var blocks = new (int Size, int Packed, uint Flags, int At)[U32(info, ref i)];
		for (int b = 0; b < blocks.Length; b++)
		{
			blocks[b] = ((int)U32(info, ref i), (int)U32(info, ref i), BinaryPrimitives.ReadUInt16BigEndian(info.AsSpan(i)), at);
			i += 2; at += blocks[b].Packed;
		}
		var nodes = info.AsSpan(i); uint count = U32(info, ref i);
		var assets = new List<int>(); var files = new Dictionary<string, (int Start, int Size, int Entry)>(); int nodesAt = infoSize - nodes.Length;
		for (uint n = 0; n < count; n++)
		{
			int entry = i - nodesAt, start = (int)BinaryPrimitives.ReadInt64BigEndian(info.AsSpan(i)), size = (int)BinaryPrimitives.ReadInt64BigEndian(info.AsSpan(i + 8)); i += 16;
			if ((U32(info, ref i) & 4) != 0) assets.Add(start);
			int name = i; while (info[i++] != 0) { }
			files[System.Text.Encoding.UTF8.GetString(info, name, i - name - 1)] = (start, size, entry);
		}
		if (assets.Count == 0) return array;

		const int Lzma = 1;
		if (assets[0] == 0 && blocks[0].Size > 256 && blocks.All(b => (b.Flags & 63) != Lzma))
		{
			var first = new byte[blocks[0].Size]; Unpack(file.Slice(blocks[0].At, blocks[0].Packed), first, blocks[0].Flags);
			if (Target(first, 0).Platform == Browser) return array;
		}

		// The new one is the same, but not packed: a block with everything.
		int total = blocks.Sum(b => b.Size), newInfo = 16 + 4 + 10 + nodes.Length;
		int newInfoAt = format >= 7 ? header + 15 & ~15 : header, dataAt = newInfoAt + newInfo;
		if ((flags & 0x200) != 0) dataAt = dataAt + 15 & ~15;
		IntPtr result = NewBytes(dataAt + total); var made = Bytes(result);
		file[..sizes].CopyTo(made);
		BinaryPrimitives.WriteInt64BigEndian(made[sizes..], made.Length);
		BinaryPrimitives.WriteInt32BigEndian(made[(sizes + 8)..], newInfo); BinaryPrimitives.WriteInt32BigEndian(made[(sizes + 12)..], newInfo);
		BinaryPrimitives.WriteUInt32BigEndian(made[(sizes + 16)..], 0x40 | flags & 0x200);
		var part = made[newInfoAt..]; info.AsSpan(0, 16).CopyTo(part);
		BinaryPrimitives.WriteInt32BigEndian(part[16..], 1); BinaryPrimitives.WriteInt32BigEndian(part[20..], total); BinaryPrimitives.WriteInt32BigEndian(part[24..], total);
		nodes.CopyTo(part[30..]);

		var data = made[dataAt..]; int to = 0;
		foreach (var b in blocks) { Unpack(file.Slice(b.At, b.Packed), data.Slice(to, b.Size), b.Flags); to += b.Size; }
		foreach (int asset in assets)
		{
			var (place, little, _) = Target(data, asset);
			if (little) BinaryPrimitives.WriteInt32LittleEndian(data[place..], Browser); else BinaryPrimitives.WriteInt32BigEndian(data[place..], Browser);
		}

		var changed = new List<(int Asset, int Entry, byte[] Object)>();
		foreach (int asset in assets)
			foreach (var (entry, it) in GameAssets.Change(data, asset, name => files.TryGetValue(name, out var file) ? file.Start : -1)) changed.Add((asset, entry, it));
		if (changed.Count == 0) return result;

		// The new ones go at the end of the file that they are in, so the files after it move.
		int end = 0;
		foreach (var (from, size, node) in files.Values)
		{
			end = Next(end) + size;
			foreach (var o in changed) if (o.Asset == from && size > 0) end = Next(end) + o.Object.Length;
		}
		IntPtr longer = NewBytes(dataAt + end); var old = data; made[..dataAt].CopyTo(Bytes(longer)); made = Bytes(longer);
		BinaryPrimitives.WriteInt64BigEndian(made[sizes..], made.Length);
		part = made[newInfoAt..]; data = made[dataAt..];
		BinaryPrimitives.WriteInt32BigEndian(part[20..], end); BinaryPrimitives.WriteInt32BigEndian(part[24..], end);
		end = 0;
		foreach (var (from, size, node) in files.Values)
		{
			int start = Next(end); end = start + size;
			old.Slice(from, size).CopyTo(data[start..]);
			bool grew = false;
			foreach (var (asset, entry, it) in changed)
			{
				if (asset != from || size == 0) continue;
				end = Next(end); it.CopyTo(data[end..]);
				int place = start + entry - asset;
				BinaryPrimitives.WriteInt64LittleEndian(data[place..], end - start - BinaryPrimitives.ReadInt64BigEndian(data[(start + 32)..]));
				BinaryPrimitives.WriteInt32LittleEndian(data[(place + 8)..], it.Length);
				end += it.Length; grew = true;
			}
			if (grew) BinaryPrimitives.WriteInt64BigEndian(data[(start + 24)..], end - start);
			BinaryPrimitives.WriteInt64BigEndian(part[(30 + node)..], start); BinaryPrimitives.WriteInt64BigEndian(part[(38 + node)..], end - start);
		}
		return longer;

		static int Next(int at) => at + 15 & ~15;
	}

	static uint U32(ReadOnlySpan<byte> from, ref int at) { at += 4; return BinaryPrimitives.ReadUInt32BigEndian(from[(at - 4)..]); }

	// Where a file with assets says which platform it is for.
	static (int Place, bool Little, int Platform) Target(ReadOnlySpan<byte> data, int start)
	{
		int at = start + 8; uint version = U32(data, ref at);
		bool little = data[start + 16] == 0;
		at = start + (version >= 22 ? 48 : 20);
		while (data[at++] != 0) { }
		return (at, little, little ? BinaryPrimitives.ReadInt32LittleEndian(data[at..]) : BinaryPrimitives.ReadInt32BigEndian(data[at..]));
	}

	static unsafe void Unpack(ReadOnlySpan<byte> packed, Span<byte> to, uint flags)
	{
		switch (flags & 63)
		{
			case 0: packed.CopyTo(to); break;
			case 1:
				var decoder = new Decoder(); decoder.SetDecoderProperties(packed[..5].ToArray());
				fixed (byte* source = packed[5..], target = to)
					decoder.Code(new UnmanagedMemoryStream(source, packed.Length - 5), new UnmanagedMemoryStream(target, to.Length, to.Length, FileAccess.Write), packed.Length - 5, to.Length, null);
				break;
			case 2 or 3: UnpackLz4(packed, to); break;
			default: throw new NotSupportedException($"Unknown compression {flags & 63}.");
		}
	}

	internal static void UnpackLz4(ReadOnlySpan<byte> from, Span<byte> to)
	{
		int at = 0, end = 0;
		int Length(ReadOnlySpan<byte> from, int length) { if (length == 15) { byte more; do length += more = from[at++]; while (more == 255); } return length; }
		while (true)
		{
			int token = from[at++], length = Length(from, token >> 4);
			from.Slice(at, length).CopyTo(to[end..]); at += length; end += length;
			if (at >= from.Length) return;
			int back = from[at] | from[at + 1] << 8; at += 2;
			length = Length(from, token & 15) + 4;
			if (back >= length) { to.Slice(end - back, length).CopyTo(to[end..]); end += length; }
			else for (; length > 0; length--, end++) to[end] = to[end - back];
		}
	}
}
