// Starts the .NET runtime for mods before the game, and gives it the game's memory and functions.
Module['preRun'] = [].concat(Module['preRun'] || []);
Module['preRun'].push(function () {
  var start = Module['startModRuntime'];
  if (!start) return;
  addRunDependency('mods');
  var functions = {};
  // Release builds shorten the names in asm. Test builds don't allow calling the other one this early.
  var list = Module['asm']['ModHostFunctions'] || Module['_ModHostFunctions'];
  for (var at = list(); HEAPU32[at >> 2]; at += 8)
    functions[UTF8ToString(HEAPU32[at >> 2])] = wasmTable.get(HEAPU32[at + 4 >> 2]);
  start({
    memory: wasmMemory,
    table: wasmTable,
    functions: functions,
  }).then(function (mods) {
    Module['mods'] = mods;
  }, function (error) {
    console.error('Mods could not start:', error);
  }).then(function () {
    removeRunDependency('mods');
  });
});
