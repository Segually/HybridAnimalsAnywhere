# Contributing

The goal of this project is to run Hybrid Animals anywhere while staying as close to the original game (v200613) as possible on every platform.

## 1. Don't put your personal junk into this project

Only commit what your change needs. Leave out:

- Your Unity organization, cloud project ID, or any other account details
- Keys, passwords, tokens, and paths from your own computer
- Editor preferences, notes, test files, and builds
- Files Unity changed by itself that your fix doesn't need, such as regenerated font assets

Unity often modifies files just by opening the project, so check your diff before you commit.

## 2. Keep platform-specific fixes platform-specific

If only one platform needs a fix, no other platform should get it. Put the fix inside an `#if` and keep the original code in the `#else`:

```csharp
#if UNITY_WEBGL && !UNITY_EDITOR
		return Mathf.Clamp(PlayerPrefs.GetInt("GraphicsLevel", 2), 1, 3);
#else
		return PlayerPrefs.GetInt("GraphicsLevel");
#endif
```

- `#if` is resolved when the game is compiled, so other platforms don't contain the fix at all. A normal `if` that checks the platform while the game runs is not a replacement.
- If several platforms need the same fix, list them: `#if UNITY_WEBGL || UNITY_IOS`.
- If a new file is only for one platform, wrap the whole file.
- For plugins and assets, use Unity's per-platform settings.

Only change shared code when the fix really applies to every platform.

## 3. Discuss big or uncertain changes first

Open an issue before you start if the change is large, affects many files or platforms, changes how the original game behaves, or you aren't sure it's the right approach. Small, clear fixes can go straight to a pull request.
