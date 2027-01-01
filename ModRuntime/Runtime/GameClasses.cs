using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Runtime;

// Adds mods' own classes, such as Unity components, to the game. Il2CppInterop does most of it and calls this for the
// parts that need changes to the game's machine code elsewhere (see Browser in Tool/Program.cs).
public static unsafe class GameClasses
{
	[StructLayout(LayoutKind.Sequential)]
	struct GenericClass { public IntPtr Type, ClassArguments, MethodArguments, Class; }

	[StructLayout(LayoutKind.Sequential)]
	struct Arguments { public uint Count; public IntPtr* Types; }

	[DllImport("GameAssembly")] static extern void il2cpp_mod_class_init(IntPtr type);

	static int count;

	public static void Initialize(Il2CppClass* type) => il2cpp_mod_class_init((IntPtr)type);

	// The game finds a class by its place in a fixed list, which can't get longer. But the description of a generic class,
	// like List<string>, comes with the finished class itself. So to the game, every class from a mod is a generic one.
	public static long Describe(IntPtr pointer)
	{
		var type = UnityVersionHandler.Wrap((Il2CppClass*)pointer);
		type.ByValArg.Type = type.ThisArg.Type = Il2CppTypeEnum.IL2CPP_TYPE_GENERICINST;
		IntPtr a = Type("Object"), b = Type("String");

		// Descriptions that look the same are the same class to the game, so each gets other arguments.
		var arguments = (Arguments*)NativeMemory.AllocZeroed((nuint)sizeof(Arguments));
		arguments->Count = 16;
		arguments->Types = (IntPtr*)NativeMemory.Alloc(16, (nuint)sizeof(IntPtr));
		for (int i = 0; i < 16; i++) arguments->Types[i] = (count >> i & 1) != 0 ? a : b;
		count++;

		var description = (GenericClass*)NativeMemory.AllocZeroed((nuint)sizeof(GenericClass));
		*description = new GenericClass { Type = a, ClassArguments = (IntPtr)arguments, Class = pointer };
		return (long)description;
	}

	static IntPtr Type(string name) => IL2CPP.il2cpp_class_get_type(IL2CPP.GetIl2CppClass("mscorlib.dll", "System", name));
}
