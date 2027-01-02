using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.Runtime;
using Il2CppInterop.Runtime.Runtime.VersionSpecific.MethodInfo;
using MonoMod.Cil;
using MonoMod.Utils;
using OpCodes = Mono.Cecil.Cil.OpCodes;

// Lets Harmony patch the game's methods. On Android, Il2CppInterop.HarmonySupport does this by changing the game's
// code in memory. Here the patches go in the places that were made for them when the game was built.
unsafe class GamePatcher : MethodPatcher
{
	public static void Start() => PatchManager.ResolvePatcher += (_, e) =>
	{
		var type = e.Original.DeclaringType;
		if (type == null || !typeof(Il2CppObjectBase).IsAssignableFrom(type) || PointerField(e.Original) == null) return;
		e.MethodPatcher = new GamePatcher(e.Original);
	};

	// Where the library keeps the game's method. Il2CppInterop can't tell for constructors: .NET has no generic arguments for them.
	static FieldInfo PointerField(MethodBase method)
	{
		if (method is not ConstructorInfo) return Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(method);
		using var copy = new DynamicMethodDefinition(method);
		string name = copy.Definition.Body.Instructions.Select(i => i.Operand).OfType<Mono.Cecil.FieldReference>().FirstOrDefault(f => f.Name.StartsWith("NativeMethodInfoPtr_"))?.Name;
		// The library's static constructor is its own, and has every pointer of the class in it.
		if (name != null && method.IsStatic) throw new NotSupportedException($"The browser version can't hook static constructors, such as the one of {method.DeclaringType}.");
		return name == null ? null : AccessTools.Field(method.DeclaringType, name);
	}

	readonly INativeMethodInfoStruct original, unhooked;
	GameHooks.Hook hook;

	GamePatcher(MethodBase method) : base(method)
	{
		original = UnityVersionHandler.Wrap((Il2CppMethodInfo*)(IntPtr)PointerField(method).GetValue(null));
		unhooked = UnityVersionHandler.NewMethod();
		Buffer.MemoryCopy((void*)original.Pointer, (void*)unhooked.Pointer, UnityVersionHandler.MethodSize(), UnityVersionHandler.MethodSize());
	}

	public override DynamicMethodDefinition PrepareOriginal() => null;

	// The library's own method for calling the game's, but without going through the hook.
	public override DynamicMethodDefinition CopyOriginal()
	{
		var copy = new DynamicMethodDefinition(Original);
		copy.Definition.Name = "Original_" + copy.Definition.Name;
		var il = new ILCursor(new ILContext(copy.Definition));
		if (Original.IsConstructor)
		{
			// The library's constructor first makes a new object, but here the game already has one. Without this, the game's
			// constructor would run on the new object, and the game's own would stay empty.
			il.GotoNext(MoveType.After, x => x.OpCode == OpCodes.Call && x.Operand is Mono.Cecil.MethodReference { Name: ".ctor" });
			int count = il.Index; il.Goto(0).RemoveRange(count);
		}
		if (il.TryGotoNext(x => x.MatchLdarg(0), x => x.MatchCall(typeof(IL2CPP), "Il2CppObjectBaseToPtr"), x => x.MatchLdsfld(out _), x => x.MatchCall(typeof(IL2CPP), "il2cpp_object_get_virtual_method")))
			il.RemoveRange(4);
		else
		{
			var pointer = PointerField(Original);
			il.Goto(0).GotoNext(x => x.MatchLdsfld(pointer)).Remove();
		}
		il.Emit(OpCodes.Ldc_I8, unhooked.Pointer.ToInt64()).Emit(OpCodes.Conv_I);
		return copy;
	}

	public override MethodBase DetourTo(MethodBase replacement)
	{
		hook ??= GameHooks.Add(original.MethodPointer, Original);
		unhooked.MethodPointer = hook.Original;
		GameHooks.Originals.Add(unhooked.Pointer);
		hook.Mods = null;
		// Without patches the game can use its own method again.
		GameHooks.Turn(hook, Mods.ModsOn(Original).Length > 0);
		var patched = CopyOriginal();
		HarmonyManipulator.Manipulate(Original, Original.GetPatchInfo(), new ILContext(patched.Definition));
		return hook.Patched = patched.Generate();
	}
}

static unsafe class GameHooks
{
	record struct Place(IntPtr Original, IntPtr Slot);
	static readonly Dictionary<IntPtr, Place> places = new();
	static readonly List<Hook> hooks = new();

	public class Hook
	{
		public IntPtr Original, Slot, Target; public MethodBase Method; public MethodInfo Patched;
		public Value[] Values; public Value Result;
		public string Name; public string[] Mods; public bool On;
		public long Calls, Time; public int Errors, FailedInARow;
	}
	public static IReadOnlyList<Hook> All => hooks;

