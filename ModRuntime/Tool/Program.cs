using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

switch (args)
{
	case ["hooks", var dlls, .. var folders]: foreach (string dll in dlls.Split(';')) Hooks.Add(dll, folders); break;
	case ["keep", var to]: Libraries.Keep(Libraries.Find(), to); break;
	case ["libraries", var to]: Libraries.Convert(Libraries.Find(), to); break;
	case ["browser", var to, .. var files]: Browser.Change(to, files); break;
	default: Console.Error.WriteLine("hooks <libraries of the game, with ; between them> <folders with the libraries they use> | keep <link.xml to make> | libraries <to folder> | browser <to folder> <libraries>"); return 1;
}
return 0;

// WebAssembly code can't be changed while it runs, so every method of the game gets a place for a mod's hook at build
// time. "Method" becomes: if (ModHooks.h12 != 0) return ModHooks.h12(...); return Method$orig$12(...);
// Constructors too: the object already exists when its constructor is called, so the rest of it can be an ordinary method.
static class Hooks
{
	public static void Add(string path, string[] folders)
	{
		var resolver = new DefaultAssemblyResolver();
		resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
		foreach (string folder in folders) resolver.AddSearchDirectory(folder);
		using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver, InMemory = true });
		if (module.GetType("ModHooks") != null) { Console.WriteLine("Already has hooks."); return; }
		var hooks = new TypeDefinition("", "ModHooks", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, module.TypeSystem.Object);
		int count = 0;
		foreach (var type in module.GetTypes().ToArray())
		{
			if (type.IsValueType || type.IsInterface || type.HasGenericParameters || type.Name.StartsWith('<') && type.DeclaringType == null) continue;
			foreach (var method in type.Methods.ToArray())
			{
				if (!method.HasBody || method.IsConstructor && method.IsStatic || method.HasGenericParameters || method.CallingConvention == MethodCallingConvention.VarArg) continue;
				var slot = new FieldDefinition("h" + count, FieldAttributes.Public | FieldAttributes.Static, module.TypeSystem.IntPtr);
				hooks.Fields.Add(slot);
				type.Methods.Add(Split(method, slot, count++));
			}
		}
		module.Types.Add(hooks);
		var result = new MemoryStream();
		module.Write(result);
		File.WriteAllBytes(path, result.ToArray());
		Console.WriteLine($"Added {count} hooks to {module.Name}.");
	}

	static MethodDefinition Split(MethodDefinition method, FieldDefinition slot, int index)
	{
		var original = new MethodDefinition($"{method.Name}$orig${index}", MethodAttributes.Public | MethodAttributes.HideBySig | (method.IsStatic ? MethodAttributes.Static : 0), method.ReturnType);
		foreach (var p in method.Parameters) original.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes & ~(ParameterAttributes.HasDefault | ParameterAttributes.HasFieldMarshal), p.ParameterType));
		var from = method.Body; var to = original.Body;
		to.InitLocals = from.InitLocals; to.MaxStackSize = from.MaxStackSize;
		foreach (var v in from.Variables.ToArray()) { from.Variables.Remove(v); to.Variables.Add(v); }
		foreach (var i in from.Instructions)
		{
			if (i.Operand is ParameterDefinition p) i.Operand = p.Index < 0 ? to.ThisParameter : original.Parameters[p.Index];
			to.Instructions.Add(i);
		}
		foreach (var h in from.ExceptionHandlers) to.ExceptionHandlers.Add(h);

		method.Body = new MethodBody(method);
		method.DebugInformation.Scope = null; method.DebugInformation.SequencePoints.Clear();
		var il = method.Body.GetILProcessor();
		var unhooked = il.Create(OpCodes.Nop);
		void Arguments() { for (int i = 0; i < method.Parameters.Count + (method.HasThis ? 1 : 0); i++) il.Emit(OpCodes.Ldarg, method.HasThis ? i == 0 ? method.Body.ThisParameter : method.Parameters[i - 1] : method.Parameters[i]); }
		il.Emit(OpCodes.Ldsfld, slot); il.Emit(OpCodes.Brfalse, unhooked);
		Arguments();
		il.Emit(OpCodes.Ldsfld, slot);
		var site = new CallSite(method.ReturnType);
		if (method.HasThis) site.Parameters.Add(new ParameterDefinition(method.Module.TypeSystem.Object));
		foreach (var p in method.Parameters) site.Parameters.Add(new ParameterDefinition(p.ParameterType));
		il.Emit(OpCodes.Calli, site); il.Emit(OpCodes.Ret);
		il.Append(unhooked);
		Arguments();
		il.Emit(OpCodes.Call, original); il.Emit(OpCodes.Ret);
		return original;
	}
}

