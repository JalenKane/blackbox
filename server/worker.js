// STXCORE accounts: a Cloudflare Worker with a D1 database bound as DB.
// The owner's username is the variable ADMIN_NAME: whoever registers that name is the admin, so register it first.
// The app never sends a password: it sends a slow hash of it ("key"), which is hashed again here.

import { groupApp, groupsFor, roomWindow } from "./groups.js";
import { ownerFile } from "./owner.js";
import { callFile, callWindow, callApp } from "./call.js";
import { Hub, tell, connected, connect } from "./hub.js";
import { pair as pairPhone, phoneApp, phoneMay, phoneSession, unlinkAll, push } from "./phone.js";
import { webFile } from "./web.js";
import { reviewApp, reviewFile, reviewTicket } from "./reviews.js";
export { Hub };

const DAY = 86400;
const ONLINE = 300; // seconds since the app last checked in (it does every two minutes once you have friends)
const MOST_FRIENDS = 200;
const BIGGEST_PICTURE = 48000; // characters of base64; the app sends a small square JPEG

const pair = (a, b) => (a.toLowerCase() < b.toLowerCase() ? [a, b] : [b, a]);

// Friends, their requests, and what accepted friends are playing.
async function friends(db, me, env) {
  const rows = await db
    .prepare("SELECT f.asker, f.accepted, u.name, u.game, u.via, u.since, u.online, u.seen, u.status, a.ver FROM friends f JOIN users u ON u.name = CASE WHEN f.low = ? THEN f.high ELSE f.low END LEFT JOIN avatars a ON a.name = u.name WHERE f.low = ? OR f.high = ?")
    .bind(me, me, me)
    .all();
  const own = await db.prepare("SELECT ver FROM avatars WHERE name = ?").bind(me).first();
  const list = { friends: [], incoming: [], outgoing: [], pictures: {}, mine: own ? own.ver : 0, gifts: [] };
  const gifts = await db.prepare("SELECT id, sender, label FROM gifts WHERE recipient = ? ORDER BY id").bind(me).all();
  list.gifts = gifts.results.map((g) => ({ id: g.id, from: g.sender, label: g.label }));
  const unread = await db.prepare("SELECT sender, COUNT(*) AS n, MAX(id) AS id FROM messages WHERE recipient = ? AND seen = 0 GROUP BY sender").bind(me).all();
  const link = await db.prepare("SELECT value FROM settings WHERE key = 'support'").first();
  list.support = link ? link.value : "";
  // who has the badge, out of yourself and the people on your list
  const near = new Set([me, ...rows.results.map((r) => r.name)].map((n) => n.toLowerCase()));
  list.supporters = (await db.prepare("SELECT name FROM supporters").all()).results.map((s) => s.name).filter((n) => near.has(n.toLowerCase()));
  list.badges = {};
  const worn = await db.prepare("SELECT h.name, b.text, b.color FROM badge_holders h JOIN badges b ON b.id = h.badge ORDER BY b.id").all();
  for (const w of worn.results) if (near.has(w.name.toLowerCase())) (list.badges[w.name.toLowerCase()] ||= []).push({ text: w.text, color: w.color });
  list.blocked = (await db.prepare("SELECT blocked FROM blocks WHERE blocker = ? ORDER BY blocked").bind(me).all()).results.map((b) => b.blocked);
  list.unread = [];
  for (const u of unread.results) {
    const last = await db.prepare("SELECT text FROM messages WHERE id = ?").bind(u.id).first();
    list.unread.push({ from: u.sender, count: u.n, id: u.id, text: last.text });
  }
  const open = await connected(env, rows.results.filter((r) => r.accepted).map((r) => r.name));
  for (const r of rows.results) {
    if (r.ver) list.pictures[r.name] = r.ver;
    if (!r.accepted) (r.asker.toLowerCase() === me.toLowerCase() ? list.outgoing : list.incoming).push(r.name);
    else {
      // someone who chose to appear offline is shown as offline, with no game and no last seen time
      const hidden = r.status === "invisible";
      const online = !hidden && (open.has(r.name.toLowerCase()) || now() - r.online <= ONLINE);
      list.friends.push({ name: r.name, online, status: online && (r.status === "dnd" || r.status === "sleep") ? r.status : "", game: online ? r.game : "", via: online && r.game ? r.via : "", since: online && r.game ? r.since : 0, last: online || hidden ? 0 : r.online || r.seen });
    }
  }
  list.groups = await groupsFor(db, me);
  return reply(200, list);
}
const TRIES = 20; // per address, per ten minutes

const reply = (status, body) =>
  new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json", "cache-control": "no-store" } });
const fail = (status, message) => reply(status, { error: message });
const now = () => Math.floor(Date.now() / 1000);

const hex = (bytes) => [...new Uint8Array(bytes)].map((b) => b.toString(16).padStart(2, "0")).join("");
const sha = async (text) => hex(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text)));
const random = (size) => hex(crypto.getRandomValues(new Uint8Array(size)));

function same(a, b) {
  if (a.length !== b.length) return false;
  let different = 0;
  for (let i = 0; i < a.length; i++) different |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return different === 0;
}

