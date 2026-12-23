// Hallow Authenticator - the encrypted store on the phone.
//   - A random 256-bit data key (DEK) encrypts the accounts with AES-256-GCM.
//   - The DEK is kept only wrapped: by a key from your Authenticator passcode (PBKDF2-SHA256, 600,000 rounds, random salt) and, if you
//     turn it on, by a key from your fingerprint / face through a passkey's PRF extension (WebAuthn). Nothing readable is ever stored.
//   - Storage is IndexedDB in the browser; the tests pass a Map instead.
//   - Encrypted backups use their own password (same PBKDF2 + AES-GCM), so the file can live anywhere - the PC can't read it.
import { bytesToB64, b64ToBytes, base32Decode } from './otp.js';
const subtle = globalThis.crypto.subtle;
const enc = new TextEncoder(), dec = new TextDecoder();
export const ITERATIONS = 600000;
export const BACKUP_FORMAT = 'hallow-authenticator-backup';
export function rand(n) { return globalThis.crypto.getRandomValues(new Uint8Array(n)); }

// ---- storage: IndexedDB (one object store of records) or anything with get / set / del
export function idbStorage(name = 'hallow-authenticator') {
  let dbp = null;
  const db = () => dbp || (dbp = new Promise((res, rej) => {
    const r = indexedDB.open(name, 1);
    r.onupgradeneeded = () => r.result.createObjectStore('kv');
    r.onsuccess = () => res(r.result); r.onerror = () => rej(r.error);
  }));
  const tx = async (mode, fn) => { const d = await db(); return new Promise((res, rej) => { const t = d.transaction('kv', mode); const st = t.objectStore('kv'); const q = fn(st); t.oncomplete = () => res(q && q.result); t.onerror = () => rej(t.error); t.onabort = () => rej(t.error); }); };
  return {
    get: k => tx('readonly', s => s.get(k)),
    set: (k, v) => tx('readwrite', s => s.put(v, k)),
    del: k => tx('readwrite', s => s.delete(k)),
  };
}
export function memoryStorage() {
  const m = new Map();
  return { get: async k => (m.has(k) ? structuredClone(m.get(k)) : undefined), set: async (k, v) => { m.set(k, structuredClone(v)); }, del: async k => { m.delete(k); }, raw: m };
}