	// For the debugger. The time doesn't include the game's own method, or other hooks on what that calls.
	public static bool Measuring;
	public static readonly HashSet<IntPtr> Originals = new();
	public static long InOriginals;

	public static unsafe void Turn(Hook hook, bool on)
	{
		if (hook.On == on) return;
		hook.On = on; IntPtr target = on ? hook.Target : IntPtr.Zero;
		IL2CPP.il2cpp_field_static_set_value(hook.Slot, &target);
	}

	// What the game sees as the method to call. It only uses these parts of its MethodInfo.
	struct Target { public IntPtr Pointer, VirtualPointer, Invoker; public int Hook; }

	// Run, in the game's table of functions.
	static IntPtr run;
	public static Hook Add(IntPtr pointer, MethodBase method)
	{
		if (places.Count == 0) FindPlaces();
		string name = method.DeclaringType + "." + method.Name;
		if (!places.TryGetValue(pointer, out var place)) throw new NotSupportedException($"The browser version has no place for a hook on {name}.");
		var values = method.GetParameters().Select(p => p.ParameterType);
		if (!method.IsStatic) values = values.Prepend(method.DeclaringType);
		var hook = new Hook { Original = place.Original, Slot = place.Slot, Method = method, Name = name, Values = values.Select(t => new Value(t)).ToArray(), Result = new Value(AccessTools.GetReturnedType(method)) };
		hooks.Add(hook);
		if (run == IntPtr.Zero) run = GameFunctions.ShareFunction((int)(IntPtr)(delegate* unmanaged<IntPtr, Target*, IntPtr, byte**, byte*, void>)&Run);
		var target = (Target*)NativeMemory.Alloc((nuint)sizeof(Target));
		*target = new Target { Pointer = run, VirtualPointer = run, Invoker = run, Hook = hooks.Count - 1 };
		hook.Target = (IntPtr)target;
		return hook;
	}

	static void FindPlaces()
	{
		foreach (string library in new[] { "Assembly-CSharp.dll", "UnityEngine.UI.dll" })
			if (IL2CPP.GetIl2CppClass(library, "", "ModHooks") is var slots && slots != IntPtr.Zero) FindPlaces(slots);
	}

	static void FindPlaces(IntPtr slots)
	{
		IntPtr image = IL2CPP.il2cpp_class_get_image(slots);
		IL2CPP.il2cpp_runtime_class_init(slots);
		uint count = IL2CPP.il2cpp_image_get_class_count(image);
		for (uint i = 0; i < count; i++)
		{
			IntPtr type = IL2CPP.il2cpp_image_get_class(image, i), at = IntPtr.Zero, method;
			var originals = new List<(string Name, IntPtr Method)>(); var all = new List<(string Name, IntPtr Method)>();
			while ((method = IL2CPP.il2cpp_class_get_methods(type, ref at)) != IntPtr.Zero)
			{
				string name = Marshal.PtrToStringUTF8(IL2CPP.il2cpp_method_get_name(method));
				(name.Contains("$orig$") ? originals : all).Add((name, method));
			}
			foreach (var (name, method2) in originals)
			{
				int cut = name.IndexOf("$orig$");
				foreach (var (plain, wrapper) in all)
					if (plain == name[..cut] && SameParameters(wrapper, method2))
						places[*(IntPtr*)wrapper] = new(*(IntPtr*)method2, IL2CPP.il2cpp_class_get_field_from_name(slots, "h" + name[(cut + 6)..]));
			}
		}
	}

	static bool SameParameters(IntPtr a, IntPtr b)
	{
		uint count = IL2CPP.il2cpp_method_get_param_count(a);
		if (count != IL2CPP.il2cpp_method_get_param_count(b)) return false;
		for (uint i = 0; i < count; i++)
			if (Marshal.PtrToStringUTF8(IL2CPP.il2cpp_type_get_name(IL2CPP.il2cpp_method_get_param(a, i))) != Marshal.PtrToStringUTF8(IL2CPP.il2cpp_type_get_name(IL2CPP.il2cpp_method_get_param(b, i)))) return false;
		return true;
	}

	// How a value moves between the game and a mod. The game gives the address of a number or struct, and objects,
	// pointers and "ref" values as they are.
	public class Value
	{
		readonly Type type;
		readonly bool isRef, isStruct;
		readonly Func<IntPtr, object> wrap;
		readonly IntPtr gameType;

