// The phone website's side of the service: linking a phone with a one-time code from the PC,
// starting games on that PC, and notifications.

const CODE_LIVES = 120; // seconds
const LETTERS = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // none that look alike
const MOST_PHONES = 5;

const reply = (status, body) =>
  new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json", "cache-control": "no-store" } });
const fail = (status, message) => reply(status, { error: message });
const now = () => Math.floor(Date.now() / 1000);
const hex = (bytes) => [...new Uint8Array(bytes)].map((b) => b.toString(16).padStart(2, "0")).join("");
const sha = async (text) => hex(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text)));
const clean = (v, most) => (typeof v === "string" ? v.replace(/[\u0000-\u001f\u007f<>]/g, "").trim().slice(0, most) : "");

// What a linked phone may do. Anything else (passwords, profiles, reports, the owner's pages) is the PC's alone.
const PHONE_MAY = [
  /^\/(friends\/(request|accept|remove)|message|messages|message\/delete|typing|ring|media)$/,
  /^\/call\/(start|answer|decline)$/,
  /^\/group\/(message|messages|call)$/,
  /^\/phone\/(friends|games|art|launch|push|pending|key|logout|remote)$/,
];
export const phoneMay = (method, path) => (path === "/avatar" ? method === "GET" : PHONE_MAY.some((r) => r.test(path)));

export async function phoneSession(db, hash) {
  const row = await db.prepare("SELECT token, name FROM phones WHERE token = ?").bind(hash).first();
  return row ? { token: row.token, name: row.name, admin: 0, phone: true } : null;
}

export async function unlinkAll(db, name) {
  for (const table of ["phones", "phone_codes", "phone_push", "launches", "remote_signal"])
    await db.prepare("DELETE FROM " + table + " WHERE name = ?").bind(name).run();
}

// The phone, not yet signed in, trades the code for its own sign-in.
export async function pair(db, body) {
  const code = typeof body.code === "string" ? body.code.toUpperCase().replace(/[^A-Z0-9]/g, "") : "";
  if (code.length !== 8) return fail(400, "That code is not right.");
  const row = await db.prepare("SELECT name, at FROM phone_codes WHERE code = ?").bind(await sha(code)).first();
  if (!row || row.at < now() - CODE_LIVES) return fail(401, "That code has run out. Make a new one on your PC.");
  // used once
  await db.prepare("DELETE FROM phone_codes WHERE name = ?").bind(row.name).run();
  const token = hex(crypto.getRandomValues(new Uint8Array(32)));
  await db.prepare("INSERT INTO phones (token, name, label, created) VALUES (?, ?, ?, ?)").bind(await sha(token), row.name, clean(body.label, 30) || "Phone", now()).run();
  await db.prepare("DELETE FROM phones WHERE name = ? AND token NOT IN (SELECT token FROM phones WHERE name = ? ORDER BY created DESC LIMIT ?)").bind(row.name, row.name, MOST_PHONES).run();
  return reply(200, { token, name: row.name });
}

