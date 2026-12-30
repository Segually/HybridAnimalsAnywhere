# Roadmap

Future goals for this project, in no particular order. Nothing here has a set date.

## Move to Unity 6.7

The project currently uses Unity 2021.3.45f1, the engine version the original game uses. The goal is to move it to Unity 6.7.

- **Why:** Unity 6 lets projects on the free license turn off the Unity splash screen, which 2021.3 doesn't.
- **Requirement:** the game should look and play the same as it does on 2021.3.
- **How:** the upgrade happens on its own branch and is only merged once it matches the 2021.3 version. It affects every platform, so all supported platforms need to be checked.

## Multiplayer in the browser

Multiplayer doesn't work in the browser yet and can crash the game. Browsers can't open the direct network connections the original game uses, so the browser version needs its own way to connect.

## More platforms

Browsers are the first platform. The goal is to bring the game to more, with each one getting only the changes it needs.
