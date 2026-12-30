// Browser side of the relay in Server/. Browsers can't open the TCP connections the game
// uses, so each one goes through a WebSocket that carries the same bytes.
mergeInto(LibraryManager.library, {
  $HARelay: {
    CONNECTING: 1,
    OPEN: 2,
    CLOSED: 3,
    REPORT_EVERY: 65536,
    next: 1,
    session: '',
    sessionOwner: 0,
    connections: {},
    url: function() {
      var page = window.location;
      if (page.hostname === 'localhost' || page.hostname === '127.0.0.1') {
        return 'ws://' + page.hostname + ':8002/relay';
      }
      return (page.protocol === 'https:' ? 'wss://' : 'ws://') + page.host + '/relay';
    },

    // Packed items carry their own icon, texture and mesh. The relay sends those as names of
    // files, which are downloaded once and kept in IndexedDB. The game only gets to see the
    // data that uses a file once the file is here.
    reading: 0,
    game: 0,
    files: {},
    fileBytes: 0,
    database: null,
    openDatabase: function() {
      if (HARelay.database) return HARelay.database;
      HARelay.database = new Promise(function(resolve) {
        var request = indexedDB.open('ha-parts', 1);
        request.onupgradeneeded = function() {
          request.result.createObjectStore('parts', { keyPath: 'name' }).createIndex('used', ['used', 'size']);
        };
        request.onerror = request.onblocked = function() { resolve(null); };
        request.onsuccess = function() {
          resolve(request.result);
          HARelay.cleanDatabase(request.result);
        };
      }).catch(function() { return null; });
      return HARelay.database;
    },
    // Keeps 200 MB of the most recently used files, and none unused for 30 days.
    cleanDatabase: function(database) {
      var oldest = Date.now() - 30 * 24 * 3600 * 1000;
      var total = 0;
      var store = database.transaction('parts', 'readwrite').objectStore('parts');
      store.index('used').openKeyCursor(null, 'prev').onsuccess = function(event) {
        var cursor = event.target.result;
        if (!cursor) return;
        total += cursor.key[1];
        if (cursor.key[0] < oldest || total > 200 * 1024 * 1024) store.delete(cursor.primaryKey);
        cursor.continue();
      };
    },
    readDatabase: function(name) {
      return HARelay.openDatabase().then(function(database) {
        return new Promise(function(resolve) {
          if (!database) return resolve(null);
          var request = database.transaction('parts').objectStore('parts').get(name);
          request.onerror = function() { resolve(null); };
          request.onsuccess = function() {
            var found = request.result;
            if (found && found.used < Date.now() - 24 * 3600 * 1000) HARelay.writeDatabase(name, found.data);
            resolve(found ? found.data : null);
          };
        });
      }).catch(function() { return null; });
    },
    writeDatabase: function(name, data) {
      HARelay.openDatabase().then(function(database) {
        if (!database) return;
        database.transaction('parts', 'readwrite').objectStore('parts')
          .put({ name: name, data: data, used: Date.now(), size: data.length });
      }).catch(function() {});
    },
    download: function(url, name) {
      var abort = new AbortController();
      var timer = setTimeout(function() { abort.abort(); }, 8000);
      return fetch(url + name, { signal: abort.signal, credentials: 'omit' }).then(function(response) {
        return response.ok ? response.arrayBuffer() : null;
      }).then(function(buffer) {
        clearTimeout(timer);
        if (!buffer || !window.crypto || !crypto.subtle) return null;
        // The name is a hash of the contents, so anything else is easy to notice.
        return crypto.subtle.digest('SHA-256', buffer).then(function(hash) {
          var id = Array.from(new Uint8Array(hash), function(b) { return (b + 256).toString(16).slice(1); }).join('');
          return id === name.split('.')[0] ? new Uint8Array(buffer) : null;
        });
      }).catch(function() {
        clearTimeout(timer);
        return null;
      });
    },
    gotFile: function(name, data) {
      var file = HARelay.files[name];
      if (file.data) return;
      file.data = data;
      HARelay.fileBytes += data.length;
      if (HARelay.fileBytes < 64 * 1024 * 1024) return;
      // The game may not have read recently mentioned files yet, so those have to stay.
      for (var other in HARelay.files) {
        if (HARelay.files[other].data && HARelay.files[other].mentioned < Date.now() - 600000) {
          HARelay.fileBytes -= HARelay.files[other].data.length;
          delete HARelay.files[other];
        }
      }
    },
    needFile: function(entry, name) {
      var file = HARelay.files[name] = HARelay.files[name] || { data: null, loading: null, mentioned: 0 };
      file.mentioned = Date.now();
      entry.known[name] = true;
      if (file.data) return;
      entry.blocked.push(name);
      file.loading = file.loading || HARelay.readDatabase(name).then(function(data) {
        if (data) return HARelay.gotFile(name, data);
        return HARelay.download(entry.parts, name).then(function(data) {
          if (!data) return;
          HARelay.gotFile(name, data);
          HARelay.writeDatabase(name, data);
        });
      }).then(function() { file.loading = null; });
      file.loading.then(function() {
        if (file.data) return HARelay.advance(entry);
        if (entry.requested[name] || entry.socket.readyState !== WebSocket.OPEN) return;
        // The relay always has it, just more slowly.
        entry.requested[name] = true;
        entry.socket.send('get:' + name);
        setTimeout(function() { if (!file.data) entry.socket.close(); }, 20000);
      });
    },
    // Hands over everything up to the first file that isn't here yet.
    advance: function(entry) {
      while (entry.blocked.length) {
        var item = entry.blocked[0];
        if (typeof item === 'string') {
          if (!HARelay.files[item] || !HARelay.files[item].data) return;
        } else {
          entry.queue.push(item);
          entry.available += item.length;
        }
        entry.blocked.shift();
      }
    },
    closed: function(id, entry) {
      entry.state = HARelay.CLOSED;
      if (HARelay.sessionOwner === id) {
        HARelay.session = '';
        HARelay.sessionOwner = 0;
      }
    }
  },

  HA_RelayOpen__deps: ['$HARelay'],
  HA_RelayOpen: function(role, ip, port) {
    var id = HARelay.next++;
    var entry = { state: HARelay.CONNECTING, socket: null, queue: [], offset: 0, available: 0, unreported: 0,
      parts: null, blocked: [], known: {}, requested: {}, incoming: null };
    HARelay.connections[id] = entry;
    if (role === 1) HARelay.game = id;
    var hello = JSON.stringify({
      v: 1,
      role: ['friend', 'game', 'ping'][role],
      ip: UTF8ToString(ip),
      port: port,
      session: HARelay.session,
      parts: true
    });
    var socket;
    try {
      socket = new WebSocket(HARelay.url());
    } catch (error) {
      entry.state = HARelay.CLOSED;
      return id;
    }
    entry.socket = socket;
    socket.binaryType = 'arraybuffer';
    socket.onopen = function() { socket.send(hello); };
    socket.onmessage = function(event) {
      if (typeof event.data !== 'string') {
        // No size limit here: the relay stops sending while too much is waiting.
        var data = new Uint8Array(event.data);
        if (entry.incoming) {
          HARelay.gotFile(entry.incoming, data);
          HARelay.writeDatabase(entry.incoming, data);
          entry.incoming = null;
        } else {
          entry.blocked.push(data);
        }
        HARelay.advance(entry);
        return;
      }
      if (entry.state === HARelay.OPEN) {
        var name = event.data.slice(5);
        if (event.data.startsWith('part:')) HARelay.needFile(entry, name);
        else if (event.data.startsWith('data:')) entry.incoming = name;
        return;
      }
      var reply = JSON.parse(event.data);
      if (reply.type !== 'ready') {
        console.warn('Relay refused the connection: ' + reply.code);
        socket.close();
        return;
      }
      if (role === 0) {
        HARelay.session = reply.session;
        HARelay.sessionOwner = id;
      }
      if (reply.parts) entry.parts = new URL(reply.parts, window.location.href).href;
      entry.state = HARelay.OPEN;
    };
    socket.onclose = function() { HARelay.closed(id, entry); };
    return id;
  },

  HA_RelayState__deps: ['$HARelay'],
  HA_RelayState: function(id) {
    var entry = HARelay.connections[id];
    return entry ? entry.state : HARelay.CLOSED;
  },

  // Copies exactly `length` bytes, or nothing if they haven't all arrived yet.
  HA_RelayReceive__deps: ['$HARelay'],
  HA_RelayReceive: function(id, pointer, length) {
    var entry = HARelay.connections[id];
    if (!entry || entry.available < length) return 0;
    HARelay.reading = id;
    var left = length;
    while (left > 0) {
      var first = entry.queue[0];
      var count = Math.min(left, first.length - entry.offset);
      HEAPU8.set(first.subarray(entry.offset, entry.offset + count), pointer);
      pointer += count;
      left -= count;
      entry.offset += count;
      if (entry.offset === first.length) {
        entry.queue.shift();
        entry.offset = 0;
      }
    }
    entry.available -= length;
    entry.unreported += length;
    if (entry.unreported >= HARelay.REPORT_EVERY && entry.socket.readyState === WebSocket.OPEN) {
      entry.socket.send(String(entry.unreported));
      entry.unreported = 0;
    }
    return 1;
  },

  HA_RelaySend__deps: ['$HARelay'],
  HA_RelaySend: function(id, pointer, length) {
    var entry = HARelay.connections[id];
    if (entry && entry.state === HARelay.OPEN && entry.socket.readyState === WebSocket.OPEN) {
      entry.socket.send(HEAPU8.slice(pointer, pointer + length));
    }
  },

  // Whether the data being read right now can refer to files.
  HA_PartsEnabled__deps: ['$HARelay'],
  HA_PartsEnabled: function() {
    var entry = HARelay.connections[HARelay.reading];
    return entry && entry.parts ? 1 : 0;
  },

  // Whether the relay can put this file back into an item sent to the current game server.
  HA_PartKnown__deps: ['$HARelay'],
  HA_PartKnown: function(name) {
    var entry = HARelay.connections[HARelay.game];
    return entry && entry.known[UTF8ToString(name)] ? 1 : 0;
  },

  HA_PartSize__deps: ['$HARelay'],
  HA_PartSize: function(name) {
    var file = HARelay.files[UTF8ToString(name)];
    return file && file.data ? file.data.length : -1;
  },

  HA_PartRead__deps: ['$HARelay'],
  HA_PartRead: function(name, pointer) {
    HEAPU8.set(HARelay.files[UTF8ToString(name)].data, pointer);
  },

  // Ends the connection being read.
  HA_PartFailed__deps: ['$HARelay'],
  HA_PartFailed: function() {
    var entry = HARelay.connections[HARelay.reading];
    if (!entry) return;
    console.error('A packed item could not be read');
    entry.available = 0;
    entry.queue = [];
    entry.blocked = [];
    HARelay.closed(HARelay.reading, entry);
    entry.socket.onmessage = null;
    entry.socket.close();
  },

  // Bytes the browser hasn't been able to send yet.
  HA_RelayUnsent__deps: ['$HARelay'],
  HA_RelayUnsent: function(id) {
    var entry = HARelay.connections[id];
    return entry && entry.socket ? entry.socket.bufferedAmount : 0;
  },

  HA_RelayClose__deps: ['$HARelay'],
  HA_RelayClose: function(id) {
    var entry = HARelay.connections[id];
    if (!entry) return;
    HARelay.closed(id, entry);
    delete HARelay.connections[id];
    if (entry.socket) {
      entry.socket.onopen = entry.socket.onmessage = entry.socket.onclose = null;
      entry.socket.close();
    }
  }
});
