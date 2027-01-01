#if UNITY_WEBGL && !UNITY_EDITOR && HA_MODS
using System;
using System.Runtime.InteropServices;
using UnityEngine;

// Loads the mods before the first scene, as BepInEx does on Android.
public static class ModHost
{
	[DllImport("__Internal")]
	private static extern void ModHostLoad();

	[DllImport("__Internal")]
	private static extern IntPtr ModHostFunctions();

	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
	private static void Load()
	{
		// Asking for the functions also keeps the plugin in the build: it is left out if the game never uses it.
		if (ModHostFunctions() == IntPtr.Zero) return;
		ModShaders.Begin();
		ModHostLoad();
	}
}
#endif
