using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using BepInEx.Preloader.Core.Patching;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using Il2CppInterop.Runtime.Runtime;
using Il2CppInterop.Runtime.Startup;
using Cecil = Mono.Cecil;
using MonoMod.Utils;

public static class Program
{
	public static void Main() => AssemblyLoadContext.Default.Resolving += (_, name) => Mods.Find(name.Name);
}

public static partial class Mods
{
	const string Game = "/game/", Root = Game + "BepInEx/";
	static readonly Dictionary<string, byte[]> libraries = new();
	static readonly Dictionary<string, (long Size, DateTime Time)> kept = new();
	internal static ManualLogSource Log;

	class ConsoleListener : ILogListener
	{
		public LogLevel LogLevelFilter => LogLevel.All;
		public void LogEvent(object sender, LogEventArgs e) { Console.WriteLine(e.ToString()); AddProblem(e); }
		public void Dispose() { }
	}

	public static string Checksum(Stream file) => Convert.ToHexStringLower(SHA256.HashData(file));

	// The mod that called Harmony. See Patches in Tool/Program.cs.
	public static Assembly Caller() => new System.Diagnostics.StackTrace().GetFrames().Select(f => f.GetMethod()?.Module.Assembly).First(a => a != null && a != typeof(Harmony).Assembly && a != typeof(Mods).Assembly);

	// Mods may ask for another version of a library than the one here.
	internal static Assembly Find(string name)
	{
		var found = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
		if (found != null || !libraries.Remove(name, out byte[] file)) return found;
		return AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(file));
	}

	[JSExport] internal static void AddLibrary(string name, byte[] file) => libraries[name] = file;

	[JSExport]
	internal static void Write(string path, byte[] file)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(Root + path));
		File.WriteAllBytes(Root + path, file);
	}

	[JSExport] internal static byte[] Read(string path) => File.ReadAllBytes(Root + path);

	// The files that mods made or changed since the last time. The ones that are gone start with "-".
	[JSExport]
	internal static string[] Changes()
	{
		var changes = new List<string>(); var all = new HashSet<string>();
		foreach (string folder in new[] { "config", "patchers", "plugins" })
		{
			if (!Directory.Exists(Root + folder)) continue;
			foreach (var file in new DirectoryInfo(Root + folder).EnumerateFiles("*", SearchOption.AllDirectories))
			{
				string path = file.FullName[Root.Length..]; all.Add(path);
				if (kept.TryGetValue(path, out var before) && before == (file.Length, file.LastWriteTimeUtc)) continue;
				kept[path] = (file.Length, file.LastWriteTimeUtc); changes.Add(path);
			}
		}
		foreach (string path in kept.Keys.Where(k => !all.Contains(k)).ToArray()) { kept.Remove(path); changes.Add("-" + path); }
		return changes.ToArray();
	}

	// Some mods contain a patcher, which changes BepInEx before it loads mods. They would install it and ask for a restart.
	static void AddPatchers()
	{
		foreach (string file in Directory.GetFiles(Paths.PluginPath, "*.dll", SearchOption.AllDirectories))
			try
			{
				using var mod = Cecil.ModuleDefinition.ReadModule(file);
				foreach (var resource in mod.Resources.OfType<Cecil.EmbeddedResource>().Where(r => r.Name.EndsWith(".dll")))
				{
					byte[] inside = resource.GetResourceData();
					using var patcher = Cecil.ModuleDefinition.ReadModule(new MemoryStream(inside));
					string path = "patchers/" + Path.GetFileName(resource.Name);
					if (File.Exists(Root + path) || !patcher.Types.Any(t => t.CustomAttributes.Any(a => a.AttributeType.Name == "PatcherPluginInfoAttribute"))) continue;
					Write(path, inside);
					var made = new FileInfo(Root + path); kept[path] = (made.Length, made.LastWriteTimeUtc); // comes with the mod, so not kept itself
				}
			}
			catch (BadImageFormatException) { }
	}

	// UniverseLib, which many mods have inside, only lets its own windows be selected. Android's keyboard doesn't need that,
	// but here keys only go to the selected text field, so nothing could be typed in the game's own.
	static void AllowTyping(Assembly library)
	{
		if (!library.GetName().Name.StartsWith("UniverseLib")) return;
		library.GetType("UniverseLib.Config.ConfigManager")?.GetProperty("Allow_UI_Selection_Outside_UIBase")?.SetValue(null, true);
	}

	// Adds all other mods to HAModHelper's list of mods that are off. Says if that changed anything.
	[JSExport]
	internal static bool TurnOffAllExcept(string helper)
	{
		string path = Root + "config/hamh.json";
		JsonObject settings = null;
		try { settings = JsonNode.Parse(File.ReadAllText(path)) as JsonObject; } catch (Exception e) when (e is IOException or JsonException) { }
		settings ??= new JsonObject();
		var off = (settings["Disabled"] as JsonArray)?.Select(id => id?.ToString()).ToHashSet() ?? new();
		int before = off.Count;
		foreach (string file in Directory.GetFiles(Root + "plugins", "*.dll", SearchOption.AllDirectories).Where(f => f != Root + helper))
			try
			{
				using var mod = Cecil.ModuleDefinition.ReadModule(file);
				foreach (var type in mod.Types)
					foreach (var about in type.CustomAttributes.Where(a => a.AttributeType.Name == "BepInPlugin")) off.Add((string)about.ConstructorArguments[0].Value);
			}
			catch (BadImageFormatException) { }
		if (off.Count == before) return false;
		settings["Disabled"] = new JsonArray(off.Select(id => (JsonNode)id).ToArray());
		Directory.CreateDirectory(Root + "config");
		File.WriteAllText(path, settings.ToJsonString());
		return true;
	}

	[System.Runtime.InteropServices.DllImport("GameAssembly")] private static extern int mods_fix_stack();

	[JSExport]
	internal static void Load()
	{
		if (mods_fix_stack() == 0) Console.WriteLine("Mods can't see what calls them.");
		Directory.CreateDirectory(Root + "core");
		Directory.CreateDirectory(Game + "HybridAnimals_Data/Managed");
		Paths.SetExecutablePath(Game + "HybridAnimals.exe", Root.TrimEnd('/'));
		foreach (string folder in new[] { Paths.PluginPath, Paths.PatcherPluginPath, Paths.ConfigPath }) Directory.CreateDirectory(folder);
		Logger.Listeners.Add(new ConsoleListener());
		Logger.Sources.Add(new HarmonyLogSource());
		Log = Logger.CreateLogSource("BepInEx");
		Il2CppInteropRuntime.Create(new RuntimeConfiguration { UnityVersion = new Version(2021, 3, 45), DetourProvider = new NoDetours() }).Start();
		// Without a way to know when the game frees an object, a kept copy could belong to another one by now.
		typeof(Il2CppObjectPool).GetProperty("DisableCaching", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, true);
		GameFunctions.Start();
		GamePatcher.Start();
		GameBundles.Start();
		LoaderPatcher.Start();
		foreach (string name in libraries.Keys.ToArray())
			try { Find(name); } catch (Exception e) { Log.LogWarning($"{name} could not load: {e.Message}"); }
		AppDomain.CurrentDomain.AssemblyLoad += (_, e) => AllowTyping(e.LoadedAssembly);
		AddPatchers();
		foreach (string file in Directory.GetFiles(Paths.PatcherPluginPath, "*.dll"))
			try
			{
				foreach (var type in Assembly.LoadFrom(file).GetTypes())
					if (!type.IsAbstract && typeof(BasePatcher).IsAssignableFrom(type)) ((BasePatcher)Activator.CreateInstance(type)).Initialize();
			}
			catch (Exception e) { Log.LogError($"{Path.GetFileName(file)} could not load: {e}"); }
		// BepInEx looks at a mod's types before loading it, up to the one every type starts from. .NET itself isn't a file here.
		var system = Cecil.AssemblyDefinition.CreateAssembly(new Cecil.AssemblyNameDefinition("System.Runtime", new Version(10, 0, 0, 0)), "System.Runtime", Cecil.ModuleKind.Dll);
		system.MainModule.Types.Add(new Cecil.TypeDefinition("System", "Object", Cecil.TypeAttributes.Public | Cecil.TypeAttributes.Class));
		TypeLoader.AssemblyResolve += (_, name) => name.Name == "System.Runtime" ? system : null;

		var loader = new ModLoader();
		IL2CPPChainloader.Instance = loader;
		loader.Execute();
	}
}

