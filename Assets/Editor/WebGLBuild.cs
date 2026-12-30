using System;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Build.Reporting;
using UnityEngine;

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
			EditorUserBuildSettings.il2CppCodeGeneration = UnityEditor.Build.Il2CppCodeGeneration.OptimizeSize;
			succeeded = Run("Builds/WebGL-FastTest", BuildOptions.Development);
		}
		finally
		{
			EditorUserBuildSettings.il2CppCodeGeneration = codeGeneration;
		}
		ExitIfFailed(succeeded);
	}

	private static bool Run(string outputPath, BuildOptions options)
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

			AddressableAssetSettings.CleanPlayerContent();
			AddressableAssetSettings.BuildPlayerContent(out var content);
			if (!string.IsNullOrEmpty(content.Error)) throw new Exception("Addressables: " + content.Error);

			BuildReport report = BuildPipeline.BuildPlayer(EditorBuildSettings.scenes, outputPath, BuildTarget.WebGL, options);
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
