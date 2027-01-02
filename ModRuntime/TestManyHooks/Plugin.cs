using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

// Hooks constructors in many different ways, and checks each one when the menu opens. Look for "PASS" and "FAIL" in the console.
[BepInPlugin("test.manyhooks", "Test many hooks", "1.0.0")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource L;
    internal static readonly Harmony A = new("test.manyhooks.a"), B = new("test.manyhooks.b");
    internal static readonly List<string> Seen = new();
    static int passed, failed;

    internal static ConstructorInfo Ctor(Type type, params Type[] args) => AccessTools.Constructor(type, args) ?? throw new Exception($"no such constructor on {type}");
    static HarmonyMethod H(string name, int priority = -1) => new(typeof(Hooks), name) { priority = priority };
    internal static void Test(string name, Func<bool> test)
    {
        bool ok = false; string why = "";
        try { Seen.Clear(); ok = test(); if (!ok) why = " | seen: " + string.Join(",", Seen); } catch (Exception e) { why = " | " + e; }
        if (ok) passed++; else failed++;
        if (ok) L.LogInfo("PASS " + name); else L.LogError("FAIL " + name + why);
    }
    internal static void Done() => L.LogInfo($"DONE passed={passed} failed={failed}");

    public override void Load()
    {
        L = Log;
        A.Patch(AccessTools.Method(typeof(MenuController), nameof(MenuController.Start_1)), postfix: new HarmonyMethod(typeof(Checks), nameof(Checks.Run)));
        // Four constructors with the same name.
        A.Patch(Ctor(typeof(ChunkElement), typeof(string)), postfix: H(nameof(Hooks.ElementName)));
        A.Patch(Ctor(typeof(ChunkElement), typeof(string), typeof(int)), postfix: H(nameof(Hooks.ElementNameRot)));
        A.Patch(Ctor(typeof(ChunkElement), typeof(InventoryItem)), postfix: H(nameof(Hooks.ElementItem)));
        A.Patch(Ctor(typeof(ChunkElement), typeof(InventoryItem), typeof(int)), postfix: H(nameof(Hooks.ElementItemRot)));
        A.Patch(Ctor(typeof(Packet)), postfix: H(nameof(Hooks.PacketEmpty)));
        A.Patch(Ctor(typeof(Packet), typeof(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte>)), prefix: H(nameof(Hooks.PacketBytes)));
        // Every kind of argument, changed by the hook.
        A.Patch(Ctor(typeof(BanditCampInstance), typeof(string), typeof(int), typeof(string), typeof(int), typeof(float), typeof(bool), typeof(bool)), prefix: H(nameof(Hooks.Camp)));
        A.Patch(Ctor(typeof(Chunk), typeof(Chunk.status_t), typeof(string), typeof(int), typeof(int), typeof(bool)), prefix: H(nameof(Hooks.ChunkArgs)));
        A.Patch(Ctor(typeof(KaraokeNote), typeof(byte), typeof(int)), prefix: H(nameof(Hooks.Note)));
        A.Patch(Ctor(typeof(OccupiedSpace), typeof(Vector3), typeof(Vector3), typeof(string), typeof(ChunkElement)), prefix: H(nameof(Hooks.Space)));
        // One constructor calling another.
        A.Patch(Ctor(typeof(AbstractEventData)), prefix: H(nameof(Hooks.EventAbstract)));
        A.Patch(Ctor(typeof(BaseEventData), typeof(EventSystem)), prefix: H(nameof(Hooks.EventBase)), postfix: H(nameof(Hooks.EventBaseAfter)));
        A.Patch(Ctor(typeof(PointerEventData), typeof(EventSystem)), prefix: H(nameof(Hooks.EventPointer)), postfix: H(nameof(Hooks.EventPointerAfter)));
        // Two mods on the same one, in order.
        var coordinates = Ctor(typeof(ChunkCoordinates), typeof(string), typeof(int), typeof(int));
        B.Patch(coordinates, prefix: H(nameof(Hooks.SecondBefore), Priority.Low), postfix: H(nameof(Hooks.SecondAfter), Priority.Low));
        A.Patch(coordinates, prefix: H(nameof(Hooks.FirstBefore), Priority.High), postfix: H(nameof(Hooks.FirstAfter), Priority.High));
        // A constructor that fails, and a hook that fails.
        A.Patch(Ctor(typeof(LimbAnimation), typeof(int), typeof(Limb), typeof(float)), finalizer: H(nameof(Hooks.Caught)));
        A.Patch(Ctor(typeof(ToolUseResult), typeof(ToolUseResult.status), typeof(string)), prefix: H(nameof(Hooks.Throws)));
        L.LogInfo("all hooks in place");
    }
}

