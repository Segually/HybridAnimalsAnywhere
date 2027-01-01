#if UNITY_EDITOR || (UNITY_WEBGL && HA_MODS)
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Scripting;

// The shaders in mods' asset bundles are only made for Android. This gives their materials the same shaders from this build.
[Preserve]
public sealed class ModShaders : MonoBehaviour
{
	// Unity's own shaders that mods often use. The modded build includes all of these.
	public static readonly string[] Names =
	{
		"Unlit/Color", "Unlit/Texture", "Unlit/Transparent", "Unlit/Transparent Cutout",
		"Mobile/Diffuse", "Mobile/VertexLit", "Mobile/Bumped Diffuse", "Mobile/Unlit (Supports Lightmap)",
		"Mobile/Particles/Additive", "Mobile/Particles/Alpha Blended", "Mobile/Particles/Multiply", "Mobile/Particles/VertexLit Blended",
		"Legacy Shaders/Diffuse", "Legacy Shaders/VertexLit", "Legacy Shaders/Transparent/Diffuse", "Legacy Shaders/Transparent/Cutout/Diffuse",
		"Legacy Shaders/Self-Illumin/Diffuse", "Legacy Shaders/Particles/Additive", "Legacy Shaders/Particles/Additive (Soft)", "Legacy Shaders/Particles/Alpha Blended",
		"Sprites/Default", "Sprites/Diffuse", "UI/Default", "Skybox/Procedural", "Skybox/6 Sided",
		"TextMeshPro/Distance Field", "TextMeshPro/Distance Field Overlay", "TextMeshPro/Sprite",
		"TextMeshPro/Mobile/Distance Field", "TextMeshPro/Mobile/Distance Field Overlay", "TextMeshPro/Mobile/Distance Field - Masking",
	};

	// These have thousands of variants, so the modded build only includes the ones with these settings, from materials in this folder.
	public const string Folder = "ModShaders", Standard = "Standard", Particles = "Particles/Standard Unlit";
	public static readonly string[] StandardSettings =
	{
		"", "_EMISSION", "_ALPHATEST_ON", "_ALPHABLEND_ON", "_ALPHAPREMULTIPLY_ON", "_NORMALMAP", "_METALLICGLOSSMAP",
		"_ALPHATEST_ON _EMISSION", "_ALPHABLEND_ON _EMISSION", "_ALPHAPREMULTIPLY_ON _EMISSION", "_NORMALMAP _METALLICGLOSSMAP", "_EMISSION _NORMALMAP",
	};
	public static readonly string[] ParticleSettings = { "", "_ALPHATEST_ON", "_ALPHABLEND_ON", "_ALPHAPREMULTIPLY_ON", "_ALPHAMODULATE_ON" };

#if !UNITY_EDITOR
	private static readonly Dictionary<string, Shader> shaders = new Dictionary<string, Shader>();
	private static bool look;

	// Before any mod can load one with the same name.
	public static void Begin()
	{
		foreach (string name in Names)
		{
			var shader = Shader.Find(name);
			if (shader != null && shader.isSupported) shaders[name] = shader;
		}
		foreach (var material in Resources.LoadAll<Material>(Folder)) shaders[material.shader.name] = material.shader;
		DontDestroyOnLoad(new GameObject("ModShaders", typeof(ModShaders)));
		SceneManager.sceneLoaded += (scene, mode) => look = true;
	}

	// The mod runtime calls this after it loads something from a bundle made for Android.
	[Preserve] public static void Look() { look = true; }

	// Some of Android's shaders say that they work here although they don't. The mod runtime marks all of them while it changes
	// their bundle: the first description of a property starts with this. See GameAssets.cs.
	private const char Mark = '\u0001';
	private static readonly Dictionary<int, bool> works = new Dictionary<int, bool>();

	private static bool Works(Shader shader)
	{
		bool result;
		if (works.TryGetValue(shader.GetInstanceID(), out result)) return result;
		result = shader.isSupported;
		for (int i = 0; result && i < shader.GetPropertyCount(); i++)
		{
			string description = shader.GetPropertyDescription(i);
			if (!string.IsNullOrEmpty(description) && description[0] == Mark) result = false;
		}
		return works[shader.GetInstanceID()] = result;
	}

	private void LateUpdate()
	{
		if (!look) return;
		look = false;
		foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
		{
			var broken = material.shader;
			if (broken == null || Works(broken) || broken.name.StartsWith("Hidden/")) continue;
			int queue = material.renderQueue;
			bool ownQueue = queue != broken.renderQueue;
			material.shader = Find(broken.name, material);
			if (ownQueue || material.shader.name != broken.name) material.renderQueue = queue;
			if (material.shader.name == Particles && broken.name != Particles) Glow(material);
		}
	}

	private static Shader Find(string name, Material material)
	{
		Shader found;
		if (shaders.TryGetValue(name, out found) && found != null) return found;
		foreach (var shader in Resources.FindObjectsOfTypeAll<Shader>())
			if (shader.name == name && Works(shader)) return shaders[name] = shader;

		// A mod's own shader. These all keep the material's picture and colour.
		string closest = name.Contains("Sprite") ? "Sprites/Default" : IsGlow(name) ? Particles
			: material.renderQueue >= 3000 ? "Legacy Shaders/Transparent/Diffuse" : material.renderQueue >= 2450 ? "Legacy Shaders/Transparent/Cutout/Diffuse" : "Legacy Shaders/Diffuse";
		if (warned.Add(name)) Debug.LogWarning("The shader " + name + " of a mod is only for Android. Using " + closest + " instead.");
		return shaders[closest];
	}

	private static readonly HashSet<string> warned = new HashSet<string>();

	private static bool IsGlow(string name) { return name.Contains("Additive") || name.Contains("Glow"); }

	// Adds its light to what's behind it.
	private static void Glow(Material material)
	{
		material.EnableKeyword("_ALPHABLEND_ON");
		material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
		material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
		material.SetInt("_ZWrite", 0);
	}
#endif
}
#endif
