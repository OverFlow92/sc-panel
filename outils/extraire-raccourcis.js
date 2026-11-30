// Extrait les raccourcis par défaut de Star Citizen depuis Data.p4k et les écrit dans raccourcis-jeu.json.
// À relancer après une mise à jour du jeu (Extraire-raccourcis.bat). Lecture seule : le jeu n'est pas modifié.
//   node outils/extraire-raccourcis.js                  tous les canaux installés (LIVE, PTU...)
//   node outils/extraire-raccourcis.js "D:\...\StarCitizen\PTU"   un seul canal
// LIVE -> raccourcis-jeu.json ; autre canal -> raccourcis-jeu-PTU.json (etc.).
// Nécessite Node 22.15 ou plus récent (décompression zstd intégrée).
'use strict';
const fs = require('fs');
const path = require('path');
const zlib = require('zlib');

if (typeof zlib.zstdDecompressSync !== 'function') {
  console.error('Node ' + process.version + ' ne sait pas décompresser le zstd : installe Node 22.15 ou plus récent.');
  process.exit(1);
}

// --- Dossier du jeu ----------------------------------------------------------
const CHANNELS = ['LIVE', 'PTU', 'EPTU', 'HOTFIX', 'TECH-PREVIEW'];
function findGames() {
  const tails = ['Program Files\\Roberts Space Industries\\StarCitizen', 'Roberts Space Industries\\StarCitizen', 'StarCitizen'];
  const found = [];
  for (let c = 67; c <= 90; c++) for (const t of tails) for (const ch of CHANNELS) {
    const dir = String.fromCharCode(c) + ':\\' + t + '\\' + ch;
    if (fs.existsSync(path.join(dir, 'Data.p4k'))) found.push(dir);
  }
  return found;
}
// Sans argument : un passage par canal installé, chacun dans son propre processus.
if (!process.argv[2]) {
  const games = findGames();
  if (!games.length) { console.error('Data.p4k introuvable. Indique le dossier du jeu en argument (ex. ...\\StarCitizen\\LIVE).'); process.exit(1); }
  let failed = 0;
  for (const dir of games) {
    try { require('child_process').execFileSync(process.execPath, [__filename, dir], { stdio: 'inherit' }); }
    catch (e) { failed++; }
  }
  process.exit(failed ? 1 : 0);
}
const game = process.argv[2];
if (!game || !fs.existsSync(path.join(game, 'Data.p4k'))) {
  console.error('Data.p4k introuvable. Indique le dossier LIVE du jeu en argument.');
  process.exit(1);
}

// --- Archive p4k (ZIP64, entrées zstd) -------------------------------------
const fd = fs.openSync(path.join(game, 'Data.p4k'), 'r');
const size = fs.fstatSync(fd).size;
function read(pos, len) {
  const b = Buffer.alloc(len);
  for (let done = 0; done < len;) done += fs.readSync(fd, b, done, Math.min(1 << 26, len - done), pos + done);
  return b;
}
const tail = read(size - 65536, 65536);
let loc = -1;
for (let i = tail.length - 20; i >= 0; i--) if (tail.readUInt32LE(i) === 0x07064b50) { loc = i; break; }
if (loc < 0) throw new Error('Data.p4k : fin d\'archive ZIP64 introuvable');
const eocd = read(Number(tail.readBigUInt64LE(loc + 8)), 56);
const count = Number(eocd.readBigUInt64LE(32));
const cd = read(Number(eocd.readBigUInt64LE(48)), Number(eocd.readBigUInt64LE(40)));

const wanted = new Map([
  ['data\\libs\\config\\defaultprofile.xml', 'profile'],
  ['data\\localization\\french_(france)\\global.ini', 'fr'],
  ['data\\localization\\english\\global.ini', 'en'],
]);
const entries = {};
for (let n = 0, p = 0; n < count; n++) {
  const method = cd.readUInt16LE(p + 10);
  let csize = cd.readUInt32LE(p + 20), usize = cd.readUInt32LE(p + 24);
  const nlen = cd.readUInt16LE(p + 28), xlen = cd.readUInt16LE(p + 30), clen = cd.readUInt16LE(p + 32);
  let off = cd.readUInt32LE(p + 42);
  const key = wanted.get(cd.toString('utf8', p + 46, p + 46 + nlen).toLowerCase());
  if (key) {
    for (let x = p + 46 + nlen, end = x + xlen; x + 4 <= end;) {
      const id = cd.readUInt16LE(x), len = cd.readUInt16LE(x + 2);
      if (id === 0x0001) {
        let q = x + 4;
        if (usize === 0xffffffff) { usize = Number(cd.readBigUInt64LE(q)); q += 8; }
        if (csize === 0xffffffff) { csize = Number(cd.readBigUInt64LE(q)); q += 8; }
        if (off === 0xffffffff) off = Number(cd.readBigUInt64LE(q));
      }
      x += 4 + len;
    }
    entries[key] = { method, csize, off };
  }
  p += 46 + nlen + xlen + clen;
}
function extract(key) {
  const e = entries[key];
  if (!e) return null;
  const h = read(e.off, 30);
  const data = read(e.off + 30 + h.readUInt16LE(26) + h.readUInt16LE(28), e.csize);
  if (e.method === 100) return zlib.zstdDecompressSync(data);
  if (e.method === 8) return zlib.inflateRawSync(data);
  return data;
}

