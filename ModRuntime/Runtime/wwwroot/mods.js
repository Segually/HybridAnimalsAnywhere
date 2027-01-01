// Starts .NET inside the game's memory and loads the mods in it.
const base = new URL('.', import.meta.url);
const bytes = async url => { const r = await fetch(url); if (!r.ok) throw new Error(`${url}: ${r.status}`); return new Uint8Array(await r.arrayBuffer()); };
// These have slightly different types on Android, such as 64-bit lengths.
const different = new Set(['il2cpp_init', 'il2cpp_init_utf16', 'il2cpp_array_new', 'il2cpp_array_new_specific']);

export async function startModRuntime(game) {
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
    api = await dotnet.withModuleConfig({ wasmMemory: game.memory }).create();
  } finally { restore(); }

  // Each side has to look again when the other made the memory bigger.
  const grow = game.memory.grow;
  game.memory.grow = function (pages) { const before = grow.call(this, pages); api.Module.refreshMemory(); return before; };

  const exports = await api.getAssemblyExports('ModRuntime');
  const functions = runtime.exports.__indirect_function_table;
  api.setModuleImports('mods', {
    // Puts one of .NET's functions in the game's table, so that the game can call it.
    shareFunction(number) {
      const shared = game.table.grow(1);
      game.table.set(shared, functions.get(number));
      return shared;
    },
  });
  await api.runMain();
  const { Mods } = exports;

  const list = await (await fetch(new URL('mods.json', base))).json();
  const libraries = new Set(await (await fetch(new URL('libraries/list.json', base))).json());
  const added = new Set();
  async function add(file, isMod) {
    for (const name of Mods.Needs(file)) if (libraries.has(name) && !added.has(name)) {
      added.add(name);
      await add(await bytes(new URL(`libraries/${name}.dll`, base)), false);
    }
    Mods.Add(file, isMod);
  }
  for (const name of list) await add(await bytes(new URL(name, base)), true);
  return { load() { try { Mods.Load(); } catch (e) { console.error('Mods could not load:', e); } } };
}
