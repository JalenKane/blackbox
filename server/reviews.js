// Reviews: anyone may read them at /reviews. Writing takes a short-lived link made by the STXCORE app,
// so each review belongs to a real account, one each.

const HOUR = 3600;
const reply = (status, body) =>
  new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json", "cache-control": "no-store" } });
const fail = (status, message) => reply(status, { error: message });
const now = () => Math.floor(Date.now() / 1000);
const hex = (bytes) => [...new Uint8Array(bytes)].map((b) => b.toString(16).padStart(2, "0")).join("");
const sha = async (text) => hex(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text)));

export async function reviewTicket(db, me) {
  const ticket = hex(crypto.getRandomValues(new Uint8Array(24)));
  await db.prepare("DELETE FROM review_tickets WHERE name = ? OR at < ?").bind(me.name, now() - HOUR).run();
  await db.prepare("INSERT INTO review_tickets (token, name, admin, at) VALUES (?, ?, ?, ?)").bind(await sha(ticket), me.name, me.admin ? 1 : 0, now()).run();
  return reply(200, { ticket });
}

async function holder(db, ticket) {
  if (typeof ticket !== "string" || !/^[0-9a-f]{48}$/.test(ticket)) return null;
  const row = await db.prepare("SELECT name, admin, at FROM review_tickets WHERE token = ?").bind(await sha(ticket)).first();
  return row && row.at >= now() - HOUR ? row : null;
}

// everything here is public apart from what the ticket allows
export async function reviewApp(path, body, db) {
  if (path === "/reviews/list") {
    const rows = (await db.prepare("SELECT name, stars, text, at FROM reviews ORDER BY at DESC LIMIT 200").bind().all()).results;
    const all = await db.prepare("SELECT COUNT(*) AS n, AVG(stars) AS a FROM reviews").bind().first();
    const who = await holder(db, body.ticket);
    return reply(200, { count: all.n, average: all.a || 0, reviews: rows, you: who ? who.name : "", admin: !!who?.admin });
  }
  const who = await holder(db, body.ticket);
  if (!who) return fail(401, "Press Reviews in the STXCORE app again to get a fresh link.");
  if (path === "/reviews/send") {
    const stars = Number(body.stars);
    const text = typeof body.text === "string" ? body.text.replace(/[\u0000-\u0009\u000b-\u001f\u007f]/g, "").replace(/\n{3,}/g, "\n\n").trim() : "";
    if (!Number.isInteger(stars) || stars < 1 || stars > 5) return fail(400, "Pick 1 to 5 stars.");
    if (text.length < 3 || text.length > 500) return fail(400, "Write between 3 and 500 characters.");
    await db.prepare("INSERT INTO reviews (name, stars, text, at) VALUES (?, ?, ?, ?) ON CONFLICT(name) DO UPDATE SET stars = excluded.stars, text = excluded.text, at = excluded.at")
      .bind(who.name, stars, text, now()).run();
    return reply(200, {});
  }
  if (path === "/reviews/delete") {
    const name = typeof body.name === "string" ? body.name : "";
    if (!who.admin && name.toLowerCase() !== who.name.toLowerCase()) return fail(403, "That isn't your review.");
    await db.prepare("DELETE FROM reviews WHERE name = ?").bind(name).run();
    return reply(200, {});
  }
  return fail(404, "Not found.");
}

// ------------------------------------------------------------ the page

