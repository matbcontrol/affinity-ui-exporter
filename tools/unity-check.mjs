// Checks the Unity package in an empty project: installs it, imports the sample like a new user, runs the EditMode tests.
//
// Usage: node tools/unity-check.mjs <Unity version or path to the editor> [more versions] [--package <source>] [--keep]
//   node tools/unity-check.mjs 6000.0.64f1 6000.3.23f1
//   node tools/unity-check.mjs 6000.3.23f1 --package "https://github.com/matbcontrol/affinity-ui-exporter.git?path=/unity/com.matbcontrol.affinity-ui-exporter"
//
// --package: what to install, anything the Package Manager accepts in a manifest (default: this working copy).
// --keep: do not delete the project (it is created in the temporary folder of the system, about 300 MB).
// The editor needs a licence on this machine. Other instances of Unity can stay open.
import { spawnSync } from 'node:child_process';
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, writeFileSync } from 'node:fs';
import { homedir, tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('..', import.meta.url));
const name = 'com.matbcontrol.affinity-ui-exporter';
const args = process.argv.slice(2);
const keep = args.includes('--keep');
const at = args.indexOf('--package');
const source = at >= 0 ? args[at + 1] : 'file:' + join(root, 'unity', name).replace(/\\/g, '/');
const editors = args.filter((a, i) => !a.startsWith('--') && (at < 0 || i !== at + 1));
if (!editors.length || !source) {
  console.error('Usage: node tools/unity-check.mjs <Unity version or path to the editor> [...] [--package <source>] [--keep]');
  process.exit(2);
}

const STEP_MINUTES = 15;

function editorPath(version) {
  if (existsSync(version)) return version;
  const path = {
    win32: `C:/Program Files/Unity/Hub/Editor/${version}/Editor/Unity.exe`,
    darwin: `/Applications/Unity/Hub/Editor/${version}/Unity.app/Contents/MacOS/Unity`,
  }[process.platform] ?? `${homedir()}/Unity/Hub/Editor/${version}/Editor/Unity`;
  if (!existsSync(path)) throw new Error(`Unity ${version} is not installed at ${path}`);
  return path;
}

function check(version) {
  const unity = editorPath(version);
  // the long path: Unity trips over the short names that Windows uses for the temporary folder of some users
  const project = mkdtempSync(join(realpathSync.native(tmpdir()), 'affinity-ui-check-'));
  let failed = false;
  const run = (title, ...options) => {
    const log = join(project, title.replace(/\W+/g, '-') + '.log');
    const started = Date.now();
    const { status, error } = spawnSync(unity, ['-batchmode', '-projectPath', project, ...options, '-logFile', log], { stdio: 'ignore', timeout: STEP_MINUTES * 60000 });
    const text = existsSync(log) ? readFileSync(log, 'utf8') : '';
    const lines = text.split(/\r?\n/);
    const notes = lines.filter((l) => l.startsWith('[check]') || /error CS\d+|Shader error|An error occurred while resolving packages/.test(l));
    console.log(`${status === 0 ? 'ok  ' : 'FAIL'} ${title} (${Math.round((Date.now() - started) / 1000)} s)`);
    for (const l of [...new Set(notes)].slice(0, 12)) console.log('     ' + l);
    if (status !== 0) {
      failed = true;
      if (error?.code === 'ETIMEDOUT') console.log(`     stopped after ${STEP_MINUTES} minutes`);
      if (!notes.length) console.log(lines.slice(-25).join('\n'));
    }
    return status === 0;
  };
  try {
    console.log(`\nUnity ${version}, ${source}`);
    for (const d of ['Assets/Editor', 'Packages', 'ProjectSettings']) mkdirSync(join(project, d), { recursive: true });
    writeFileSync(join(project, 'Packages/manifest.json'), JSON.stringify({ dependencies: { [name]: source, 'com.unity.test-framework': '1.4.5' }, testables: [name] }, null, 2));
    // without settings Unity takes the project for an old one and adds a dozen packages
    writeFileSync(join(project, 'ProjectSettings/ProjectSettings.asset'),
      ['%YAML 1.1', '%TAG !u! tag:unity3d.com,2011:', '--- !u!129 &1', 'PlayerSettings:', '  productName: Check', ''].join('\n'));
    copyFileSync(join(root, 'unity/harness/PackageCheck.cs'), join(project, 'Assets/Editor/PackageCheck.cs'));
    const results = join(project, 'results.xml');
    if (run('install the package and import the sample', '-executeMethod', 'PackageCheck.ImportSample') &&
        run('import the resources of TextMesh Pro', '-executeMethod', 'PackageCheck.ImportTextMeshPro') &&
        run('check the prefabs of the sample', '-executeMethod', 'PackageCheck.CheckSample')) {
      run('EditMode tests', '-runTests', '-testPlatform', 'EditMode', '-testResults', results);
      const xml = existsSync(results) ? readFileSync(results, 'utf8') : '';
      const count = (what) => Number(xml.match(new RegExp(`<test-run [^>]*\\b${what}="(\\d+)"`))?.[1] ?? 0);
      console.log(`     ${count('passed')} of ${count('total')} passed`);
      for (const m of xml.matchAll(/<test-case [^>]*\bname="([^"]*)"[^>]*result="Failed"[\s\S]*?<message><!\[CDATA\[([\s\S]*?)\]\]>/g)) console.log(`     FAILED ${m[1]}: ${m[2].trim().slice(0, 400)}`);
      if (!count('total')) failed = true;
    }
  } finally {
    if (keep || failed) console.log('     project: ' + project);
    else rmSync(project, { recursive: true, force: true, maxRetries: 10, retryDelay: 500 });
  }
  return !failed;
}

const good = editors.map(check);
console.log(good.every(Boolean) ? '\nall good' : '\nthere were failures');
process.exitCode = good.every(Boolean) ? 0 : 1;
