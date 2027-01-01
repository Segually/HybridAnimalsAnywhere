using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Runtime;

// Functions that go between the game and mods: the game can call a mod's delegate, and a mod can call the game's
// functions. Both sides need the exact WebAssembly type of a function, so mods.js makes a small one for each type.
public static unsafe partial class GameFunctions
{
	// Values are passed in places of 8 bytes, one for each.
	const int Place = 8;

	[JSImport("makeCallback", "mods")] private static partial int MakeCallback(string types, int number, int run);
	[JSImport("makeCaller", "mods")] private static partial int MakeCaller(string types);
	[JSImport("shareFunction", "mods")] internal static partial int ShareFunction(int function);

	class Callback { public Delegate Target; public MethodInfo Invoke; public Value[] Values; public Value Result; public int ResultAt = -1; }

	static readonly List<Callback> callbacks = new();
	static readonly Dictionary<IntPtr, Callback> byPointer = new();
	static readonly Dictionary<(Delegate, bool), IntPtr> pointers = new();
	static readonly Dictionary<string, int> callers = new();
	static IntPtr invoker;

	public static void Start()
	{
		invoker = ShareFunction((int)(IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, byte**, byte*, void>)&RunInvoker);
		// Tool adds these to .NET.
		typeof(Marshal).GetField("ModFunctionPointer").SetValue(null, (Func<Delegate, IntPtr>)Pointer);
		typeof(Marshal).GetField("ModFunctionDelegate").SetValue(null, (Func<IntPtr, Type, Delegate>)Delegate);
	}

	// How WebAssembly passes a value: a number of one of its four types, or the address of a struct.
	readonly struct Value
	{
		public readonly Type Type; public readonly char Kind; public readonly bool ByAddress;

		public Value(Type type, bool byAddress = false)
		{
			Type = type;
			if (byAddress) { ByAddress = true; Kind = 'i'; return; }
			while (true)
			{
				if (type.IsEnum) type = Enum.GetUnderlyingType(type);
				if (type == typeof(void)) { Kind = 'v'; return; }
				if (type == typeof(float)) { Kind = 'f'; return; }
				if (type == typeof(double)) { Kind = 'd'; return; }
				if (type == typeof(long) || type == typeof(ulong)) { Kind = 'j'; return; }
				Kind = 'i';
				if (!type.IsValueType || type.IsPrimitive) return;
				// A struct with one field is passed as that field.
				var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (fields.Length != 1) { ByAddress = true; return; }
				type = fields[0].FieldType;
			}
		}

		public object Read(byte* at)
		{
			if (ByAddress) at = *(byte**)at;
			if (Type.IsPointer || Type.IsByRef) return System.Reflection.Pointer.Box(*(void**)at, Type.IsByRef ? Type.GetElementType().MakePointerType() : Type);
			if (Type == typeof(bool)) return *at != 0;
			if (Type == typeof(char)) return *(char*)at;
			if (Type.IsEnum) return Enum.ToObject(Type, Marshal.PtrToStructure((IntPtr)at, Enum.GetUnderlyingType(Type)));
			return Marshal.PtrToStructure((IntPtr)at, Type);
		}

		public void Write(byte* at, object value)
		{
			if (Kind == 'v') return;
			if (Type.IsPointer) *(void**)at = System.Reflection.Pointer.Unbox(value);
			else if (value is bool b) *at = b ? (byte)1 : (byte)0;
			else if (value is char c) *(char*)at = c;
			else if (Type.IsEnum) Marshal.StructureToPtr(Convert.ChangeType(value, Enum.GetUnderlyingType(Type)), (IntPtr)at, false);
			else if (value != null) Marshal.StructureToPtr(value, (IntPtr)at, false);
		}
	}

	static string Types(Value[] values, Value result) =>
		(result.ByAddress ? "v" : result.Kind.ToString()) + (result.ByAddress ? "i" : "") + string.Concat(values.Select(v => v.Kind));

	// A function in the game's table that calls the delegate.
	static IntPtr Pointer(Delegate target) => Pointer(target, null);

	// The same for one of the game's own delegate types, which Il2CppInterop makes from a mod's (see Classes in Tool/Program.cs).
	public static IntPtr Pointer(Delegate target, Type gameType)
	{
		if (target == null || target.GetType().Name.StartsWith("InvokerDelegate")) return invoker;
		// The game has one function for all kinds of Action<T> that it has no special one for. It passes every T by address.
		bool shared = false; ParameterInfo[] generic = null; bool genericResult = false;
		if (gameType is { IsGenericType: true })
		{
			var definition = gameType.GetGenericTypeDefinition().GetMethod("Invoke");
			generic = definition.GetParameters(); genericResult = IsAny(definition.ReturnType);
			var method = IL2CPP.il2cpp_class_get_method_from_name(Il2CppClassPointerStore.GetNativeClassPointer(gameType), "Invoke", generic.Length);
			const int FlagsAt = 47, SharedFlag = 8; // has_full_generic_sharing_signature in the game's MethodInfo
			shared = (((byte*)method)[FlagsAt] & SharedFlag) != 0;
		}
		if (pointers.TryGetValue((target, shared), out var pointer)) return pointer;

		var invoke = target.GetType().GetMethod("Invoke");
		// The first is the object, and the last is the method itself. Objects are passed the same way in both cases.
		var values = invoke.GetParameters().Select((p, i) => new Value(p.ParameterType, shared && i > 0 && i <= generic.Length && IsAny(generic[i - 1].ParameterType) && p.ParameterType != typeof(IntPtr))).ToArray();
		var callback = new Callback { Target = target, Invoke = invoke, Values = values, Result = new Value(invoke.ReturnType) };
		string types = Types(values, callback.Result);
		if (shared && genericResult) { callback.ResultAt = values.Length - 1; types = "v" + string.Concat(values.Select(v => v.Kind)) + "i"; }
		// The game also passes the method itself. Il2CppInterop leaves that out here, which only WebAssembly minds.
		if (target.GetType().Name == "VoidCtorDelegate") types += "i";
		callbacks.Add(callback);
		pointer = MakeCallback(types, callbacks.Count - 1, (int)(IntPtr)(delegate* unmanaged<int, byte*, byte*, void>)&Run);
		byPointer[pointer] = callback;
		return pointers[(target, shared)] = pointer;
	}

