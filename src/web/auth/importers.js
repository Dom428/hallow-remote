// Hallow Authenticator - bringing accounts in: Google Authenticator's export QR codes (otpauth-migration://), lists of otpauth:// links,
// Aegis (plain or encrypted JSON), 2FAS (plain or encrypted), and Hallow Keys (a one-time, end-to-end encrypted transfer through Hallow
// Remote). Also the PC mirror's sealing. Everything here runs on the phone.
import { base32Encode, base32Decode, b64ToBytes, bytesToB64, normalize, parseOtpauth, parseOtpauthList } from './otp.js';
import { scrypt } from './scrypt.js';
const subtle = globalThis.crypto.subtle;
const enc = new TextEncoder(), dec = new TextDecoder();
const hex = b => Array.from(b, x => x.toString(16).padStart(2, '0')).join('');
const unhex = s => new Uint8Array((String(s).match(/../g) || []).map(h => parseInt(h, 16)));

// ---- a tiny protobuf reader (varints and length-delimited fields are all Google's export uses)
function pbRead(bytes) {
  let pos = 0; const fields = [];
  const varint = () => { let r = 0n, s = 0n; for (;;) { if (pos >= bytes.length) throw new Error('cut short'); const b = bytes[pos++]; r |= BigInt(b & 127) << s; if (!(b & 128)) return r; s += 7n; if (s > 70n) throw new Error('bad varint'); } };
  while (pos < bytes.length) {
    const key = Number(varint()), f = key >>> 3, t = key & 7;
    if (t === 0) fields.push({ f, v: varint() });
    else if (t === 2) { const n = Number(varint()); if (pos + n > bytes.length) throw new Error('cut short'); fields.push({ f, b: bytes.slice(pos, pos + n) }); pos += n; }
    else if (t === 1) pos += 8; else if (t === 5) pos += 4; else throw new Error('unknown wire type');
  }
  return fields;
}
// "otpauth-migration://offline?data=..." -> { entries, batch: {index, size, id} }
export function parseGoogleMigration(uri) {
  let u; try { u = new URL(String(uri).trim()); } catch (x) { throw new Error('That isn\'t a Google Authenticator export code'); }
  if (u.protocol !== 'otpauth-migration:') throw new Error('That isn\'t a Google Authenticator export code');
  // 1.3: data read from the link as written - URLSearchParams would turn an unescaped "+" of the base64 into a space
  const m = /[?&]data=([^&#\s]*)/.exec(String(uri).trim()); let data = null;
  if (m) { try { data = decodeURIComponent(m[1]); } catch (x) { data = m[1]; } }
  if (!data) throw new Error('The export code has no data in it');
  let fields; try { fields = pbRead(b64ToBytes(data)); } catch (x) { throw new Error('The export code is damaged (' + x.message + ')'); }
  const entries = [], skipped = []; const batch = { index: 0, size: 1, id: 0 };
  for (const fl of fields) {
    if (fl.f === 1 && fl.b) {
      const p = { secret: null, name: '', issuer: '', algo: 0, digits: 0, type: 0, counter: 0 };
      let inner; try { inner = pbRead(fl.b); } catch (x) { throw new Error('The export code is damaged (' + x.message + ')'); }
      for (const x of inner) {
        if (x.f === 1) p.secret = x.b; else if (x.f === 2) p.name = dec.decode(x.b); else if (x.f === 3) p.issuer = dec.decode(x.b);
        else if (x.f === 4) p.algo = Number(x.v); else if (x.f === 5) p.digits = Number(x.v); else if (x.f === 6) p.type = Number(x.v); else if (x.f === 7) p.counter = Number(BigInt.asIntN(64, x.v));
      }
      let label = p.name, issuer = p.issuer; const c = label.indexOf(':');
      if (c >= 0) { if (!issuer) issuer = label.slice(0, c).trim(); label = label.slice(c + 1).trim(); }
      if (p.algo === 4) { skipped.push((issuer || label) + ' (MD5 codes aren\'t supported)'); continue; }
      const e = { type: p.type === 1 ? 'hotp' : 'totp', issuer, label, secret: p.secret ? base32Encode(p.secret) : '', algo: ['SHA1', 'SHA1', 'SHA256', 'SHA512'][p.algo] || 'SHA1', digits: p.digits === 2 ? 8 : 6, period: 30, counter: p.counter, source: 'google' };
      const err = normalize(e); if (err) skipped.push((issuer || label) + ' (' + err + ')'); else entries.push(e);
    } else if (fl.f === 3) batch.size = Number(fl.v); else if (fl.f === 4) batch.index = Number(fl.v); else if (fl.f === 5) batch.id = Number(BigInt.asIntN(32, fl.v));   // int32 (often negative: 10 bytes on the wire)
  }
  return { entries, skipped, batch };
}

// 1.3: every Google export link in a text (pasted from a QR scanner, a note, several in a row) -> [{ entries, skipped, batch } or { error }]
export function googleLinks(text) {
  const found = String(text || '').match(/otpauth-migration:\/\/[^\s"'<>]+/gi) || [];
  return found.map(l => { try { return parseGoogleMigration(l); } catch (x) { return { error: x.message }; } });
}
// 1.3: Google shows big exports as several QR codes ("1 of 3"). This collects them in any order, from the camera, screenshots or pasted
// links, ignores a code read twice, and keeps separate exports (another batch id) apart.
export class GoogleCollector {
  constructor() { this.batches = new Map(); }
  // returns 'new', 'again' (that code was already read) or 'bad'
  add(r) {
    if (!r || r.error || !r.batch) return 'bad';
    const b = r.batch, size = Math.max(1, Math.min(1000, b.size || 1)), index = Math.max(0, b.index || 0);
    let x = this.batches.get(b.id); if (!x) { x = { id: b.id, size, parts: new Map() }; this.batches.set(b.id, x); }
    x.size = Math.max(x.size, size, index + 1);
    if (x.parts.has(index)) return 'again';
    x.parts.set(index, { entries: r.entries || [], skipped: r.skipped || [] }); return 'new';
  }
  get count() { let n = 0; for (const x of this.batches.values()) n += x.parts.size; return n; }
  get total() { let n = 0; for (const x of this.batches.values()) n += x.size; return n; }
  get complete() { return this.batches.size > 0 && [...this.batches.values()].every(x => x.parts.size >= x.size); }
  // the codes still missing, counted from 1 like Google does
  missing() { const out = []; for (const x of this.batches.values()) for (let i = 0; i < x.size; i++) if (!x.parts.has(i)) out.push(i + 1); return out; }
  // everything read so far, in Google's order
  result() {
    const entries = [], skipped = [];
    for (const x of this.batches.values()) for (const i of [...x.parts.keys()].sort((a, b) => a - b)) { entries.push(...x.parts.get(i).entries); skipped.push(...x.parts.get(i).skipped); }
    return { entries, skipped };
  }
  progress() { const n = this.count, t = this.total; return n + ' of ' + t + (t === 1 ? ' code' : ' codes') + ' read'; }
}

// ---- Aegis (https://github.com/beemdevelopment/Aegis/blob/master/docs/vault.md)
function aegisEntries(db) {
  const entries = [], skipped = [], gname = {};
  for (const g of (db && Array.isArray(db.groups) ? db.groups : [])) if (g && g.uuid && g.name) gname[g.uuid] = String(g.name);
  for (const a of (db && db.entries) || []) {
    const i = a.info || {}, t = String(a.type || '').toLowerCase();
    if (!['totp', 'hotp', 'steam'].includes(t)) { skipped.push((a.issuer || a.name || '?') + ' (' + t + ' codes aren\'t supported)'); continue; }
    const e = { type: t, issuer: a.issuer || '', label: a.name || '', secret: i.secret || '', algo: i.algo || 'SHA1', digits: i.digits || 6, period: i.period || 30, counter: i.counter || 0, fav: !!a.favorite, source: 'aegis' };
    if (a.note) e.notes = String(a.note).slice(0, 4000);   // 1.1: Aegis' note (this app's per-account notes)
    const grp = Array.isArray(a.groups) && a.groups.length ? gname[a.groups[0]] : a.group; if (grp) e.group = String(grp).slice(0, 30);   // 1.3
    const err = normalize(e); if (err) skipped.push((e.issuer || e.label) + ' (' + err + ')'); else entries.push(e);
  }
  return { entries, skipped };
}
export function isAegis(j) { return j && j.header && j.db !== undefined && typeof j.version === 'number'; }
export function aegisEncrypted(j) { return isAegis(j) && typeof j.db === 'string'; }
export async function parseAegis(j, password) {
  if (!aegisEncrypted(j)) return aegisEntries(j.db);
  const slots = ((j.header && j.header.slots) || []).filter(s => s.type === 1);
  if (!slots.length) throw new Error('This Aegis file has no password slot (only biometric ones) - export it again with a password');
  let master = null;
  for (const s of slots) {
    try {
      const k = await scrypt(password, unhex(s.salt), s.n, s.r, s.p, 32);
      const key = await subtle.importKey('raw', k, 'AES-GCM', false, ['decrypt']);
      const ct = new Uint8Array([...unhex(s.key), ...unhex(s.key_params.tag)]);
      master = new Uint8Array(await subtle.decrypt({ name: 'AES-GCM', iv: unhex(s.key_params.nonce) }, key, ct)); break;
    } catch (x) { }
  }
  if (!master) throw new Error('Wrong Aegis password');
  const mk = await subtle.importKey('raw', master, 'AES-GCM', false, ['decrypt']);
  const body = new Uint8Array([...b64ToBytes(j.db), ...unhex(j.header.params.tag)]);
  const db = JSON.parse(dec.decode(await subtle.decrypt({ name: 'AES-GCM', iv: unhex(j.header.params.nonce) }, mk, body)));
  return aegisEntries(db);
}

// ---- 2FAS ("services"; the encrypted kind is "servicesEncrypted": base64 ciphertext : salt : iv, PBKDF2-SHA256 10,000 rounds, AES-GCM)
export function is2fas(j) { return j && (Array.isArray(j.services) || typeof j.servicesEncrypted === 'string') && j.schemaVersion !== undefined; }
function twofasEntries(list, groups) {
  const entries = [], skipped = [], gname = {};
  for (const g of Array.isArray(groups) ? groups : []) if (g && g.id && g.name) gname[g.id] = String(g.name);
  for (const s of list || []) {
    const o = s.otp || {}, t = String(o.tokenType || 'TOTP').toLowerCase();
    if (!['totp', 'hotp', 'steam'].includes(t)) { skipped.push((s.name || '?') + ' (' + t + ' codes aren\'t supported)'); continue; }
    const e = { type: t, issuer: o.issuer || s.name || '', label: o.account || o.label || '', secret: s.secret || '', algo: o.algorithm || 'SHA1', digits: o.digits || 6, period: o.period || 30, counter: o.counter || 0, source: '2fas' };
    if (s.groupId && gname[s.groupId]) e.group = gname[s.groupId].slice(0, 30);   // 1.3
    const err = normalize(e); if (err) skipped.push((e.issuer || e.label) + ' (' + err + ')'); else entries.push(e);
  }
  return { entries, skipped };
}
export async function parse2fas(j, password) {
  if (!j.servicesEncrypted || (Array.isArray(j.services) && j.services.length)) return twofasEntries(j.services, j.groups);
  const [c, s, iv] = j.servicesEncrypted.split(':').map(b64ToBytes);
  if (!c || !s || !iv) throw new Error('This 2FAS file looks damaged');
  const base = await subtle.importKey('raw', enc.encode(password), 'PBKDF2', false, ['deriveKey']);
  const key = await subtle.deriveKey({ name: 'PBKDF2', salt: s, iterations: 10000, hash: 'SHA-256' }, base, { name: 'AES-GCM', length: 256 }, false, ['decrypt']);
  let plain; try { plain = await subtle.decrypt({ name: 'AES-GCM', iv }, key, c); } catch (x) { throw new Error('Wrong 2FAS password'); }
  return twofasEntries(JSON.parse(dec.decode(plain)), j.groups);
}

// ---- any text or file the user gives: otpauth links, a Google export code, Aegis / 2FAS JSON. needsPassword = ask, then call again.
export async function parseAny(text, password) {
  const t = String(text || '').trim();
  // 1.3: one or more Google export links anywhere in the text (parts = each code read; the first one's fields stay for older callers)
  if (/otpauth-migration:\/\//i.test(t)) {
    const all = googleLinks(t), parts = all.filter(x => !x.error), errors = all.filter(x => x.error).map(x => x.error);
    if (!parts.length) throw new Error(errors[0] || 'That isn\'t a Google Authenticator export code');
    return { kind: 'google', parts, errors, entries: parts[0].entries, skipped: parts[0].skipped, batch: parts[0].batch };
  }
  if (t.startsWith('{')) {
    let j; try { j = JSON.parse(t); } catch (x) { throw new Error('That file isn\'t valid JSON'); }
    if (isAegis(j)) { if (aegisEncrypted(j) && password == null) return { kind: 'aegis', needsPassword: true }; const r = await parseAegis(j, password); return { kind: 'aegis', entries: r.entries, skipped: r.skipped }; }
    if (is2fas(j)) { if (j.servicesEncrypted && !(j.services && j.services.length) && password == null) return { kind: '2fas', needsPassword: true }; const r = await parse2fas(j, password); return { kind: '2fas', entries: r.entries, skipped: r.skipped }; }
    if (j.format === 'hallow-authenticator-backup' || j.format === 'hallow-authenticator-vault') return { kind: 'backup' };   // 1.1: also the automatic backups locked by the passcode
    throw new Error('That JSON isn\'t an export this app knows (Aegis, 2FAS or a Hallow Authenticator backup)');
  }
  if (/otpauth:\/\//i.test(t)) { const r = parseOtpauthList(t); return { kind: 'links', entries: r.entries, skipped: r.errors }; }
  if (/^HALLOWAUTH1:/i.test(t)) return { kind: 'keys', code: normalizeCode(t) };
  if (/^HALLOWMIRROR1:/i.test(t)) return { kind: 'mirror', key: t.slice(14) };
  throw new Error('Nothing this app can use was found in that');
}

// ---- Hallow Keys transfer: a 32-letter code (160 bits) shown on the PC. Remote only ever sees the lookup id and the sealed blob.
export function normalizeCode(s) { return String(s || '').toUpperCase().replace(/^HALLOWAUTH1:/, '').replace(/[^A-Z2-7]/g, ''); }
async function sha(s) { return new Uint8Array(await subtle.digest('SHA-256', enc.encode(s))); }
export async function transferIds(code) {
  code = normalizeCode(code); if (code.length !== 32) throw new Error('The code from Hallow Keys has 32 letters and numbers');
  const id = hex(await sha('HallowAuthXferId' + code)).slice(0, 32);
  const key = await subtle.importKey('raw', await sha('HallowAuthXferKey' + code), 'AES-GCM', false, ['encrypt', 'decrypt']);
  const ackKey = await subtle.importKey('raw', await sha('HallowAuthXferAck' + code), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
  const proof = hex(new Uint8Array(await subtle.sign('HMAC', ackKey, enc.encode(id))));
  return { id, key, proof };
}
export async function openTransfer(blob, ids) {
  const b = typeof blob === 'string' ? JSON.parse(blob) : blob;
  let plain; try { plain = await subtle.decrypt({ name: 'AES-GCM', iv: b64ToBytes(b.iv), additionalData: enc.encode('HallowAuthXfer1:' + ids.id) }, ids.key, b64ToBytes(b.ct)); } catch (x) { throw new Error('That code doesn\'t open this transfer - check it on the PC'); }
  const p = JSON.parse(dec.decode(plain)); const entries = [], skipped = [];
  for (const x of p.entries || []) {
    let e = null;
    if (/^otpauth:/i.test(x.uri || '')) { const r = parseOtpauth(x.uri); if (r.entry) e = r.entry; else { skipped.push((x.title || '?') + ' (' + r.error + ')'); continue; } }
    else { e = { type: 'totp', secret: x.uri || '' }; const err = normalize(e); if (err) { skipped.push((x.title || '?') + ' (' + err + ')'); continue; } }
    if (!e.issuer) e.issuer = x.title || ''; if (!e.label || e.label === 'Account') e.label = x.username || e.label;
    e.source = 'keys'; entries.push(e);
  }
  return { mode: p.mode === 'move' ? 'move' : 'copy', entries, skipped };
}
// the test side / Hallow Keys side of the same thing (Keys does this in C#; kept here so the tests can check both ends agree)
export async function sealTransfer(payload, ids) {
  const iv = globalThis.crypto.getRandomValues(new Uint8Array(12));
  const ct = new Uint8Array(await subtle.encrypt({ name: 'AES-GCM', iv, additionalData: enc.encode('HallowAuthXfer1:' + ids.id) }, ids.key, enc.encode(JSON.stringify(payload))));
  return { v: 1, iv: bytesToB64(iv), ct: bytesToB64(ct) };
}

// ---- PC mirror (off unless you turn it on): a read-only copy of the accounts you pick, sealed with a key Hallow Keys gave the phone
export function mirrorKeyFrom(text) { const b = base32Decode(String(text || '').replace(/^HALLOWMIRROR1:/i, '')); if (!b || b.length !== 32) throw new Error('That isn\'t a Hallow Keys mirror code'); return b; }
export async function sealMirror(keyBytes, entries) {
  const key = await subtle.importKey('raw', keyBytes, 'AES-GCM', false, ['encrypt']);
  const list = entries.filter(e => e.type !== 'hotp').map(e => ({ type: e.type, issuer: e.issuer, label: e.label, secret: e.secretFormat === 'base64' ? base32Encode(b64ToBytes(e.secret)) : e.secret, algo: e.algo, digits: e.digits, period: e.period }));
  const iv = globalThis.crypto.getRandomValues(new Uint8Array(12));
  const ct = new Uint8Array(await subtle.encrypt({ name: 'AES-GCM', iv, additionalData: enc.encode('HallowAuthMirror1') }, key, enc.encode(JSON.stringify({ made: new Date().toISOString(), entries: list }))));
  return JSON.stringify({ v: 1, iv: bytesToB64(iv), ct: bytesToB64(ct) });
}
export { hex, unhex };
