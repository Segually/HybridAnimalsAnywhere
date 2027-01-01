using System.Buffers.Binary;
using System.Text;

// Most mods only have their shaders for OpenGL ES 2, as text. Browsers use OpenGL ES 3, whose language is a bit newer,
// so this translates the text and says that it is for OpenGL ES 3.
static class GameShaders
{
	// Unity's numbers for them: for whole shaders, and for each program in them.
	const int Es2 = 5, Es3 = 9, ProgramEs2 = 5, ProgramEs3 = 4, Version = 202012090;

	// Whether it works in browsers, and the new shader if it had to change. The tree says which values a shader has.
	public static (bool Works, byte[] Changed) Change(ReadOnlySpan<byte> shader, ReadOnlySpan<byte> tree, int nodes)
	{
		if (nodes == 0) return default;
		var made = shader.ToArray();
		var values = new Values(tree, nodes, made);
		values.Walk(0, "");
		int start = values.Platforms, at = start;
		if (start < 0) return default;

		var platforms = List(made, ref at);
		if (Array.IndexOf(platforms, Es3) >= 0) return (true, null);
		int old = Array.IndexOf(platforms, Es2);
		if (old < 0) return default;
		var places = Lists(made, ref at); var packed = Lists(made, ref at); var sizes = Lists(made, ref at);
		int length = I32(made, ref at), blob = at; at = at + length + 3 & ~3;

		var pieces = new byte[sizes[old].Length][];
		for (int i = 0; i < pieces.Length; i++)
			GameBundles.UnpackLz4(made.AsSpan(blob + places[old][i], packed[old][i]), pieces[i] = new byte[sizes[old][i]]);
		pieces = Translate(pieces);

		foreach (int place in values.Kinds) if (made[place] == Es2) made[place] = Es3;
		foreach (int place in values.Programs) if (made[place] == ProgramEs2) made[place] = ProgramEs3;
		platforms[old] = Es3;
		var all = new MemoryStream();
		for (int p = 0; p < platforms.Length; p++)
			for (int i = 0; i < places[p].Length; i++)
			{
				var piece = p == old ? Pack(pieces[i]) : made.AsSpan(blob + places[p][i], packed[p][i]).ToArray();
				places[p][i] = (int)all.Length; packed[p][i] = piece.Length;
				if (p == old) sizes[p][i] = pieces[i].Length;
				all.Write(piece);
			}

		var result = new MemoryStream(); var to = new BinaryWriter(result);
		to.Write(made, 0, start);
		Write(to, platforms);
		foreach (var lists in new[] { places, packed, sizes }) { to.Write(lists.Length); foreach (var list in lists) Write(to, list); }
		to.Write((int)all.Length); to.Write(all.ToArray());
		while (result.Length % 4 != 0) to.Write((byte)0);
		to.Write(made, at, made.Length - at);
		return (true, result.ToArray());
	}

	// The first piece starts with a list of all programs: where each is, its length, and its piece.
	static byte[][] Translate(byte[][] pieces)
	{
		int at = 0, count = I32(pieces[0], ref at);
		var made = new MemoryStream[pieces.Length];
		for (int i = 0; i < made.Length; i++) made[i] = new MemoryStream();
		var list = new byte[4 + count * 12];
		BinaryPrimitives.WriteInt32LittleEndian(list, count);
		made[0].Write(list);
		for (int i = 0; i < count; i++)
		{
			int place = I32(pieces[0], ref at), length = I32(pieces[0], ref at), piece = I32(pieces[0], ref at);
			var program = TranslateProgram(pieces[piece].AsSpan(place, length));
			BinaryPrimitives.WriteInt32LittleEndian(list.AsSpan(4 + i * 12), (int)made[piece].Length);
			BinaryPrimitives.WriteInt32LittleEndian(list.AsSpan(8 + i * 12), program.Length);
			BinaryPrimitives.WriteInt32LittleEndian(list.AsSpan(12 + i * 12), piece);
			made[piece].Write(program);
		}
		made[0].Position = 0; made[0].Write(list);
		return Array.ConvertAll(made, m => m.ToArray());
	}

	static byte[] TranslateProgram(ReadOnlySpan<byte> program)
	{
		int at = 0;
		if (I32(program, ref at) != Version) throw new NotSupportedException("Unknown kind of shader.");
		if (I32(program, ref at) != ProgramEs2 || program.Length < 32) return program.ToArray(); // a list of settings
		at += 16;
		for (int keywords = I32(program, ref at); keywords > 0; keywords--) { int letters = I32(program, ref at); at = at + letters + 3 & ~3; }
		int start = at, length = I32(program, ref at);
		var text = Encoding.Latin1.GetBytes(Translate(Encoding.Latin1.GetString(program.Slice(at, length))));

		var made = new MemoryStream(); var to = new BinaryWriter(made);
		to.Write(program[..start]); to.Write(text.Length); to.Write(text);
		while (made.Length % 4 != 0) to.Write((byte)0);
		to.Write(program[(at + length + 3 & ~3)..]);
		made.Position = 4; to.Write(ProgramEs3);
		return made.ToArray();
	}

	static readonly Dictionary<string, string> Words = new()
	{
		["attribute"] = "in",
		["texture2D"] = "texture", ["texture3D"] = "texture", ["textureCube"] = "texture", ["texture2DProj"] = "textureProj",
		["texture2DLod"] = "textureLod", ["textureCubeLod"] = "textureLod", ["texture2DProjLod"] = "textureProjLod",
		["texture2DLodEXT"] = "textureLod", ["texture3DLodEXT"] = "textureLod", ["textureCubeLodEXT"] = "textureLod", ["texture2DProjLodEXT"] = "textureProjLod",
		["texture2DGradEXT"] = "textureGrad", ["textureCubeGradEXT"] = "textureGrad", ["texture2DProjGradEXT"] = "textureProjGrad",
		["shadow2DEXT"] = "texture", ["shadow2DProjEXT"] = "textureProj", ["gl_FragDepthEXT"] = "gl_FragDepth",
	};

