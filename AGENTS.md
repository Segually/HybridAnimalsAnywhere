# Instructions for AI agents

This project makes Hybrid Animals run anywhere while staying as close to the original game (v200613) as possible on every platform. It uses Unity 2021.3.45f1.

Read [CONTRIBUTING.md](CONTRIBUTING.md) before changing anything. Its rules apply to you too:

1. **Don't put personal junk into this project.** Never commit account details, Unity organization or cloud project changes, secrets, local paths, or your own notes and temporary files. Unity modifies files by itself, so review the diff and stage files by name. Don't use `git add -A` or `git add .`. Leave out anything the change doesn't need.
2. **Keep platform-specific fixes platform-specific.** Put them inside `#if UNITY_WEBGL` (or the matching platform symbol) and keep the original code unchanged in the `#else`. Don't use a runtime `if` for this. Never edit shared code for a problem only one platform has.
3. **Discuss before big or uncertain changes.** Stop and ask the user before a large change, a change to the original game's behavior, or anything you aren't sure about. Don't guess.
