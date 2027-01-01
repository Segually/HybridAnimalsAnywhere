# Roadmap

Future goals for this project, in no particular order. Nothing here has a set date.

## Mods: one mod, every platform

The goal is to run the mods people already make for the Android game, unmodified, on every platform this project supports. The same DLL should work on a phone and in a browser. Browsers come first because they are the hardest: they can't load a mod's DLL directly, and running code can't be patched.

A first test works: one unmodified DLL with a Harmony patch changes the menu in the same way on Android and in a browser. See [how it works](ModRuntime/README.md).

- **How:** the game loads a .NET 10 runtime next to itself, which can interpret a mod's DLL. It shares the game's memory, so mods use the same libraries as on Android and reach the game's objects directly.
- **Requirement:** nothing changes for people without mods. The runtime is only downloaded when it's needed, and the modded build stays separate from the normal one for as long as it makes the game bigger or slower.

### Step 0.5: move the HAMP and HAModHelper features out of the game

The game's own code currently has features copied from HAModHelper for HAMP servers. Take them out first, so the game is closer to the original and the real HAModHelper can bring them back as a mod in step 1, without everything being there twice.

- **Goes:** the tabs between the friends list and public servers, the mod portal and player portal tabs, the moderator menu, claim bypass, personal PvP, the friend server's name, the real reason when you are kicked or banned, the community friend server on other platforms than browsers, and land claims for usernames with capital letters.
- **Stays:** anything HAModHelper doesn't do, such as the browser relay and its friend server, which browsers can't connect without.
- **Order:** the hosted game keeps these features until the mod can replace them, so players don't lose them in between.

**Done when:** the game has no HAMP or HAModHelper features of its own and multiplayer still works in browsers without mods.

### Step 1: mods that use HAModHelper

Run mods that only use the [HAModHelper](https://github.com/eris-webserv/HAModHelper) API: items, recipes, dialogue, settings, windows and messages between players. The real, unmodified HAModHelper runs as a mod itself. This also needs a way to add, remove and turn off mods.

**Done when:** a simple mod with an item, a recipe and a setting runs in a browser from the same DLL as on Android, and HAModHelper brings back the features from step 0.5.

### Step 2: hooks and the rest of BepInEx

Support Harmony patches, a mod's own components, BepInEx configs and logs, and direct access to the game and Unity. Code can't be patched while it runs in a browser, so the build adds a place to hook into each of the game's methods.

This step also includes:

- **A mod debugger:** which mod hooks what, how long it takes and what went wrong.
- **Mods that fail safely:** a broken mod is turned off and the game keeps running.
- **Basic asset bundles**, the start of step 3, because most mods with hooks also bring their own models.

**Done when:** a mod with hooks, NPCs, models and sounds of its own runs fully in a browser.

### Step 2.5: web requests that browsers block

Mods can request any website on Android, but a browser only lets them read from sites that allow it (CORS). HAModHelper's mod browser doesn't work because of this. When a mod's request fails in a browser, the [relay server](Server/README.md) makes it instead.

- **Only when needed:** the browser always tries by itself first. Requests that work never go through the relay.
- **Only sites on a list:** the relay refuses everything else, so it can't be used as an open proxy. The list is a setting and starts with `*.erisws.com`, which has the mod browser's files.
- **Only safe requests:** HTTPS on the normal port, and only reading (`GET` and `HEAD`). A blocked request may still have reached the site, so sending it again could do something twice. Cookies and logins are never passed on.
- **The relay's own rules still count:** no private addresses, also not after a redirect, and limits on size, time and requests per player.
- **Mods don't notice:** the same DLL uses the same `HttpClient` as on Android and gets the site's real answer, including its errors.

**Done when:** HAModHelper's mod browser shows its list, icons and descriptions in a browser and can install a mod, and a request to a site that isn't on the list is refused.

### Step 3: rebuild mods on the fly

Mods come with asset bundles made for Android. They are rebuilt for the platform it's on while the mod loads. Keeping the result for the next time isn't worth it: with four mods, two of them large, rebuilding took about 0.6 of the 5 seconds that the mods needed to start.

- **Starting faster:** most of those 5 seconds is .NET running the mods' own code, so that's what to speed up.
- **Models, prefabs and text** should mostly work as they are.
- **Textures and sounds** in formats the platform can't use are converted.
- **Shaders** are replaced with the game's own copy, or translated.
- **Code** starts out interpreted, and the parts that run most are compiled to WebAssembly.

**Done when:** large mods run at a playable speed, without anyone converting a file by hand.

### Step 4: what this makes possible

- **Mod links:** open a link and play with that mod, with nothing to install.
- **Join and get the mods:** a server with mods offers the ones you're missing. Only with their authors' permission, and only after asking you.
- **A code editor in the game:** write a mod, run it in your world and export a DLL that works on Android too.

**Done when:** you can send someone a link and they're playing your mod.

### Later, maybe

- **Hooks on constructors**, no set date. Mods that hook one, such as BackPort Content, can't start in a browser yet. The modded build has to add places for hooks to constructors too, without breaking the objects that Unity makes itself.
- Turning mods on and off without restarting.
- Hosting a modded world from a browser tab.
- Recording a world and rewinding it, to find bugs.

### Not proven yet

- How fast calls between a mod and the game are. Mods that do a lot every frame depend on it.
- Translating shaders.
- Prefabs that use the game's scripts or UI, such as windows. Asset GUIDs were changed in this project, so their references may have to be matched up again.

## Move to Unity 6.7

The project currently uses Unity 2021.3.45f1, the engine version the original game uses. The goal is to move it to Unity 6.7.

- **Why:** Unity 6 lets projects on the free license turn off the Unity splash screen, which 2021.3 doesn't.
- **Requirement:** the game should look and play the same as it does on 2021.3.
- **How:** the upgrade happens on its own branch and is only merged once it matches the 2021.3 version. It affects every platform, so all supported platforms need to be checked.

## More platforms

Browsers are the first platform. The goal is to bring the game to more, with each one getting only the changes it needs.
