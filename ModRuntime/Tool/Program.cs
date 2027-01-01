using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

switch (args)
{
	case ["hooks", var dll, .. var folders]: Hooks.Add(dll, folders); break;
	case ["libraries", var from, var to]: Libraries.Convert(from, to); break;
	default: Console.Error.WriteLine("hooks <Assembly-CSharp.dll> <folders with the libraries it uses> | libraries <from folder> <to folder>"); return 1;
}
return 0;

// WebAssembly code can't be changed while it runs, so every method of the game gets a place for a mod's hook at build
// time. "Method" becomes: if (ModHooks.h12 != 0) return ModHooks.h12(...); return Method$orig$12(...);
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
				if (!method.HasBody || method.IsConstructor || method.HasGenericParameters || method.CallingConvention == MethodCallingConvention.VarArg) continue;
				var slot = new FieldDefinition("h" + count, FieldAttributes.Public | FieldAttributes.Static, module.TypeSystem.IntPtr);
				hooks.Fields.Add(slot);
				type.Methods.Add(Split(method, slot, count++));
			}
		}
		module.Types.Add(hooks);
		var result = new MemoryStream();
		module.Write(result);
		File.WriteAllBytes(path, result.ToArray());
		Console.WriteLine($"Added {count} hooks.");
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
			foreach (var type in module.GetTypes().ToArray())
			{
				var start = type.Methods.FirstOrDefault(m => m.Name == ".cctor" && m.HasBody); if (start == null) continue;
				var calls = start.Body.Instructions.Where(i => i.Operand is MethodReference { Name: "GetIl2CppMethodByToken" }).ToArray(); if (calls.Length == 0) continue;
				var users = new Dictionary<string, MethodDefinition>();
				foreach (var m in type.Methods.Where(m => m.HasBody && m != start))
					foreach (var i in m.Body.Instructions) if (i.Operand is FieldReference f && f.Name.StartsWith("NativeMethodInfoPtr_")) users.TryAdd(f.Name, m);
				var il = start.Body.GetILProcessor();
				foreach (var call in calls)
				{
					string field = ((FieldReference)call.Next.Operand).Name;
					string name, signature = null;
					if (users.TryGetValue(field, out var user)) { name = user.Name; signature = string.Join('|', user.Parameters.Select(p => p.ParameterType).Prepend(user.ReturnType).Select(Name)); }
					else name = Regex.Match(field, "^NativeMethodInfoPtr_(.+?)_(Public|Private|Internal|Protected|PrivateProtected)_").Groups[1].Value;
					il.InsertBefore(call, il.Create(OpCodes.Ldstr, name));
					il.InsertBefore(call, signature == null ? il.Create(OpCodes.Ldnull) : il.Create(OpCodes.Ldstr, signature));
					call.Operand = find; changed = true; total++;
				}
			}
			if (changed) { module.AssemblyReferences.Add(loader); module.Write(Path.Combine(to, Path.GetFileName(path))); }
			else File.Copy(path, Path.Combine(to, Path.GetFileName(path)), true);
		}
		Console.WriteLine($"{total} lookups now use names.");
	}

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
