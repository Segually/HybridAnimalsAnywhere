using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime;

// Finds the game's methods by name for the libraries that mods use (see Tool/Program.cs).
public static class GameMethods
{
	static string Text(IntPtr p) => Marshal.PtrToStringUTF8(p);
	static string Plain(string s) => Regex.Replace(s, "[^A-Za-z0-9_]", "_").TrimStart('_');
	static string PlainType(string s) => Regex.Replace(s.Replace(" ", ""), "[^A-Za-z0-9_.,<>\\[\\]&*]", "_");

	public static IntPtr Find(IntPtr type, int number, string name, string signature)
	{
		if (type == IntPtr.Zero) return IL2CPP.GetIl2CppMethodByToken(type, number);
		string plain = Plain(name); string[] types = signature?.Split('|');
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
				if (count != types.Length - 1) continue;
				if (PlainType(Text(IL2CPP.il2cpp_type_get_name(IL2CPP.il2cpp_method_get_return_type(method)))) == types[0]) score++;
				for (uint i = 0; i < count; i++)
					if (PlainType(Text(IL2CPP.il2cpp_type_get_name(IL2CPP.il2cpp_method_get_param(method, i)))) == types[i + 1]) score += 2;
			}
			if (score > bestScore) { best = method; bestScore = score; }
		}
		return best != IntPtr.Zero ? best : IL2CPP.GetIl2CppMethodByToken(type, -1);
	}
}
