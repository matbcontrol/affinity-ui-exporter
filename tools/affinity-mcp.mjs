#!/usr/bin/env node
// Minimal MCP client for Affinity's local MCP server (SSE transport).
// Prototype of the "Pull from Affinity" transport; later ported to C# for the Unity editor.
//
// Usage:
//   node tools/affinity-mcp.mjs list                       # list tools with input schemas
//   node tools/affinity-mcp.mjs call <tool> '<json-args>'  # call any tool
//   node tools/affinity-mcp.mjs run <script.js> [out.json] [--set key=value ...]
//                                                          # run a JS file via execute_script
//   node tools/affinity-mcp.mjs save <script.js> <title> [description]
//                                                          # add a JS file to Affinity's Scripts library
//
// --set passes options to the script as the global SCRIPT_OPTIONS (values are parsed as JSON when they can be:
// numbers, true/false, ["a","b"]; otherwise strings). Scripts run this way are not interactive, so the option
// "dialog" defaults to false. Example:
//   node tools/affinity-mcp.mjs run affinity/exporter/export-to-unity.js --set documentTitle=Menu --set bakeScale=2
//
// Env: AFFINITY_MCP_URL (default http://localhost:6767/sse), AFFINITY_MCP_TIMEOUT_MS (default 120000)

import { readFileSync, writeFileSync } from 'node:fs';

const BASE_URL = process.env.AFFINITY_MCP_URL ?? 'http://localhost:6767/sse';
const TIMEOUT_MS = Number(process.env.AFFINITY_MCP_TIMEOUT_MS ?? 120000);

class SseMcpClient {
  constructor(url) {
    this.url = url;
    this.nextId = 1;
    this.pending = new Map();
    this.endpoint = null;
    this.abort = new AbortController();
  }

  async connect() {
    const res = await fetch(this.url, {
      headers: { Accept: 'text/event-stream' },
      signal: this.abort.signal,
    });
    if (!res.ok) throw new Error(`SSE connect failed: HTTP ${res.status}`);

    const endpointReady = new Promise((resolve, reject) => {
      this.onEndpoint = resolve;
      setTimeout(() => reject(new Error('No endpoint event from server')), 10000);
    });

    this.pump(res.body).catch((err) => {
      if (err.name !== 'AbortError') {
        for (const { reject } of this.pending.values()) reject(err);
      }
    });

    this.endpoint = new URL(await endpointReady, this.url).toString();

    // Affinity 3.3 accepts only the version it lists in error.data.supported (2025-11-25 at the time of writing).
    const versions = ['2025-11-25', '2025-06-18', '2025-03-26', '2024-11-05'];
    let lastError;
    for (let i = 0; i < versions.length; i++) {
      const protocolVersion = versions[i];
      try {
        this.serverInfo = await this.request('initialize', {
          protocolVersion,
          capabilities: {},
          clientInfo: { name: 'affinity-unity-exporter', version: '1.2.0' },
        });
        lastError = null;
        break;
      } catch (err) {
        lastError = err;
        if (!/protocol version/i.test(err.message)) throw err;
        const supported = err.data?.supported?.filter((v) => !versions.includes(v)) ?? [];
        versions.splice(i + 1, 0, ...supported);
      }
    }
    if (lastError) throw lastError;
    await this.post({ jsonrpc: '2.0', method: 'notifications/initialized' });
  }

  async pump(body) {
    const decoder = new TextDecoder();
    let buffer = '';
    for await (const chunk of body) {
      buffer += decoder.decode(chunk, { stream: true });
      let sep;
      while ((sep = buffer.search(/\r?\n\r?\n/)) !== -1) {
        const raw = buffer.slice(0, sep);
        buffer = buffer.slice(sep).replace(/^\r?\n\r?\n/, '');
        this.handleEvent(raw);
      }
    }
  }

  handleEvent(raw) {
    let event = 'message';
    const data = [];
    for (const line of raw.split(/\r?\n/)) {
      if (line.startsWith('event:')) event = line.slice(6).trim();
      else if (line.startsWith('data:')) data.push(line.slice(5).replace(/^ /, ''));
    }
    const payload = data.join('\n');
    if (event === 'endpoint') {
      this.onEndpoint?.(payload);
      return;
    }
    if (event !== 'message' || !payload) return;
    let msg;
    try {
      msg = JSON.parse(payload);
    } catch {
      return;
    }
    if (msg.id !== undefined && this.pending.has(msg.id)) {
      const { resolve, reject, timer } = this.pending.get(msg.id);
      clearTimeout(timer);
      this.pending.delete(msg.id);
      if (msg.error) {
        const err = new Error(`${msg.error.code}: ${msg.error.message}`);
        err.data = msg.error.data;
        reject(err);
      }
      else resolve(msg.result);
    }
  }

