using System;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HAModHelper.GamePlugin.Configuration;
using HAModHelper.GamePlugin.Core;
using HAModHelper.GamePlugin.Items.Systems;
using HarmonyLib;
using UnityEngine;

namespace TestHelperMod;

// An ordinary mod that uses HAModHelper, built like one for Android: an item, a recipe and a setting.
[BepInPlugin("test.hybridanimals.helper", "Test helper mod", "1.0.0")]
[BepInDependency(HAMHMod.Id)]
public class Plugin : BasePlugin
{
    internal static bool Yellow = true;

    public override void Load() => new Harmony("test.hybridanimals.helper").PatchAll(typeof(Plugin).Assembly);

    public ModInfo GetModInfo() => new("Test helper mod", "Adds the Bright Torch, and a setting for a yellow menu.", Side: ModSide.Both);

    public void InitMod()
    {
        ItemManager.Instance.AddItem(new Item
        {
            ModId = "testhelper", ItemId = "bright_torch",
            Name = "Bright Torch", Description = "A torch from a mod.",
            StackLimit = 10,
            ExtraFields = new()
            {
                ["Type"] = "Place_in_world", ["World_obj_path"] = "Buildables/Torch", ["World_geometry"] = "1_by_1",
                ["Crafting_ingredient_A"] = "Stick", ["Crafting_ingredient_A_count"] = "1", ["Market Cost"] = "CALCULATE",
                ["show_model3d"] = "true", ["Copy3dModelPosition"] = "Torch", ["CopyPaintLayout"] = "Torch", ["Default Coloring"] = "Debug - Wood",
            },
        });
        CraftingInjectionManager.Instance.Inject("Crafting - Crafting Table", "testhelper:bright_torch", insertAfter: "Torch");

        var config = ConfigManager.Instance.Register(this, new ToggleOption("yellow", "Yellow menu", true));
        void Apply() { Yellow = config.Get<bool>("yellow"); MenuPatch.Color(); }
        config.Changed += _ => Apply();
        Apply();
        Log.LogInfo("The item, recipe and setting are in place");
    }
}

[HarmonyPatch(typeof(MenuController), nameof(MenuController.Start_1))]
static class MenuPatch
{
    static MenuController menu;
    static Color[] before = Array.Empty<Color>();

    static void Postfix(MenuController __instance)
    {
        menu = __instance;
        before = new Color[menu.text_to_translate.Length];
        for (int i = 0; i < before.Length; i++) if (menu.text_to_translate[i] != null) before[i] = menu.text_to_translate[i].color;
        Color();
    }

    internal static void Color()
    {
        if (menu == null) return;
        for (int i = 0; i < before.Length; i++) if (menu.text_to_translate[i] != null) menu.text_to_translate[i].color = Plugin.Yellow ? UnityEngine.Color.yellow : before[i];
    }
}
