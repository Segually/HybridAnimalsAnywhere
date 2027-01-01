// HAModHelper comes with the modded game: this installs its newest version and keeps it up to date. It is downloaded from
// its own website, and only used if it is signed by the people who make it.
import { readFile, writeFile } from './files.js';

export const helper = 'plugins/HAModHelper.GamePlugin.dll';
const site = 'https://hamp-mods.erisws.com/v1/hamh/', id = 'HAModHelper.GamePlugin';
const publicKey = 'MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEYgKfdS0okjy0p598sVrp7FhMIJeRRBiZpQDR8XDY+rmsTTOOyBa1rGH+x6S2luCSe6No4ezMfCqXW/aj3UPAqw==';
const patience = 5000, patienceFirst = 60000; // with and without an older version to use instead

const fromHex = text => Uint8Array.from(text.match(/../g), pair => parseInt(pair, 16));
const hash = async data => [...new Uint8Array(await crypto.subtle.digest('SHA-256', data))].map(b => b.toString(16).padStart(2, '0')).join('');

// Signatures come as two numbers with their lengths, but browsers want both as exactly 32 bytes.
function plainSignature(signature) {
  const plain = new Uint8Array(64);
  let at = 2;
  for (const end of [32, 64]) {
    const length = signature[at + 1], number = signature.slice(at + 2, at + 2 + length).slice(-32);
    plain.set(number, end - number.length); at += 2 + length;
  }
  return plain;
}

async function isReal({ version, sha256, signature }) {
  if (!/^[0-9a-f]{64}$/.test(sha256)) return false;
  const key = await crypto.subtle.importKey('spki', Uint8Array.from(atob(publicKey), c => c.charCodeAt(0)), { name: 'ECDSA', namedCurve: 'P-256' }, false, ['verify']);
  return crypto.subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, key, plainSignature(fromHex(signature)), new TextEncoder().encode(`${id}\n${version}\n${sha256}`));
}

async function update(have, signal) {
  const get = async path => { const r = await fetch(site + path, { signal }); if (!r.ok) throw new Error(`${path}: ${r.status}`); return r; };
  const newest = await (await get('latest')).json();
  if (!await isReal(newest)) throw new Error('its signature is wrong');
  if (have && await hash(have) === newest.sha256) return;
  const file = new Uint8Array(await (await get(`${newest.sha256}.dll`)).arrayBuffer());
  if (await hash(file) !== newest.sha256) throw new Error('the download is damaged');
  await writeFile(helper, file);
}

export async function updateHelper() {
  const have = await readFile(helper);
  try { await update(have, AbortSignal.timeout(have ? patience : patienceFirst)); } catch (e) { console.warn('Could not get the newest HAModHelper:', e); }
}