// The libraries that mods use to reach the game look its methods up by their number in the Android version. Another
// build numbers them differently, so this changes the lookups to use names.
static class Libraries
{
	// Building a mod makes these from the package of the Android game.
	public static string Find()
	{
		string cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } set ? set : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
		string all = Path.Combine(cache, "bepinex/game-libs/HybridAnimals.GameLibs.Android/2026.3.4/interop");
		string found = Environment.GetEnvironmentVariable("GAME_LIBRARIES") is { Length: > 0 } given ? given : Directory.Exists(all) ? Directory.GetDirectories(all).FirstOrDefault() : null;
		return found ?? throw new DirectoryNotFoundException("Can't find the Android libraries. Build ModRuntime/TestMod first, or set GAME_LIBRARIES to their folder.");
	}

	// Unity leaves out what the game itself doesn't use, and that differs between builds. Mods can use everything that
	// the Android game has, so this makes a list of it for Unity to keep.
	public static void Keep(string from, string to)
	{
		int total = 0;
		using var list = new StreamWriter(to);
		list.WriteLine("<linker>");
		foreach (string path in Directory.GetFiles(from, "*.dll").Order())
		{
			string name = Path.GetFileNameWithoutExtension(path);
			if (name is "__Generated" or "Assembly-CSharp" || name.StartsWith("Google.")) continue;
			using var module = ModuleDefinition.ReadModule(path);
			list.WriteLine($"  <assembly fullname=\"{(name.StartsWith("Il2Cpp") ? name[6..] : name)}\" ignoreIfMissing=\"1\">");
			foreach (var type in module.GetTypes())
			{
				string full = type.FullName.StartsWith("Il2Cpp") ? type.FullName[6..] : type.FullName;
				// Names that C# can't have were changed in these libraries.
				if (full.Contains("__") || full.Contains('<') || full.StartsWith("Interop.")) continue;
				list.WriteLine($"    <type fullname=\"{full}\" preserve=\"all\" />"); total++;
			}
			list.WriteLine("  </assembly>");
		}
		list.WriteLine("</linker>");
		Console.WriteLine($"Keeping {total} types.");
	}

	public static void Convert(string from, string to)
	{
		Directory.CreateDirectory(to);
		var resolver = new DefaultAssemblyResolver(); resolver.AddSearchDirectory(from);
		int total = 0;
		foreach (string path in Directory.GetFiles(from, "*.dll"))
		{
			using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver });
			var loader = new AssemblyNameReference("ModRuntime", new Version(1, 0, 0, 0));
			var find = new MethodReference("Find", module.TypeSystem.IntPtr, new TypeReference("", "GameMethods", module, loader));
			foreach (var t in new[] { module.TypeSystem.IntPtr, module.TypeSystem.Int32, module.TypeSystem.String, module.TypeSystem.String }) find.Parameters.Add(new ParameterDefinition(t));
			bool changed = false;
			var templates = new Dictionary<string, MethodDefinition>();
			foreach (var type in module.GetTypes().ToArray())
			{
				// Some parameters are marked as having a default value that isn't there. .NET stops at those in a browser too.
				foreach (var parameter in type.Methods.SelectMany(m => m.Parameters).Where(p => p.HasDefault && !p.HasConstant)) { parameter.HasDefault = false; changed = true; }
				// Some conversions are from a Func<,> without its types. Nothing can use them, and .NET stops at them in a browser.
				foreach (var broken in type.Methods.Where(m => m.Parameters.Any(p => IsBroken(p.ParameterType))).ToArray()) { type.Methods.Remove(broken); changed = true; }
				if (Regex.IsMatch(type.Name, @"^_.+_d__\d+$")) changed |= AddCoroutineMethods(type, templates);
				foreach (var call in type.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions))
				{
					if (call.Operand is not MethodReference { DeclaringType.FullName: "Il2CppInterop.Runtime.IL2CPP" } original || !replaced.TryGetValue(original.Name, out string ours)) continue;
					var ourMethod = new MethodReference(ours, original.ReturnType, find.DeclaringType); foreach (var p in original.Parameters) ourMethod.Parameters.Add(new ParameterDefinition(p.ParameterType));
					call.Operand = ourMethod; changed = true;
				}
				var start = type.Methods.FirstOrDefault(m => m.Name == ".cctor" && m.HasBody); if (start == null) continue;
				// The name of a class made for a lambda is only numbers, and another build has other ones. Its fields tell which it is.
				foreach (var name in start.Body.Instructions.Where(i => i.Operand is string n && n.Contains("DisplayClass") && i.Next.Operand is MethodReference { Name: "FindType" }))
					name.Operand += "|" + string.Join("|", start.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr && i.Next.Operand is MethodReference { Name: "FindField" }).Select(i => (string)i.Operand));
				var calls = start.Body.Instructions.Where(i => i.Operand is MethodReference { Name: "GetIl2CppMethodByToken" }).ToArray(); if (calls.Length == 0) continue;
				var users = new Dictionary<string, MethodDefinition>();
				foreach (var m in type.Methods.Where(m => m.HasBody && m != start))
					foreach (var i in m.Body.Instructions) if (i.Operand is FieldReference f && f.Name.StartsWith("NativeMethodInfoPtr_")) users.TryAdd(f.Name, m);
				// Methods with <T> use theirs through a class of their own.
				foreach (var store in type.NestedTypes.Where(t => t.Name.StartsWith("MethodInfoStoreGeneric_")))
				{
					var owner = type.Methods.FirstOrDefault(m => m.HasGenericParameters && m.HasBody && m.Body.Instructions.Any(i => i.Operand is FieldReference f && f.DeclaringType.GetElementType().FullName == store.FullName));
					var field = store.Methods.SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<FieldReference>().FirstOrDefault(f => f.Name.StartsWith("NativeMethodInfoPtr_"));
					if (owner != null && field != null) users[field.Name] = owner;
				}
				var il = start.Body.GetILProcessor();
				foreach (var call in calls)
				{
					string field = ((FieldReference)call.Next.Operand).Name;
					string name = Regex.Match(field, "^NativeMethodInfoPtr_(.+?)_(Public|Private|Internal|Protected|PrivateProtected)_").Groups[1].Value, signature = null;
					if (users.TryGetValue(field, out var user)) { if (name == "") name = user.Name; name += (user.HasGenericParameters ? "`" + user.GenericParameters.Count : ""); signature = string.Join('|', user.Parameters.Select(p => p.ParameterType).Prepend(user.ReturnType).Select(Name)); }
					if (name == "GetIl2CppType") name = "GetType"; // the libraries have it under another name
					il.InsertBefore(call, il.Create(OpCodes.Ldstr, name));
					il.InsertBefore(call, signature == null ? il.Create(OpCodes.Ldnull) : il.Create(OpCodes.Ldstr, signature));
					call.Operand = find; changed = true; total++;
				}
			}
			if (module.Assembly.Name.Name == "UnityEngine.AndroidJNIModule") { AddClosing(module, find.DeclaringType); changed = true; }
			if (changed) { if (!module.AssemblyReferences.Contains(loader)) module.AssemblyReferences.Add(loader); module.Write(Path.Combine(to, Path.GetFileName(path))); }
			else File.Copy(path, Path.Combine(to, Path.GetFileName(path)), true);
		}
		Console.WriteLine($"{total} lookups now use names.");
	}

	// Mods ask Android to close the app, for a restart. A browser has no Android, so nothing would happen. See AppClosing.cs.
	static void AddClosing(ModuleDefinition module, TypeReference game)
	{
		foreach (var type in new[] { "UnityEngine.AndroidJNI", "UnityEngine.AndroidJNISafe" }.Select(module.GetType))
			foreach (var (name, ask, argument, result) in new[] { ("GetMethodID", "FindClosing", 1, module.TypeSystem.IntPtr), ("CallVoidMethod", "Close", 1, module.TypeSystem.Boolean) })
				foreach (var method in type.Methods.Where(m => m.Name == name))
				{
					var ours = new MethodReference(ask, result, new TypeReference("", "AppClosing", module, game.Scope)); ours.Parameters.Add(new ParameterDefinition(method.Parameters[argument].ParameterType));
					var il = method.Body.GetILProcessor(); var first = method.Body.Instructions[0];
					void Add(Instruction i) => il.InsertBefore(first, i);
					Add(il.Create(OpCodes.Ldarg, method.Parameters[argument])); Add(il.Create(OpCodes.Call, ours));
					if (name == "GetMethodID") { Add(il.Create(OpCodes.Dup)); Add(il.Create(OpCodes.Brtrue, method.Body.Instructions.Last(i => i.OpCode == OpCodes.Ret))); Add(il.Create(OpCodes.Pop)); }
					else { Add(il.Create(OpCodes.Brfalse, first)); Add(il.Create(OpCodes.Ret)); }
				}
	}

	// What the libraries use to reach the game, and what they use instead. See GameMethods.cs.
	static readonly Dictionary<string, string> replaced = new()
	{
		["il2cpp_runtime_invoke"] = "Invoke", ["GetIl2CppNestedType"] = "FindType", ["GetIl2CppField"] = "FindField",
		["il2cpp_field_get_offset"] = "Offset", ["il2cpp_field_static_get_value"] = "GetStatic", ["il2cpp_field_static_set_value"] = "SetStatic",
	};

	// On Android, the classes of the game's coroutines have these methods and mods hook them, but the package leaves them out.
	static bool AddCoroutineMethods(TypeDefinition type, Dictionary<string, MethodDefinition> templates)
	{
		var start = type.Methods.FirstOrDefault(m => m.Name == ".cctor" && m.HasBody); if (start == null) return false;
		var pointer = start.Body.Instructions.LastOrDefault(i => i.OpCode == OpCodes.Ldsfld && i.Operand is FieldReference { Name: "NativeClassPtr" } && i.Next?.Next?.Operand is MethodReference { Name: "GetIl2CppMethodByToken" }); if (pointer == null) return false;
		bool added = false;
		foreach (var (name, result, kind) in new[]
		{
			("MoveNext", "System.Boolean", "Boolean"), ("System_IDisposable_Dispose", "System.Void", "Void"), ("System_Collections_IEnumerator_Reset", "System.Void", "Void"),
			("System_Collections_Generic_IEnumerator_System_Object__get_Current", "Il2CppSystem.Object", "Object"), ("System_Collections_IEnumerator_get_Current", "Il2CppSystem.Object", "Object"),
		})
		{
			if (type.Methods.Any(m => m.Name == name)) continue;
			// They look the same as any other method with the same result.
			if (!templates.TryGetValue(result, out var template))
				templates[result] = template = type.Module.GetTypes().SelectMany(t => t.Methods).FirstOrDefault(m => m.HasBody && !m.IsStatic && !m.HasParameters && !m.HasGenericParameters && !m.DeclaringType.HasGenericParameters && m.ReturnType.FullName == result
					&& m.Body.Instructions.Count(i => i.Operand is FieldReference) == 1 && m.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name.StartsWith("NativeMethodInfoPtr_")) && m.Body.Instructions.All(i => i.Operand is not MethodReference { Name: "il2cpp_object_get_virtual_method" }));
			if (template == null) continue;
			var field = new FieldDefinition($"NativeMethodInfoPtr_{name}_Private_Virtual_Final_New_{kind}_0", FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly, type.Module.TypeSystem.IntPtr);
			type.Fields.Add(field);
			var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.HideBySig, template.ReturnType); type.Methods.Add(method);
			method.Body.InitLocals = template.Body.InitLocals;
			foreach (var v in template.Body.Variables) method.Body.Variables.Add(new VariableDefinition(v.VariableType));
			var copies = template.Body.Instructions.ToDictionary(i => i, i => { var copy = Instruction.Create(OpCodes.Nop); copy.OpCode = i.OpCode; copy.Operand = i.Operand; return copy; });
			foreach (var i in template.Body.Instructions)
			{
				var copy = copies[i];
				copy.Operand = i.Operand switch
				{
					FieldReference => field, Instruction to => copies[to], VariableDefinition v => method.Body.Variables[v.Index], ParameterDefinition => method.Body.ThisParameter, var other => other,
				};
				method.Body.Instructions.Add(copy);
			}
			var il = start.Body.GetILProcessor(); var end = start.Body.Instructions[^1];
			il.InsertBefore(end, il.Create(OpCodes.Ldsfld, (FieldReference)pointer.Operand)); il.InsertBefore(end, il.Create(OpCodes.Ldc_I4_0));
			il.InsertBefore(end, il.Create(OpCodes.Call, (MethodReference)pointer.Next.Next.Operand)); il.InsertBefore(end, il.Create(OpCodes.Stsfld, field));
			added = true;
		}
		return added;
	}

	static bool IsBroken(TypeReference type) => type is GenericInstanceType g && (Regex.Match(g.ElementType.Name, "`(\\d+)$") is { Success: true } count && int.Parse(count.Groups[1].Value) != g.GenericArguments.Count || g.GenericArguments.Any(IsBroken));

	// The type's name as the game knows it, without the characters that differ between the two.
	static string Name(TypeReference type)
	{
		if (type is ByReferenceType r) return Name(r.ElementType) + "&";
		if (type is PointerType p) return Name(p.ElementType) + "*";
		if (type is GenericInstanceType g)
		{
			if (g.ElementType.Name is "Il2CppStructArray`1" or "Il2CppReferenceArray`1" or "Il2CppArrayBase`1") return Name(g.GenericArguments[0]) + "[]";
			return Name(g.ElementType) + "<" + string.Join(",", g.GenericArguments.Select(Name)) + ">";
		}
		if (type.Name == "Il2CppStringArray") return "System.String[]";
		string full = Regex.Replace(type.FullName.Replace('/', '.'), "`\\d+", "");
		return Regex.Replace(full.StartsWith("Il2Cpp") ? full[6..] : full, "[^A-Za-z0-9_.]", "_");
	}
}