static class Hooks
{
    public static bool On; // only during the checks, so the real world stays as it is
    static void Saw(string what) { if (On) Plugin.Seen.Add(what); }
    public static void ElementName(ChunkElement __instance, string item_name) => Saw($"name:{item_name}:{__instance.rot}");
    public static void ElementNameRot(ChunkElement __instance, string item_name, int rot) => Saw($"name+rot:{item_name}:{rot}:{__instance.rot}");
    public static void ElementItem(ChunkElement __instance, InventoryItem item) => Saw($"item:{item.item_name}:{__instance.rot}");
    public static void ElementItemRot(ChunkElement __instance, InventoryItem item, int rot) => Saw($"item+rot:{item.item_name}:{rot}:{__instance.rot}");
    public static void PacketEmpty(Packet __instance) => Saw("empty:" + (__instance.outgoing_data != null));
    public static void PacketBytes(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte> incoming_data) { if (!On) return; Saw("bytes:" + incoming_data.Length); incoming_data[0] = 99; }
    public static void Camp(ref string instance_name, ref int biome_id, ref float instance_depth, ref bool flag_destroyed, ref bool is_debug_data) { if (!On) return; instance_name += "!"; biome_id++; instance_depth *= 2; flag_destroyed = !flag_destroyed; is_debug_data = !is_debug_data; }
    public static void ChunkArgs(ref Chunk.status_t start_status, ref int Z) { if (!On) return; start_status = Chunk.status_t.MP_got_data; Z = -Z; }
    public static void Note(ref byte button_id) { if (On) button_id += 200; }
    public static void Space(ref Vector3 pos, Vector3 origin, ref ChunkElement element) { if (!On) return; pos = origin + pos; element = null; }
    static IntPtr first;
    public static void EventAbstract(AbstractEventData __instance) => Saw("abstract" + (__instance.Pointer == first ? "=" : "!"));
    public static void EventBase(BaseEventData __instance) => Saw("base" + (__instance.Pointer == first ? "=" : "!"));
    public static void EventBaseAfter() => Saw("base-after");
    public static void EventPointer(PointerEventData __instance) { first = __instance.Pointer; Saw("pointer"); }
    public static void EventPointerAfter(PointerEventData __instance) => Saw("pointer-after:" + __instance.pointerId);
    public static void FirstBefore(ref int chunkX, out int __state) { Saw("1"); __state = chunkX; if (On) chunkX += 10; }
    public static bool SecondBefore(string zone, ref int chunkX) { if (!On) return true; Saw("2"); chunkX *= 2; return zone != "skip"; }
    public static void FirstAfter(ChunkCoordinates __instance, int __state, bool __runOriginal) => Saw($"3:{__state}:{__instance.X}:{__runOriginal}");
    public static void SecondAfter() => Saw("4");
    public static Exception Caught(Exception __exception) { Saw("caught:" + (__exception != null)); return On ? null : __exception; }
    public static void Throws(string extra_data) { Saw("throws"); if (extra_data == "bad") throw new InvalidOperationException("on purpose, for the test"); }
    public static void Later() => Saw("later");
    public static void InsideOne(string item_name) { Saw("one"); if (item_name == "outer") _ = new ItemCountPair("inner", 1); }
    public static int Count; public static void Counts() => Count++;
}

static class Checks
{
    static bool Saw(params string[] what) => Plugin.Seen.SequenceEqual(what);
    static bool ran;
    static Exception Refused(Action patch) { try { patch(); return null; } catch (Exception e) { return e; } }

