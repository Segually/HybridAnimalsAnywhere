# Mods in a browser

Runs mods made for the Android game, unmodified, in a separate modded build. This is an early test: see the [roadmap](../ROADMAP.md) for what it should become.

## Build it

You need:

- The .NET 10 SDK with its WebAssembly tools: `dotnet workload install wasm-tools`.
- `HybridAnimals.GameLibs.Android.2026.3.4.nupkg` in `packages/`. It comes with the [Hybrid Animals mod template](https://github.com/XtraCube/HybridAnimalsModTemplate).

Then:

1. In Unity, select **Build > WebGL (modded test)**. The game is built into `Builds/WebGL-ModdedTest`.
2. Run `ModRuntime/build.sh`. It adds the .NET runtime and the test mod. To use other mods, give it their DLLs: `ModRuntime/build.sh MyMod.dll`.
3. Serve `Builds/WebGL-ModdedTest` with a web server.

With the test mod, the menu's texts are yellow and start with "Modded".

## How it works

- **The runtime** (`Runtime`) is .NET 10 with its interpreter, and lives inside the game's own memory. The game starts at 256 MB and .NET gets everything below. Mods read and write the game's objects directly, as they do on Android.
- **The libraries** that mods use are the ones from Android. They look up the game's methods by number, and the numbers differ between builds, so `Tool` changes them to use names.
- **Hooks** can't change code that's already running in a browser. Instead, `Tool` gives each of the game's methods a place for a hook during the build, and Harmony patches go there (`GameHooks.cs`).

## What doesn't work yet

- Mods that use HAModHelper or add their own Unity components.
- Hooks on constructors, generic methods, methods of structs, and anything outside the game's own code.
- Asset bundles made for Android.