// Small changes to .NET and to the library between mods and the game, for things that work differently in a browser.
// What they call instead is in the Runtime folder.
static class Browser
{
	public static void Change(string to, string[] files)
	{
		Directory.CreateDirectory(to);
		foreach (string file in files)
		{
			using var module = ModuleDefinition.ReadModule(file, new ReaderParameters { InMemory = true });
			switch (module.Assembly.Name.Name)
			{
				case "System.Private.CoreLib": Callbacks(module); break;
				case "Il2CppInterop.Runtime": Classes(module); break;
				case "BepInEx.Core": Loader(module); break;
				case "0Harmony": Variables(module); Patches(module); break;
				case "MonoMod.Utils": Variables(module); break;
				case "AssetRipper.TextureDecoder": foreach (var m in module.GetTypes().SelectMany(t => t.Methods)) m.AggressiveInlining = false; break; // or compiling it needs more than 10 GB of memory
				default: throw new ArgumentException("Nothing to change in " + file);
			}
			module.Write(Path.Combine(to, Path.GetFileName(file)));
		}
	}

	static MethodDefinition Method(ModuleDefinition module, string type, string name, params string[] parameters) =>
		module.GetType(type).Methods.Single(m => m.Name == name && !m.HasGenericParameters && m.Parameters.Select(p => p.ParameterType.Name).SequenceEqual(parameters));