// --- CryXmlB (XML binaire du moteur) ----------------------------------------
function parseCryXml(buf) {
  if (buf.toString('latin1', 0, 7) !== 'CryXmlB') throw new Error('format inattendu pour defaultProfile.xml');
  const u = o => buf.readUInt32LE(o);
  const nodePos = u(12), nodeCount = u(16), attrPos = u(20), childPos = u(28), strPos = u(36);
  const str = o => { const s = strPos + o; return buf.toString('utf8', s, buf.indexOf(0, s)); };
  const nodes = [];
  for (let i = 0; i < nodeCount; i++) {
    const o = nodePos + i * 28;
    const attrs = {};
    const ac = buf.readUInt16LE(o + 8), first = u(o + 16);
    for (let a = 0; a < ac; a++) attrs[str(u(attrPos + (first + a) * 8))] = str(u(attrPos + (first + a) * 8 + 4));
    nodes.push({ tag: str(u(o)), attrs, childCount: buf.readUInt16LE(o + 10), firstChild: u(o + 20), children: [] });
  }
  for (const n of nodes) for (let c = 0; c < n.childCount; c++) n.children.push(nodes[u(childPos + (n.firstChild + c) * 4)]);
  return nodes[0];
}

// --- Noms de touches : Star Citizen -> panneau ------------------------------
const MODS = ['lalt', 'ralt', 'lctrl', 'rctrl', 'lshift', 'rshift'];
const ALIAS = { np_add: 'npplus', np_subtract: 'npminus', np_multiply: 'npmultiply', np_divide: 'npdivide', np_period: 'npperiod', np_enter: 'npenter', print: 'printscreen', pgdown: 'pgdn', escape: 'esc', capslock: 'capslock' };
function toPanel(input) {
  if (!input) return null;
  const s = input.trim().toLowerCase().replace(/^(kb|mo)\d+_/, '');
  if (!s) return null;
  const parts = s.split('+').map(x => ALIAS[x] || x.replace(/^np_(\d)$/, 'np$1'));
  return [...parts.filter(x => MODS.includes(x)).sort(), ...parts.filter(x => !MODS.includes(x))].join('+');
}

// --- Construction ------------------------------------------------------------
const profile = parseCryXml(extract('profile'));
function readIni(key) {
  const out = {};
  const ini = extract(key);
  if (ini) for (const line of ini.toString('utf8').replace(/^\uFEFF/, '').split(/\r?\n/)) {
    const i = line.indexOf('=');
    if (i > 0) out[line.slice(0, i).replace(/,P$/, '')] = line.slice(i + 1);
  }
  return out;
}
const fr = readIni('fr');
const en = readIni('en');
// Libell\u00E9 fran\u00E7ais ; \u00E0 d\u00E9faut l'anglais, que le menu du jeu affiche alors.
const label = k => (k && k.startsWith('@') ? fr[k.slice(1)] || en[k.slice(1)] || '' : '');
const isEnglish = k => !!(k && k.startsWith('@') && !fr[k.slice(1)] && en[k.slice(1)]);

const activationModes = {};
const actions = {};
for (const node of profile.children) {
  if (node.tag === 'ActivationModes') for (const m of node.children) activationModes[m.attrs.name] = m.attrs;
  if (node.tag !== 'actionmap') continue;
  const map = node.attrs.name;
  for (const a of node.children) {
    if (a.tag !== 'action') continue;
    const keys = [];
    for (const dev of ['keyboard', 'mouse']) {
      const k = toPanel(a.attrs[dev]);
      if (k) keys.push(k);
      for (const c of a.children) if (c.tag === dev) {
        const k2 = toPanel(c.attrs.input);
        if (k2) keys.push(k2);
        for (const d of c.children) { const k3 = toPanel(d.attrs.input); if (k3) keys.push(k3); }
      }
    }
    actions[map + '/' + a.attrs.name] = {
      keys: [...new Set(keys)],
      mode: a.attrs.activationMode || '',
      label: label(a.attrs.UILabel) || label(a.attrs.UIDescription) || '',
      group: label(node.attrs.UILabel) || '',
    };
    // Sans UILabel, l'action n'apparaît pas dans le menu des touches du jeu, mais elle fonctionne.
    if (!a.attrs.UILabel) actions[map + '/' + a.attrs.name].hidden = true;
    else if (isEnglish(a.attrs.UILabel)) actions[map + '/' + a.attrs.name].en = true;
  }
}

let build = '';
try { build = JSON.parse(fs.readFileSync(path.join(game, 'build_manifest.id'), 'utf8')).Data.Branch; } catch (e) {}
const out = { source: 'Data.p4k', jeu: build, extrait: new Date().toISOString().slice(0, 10), activationModes, actions };
const channel = path.basename(path.resolve(game)).toUpperCase();
out.canal = channel;
const generic = path.join(__dirname, '..', 'raccourcis-jeu.json');
const dest = channel === 'LIVE' ? generic : path.join(__dirname, '..', 'raccourcis-jeu-' + channel + '.json');
fs.writeFileSync(dest, JSON.stringify(out, null, 1));
// Sans LIVE installé, le fichier générique sert de secours au panneau.
if (dest !== generic && !fs.existsSync(generic)) fs.writeFileSync(generic, JSON.stringify(out, null, 1));
const bound = Object.values(actions).filter(a => a.keys.length).length;
console.log('[' + channel + '] Raccourcis du jeu ' + (build || '?') + ' : ' + Object.keys(actions).length + ' actions, dont ' + bound + ' avec une touche clavier ou souris.');
console.log('Écrit dans ' + dest);
