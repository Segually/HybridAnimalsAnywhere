mergeInto(LibraryManager.library, {
  // Saves when the tab is hidden, closed or reloaded. That's the last moment a page can count on.
  HA_SaveWhenHidden__deps: ['$FS', '$IDBFS'],
  HA_SaveWhenHidden: function(save) {
    // Unity's own copying to browser storage compares all files first. A closing page has no
    // time for that, so put the new files in directly. Unity then sees they're up to date.
    function storeNewFiles() {
      var mount = Module.__unityIdbfsMount.mount;
      var db = IDBFS.dbs[mount.mountpoint];
      if (!db) return;
      // Includes files from just before, which Unity may not have copied yet.
      var since = Date.now() - 10000;
      IDBFS.getLocalSet(mount, function(error, local) {
        if (error) throw error;
        var paths = Object.keys(local.entries).filter(function(path) {
          return local.entries[path].timestamp.getTime() >= since;
        });
        if (!paths.length) return;
        var transaction = db.transaction([IDBFS.DB_STORE_NAME], 'readwrite');
        transaction.onabort = function() { console.warn('Could not save to browser storage: ' + transaction.error); };
        var store = transaction.objectStore(IDBFS.DB_STORE_NAME);
        paths.forEach(function(path) {
          IDBFS.loadLocalEntry(path, function(error, entry) {
            if (error) throw error;
            store.put(entry, path);
          });
        });
        if (transaction.commit) transaction.commit();
      });
    }
    function onHide() {
      {{{ makeDynCall('v', 'save') }}}();
      try {
        storeNewFiles();
      } catch (error) {
        console.warn('Could not save to browser storage: ' + error);
      }
    }
    document.addEventListener('visibilitychange', function() {
      if (document.visibilityState === 'hidden') onHide();
    });
    window.addEventListener('pagehide', onHide);
  }
});