	// Lets GameFunctions make the functions that go between the game and mods: .NET can't make new ones in a browser.
	static void Callbacks(ModuleDefinition module)
	{
		var marshal = module.GetType("System.Runtime.InteropServices.Marshal");
		void Ask(string field, MethodDefinition method)
		{
			var types = method.Parameters.Select(p => p.ParameterType.Name == "RuntimeType" ? module.GetType("System.Type") : p.ParameterType).Append(method.ReturnType).ToArray();
			var func = module.GetType("System.Func`" + types.Length);
			var closed = new GenericInstanceType(func); foreach (var t in types) closed.GenericArguments.Add(t);
			var invoke = new MethodReference("Invoke", func.GenericParameters[^1], closed) { HasThis = true };
			for (int i = 0; i < types.Length - 1; i++) invoke.Parameters.Add(new ParameterDefinition(func.GenericParameters[i]));
			var ask = new FieldDefinition(field, FieldAttributes.Public | FieldAttributes.Static, closed); marshal.Fields.Add(ask);
			var il = method.Body.GetILProcessor(); var first = method.Body.Instructions[0];
			void Add(Instruction i) => il.InsertBefore(first, i);
			Add(il.Create(OpCodes.Ldsfld, ask)); Add(il.Create(OpCodes.Brfalse, first)); Add(il.Create(OpCodes.Ldsfld, ask));
			foreach (var p in method.Parameters) Add(il.Create(OpCodes.Ldarg, p));
			Add(il.Create(OpCodes.Callvirt, invoke)); Add(il.Create(OpCodes.Ret));
		}
		Ask("ModFunctionPointer", Method(module, marshal.FullName, "GetFunctionPointerForDelegate", "Delegate"));
		Ask("ModFunctionDelegate", Method(module, marshal.FullName, "GetDelegateForFunctionPointerInternal", "IntPtr", "RuntimeType"));

		// Precompiled methods aren't in the list of callers, so there are none of .NET's own to skip. See GameAssembly.c.
		var two = module.GetType("System.Diagnostics.StackTrace").Methods.Single(m => m.Name == "InitializeForCurrentThread").Body.Instructions.First(i => i.OpCode == OpCodes.Ldc_I4_2 && i.Next.OpCode == OpCodes.Add);
		two.OpCode = OpCodes.Ldc_I4_0;
		foreach (var method in module.GetTypes().SelectMany(t => t.Methods)) method.IsSynchronized = false;
	}