const validName = (v) => typeof v === "string" && /^[A-Za-z0-9_.-]{3,24}$/.test(v);
const validKey = (v) => typeof v === "string" && /^[0-9a-f]{64}$/.test(v);
const validDevice = (v) => typeof v === "string" && /^[0-9a-f]{32}$/.test(v);
const validVersion = (v) => typeof v === "string" && /^[0-9.]{1,20}$/.test(v);

async function limited(db, who) {
  const since = now() - 600;
  await db.prepare("DELETE FROM tries WHERE at < ?").bind(since).run();
  const row = await db.prepare("SELECT COUNT(*) AS n FROM tries WHERE who = ? AND at >= ?").bind(who, since).first();
  if (row.n >= TRIES) return true;
  await db.prepare("INSERT INTO tries (who, at) VALUES (?, ?)").bind(who, now()).run();
  return false;
}

async function seen(db, device, version) {
  if (!validDevice(device) || !validVersion(version)) return;
  await db
    .prepare("INSERT INTO installs (device, version, first, seen) VALUES (?, ?, ?, ?) ON CONFLICT(device) DO UPDATE SET version = excluded.version, seen = excluded.seen")
    .bind(device, version, now(), now())
    .run();
}

async function session(db, name, admin) {
  const token = random(32);
  await db.prepare("INSERT INTO sessions (token, name, admin, created) VALUES (?, ?, ?, ?)").bind(await sha(token), name, admin ? 1 : 0, now()).run();
  return reply(200, { token, name, admin });
}

async function who(db, request) {
  // a browser cannot set headers on a live connection, so the phone site sends its sign-in as the protocol name
  const offered = request.headers.get("upgrade") === "websocket" ? (request.headers.get("sec-websocket-protocol") || "") : "";
  const token = (request.headers.get("authorization") || "").replace(/^Bearer /, "") || offered.replace(/^stx\./, "");
  if (!validKey(token)) return null;
  const hash = await sha(token);
  return (await db.prepare("SELECT token, name, admin FROM sessions WHERE token = ?").bind(hash).first()) || phoneSession(db, hash);
}

