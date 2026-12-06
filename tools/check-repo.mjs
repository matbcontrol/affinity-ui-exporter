// Checks what is easy to forget in this repository. Runs on GitHub for every push; needs nothing but Node 22.15+ and git.
//
// Usage: node tools/check-repo.mjs                 all checks
//        node tools/check-repo.mjs --tag v1.0.0    also: the tag is the version of the package, and the changelog has its date
//        node tools/check-repo.mjs --notes         prints the changelog of the current version (release notes)
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { zstdDecompressSync } from 'node:zlib';

process.chdir(fileURLToPath(new URL('..', import.meta.url)));
const PACKAGE = 'unity/com.matbcontrol.affinity-ui-exporter';
const read = (file) => readFileSync(file, 'utf8').replace(/\r\n/g, '\n');
const version = JSON.parse(read(`${PACKAGE}/package.json`)).version;
const escaped = version.replace(/\./g, '\\.');
const changelog = read(`${PACKAGE}/CHANGELOG.md`);
const section = changelog.match(new RegExp(`^## \\[${escaped}\\] - (.+)\\n([\\s\\S]*?)(?=^## \\[|$(?![\\s\\S]))`, 'm'));

if (process.argv.includes('--notes')) {
  if (!section) throw new Error(`no section for ${version} in the changelog`);
  console.log(section[2].trim().replace(/\n +(?=\S)/g, ' ')); // GitHub shows every line end of release notes
  process.exit(0);
}

// tracked and new files, without ignored and deleted ones
const files = execFileSync('git', ['ls-files', '-z', '--cached', '--others', '--exclude-standard'], { encoding: 'utf8' }).split('\0').filter((f) => f && existsSync(f));
const problems = [];
const problem = (text) => problems.push(text);

