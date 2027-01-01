using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json.Nodes;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;

// Keeps the game running when a mod breaks, and keeps track of what mods do for the debugger.
public static partial class Mods
{
	static readonly Dictionary<Assembly, string> names = new();
	static readonly List<string> news = new();
	static readonly Queue<string> problems = new();

	internal static void Loading(Assembly mod, PluginInfo info) => names[mod] = info.Metadata.Name;
	internal static string NameOf(Assembly mod) => names.TryGetValue(mod, out string name) ? name : mod.GetName().Name;
	internal static void Tell(string text) { lock (news) news.Add(text); }

	internal static void AddProblem(LogEventArgs e)
	{
		// Harmony always says this in a browser, and nothing is wrong.
		if ((e.Level & (LogLevel.Error | LogLevel.Fatal)) == 0 || e.Data is string s && s.StartsWith("Failed to apply stack trace fix")) return;
		problems.Enqueue($"{e.Source.SourceName}: {e.Data}"); if (problems.Count > 50) problems.Dequeue();
	}

	static IEnumerable<Patch> Patches(MethodBase method) =>
		Harmony.GetPatchInfo(method) is { } all ? all.Prefixes.Concat(all.Postfixes).Concat(all.Transpilers).Concat(all.Finalizers).Concat(all.ILManipulators) : [];

	internal static string[] ModsOn(MethodBase method) => Patches(method).Select(p => NameOf(p.PatchMethod.Module.Assembly)).Distinct().ToArray();

	internal static void Unhook(MethodBase method, Assembly mod)
	{
		foreach (var patch in Patches(method).Where(p => mod == null || p.PatchMethod.Module.Assembly == mod).ToArray())
			new Harmony("mods.safety").Unpatch(method, patch.PatchMethod);
	}

	// A mod that stopped halfway through starting could leave the game in a state that it can't get out of.
	internal static void TurnOff(Assembly mod)
	{
		foreach (var method in Harmony.GetAllPatchedMethods().ToArray())
			try { Unhook(method, mod); } catch (Exception e) { Log.LogError($"Could not take a hook off {method.Name}: {e.Message}"); }
		foreach (var type in AccessTools.GetTypesFromAssembly(mod).Where(t => !t.IsAbstract && !t.ContainsGenericParameters && typeof(Il2CppObjectBase).IsAssignableFrom(t)))
			RemoveComponents((IntPtr)typeof(Il2CppClassPointerStore<>).MakeGenericType(type).GetField("NativeClassPtr").GetValue(null));
	}

	delegate IntPtr FindAll(IntPtr type);
	delegate void Destroy(IntPtr component, float after);
	static unsafe void RemoveComponents(IntPtr type)
	{
		if (type == IntPtr.Zero || !IL2CPP.il2cpp_class_is_subclass_of(type, IL2CPP.GetIl2CppClass("UnityEngine.CoreModule.dll", "UnityEngine", "MonoBehaviour"), false)) return;
		IntPtr found = Engine<FindAll>("UnityEngine.ResourcesAPIInternal::FindObjectsOfTypeAll(System.Type)")(IL2CPP.il2cpp_type_get_object(IL2CPP.il2cpp_class_get_type(type)));
		for (uint i = 0; found != IntPtr.Zero && i < IL2CPP.il2cpp_array_length(found); i++)
			Engine<Destroy>("UnityEngine.Object::Destroy(UnityEngine.Object,System.Single)")(((IntPtr*)(found + 16))[i], 0);
	}
	static T Engine<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(IL2CPP.il2cpp_resolve_icall(name));

	// What the player should know since the last time.
	[JSExport] internal static string[] News() { lock (news) { var all = news.ToArray(); news.Clear(); return all; } }

	// Whether the menu or a world has opened, so the game didn't get stuck while starting.
	[JSExport]
	internal static unsafe bool HasStarted()
	{
		IntPtr menu = IL2CPP.GetIl2CppClass("Assembly-CSharp.dll", "", "MenuController"), value;
		IL2CPP.il2cpp_field_static_get_value(IL2CPP.il2cpp_class_get_field_from_name(menu, "Instance"), &value);
		return value != IntPtr.Zero;
	}

	[JSExport] internal static void Measure(bool on) => GameHooks.Measuring = on;

	// For the debugger: every hook with the mods it's from, and the last problems.
	[JSExport]
	internal static string Report()
	{
		var hooks = new JsonArray();
		for (int i = 0; i < GameHooks.All.Count; i++)
			if (GameHooks.All[i] is { On: true } hook) hooks.Add(new JsonObject { ["id"] = i, ["name"] = hook.Name, ["mods"] = string.Join(", ", hook.Mods ??= ModsOn(hook.Method)), ["calls"] = hook.Calls, ["ms"] = hook.Time * 1000.0 / Stopwatch.Frequency, ["errors"] = hook.Errors });
		var loaded = new JsonArray(); foreach (string name in names.Values) loaded.Add(name);
		var last = new JsonArray(); foreach (string problem in problems) last.Add(problem);
		return new JsonObject { ["mods"] = loaded, ["hooks"] = hooks, ["problems"] = last }.ToJsonString();
	}
}
