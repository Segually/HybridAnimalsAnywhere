// Asks the relay server (Server/) for what the browser isn't allowed to read from other websites.
const connectTime = 10000;
let connection; // a promise of { send, waiting } while there is one
let next = 1;

function relayUrl() {
  const { protocol, hostname, host } = location;
  if (hostname === 'localhost' || hostname === '127.0.0.1') return `ws://${hostname}:8002/relay`;
  return `${protocol === 'https:' ? 'wss' : 'ws'}://${host}/relay`;
}

function connect() {
  const opening = new Promise((resolve, reject) => {
    const socket = new WebSocket(relayUrl());
    const waiting = new Map();
    const timer = setTimeout(() => socket.close(), connectTime);
    socket.binaryType = 'arraybuffer';
    socket.onopen = () => socket.send(JSON.stringify({ v: 1, role: 'fetch' }));
    socket.onclose = () => {
      clearTimeout(timer);
      if (connection === opening) connection = null;
      reject(new Error('no connection to the relay'));
      for (const request of waiting.values()) request.fail('connection lost');
    };
    socket.onmessage = ({ data }) => {
      if (typeof data !== 'string') {
        waiting.get(new DataView(data).getUint32(0, true))?.data(new Uint8Array(data, 4));
        return;
      }
      const message = JSON.parse(data);
      if (message.type === 'ready') { clearTimeout(timer); resolve({ waiting, send: value => socket.send(JSON.stringify(value)) }); return; }
      if (message.type === 'error') { socket.close(); return; }
      const request = waiting.get(message.id); if (!request) return;
      if (message.status) { request.start(message); return; }
      waiting.delete(message.id);
      if (message.done) request.end(); else request.fail(message.error);
    };
  });
  return opening;
}

async function relay(request) {
  const { send, waiting } = await (connection ??= connect());
  const { signal } = request;
  signal.throwIfAborted();
  const id = next++;
  return new Promise((resolve, reject) => {
    let body;
    const stop = error => {
      if (waiting.delete(id)) send({ id, cancel: true });
      reject(error); try { body?.error(error); } catch { /* already finished */ }
    };
    const aborted = () => stop(signal.reason);
    const finish = () => signal.removeEventListener('abort', aborted);
    signal.addEventListener('abort', aborted);
    waiting.set(id, {
      start({ status, headers, url }) {
        const stream = new ReadableStream({ start(controller) { body = controller; }, cancel() { finish(); stop(new Error('cancelled')); } });
        const empty = request.method === 'HEAD' || [204, 205, 304].includes(status);
        const response = new Response(empty ? null : stream, { status, headers });
        Object.defineProperty(response, 'url', { value: url });
        resolve(response);
      },
      data(piece) { body?.enqueue(piece); },
      end() { finish(); body?.close(); },
      fail(reason) { finish(); const error = new TypeError(`The relay couldn't load it: ${reason}`); reject(error); body?.error(error); },
    });
    send({ id, method: request.method, url: request.url, headers: Object.fromEntries(request.headers), follow: request.redirect === 'follow' });
  });
}

// The site's own copies of files that many players download, which a CDN can keep. See Server/deploy/nginx-cdn.conf.
const registry = 'https://hamp-mods.erisws.com/v1/', copies = new URL('/cdn/registry/', location.href);
const copied = /^(mods|builds\/\d+\/(dll|icon)|hamh\/(latest|[0-9a-f]{64}\.dll))$/;
let noCopies = false;
async function fromCopy(original, request) {
  const path = request.url.startsWith(registry) && request.url.slice(registry.length);
  if (noCopies || !path || request.method !== 'GET' || !copied.test(path)) return;
  try {
    const response = await original(new URL(path, copies), { signal: request.signal });
    if (response.ok && !response.headers.get('content-type')?.startsWith('text/html')) return response;
    if (response.status === 404) noCopies = true; // this site doesn't have them
  } catch (error) { if (request.signal.aborted) throw error; }
}

// Both .NET's HttpClient and Unity's web requests end up in fetch.
export function relayBlockedRequests() {
  const original = globalThis.fetch;
  globalThis.fetch = async function (input, init) {
    let response, failure;
    // Reading the request first, because fetch can use up what it's given.
    let request;
    try { request = new Request(input instanceof Request ? input.clone() : input, init?.body ? { ...init, body: undefined } : init); } catch { /* fetch explains what's wrong */ }
    const copy = request && await fromCopy(original, request);
    if (copy) return copy;
    try { response = await original.call(this, input, init); } catch (error) { failure = error; }
    // A site that sends the browser elsewhere is hidden too, if the mod wants to see that itself.
    if (response && response.type !== 'opaqueredirect') return response;
    const url = request && new URL(request.url);
    const possible = url?.protocol === 'https:' && url.origin !== location.origin && ['GET', 'HEAD'].includes(request.method) && !request.signal.aborted;
    if (possible) {
      try { return await relay(request); } catch (error) {
        if (request.signal.aborted) throw error;
        console.warn(`${url.origin} can't be read from a browser, and not through the relay either:`, error.message);
      }
    }
    if (failure) throw failure;
    return response;
  };
}
