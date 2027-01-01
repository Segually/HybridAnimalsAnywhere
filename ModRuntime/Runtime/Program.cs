using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Loader;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Startup;

public static class Program
{
	public static void Main()
	{
		// Mods may ask for another version of a library than the one here.
		AssemblyLoadContext.Default.Resolving += (_, name) => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name.Name);
	}
}

public static partial class Mods
{
	static readonly List<Assembly> mods = new();
	internal static ManualLogSource Log;

	class ConsoleListener : ILogListener
	{
		public LogLevel LogLevelFilter => LogLevel.All;
		public void LogEvent(object sender, LogEventArgs e) => Console.WriteLine(e.ToString());
		public void Dispose() { }
	}

	// The libraries this file needs.
	[JSExport]
	internal static string[] Needs(byte[] file)
	{
		using var pe = new PEReader(new MemoryStream(file));
		var reader = pe.GetMetadataReader();
		return reader.AssemblyReferences.Select(r => reader.GetString(reader.GetAssemblyReference(r).Name)).ToArray();
	}

	[JSExport]
	internal static void Add(byte[] file, bool isMod)
	{
		var assembly = AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(file));
		if (isMod) mods.Add(assembly);
	}

	[JSExport]
	internal static void Load()
	{
		Directory.CreateDirectory("/game/BepInEx/core");
		Directory.CreateDirectory("/game/HybridAnimals_Data/Managed");
		Paths.SetExecutablePath("/game/HybridAnimals.exe", "/game/BepInEx");
		Log = Logger.CreateLogSource("BepInEx");
		Logger.Listeners.Add(new ConsoleListener());
		Il2CppInteropRuntime.Create(new RuntimeConfiguration { UnityVersion = new Version(2021, 3, 45), DetourProvider = new NoDetours() }).Start();
		GamePatcher.Start();
		foreach (var assembly in mods)
			foreach (var type in assembly.GetTypes())
			{
				if (type.IsAbstract || !typeof(BasePlugin).IsAssignableFrom(type)) continue;
				var info = type.GetCustomAttribute<BepInPlugin>(); if (info == null) continue;
				try
				{
					Log.Log(LogLevel.Info, $"Loading [{info.Name} {info.Version}]");
					((BasePlugin)Activator.CreateInstance(type)).Load();
				}
				catch (Exception e) { Log.Log(LogLevel.Error, $"{info.Name} could not load: {e}"); }
			}
	}
}