	public static string Translate(string text)
	{
		var made = new StringBuilder(text.Length + 200);
		bool fragment = false;
		foreach (var range in text.AsSpan().Split('\n'))
		{
			var line = text.AsSpan(range);
			if (made.Length > 0) made.Append('\n');
			var start = line.TrimStart();
			if (start.StartsWith("#"))
			{
				if (start.StartsWith("#ifdef VERTEX")) fragment = false;
				if (start.StartsWith("#ifdef FRAGMENT")) fragment = true;
				if (start.StartsWith("#version"))
				{
					made.Append("#version 300 es");
					if (fragment) made.Append("\nprecision highp sampler2DShadow;\nprecision highp sampler3D;");
					continue;
				}
				// All of these are always there now, with the names that Words gives them.
				if (start.StartsWith("#extension") || start.StartsWith("#define texture")) continue;
				const string output = "#define SV_Target";
				int data = start.IndexOf("gl_FragData[");
				if (start.StartsWith(output) && data > 0)
				{
					var number = start[output.Length..data].Trim();
					made.Append($"layout(location = {number}) out highp vec4 SV_Target{number};");
					continue;
				}
			}
			for (int at = 0; at < line.Length;)
			{
				int end = at;
				while (end < line.Length && (char.IsAsciiLetterOrDigit(line[end]) || line[end] == '_')) end++;
				if (end == at) { made.Append(line[at++]); continue; }
				var word = line[at..end]; at = end;
				if (word.SequenceEqual("varying")) made.Append(fragment ? "in" : "out");
				else if (Words.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(word, out var other)) made.Append(other);
				else made.Append(word);
			}
		}
		return made.ToString();
	}

	// LZ4 that doesn't make anything smaller, which is quickest and only stays in memory.
	static byte[] Pack(byte[] data)
	{
		var made = new MemoryStream(data.Length + data.Length / 255 + 2);
		made.WriteByte((byte)(Math.Min(data.Length, 15) << 4));
		if (data.Length >= 15)
		{
			int more = data.Length - 15;
			for (; more >= 255; more -= 255) made.WriteByte(255);
			made.WriteByte((byte)more);
		}
		made.Write(data);
		return made.ToArray();
	}

	static int I32(ReadOnlySpan<byte> from, ref int at) { at += 4; return BinaryPrimitives.ReadInt32LittleEndian(from[(at - 4)..]); }
	static int[] List(ReadOnlySpan<byte> from, ref int at) { var list = new int[I32(from, ref at)]; for (int i = 0; i < list.Length; i++) list[i] = I32(from, ref at); return list; }
	static int[][] Lists(ReadOnlySpan<byte> from, ref int at) { var lists = new int[I32(from, ref at)][]; for (int i = 0; i < lists.Length; i++) lists[i] = List(from, ref at); return lists; }
	static void Write(BinaryWriter to, int[] list) { to.Write(list.Length); foreach (int value in list) to.Write(value); }

	// Goes through a shader's values with Unity's own description of them, until the list of platforms.
	class Values
	{
		public readonly List<int> Kinds = new(), Programs = new();
		public int Platforms = -1;
		readonly byte[] data;
		readonly (string Name, int Size, bool Array, bool Align, int End)[] nodes;
		int at;

		public Values(ReadOnlySpan<byte> tree, int count, byte[] data)
		{
			this.data = data;
			nodes = new (string, int, bool, bool, int)[count];
			var names = tree[(count * 32)..];
			for (int i = count - 1; i >= 0; i--)
			{
				var node = tree[(i * 32)..];
				uint name = BinaryPrimitives.ReadUInt32LittleEndian(node[8..]);
				int end = i + 1;
				while (end < count && tree[end * 32 + 2] > node[2]) end = nodes[end].End;
				// Common names are only numbers here, and none of them matter.
				string text = name >> 31 != 0 ? "" : Encoding.UTF8.GetString(names[(int)name..][..names[(int)name..].IndexOf((byte)0)]);
				nodes[i] = (text, BinaryPrimitives.ReadInt32LittleEndian(node[12..]), (node[3] & 1) != 0, (BinaryPrimitives.ReadInt32LittleEndian(node[20..]) & 0x4000) != 0, end);
			}
		}

		public void Walk(int node, string inside)
		{
			if (Platforms >= 0) return;
			var (name, size, array, align, end) = nodes[node];
			if (name == "") name = inside;
			if (name == "platforms") { Platforms = at; return; }
			if (array)
			{
				int each = node + 2, count = I32(data, ref at);
				if (nodes[each].End == each + 1 && !nodes[each].Align)
				{
					if (name == "m_Platforms") for (int i = 0; i < count; i++) Kinds.Add(at + i * nodes[each].Size);
					at += count * nodes[each].Size;
				}
				else for (int i = 0; i < count && Platforms < 0; i++) Walk(each, name);
			}
			else if (end == node + 1)
			{
				if (name == "m_GpuProgramType") Programs.Add(at);
				at += size;
			}
			else for (int child = node + 1; child < end && Platforms < 0; child = nodes[child].End) Walk(child, name);
			if (align) at = at + 3 & ~3;
		}
	}
}
