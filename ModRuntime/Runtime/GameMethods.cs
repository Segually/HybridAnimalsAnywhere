using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime;

// Finds the game's methods by name for the libraries that mods use (see Tool/Program.cs).
public static class GameMethods
{
	static string Text(IntPtr p) => Marshal.PtrToStringUTF8(p);
	// Mods look up thousands of methods while they start, so these don't use Regex.
	static string Plain(string s) => Replace(s, "_").TrimStart('_');
	static string PlainType(string s) => Replace(s.Replace(" ", ""), "_.,<>[]&*");
	static string Replace(string s, string allowed) => string.Create(s.Length, (s, allowed), static (to, from) =>
	{
		for (int i = 0; i < to.Length; i++) to[i] = char.IsAsciiLetterOrDigit(from.s[i]) || from.allowed.Contains(from.s[i]) ? from.s[i] : '_';
	});

	static readonly Dictionary<IntPtr, string> typeNames = new();
	static string NameOf(IntPtr type) => typeNames.TryGetValue(type, out string name) ? name : typeNames[type] = PlainType(Text(IL2CPP.il2cpp_type_get_name(type)));

	// 2 for the same type. 1 if only the part before "<" is the same: the game may have List<string> where a library has List<T>.
	static int Score(IntPtr type, string name)
	{
		string found = NameOf(type);
		return found == name ? 2 : found.Contains('<') && name.Contains('<') && found[..found.IndexOf('<')] == name[..name.IndexOf('<')] ? 1 : 0;
	}

	// Calling a method that this build of the game doesn't have would stop the game. This way only the mod gets an error.
	public static unsafe IntPtr Invoke(IntPtr method, IntPtr target, void** values, ref IntPtr exception)
	{
		if (method == IntPtr.Zero || *(IntPtr*)method == IntPtr.Zero)
			throw new MissingMethodException("The browser version of the game doesn't have " + (missing.TryGetValue(method, out string name) ? name : "this method") + ".");
		if (!GameHooks.Measuring || !GameHooks.Originals.Contains(method)) return IL2CPP.il2cpp_runtime_invoke(method, target, values, ref exception);
		long start = Stopwatch.GetTimestamp();
		IntPtr result = IL2CPP.il2cpp_runtime_invoke(method, target, values, ref exception);
		GameHooks.InOriginals += Stopwatch.GetTimestamp() - start;
		return result;
	}
	static readonly Dictionary<IntPtr, string> missing = new();

	// Names made by the compiler, like <Think>d__8 and <count>5__2, can have another number in this build.
	static string WithoutNumber(string s) => Regex.Replace(s, @"(?<=^<.*>[a-z0-9]__)\d+|(?<=^<.*>g__\w+\|)\d+", "#");
	static string PlainWithoutNumber(string s) => Regex.Replace(s, @"(?<=_[bg]__(?:\w+_)?)\d+(?=_\d+$)", "#");

	// A name can have the fields of the type after it.
	public static IntPtr FindType(IntPtr outer, string name)
	{
		string[] fields = name.Split('|'); name = fields[0];
		IntPtr at = IntPtr.Zero, type, best = IntPtr.Zero; int bestScore = 0;
		while (outer != IntPtr.Zero && (type = IL2CPP.il2cpp_class_get_nested_types(outer, ref at)) != IntPtr.Zero)
		{
			string found = Text(IL2CPP.il2cpp_class_get_name(type));
			int score = found == name ? 1 : 0;
			if (fields.Length == 1) score = score == 1 ? 2 : WithoutNumber(found) == WithoutNumber(name) ? 1 : 0;
			else if (found.Contains("DisplayClass"))
			{
				var has = new HashSet<string>(); IntPtr next = IntPtr.Zero, field;
				while ((field = IL2CPP.il2cpp_class_get_fields(type, ref next)) != IntPtr.Zero) has.Add(Text(IL2CPP.il2cpp_field_get_name(field)));
				int same = fields.Skip(1).Count(has.Contains);
				if (same > 0) score += 1 + 4 * (2 * same - has.Count) + 4 * fields.Length; // more in common, and less that isn't
			}
			if (score > bestScore) { best = type; bestScore = score; }
		}
		return best != IntPtr.Zero ? best : IL2CPP.GetIl2CppNestedType(outer, name);
	}