		public Value(Type t)
		{
			if (isRef = t.IsByRef) t = t.GetElementType();
			type = t;
			if (!typeof(Il2CppObjectBase).IsAssignableFrom(t)) return;
			wrap = typeof(Il2CppObjectPool).GetMethod("Get").MakeGenericMethod(t).CreateDelegate<Func<IntPtr, object>>();
			gameType = (IntPtr)typeof(Il2CppClassPointerStore<>).MakeGenericType(t).GetField("NativeClassPtr").GetValue(null);
			// Some of the game's structs are classes in the libraries that mods use.
			isStruct = IL2CPP.il2cpp_class_is_valuetype(gameType);
		}

		bool IsDirect => !isRef && (type == typeof(string) || type.IsPointer || wrap != null && !isStruct);

		public object Read(byte** at) => Load(type, IsDirect ? (byte*)at : *at);
		public void WriteBack(byte** at, object value) { if (isRef) Store(type, *at, value); }
		public void WriteResult(byte* at, object value) { if (type != typeof(void)) Store(type, at, value); }

		object Load(Type t, byte* p)
		{
			if (isStruct) return wrap(IL2CPP.il2cpp_value_box(gameType, (IntPtr)p));
			if (wrap != null) return *(IntPtr*)p == IntPtr.Zero ? null : wrap(*(IntPtr*)p);
			if (t == typeof(string)) return IL2CPP.Il2CppStringToManaged(*(IntPtr*)p);
			if (t.IsPointer) return Pointer.Box(*(void**)p, t);
			if (t.IsEnum) return Enum.ToObject(t, Load(Enum.GetUnderlyingType(t), p));
			if (t == typeof(bool)) return *p != 0;
			if (t == typeof(char)) return *(char*)p;
			return Marshal.PtrToStructure((IntPtr)p, t);
		}

		void Store(Type t, byte* p, object value)
		{
			if (isStruct)
			{
				uint align = 0; int size = IL2CPP.il2cpp_class_value_size(gameType, ref align);
				Buffer.MemoryCopy((void*)IL2CPP.il2cpp_object_unbox(IL2CPP.Il2CppObjectBaseToPtrNotNull((Il2CppObjectBase)value)), p, size, size);
			}
			else if (wrap != null) *(IntPtr*)p = IL2CPP.Il2CppObjectBaseToPtr((Il2CppObjectBase)value);
			else if (t == typeof(string)) *(IntPtr*)p = IL2CPP.ManagedStringToIl2Cpp((string)value);
			else if (t.IsPointer) *(void**)p = Pointer.Unbox(value);
			else if (t.IsEnum) Store(Enum.GetUnderlyingType(t), p, Convert.ChangeType(value, Enum.GetUnderlyingType(t)));
			else if (value is bool b) *p = b ? (byte)1 : (byte)0;
			else if (value is char c) *(char*)p = c;
			else Marshal.StructureToPtr(value, (IntPtr)p, false);
		}
	}

	// The game called a hooked method.
	[UnmanagedCallersOnly]
	static void Run(IntPtr pointer, Target* target, IntPtr unused, byte** at, byte* result)
	{
		var hook = hooks[target->Hook];
		hook.Calls++;
		long start = Measuring ? Stopwatch.GetTimestamp() : 0, before = InOriginals;
		try
		{
			var values = new object[hook.Values.Length];
			for (int i = 0; i < values.Length; i++) values[i] = hook.Values[i].Read(at + i);
			object returned = hook.Patched.Invoke(null, BindingFlags.DoNotWrapExceptions, null, values, null);
			for (int i = 0; i < values.Length; i++) hook.Values[i].WriteBack(at + i, values[i]);
			hook.Result.WriteResult(result, returned);
			hook.FailedInARow = 0;
		}
		catch (Exception e) { Failed(hook, e); }
		if (start != 0) { hook.Time += Stopwatch.GetTimestamp() - start - (InOriginals - before); InOriginals = before; }
	}

	// One that only fails now and then stays, like on Android.
	const int TooOften = 100;
	static void Failed(Hook hook, Exception e)
	{
		hook.Errors++;
		if (++hook.FailedInARow <= 5) Mods.Log.LogError($"A hook on {hook.Name} failed: {e}");
		if (hook.FailedInARow != TooOften) return;
		string mods = string.Join(" and ", Mods.ModsOn(hook.Method));
		try { Mods.Unhook(hook.Method, null); } catch (Exception other) { Mods.Log.LogError(other); Turn(hook, false); }
		Mods.Log.LogError($"The hook on {hook.Name} failed {TooOften} times in a row, so it was turned off.");
		Mods.Tell($"A part of {mods} kept failing and was turned off: {hook.Name}.");
	}
}

// For native hooks, which nothing here needs yet.
class NoDetours : IDetourProvider
{
	public IDetour Create<T>(nint original, T target) where T : Delegate => throw new NotSupportedException("The browser version can't change native code.");
}
