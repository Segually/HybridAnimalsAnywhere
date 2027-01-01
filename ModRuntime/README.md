# Mods in a browser

Runs mods made for the Android game, unmodified, in a separate modded build. This is an early test: see the [roadmap](../ROADMAP.md) for what it should become.

## Build it

You need:

- The .NET 10 SDK with its WebAssembly tools: `dotnet workload install wasm-tools`.
- `HybridAnimals.GameLibs.Android.2026.3.4.nupkg` in `packages/`. It comes with the [Hybrid Animals mod template](https://github.com/XtraCube/HybridAnimalsModTemplate).

Then:

1. In Unity, select **Build > WebGL (modded test)**. The game is built into `Builds/WebGL-ModdedTest`.
2. Run `ModRuntime/build.sh`. It adds the .NET runtime and the libraries that mods use. The first time takes about 10 minutes and up to 8 GB of memory, because it compiles .NET to WebAssembly. After that, only what changed is compiled again. To try changes faster, set `EmccLinkOptimizationFlag=-O1`, which makes the result bigger.
3. Serve `Builds/WebGL-ModdedTest` with a web server. Online, it should compress `dotnet.native.wasm`, which is over 60 MB without compression and about 12 MB with it.

## Add mods

Mods are not part of the build. Drop a mod's DLL on the game, or open the mods page with the button at the top left to add, turn off or remove them. They are kept in the browser. Without mods, .NET doesn't even start.

If a mod breaks, the game keeps running and says which one it was:

- A mod that can't start is turned off until the next start, with its hooks and components.
- A hook that fails 100 times in a row is turned off.
- If the game got stuck or crashed while starting, it offers to start without mods the next time.

To see what each mod hooks, how often and how long that takes, and the last problems, turn on the mod debugger on the mods page. It then has a button in the game.

There are two mods to try:

- `TestMod` only uses hooks: the menu's texts are yellow and start with "Modded". `build.sh` builds it too.
- `TestHelperMod` uses [HAModHelper](https://github.com/eris-webserv/HAModHelper), which has to be added as well. It has an item, a recipe and a setting: the Bright Torch at the crafting table, and a yellow menu. Build it with `dotnet build ModRuntime/TestHelperMod -c Release -p:HAModHelper=/path/to/HAModHelper.GamePlugin.dll`.

## How it works

- **The runtime** (`Runtime`) is .NET 10, and lives inside the game's own memory. The game starts at 256 MB and .NET gets everything below. Mods read and write the game's objects directly, as they do on Android.
- **Compiled or interpreted:** what is the same for every mod is compiled to WebAssembly during the build: most of .NET that mods need to start, Harmony, BepInEx and this runtime (`ChooseCompiled` in `ModRuntime.csproj`). Mods themselves and the game's libraries are interpreted.
- **The libraries** that mods use are the ones from Android. They look up the game's methods by number, and the numbers differ between builds, so `Tool` changes them to use names.
- **Hooks** can't change code that's already running in a browser. Instead, `Tool` gives each of the game's methods a place for a hook during the build, and Harmony patches go there (`GameHooks.cs`).
- **BepInEx** is the real one. It loads mods from files in memory, and its settings are kept in the browser, apart from the game's saves (`files.js`).
- **Mods' own components** are added to the game without changing its code (`GameClasses.cs`). When the game calls a mod's function or the other way around, a small piece of WebAssembly in between translates the call (`GameFunctions.cs`, `functions.js`).
- **Asset bundles** for Android are changed while they load, so the game accepts them (`GameBundles.cs`).
- **Textures and models** in them that only phones can read are made again in a way that works everywhere (`GameAssets.cs`).
- **Shaders** in those bundles mostly only work on Android. Those with a version for OpenGL ES 3 also work in browsers and stay as they are. For the others, their materials get the game's shader with the same name, and the modded build includes the ones from Unity that mods often use (`ModShaders.cs`).
- **Sounds** in those bundles are changed to Ogg or WAV when the game gives them to the browser (`GameSounds.cs`, `sounds.js`).
- **Web requests** go to the website first. If the browser blocks the answer because the website doesn't allow other sites to read it, the [relay server](../Server/README.md) makes the request again, but only for websites on its list (`requests.js`).
- **Restarting:** mods that need a restart ask Android to close the app. Here the page loads again instead (`AppClosing.cs`).
- **A few libraries are changed** while building, because browsers work differently. See `Browser` in `Tool/Program.cs`.

## What doesn't work yet

- Hooks on constructors, generic methods, methods of structs, and anything outside the game's own code and Unity's UI.
- A mod's own shaders without a version for OpenGL ES 3. Their materials get the closest one that the game has, with the same picture and colour, so they may look different. Unity still logs an error for every Android shader that it loads.
- Web requests that send something, such as `POST`, to websites that don't allow it, and any request to a website that blocks browsers and isn't on the relay's list.
- Sounds in browsers that can't play Ogg Vorbis, such as older versions of Safari.