	public static IntPtr FindField(IntPtr type, string name)
	{
		IntPtr field;
		if (type == IntPtr.Zero || name[0] != '<' || (field = IL2CPP.il2cpp_class_get_field_from_name(type, name)) != IntPtr.Zero) return IL2CPP.GetIl2CppField(type, name);
		IntPtr at = IntPtr.Zero;
		while ((field = IL2CPP.il2cpp_class_get_fields(type, ref at)) != IntPtr.Zero)
			if (WithoutNumber(name) == WithoutNumber(Text(IL2CPP.il2cpp_field_get_name(field)))) return field;
		return IL2CPP.GetIl2CppField(type, name);
	}

	// Without these, using a field that this build doesn't have would change something else in memory.
	static IntPtr Existing(IntPtr field) => field != IntPtr.Zero ? field : throw new MissingFieldException("The browser version of the game doesn't have this field.");
	public static uint Offset(IntPtr field) => IL2CPP.il2cpp_field_get_offset(Existing(field));
	public static unsafe void GetStatic(IntPtr field, void* value) => IL2CPP.il2cpp_field_static_get_value(Existing(field), value);
	public static unsafe void SetStatic(IntPtr field, void* value) => IL2CPP.il2cpp_field_static_set_value(Existing(field), value);

	public static unsafe IntPtr Find(IntPtr type, int number, string name, string signature)
	{
		if (type == IntPtr.Zero) return IL2CPP.GetIl2CppMethodByToken(type, number);
		bool generic = name.Contains('`'); // the name of a method with <T> ends with a number
		string plain = Plain(generic ? name[..name.IndexOf('`')] : name); string[] types = signature?.Split('|');
		IntPtr best = Search(type, plain, types, generic, null);
		if (best == IntPtr.Zero && PlainWithoutNumber(plain) is var other && other != plain) best = Search(type, other, types, generic, PlainWithoutNumber);
		if (best != IntPtr.Zero) return best;
		var none = (IntPtr)NativeMemory.AllocZeroed(256); // instead of the game's MethodInfo
		missing[none] = $"{Text(IL2CPP.il2cpp_class_get_namespace(type))}.{Text(IL2CPP.il2cpp_class_get_name(type))}.{name}({signature})";
		return none;
	}

	// The methods of a type by name. A library looks up all methods of a type one after another, so only the last one is kept.
	static IntPtr listed;
	static readonly Dictionary<string, List<IntPtr>> methods = new();
	static void List(IntPtr type)
	{
		if (listed == type) return;
		methods.Clear(); listed = type;
		IntPtr at = IntPtr.Zero, method;
		while ((method = IL2CPP.il2cpp_class_get_methods(type, ref at)) != IntPtr.Zero)
		{
			string name = Text(IL2CPP.il2cpp_method_get_name(method)); if (name.Contains("$orig$")) continue;
			name = Plain(name);
			if (!methods.TryGetValue(name, out var same)) methods[name] = same = new();
			same.Add(method);
		}
	}

	static IntPtr Search(IntPtr type, string plain, string[] types, bool generic, Func<string, string> change)
	{
		IntPtr best = IntPtr.Zero; int bestScore = -1;
		List(type);
		IEnumerable<IntPtr> possible = change == null ? methods.GetValueOrDefault(plain) ?? [] : methods.Where(m => change(m.Key) == plain).SelectMany(m => m.Value);
		foreach (IntPtr method in possible)
		{
			int score = 0;
			if (types != null)
			{
				uint count = IL2CPP.il2cpp_method_get_param_count(method);
				if (count != types.Length - 1 || IL2CPP.il2cpp_method_is_generic(method) != generic) continue;
				score = Score(IL2CPP.il2cpp_method_get_return_type(method), types[0]);
				for (uint i = 0; i < count; i++) score += 4 * Score(IL2CPP.il2cpp_method_get_param(method, i), types[i + 1]);
			}
			if (score > bestScore) { best = method; bestScore = score; }
		}
		return best;
	}
}
