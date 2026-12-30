# Roadmap

Future goals for this project, in no particular order. Nothing here has a set date.

## Move to Unity 6.7

The project currently uses Unity 2021.3.45f1, the engine version the original game uses. The goal is to move it to Unity 6.7.

- **Why:** Unity 6 lets projects on the free license turn off the Unity splash screen, which 2021.3 doesn't.
- **Requirement:** the game should look and play the same as it does on 2021.3.
- **How:** the upgrade happens on its own branch and is only merged once it matches the 2021.3 version. It affects every platform, so all supported platforms need to be checked.

## Multiplayer in the browser

Multiplayer doesn't work in the browser yet and can crash the game. Browsers can't open the direct network connections the original game uses, so they need a relay server in between. It's planned in two steps.

### Step 1: Relay server

A small relay, written in Rust, that passes the game's original packets between browsers and the game's servers.

- Supports friends' worlds, public servers, invites and hosting.
- Each player can only connect to the friend server and to addresses it has just sent them, such as when joining a world.
- Large chunks pass straight through. A slow browser is paused, not disconnected.

### Step 2: Faster packed items

"Packed items" are items that carry their own icon, texture and mesh. The game sends them as thousands of small values, so a few of them can make a chunk larger than 1 MB. Browsers would load those parts separately instead:

- The relay splits each packed item into its icon, texture and mesh, and stores each part on a CDN, named by a hash of its contents. Items that share a part share the file, so a variant with a new texture reuses the same mesh.
- The browser receives a small item with references to its parts, loads them from the CDN and caches them in IndexedDB. The chunk loads right away and packed items appear once their parts arrive.
- When a browser player sends a packed item back, the relay rebuilds the full original item. If the relay no longer has a part, it asks the browser for it, so items are never damaged.
- Storage is temporary. Parts that haven't been used for a while are deleted, with a limit on total size.
- Only the relay can write to the CDN. It checks images before storing them, and bad ones can be blocked by their hash.
- If the relay can't read a packet, it passes it on unchanged.

This only applies to the browser version. Other platforms and the original servers aren't affected.

## More platforms

Browsers are the first platform. The goal is to bring the game to more, with each one getting only the changes it needs.
