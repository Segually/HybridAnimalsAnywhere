mergeInto(LibraryManager.library, {
  // The game is ready for its mods, and waits until they have loaded.
  ModHostLoad: function () {
    if (Module['mods']) Module['mods'].load();
  },
});