const html = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<link rel="stylesheet" href="/reviews.css">
<title>STXCORE reviews</title>
</head>
<body>
<main>
<header><h1>STXCORE reviews</h1><a href="https://stxcore-app.github.io/">Website</a></header>
<p id="score" class="dim">Loading...</p>
<section id="write"></section>
<section id="list"></section>
</main>
<script src="/reviews-page.js"></script>
</body>
</html>`;

const css = `
* { box-sizing:border-box; margin:0; padding:0; }
body { background:radial-gradient(120% 70% at 80% -10%, #1C1440, #0E0B1C 55%, #08070E) fixed; min-height:100vh; color:#F2F4F8; font:16px/1.5 system-ui, -apple-system, "Segoe UI", sans-serif; }
main { max-width:640px; margin:0 auto; padding:28px 18px 48px; display:flex; flex-direction:column; gap:16px; }
header { display:flex; align-items:center; justify-content:space-between; gap:12px; }
h1 { font-size:28px; }
a { color:#B7A9FF; }
section { display:flex; flex-direction:column; gap:12px; }
.dim { color:#9A95B5; }
.card { background:linear-gradient(#191430,#110E20); border:1px solid #2A2446; border-radius:18px; padding:16px; display:flex; flex-direction:column; gap:10px; }
.top { display:flex; justify-content:space-between; gap:12px; flex-wrap:wrap; }
.stars { color:#FFC947; letter-spacing:2px; }
.text { white-space:pre-wrap; overflow-wrap:anywhere; }
.pick { display:flex; gap:6px; }
.pick button { font-size:28px; padding:0 6px; background:none; border:0; color:#4A4470; }
.pick button.on { color:#FFC947; }
textarea { font:inherit; color:#F2F4F8; background:#161228; border:1px solid #2A2446; border-radius:12px; padding:12px; min-height:110px; width:100%; resize:vertical; outline:none; }
textarea:focus { border-color:#8B7BFF; }
button { font:inherit; font-weight:600; cursor:pointer; color:#E2DFF2; background:#1D1833; border:1px solid #332C54; border-radius:12px; padding:10px 16px; }
button.go { background:linear-gradient(135deg,#6E7BFF,#9A6BFF); border-color:transparent; color:#fff; align-self:flex-start; }
`;

const script = `"use strict";
const found = /^#t=([0-9a-f]{48})$/.exec(location.hash);
if (found) { sessionStorage.setItem("ticket", found[1]); history.replaceState(null, "", "/reviews"); }
const ticket = sessionStorage.getItem("ticket") || "";
const el = (tag, props = {}, ...kids) => {
  const e = Object.assign(document.createElement(tag), props);
  e.append(...kids.filter(Boolean));
  return e;
};
const stars = (n) => "\\u2605".repeat(n) + "\\u2606".repeat(5 - n);
async function post(path, body) {
  const response = await fetch(path, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify({ ticket, ...body }) });
  const data = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(data.error || "That did not work.");
  return data;
}

function writeBox(mine) {
  let chosen = mine ? mine.stars : 0;
  const pick = el("div", { className: "pick" });
  const paint = () => [...pick.children].forEach((b, i) => b.classList.toggle("on", i < chosen));
  for (let i = 1; i <= 5; i++) pick.append(el("button", { type: "button", textContent: "\\u2605", ariaLabel: i + " stars", onclick: () => { chosen = i; paint(); } }));
  paint();
  const text = el("textarea", { maxLength: 500, placeholder: "What do you think of STXCORE?", value: mine ? mine.text : "" });
  const note = el("p", { className: "dim", textContent: "Your username is shown with your review." });
  const send = el("button", { className: "go", textContent: mine ? "Update review" : "Post review", onclick: async () => {
    try { await post("/reviews/send", { stars: chosen, text: text.value }); await load(); }
    catch (e) { note.textContent = e.message; }
  } });
  return el("div", { className: "card" }, el("b", { textContent: mine ? "Your review" : "Leave a review" }), pick, text, send, note);
}

async function load() {
  try {
    const got = await post("/reviews/list", {});
    document.getElementById("score").textContent = got.count
      ? got.average.toFixed(1) + " out of 5 from " + got.count + (got.count === 1 ? " review" : " reviews")
      : "No reviews yet.";
    const mine = got.reviews.find((r) => r.name.toLowerCase() === got.you.toLowerCase());
    document.getElementById("write").replaceChildren(got.you ? writeBox(mine)
      : el("div", { className: "card" }, el("b", { textContent: "Want to leave a review?" }),
          el("p", { className: "dim", textContent: "Open STXCORE on your PC and press the Reviews button. It brings you back here, signed in." })));
    document.getElementById("list").replaceChildren(...got.reviews.map((r) => el("div", { className: "card" },
      el("div", { className: "top" }, el("b", { textContent: r.name }), el("span", { className: "stars", textContent: stars(r.stars) })),
      el("p", { className: "text", textContent: r.text }),
      el("div", { className: "top" }, el("small", { className: "dim", textContent: new Date(r.at * 1000).toLocaleDateString() }),
        (got.admin || r === mine) && el("button", { textContent: "Delete", onclick: async () => {
          if (!confirm("Delete this review?")) return;
          try { await post("/reviews/delete", { name: r.name }); } catch (e) { alert(e.message); }
          load();
        } })))));
  } catch (e) { document.getElementById("score").textContent = "Could not load the reviews."; }
}
load();
`;

const files = {
  "/reviews": [html, "text/html; charset=utf-8"],
  "/reviews.css": [css, "text/css; charset=utf-8"],
  "/reviews-page.js": [script, "text/javascript; charset=utf-8"],
};

export function reviewFile(path) {
  if (!Object.hasOwn(files, path)) return null;
  const [body, type] = files[path];
  return new Response(body, { headers: {
    "content-type": type,
    "cache-control": "no-store",
    "content-security-policy": "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'",
    "referrer-policy": "no-referrer",
    "x-content-type-options": "nosniff",
  } });
}