	static bool IsAny(Type type) => type.IsGenericParameter || type.IsValueType && type.ContainsGenericParameters;

	[UnmanagedCallersOnly]
	static void Run(int number, byte* at, byte* result)
	{
		var callback = callbacks[number];
		*(long*)result = 0;
		if (callback.ResultAt >= 0) result = *(byte**)(at + callback.ResultAt * Place);
		else if (callback.Result.ByAddress) { result = *(byte**)at; at += Place; }
		var values = new object[callback.Values.Length];
		for (int i = 0; i < values.Length; i++) values[i] = callback.Values[i].Read(at + (callback.ResultAt >= 0 && i >= callback.ResultAt ? i + 1 : i) * Place);
		Run(callback, values, result);
	}

	// Every method has one of these next to it, which takes the values in another way.
	[UnmanagedCallersOnly]
	static void RunInvoker(IntPtr pointer, IntPtr method, IntPtr target, byte** at, byte* result)
	{
		var callback = byPointer[pointer];
		var values = new object[callback.Values.Length];
		values[0] = target;
		for (int i = 1; i < values.Length; i++)
		{
			var value = callback.Values[i];
			if (value.Type == typeof(Il2CppMethodInfo*)) values[i] = System.Reflection.Pointer.Box((void*)method, value.Type);
			else if (value.Type == typeof(IntPtr)) values[i] = (IntPtr)at[i - 1];
			else if (value.Type.IsPointer || value.Type.IsByRef || value.ByAddress) values[i] = value.Read((byte*)(at + i - 1));
			else values[i] = value.Read(at[i - 1]);
		}
		Run(callback, values, result);
	}

	static void Run(Callback callback, object[] values, byte* result)
	{
		try
		{
			object returned = callback.Invoke.Invoke(callback.Target, BindingFlags.DoNotWrapExceptions, null, values, null);
			if (result != null) callback.Result.Write(result, returned);
		}
		catch (Exception e) { Mods.Log.LogError($"{callback.Target.Method.Name} failed: {e}"); }
	}

	// A delegate that calls one of the game's functions.
	static Delegate Delegate(IntPtr pointer, Type type)
	{
		if (byPointer.TryGetValue(pointer, out var callback) && type.IsInstanceOfType(callback.Target)) return callback.Target;
		var invoke = type.GetMethod("Invoke"); var parameters = invoke.GetParameters().Select(p => p.ParameterType).ToArray();
		var values = parameters.Select(p => new Value(p)).ToArray(); var result = new Value(invoke.ReturnType);
		string types = Types(values, result);
		if (!callers.TryGetValue(types, out int caller)) callers[types] = caller = MakeCaller(types);

		var method = new DynamicMethod("Game_" + type.Name, invoke.ReturnType, parameters, typeof(GameFunctions).Module, true);
		var il = method.GetILGenerator();
		var at = il.DeclareLocal(typeof(IntPtr)); var back = il.DeclareLocal(typeof(IntPtr));
		void Reserve(int size, LocalBuilder local) { il.Emit(OpCodes.Ldc_I4, size); il.Emit(OpCodes.Conv_U); il.Emit(OpCodes.Localloc); il.Emit(OpCodes.Stloc, local); }
		int offset = result.ByAddress ? Place : 0;
		Reserve(offset + values.Length * Place + Place, at);
		Reserve(result.ByAddress ? Marshal.SizeOf(result.Type) + Place : Place, back);
		if (result.ByAddress) { il.Emit(OpCodes.Ldloc, at); il.Emit(OpCodes.Ldloc, back); il.Emit(OpCodes.Stind_I); }
		for (int i = 0; i < values.Length; i++)
		{
			il.Emit(OpCodes.Ldloc, at); il.Emit(OpCodes.Ldc_I4, offset + i * Place); il.Emit(OpCodes.Add);
			if (values[i].ByAddress) { il.Emit(OpCodes.Ldarga, (short)i); il.Emit(OpCodes.Conv_U); il.Emit(OpCodes.Stind_I); }
			else if (parameters[i].IsByRef || parameters[i].IsPointer) { il.Emit(OpCodes.Ldarg, (short)i); il.Emit(OpCodes.Conv_U); il.Emit(OpCodes.Stind_I); }
			else { il.Emit(OpCodes.Ldarg, (short)i); il.Emit(OpCodes.Stobj, parameters[i]); }
		}
		il.Emit(OpCodes.Ldc_I4, caller); il.Emit(OpCodes.Ldc_I4, (int)pointer); il.Emit(OpCodes.Ldloc, at); il.Emit(OpCodes.Ldloc, back);
		il.Emit(OpCodes.Call, typeof(GameFunctions).GetMethod(nameof(Call), BindingFlags.Static | BindingFlags.NonPublic));
		if (result.Kind != 'v') { il.Emit(OpCodes.Ldloc, back); il.Emit(OpCodes.Ldobj, result.Type); }
		il.Emit(OpCodes.Ret);
		return method.CreateDelegate(type);
	}

	static void Call(int caller, int function, IntPtr at, IntPtr result) => ((delegate* unmanaged<int, IntPtr, IntPtr, void>)caller)(function, at, result);
}
