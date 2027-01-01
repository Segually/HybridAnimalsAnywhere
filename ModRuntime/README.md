# Mods in a browser

Runs mods made for the Android game, unmodified, in a separate modded build. This is an early test: see the [roadmap](../ROADMAP.md) for what it should become.

## Build it

You need:

- The .NET 10 SDK with its WebAssembly tools: `dotnet workload install wasm-tools`.
- `HybridAnimals.GameLibs.Android.2026.3.4.nupkg` in `packages/`. It comes with the [Hybrid Animals mod template](https://github.com/XtraCube/HybridAnimalsModTemplate).

Then:

1. In Unity, select **Build > WebGL (modded test)**. The game is built into `Builds/WebGL-ModdedTest`.
2. Run `ModRuntime/build.sh`. It adds the .NET runtime and the libraries that mods use.
3. Serve `Builds/WebGL-ModdedTest` with a web server.

## Add mods

Mods are not part of the build. Drop a mod's DLL on the game, or open the mods page with the button at the top left to add, turn off or remove them. They are kept in the browser. Without mods, .NET doesn't even start.

There are two mods to try:

- `TestMod` only uses hooks: the menu's texts are yellow and start with "Modded". `build.sh` builds it too.
- `TestHelperMod` uses [HAModHelper](https://github.com/eris-webserv/HAModHelper), which has to be added as well. It has an item, a recipe and a setting: the Bright Torch at the crafting table, and a yellow menu. Build it with `dotnet build ModRuntime/TestHelperMod -c Release -p:HAModHelper=/path/to/HAModHelper.GamePlugin.dll`.

## How it works

- **The runtime** (`Runtime`) is .NET 10 with its interpreter, and lives inside the game's own memory. The game starts at 256 MB and .NET gets everything below. Mods read and write the game's objects directly, as they do on Android.
- **The libraries** that mods use are the ones from Android. They look up the game's methods by number, and the numbers differ between builds, so `Tool` changes them to use names.
- **Hooks** can't change code that's already running in a browser. Instead, `Tool` gives each of the game's methods a place for a hook during the build, and Harmony patches go there (`GameHooks.cs`).
- **BepInEx** is the real one. It loads mods from files in memory, and its settings are kept in the browser, apart from the game's saves (`files.js`).
- **Mods' own components** are added to the game without changing its code (`GameClasses.cs`). When the game calls a mod's function or the other way around, a small piece of WebAssembly in between translates the call (`GameFunctions.cs`, `functions.js`).
- **Asset bundles** for Android are changed while they load, so the game accepts them (`GameBundles.cs`).
- **A few libraries are changed** while building, because browsers work differently. See `Browser` in `Tool/Program.cs`.

## What doesn't work yet

- Hooks on constructors, generic methods, methods of structs, and anything outside the game's own code and Unity's UI.
- Shaders in asset bundles that were only built for Vulkan.
