using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.UnityLinker;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

// Unity -batchmode -nographics -quit -projectPath . -buildTarget WebGL -executeMethod WebGLBuild.Build
// Use WebGLBuild.BuildFastTest instead for a quick, unoptimized build.
public static class WebGLBuild
{
	[MenuItem("Build/WebGL")]
	public static void Build()
	{
		ExitIfFailed(Run("Builds/WebGL", BuildOptions.None));
	}

	// Skips most optimization. Slower game and bigger files, only for checking that things work.
	[MenuItem("Build/WebGL (fast test)")]
	public static void BuildFastTest()
	{
		bool succeeded;
		var codeGeneration = EditorUserBuildSettings.il2CppCodeGeneration;
		try
		{
			EditorUserBuildSettings.il2CppCodeGeneration = Il2CppCodeGeneration.OptimizeSize;
			succeeded = Run("Builds/WebGL-FastTest", BuildOptions.Development);
		}
		finally
		{
			EditorUserBuildSettings.il2CppCodeGeneration = codeGeneration;
		}
		ExitIfFailed(succeeded);
	}

	// Can run mods made for the Android game. Bigger and slower than the normal build, which has none of this.
	// See ModRuntime/README.md.
	[MenuItem("Build/WebGL (modded)")]
	public static void BuildModded() { RunModded("Builds/WebGL-Modded", BuildOptions.None); }

	// The same with an error console and the names of functions, for finding problems.
	[MenuItem("Build/WebGL (modded test)")]
	public static void BuildModdedTest() { RunModded("Builds/WebGL-ModdedTest", BuildOptions.Development, " --profiling-funcs"); }

	private static void RunModded(string output, BuildOptions options, string extraArguments = "")
	{
		bool succeeded;
		var codeGeneration = EditorUserBuildSettings.il2CppCodeGeneration;
		var exceptions = PlayerSettings.WebGL.exceptionSupport;
		string arguments = PlayerSettings.WebGL.emscriptenArgs;
		var graphics = new SerializedObject(GraphicsSettings.GetGraphicsSettings());
		var shaders = graphics.FindProperty("m_AlwaysIncludedShaders");
		int shaderCount = shaders.arraySize;
		try
		{
			foreach (var shader in ModShaders.Names.Select(Shader.Find).Where(shader => shader != null))
			{
				if (Enumerable.Range(0, shaders.arraySize).Any(i => shaders.GetArrayElementAtIndex(i).objectReferenceValue == shader)) continue;
				shaders.arraySize++;
				shaders.GetArrayElementAtIndex(shaders.arraySize - 1).objectReferenceValue = shader;
			}
			graphics.ApplyModifiedPropertiesWithoutUndo();
			AddShaderMaterials();
			EditorUserBuildSettings.il2CppCodeGeneration = Il2CppCodeGeneration.OptimizeSize;
			// A mod that goes wrong must not take the game down with it.
			PlayerSettings.WebGL.exceptionSupport = WebGLExceptionSupport.FullWithoutStacktrace;
			// The game's memory starts at 256 MB, and the .NET runtime gets everything below it. Being in the same memory lets
			// each read what the other has. The table of functions has to grow when mods add hooks.
			PlayerSettings.WebGL.emscriptenArgs = "-s GLOBAL_BASE=268435456 -s INITIAL_MEMORY=320MB -s ALLOW_TABLE_GROWTH=1" + extraArguments;
			succeeded = Run(output, options, "HA_MODS");
			if (succeeded)
			{
				// The page loads the runtime, which ModRuntime/build.sh puts in the mods folder.
				string page = File.ReadAllText(output + "/index.html");
				const string before = "matchWebGLToCanvasSize: false,";
				if (!page.Contains(before)) throw new Exception("The page has no place for the mod runtime.");
				File.WriteAllText(output + "/index.html", page.Replace(before,
					"startModRuntime: function (game) { return import('./mods/mods.js').then(function (mods) { return mods.startModRuntime(game); }); },\n        " + before));
			}
		}
		finally
		{
			EditorUserBuildSettings.il2CppCodeGeneration = codeGeneration;
			PlayerSettings.WebGL.exceptionSupport = exceptions;
			AssetDatabase.DeleteAsset(ShaderMaterials);
			shaders.arraySize = shaderCount;
			graphics.ApplyModifiedPropertiesWithoutUndo();
			PlayerSettings.WebGL.emscriptenArgs = arguments;
		}
		ExitIfFailed(succeeded);
	}

	private const string ShaderMaterials = "Assets/ModShaders (only while building)";

