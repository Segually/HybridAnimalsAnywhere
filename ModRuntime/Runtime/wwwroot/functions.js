// Makes the functions that go between the game and .NET (see GameFunctions.cs). Each side has its own table of
// functions, and only calls one that has exactly the type it expects, so these are small WebAssembly modules.
const types = { i: 0x7f, j: 0x7e, f: 0x7d, d: 0x7c };
const loads = { i: 0x28, j: 0x29, f: 0x2a, d: 0x2b }, stores = { i: 0x36, j: 0x37, f: 0x38, d: 0x39 };
const PLACE = 8;

const number = n => { const out = []; do { let b = n & 127; n >>>= 7; if (n) b |= 128; out.push(b); } while (n); return out; };
const signed = n => { const out = []; for (;;) { const b = n & 127; n >>= 7; if (n === 0 && !(b & 64) || n === -1 && b & 64) { out.push(b); return out; } out.push(b | 128); } };
const many = items => [...number(items.length), ...items.flat()];
const sized = content => [...number(content.length), ...content];
const section = (id, content) => [id, ...sized(content)];
const text = s => sized([...s].map(c => c.charCodeAt(0)));
// "fij" is a function that gives a float for an int and a long. "v" is nothing.
const type = s => [0x60, ...many([...s.slice(1)].map(c => [types[c]])), ...many(s[0] === 'v' ? [] : [[types[s[0]]]])];
const at = offset => [0, ...number(offset)];
const get = local => [0x20, ...number(local)];

function build(functionTypes, imports, main, locals, code, values) {
  const body = [...many(locals ? [[1, types.i]] : []), ...code, 0x0b];
  const module = new WebAssembly.Module(new Uint8Array([
    0, 0x61, 0x73, 0x6d, 1, 0, 0, 0,
    ...section(1, many(functionTypes.map(type))),
    ...section(2, many(imports.map(([name, ...kind]) => [...text('m'), ...text(name), ...kind]))),
    ...section(3, many([[main]])),
    ...section(7, many([[...text('f'), 0, ...number(imports.filter(i => i[1] === 0).length)]])),
    ...section(10, many([sized(body)])),
  ]));
  return new WebAssembly.Instance(module, { m: values }).exports.f;
}

export function makeFunctions(game, dotnetTable, allocate) {
  const memory = ['memory', 2, 0, 1];
  const add = (table, f) => { const place = table.grow(1); table.set(place, f); return place; };
  let top;
  return {
    // Puts one of .NET's functions in the game's table, so that the game can call it.
    shareFunction: place => add(game.table, dotnetTable.get(place)),

    // For the game: puts the values in memory and calls .NET's run(id, values, result).
    makeCallback(signature, id, run) {
      top ??= new WebAssembly.Global({ value: 'i32', mutable: true }, allocate(1 << 18));
      const values = [...signature.slice(1)], n = values.length, result = n * PLACE, p = n;
      const code = [
        0x23, 0, 0x22, ...number(p), 0x41, ...signed(result + PLACE), 0x6a, 0x24, 0,
        ...values.flatMap((t, i) => [...get(p), ...get(i), stores[t], ...at(i * PLACE)]),
        0x41, ...signed(id), ...get(p), ...get(p), 0x41, ...signed(result), 0x6a, 0x10, 0,
        ...get(p), 0x24, 0,
        ...(signature[0] === 'v' ? [] : [...get(p), loads[signature[0]], ...at(result)]),
      ];
      return add(game.table, build([signature, 'viii'], [memory, ['run', 0, 1], ['top', 3, types.i, 1]], 0, true, code,
        { memory: game.memory, run: dotnetTable.get(run), top }));
    },

    // For .NET: call(function, values, result) takes the values from memory and calls that function of the game.
    makeCaller(signature) {
      const values = [...signature.slice(1)], result = signature[0];
      const code = [
        ...(result === 'v' ? [] : get(2)),
        ...values.flatMap((t, i) => [...get(1), loads[t], ...at(i * PLACE)]),
        ...get(0), 0x11, 0, 0,
        ...(result === 'v' ? [] : [stores[result], ...at(0)]),
      ];
      return add(dotnetTable, build([signature, 'viii'], [memory, ['table', 1, 0x70, 0, 0]], 1, false, code, { memory: game.memory, table: game.table }));
    },
  };
}