export default {
  async fetch(request, env) {
    const db = env.DB;
    const path = new URL(request.url).pathname;
    const address = request.headers.get("cf-connecting-ip") || "local";
    let body = {};
    if (request.method === "GET") {
      const page = ownerFile(path) || callFile(path) || webFile(path) || reviewFile(path);
      if (page) return page;
    }
    if (request.method === "POST") {
      const text = await request.text();
      if (text.length > (path === "/avatar" ? BIGGEST_PICTURE + 100 : path === "/report" ? 80000 : path === "/sync" ? 250000 : path === "/gift" ? 30000 : path === "/media" ? 600000 : path === "/call/signal" || path === "/room/signal" ? 25000 : path === "/reviews/send" ? 4000 : path === "/phone/games" ? 60000 : path === "/phone/art" ? 90000 : 2000)) return fail(413, "Too much data.");
      try { body = JSON.parse(text || "{}") || {}; } catch { return fail(400, "Bad request."); }
    }

    const adminName = (env.ADMIN_NAME || "").toLowerCase();

    if (request.method === "POST" && path === "/register") {
      const { name, key, device, version } = body;
      if (!validName(name)) return fail(400, "Usernames are 3 to 24 letters, numbers, dots, dashes or underscores.");
      if (!validKey(key) || !validDevice(device)) return fail(400, "Bad request.");
      if (await limited(db, address)) return fail(429, "Too many tries. Wait ten minutes.");
      const salt = random(16);
      const made = await db
        .prepare("INSERT INTO users (name, salt, hash, device, created, seen) VALUES (?, ?, ?, ?, ?, ?) ON CONFLICT(name) DO NOTHING")
        .bind(name, salt, await sha(salt + key), device, now(), now())
        .run();
      if (!made.meta.changes) return fail(409, "That username is taken.");
      await seen(db, device, version);
      return session(db, name, name.toLowerCase() === adminName);
    }

    if (request.method === "POST" && path === "/login") {
      const { name, key, device, version } = body;
      if (!validName(name) || !validKey(key) || !validDevice(device)) return fail(401, "Wrong username or password.");
      if (await limited(db, address)) return fail(429, "Too many tries. Wait ten minutes.");

      const user = await db.prepare("SELECT name, salt, hash, device FROM users WHERE name = ?").bind(name).first();
      if (!user || !same(user.hash, await sha(user.salt + key))) return fail(401, "Wrong username or password.");
      const admin = user.name.toLowerCase() === adminName;
      if (!admin && user.device && user.device !== device) return fail(403, "This account is already used on another PC. Ask the owner to reset it.");
      await db.prepare("UPDATE users SET device = ?, seen = ? WHERE name = ?").bind(device, now(), user.name).run();
      await seen(db, device, version);
      return session(db, user.name, admin);
    }

    // The owner's web page signs in here. Only the owner's name is accepted, so no one else's account is touched.
    if (request.method === "POST" && path === "/owner/login") {
      const { name, key } = body;
      if (await limited(db, address)) return fail(429, "Too many tries. Wait ten minutes.");
      if (!validName(name) || !validKey(key) || name.toLowerCase() !== adminName) return fail(401, "Wrong username or password.");
      const user = await db.prepare("SELECT name, salt, hash FROM users WHERE name = ?").bind(name).first();
      if (!user || !same(user.hash, await sha(user.salt + key))) return fail(401, "Wrong username or password.");
      return session(db, user.name, true);
    }

    if (path === "/call/state" || path === "/call/signal" || path === "/call/end") return callWindow(request, path, body, db);
    if (path.startsWith("/room/")) return roomWindow(request, path, body, db);

    if (request.method === "POST" && /^\/reviews\/(list|send|delete)$/.test(path)) return reviewApp(path, body, db);

    if (request.method === "POST" && path === "/phone/pair") {
      if (await limited(db, "pair:" + address)) return fail(429, "Too many tries. Wait ten minutes.");
      return pairPhone(db, body);
    }

    const me = await who(db, request);
    if (!me) return fail(401, "Please sign in again.");
    const origin = new URL(request.url).origin;
    // a linked phone gets chats, calls and launching, never the account itself
    if (me.phone && path !== "/live" && !phoneMay(request.method, path)) return fail(403, "Do that on your PC.");
    if (path === "/reviews/ticket" && request.method === "POST") return reviewTicket(db, me);
    if (path.startsWith("/phone/")) {
      const pcOnline = async (e, name) => !e.HUB || (await connected(e, [name])).has(name.toLowerCase());
      return phoneApp(request, path, body, db, me, env, friends, pcOnline, tell);
    }

    if (request.method === "POST" && path === "/ping") {
      await seen(db, body.device, body.version);
      if (!me.admin) await db.prepare("UPDATE users SET seen = ? WHERE name = ?").bind(now(), me.name).run();
      return reply(200, { name: me.name, admin: !!me.admin });
    }

    if (request.method === "POST" && path === "/logout") {
      await db.prepare("DELETE FROM sessions WHERE token = ?").bind(me.token).run();
      return reply(200, {});
    }

    if (request.method === "POST" && path === "/report") {
      const clean = (v, most) => (typeof v === "string" ? v.replace(/[\u0000-\u0008\u000b-\u001f\u007f]/g, "").slice(-most).trim() : "");
      const message = clean(body.message, 1000), log = clean(body.log, 30000);
      if (!message && !log) return fail(400, "There is nothing to send.");
      if (await limited(db, "report:" + me.name.toLowerCase())) return fail(429, "Too many reports. Wait ten minutes.");
      await db.prepare("INSERT INTO reports (name, at, version, message, log) VALUES (?, ?, ?, ?, ?)")
        .bind(me.name, now(), validVersion(body.version) ? body.version : "", message, log).run();
      // ten from each person and three hundred in all are kept
      await db.prepare("DELETE FROM reports WHERE name = ? AND id NOT IN (SELECT id FROM reports WHERE name = ? ORDER BY id DESC LIMIT 10)").bind(me.name, me.name).run();
      await db.prepare("DELETE FROM reports WHERE id NOT IN (SELECT id FROM reports ORDER BY id DESC LIMIT 300)").run();
      return reply(200, {});
    }

    // A copy of this person's controller profiles, for their own use.
    if (path === "/sync" && request.method === "POST") {
      const data = body.data;
      if (typeof data !== "string" || !data.startsWith("{") || data.length > 200000) return fail(400, "Those profiles cannot be saved.");
      await db.prepare("INSERT INTO sync (name, data, at) VALUES (?, ?, ?) ON CONFLICT(name) DO UPDATE SET data = excluded.data, at = excluded.at")
        .bind(me.name, data, now()).run();
      return reply(200, {});
    }
    if (path === "/sync" && request.method === "GET") {
      const row = await db.prepare("SELECT data, at FROM sync WHERE name = ?").bind(me.name).first();
      return row ? reply(200, row) : fail(404, "Nothing saved.");
    }

    // A controller profile sent to a friend. Only friends can send, and only the person it is for can read it.
    if (request.method === "POST" && path === "/gift") {
      const { to, data } = body;
      const label = typeof body.label === "string" ? body.label.replace(/[\u0000-\u001f\u007f<>]/g, "").trim().slice(0, 60) : "";
      if (!validName(to) || typeof data !== "string" || !data.startsWith("{") || data.length > 20000 || !label) return fail(400, "That profile cannot be sent.");
      const [low, high] = pair(me.name, to);
      const friend = await db.prepare("SELECT accepted FROM friends WHERE low = ? AND high = ?").bind(low, high).first();
      if (!friend || !friend.accepted) return fail(403, "You can only send to friends.");
      if (await limited(db, "gift:" + me.name.toLowerCase())) return fail(429, "Too many sent. Wait ten minutes.");
      await db.prepare("INSERT INTO gifts (sender, recipient, label, data, at) VALUES (?, ?, ?, ?, ?)").bind(me.name, to, label, data, now()).run();
      await tell(env, [to]);
      // three waiting from one person to another is plenty
      await db.prepare("DELETE FROM gifts WHERE sender = ? AND recipient = ? AND id NOT IN (SELECT id FROM gifts WHERE sender = ? AND recipient = ? ORDER BY id DESC LIMIT 3)")
        .bind(me.name, to, me.name, to).run();
      return reply(200, {});
    }
    if (request.method === "GET" && path === "/gift") {
      const row = await db.prepare("SELECT data FROM gifts WHERE id = ? AND recipient = ?").bind(Number(new URL(request.url).searchParams.get("id")) || 0, me.name).first();
      return row ? reply(200, row) : fail(404, "It is gone.");
    }
    if (request.method === "POST" && path === "/gift/done") {
      await db.prepare("DELETE FROM gifts WHERE id = ? AND recipient = ?").bind(Number(body.id) || 0, me.name).run();
      return reply(200, {});
    }

    // A picture sent in a chat: a small JPEG, kept for the people in that chat. Only the newest twenty from each person are kept.
    if (request.method === "POST" && path === "/media") {
      const { to, group, data } = body;
      if (typeof data !== "string" || data.length < 100 || data.length > 560000 || !/^[A-Za-z0-9+/=]+$/.test(data)) return fail(400, "That picture cannot be sent.");
      let target;
      if (group) {
        const id = Number(group) || 0;
        if (!id || !(await db.prepare("SELECT 1 FROM group_members WHERE grp = ? AND name = ?").bind(id, me.name).first())) return fail(404, "You are not in that group.");
        target = "#" + id;
      } else {
        if (!validName(to)) return fail(400, "That picture cannot be sent.");
        const [low, high] = pair(me.name, to);
        const friend = await db.prepare("SELECT accepted FROM friends WHERE low = ? AND high = ?").bind(low, high).first();
        if (!friend || !friend.accepted) return fail(403, "You can only send to friends.");
        target = to;
      }
      if (await limited(db, "media:" + me.name.toLowerCase())) return fail(429, "Too many pictures. Wait ten minutes.");
      const made = await db.prepare("INSERT INTO media (sender, target, data, at) VALUES (?, ?, ?, ?)").bind(me.name, target, data, now()).run();
      await db.prepare("DELETE FROM media WHERE sender = ? AND id NOT IN (SELECT id FROM media WHERE sender = ? ORDER BY id DESC LIMIT 20)").bind(me.name, me.name).run();
      return reply(200, { id: made.meta.last_row_id });
    }
    if (request.method === "GET" && path === "/media") {
      const row = await db.prepare("SELECT sender, target, data FROM media WHERE id = ?").bind(Number(new URL(request.url).searchParams.get("id")) || 0).first();
      if (!row) return fail(404, "That picture is gone.");
      let allowed = row.sender === me.name || row.target.toLowerCase() === me.name.toLowerCase();
      if (!allowed && row.target.startsWith("#")) allowed = !!(await db.prepare("SELECT 1 FROM group_members WHERE grp = ? AND name = ?").bind(Number(row.target.slice(1)), me.name).first());
      return allowed ? reply(200, { data: row.data }) : fail(404, "That picture is gone.");
    }

    // Messages between friends. They are kept so they can be read later, the newest hundred for each pair.
    // the open line: see hub.js
    if (path === "/live" && request.method === "GET") {
      if (!env.HUB || request.headers.get("upgrade") !== "websocket") return fail(426, "This needs a live connection.");
      return connect(env, me.name, request, !!me.phone);
    }

    if (path === "/ring" || path.startsWith("/call/")) {
      const result = await callApp(request, path, body, db, me, pair, validName);
      if (path === "/call/start" && result.ok) { await tell(env, [body.to], "ring"); await push(db, [body.to], origin, true); }
      return result;
    }

    if (path.startsWith("/group/")) {
      const result = await groupApp(request, path, body, db, me, pair, validName, tell, env);
      if (result.ok && request.method === "POST" && (path === "/group/message" || path === "/group/call")) {
        const others = (await db.prepare("SELECT name FROM group_members WHERE grp = ? AND name != ?").bind(Number(body.id) || 0, me.name).all()).results.map((r) => r.name);
        if (path === "/group/message") { await push(db, others, origin); if (me.phone) await tell(env, [me.name], "message"); }
        else await push(db, others, origin, true);
      }
      return result;
    }

    // "is typing...": nothing is stored, the other people's open apps are just told. The words are the sender's own choice.
    if (path === "/typing" && request.method === "POST") {
      const verb = (typeof body.verb === "string" ? body.verb.replace(/[\u0000-\u001f\u007f<>|]/g, "").trim().slice(0, 24) : "") || "typing";
      if (body.group) {
        const id = Number(body.group) || 0;
        const members = id ? (await db.prepare("SELECT name FROM group_members WHERE grp = ?").bind(id).all()).results.map((r) => r.name) : [];
        if (!members.some((n) => n.toLowerCase() === me.name.toLowerCase())) return fail(404, "You are not in that group.");
        await tell(env, members.filter((n) => n.toLowerCase() !== me.name.toLowerCase()), "typing|#" + id + "|" + me.name + "|" + verb);
      } else {
        if (!validName(body.to)) return fail(400, "Bad request.");
        const [low, high] = pair(me.name, body.to);
        const friend = await db.prepare("SELECT accepted FROM friends WHERE low = ? AND high = ?").bind(low, high).first();
        if (!friend || !friend.accepted) return fail(403, "You can only message friends.");
        await tell(env, [body.to], "typing|" + me.name + "|" + me.name + "|" + verb);
      }
      return reply(200, {});
    }

    // delete for everyone: only your own words, and the text is erased, not just hidden
    if (path === "/message/delete" && request.method === "POST") {
      const id = Number(body.id) || 0;
      if (!id) return fail(400, "Bad request.");
      if (body.group) {
        const grp = Number(body.group) || 0;
        await db.prepare("UPDATE group_messages SET text = '[deleted]' WHERE id = ? AND grp = ? AND sender = ?").bind(id, grp, me.name).run();
      } else {
        await db.prepare("UPDATE messages SET text = '[deleted]' WHERE id = ? AND sender = ?").bind(id, me.name).run();
      }
      return reply(200, {});
    }

    if (path === "/message" && request.method === "POST") {
      const { to } = body;
      const text = typeof body.text === "string" ? body.text.replace(/[\u0000-\u0009\u000b-\u001f\u007f]/g, "").trim().slice(0, 500) : "";
      if (!validName(to) || !text) return fail(400, "There is nothing to send.");
      const [low, high] = pair(me.name, to);
      const friend = await db.prepare("SELECT accepted FROM friends WHERE low = ? AND high = ?").bind(low, high).first();
      if (!friend || !friend.accepted) return fail(403, "You can only message friends.");
      const recent = await db.prepare("SELECT COUNT(*) AS n FROM messages WHERE sender = ? AND at >= ?").bind(me.name, now() - 60).first();
      if (recent.n >= 30) return fail(429, "Slow down a little.");
      await db.prepare("INSERT INTO messages (sender, recipient, text, at, seen) VALUES (?, ?, ?, ?, 0)").bind(me.name, to, text, now()).run();
      await tell(env, [to], "message");
      if (me.phone) await tell(env, [me.name], "message"); // so the PC shows what the phone said
      if (!/^\[(re|del):/.test(text)) await push(db, [to], origin);
      await db.prepare("DELETE FROM messages WHERE ((sender = ? AND recipient = ?) OR (sender = ? AND recipient = ?)) AND id NOT IN (SELECT id FROM messages WHERE (sender = ? AND recipient = ?) OR (sender = ? AND recipient = ?) ORDER BY id DESC LIMIT 100)")
        .bind(me.name, to, to, me.name, me.name, to, to, me.name).run();
      return reply(200, {});
    }
    if (path === "/messages" && request.method === "GET") {
      const query = new URL(request.url).searchParams;
      const other = query.get("with");
      if (!validName(other)) return fail(400, "Bad request.");
      const rows = await db.prepare("SELECT id, sender, text, at FROM messages WHERE ((sender = ? AND recipient = ?) OR (sender = ? AND recipient = ?)) AND id > ? ORDER BY id")
        .bind(me.name, other, other, me.name, Number(query.get("after")) || 0).all();
      await db.prepare("UPDATE messages SET seen = 1 WHERE sender = ? AND recipient = ? AND seen = 0").bind(other, me.name).run();
      return reply(200, { messages: rows.results.map((m) => ({ id: m.id, mine: m.sender.toLowerCase() === me.name.toLowerCase(), text: m.text, at: m.at })) });
    }

    if (request.method === "POST" && path === "/avatar") {
      const data = body.data;
      if (data === "") await db.prepare("DELETE FROM avatars WHERE name = ?").bind(me.name).run();
      else {
        if (typeof data !== "string" || data.length > BIGGEST_PICTURE || !/^\/9j\/[A-Za-z0-9+/]+={0,2}$/.test(data)) return fail(400, "That picture cannot be used.");
        if (await limited(db, "picture:" + me.name.toLowerCase())) return fail(429, "Too many changes. Wait ten minutes.");
        // the version is the time in milliseconds, so every change is a new one
        await db.prepare("INSERT INTO avatars (name, data, ver) VALUES (?, ?, ?) ON CONFLICT(name) DO UPDATE SET data = excluded.data, ver = excluded.ver")
          .bind(me.name, data, Date.now()).run();
      }
      return friends(db, me.name, env);
    }

    // Your own picture, or that of someone you are friends with or have a request with.
    if (request.method === "GET" && path === "/avatar") {
      const name = new URL(request.url).searchParams.get("name");
      if (!validName(name)) return fail(400, "Bad request.");
      const [low, high] = pair(me.name, name);
      const allowed = name.toLowerCase() === me.name.toLowerCase() || (await db.prepare("SELECT asker FROM friends WHERE low = ? AND high = ?").bind(low, high).first());
      const picture = allowed && (await db.prepare("SELECT data, ver FROM avatars WHERE name = ?").bind(name).first());
      return picture ? reply(200, picture) : fail(404, "No picture.");
    }

    if (request.method === "POST" && path === "/password") {
      const { key, newKey } = body;
      if (!validKey(key) || !validKey(newKey)) return fail(400, "Bad request.");
      if (await limited(db, "password:" + me.name.toLowerCase())) return fail(429, "Too many tries. Wait ten minutes.");
      const user = await db.prepare("SELECT salt, hash FROM users WHERE name = ?").bind(me.name).first();
      if (!user || !same(user.hash, await sha(user.salt + key))) return fail(403, "The current password is wrong.");
      const salt = random(16);
      await db.prepare("UPDATE users SET salt = ?, hash = ? WHERE name = ?").bind(salt, await sha(salt + newKey), me.name).run();
      await db.prepare("DELETE FROM sessions WHERE name = ? AND token != ?").bind(me.name, me.token).run();
      await unlinkAll(db, me.name);
      return reply(200, {});
    }

    // "I am here, playing this", answered with the friends list.
    if (request.method === "POST" && path === "/presence") {
      const game = typeof body.game === "string" ? body.game.replace(/[\u0000-\u001f\u007f<>]/g, "").trim().slice(0, 60) : "";
      const via = game && typeof body.via === "string" ? body.via.replace(/[\u0000-\u001f\u007f<>]/g, "").trim().slice(0, 30) : "";
      const status = ["dnd", "sleep", "invisible"].includes(body.status) ? body.status : "";
      const before = await db.prepare("SELECT game, status FROM users WHERE name = ?").bind(me.name).first();
      await db.prepare("UPDATE users SET since = CASE WHEN game = ? THEN since ELSE ? END, game = ?, via = ?, online = ?, status = ? WHERE name = ?").bind(game, game && body.fresh === true ? now() : 0, game, via, now(), status, me.name).run();
      if (before && (before.game !== game || before.status !== status)) {
        const mine = await db.prepare("SELECT CASE WHEN low = ? THEN high ELSE low END AS name FROM friends WHERE accepted = 1 AND (low = ? OR high = ?)").bind(me.name, me.name, me.name).all();
        await tell(env, mine.results.map((r) => r.name));
      }
      return friends(db, me.name, env);
    }

    if (request.method === "POST" && path.startsWith("/friends/")) {
      const other = body.name;
      if (!validName(other)) return fail(400, "No one has that username.");
      if (other.toLowerCase() === me.name.toLowerCase()) return fail(400, "That is you.");
      const [low, high] = pair(me.name, other);
      const row = await db.prepare("SELECT asker, accepted FROM friends WHERE low = ? AND high = ?").bind(low, high).first();
      const after = async () => {
        await tell(env, me.phone ? [other, me.name] : [other]);
        if (path === "/friends/request") await push(db, [other], origin);
        return friends(db, me.name, env);
      };

      if (path === "/friends/unblock") {
        await db.prepare("DELETE FROM blocks WHERE blocker = ? AND blocked = ?").bind(me.name, other).run();
        return friends(db, me.name, env);
      }
      // blocking, and reporting which also blocks
      if (path === "/friends/block" || path === "/friends/report") {
        if (!(await db.prepare("SELECT name FROM users WHERE name = ?").bind(other).first())) return fail(404, "No one has that username.");
        if (path === "/friends/report") {
          if (await limited(db, "flag:" + me.name.toLowerCase())) return fail(429, "Too many reports. Wait ten minutes.");
          const reason = typeof body.reason === "string" ? body.reason.replace(/[\u0000-\u0009\u000b-\u001f\u007f]/g, "").trim().slice(0, 500) : "";
          // what the owner needs to judge it: their picture and their latest messages to this person
          const picture = await db.prepare("SELECT data FROM avatars WHERE name = ?").bind(other).first();
          const said = await db.prepare("SELECT text FROM messages WHERE sender = ? AND recipient = ? ORDER BY id DESC LIMIT 20").bind(other, me.name).all();
          await db.prepare("INSERT INTO flags (reporter, about, reason, picture, messages, at) VALUES (?, ?, ?, ?, ?, ?)")
            .bind(me.name, other, reason, picture ? picture.data : "", said.results.reverse().map((m) => m.text).join("\n"), now()).run();
          await db.prepare("DELETE FROM flags WHERE id NOT IN (SELECT id FROM flags ORDER BY id DESC LIMIT 200)").run();
        }
        await db.prepare("INSERT OR IGNORE INTO blocks (blocker, blocked) VALUES (?, ?)").bind(me.name, other).run();
        await db.prepare("DELETE FROM friends WHERE low = ? AND high = ?").bind(low, high).run();
        for (const table of ["messages", "gifts"])
          await db.prepare("DELETE FROM " + table + " WHERE (sender = ? AND recipient = ?) OR (sender = ? AND recipient = ?)").bind(me.name, other, other, me.name).run();
        await db.prepare("UPDATE calls SET ended = 1 WHERE (caller = ? AND callee = ?) OR (caller = ? AND callee = ?)").bind(me.name, other, other, me.name).run();
        return after();
      }

      if (path === "/friends/remove") {
        await db.prepare("DELETE FROM friends WHERE low = ? AND high = ?").bind(low, high).run();
        await db.prepare("DELETE FROM gifts WHERE (sender = ? AND recipient = ?) OR (sender = ? AND recipient = ?)").bind(me.name, other, other, me.name).run();
        await db.prepare("DELETE FROM messages WHERE (sender = ? AND recipient = ?) OR (sender = ? AND recipient = ?)").bind(me.name, other, other, me.name).run();
        return after();
      }
      if (path === "/friends/accept") {
        if (!row || row.accepted || row.asker.toLowerCase() === me.name.toLowerCase()) return fail(400, "There is no request from them.");
        await db.prepare("UPDATE friends SET accepted = 1 WHERE low = ? AND high = ?").bind(low, high).run();
        return after();
      }
      if (path === "/friends/request") {
        if (await limited(db, "friend:" + me.name.toLowerCase())) return fail(429, "Too many requests. Wait ten minutes.");
        if (!(await db.prepare("SELECT name FROM users WHERE name = ?").bind(other).first())) return fail(404, "No one has that username.");
        if (await db.prepare("SELECT blocker FROM blocks WHERE blocker = ? AND blocked = ?").bind(me.name, other).first()) return fail(409, "You have blocked them. Unblock them first.");
        // someone who has been blocked is not told: it looks sent, and nothing arrives
        if (await db.prepare("SELECT blocker FROM blocks WHERE blocker = ? AND blocked = ?").bind(other, me.name).first()) return friends(db, me.name, env);
        if (row) {
          if (row.accepted) return fail(409, "You are already friends.");
          if (row.asker.toLowerCase() === me.name.toLowerCase()) return fail(409, "You already asked them.");
          await db.prepare("UPDATE friends SET accepted = 1 WHERE low = ? AND high = ?").bind(low, high).run(); // they had asked you
          return after();
        }
        const mine = await db.prepare("SELECT COUNT(*) AS n FROM friends WHERE low = ? OR high = ?").bind(me.name, me.name).first();
        if (mine.n >= MOST_FRIENDS) return fail(409, "Your friends list is full.");
        await db.prepare("INSERT INTO friends (low, high, asker, accepted) VALUES (?, ?, ?, 0)").bind(low, high, me.name).run();
        return after();
      }
      return fail(404, "Not found.");
    }

    if (!me.admin) return fail(403, "Only the owner can do that.");

    if (request.method === "GET" && path === "/admin/reports") {
      const rows = await db.prepare("SELECT id, name, at, version, message, log FROM reports ORDER BY id DESC LIMIT 100").all();
      return reply(200, { reports: rows.results });
    }
    if (request.method === "POST" && path === "/admin/report-delete") {
      await db.prepare("DELETE FROM reports WHERE id = ?").bind(Number(body.id) || 0).run();
      return reply(200, {});
    }

    if (request.method === "GET" && path === "/admin/flags") {
      const rows = await db.prepare("SELECT id, reporter, about, reason, picture, messages, at FROM flags ORDER BY id DESC LIMIT 50").all();
      return reply(200, { flags: rows.results });
    }
    if (request.method === "POST" && path === "/admin/flag-done") {
      await db.prepare("DELETE FROM flags WHERE id = ?").bind(Number(body.id) || 0).run();
      return reply(200, {});
    }
    if (request.method === "POST" && path === "/admin/remove-picture") {
      if (!validName(body.name)) return fail(400, "Bad request.");
      await db.prepare("DELETE FROM avatars WHERE name = ?").bind(body.name).run();
      return reply(200, {});
    }

    // Where the Support button goes. Only the two tip sites are accepted, so it can never be pointed anywhere else.
    if (request.method === "POST" && path === "/admin/support") {
      const url = typeof body.url === "string" ? body.url.trim() : "";
      if (url && !/^https:\/\/(ko-fi\.com|www\.buymeacoffee\.com|buymeacoffee\.com)\/[A-Za-z0-9_.-]{1,60}\/?$/.test(url)) return fail(400, "Use your Ko-fi or Buy Me a Coffee page, like https://ko-fi.com/yourname");
      if (!url) await db.prepare("DELETE FROM settings WHERE key = 'support'").run();
      else await db.prepare("INSERT INTO settings (key, value) VALUES ('support', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value").bind(url).run();
      return reply(200, {});
    }
    if (request.method === "POST" && path === "/admin/supporter") {
      if (!validName(body.name)) return fail(400, "Bad request.");
      if (body.on === true) await db.prepare("INSERT OR IGNORE INTO supporters (name) VALUES (?)").bind(body.name).run();
      else await db.prepare("DELETE FROM supporters WHERE name = ?").bind(body.name).run();
      await tell(env, [body.name]);
      return reply(200, {});
    }

    if (request.method === "POST" && path === "/admin/badge") {
      const text = typeof body.text === "string" ? body.text.replace(/[\u0000-\u001f\u007f<>]/g, "").trim().slice(0, 20) : "";
      if (!text || !/^#[0-9A-Fa-f]{6}$/.test(body.color)) return fail(400, "Type the badge's text and choose a colour.");
      if ((await db.prepare("SELECT COUNT(*) AS n FROM badges").first()).n >= 30) return fail(400, "Delete a badge first. There can be 30.");
      await db.prepare("INSERT INTO badges (text, color) VALUES (?, ?)").bind(text, body.color.toUpperCase()).run();
      return reply(200, {});
    }
    if (request.method === "POST" && path === "/admin/badge-give") {
      const id = Number(body.id) || 0;
      if (!validName(body.name) || !(await db.prepare("SELECT 1 FROM badges WHERE id = ?").bind(id).first())) return fail(400, "Bad request.");
      if (body.on === true) await db.prepare("INSERT OR IGNORE INTO badge_holders (badge, name) VALUES (?, ?)").bind(id, body.name).run();
      else await db.prepare("DELETE FROM badge_holders WHERE badge = ? AND name = ?").bind(id, body.name).run();
      await tell(env, [body.name]);
      return reply(200, {});
    }
    if (request.method === "POST" && path === "/admin/badge-delete") {
      const id = Number(body.id) || 0;
      await db.prepare("DELETE FROM badge_holders WHERE badge = ?").bind(id).run();
      await db.prepare("DELETE FROM badges WHERE id = ?").bind(id).run();
      return reply(200, {});
    }

    if (request.method === "GET" && path === "/admin/stats") {
      const one = async (sql, ...values) => (await db.prepare(sql).bind(...values).first()).n;
      const users = await db.prepare("SELECT name, created, seen, device != '' AS linked FROM users ORDER BY created DESC LIMIT 500").all();
      return reply(200, {
        installs: await one("SELECT COUNT(*) AS n FROM installs"),
        activeToday: await one("SELECT COUNT(*) AS n FROM installs WHERE seen >= ?", now() - DAY),
        activeWeek: await one("SELECT COUNT(*) AS n FROM installs WHERE seen >= ?", now() - 7 * DAY),
        accounts: await one("SELECT COUNT(*) AS n FROM users"),
        users: users.results,
        supporters: (await db.prepare("SELECT name FROM supporters").all()).results.map((s) => s.name),
        badges: (await db.prepare("SELECT id, text, color FROM badges ORDER BY id").all()).results,
        holders: (await db.prepare("SELECT badge, name FROM badge_holders").all()).results,
        support: (await db.prepare("SELECT value FROM settings WHERE key = 'support'").first())?.value || "",
      });
    }

    if (request.method === "POST" && (path === "/admin/reset" || path === "/admin/delete")) {
      if (!validName(body.name)) return fail(400, "Bad request.");
      if (path === "/admin/delete") {
        await db.prepare("DELETE FROM users WHERE name = ?").bind(body.name).run();
        await db.prepare("DELETE FROM friends WHERE low = ? OR high = ?").bind(body.name, body.name).run();
        await db.prepare("DELETE FROM group_members WHERE name = ?").bind(body.name).run();
        await db.prepare("DELETE FROM avatars WHERE name = ?").bind(body.name).run();
        await db.prepare("DELETE FROM reports WHERE name = ?").bind(body.name).run();
        await db.prepare("DELETE FROM sync WHERE name = ?").bind(body.name).run();
        await db.prepare("DELETE FROM gifts WHERE sender = ? OR recipient = ?").bind(body.name, body.name).run();
        await db.prepare("DELETE FROM messages WHERE sender = ? OR recipient = ?").bind(body.name, body.name).run();
        await db.prepare("DELETE FROM calls WHERE caller = ? OR callee = ?").bind(body.name, body.name).run();
        await db.prepare("DELETE FROM blocks WHERE blocker = ? OR blocked = ?").bind(body.name, body.name).run();
        await db.prepare("DELETE FROM supporters WHERE name = ?").bind(body.name).run();
        await db.prepare("DELETE FROM badge_holders WHERE name = ?").bind(body.name).run();
        await db.prepare("DELETE FROM flags WHERE reporter = ? OR about = ?").bind(body.name, body.name).run();
      }
      else await db.prepare("UPDATE users SET device = '' WHERE name = ?").bind(body.name).run();
      await db.prepare("DELETE FROM sessions WHERE name = ? AND admin = 0").bind(body.name).run();
      await unlinkAll(db, body.name);
      return reply(200, {});
    }

    // A temporary password for someone who forgot theirs. The owner's app makes it up and sends only its hash.
    if (request.method === "POST" && path === "/admin/password") {
      const { name, key } = body;
      if (!validName(name) || !validKey(key)) return fail(400, "Bad request.");
      if (name.toLowerCase() === me.name.toLowerCase()) return fail(400, "Change your own password on the System page.");
      const salt = random(16);
      const changed = await db.prepare("UPDATE users SET salt = ?, hash = ? WHERE name = ?").bind(salt, await sha(salt + key), name).run();
      if (!changed.meta.changes) return fail(404, "No one has that username.");
      await db.prepare("DELETE FROM sessions WHERE name = ? AND admin = 0").bind(name).run();
      await unlinkAll(db, name);
      for (const table of ["launch_lists", "phone_art", "reviews", "review_tickets"]) await db.prepare("DELETE FROM " + table + " WHERE name = ?").bind(name).run();
      return reply(200, {});
    }

    return fail(404, "Not found.");
  },
};