	// Unity includes the variants of a shader that materials use. See ModShaders.cs.
	private static void AddShaderMaterials()
	{
		string folder = ShaderMaterials + "/Resources/" + ModShaders.Folder;
		Directory.CreateDirectory(folder);
		AssetDatabase.Refresh();
		int number = 0;
		foreach (string settings in ModShaders.StandardSettings) Add(ModShaders.Standard, settings);
		foreach (string settings in ModShaders.ParticleSettings) Add(ModShaders.Particles, settings);

		void Add(string shader, string settings)
		{
			var material = new Material(Shader.Find(shader)) { shaderKeywords = settings.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries) };
			AssetDatabase.CreateAsset(material, folder + "/" + number++ + ".mat");
		}
	}

	private static bool modded;

	// Keeps what mods may use of Unity, and gives the game's methods places for mods' hooks, just before they are turned
	// into WebAssembly.
	private class PrepareForMods : IUnityLinkerProcessor, IPostBuildPlayerScriptDLLs
	{
		public int callbackOrder => 0;

		public string GenerateAdditionalLinkXmlFile(BuildReport report, UnityLinkerBuildPipelineData data)
		{
			if (!modded) return null;
			string list = Path.GetFullPath("Temp/mods-link.xml");
			RunTool("keep", list);
			return list;
		}

		public void OnPostBuildPlayerScriptDLLs(BuildReport report)
		{
			if (!modded) return;
			const string managed = "Temp/StagingArea/Data/Managed/";
			string library = EditorApplication.applicationContentsPath + "/MonoBleedingEdge/lib/mono/unityaot-" + (Application.platform == RuntimePlatform.WindowsEditor ? "win32" : Application.platform == RuntimePlatform.OSXEditor ? "macos" : "linux");
			RunTool("hooks", managed + "Assembly-CSharp.dll;" + managed + "UnityEngine.UI.dll",
				BuildPipeline.GetPlaybackEngineDirectory(BuildTarget.WebGL, BuildOptions.None) + "/Managed", library, library + "/Facades", "Assets/Plugins");
		}

		private static void RunTool(params string[] arguments)
		{
			var all = new[] { "run", "-c", "Release", "--project", "ModRuntime/Tool", "--" }.Concat(arguments);
			using (var tool = Process.Start(new ProcessStartInfo("dotnet", string.Join(" ", all.Select(a => "\"" + a + "\"")))
				{ UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }))
			{
				var errors = tool.StandardError.ReadToEndAsync();
				string output = tool.StandardOutput.ReadToEnd();
				tool.WaitForExit();
				if (tool.ExitCode != 0) throw new BuildFailedException("Preparing for mods: " + output + errors.Result);
				Debug.Log("MODS: " + output);
			}
		}
	}

	private static bool Run(string outputPath, BuildOptions options, params string[] defines)
	{
		try
		{
			// Android-only libraries. Other platforms keep their current settings.
			foreach (string name in new[] { "Common", "Core", "Review" })
			{
				var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/Google.Play." + name + ".dll");
				if (plugin.GetExcludeFromAnyPlatform(BuildTarget.WebGL)) continue;
				plugin.SetExcludeFromAnyPlatform(BuildTarget.WebGL, true);
				plugin.SaveAndReimport();
			}
			PlayerSettings.WebGL.template = "PROJECT:BrowserOptimized";

			modded = Array.IndexOf(defines, "HA_MODS") >= 0;
			foreach (string guid in AssetDatabase.FindAssets("", new[] { "Assets/Plugins/Mods" }))
				if (AssetImporter.GetAtPath(AssetDatabase.GUIDToAssetPath(guid)) is PluginImporter plugin)
					plugin.SetIncludeInBuildDelegate(_ => modded);

			AddressableAssetSettings.CleanPlayerContent();
			AddressableAssetSettings.BuildPlayerContent(out var content);
			if (!string.IsNullOrEmpty(content.Error)) throw new Exception("Addressables: " + content.Error);

			BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
			{
				scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
				locationPathName = outputPath,
				target = BuildTarget.WebGL,
				targetGroup = BuildTargetGroup.WebGL,
				options = options,
				extraScriptingDefines = defines
			});
			if (report.summary.result != BuildResult.Succeeded)
				throw new Exception("Player: " + report.summary.result + ", " + report.summary.totalErrors + " errors");
			Debug.Log("WEBGL BUILD OK: " + report.summary.outputPath);
			return true;
		}
		catch (Exception e)
		{
			Debug.LogError("WEBGL BUILD FAILED: " + e);
			return false;
		}
	}

	private static void ExitIfFailed(bool succeeded)
	{
		if (!succeeded && Application.isBatchMode) EditorApplication.Exit(1);
	}
}
