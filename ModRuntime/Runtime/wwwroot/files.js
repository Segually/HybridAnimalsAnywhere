// Keeps mods and their settings in the browser. They are not part of the game's saves.
import { wanted } from './safety.js';

const promise = request => new Promise((resolve, reject) => { request.onsuccess = () => resolve(request.result); request.onerror = () => reject(request.error); });
let database;
async function store(mode) {
  if (!database) {
    const open = indexedDB.open('HybridAnimalsMods', 1);
    open.onupgradeneeded = () => open.result.createObjectStore('files');
    database = await promise(open);
  }
  return database.transaction('files', mode).objectStore('files');
}

// Every file by its path in the BepInEx folder.
export async function readAll() {
  const files = await store('readonly');
  const [paths, all] = await Promise.all([promise(files.getAllKeys()), promise(files.getAll())]);
  return new Map(paths.map((path, i) => [path, all[i]]));
}

export const readFile = async path => promise((await store('readonly')).get(path));
export const writeFile = async (path, file) => promise((await store('readwrite')).put(file, path));

let saveAll;
// After the mod that asked for it is done.
export const restart = () => setTimeout(async () => { try { await saveAll?.(); } finally { wanted(); location.reload(); } });

// Saves what mods changed while the game runs.
export function keepChanges(Mods) {
  const save = () => {
    const changes = Mods.Changes(); if (!changes.length) return;
    const files = database.transaction('files', 'readwrite').objectStore('files');
    for (const path of changes) path.startsWith('-') ? files.delete(path.slice(1)) : files.put(Mods.Read(path), path);
  };
  // Waits until everything is saved: this transaction only starts after the ones before it.
  saveAll = async () => { save(); await promise((await store('readwrite')).count()); };
  save();
  setInterval(save, 3000);
  addEventListener('pagehide', save);
}

// A mod that is off has ".off" after its name, so BepInEx doesn't see it.
const folder = 'plugins/', off = '.off';
export async function listMods() {
  const paths = await promise((await store('readonly')).getAllKeys());
  return paths.filter(path => path.startsWith(folder) && /\.dll(\.off)?$/.test(path)).map(path => ({ path, name: path.slice(folder.length).replace(/\.off$/, ''), on: !path.endsWith(off) }));
}

// Says what happened to each file.
export async function addMods(list) {
  const done = []; let added = false;
  for (const file of list) {
    const bytes = new Uint8Array(await file.arrayBuffer());
    if (!file.name.endsWith('.dll') || bytes[0] !== 77 || bytes[1] !== 90) { done.push(`${file.name} is not a mod file.`); continue; }
    const files = await store('readwrite');
    files.delete(folder + file.name + off);
    await promise(files.put(bytes, folder + file.name));
    done.push(`${file.name} was added.`); added = true;
  }
  return { added, text: done.join(' ') };
}

export async function removeMod({ path }) { await promise((await store('readwrite')).delete(path)); }

export async function turnMod({ path, on }) {
  const files = await store('readwrite'), file = await promise(files.get(path));
  files.put(file, on ? path + off : path.slice(0, -off.length));
  await promise(files.delete(path));
}