const checks = {
  'scripts have no syntax errors'() {
    for (const f of files.filter((f) => /\.m?js$/.test(f))) {
      const { status, stderr } = spawnSync(process.execPath, ['--check', f], { encoding: 'utf8' });
      if (status) problem(`${f}: ${stderr.split('\n').find((l) => /Error/.test(l))}`);
    }
  },
  'JSON files can be read'() {
    for (const f of files.filter((f) => /\.(json|asmdef|affui)$/.test(f))) {
      try { JSON.parse(read(f)); } catch (e) { problem(`${f}: ${e.message}`); }
    }
  },
  'every asset of the package has one .meta file with its own guid'() {
    const inPackage = files.filter((f) => f.startsWith(PACKAGE + '/') && !f.includes('~/'));
    const assets = new Set(inPackage.filter((f) => !f.endsWith('.meta')));
    for (const f of [...assets]) for (let d = dirname(f); d !== PACKAGE; d = dirname(d)) assets.add(d);
    const metas = new Set(inPackage.filter((f) => f.endsWith('.meta')));
    for (const f of assets) if (!metas.has(f + '.meta')) problem(`${f} has no .meta file: open the package in Unity once`);
    const guids = new Map();
    for (const f of metas) {
      if (!assets.has(f.slice(0, -5))) problem(`${f} belongs to nothing`);
      const guid = read(f).match(/^guid: ([0-9a-f]{32})$/m)?.[1];
      if (!guid) problem(`${f} has no guid`);
      else if (guids.has(guid)) problem(`${f} and ${guids.get(guid)} have the same guid`);
      guids.set(guid, f);
    }
  },
  'the version is the same everywhere'() {
    const exporter = read('affinity/exporter/export-to-unity.js');
    if (!exporter.startsWith(`// Unity UI Exporter for Affinity ${version} `)) problem('affinity/exporter/export-to-unity.js: other version in the first line');
    if (!exporter.includes(`generator: 'Unity UI Exporter for Affinity ${version}'`)) problem('affinity/exporter/export-to-unity.js: other version in "generator"');
    if (!section) problem(`CHANGELOG.md has no section for ${version}`);
    for (const f of ['README.md', 'README.ru.md'])
      for (const [url, tag] of read(f).matchAll(/\.git\?path=[^\s`#]+(?:#(\S+?))?(?=[\s`])/g)) if (tag !== 'v' + version) problem(`${f}: the git URL installs ${tag ?? 'the unreleased state'}, not v${version}: ${url}`);
    for (const f of files.filter((f) => f.endsWith('.affui'))) {
      const { generator } = JSON.parse(read(f));
      const exported = generator.match(/ (\d+\.\d+)\.\d+$/)?.[1]; // a new patch version needs no new export
      if (exported !== version.replace(/\.\d+$/, '')) problem(`${f} was exported by "${generator}": export the sample again`);
    }
  },
  'the sample is complete'() {
    for (const f of files.filter((f) => f.endsWith('.affui'))) {
      const { assetsFolder, mocks, root, preview } = JSON.parse(read(f));
      const used = new Set([preview, ...mocks.map((m) => m.image)].filter(Boolean));
      (function walk(list) { for (const e of list) { for (const k of ['image', 'without', 'background']) if (e[k]) used.add(e[k]); for (const state of Object.values(e.states ?? {})) used.add(state.image); walk(e.children ?? []); } })(root);
      const folder = `${dirname(f)}/${assetsFolder}/`;
      const present = new Set(files.filter((x) => x.startsWith(folder)).map((x) => x.slice(folder.length)));
      for (const x of used) if (!present.has(x)) problem(`${f}: ${x} is missing`);
      for (const x of present) if (!used.has(x) && x !== '_sprites.json') problem(`${folder}${x} is not used`); // the list of the sprites for the next export
    }
  },
  'links between files work'() {
    const anchorOf = (heading) => heading.trim().toLowerCase().replace(/[^\p{L}\p{N}\s_-]/gu, '').replace(/ /g, '-');
    const anchors = (file) => new Set([...read(file).matchAll(/^#+ (.+)$/gm)].map((m) => anchorOf(m[1])));
    for (const f of files.filter((f) => f.endsWith('.md'))) {
      for (const [, target] of read(f).replace(/```[\s\S]*?```/g, '').matchAll(/\]\(([^)\s]+)\)/g)) {
        if (/^[a-z]+:/.test(target)) continue;
        const [path, anchor] = target.split('#');
        const file = path ? join(dirname(f), path).replace(/\\/g, '/') : f;
        if (!existsSync(file)) problem(`${f}: ${target} does not exist`);
        else if (anchor && !anchors(file).has(decodeURIComponent(anchor))) problem(`${f}: no heading for ${target}`);
      }
    }
  },
  'both licences are the same'() {
    if (read('LICENSE').trim() !== read(`${PACKAGE}/LICENSE.md`).trim()) problem(`LICENSE and ${PACKAGE}/LICENSE.md differ`);
  },
  'nothing private'() {
    // documents and fonts of other people, and paths of one computer
    for (const f of files) if (/\.(af|afdesign|afphoto|afpub|psd|ai|ttf|otf|ulf)$/i.test(f)) problem(`${f} does not belong into the repository`);
    // names that must not appear, one per line; the list itself is ignored by git
    const words = existsSync('private/words.txt') ? read('private/words.txt').split('\n').map((w) => w.trim()).filter(Boolean) : [];
    for (const f of files.filter((f) => !/\.png$/.test(f))) {
      const text = read(f);
      const path = text.match(/[A-Z]:[\\/]+Users[\\/]+\w+|\/(?:Users|home)\/[a-z]\w+\//);
      if (path) problem(`${f} contains the path ${path[0]}`);
      for (const w of words) if (text.toLowerCase().includes(w.toLowerCase())) problem(`${f} contains "${w}"`);
    }
  },
};

// The script in an .afscript file: JSON in a block compressed with Zstandard, followed by a short table.
function scriptIn(file) {
  const start = file.indexOf(Buffer.from([0x28, 0xb5, 0x2f, 0xfd]));
  for (let end = file.length; start >= 0 && end > file.length - 1024; end--) {
    let text;
    try { text = zstdDecompressSync(file.subarray(start, end)).toString('utf8'); } catch { continue; }
    const code = text.match(/"code":("(?:[^"\\]|\\.)*")/)?.[1];
    return code && JSON.parse(code).replace(/\r\n/g, '\n').trim();
  }
  return null;
}

const at = process.argv.indexOf('--tag');
if (at >= 0) {
  checks['the tag fits the version'] = () => {
    if (process.argv[at + 1] !== 'v' + version) problem(`the tag is ${process.argv[at + 1]}, the version ${version}`);
    if (section && !/^\d{4}-\d{2}-\d{2}$/.test(section[1])) problem(`CHANGELOG.md: the date of ${version} is "${section[1]}"`);
  };
  checks['the file for Affinity contains the current script'] = () => {
    const file = 'affinity/exporter/export-to-unity.afscript';
    if (scriptIn(readFileSync(file)) !== read('affinity/exporter/export-to-unity.js').trim()) problem(`${file} is older than the .js file: export it from Affinity again (CONTRIBUTING.md)`);
  };
}

for (const [name, check] of Object.entries(checks)) {
  const before = problems.length;
  check();
  console.log((problems.length === before ? 'ok   ' : 'FAIL ') + name);
  for (const p of problems.slice(before)) console.log('     ' + p);
}
console.log(problems.length ? `\n${problems.length} problem(s)` : '\nall good');
process.exitCode = problems.length ? 1 : 0;