// Signed-in requests under /phone/. "friends" and "pcOnline" are handed in by the worker.
export async function phoneApp(request, path, body, db, me, env, friends, pcOnline, tell) {
  const post = request.method === "POST";

  if (me.phone) {
    if (path === "/phone/friends") return friends(db, me.name, env);
    if (path === "/phone/remote" && post) {
      if (typeof body.offer !== "string" || !body.offer.startsWith("v=0") || body.offer.length > 20000) return fail(400, "That did not work.");
      if (!(await pcOnline(env, me.name))) return fail(409, "Your PC isn't on, or STXCORE isn't running.");
      await db.prepare("INSERT INTO remote_signal (name, token, offer, answer, at) VALUES (?, ?, ?, '', ?) ON CONFLICT(name) DO UPDATE SET token = excluded.token, offer = excluded.offer, answer = '', at = excluded.at")
        .bind(me.name, me.token, body.offer, now()).run();
      await tell(env, [me.name], "remote");
      return reply(200, {});
    }
    if (path === "/phone/remote" && !post) {
      const row = await db.prepare("SELECT answer FROM remote_signal WHERE name = ? AND token = ?").bind(me.name, me.token).first();
      return reply(200, { answer: row ? row.answer : "" });
    }
    if (path === "/phone/logout" && post) {
      await db.prepare("DELETE FROM phones WHERE token = ?").bind(me.token).run();
      await db.prepare("DELETE FROM phone_push WHERE token = ?").bind(me.token).run();
      return reply(200, {});
    }
    if (path === "/phone/games" && !post) {
      const row = await db.prepare("SELECT games FROM launch_lists WHERE name = ?").bind(me.name).first();
      const art = await artVersions(db, me.name);
      const games = (row ? JSON.parse(row.games) : []).map((g) => ({ ...g, art: art[g.key] || "" }));
      return reply(200, { games, pc: await pcOnline(env, me.name) });
    }
    if (path === "/phone/art" && !post) {
      const row = await db.prepare("SELECT data FROM phone_art WHERE name = ? AND game = ?").bind(me.name, new URL(request.url).searchParams.get("key") || "").first();
      return row ? reply(200, { data: row.data }) : fail(404, "No picture.");
    }
    if (path === "/phone/launch" && post) {
      const row = await db.prepare("SELECT games FROM launch_lists WHERE name = ?").bind(me.name).first();
      const game = (row ? JSON.parse(row.games) : []).find((g) => g.key === body.key);
      if (!game) return fail(404, "That game is not on your PC's list.");
      if (!(await pcOnline(env, me.name))) return fail(409, "Your PC isn't on, or STXCORE isn't running.");
      await db.prepare("INSERT INTO launches (name, game, at) VALUES (?, ?, ?) ON CONFLICT(name) DO UPDATE SET game = excluded.game, at = excluded.at").bind(me.name, game.key, now()).run();
      await tell(env, [me.name], "launch");
      return reply(200, {});
    }
    if (path === "/phone/key" && !post) return reply(200, { key: (await vapid(db)).publicKey });
    if (path === "/phone/push" && post) {
      if (!pushAddress(body.endpoint)) return fail(400, "Notifications can't be set up on this browser.");
      await db.prepare("INSERT INTO phone_push (token, name, endpoint) VALUES (?, ?, ?) ON CONFLICT(token) DO UPDATE SET endpoint = excluded.endpoint").bind(me.token, me.name, body.endpoint).run();
      return reply(200, {});
    }
    if (path === "/phone/pending" && !post) return pending(db, me.name);
    return fail(404, "Not found.");
  }

  // from the PC app
  if (path === "/phone/remote/offer" && !post) {
    const row = await db.prepare("SELECT offer, at FROM remote_signal WHERE name = ? AND answer = ''").bind(me.name).first();
    return reply(200, { offer: row && row.at >= now() - 60 ? row.offer : "" });
  }
  if (path === "/phone/remote/answer" && post) {
    // either the PC's half of the introduction, or a short reason it said no
    if (typeof body.answer !== "string" || !/^(v=0|no:)/.test(body.answer) || body.answer.length > 20000) return fail(400, "That did not work.");
    await db.prepare("UPDATE remote_signal SET answer = ? WHERE name = ?").bind(body.answer, me.name).run();
    return reply(200, {});
  }
  if (path === "/phone/code" && post) {
    const code = [...crypto.getRandomValues(new Uint8Array(8))].map((b) => LETTERS[b % LETTERS.length]).join("");
    await db.prepare("INSERT INTO phone_codes (name, code, at) VALUES (?, ?, ?) ON CONFLICT(name) DO UPDATE SET code = excluded.code, at = excluded.at").bind(me.name, await sha(code), now()).run();
    return reply(200, { code, seconds: CODE_LIVES });
  }
  if (path === "/phone/list" && !post) {
    const rows = await db.prepare("SELECT label, created FROM phones WHERE name = ? ORDER BY created DESC").bind(me.name).all();
    return reply(200, { phones: rows.results });
  }
  if (path === "/phone/unlink" && post) {
    await unlinkAll(db, me.name);
    return reply(200, {});
  }
  if (path === "/phone/games" && post) {
    const games = (Array.isArray(body.games) ? body.games : []).slice(0, 200)
      .map((g) => ({ key: clean(g?.key, 120), title: clean(g?.title, 80) })).filter((g) => g.key && g.title);
    await db.prepare("INSERT INTO launch_lists (name, games) VALUES (?, ?) ON CONFLICT(name) DO UPDATE SET games = excluded.games").bind(me.name, JSON.stringify(games)).run();
    // covers of games no longer on the list are dropped; the PC is told which ones it need not send again
    const keys = new Set(games.map((g) => g.key));
    const art = await artVersions(db, me.name);
    for (const game of Object.keys(art))
      if (!keys.has(game)) { await db.prepare("DELETE FROM phone_art WHERE name = ? AND game = ?").bind(me.name, game).run(); delete art[game]; }
    return reply(200, { art });
  }
  if (path === "/phone/art" && post) {
    const row = await db.prepare("SELECT games FROM launch_lists WHERE name = ?").bind(me.name).first();
    if (!(row ? JSON.parse(row.games) : []).some((g) => g.key === body.key)) return fail(404, "Not on the list.");
    // a small JPEG and nothing else
    if (typeof body.data !== "string" || body.data.length > 80000 || !/^\/9j\/[A-Za-z0-9+\/]+=*$/.test(body.data)) return fail(400, "That picture can't be used.");
    await db.prepare("INSERT INTO phone_art (name, game, v, data) VALUES (?, ?, ?, ?) ON CONFLICT(name, game) DO UPDATE SET v = excluded.v, data = excluded.data")
      .bind(me.name, body.key, clean(body.v, 20), body.data).run();
    return reply(200, {});
  }
  if (path === "/phone/launch" && !post) {
    const row = await db.prepare("SELECT game, at FROM launches WHERE name = ?").bind(me.name).first();
    await db.prepare("DELETE FROM launches WHERE name = ?").bind(me.name).run();
    // an old request is dropped, so a PC switched on tomorrow doesn't start a game by surprise
    return reply(200, { game: row && row.at >= now() - 60 ? row.game : "" });
  }
  return fail(404, "Not found.");
}