	// Both make .NET's LocalBuilder themselves, for hooks that rewrite a method. Newer versions of .NET have that under another name.
	static void Variables(ModuleDefinition module)
	{
		foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.IsConstructor && m.IsStatic && m.HasBody))
			foreach (var load in method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldtoken && i.Operand is TypeReference { FullName: "System.Reflection.Emit.LocalBuilder" }).ToArray())
			{
				var type = ((MethodReference)load.Next.Operand).DeclaringType;
				var find = new MethodReference("GetType", type, type); find.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
				load.OpCode = OpCodes.Ldstr; load.Operand = "System.Reflection.Emit.RuntimeLocalBuilder"; load.Next.Operand = find;
			}
	}

	static void Patches(ModuleDefinition module)
	{
		// Precompiled code can't start methods that are only for one thread at a time. There is only one here anyway.
		foreach (var method in module.GetTypes().SelectMany(t => t.Methods)) method.IsSynchronized = false;

		// PatchAll() looks for the mod that called it one step back, but precompiled code isn't part of those steps.
		var all = module.GetType("HarmonyLib.Harmony").Methods.Single(m => m.Name == "PatchAll" && m.Parameters.Count == 0);
		var patch = all.DeclaringType.Methods.Single(m => m.Name == "PatchAll" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "Assembly");
		var runtime = new AssemblyNameReference("ModRuntime", new Version(1, 0, 0, 0)); module.AssemblyReferences.Add(runtime);
		all.Body = new MethodBody(all); var il = all.Body.GetILProcessor();
		il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Call, new MethodReference("Caller", patch.Parameters[0].ParameterType, new TypeReference("", "Mods", module, runtime)));
		il.Emit(OpCodes.Call, patch); il.Emit(OpCodes.Ret);
	}

	// BepInEx notices changed files by their MD5, which .NET doesn't have in a browser.
	static void Loader(ModuleDefinition module)
	{
		var hash = module.GetType("BepInEx.Utility").Methods.Single(m => m.Name == "HashStream");
		var runtime = new AssemblyNameReference("ModRuntime", new Version(1, 0, 0, 0)); module.AssemblyReferences.Add(runtime);
		var ours = new MethodReference("Checksum", module.TypeSystem.String, new TypeReference("", "Mods", module, runtime)); ours.Parameters.Add(new ParameterDefinition(hash.Parameters[0].ParameterType));
		hash.Body = new MethodBody(hash); var il = hash.Body.GetILProcessor();
		il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Call, ours); il.Emit(OpCodes.Ret);

		// Patchers can change the method that looks for mods. The changed copy must still be able to call this one.
		module.GetType("BepInEx.Bootstrap.BaseChainloader`1").Methods.Single(m => m.Name == "DiscoverPluginsFrom").IsPublic = true;
	}

	// Lets mods add their own classes to the game, without the changes to the game's machine code that this needs elsewhere.
	static void Classes(ModuleDefinition module)
	{
		const string helpers = "Il2CppInterop.Runtime.Injection.InjectorHelpers";
		var type = module.GetType(helpers);
		var runtime = new AssemblyNameReference("ModRuntime", new Version(1, 0, 0, 0)); module.AssemblyReferences.Add(runtime);
		MethodReference Ours(string name, TypeReference result, TypeReference parameter)
		{
			var method = new MethodReference(name, result, new TypeReference("", "GameClasses", module, runtime)); method.Parameters.Add(new ParameterDefinition(parameter));
			return method;
		}

		// These look for the game's machine code.
		string[] skip = { "Il2CppModule", "Il2CppHandle" };
		var start = type.Methods.Single(m => m.Name == ".cctor").Body; var il = start.GetILProcessor();
		var part = new List<Instruction>();
		foreach (var i in start.Instructions.ToArray())
		{
			part.Add(i);
			if (i.OpCode != OpCodes.Stsfld || i.Operand is not FieldReference f || f.DeclaringType.FullName != helpers) continue;
			if (skip.Contains(f.Name)) foreach (var p in part) il.Remove(p);
			part.Clear();
		}

		var setup = type.Methods.Single(m => m.Name == "Setup"); setup.Body = new MethodBody(setup); il = setup.Body.GetILProcessor();
		var init = type.Fields.Single(f => f.Name == "ClassInit"); var kind = init.FieldType.Resolve();
		var done = il.Create(OpCodes.Ret);
		il.Emit(OpCodes.Ldsfld, init); il.Emit(OpCodes.Brtrue, done);
		il.Emit(OpCodes.Call, type.Methods.Single(m => m.Name == "CreateInjectedAssembly"));
		il.Emit(OpCodes.Ldnull);
		il.Emit(OpCodes.Ldftn, Ours("Initialize", module.TypeSystem.Void, kind.Methods.Single(m => m.Name == "Invoke").Parameters[0].ParameterType));
		il.Emit(OpCodes.Newobj, kind.Methods.Single(m => m.Name == ".ctor")); il.Emit(OpCodes.Stsfld, init);
		il.Append(done);

		var token = type.Methods.Single(m => m.Name == "CreateClassToken"); token.Body = new MethodBody(token); il = token.Body.GetILProcessor();
		il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Call, Ours("Describe", module.TypeSystem.Int64, module.TypeSystem.IntPtr)); il.Emit(OpCodes.Ret);

		// To find an enum it asks for the file of its library, but the libraries here are only in memory.
		foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
			foreach (var call in method.Body.Instructions.Where(i => i.Operand is MethodReference { FullName: "System.String System.Reflection.Module::get_Name()" }))
				call.Operand = new MethodReference("get_ScopeName", module.TypeSystem.String, ((MethodReference)call.Operand).DeclaringType) { HasThis = true };

		// Which function the game needs for a delegate also depends on the game's own type for it.
		var convert = module.GetType("Il2CppInterop.Runtime.DelegateSupport").Methods.Single(m => m.Name == "ConvertDelegate");
		var ask = convert.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "GetFunctionPointerForDelegate" });
		var getType = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<MethodReference>().First(m => m.Name == "GetTypeFromHandle");
		il = convert.Body.GetILProcessor();
		il.InsertBefore(ask, il.Create(OpCodes.Ldtoken, convert.GenericParameters[0])); il.InsertBefore(ask, il.Create(OpCodes.Call, getType));
		var pointer = new MethodReference("Pointer", module.TypeSystem.IntPtr, new TypeReference("", "GameFunctions", module, runtime));
		pointer.Parameters.Add(new ParameterDefinition(convert.Parameters[0].ParameterType)); pointer.Parameters.Add(new ParameterDefinition(getType.ReturnType));
		ask.OpCode = OpCodes.Call; ask.Operand = pointer;

		// GameFunctions has one that works for every method.
		var invoker = module.GetType("Il2CppInterop.Runtime.Injection.ClassInjector").Methods.Single(m => m.Name == "GetOrCreateInvoker");
		invoker.Body = new MethodBody(invoker); il = invoker.Body.GetILProcessor(); il.Emit(OpCodes.Ldnull); il.Emit(OpCodes.Ret);
	}
}
