using System;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Build.Reporting;
using UnityEngine;

// Unity -batchmode -nographics -projectPath . -buildTarget WebGL -executeMethod WebGLBuild.Build
public static class WebGLBuild
{
	private const string OutputPath = "Builds/WebGL";

	[MenuItem("Build/WebGL")]
	public static void Build()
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

			BuildReport report = BuildPipeline.BuildPlayer(EditorBuildSettings.scenes, OutputPath, BuildTarget.WebGL, BuildOptions.None);
			if (report.summary.result != BuildResult.Succeeded)
				throw new Exception("Player: " + report.summary.result + ", " + report.summary.totalErrors + " errors");
			Debug.Log("WEBGL BUILD OK: " + report.summary.outputPath);
		}
		catch (Exception e)
		{
			Debug.LogError("WEBGL BUILD FAILED: " + e);
			if (Application.isBatchMode) EditorApplication.Exit(1);
		}
	}
}
