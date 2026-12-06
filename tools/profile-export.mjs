#!/usr/bin/env node
// Where does an export spend its time? Writes a copy of the exporter that times its functions and the calls into Affinity that draw
// or change the document, and prints what such a copy found.
//
// Usage:
//   node tools/profile-export.mjs build <out.js>          # the timed copy of affinity/exporter/export-to-unity.js
//   node tools/affinity-mcp.mjs run <out.js> <result.json> --set documentTitle=... --set writeIds=false --set exportName=...
//   node tools/profile-export.mjs show <result.json>      # functions by time, then every export and command
//
// "total" is the time from entering a function to leaving it, "self" without the timed functions it called. Affinity draws the
// open document again after a command that changes it, in the background, and the next call waits for that: such waits show up
// in the call after the change. The same export can take a fifth longer or shorter from run to run.
import { readFileSync, writeFileSync } from 'node:fs';

const [mode, file] = process.argv.slice(2);

if (mode === 'build' && file) {
  let s = readFileSync(new URL('../affinity/exporter/export-to-unity.js', import.meta.url), 'utf8');
  const names = [...s.matchAll(/^function (\w+)\(/gm)].map((m) => m[1]);
  // arrow functions at the top become let, so they can be wrapped too
  const arrows = [];
  s = s.replace(/^const (\w+) = (\(|async \(|\w+ =>)/gm, (all, name, rest) => { arrows.push(name); return `let ${name} = ${rest}`; });
  // small ones called millions of times would mostly measure the timing itself
  const skip = new Set(['main', 'warn', 'hex', 'enumName', 'summary', 'askSettings', 'colourAt', 'segmentEnd', 'blended', 'pixelAt', 'drawOver']);
  const wrap = [...names, ...arrows].filter((n) => !skip.has(n));
  const block = `
// <profile> added by tools/profile-export.mjs
const PROFILE = new Map(), STACK = [], DEPTH = {}, CALLS = [];
function timed(name, fn) {
  return function (...a) {
    const t = Date.now(), frame = { child: 0, name };
    STACK.push(frame);
    const depth = (DEPTH[name] = (DEPTH[name] || 0) + 1);
    try { return fn.apply(this, a); } finally {
      STACK.pop(); DEPTH[name]--;
      const d = Date.now() - t, parent = STACK[STACK.length - 1];
      if (parent) parent.child += d;
      const r = PROFILE.get(name) || { n: 0, total: 0, self: 0 };
      r.n++; if (depth === 1) r.total += d; r.self += d - frame.child;
      PROFILE.set(name, r);
    }
  };
}
{
  const proto = Object.getPrototypeOf(Document.all[0]);
  for (const m of ['export', 'executeCommand', 'undo', 'clearPreviews']) {
    const t = timed('sdk.doc.' + m, proto[m]);
    proto[m] = function (...a) {
      const start = Date.now();
      try { return t.apply(this, a); } finally {
        const call = { call: m, ms: Date.now() - start, in: STACK.slice(-5).map((f) => f.name).join('>') };
        if (m === 'export') Object.assign(call, { file: String(a[0]).split('/').pop(), size: a[3] ? a[3].width + 'x' + a[3].height : 'screen' });
        if (m === 'executeCommand') call.preview = !!a[1];
        CALLS.push(call);
      }
    };
  }
  const create = NodeRenderingEngine.create;
  NodeRenderingEngine.create = timed('sdk.render', function (...a) {
    const engine = create.apply(NodeRenderingEngine, a);
    engine.createCompatibleBuffer = timed('sdk.render.pixels', engine.createCompatibleBuffer);
    return engine;
  });
}
${wrap.map((n) => `${n} = timed(${JSON.stringify(n)}, ${n});`).join('\n')}
// </profile>
`;
  const at = s.indexOf('\nlet result;');
  const log = 'console.log(JSON.stringify(result));';
  if (at < 0 || s.split(log).length !== 2) throw new Error('the end of the exporter changed; update tools/profile-export.mjs');
  s = s.slice(0, at) + block + s.slice(at);
  s = s.replace(log, `if (result) Object.assign(result, { profile: [...PROFILE].map(([name, r]) => ({ name, ...r })), calls: CALLS });\n${log}`);
  writeFileSync(file, s);
  console.log(`${file}: ${wrap.length} functions timed`);
} else if (mode === 'show' && file) {
  const r = JSON.parse(readFileSync(file, 'utf8'));
  console.log(`${r.seconds} s\n\n  total    self   calls`);
  for (const p of r.profile.filter((p) => p.total >= 50).sort((a, b) => b.total - a.total)) {
    console.log(String(p.total).padStart(7), String(p.self).padStart(7), String(p.n).padStart(7), ' ' + p.name);
  }
  console.log('\n     ms  call');
  for (const c of r.calls.filter((c) => c.ms >= 50)) {
    console.log(String(c.ms).padStart(7), ' ' + c.call.padEnd(15), (c.file || (c.preview ? 'preview' : '')).padEnd(40), (c.size || '').padEnd(10), c.in);
  }
} else {
  console.error('Usage: node tools/profile-export.mjs build <out.js> | show <result.json>');
  process.exit(1);
}