  async post(message) {
    const res = await fetch(this.endpoint, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(message),
    });
    if (!res.ok && res.status !== 202) {
      throw new Error(`POST ${message.method} failed: HTTP ${res.status} ${await res.text()}`);
    }
  }

  request(method, params) {
    const id = this.nextId++;
    const result = new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`Timeout waiting for ${method}`));
      }, TIMEOUT_MS);
      this.pending.set(id, { resolve, reject, timer });
    });
    return this.post({ jsonrpc: '2.0', id, method, params }).then(() => result);
  }

  close() {
    this.abort.abort();
  }
}

function printResult(result, outFile) {
  const texts = (result?.content ?? []).filter((c) => c.type === 'text').map((c) => c.text);
  const output = texts.length ? texts.join('\n') : JSON.stringify(result, null, 2);
  if (outFile) {
    writeFileSync(outFile, output);
    console.log(`Wrote ${output.length} chars to ${outFile}${result?.isError ? ' (tool reported an error)' : ''}`);
  } else {
    console.log(output);
  }
  if (result?.isError) process.exitCode = 2;
}

async function main() {
  const args = process.argv.slice(2);
  const options = { dialog: false };
  for (let i = args.indexOf('--set'); i >= 0; i = args.indexOf('--set')) {
    const [key, ...rest] = (args[i + 1] ?? '').split('=');
    const raw = rest.join('=');
    let value = raw;
    try { value = JSON.parse(raw); } catch { /* plain string */ }
    if (key) options[key] = value;
    args.splice(i, 2);
  }
  const [cmd, a1, a2] = args;
  const client = new SseMcpClient(BASE_URL);
  try {
    await client.connect();
    if (cmd === 'list') {
      const { tools } = await client.request('tools/list', {});
      for (const t of tools) {
        console.log(`\n## ${t.name}\n${t.description ?? ''}\n${JSON.stringify(t.inputSchema, null, 2)}`);
      }
    } else if (cmd === 'call') {
      printResult(await client.request('tools/call', { name: a1, arguments: JSON.parse(a2 ?? '{}') }));
    } else if (cmd === 'run') {
      const { tools } = await client.request('tools/list', {});
      const tool = tools.find((t) => t.name === 'execute_script');
      if (!tool) throw new Error(`No execute_script tool. Tools: ${tools.map((t) => t.name).join(', ')}`);
      const props = tool.inputSchema?.properties ?? {};
      const argName =
        (tool.inputSchema?.required ?? []).find((k) => props[k]?.type === 'string') ??
        Object.keys(props).find((k) => props[k]?.type === 'string');
      if (!argName) throw new Error(`Cannot find script argument in ${JSON.stringify(tool.inputSchema)}`);
      const script = `globalThis.SCRIPT_OPTIONS = ${JSON.stringify(options)};\n` + readFileSync(a1, 'utf8');
      // The server refuses execute_script until the 'preamble' topic was read in this MCP session.
      await client.request('tools/call', { name: 'read_sdk_documentation_topic', arguments: { filename: 'preamble' } });
      printResult(await client.request('tools/call', { name: tool.name, arguments: { [argName]: script } }), a2);
    } else if (cmd === 'save') {
      // save <script.js> <title> [description]
      const description = args[3] ?? '';
      printResult(await client.request('tools/call', { name: 'save_script_to_library', arguments: { title: a2, description, code: readFileSync(a1, 'utf8') } }));
    } else if (cmd === 'docs') {
      // docs <outDir> <topic> [topic...]  — fetch several SDK documentation topics in one session
      const [outDir, ...topics] = process.argv.slice(3);
      await client.request('tools/call', { name: 'read_sdk_documentation_topic', arguments: { filename: 'preamble' } });
      for (const topic of topics) {
        const res = await client.request('tools/call', { name: 'read_sdk_documentation_topic', arguments: { filename: topic } });
        const text = (res?.content ?? []).filter((c) => c.type === 'text').map((c) => c.text).join('\n');
        const file = `${outDir}/${topic.replace(/[\\/]/g, '__')}`;
        writeFileSync(file, text);
        console.log(`${topic}: ${text.length} chars${res?.isError ? ' (error)' : ''}`);
      }
    } else {
      console.error('Usage: list | call <tool> <json> | run <script.js> [out.json] [--set key=value ...] | save <script.js> <title> [description] | docs <outDir> <topic...>');
      process.exitCode = 1;
    }
  } finally {
    client.close();
  }
}

main().catch((err) => {
  console.error(err.message);
  process.exit(1);
});
