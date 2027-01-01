// What the player sees when a mod breaks, and the debugger for people who make mods.
const box = 'position:fixed;z-index:10;background:#1e2a1e;color:#f2f2ea;font:14px/1.4 sans-serif;border-radius:4px;box-sizing:border-box;';
const yellow = 'font:14px/1.4 sans-serif;padding:4px 10px;border:0;border-radius:4px;background:#ffd95e;color:#222;cursor:pointer;text-decoration:none';

function make(tag, style, text, parent) {
  const made = document.createElement(tag); made.style.cssText = style; made.textContent = text; parent?.append(made);
  return made;
}

let notices;
export function notice(text) {
  notices ??= make('div', 'position:fixed;z-index:11;top:12px;left:50%;transform:translateX(-50%);width:min(34rem,92vw);display:grid;gap:8px', '', document.body);
  const note = make('div', box + 'position:static;padding:10px;display:flex;gap:10px;align-items:center', '', notices); note.setAttribute('role', 'alert');
  make('span', 'flex:1;overflow-wrap:anywhere', text, note);
  make('a', yellow, 'Mods', note).href = new URL('.', import.meta.url);
  make('button', yellow, 'Close', note).onclick = () => note.remove();
}

// A start that was still going after this long probably got stuck. Leaving sooner is just leaving.
const key = 'mods-starting', long = 30000;
export const stuckLastTime = () => { const was = localStorage.getItem(key) === 'stuck'; localStorage.removeItem(key); return was; };
export function watchStart() {
  const timer = setTimeout(() => localStorage.setItem(key, 'stuck'), long);
  const failed = () => localStorage.setItem(key, 'stuck');
  addEventListener('unhandledrejection', e => { if (!done && e.reason instanceof WebAssembly.RuntimeError) failed(); });
  addEventListener('error', e => { if (!done && e.error instanceof WebAssembly.RuntimeError) failed(); });
  let done = false;
  return Mods => { if (!done && Mods.HasStarted()) { done = true; clearTimeout(timer); localStorage.removeItem(key); } };
}

export function showDebugger(Mods) {
  if (!localStorage.getItem('mods-debugger')) return;
  const open = make('button', yellow + ';position:fixed;z-index:10;left:12px;bottom:12px', 'Mod debugger', document.body);
  const panel = make('div', box + 'left:12px;bottom:52px;width:min(40rem,94vw);max-height:60vh;overflow:auto;padding:10px', '', document.body);
  panel.hidden = true;
  // The game would take the keys and clicks otherwise.
  for (const type of ['keydown', 'keyup', 'wheel', 'mousedown', 'touchstart']) panel.addEventListener(type, e => e.stopPropagation());

  let before, timer;
  const opened = new Set();
  function update() {
    const report = JSON.parse(Mods.Report()), now = performance.now();
    const old = new Map(before?.hooks.map(hook => [hook.id, hook])), seconds = before ? (now - before.now) / 1000 : 1;
    const groups = new Map(report.mods.map(name => [name, []]));
    for (const hook of report.hooks) {
      const was = old.get(hook.id) ?? hook;
      hook.callsNow = (hook.calls - was.calls) / seconds; hook.msNow = (hook.ms - was.ms) / seconds;
      if (!groups.has(hook.mods)) groups.set(hook.mods, []);
      groups.get(hook.mods).push(hook);
    }
    before = { hooks: report.hooks, now };
    const scroll = panel.scrollTop; panel.replaceChildren();
    for (const [name, hooks] of groups) {
      const sum = of => hooks.reduce((all, hook) => all + hook[of], 0);
      const part = make('details', 'margin-bottom:6px', '', panel); part.open = opened.has(name);
      part.ontoggle = () => part.open ? opened.add(name) : opened.delete(name);
      make('summary', 'cursor:pointer', `${name}: ${hooks.length} hooks, ${sum('callsNow').toFixed(0)} calls and ${sum('msNow').toFixed(1)} ms per second, ${sum('errors')} errors`, part);
      const table = make('table', 'width:100%;border-collapse:collapse;font-size:13px', '', part);
      const row = (cells, tag) => { const made = make('tr', '', '', table); cells.forEach((cell, i) => make(tag, `text-align:${i ? 'right' : 'left'};padding:2px 6px;overflow-wrap:anywhere`, cell, made)); };
      row(['Hook', 'Calls/s', 'ms/s', 'Calls', 'Errors'], 'th');
      for (const hook of hooks.sort((a, b) => b.msNow - a.msNow || b.calls - a.calls)) row([hook.name, hook.callsNow.toFixed(0), hook.msNow.toFixed(2), hook.calls, hook.errors], 'td');
    }
    make('p', 'margin:10px 0 4px;font-weight:bold', report.problems.length ? 'Last problems' : 'No problems so far.', panel);
    for (const problem of report.problems.reverse()) make('pre', 'white-space:pre-wrap;overflow-wrap:anywhere;font-size:12px;margin:0 0 8px', problem, panel);
    panel.scrollTop = scroll;
  }
  open.onclick = () => {
    panel.hidden = !panel.hidden; Mods.Measure(!panel.hidden); clearInterval(timer); before = undefined;
    if (!panel.hidden) { update(); timer = setInterval(update, 1000); }
  };
}
