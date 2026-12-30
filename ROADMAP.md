# Roadmap

Future goals for this project, in no particular order. Nothing here has a set date.

## Move to Unity 6.7

The project currently uses Unity 2021.3.45f1, the engine version the original game uses. The goal is to move it to Unity 6.7.

- **Why:** Unity 6 lets projects on the free license turn off the Unity splash screen, which 2021.3 doesn't.
- **Requirement:** the game should look and play the same as it does on 2021.3.
- **How:** the upgrade happens on its own branch and is only merged once it matches the 2021.3 version. It affects every platform, so all supported platforms need to be checked.

## Faster packed items in the browser

"Packed items" are items that carry their own icon, texture and mesh. The game sends them as thousands of small values, so a few of them can make a chunk larger than 1 MB. In the browser, the [relay server](Server/README.md) now sends each different part once, as a file that the browser keeps.

This is built and passes its automated tests, but **hasn't been tried with real packed items in the game yet**. Still to check:

- Icons, textures and models look right, including on hats.
- Items placed by a browser player look right to players on other platforms.
- Items brought back to singleplayer are still intact after saving and reloading.

## More platforms

Browsers are the first platform. The goal is to bring the game to more, with each one getting only the changes it needs.
