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
    var entry = { state: HARelay.CONNECTING, socket: null, queue: [], offset: 0, available: 0, unreported: 0 };
    HARelay.connections[id] = entry;
    var hello = JSON.stringify({
      v: 1,
      role: ['friend', 'game', 'ping'][role],
      ip: UTF8ToString(ip),
      port: port,
      session: HARelay.session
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
        entry.queue.push(new Uint8Array(event.data));
        entry.available += event.data.byteLength;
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
