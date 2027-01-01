using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime;

// Finds the game's methods by name for the libraries that mods use (see Tool/Program.cs).
public static class GameMethods
{
	static string Text(IntPtr p) => Marshal.PtrToStringUTF8(p);
	static string Plain(string s) => Regex.Replace(s, "[^A-Za-z0-9_]", "_").TrimStart('_');
	static string PlainType(string s) => Regex.Replace(s.Replace(" ", ""), "[^A-Za-z0-9_.,<>\\[\\]&*]", "_");

	// 2 for the same type. 1 if only the part before "<" is the same: the game may have List<string> where a library has List<T>.
	static int Score(IntPtr type, string name)
	{
		string found = PlainType(Text(IL2CPP.il2cpp_type_get_name(type)));
		return found == name ? 2 : found.Contains('<') && name.Contains('<') && found[..found.IndexOf('<')] == name[..name.IndexOf('<')] ? 1 : 0;
	}

	// Calling a method that this build of the game doesn't have would stop the game. This way only the mod gets an error.
	public static unsafe IntPtr Invoke(IntPtr method, IntPtr target, void** values, ref IntPtr exception)
	{
		if (method == IntPtr.Zero || *(IntPtr*)method == IntPtr.Zero)
			throw new MissingMethodException("The browser version of the game doesn't have " + (missing.TryGetValue(method, out string name) ? name : "this method") + ".");
		return IL2CPP.il2cpp_runtime_invoke(method, target, values, ref exception);
	}
	static readonly Dictionary<IntPtr, string> missing = new();

	public static unsafe IntPtr Find(IntPtr type, int number, string name, string signature)
	{
		if (type == IntPtr.Zero) return IL2CPP.GetIl2CppMethodByToken(type, number);
		bool generic = name.Contains('`'); // the name of a method with <T> ends with a number
		string plain = Plain(generic ? name[..name.IndexOf('`')] : name); string[] types = signature?.Split('|');
		IntPtr best = IntPtr.Zero; int bestScore = -1;
		IntPtr at = IntPtr.Zero, method;
		while ((method = IL2CPP.il2cpp_class_get_methods(type, ref at)) != IntPtr.Zero)
		{
			string found = Text(IL2CPP.il2cpp_method_get_name(method));
			if (found.Contains("$orig$") || Plain(found) != plain) continue;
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
		if (best != IntPtr.Zero) return best;
		var none = (IntPtr)NativeMemory.AllocZeroed(256); // instead of the game's MethodInfo
		missing[none] = $"{Text(IL2CPP.il2cpp_class_get_namespace(type))}.{Text(IL2CPP.il2cpp_class_get_name(type))}.{name}({signature})";
		return none;
	}
}