async function artVersions(db, name) {
  const rows = await db.prepare("SELECT game, v FROM phone_art WHERE name = ?").bind(name).all();
  return Object.fromEntries(rows.results.map((r) => [r.game, r.v]));
}

// ------------------------------------------------------------ notifications

async function pending(db, me) {
  const lines = [];
  const call = await db.prepare("SELECT caller FROM calls WHERE callee = ? AND answered = 0 AND ended = 0 AND at >= ? ORDER BY id DESC LIMIT 1").bind(me, now() - 45).first();
  if (call) lines.push(call.caller + " is calling you");
  const unread = await db.prepare("SELECT sender, COUNT(*) AS n, MAX(id) AS id FROM messages WHERE recipient = ? AND seen = 0 GROUP BY sender ORDER BY id DESC LIMIT 3").bind(me).all();
  for (const u of unread.results) {
    const text = (await db.prepare("SELECT text FROM messages WHERE id = ?").bind(u.id).first()).text;
    lines.push(u.sender + ": " + (/^\[img:\d+\]$/.test(text) ? "Sent a picture" : /^\[(re|del):/.test(text) ? "Reacted to a message" : text.slice(0, 80)));
  }
  const groups = await db.prepare("SELECT g.name FROM group_members m JOIN chat_groups g ON g.id = m.grp WHERE m.name = ? AND EXISTS (SELECT 1 FROM group_messages x WHERE x.grp = g.id AND x.id > m.read AND x.sender != ?) LIMIT 3").bind(me, me).all();
  for (const g of groups.results) lines.push("New messages in " + g.name);
  const asks = await db.prepare("SELECT asker FROM friends WHERE accepted = 0 AND asker != ? AND (low = ? OR high = ?) LIMIT 2").bind(me, me, me).all();
  for (const a of asks.results) lines.push(a.asker + " sent you a friend request");
  return reply(200, { lines, call: !!call });
}

// Only the browser makers' own push services are ever sent to.
export function pushAddress(endpoint) {
  if (typeof endpoint !== "string" || endpoint.length > 1000) return false;
  try {
    const url = new URL(endpoint);
    return url.protocol === "https:" && !url.port && /(^|\.)(fcm\.googleapis\.com|push\.apple\.com|push\.services\.mozilla\.com|notify\.windows\.com)$/.test(url.hostname);
  } catch { return false; }
}

const b64 = (bytes) => btoa(String.fromCharCode(...new Uint8Array(bytes))).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");

// The key pair that proves a notification is from this service; made the first time it is needed.
async function vapid(db) {
  let row = await db.prepare("SELECT value FROM settings WHERE key = 'vapid'").first();
  if (!row) {
    const pair = await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, true, ["sign", "verify"]);
    const made = { privateKey: await crypto.subtle.exportKey("jwk", pair.privateKey), publicKey: b64(await crypto.subtle.exportKey("raw", pair.publicKey)) };
    await db.prepare("INSERT OR IGNORE INTO settings (key, value) VALUES ('vapid', ?)").bind(JSON.stringify(made)).run();
    row = await db.prepare("SELECT value FROM settings WHERE key = 'vapid'").first();
  }
  return JSON.parse(row.value);
}

/** Wakes the phones of these people. The notification says nothing itself: the phone then asks what is waiting. */
export async function push(db, names, origin, urgent = false) {
  try {
    for (const name of names) {
      const phones = await db.prepare("SELECT token, endpoint FROM phone_push WHERE name = ?").bind(name).all();
      if (!phones.results.length) continue;
      const status = (await db.prepare("SELECT status FROM users WHERE name = ?").bind(name).first())?.status;
      if (status === "dnd" || status === "sleep") continue;
      const keys = await vapid(db);
      const signer = await crypto.subtle.importKey("jwk", keys.privateKey, { name: "ECDSA", namedCurve: "P-256" }, false, ["sign"]);
      const text = (o) => b64(new TextEncoder().encode(JSON.stringify(o)));
      for (const phone of phones.results) {
        const head = text({ typ: "JWT", alg: "ES256" }) + "." + text({ aud: new URL(phone.endpoint).origin, exp: now() + 43200, sub: origin });
        const signature = await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" }, signer, new TextEncoder().encode(head));
        const sent = await fetch(phone.endpoint, {
          method: "POST",
          headers: { authorization: "vapid t=" + head + "." + b64(signature) + ", k=" + keys.publicKey, ttl: urgent ? "45" : "86400", urgency: urgent ? "high" : "normal" },
        });
        if (sent.status === 404 || sent.status === 410) await db.prepare("DELETE FROM phone_push WHERE token = ?").bind(phone.token).run();
      }
    }
  } catch { /* a missed notification must never stop the message itself */ }
}
