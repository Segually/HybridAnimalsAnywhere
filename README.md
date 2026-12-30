# HybridAnimalsAnywhere

Play Hybrid Animals anywhere and everywhere.

**[Play it in your browser at ha.segually.dev](https://ha.segually.dev)**

This project ports the Hybrid Animals mobile game to platforms it was never released on, starting with web browsers. It is built on [HADecompiled](https://github.com/Segually/HADecompiled), a decompilation of version v200613, and aims to stay as close to the original game as possible on every platform.

## Status

| Platform | Status |
|---|---|
| Browser (WebGL) | Singleplayer and multiplayer work. Multiplayer needs the [relay server](Server/README.md). |

Other platforms haven't been worked on yet.

### What's different in the browser

- Game files are loaded up front, because browsers can't load them on demand the way the original game expects.
- Text boxes use the browser's own text input on touch screens, so phone keyboards work.
- In-game purchases are free. No real payments are made.
- Graphics, terrain loading and item icons are lighter on memory and performance.
- Keyboard and gamepad input are turned on.
- Multiplayer goes through a [relay server](Server/README.md), because browsers can't open the connections the original game uses.
- Items with their own icon, texture and mesh are downloaded once and kept in the browser, instead of being sent again every time.

## How it works

Every platform shares one project and one branch. A fix that only one platform needs is wrapped in an `#if` for that platform, with the original code kept in the `#else`. The fix is left out of every other platform's build, so each platform gets only the changes it needs.

These things are different on every platform:

- The friends list has tabs to switch to the public server list and back.
- Multiplayer uses the community friend server at `hamp.erisws.com`. A friend server you set yourself still works.
- On HAMP servers, the community servers for this game, you get the same extras as with [HAModHelper](https://github.com/eris-webserv/HAModHelper): tabs for mod portals and player portals on the teleport screen, the real reason when you are kicked or banned, and the moderator menu.
- You can edit your own land claims if your username has capital letters.

See [CONTRIBUTING.md](CONTRIBUTING.md) for the rules and an example.

## Building

You need Unity 2021.3.45f1.

> **Note:** This Unity version has a [known security vulnerability](https://unity.com/security/sept-2025-01), but it is the engine version the game uses.

### Browser

1. Install **WebGL Build Support** for Unity 2021.3.45f1.
2. Open the project in Unity.
3. Select **Build > WebGL** in the menu bar. The game is built into `Builds/WebGL`.

You can also build from the command line:

```sh
Unity -batchmode -nographics -quit -projectPath . -buildTarget WebGL -executeMethod WebGLBuild.Build
```

The game has to be opened through a web server, not by double-clicking `index.html`. The build is compressed with Brotli, so the server must send these headers:

| Files | Headers |
|---|---|
| All `.br` files | `Content-Encoding: br` |
| `.wasm.br` | `Content-Type: application/wasm` |
| `.js.br` | `Content-Type: application/javascript` |

Browsers only accept Brotli over HTTPS or on `localhost`.

For multiplayer, the relay also has to be running. [Server/README.md](Server/README.md) explains how to host the game and the relay, and how to add your own files or replace the game's.

## Asset bundles for mods

Asset GUIDs were changed to make the project run properly in Unity. Asset bundles built with it will likely not work with the original game, especially UI assets, because the GUIDs may no longer match the original references.

## Credits

Game versions above v185 were compiled with IL2CPP, which leaves the C# scripts as empty stubs. HADecompiled restored them by reverse engineering `libil2cpp.so`. Most of the conversion back into proper C# was done by Claude using [Claude Code](https://claude.com/product/claude-code).

## License

This project has no license. The code is shared solely for interoperability purposes with the [HAModLoader](https://github.com/eris-webserv/HAModHelper) project.

All game assets and code belong to © [Abstract Software Inc.](https://www.abstractsoftwares.com/)

This project is not affiliated with or endorsed by Abstract Software Inc.