// ---- crypto helpers
export async function passKey(passcode, salt, iterations = ITERATIONS) {
  const base = await subtle.importKey('raw', enc.encode(passcode), 'PBKDF2', false, ['deriveKey']);
  return subtle.deriveKey({ name: 'PBKDF2', salt, iterations, hash: 'SHA-256' }, base, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
}
export async function hkdfKey(ikm, info) {
  const base = await subtle.importKey('raw', ikm, 'HKDF', false, ['deriveKey']);
  return subtle.deriveKey({ name: 'HKDF', hash: 'SHA-256', salt: new Uint8Array(32), info: enc.encode(info) }, base, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
}
export async function seal(key, plain, aad) {
  const iv = rand(12);
  const p = { name: 'AES-GCM', iv }; if (aad) p.additionalData = enc.encode(aad);
  const ct = new Uint8Array(await subtle.encrypt(p, key, typeof plain === 'string' ? enc.encode(plain) : plain));
  return { iv: bytesToB64(iv), ct: bytesToB64(ct) };
}
// throws if the key is wrong or the data was changed (AES-GCM's tag)
export async function open(key, box, aad) {
  const p = { name: 'AES-GCM', iv: b64ToBytes(box.iv) }; if (aad) p.additionalData = enc.encode(aad);
  return new Uint8Array(await subtle.decrypt(p, key, b64ToBytes(box.ct)));
}
async function rawAes(bytes) { return subtle.importKey('raw', bytes, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']); }

export class WrongPasscode extends Error { constructor(m) { super(m || 'Wrong passcode'); this.name = 'WrongPasscode'; } }

// ---- the vault
export class Vault {
  constructor(storage, opts = {}) { this.st = storage; this.iterations = opts.iterations || ITERATIONS; this.dek = null; this.dekRaw = null; this.data = null; }
  async meta() { return (await this.st.get('meta')) || null; }
  async exists() { return !!(await this.meta()); }
  get unlocked() { return !!this.dek; }
  // first run: a new vault under this passcode
  async create(passcode, settings) {
    if (await this.exists()) throw new Error('There is already a vault on this phone');
    const salt = rand(16), raw = rand(32);
    const kek = await passKey(passcode, salt, this.iterations);
    const meta = { v: 1, kdf: 'PBKDF2-SHA256', iter: this.iterations, salt: bytesToB64(salt), wrap: await seal(kek, raw, 'HallowAuthDEK1'), prf: null, created: new Date().toISOString(), settings: Object.assign(defaultSettings(), settings || {}), fails: 0 };
    await this.st.set('meta', meta);
    this.dekRaw = raw; this.dek = await rawAes(raw);
    this.data = { v: 1, entries: [], mirror: null, updated: new Date().toISOString() };
    await this.save();
  }
  async unlock(passcode) {
    const m = await this.meta(); if (!m) throw new Error('No vault yet');
    const kek = await passKey(passcode, b64ToBytes(m.salt), m.iter);
    let raw; try { raw = await open(kek, m.wrap, 'HallowAuthDEK1'); } catch (x) { m.fails = (m.fails || 0) + 1; m.lastFail = Date.now(); await this.st.set('meta', m); throw new WrongPasscode(); }
    if (m.fails) { m.fails = 0; await this.st.set('meta', m); }
    await this._load(raw);
  }
  // unlocking with the 32 bytes a passkey's PRF gave (see prf.js in app.js)
  async unlockWithPrf(prfOutput) {
    const m = await this.meta(); if (!m || !m.prf) throw new Error('Fingerprint / face unlock isn\'t set up');
    const k = await hkdfKey(prfOutput, 'HallowAuthPRF1');
    let raw; try { raw = await open(k, m.prf.wrap, 'HallowAuthDEK1'); } catch (x) { throw new WrongPasscode('That passkey didn\'t unlock it - use your passcode'); }
    await this._load(raw);
  }
  async _load(raw) {
    const dek = await rawAes(raw);
    const box = await this.st.get('vault');
    const data = box ? JSON.parse(dec.decode(await open(dek, box, 'HallowAuthVault1'))) : { v: 1, entries: [], mirror: null };
    this.dekRaw = raw; this.dek = dek; this.data = data;
    if (!Array.isArray(data.entries)) data.entries = [];
  }
  lock() { if (this.dekRaw) this.dekRaw.fill(0); this.dekRaw = null; this.dek = null; this.data = null; }
  async save() {
    if (!this.dek) throw new Error('Locked');
    this.data.updated = new Date().toISOString();
    await this.st.set('vault', await seal(this.dek, JSON.stringify(this.data), 'HallowAuthVault1'));
  }
  async changePasscode(oldPass, newPass) {
    const m = await this.meta();
    const raw = await open(await passKey(oldPass, b64ToBytes(m.salt), m.iter), m.wrap, 'HallowAuthDEK1').catch(() => { throw new WrongPasscode(); });
    const salt = rand(16); m.salt = bytesToB64(salt); m.iter = this.iterations;
    m.wrap = await seal(await passKey(newPass, salt, m.iter), raw, 'HallowAuthDEK1');
    await this.st.set('meta', m);
  }
  async setPrf(credId, prfSalt, prfOutput) {
    if (!this.dekRaw) throw new Error('Locked');
    const m = await this.meta();
    m.prf = { credId: bytesToB64(credId), salt: bytesToB64(prfSalt), wrap: await seal(await hkdfKey(prfOutput, 'HallowAuthPRF1'), this.dekRaw, 'HallowAuthDEK1') };
    await this.st.set('meta', m);
  }
  // 1.1: is this the passcode? (asked again before showing every secret at once - the plain export and the transfer QR codes)
  async checkPasscode(passcode) { const m = await this.meta(); try { await open(await passKey(passcode, b64ToBytes(m.salt), m.iter), m.wrap, 'HallowAuthDEK1'); return true; } catch (x) { return false; } }
  // 1.1: an automatic backup locked by the passcode: the passcode's wrap of the data key (as stored on the phone) and the accounts sealed
  // again with the data key. It opens only with the passcode the phone had when it was made.
  async passcodeBackup() {
    if (!this.dek) throw new Error('Locked');
    const m = await this.meta(), box = await seal(this.dek, JSON.stringify(backupBody(this.data.entries, this.data.groups)), VAULT_BACKUP_FORMAT);
    return JSON.stringify({ format: VAULT_BACKUP_FORMAT, v: 1, kdf: m.kdf || 'PBKDF2-SHA256', iter: m.iter, salt: m.salt, wiv: m.wrap.iv, wct: m.wrap.ct, iv: box.iv, ct: box.ct, made: new Date().toISOString() });
  }
  async clearPrf() { const m = await this.meta(); m.prf = null; await this.st.set('meta', m); }
  async settings() { const m = await this.meta(); return Object.assign(defaultSettings(), (m && m.settings) || {}); }
  async setSettings(s) { const m = await this.meta(); m.settings = Object.assign(defaultSettings(), m.settings || {}, s); await this.st.set('meta', m); return m.settings; }
  // everything gone from this phone (the user typed ERASE first)
  async erase() { this.lock(); await this.st.del('vault'); await this.st.del('meta'); }
  // what's stored, for the tests: nothing readable may be in here
  async storedText() { return JSON.stringify([await this.st.get('meta'), await this.st.get('vault')]); }
}
// 1.1: hideCodes; autoBackup null = not decided yet (switched on after the first backup); autoMode 'backup' (backup password) or 'passcode'
// 1.3: vibrate (a short buzz when a code is copied, where the phone's browser can)
export function defaultSettings() { return { lockMinutes: 2, lockHidden: true, showNext: true, sort: 'manual', hideCodes: false, autoBackup: null, autoMode: 'backup', vibrate: true }; }
// a short wait after wrong passcodes (on top of PBKDF2's own cost): 5 free tries, then 30 s, 1 min, 2 min ... up to 15 min
export function waitAfterFails(fails) { return fails < 5 ? 0 : Math.min(15 * 60, 30 * 2 ** (fails - 5)); }

// ---- encrypted backup file (its own password)
export async function makeBackup(data, password, iterations = ITERATIONS) {
  const salt = rand(16);
  const box = await seal(await passKey(password, salt, iterations), JSON.stringify(backupBody(data.entries, data.groups)), BACKUP_FORMAT);
  return JSON.stringify({ format: BACKUP_FORMAT, v: 1, kdf: 'PBKDF2-SHA256', iter: iterations, salt: bytesToB64(salt), iv: box.iv, ct: box.ct, made: new Date().toISOString() });
}
// what a backup holds: the accounts (each with its group and icon) and, from 1.3, the order of the groups (older versions ignore it)
function backupBody(entries, groups) { const b = { app: 'Hallow Authenticator', v: 1, entries }; if (Array.isArray(groups) && groups.length) b.groups = groups.slice(); return b; }
const bodyOf = d => ({ entries: d.entries, groups: Array.isArray(d.groups) ? d.groups.filter(g => typeof g === 'string') : [] });
export async function readBackup(text, password) { return (await readBackupData(text, password)).entries; }
async function readBackupData(text, password) {
  let f; try { f = JSON.parse(text); } catch (x) { throw new Error('That isn\'t a Hallow Authenticator backup'); }
  if (!f || f.format !== BACKUP_FORMAT || !f.salt || !f.ct) throw new Error('That isn\'t a Hallow Authenticator backup');
  if (!(f.iter >= 100000 && f.iter <= 10000000)) throw new Error('This backup has odd settings - it may be damaged');
  let plain; try { plain = await open(await passKey(password, b64ToBytes(f.salt), f.iter), f, BACKUP_FORMAT); } catch (x) { throw new WrongPasscode('Wrong backup password (or the file is damaged)'); }
  const d = JSON.parse(dec.decode(plain)); if (!Array.isArray(d.entries)) throw new Error('The backup has no accounts');
  return bodyOf(d);
}

// ---- 1.1: backups that need no password typed: the key from a backup password is kept (inside the encrypted vault) after a backup,
// so automatic backups can be locked with the same password - the same file format, so Restore opens them with that password.
export async function backupKeyFrom(password, iterations = ITERATIONS) {
  const salt = rand(16), base = await subtle.importKey('raw', enc.encode(password), 'PBKDF2', false, ['deriveBits']);
  const bits = new Uint8Array(await subtle.deriveBits({ name: 'PBKDF2', salt, iterations, hash: 'SHA-256' }, base, 256));
  return { salt: bytesToB64(salt), iter: iterations, key: bytesToB64(bits) };
}
export async function makeBackupWithKey(entries, bk, groups) {
  const raw = b64ToBytes(bk.key), key = await rawAes(raw); raw.fill(0);
  const box = await seal(key, JSON.stringify(backupBody(entries, groups)), BACKUP_FORMAT);
  return JSON.stringify({ format: BACKUP_FORMAT, v: 1, kdf: 'PBKDF2-SHA256', iter: bk.iter, salt: bk.salt, iv: box.iv, ct: box.ct, made: new Date().toISOString() });
}
export const VAULT_BACKUP_FORMAT = 'hallow-authenticator-vault';
export async function readVaultBackup(text, passcode) { return (await readVaultBackupData(text, passcode)).entries; }
async function readVaultBackupData(text, passcode) {
  let f; try { f = JSON.parse(text); } catch (x) { throw new Error('That isn\'t a Hallow Authenticator backup'); }
  if (!f || f.format !== VAULT_BACKUP_FORMAT || !f.salt || !f.wct || !f.ct) throw new Error('That isn\'t a Hallow Authenticator backup');
  if (!(f.iter >= 100000 && f.iter <= 10000000)) throw new Error('This backup has odd settings - it may be damaged');
  let raw; try { raw = await open(await passKey(passcode, b64ToBytes(f.salt), f.iter), { iv: f.wiv, ct: f.wct }, 'HallowAuthDEK1'); } catch (x) { throw new WrongPasscode('Wrong passcode for this backup (it needs the passcode the phone had when it was made)'); }
  const dek = await rawAes(raw); raw.fill(0);
  let plain; try { plain = await open(dek, f, VAULT_BACKUP_FORMAT); } catch (x) { throw new Error('The backup is damaged'); }
  const d = JSON.parse(dec.decode(plain)); if (!Array.isArray(d.entries)) throw new Error('The backup has no accounts');
  return bodyOf(d);
}
// either kind: one locked by a backup password, or by the passcode
export function backupKind(text) { try { const f = JSON.parse(text); return f && f.format === VAULT_BACKUP_FORMAT ? 'passcode' : f && f.format === BACKUP_FORMAT ? 'password' : null; } catch (x) { return null; } }
export async function readAnyBackup(text, secret) { return backupKind(text) === 'passcode' ? readVaultBackup(text, secret) : readBackup(text, secret); }
// 1.3: the same with the backup's group order -> { entries, groups }
export async function readAnyBackupData(text, secret) { return backupKind(text) === 'passcode' ? readVaultBackupData(text, secret) : readBackupData(text, secret); }

// ---- 1.1: what the latest backup holds (kept inside the encrypted vault): a short fingerprint per account, to say "N accounts not in
// your latest backup" after you add or change some, and when it was made (a gentle reminder after 14 days).
export function entryPrint(e) {
  // 1.3: a group or icon counts too - added only when set, so accounts backed up by 1.2 stay "in the latest backup"
  const s = JSON.stringify([e.type, e.issuer, e.label, e.secret, e.algo, e.digits, e.period, e.notes || '']) + (e.group || e.icon ? JSON.stringify([e.group || '', e.icon || '']) : '');
  let h = 0x811c9dc5; for (let i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = Math.imul(h, 0x01000193) >>> 0; }
  return h.toString(16).padStart(8, '0');
}
export function markBackedUp(data, kind, when, entries) {
  const prints = {}; for (const e of entries || data.entries) prints[e.id] = entryPrint(e);
  data.backup = { at: new Date(when || Date.now()).toISOString(), kind, prints };
}
export const STALE_DAYS = 14;
export function backupStatus(data, now) {
  const b = data && data.backup, n = ((data && data.entries) || []).length;
  if (!b || !b.at) return { never: true, notIn: n, stale: false, days: null, at: null };
  const notIn = data.entries.filter(e => b.prints[e.id] !== entryPrint(e)).length;
  const days = Math.floor(((now || Date.now()) - Date.parse(b.at)) / 86400000);
  return { never: false, notIn, stale: days > STALE_DAYS, days, at: b.at, kind: b.kind };
}
// automatic backup to the PC: only after changes (something not in the latest backup), at most once a day
export const AUTO_GAP_MS = 24 * 3600 * 1000;
export function autoBackupDue(data, settings, now) {
  if (!settings || settings.autoBackup !== true || !data || !data.entries.length) return false;
  const st = backupStatus(data, now); if (!st.never && st.notIn === 0) return false;
  const last = data.auto && data.auto.last ? Date.parse(data.auto.last) : 0;
  return (now || Date.now()) - last >= AUTO_GAP_MS;
}

// ---- auto-lock: after N idle minutes, and (optionally) as soon as the page is hidden. Clock and timers can be passed in (tests).
export class Locker {
  constructor(onLock, opts = {}) { this.onLock = onLock; this.now = opts.now || (() => Date.now()); this.minutes = 2; this.hidden = true; this.last = this.now(); this.armed = false; }
  set(minutes, lockHidden) { this.minutes = minutes; this.hidden = lockHidden; }
  arm() { this.armed = true; this.last = this.now(); }
  disarm() { this.armed = false; }
  touch() { this.last = this.now(); }
  // called every second by the page
  tick() { if (this.armed && this.now() - this.last >= this.minutes * 60000) { this.armed = false; this.onLock('idle'); return true; } return false; }
  visibility(state) { if (this.armed && state === 'hidden' && this.hidden) { this.armed = false; this.onLock('hidden'); return true; } return false; }
}

// ---- 1.2: your accounts in your own order.
// The order is simply the order of vault.data.entries, so it is kept in the encrypted vault and travels as it is in backups, automatic
// backups and exports. Each account also carries pos (0, 1, 2 ...) so a restore can tell a 1.2 backup (keep its order) from an older
// one (put in the order 1.1 showed: pinned first, then A-Z). Pinned accounts always stay above the others.
export const byName = (a, b) => (a.issuer || a.label || '').localeCompare(b.issuer || b.label || '', undefined, { sensitivity: 'base' }) || (a.label || '').localeCompare(b.label || '');
// the order 1.1 showed (and the order a backup from before 1.2 is restored in)
export function legacySorted(entries) { return entries.slice().sort((a, b) => (b.fav ? 1 : 0) - (a.fav ? 1 : 0) || byName(a, b)); }
export function renumber(entries) { entries.forEach((e, i) => { e.pos = i; }); return entries; }
// what the list shows: pinned first, each group in your order
export function shown(entries) { return entries.filter(e => e.fav).concat(entries.filter(e => !e.fav)); }
const put = (entries, list) => { entries.splice(0, entries.length, ...list); renumber(entries); };
const hasPos = list => list.length > 0 && list.every(e => Number.isInteger(e.pos));
// a list of accounts from a backup, in the order they should be added
export function restoreOrder(list) { return hasPos(list) ? list.slice().sort((a, b) => a.pos - b.pos) : legacySorted(list); }
// once per vault: a 1.1 vault gets the order it showed, so nothing jumps; returns true when it changed something (save it)
export function ensureOrder(data) {
  if (data.order === 1) return false;
  put(data.entries, shown(restoreOrder(data.entries)));
  data.order = 1; return true;
}
// the range an account can move in (pinned ones among the pinned, the others among the others), as indexes of shown()
function span(list, e) { const pins = list.filter(x => x.fav).length; return e.fav ? [0, pins - 1] : [pins, list.length - 1]; }
// move an account to place `to` of shown() (kept inside its group); returns its new place, or -1 if nothing changed
export function moveTo(entries, id, to) {
  const list = shown(entries), i = list.findIndex(e => e.id === id); if (i < 0) return -1;
  const [lo, hi] = span(list, list[i]), j = Math.max(lo, Math.min(hi, to));
  if (j === i) { put(entries, list); return -1; }
  const [e] = list.splice(i, 1); list.splice(j, 0, e); put(entries, list); return j;
}
export function moveBy(entries, id, delta) { const i = shown(entries).findIndex(e => e.id === id); return i < 0 ? -1 : moveTo(entries, id, i + delta); }
// can it move up / down? (for the arrow buttons)
export function canMove(entries, id) { const list = shown(entries), i = list.findIndex(e => e.id === id); if (i < 0) return { up: false, down: false }; const [lo, hi] = span(list, list[i]); return { up: i > lo, down: i < hi, index: i, count: list.length }; }
// "Sort A-Z" in reorder mode (pinned still first)
export function sortByName(entries) { put(entries, shown(entries.slice().sort(byName))); }

// ---- 1.3: duplicates. Two entries are the same account when they make the same codes: the same kind and the same secret (however it
// was written - base32 or Steam's base64, upper or lower case, spaces). Names don't matter: an export may label an account differently.
export function accountKey(e) {
  const t = String(e.type || 'totp').toLowerCase();
  let b = null;
  try { b = t === 'steam' && e.secretFormat === 'base64' ? b64ToBytes(e.secret) : base32Decode(String(e.secret || '').toUpperCase().replace(/[\s=-]/g, '')); } catch (x) { b = null; }
  return (t === 'steam' ? 'steam' : t) + ':' + (b && b.length ? bytesToB64(b) : 'raw:' + String(e.secret || ''));
}
export const sameAccount = (a, b) => accountKey(a) === accountKey(b);
// what an import will do with each account: dup 'here' (already on this phone), 'twice' (earlier in the same import) or null (new)
export function previewImport(existing, incoming) {
  const here = new Set((existing || []).map(accountKey)), seen = new Set();
  return (incoming || []).map(e => { const k = accountKey(e); const dup = here.has(k) ? 'here' : seen.has(k) ? 'twice' : null; seen.add(k); return { e, dup }; });
}

// ---- 1.3: groups (Work, Games ...). Each account is in one group or none (e.group = the name). The groups' own order is data.groups;
// collapsed sections and the chosen filter chip are data.ui. All of it is inside the encrypted vault; e.group travels in backups and
// exports with the account, and backups carry data.groups too (so a restore keeps the order of the groups).
export const GROUP_MAX = 30;
export function cleanGroupName(s) { return String(s == null ? '' : s).replace(/[\u0000-\u001f\u007f]/g, '').replace(/\s+/g, ' ').trim().slice(0, GROUP_MAX); }
// names match without case or accents ("games" = "Games"); a plain key keeps it quick with thousands of accounts
const nameKey = n => n.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
const sameName = (a, b) => nameKey(a) === nameKey(b);
// data.groups with every group an account names (in the order first used), tidied; returns the list
export function groupNames(data) {
  const out = [], byKey = new Map();
  const add = n => { n = cleanGroupName(n); if (!n) return ''; const k = nameKey(n); if (!byKey.has(k)) { byKey.set(k, n); out.push(n); } return byKey.get(k); };
  for (const g of Array.isArray(data.groups) ? data.groups : []) if (typeof g === 'string') add(g);
  for (const e of data.entries || []) { if (e.group != null) { const n = add(typeof e.group === 'string' ? e.group : ''); if (n) e.group = n; else delete e.group; } }
  data.groups = out; return out;
}
// a group (new or existing, matched without case); returns its name, or '' when the name is empty
export function addGroup(data, name) {
  const list = groupNames(data), n = cleanGroupName(name); if (!n) return '';
  const have = list.find(x => sameName(x, n)); if (have) return have;
  list.push(n); return n;
}
// put accounts in a group ('' or null = no group)
export function setGroup(data, ids, name) {
  const n = name ? addGroup(data, name) : ''; const set = new Set(ids);
  for (const e of data.entries) if (set.has(e.id)) { if (n) e.group = n; else delete e.group; }
  return n;
}
// rename (into an existing group = merge them); returns the new name or '' if nothing changed
export function renameGroup(data, from, to) {
  const list = groupNames(data), n = cleanGroupName(to), old = list.find(x => sameName(x, from)); if (!n || !old) return '';
  const other = list.find(x => x !== old && sameName(x, n));
  for (const e of data.entries) if (e.group === old) e.group = other || n;
  if (other) list.splice(list.indexOf(old), 1); else list[list.indexOf(old)] = n;
  const ui = data.ui || {}; if (ui.filter === old) ui.filter = other || n;
  if (Array.isArray(ui.collapsed)) ui.collapsed = ui.collapsed.map(k => (k === 'g:' + old ? 'g:' + (other || n) : k));
  return other || n;
}
// delete a group: its accounts stay, with no group
export function deleteGroup(data, name) {
  const list = groupNames(data), old = list.find(x => sameName(x, name)); if (!old) return false;
  list.splice(list.indexOf(old), 1); for (const e of data.entries) if (e.group === old) delete e.group;
  const ui = data.ui || {}; if (ui.filter === old) ui.filter = ''; if (Array.isArray(ui.collapsed)) ui.collapsed = ui.collapsed.filter(k => k !== 'g:' + old);
  return true;
}
export function moveGroup(data, name, delta) {
  const list = groupNames(data), i = list.findIndex(x => sameName(x, name)), j = i + delta;
  if (i < 0 || j < 0 || j >= list.length) return -1;
  const [g] = list.splice(i, 1); list.splice(j, 0, g); return j;
}
// a restore / import brings group names along: add the ones this phone doesn't have yet (at the end)
export function mergeGroups(data, names) { for (const n of names || []) if (typeof n === 'string') addGroup(data, n); return groupNames(data); }
export function groupCounts(data) { const c = {}; for (const g of groupNames(data)) c[g] = 0; for (const e of data.entries) if (e.group) c[e.group] = (c[e.group] || 0) + 1; return c; }
// what the list shows, as sections. filter: '' = all, else a group's name. With no groups in use there is one section without a header.
// Pinned accounts come first (their own section when showing all). While searching nothing is collapsed.
export function listSections(data, filter, search) {
  const groups = groupNames(data), ui = data.ui || {}, collapsed = new Set(Array.isArray(ui.collapsed) ? ui.collapsed : []);
  const q = String(search || '').toLowerCase().trim();
  const match = e => !q || ((e.issuer || '') + ' ' + (e.label || '') + ' ' + (e.group || '')).toLowerCase().includes(q);
  const all = shown(data.entries).filter(match);
  const sec = (key, title, items) => ({ key, title, items, collapsed: !q && !!key && collapsed.has(key), count: items.length });
  if (filter && groups.includes(filter)) return [sec('', '', all.filter(e => e.group === filter))];
  if (!data.entries.some(e => e.group)) return [sec('', '', all)];
  const out = [], pins = [], rest = [], by = new Map(groups.map(g => [g, []]));
  for (const e of all) { if (e.fav) pins.push(e); else if (e.group && by.has(e.group)) by.get(e.group).push(e); else rest.push(e); }
  if (pins.length) out.push(sec('pinned', 'Pinned', pins));
  for (const g of groups) { const items = by.get(g); if (items.length) out.push(sec('g:' + g, g, items)); }
  if (rest.length) out.push(sec('none', 'No group', rest));
  return out;
}
export function toggleCollapsed(data, key) {
  data.ui = data.ui || {}; const c = new Set(Array.isArray(data.ui.collapsed) ? data.ui.collapsed : []);
  if (c.has(key)) c.delete(key); else c.add(key); data.ui.collapsed = [...c]; return c.has(key);
}

// ---- 1.3: account icons. A letter tile by default; for common services a simple icon drawn here (24 x 24, plain shapes - nothing is
// fetched, no brand artwork is copied), picked from the issuer, or chosen by hand (e.icon = an icon id, 'letter', or unset = automatic).
// Shapes are [tag, attributes]; the page builds them with createElementNS (never as HTML). Unfilled shapes are white strokes.
const W = '#ffffff';
const S = (d, w, extra) => ['path', Object.assign({ d, fill: 'none', stroke: W, 'stroke-width': w || 2, 'stroke-linecap': 'round', 'stroke-linejoin': 'round' }, extra || {})];
const P = (d, fill) => ['path', { d, fill: fill || W }];
const C = (cx, cy, r, fill) => ['circle', { cx, cy, r, fill: fill || W }];
const CS = (cx, cy, r, w) => ['circle', { cx, cy, r, fill: 'none', stroke: W, 'stroke-width': w || 2 }];
const R = (x, y, width, height, rx, fill, extra) => ['rect', Object.assign({ x, y, width, height, rx: rx || 0, fill: fill || W }, extra || {})];
const G = (points, fill) => ['polygon', { points, fill: fill || W }];
const CLOUD = 'M7.5 17a3.5 3.5 0 0 1-.4-7 5 5 0 0 1 9.6-1.2A4 4 0 0 1 17 17z';
export const ICONS = [
  // services
  { id: 'google', name: 'Google', bg: '#4285f4', d: [S('M17 7.8A6.5 6.5 0 1 0 18.5 12.6H12.6', 2.6)], exact: ['youtube'], has: ['google', 'gmail'] },
  { id: 'microsoft', name: 'Microsoft', bg: '#f3f2f1', d: [R(4, 4, 7.5, 7.5, 0, '#f25022'), R(12.5, 4, 7.5, 7.5, 0, '#7fba00'), R(4, 12.5, 7.5, 7.5, 0, '#00a4ef'), R(12.5, 12.5, 7.5, 7.5, 0, '#ffb900')], exact: ['live', 'msa', 'office', 'office365'], has: ['microsoft', 'outlook', 'hotmail', 'azure'] },
  { id: 'github', name: 'GitHub', bg: '#24292f', d: [P('M6 9.5 6.5 4.5 10 7.2a8 8 0 0 1 4 0L17.5 4.5 18 9.5a6.5 6.5 0 0 1 1 3.5c0 3.9-3.1 6.5-7 6.5s-7-2.6-7-6.5a6.5 6.5 0 0 1 1-3.5z'), C(9.5, 13, 1.1, '#24292f'), C(14.5, 13, 1.1, '#24292f')], has: ['github'] },
  { id: 'gitlab', name: 'GitLab', bg: '#e2432a', d: [G('12,20 4,13 5.5,5 8,11 16,11 18.5,5 20,13')], has: ['gitlab'] },
  { id: 'discord', name: 'Discord', bg: '#5865f2', d: [P('M7 7.5c1.6-.8 3.2-1.2 5-1.2s3.4.4 5 1.2c1.6 2.4 2.4 5 2.2 8-1.4 1.1-2.9 1.8-4.4 2.2l-.9-1.5c-1.3.3-2.5.3-3.8 0l-.9 1.5c-1.5-.4-3-1.1-4.4-2.2-.2-3 .6-5.6 2.2-8z'), ['ellipse', { cx: 9.6, cy: 12.6, rx: 1.2, ry: 1.4, fill: '#5865f2' }], ['ellipse', { cx: 14.4, cy: 12.6, rx: 1.2, ry: 1.4, fill: '#5865f2' }]], has: ['discord'] },
  { id: 'steam', name: 'Steam', bg: '#1b2838', d: [CS(15, 9, 3.2, 2), C(8.5, 15.5, 2.3), S('M10.3 14.2 12.8 11.2', 2.2)], has: ['steam', 'valve'] },
  { id: 'epic', name: 'Epic Games', bg: '#313131', d: [S('M6 4h12v12l-6 4-6-4z', 1.8), S('M13.5 8h-4v6h4M9.5 11h3', 1.6)], exact: ['epic'], has: ['epicgames', 'fortnite'] },
  { id: 'amazon', name: 'Amazon / AWS', bg: '#232f3e', d: [S('M5 13.5c4.5 3 9.5 3 14 0', 2, { stroke: '#ff9900' }), S('M16.4 12.4 19.2 13.3 18.4 16', 1.8, { stroke: '#ff9900' }), S('M9 7.5h6', 2)], has: ['amazon', 'aws'] },
  { id: 'apple', name: 'Apple', bg: '#000000', d: [C(10, 13.5, 4.2), C(14, 13.5, 4.2), C(18.8, 11.8, 1.9, '#000000'), P('M12.3 8.6c0-2 1.3-3.4 3.2-3.6 0 2-1.3 3.4-3.2 3.6z')], has: ['apple', 'icloud'] },
  { id: 'dropbox', name: 'Dropbox', bg: '#0061ff', d: [G('8,4 12,6.5 8,9 4,6.5'), G('16,4 20,6.5 16,9 12,6.5'), G('8,9 12,11.5 8,14 4,11.5'), G('16,9 20,11.5 16,14 12,11.5'), G('12,15 16,17.3 12,19.6 8,17.3')], has: ['dropbox'] },
  { id: 'facebook', name: 'Facebook', bg: '#1877f2', d: [P('M13.2 20v-7h2.4l.4-2.8h-2.8V8.5c0-.8.3-1.4 1.4-1.4H16V4.6c-.3 0-1.1-.1-2.1-.1-2.1 0-3.5 1.3-3.5 3.6v2.1H8V13h2.4v7z')], exact: ['meta'], has: ['facebook'] },
  { id: 'instagram', name: 'Instagram', bg: '#c13584', d: [R(5, 5, 14, 14, 4, 'none', { stroke: W, 'stroke-width': 1.8 }), CS(12, 12, 3.3, 1.8), C(16.3, 7.7, 1)], has: ['instagram'] },
  { id: 'x', name: 'X (Twitter)', bg: '#000000', d: [S('M6 5l12 14M18 5 6 19', 2.2)], exact: ['x', 'xcom'], has: ['twitter'] },
  { id: 'reddit', name: 'Reddit', bg: '#ff4500', d: [['ellipse', { cx: 12, cy: 14, rx: 6.5, ry: 4.5, fill: W }], C(9.5, 13.5, 1.1, '#ff4500'), C(14.5, 13.5, 1.1, '#ff4500'), S('M12 9.5 13 5.5l3 .8', 1.3), C(17, 6.4, 1.2)], has: ['reddit'] },
  { id: 'paypal', name: 'PayPal', bg: '#003087', d: [S('M9.5 19 11.5 5h3.8a3.3 3.3 0 0 1 0 6.6h-3.3', 2.2)], has: ['paypal'] },
  { id: 'twitch', name: 'Twitch', bg: '#9146ff', d: [P('M6 4h13v9l-4 4h-3l-3 3v-3H6z'), R(10.5, 7.5, 1.8, 4.5, 0, '#9146ff'), R(14.5, 7.5, 1.8, 4.5, 0, '#9146ff')], has: ['twitch'] },
  { id: 'proton', name: 'Proton', bg: '#6d4aff', d: [S('M8 19V5h5a4 4 0 0 1 0 8H8', 2.2)], has: ['proton'] },
  { id: 'bitwarden', name: 'Bitwarden', bg: '#175ddc', d: [S('M6 4h12v8c0 4-3 6.5-6 8-3-1.5-6-4-6-8z', 1.8), P('M12 6.5v11c2-1.2 4-3 4-5.5V6.5z')], has: ['bitwarden'] },
  { id: 'cloudflare', name: 'Cloudflare', bg: '#f38020', d: [P(CLOUD)], has: ['cloudflare'] },
  { id: 'nintendo', name: 'Nintendo', bg: '#e60012', d: [R(3.5, 7.5, 17, 9, 4.5, 'none', { stroke: W, 'stroke-width': 1.6 }), S('M9.5 14V10l3 4v-4', 1.4)], has: ['nintendo'] },
  { id: 'playstation', name: 'PlayStation', bg: '#003791', d: [S('M12 4.8 14.6 8.8H9.4z', 1.5), CS(17, 12, 2.1, 1.5), S('M5.6 10.6l2.8 2.8M8.4 10.6l-2.8 2.8', 1.5), R(10.2, 15.2, 3.6, 3.6, 0, 'none', { stroke: W, 'stroke-width': 1.5 })], exact: ['psn', 'sony'], has: ['playstation'] },
  { id: 'xbox', name: 'Xbox', bg: '#107c10', d: [CS(12, 12, 7.5, 1.8), S('M7.5 7.8C10 9.5 12.8 13 15 17.5M16.5 7.8C14 9.5 11.2 13 9 17.5', 1.8)], has: ['xbox'] },
  { id: 'battlenet', name: 'Battle.net', bg: '#148eff', d: [CS(12, 12, 2.6, 1.6), ['ellipse', { cx: 12, cy: 12, rx: 8, ry: 3.4, fill: 'none', stroke: W, 'stroke-width': 1.5, transform: 'rotate(60 12 12)' }], ['ellipse', { cx: 12, cy: 12, rx: 8, ry: 3.4, fill: 'none', stroke: W, 'stroke-width': 1.5, transform: 'rotate(-60 12 12)' }]], exact: ['bnet'], has: ['battlenet', 'blizzard'] },
  { id: 'ubisoft', name: 'Ubisoft', bg: '#0070ff', d: [CS(12, 12, 7.5, 1.8), S('M12 7.5a4.5 4.5 0 1 0 4.5 4.5', 1.8), C(13.6, 10.4, 1.3)], has: ['ubisoft', 'uplay'] },
  { id: 'ea', name: 'EA', bg: '#ff4747', d: [S('M10 8H5v8h5M5 12h4', 1.7), S('M12.5 16l3-8 3 8M13.6 13.4h3.8', 1.7)], exact: ['ea', 'eacom', 'eaapp', 'origin'], has: ['electronicarts'] },
  { id: 'riot', name: 'Riot Games', bg: '#d13639', d: [P('M5.5 8 17 5l1.8 10.5-2.6.8-.8-3.2-1.5 5.4H7.8z')], has: ['riot', 'leagueoflegends', 'valorant'] },
  { id: 'roblox', name: 'Roblox', bg: '#393b3d', d: [R(5.5, 5.5, 13, 13, 1, W, { transform: 'rotate(15 12 12)' }), R(10.5, 10.5, 3, 3, 0, '#393b3d', { transform: 'rotate(15 12 12)' })], has: ['roblox'] },
  { id: 'slack', name: 'Slack', bg: '#4a154b', d: [S('M10 5v14M14 5v14M5 10h14M5 14h14', 2)], has: ['slack'] },
  { id: 'tailscale', name: 'Tailscale', bg: '#242424', d: [C(7, 7, 1.6, '#ffffff66'), C(12, 7, 1.6, '#ffffff66'), C(17, 7, 1.6, '#ffffff66'), C(7, 12, 1.6), C(12, 12, 1.6), C(17, 12, 1.6), C(7, 17, 1.6, '#ffffff66'), C(12, 17, 1.6), C(17, 17, 1.6, '#ffffff66')], has: ['tailscale'] },
  { id: 'linkedin', name: 'LinkedIn', bg: '#0a66c2', d: [R(6, 10, 2.6, 8), C(7.3, 6.8, 1.5), P('M11 18v-8h2.4v1.2c.5-.8 1.5-1.4 2.7-1.4 2 0 3 1.3 3 3.6V18h-2.6v-4.2c0-1.1-.4-1.8-1.4-1.8s-1.5.7-1.5 1.8V18z')], has: ['linkedin'] },
  { id: 'coinbase', name: 'Coinbase', bg: '#0052ff', d: [S('M16.6 9.5A5.5 5.5 0 1 0 16.6 14.5', 2.6)], has: ['coinbase'] },
  { id: 'adobe', name: 'Adobe', bg: '#d81e05', d: [G('5,5 10,5 5,19'), G('14,5 19,5 19,19'), G('12,9.5 15.8,19 13.4,19 12.4,16.4 9.8,16.4')], has: ['adobe'] },
  { id: 'hallow', name: 'Hallow', bg: '#f07820', d: [S('M8 6v12M16 6v12M8 12h8', 2.4, { stroke: '#1a0e04' })], has: ['hallow'] },
  // general ones (also picked for words like "bank" or "mail")
  { id: 'shield', name: 'Shield', bg: '#3d6b5c', d: [S('M12 3.5 19 6v5.5c0 4.3-3 7.4-7 9-4-1.6-7-4.7-7-9V6z', 1.8), S('M9 12l2.2 2.2L15.5 10', 1.8)] },
  { id: 'key', name: 'Key', bg: '#8a6d1f', d: [CS(8.5, 12, 3.5, 1.8), S('M12 12h8M17 12v3M19.5 12v2', 1.8)] },
  { id: 'lock', name: 'Lock', bg: '#55606e', d: [R(6, 11, 12, 9, 2), S('M8.5 11V8.5a3.5 3.5 0 0 1 7 0V11', 1.8)] },
  { id: 'mail', name: 'Mail', bg: '#2f6f9f', d: [R(4, 6.5, 16, 11, 2, 'none', { stroke: W, 'stroke-width': 1.7 }), S('M4.5 7.5 12 13l7.5-5.5', 1.7)], has: ['mail'] },
  { id: 'bank', name: 'Bank', bg: '#4c5f7a', d: [G('12,4 20,8.5 4,8.5'), R(6, 10, 2, 6), R(11, 10, 2, 6), R(16, 10, 2, 6), R(4, 17.5, 16, 2)], has: ['bank', 'credit', 'savings', 'finance'] },
  { id: 'cart', name: 'Shopping', bg: '#7a4c8a', d: [S('M4 5h2.5l2 10h9l2-7H7.5', 1.7), C(10, 18.5, 1.4), C(16.5, 18.5, 1.4)], has: ['shop', 'store'] },
  { id: 'game', name: 'Games', bg: '#6a3fb5', d: [P('M7.5 8h9a4 4 0 0 1 3.9 4.9l-.8 3.4a2.2 2.2 0 0 1-3.8.9L14 15h-4l-1.8 2.2a2.2 2.2 0 0 1-3.8-.9l-.8-3.4A4 4 0 0 1 7.5 8z'), S('M8.5 10.3v3.4M6.8 12h3.4', 1.4, { stroke: '#6a3fb5' }), C(15.5, 11, 0.9, '#6a3fb5'), C(17, 12.8, 0.9, '#6a3fb5')], has: ['game'] },
  { id: 'work', name: 'Work', bg: '#6b5a3e', d: [R(4, 8, 16, 11, 2), S('M9 8V6.5A1.5 1.5 0 0 1 10.5 5h3A1.5 1.5 0 0 1 15 6.5V8', 1.7), S('M4 12.5h16', 1.2, { stroke: '#6b5a3e' })] },
  { id: 'cloud', name: 'Cloud', bg: '#3a7bbf', d: [P(CLOUD)], has: ['cloud', 'drive'] },
  { id: 'chat', name: 'Chat', bg: '#2e8b7a', d: [P('M5 6h14v9H10l-4 3.5V15H5z')], has: ['chat', 'messenger'] },
  { id: 'code', name: 'Code', bg: '#3c4a5c', d: [S('M9 8l-4 4 4 4M15 8l4 4-4 4', 1.9), S('M13.2 6.5l-2.4 11', 1.6)], exact: ['dev', 'git'], has: ['code'] },
  { id: 'home', name: 'Home', bg: '#3f7a4a', d: [S('M4.5 11.5 12 5l7.5 6.5M7 10v9h10v-9', 1.8), R(10.5, 14, 3, 5)], has: ['home'] },
  { id: 'server', name: 'Server / NAS', bg: '#4d5560', d: [R(5, 4.5, 14, 6.5, 1.5, 'none', { stroke: W, 'stroke-width': 1.6 }), R(5, 13, 14, 6.5, 1.5, 'none', { stroke: W, 'stroke-width': 1.6 }), C(8, 7.75, 1), C(8, 16.25, 1)], exact: ['nas', 'ssh', 'vpn', 'server'], has: ['synology', 'ugreen', 'qnap', 'truenas', 'unraid', 'proxmox'] },
  { id: 'globe', name: 'Website', bg: '#2d6c8c', d: [CS(12, 12, 7.5, 1.6), ['ellipse', { cx: 12, cy: 12, rx: 3.2, ry: 7.5, fill: 'none', stroke: W, 'stroke-width': 1.6 }], S('M4.5 12h15', 1.6)] },
  { id: 'money', name: 'Money', bg: '#3d7a3d', d: [CS(12, 12, 7.5, 1.7), S('M14.5 9.2c-.6-.8-1.5-1.2-2.6-1.2-1.4 0-2.4.7-2.4 1.8 0 2.6 5.2 1.3 5.2 4.1 0 1.1-1.1 1.9-2.7 1.9-1.2 0-2.2-.5-2.8-1.3M12 6.5v11', 1.5)], has: ['money', 'pay', 'wallet', 'crypto', 'exchange'] },
  { id: 'star', name: 'Star', bg: '#9a7a12', d: [G('12,4 14.4,9.2 20,9.6 15.7,13.2 17.1,18.8 12,15.8 6.9,18.8 8.3,13.2 4,9.6 9.6,9.2')] },
];
export const ICON_TAGS = ['path', 'circle', 'rect', 'ellipse', 'polygon'];
export const ICON_ATTRS = ['d', 'cx', 'cy', 'r', 'rx', 'ry', 'x', 'y', 'width', 'height', 'points', 'fill', 'stroke', 'stroke-width', 'stroke-linecap', 'stroke-linejoin', 'transform'];
const iconById = id => ICONS.find(i => i.id === id) || null;
const squash = s => String(s || '').toLowerCase().replace(/[^a-z0-9]/g, '');
// the name the automatic choice looks at: the issuer, else the label's domain ("alex@gmail.com" -> "gmail"), else the label
function iconName(e) {
  if (e.issuer) return e.issuer;
  const m = /@([^@\s]+)$/.exec(e.label || ''); return m ? m[1].replace(/\.[a-z]{2,}$/i, '') : (e.label || '');
}
// the icon the issuer suggests (services first, then general words), or null for the letter tile
export function autoIcon(e) {
  const raw = iconName(e), n = squash(raw), bare = squash(String(raw).replace(/\.(com|net|org|io|gg|co|tv|app)$/i, ''));
  if (!n) return null;
  const words = String(raw).toLowerCase().split(/[^a-z0-9]+/).filter(Boolean);
  for (const i of ICONS) if ((i.exact || []).some(k => k === n || k === bare || words.includes(k))) return i.id;
  for (const i of ICONS) if ((i.has || []).some(k => n.includes(k))) return i.id;
  return null;
}
// what the tile shows: an icon object, or null for the letter
export function iconFor(e) {
  if (e.icon === 'letter') return null;
  if (e.icon) { const i = iconById(e.icon); if (i) return i; }
  return iconById(autoIcon(e));
}
export function setIcon(e, choice) { if (!choice || choice === 'auto') delete e.icon; else if (choice === 'letter' || iconById(choice)) e.icon = choice; return e.icon || 'auto'; }
