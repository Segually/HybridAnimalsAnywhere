using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace TestMod;

// An ordinary mod, built like one for Android: it knows nothing about browsers.
[BepInPlugin("test.hybridanimals.everywhere", "Test mod", "1.0.0")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource Logger;

    public override void Load()
    {
        Logger = Log;
        new Harmony("test.hybridanimals.everywhere").PatchAll(typeof(Plugin).Assembly);
        Log.LogInfo("Hooks are in place");
    }
}

[HarmonyPatch(typeof(MenuController), nameof(MenuController.Start_1))]
static class MenuPatch
{
    static void Postfix(MenuController __instance)
    {
        var texts = __instance.text_to_translate;
        Plugin.Logger.LogInfo($"The menu opened with {texts.Length} texts");
        for (int i = 0; i < texts.Length; i++)
        {
            var text = texts[i];
            if (text == null) continue;
            text.text = "Modded " + text.text;
            text.color = Color.yellow;
        }
    }
}
