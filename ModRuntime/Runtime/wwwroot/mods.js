// Starts .NET inside the game's memory and loads the mods in it.
import { makeFunctions } from './functions.js';
import { addMods, keepChanges, readAll, restart } from './files.js';
import { helper, updateHelper } from './helper.js';
import { relayBlockedRequests } from './requests.js';
import { changeSounds } from './sounds.js';
import { chooseMods, notice, showDebugger, wanted, watchStart } from './safety.js';
import { folder } from './version.js';

const base = new URL(folder, import.meta.url); // every build has its own, so browsers and CDNs can keep these files
const bytes = async url => { const r = await fetch(url); if (!r.ok) throw new Error(`${url}: ${r.status}`); return new Uint8Array(await r.arrayBuffer()); };
const list = async url => (await fetch(new URL(url, base))).json();
// These have slightly different types on Android, such as 64-bit lengths.
const different = new Set(['il2cpp_init', 'il2cpp_init_utf16', 'il2cpp_array_new', 'il2cpp_array_new_specific']);

export async function startModRuntime(game) {
  addDropped();
  const choice = chooseMods();
  if (choice === 'none') { notice('The game kept failing to start, so it started without any mods this time.'); return { load() { } }; }
  const started = watchStart();
  relayBlockedRequests();

  let files;
  try { await updateHelper(); files = await readAll(); } catch (e) { console.warn('No mods, because this browser keeps nothing here:', e); }
  // Without mods the game is as it always was.
  if (!files || ![...files.keys()].some(path => path.startsWith('plugins/') && path.endsWith('.dll'))) return { load() { } };

  let runtime;
  const instantiated = ['instantiate', 'instantiateStreaming'].map(name => [name, WebAssembly[name]]);
  const restore = () => { for (const [name, original] of instantiated) WebAssembly[name] = original; };
  for (const [name, original] of instantiated) WebAssembly[name] = async (source, imports) => {
    if (!imports?.env) return original.call(WebAssembly, source, imports);
    for (const key of Object.keys(imports.env)) if (key.startsWith('il2cpp_') || key.startsWith('mono_')) {
      const f = game.functions[key]; if (!f) continue;
      imports.env[key] = different.has(key) ? (...values) => f(...values.map(Number)) : f;
    }
    const result = await original.call(WebAssembly, source, imports);
    runtime = result.instance ?? result;
    return result;
  };
  let api;
  try {
    const { dotnet } = await import(new URL('_framework/dotnet.js', base));
    api = await dotnet.withModuleConfig({ wasmMemory: game.memory }).withConfig({ disableNoCacheFetch: true }).create();
  } finally { restore(); }

  // Each side has to look again when the other made the memory bigger.
  const grow = game.memory.grow;
  game.memory.grow = function (pages) { const before = grow.call(this, pages); api.Module.refreshMemory(); return before; };

  const exports = await api.getAssemblyExports('ModRuntime');
  api.setModuleImports('mods', { restart, ...makeFunctions(game, runtime.exports.__indirect_function_table, size => api.Module._malloc(size)) });
  await api.runMain();
  const { Mods } = exports;

  for (const [path, file] of files) Mods.Write(path, file);
  // Mods search through all libraries, so they all have to be there, like on Android. "core" is for mods that look at BepInEx's files.
  const [core, libraries] = await Promise.all(['core/list.json', 'libraries/list.json'].map(list));
  await Promise.all([
    ...core.map(async name => Mods.Write('core/' + name, await bytes(new URL('core/' + name, base)))),
    ...libraries.map(async name => Mods.AddLibrary(name, await bytes(new URL(`libraries/${name}.dll`, base)))),
  ]);
  Mods.Changes();
  changeSounds(Mods);
  return {
    load() {
      try {
        // HAModHelper's own list of mods that are off, so they can be turned on again in its menu.
        if (choice === 'helper' && files.has(helper) && Mods.TurnOffAllExcept(helper)) notice('The game kept failing or restarting, so your mods were turned off. You can turn them on again in the mod menu (the pineapple).');
        Mods.Load();
      } catch (e) { console.error('Mods could not load:', e); notice('Mods could not load.'); }
      keepChanges(Mods); showDebugger(Mods);
      setInterval(() => { Mods.News().forEach(notice); started(Mods); }, 1000);
    },
  };
}

// Adding a mod by dropping it on the game.
function addDropped() {
  addEventListener('dragover', e => e.preventDefault());
  addEventListener('drop', async e => {
    e.preventDefault();
    const files = [...e.dataTransfer.files]; if (!files.length || !confirm(`Add ${files.map(file => file.name).join(', ')} and restart the game?`)) return;
    try { const { added, text } = await addMods(files); if (added) { wanted(); location.reload(); } else alert(text); } catch (error) { alert(`That didn't work: ${error.message}`); }
  });
}
