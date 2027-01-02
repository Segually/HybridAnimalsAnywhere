# Mods in a browser

Runs mods made for the Android game, unmodified, in a separate modded build. This is an early test: see the [roadmap](../ROADMAP.md) for what it should become.

## Build it

You need:

- The .NET 10 SDK with its WebAssembly tools: `dotnet workload install wasm-tools`.
- `HybridAnimals.GameLibs.Android.2026.3.4.nupkg` in `packages/`. It comes with the [Hybrid Animals mod template](https://github.com/XtraCube/HybridAnimalsModTemplate).

Then:

1. In Unity, select **Build > WebGL (modded test)**. The game is built into `Builds/WebGL-ModdedTest`.
2. Run `ModRuntime/build.sh`. It adds the .NET runtime and the libraries that mods use. The first time takes about 10 minutes and up to 8 GB of memory, because it compiles .NET to WebAssembly. After that, only what changed is compiled again. To try changes faster, set `EmccLinkOptimizationFlag=-O1`, which makes the result bigger.
3. Serve `Builds/WebGL-ModdedTest` with a web server. Online, it should compress `dotnet.native.wasm`, which is over 60 MB without compression and about 12 MB with it. The big files are in a folder with its own name for every build, so browsers and a CDN can keep them for long. See [`nginx-cdn.conf`](../Server/deploy/nginx-cdn.conf).

## Add mods

HAModHelper installs itself when the game starts, and always updates to the newest version (`helper.js`). It comes from its own website, and is only used if its signature is right. Without a connection, the version from last time is used.

Players add other mods with HAModHelper's mod browser: select the pineapple in the menu. To try a mod of your own, drop its DLL on the game or open `/mods/`, which nothing in the game links to. Mods are kept in the browser.

If a mod breaks, the game keeps running and says which one it was:

- A mod that can't start is turned off until the next start, with its hooks and components.
- A hook that fails 100 times in a row is turned off.
- If the game fails twice, or the player reloads it three times within 5 minutes, all mods except HAModHelper are turned off. They can be turned on again in HAModHelper's menu. If it keeps failing, it starts once without any mods (`safety.js`).

To see what each mod hooks, how often and how long that takes, and the last problems, turn on the mod debugger at `/mods/`. It then has a button in the game.

There are three mods to try:

- `TestMod` only uses hooks: the menu's texts are yellow and start with "Modded". `build.sh` builds it too.
- `TestHelperMod` uses [HAModHelper](https://github.com/eris-webserv/HAModHelper). It has an item, a recipe and a setting: the Bright Torch at the crafting table, and a yellow menu. Build it with `dotnet build ModRuntime/TestHelperMod -c Release -p:HAModHelper=/path/to/HAModHelper.GamePlugin.dll`.
- `TestManyHooks` hooks constructors in many ways and checks each one when the menu opens. The console shows "PASS" or "FAIL" for each. One hook fails on purpose, so the log has one error even when everything passes. Build it with `dotnet build ModRuntime/TestManyHooks -c Release`.

## How it works

- **The runtime** (`Runtime`) is .NET 10, and lives inside the game's own memory. The game starts at 256 MB and .NET gets everything below. Mods read and write the game's objects directly, as they do on Android.
- **Compiled or interpreted:** what is the same for every mod is compiled to WebAssembly during the build: most of .NET that mods need to start, Harmony, BepInEx and this runtime (`ChooseCompiled` in `ModRuntime.csproj`). Mods themselves and the game's libraries are interpreted.
- **The libraries** that mods use are the ones from Android. They look up the game's methods by number, and the numbers differ between builds, so `Tool` changes them to use names.
- **Hooks** can't change code that's already running in a browser. Instead, `Tool` gives each of the game's methods and constructors a place for a hook during the build, and Harmony patches go there (`GameHooks.cs`).
- **BepInEx** is the real one. It loads mods from files in memory, and its settings are kept in the browser, apart from the game's saves (`files.js`).
- **Mods' own components** are added to the game without changing its code (`GameClasses.cs`). When the game calls a mod's function or the other way around, a small piece of WebAssembly in between translates the call (`GameFunctions.cs`, `functions.js`).
- **Asset bundles** for Android are changed while they load, so the game accepts them (`GameBundles.cs`).
- **Textures and models** in them that only phones can read are made again in a way that works everywhere (`GameAssets.cs`).
- **Shaders** in those bundles are mostly written for OpenGL ES 2, and browsers use OpenGL ES 3. `GameShaders.cs` translates their text while the bundle loads. If a shader can't be translated, its materials get the game's shader with the same name, or else the closest one (`ModShaders.cs`).
- **Sounds** in those bundles are changed to Ogg or WAV when the game gives them to the browser (`GameSounds.cs`, `sounds.js`).
- **Web requests** go to the website first. If the browser blocks the answer because the website doesn't allow other sites to read it, the [relay server](../Server/README.md) makes the request again, but only for websites on its list (`requests.js`).
- **Copies of popular files:** if the site has them at `/cdn/registry/`, mods from HAModHelper's registry are downloaded from there. Otherwise they are requested like anything else.
- **Restarting:** mods that need a restart ask Android to close the app. Here the page loads again instead (`AppClosing.cs`).
- **A few libraries are changed** while building, because browsers work differently. See `Browser` in `Tool/Program.cs`.

## What doesn't work yet

- Hooks on static constructors, generic methods, methods of structs, and anything outside the game's own code and Unity's UI.
- Mods' shaders that were only made for Vulkan. Their materials get the closest shader that the game has, with the same picture and colour, so they may look different.
- Web requests that send something, such as `POST`, to websites that don't allow it, and any request to a website that blocks browsers and isn't on the relay's list.
- Sounds in browsers that can't play Ogg Vorbis, such as older versions of Safari.