// BepInEx's own loader. Only starting it is different here.
class ModLoader : IL2CPPChainloader
{
	public override BasePlugin LoadPlugin(PluginInfo pluginInfo, Assembly pluginAssembly)
	{
		Mods.Loading(pluginAssembly, pluginInfo);
		try { return base.LoadPlugin(pluginInfo, pluginAssembly); }
		catch
		{
			Mods.Tell($"{pluginInfo.Metadata.Name} could not start, so it is off this time.");
			try { Mods.TurnOff(pluginAssembly); } catch (Exception e) { Mods.Log.LogError($"Could not turn off all of {pluginInfo.Metadata.Name}: {e}"); }
			throw;
		}
	}

	protected override IList<PluginInfo> DiscoverPlugins() =>
		LoaderPatcher.Patched != null ? (IList<PluginInfo>)LoaderPatcher.Patched.Invoke(null, new object[] { this }) : base.DiscoverPlugins();
}

// Lets patchers change the list of mods to load. Other methods of BepInEx and .NET can't be patched here.
class LoaderPatcher : MethodPatcher
{
	public static MethodInfo Patched;

	public static void Start() => PatchManager.ResolvePatcher += (_, e) =>
	{
		if (e.Original.Name == "DiscoverPlugins" && typeof(IL2CPPChainloader).IsSubclassOf(e.Original.DeclaringType)) e.MethodPatcher = new LoaderPatcher(e.Original);
	};

	LoaderPatcher(MethodBase method) : base(method) { }
	public override DynamicMethodDefinition PrepareOriginal() => null;
	public override DynamicMethodDefinition CopyOriginal() => new(Original);
	public override MethodBase DetourTo(MethodBase replacement)
	{
		var patched = CopyOriginal();
		HarmonyManipulator.Manipulate(Original, Original.GetPatchInfo(), new MonoMod.Cil.ILContext(patched.Definition));
		return Patched = patched.Generate();
	}
}