    public static void Run()
    {
        if (ran) return; ran = true; Hooks.On = true;
        var later = new HarmonyMethod(typeof(Hooks), nameof(Hooks.Later));
        Plugin.Test("overload (string)", () => { var e = new ChunkElement("Wood"); return Saw("name:Wood:0") && e.item.item_name == "Wood"; });
        Plugin.Test("overload (string, int)", () => { var e = new ChunkElement("Wood", 3); return Saw("name+rot:Wood:3:3") && e.rot == 3; });
        Plugin.Test("overload (InventoryItem)", () => { _ = new ChunkElement(new InventoryItem("Rock")); return Saw("item:Rock:0"); });
        Plugin.Test("overload (InventoryItem, int)", () => { var e = new ChunkElement(new InventoryItem("Rock"), 2); return Saw("item+rot:Rock:2:2") && e.item.item_name == "Rock"; });
        Plugin.Test("no arguments", () => { var p = new Packet(); return Saw("empty:True") && p.incoming_data == null; });
        Plugin.Test("array argument", () => { var p = new Packet(new byte[] { 1, 2, 3 }); return Saw("bytes:3") && p.incoming_data[0] == 99 && p.incoming_data[2] == 3; });
        Plugin.Test("change string, int, float and bools", () => { var c = new BanditCampInstance("a", 4, "t", 1, 1.25f, true, false); return c.instance_name == "a!" && c.biome_id == 5 && c.template == "t" && c.instance_rot == 1 && c.instance_depth == 2.5f && !c.flag_destroyed && c.is_debug_data; });
        Plugin.Test("change enum", () => { var c = new Chunk(Chunk.status_t.unknown, "z", 7, 8, true); return c.status == Chunk.status_t.MP_got_data && c.zone == "z" && c.X == 7 && c.Z == -8; });
        Plugin.Test("change byte", () => { var n = new KaraokeNote(5, 123456); return n.button_id == 205 && n.timestamp == 123456; });
        Plugin.Test("change struct, object to null", () => { var s = new OccupiedSpace(new Vector3(1, 2, 3), new Vector3(10, 20, 30), "l", new ChunkElement("Wood")); return s.pos == new Vector3(11, 22, 33) && s.origin == new Vector3(10, 20, 30) && s.layer == "l" && s.element == null; });
        Plugin.Test("base constructors run on the same object", () => { var p = new PointerEventData(EventSystem.current); return Saw("pointer", "base=", "abstract=", "base-after", "pointer-after:-1") && p.eligibleForClick == false; });
        Plugin.Test("two mods in order", () => { var c = new ChunkCoordinates("z", 1, 5); return Saw("1", "2", "3:1:22:True", "4") && c.X == 22 && c.Z == 5; });
        Plugin.Test("one mod skips the original", () => { var c = new ChunkCoordinates("skip", 1, 5); return Saw("1", "2", "3:1:0:False", "4") && c.zone == null; });
        Plugin.Test("finalizer catches the game's error", () => { _ = new LimbAnimation(1, null, 1); return Saw("caught:True"); });
        Plugin.Test("a hook that fails doesn't stop the game", () => { _ = new ToolUseResult(default, "bad"); bool a = Saw("throws"); var r = new ToolUseResult(default, "good"); return a && r.extra_data == "good"; });
        var info = Plugin.Ctor(typeof(ServerInfo), typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(int), typeof(int), typeof(string));
        Func<ServerInfo> server = () => new ServerInfo("n", "1", "2", "3", "4", 5, 6, "m");
        Plugin.Test("add a hook later", () => { Plugin.A.Patch(info, prefix: later); var s = server(); return Saw("later") && s.max_players == 6 && s.server_game_mode == "m"; });
        Plugin.Test("take it off", () => { Plugin.A.Unpatch(info, HarmonyPatchType.All, Plugin.A.Id); var s = server(); return Saw() && s.n_online == 5; });
        Plugin.Test("put it back", () => { Plugin.A.Patch(info, postfix: later); var s = server(); return Saw("later") && s.server_name == "n"; });
        Plugin.Test("remove one of two mods' hooks", () => { var t = Plugin.Ctor(typeof(ChunkCoordinates), typeof(string), typeof(int), typeof(int)); Plugin.A.Unpatch(t, HarmonyPatchType.All, Plugin.A.Id); var c = new ChunkCoordinates("z", 4, 5); return Saw("2", "4") && c.X == 8; });
        Plugin.Test("a hook that makes the same object", () => { Plugin.A.Patch(Plugin.Ctor(typeof(ItemCountPair), typeof(string), typeof(int)), prefix: new HarmonyMethod(typeof(Hooks), nameof(Hooks.InsideOne))); var i = new ItemCountPair("outer", 9); return Saw("one", "one") && i.count_ == 9 && i.item_.item_name == "outer"; });
        Plugin.Test("a hook on a constructor and a method of one class", () => { var m = AccessTools.Method(typeof(InventoryItem), nameof(InventoryItem.GetExtraDataCopy)); Plugin.A.Patch(m, postfix: later); Plugin.A.Patch(Plugin.Ctor(typeof(InventoryItem), typeof(string)), postfix: later); new InventoryItem("Wood").GetExtraDataCopy(); return Saw("later", "later"); });
        Plugin.Test("static constructor: refused with a clear error", () => { var e = Refused(() => Plugin.A.Patch(typeof(InventoryItem).TypeInitializer, prefix: later)); Plugin.L.LogInfo("  static: " + (e?.GetBaseException().Message ?? "accepted")); return e != null && e.ToString().Contains("can't hook static constructors") && new InventoryItem("Wood").item_name == "Wood"; });
        Plugin.Test("outside the game: refused with a clear error", () => { var e = Refused(() => Plugin.A.Patch(Plugin.Ctor(typeof(GameObject), typeof(string)), prefix: later)); Plugin.L.LogInfo("  GameObject: " + (e?.GetBaseException().Message ?? "accepted")); return e != null && e.ToString().Contains("no place for a hook") && new GameObject("still works").name == "still works"; });
        Plugin.Test("30000 objects", () =>
        {
            Plugin.A.Patch(Plugin.Ctor(typeof(ChunkGeneratorCaves.DigSpot), typeof(int), typeof(int), typeof(bool), typeof(bool), typeof(bool), typeof(bool)), postfix: new HarmonyMethod(typeof(Hooks), nameof(Hooks.Counts)));
            var clock = System.Diagnostics.Stopwatch.StartNew(); int wrong = 0;
            for (int i = 0; i < 30000; i++) { var d = new ChunkGeneratorCaves.DigSpot(i, -i, true, false, i % 2 == 0, true); if (d.chunkX != i || d.chunkZ != -i || !d.left_wall_up || d.right_wall_up || d.bottom_wall_up != (i % 2 == 0)) wrong++; }
            Plugin.L.LogInfo($"  {clock.ElapsedMilliseconds} ms, wrong {wrong}, hook ran {Hooks.Count}");
            return wrong == 0 && Hooks.Count == 30000;
        });
        Hooks.On = false; Plugin.Done();
    }
}
