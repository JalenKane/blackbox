// The owner's page at /owner: download numbers and the problem reports people send.
// The page itself holds no data; everything comes from requests that need the owner's sign-in.

const html = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="robots" content="noindex">
<meta name="theme-color" content="#08090c">
<title>STXCORE owner</title>
<link rel="stylesheet" href="/owner.css">
</head>
<body>
<main>
  <h1>STXCORE</h1>
  <form id="signin" hidden>
    <p class="dim">Sign in with your owner account.</p>
    <label>Username <input id="name" autocomplete="username" autocapitalize="none" required></label>
    <label>Password <input id="password" type="password" autocomplete="current-password" required></label>
    <button>Sign in</button>
  </form>
  <div id="panel" hidden>
    <div class="bar"><button id="refresh">Refresh</button><button id="signout" class="plain">Sign out</button></div>
    <section id="numbers"></section>
    <h2>Reported people</h2>
    <div id="flags"></div>
    <h2>Problem reports</h2>
    <div id="reports"></div>
  </div>
  <p id="note" role="status"></p>
</main>
<script src="/owner-app.js"></script>
</body>
</html>`;

const css = `* { box-sizing:border-box; margin:0; padding:0; }
[hidden] { display:none !important; }
body { background:#08090c; color:#f2f4f8; font:16px/1.5 "Segoe UI",system-ui,-apple-system,sans-serif; }
main { max-width:760px; margin:0 auto; padding:22px 16px 60px; }
h1 { font-size:22px; letter-spacing:.06em; margin-bottom:14px; }
h2 { font-size:18px; margin:26px 0 12px; }
.dim { color:#9aa3ba; font-size:13px; }
label { display:block; margin:12px 0; font-size:14px; }
input { display:block; width:100%; margin-top:4px; padding:12px; font:inherit; color:inherit; background:#171c29; border:1px solid #262e42; border-radius:10px; }
button { font:inherit; font-weight:600; color:#fff; border:0; border-radius:10px; padding:11px 20px; background:linear-gradient(135deg,#6e7bff,#9a6bff); cursor:pointer; }
button.plain { background:#171c29; border:1px solid #262e42; }
.bar { display:flex; gap:8px; margin-bottom:16px; }
#numbers { display:grid; grid-template-columns:repeat(auto-fit,minmax(150px,1fr)); gap:10px; }
.number, .report { background:#11141c; border:1px solid #232a3b; border-radius:14px; padding:14px 16px; }
.number b { display:block; font-size:30px; color:#8f9bff; }
.report { margin-bottom:10px; }
.report img { width:96px; height:96px; border-radius:50%; display:block; margin:8px 0; }
.report button { margin:0 6px 6px 0; }
.report p { margin:6px 0 10px; white-space:pre-wrap; overflow-wrap:anywhere; }
pre { margin:10px 0; max-height:320px; overflow:auto; background:#08090c; border-radius:10px; padding:10px; font:11px/1.45 Consolas,monospace; white-space:pre-wrap; overflow-wrap:anywhere; }
summary { cursor:pointer; color:#a9b4ff; font-size:14px; }
#note { margin-top:14px; color:#ffc46b; }`;

// Everything people typed is put on the page as text, never as markup.
const script = `"use strict";
const $ = (id) => document.getElementById(id);
const make = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
const hex = (bytes) => [...new Uint8Array(bytes)].map((b) => b.toString(16).padStart(2, "0")).join("");
let token = localStorage.getItem("stxcore-owner") || "";

async function call(path, body) {
  const headers = token ? { authorization: "Bearer " + token } : {};
  const response = await fetch(path, body ? { method: "POST", headers, body: JSON.stringify(body) } : { headers });
  const data = await response.json();
  if (response.status === 401 && path !== "/owner/login") signedOut();
  if (!response.ok) throw new Error(data.error || "Something went wrong.");
  return data;
}

// The same slow hash the app makes, so the password itself is never sent.
async function keyFor(name, password) {
  const text = new TextEncoder();
  const base = await crypto.subtle.importKey("raw", text.encode(password), "PBKDF2", false, ["deriveBits"]);
  return hex(await crypto.subtle.deriveBits({ name: "PBKDF2", hash: "SHA-256", salt: text.encode("stxcore:" + name.toLowerCase()), iterations: 200000 }, base, 256));
}

function signedOut() {
  token = "";
  localStorage.removeItem("stxcore-owner");
  $("panel").hidden = true;
  $("signin").hidden = false;
}

function number(label, value) {
  const card = make("div", "number");
  card.append(make("b", "", value === null ? "?" : value.toLocaleString()), make("span", "dim", label));
  return card;
}

// GitHub counts how often each release file was fetched.
async function downloads() {
  try {
    let fresh = 0;
    for (let page = 1; page <= 10; page++) {
      const response = await fetch("https://api.github.com/repos/JalenKane/blackbox/releases?per_page=100&page=" + page);
      if (!response.ok) return null;
      const releases = await response.json();
      for (const r of releases) for (const a of r.assets) if (a.name === "STXCORE-Setup.exe") fresh += a.download_count;
      if (releases.length < 100) break;
    }
    return fresh;
  } catch { return null; }
}

async function load() {
  $("signin").hidden = true;
  $("panel").hidden = false;
  $("note").textContent = "Loading...";
  try {
    const [stats, list, fetched, flagged] = await Promise.all([call("/admin/stats"), call("/admin/reports"), downloads(), call("/admin/flags")]);
    $("flags").replaceChildren(...flagged.flags.map(flag));
    if (!flagged.flags.length) $("flags").append(make("p", "dim", "No one has been reported."));
    $("numbers").replaceChildren(
      number("Downloads from the website", fetched), number("PCs that installed", stats.installs),
      number("Accounts", stats.accounts), number("Used today", stats.activeToday), number("Used this week", stats.activeWeek));
    $("reports").replaceChildren(...list.reports.map(report));
    if (!list.reports.length) $("reports").append(make("p", "dim", "No reports yet."));
    $("note").textContent = fetched === null ? "GitHub did not give the download count just now. Try again later." : "";
  } catch (e) { $("note").textContent = e.message; }
}

function flag(f) {
  const card = make("article", "report");
  card.append(make("strong", "", f.about), make("div", "dim", "reported by " + f.reporter + "  -  " + new Date(f.at * 1000).toLocaleString()), make("p", "", f.reason || "(no reason given)"));
  if (f.picture) { const image = make("img"); image.alt = "Their profile picture"; image.src = "data:image/jpeg;base64," + f.picture; card.append(image); }
  if (f.messages) { const d = make("details"); d.append(make("summary", "", "Their messages to the person who reported"), make("pre", "", f.messages)); card.append(d); }
  const act = (label, question, work) => {
    const button = make("button", "plain", label);
    button.onclick = async () => {
      if (question && !confirm(question)) return;
      try { await work(); await load(); } catch (e) { $("note").textContent = e.message; }
    };
    card.append(button);
  };
  act("Remove their picture", "Remove " + f.about + "\u0027s picture?", () => call("/admin/remove-picture", { name: f.about }));
  act("Delete their account", "Delete the account " + f.about + "? This cannot be undone.", () => call("/admin/delete", { name: f.about }));
  act("Dismiss", "", () => call("/admin/flag-done", { id: f.id }));
  return card;
}

function report(r) {
  const card = make("article", "report");
  card.append(make("strong", "", r.name), make("div", "dim", new Date(r.at * 1000).toLocaleString() + (r.version ? "  -  version " + r.version : "")), make("p", "", r.message || "(no message)"));
  const details = make("details");
  details.append(make("summary", "", "App log"), make("pre", "", r.log));
  const remove = make("button", "plain", "Delete");
  remove.onclick = async () => {
    if (!confirm("Delete this report from " + r.name + "?")) return;
    try { await call("/admin/report-delete", { id: r.id }); card.remove(); } catch (e) { $("note").textContent = e.message; }
  };
  card.append(details, remove);
  return card;
}

$("signin").onsubmit = async (event) => {
  event.preventDefault();
  $("note").textContent = "One moment...";
  try {
    const name = $("name").value.trim();
    token = (await call("/owner/login", { name, key: await keyFor(name, $("password").value) })).token;
    localStorage.setItem("stxcore-owner", token);
    $("password").value = "";
    await load();
  } catch (e) { $("note").textContent = e.message; }
};
$("refresh").onclick = load;
$("signout").onclick = async () => { try { await call("/logout", {}); } catch {} signedOut(); $("note").textContent = ""; };
if (token) load(); else signedOut();`;

const files = {
  "/owner": [html, "text/html; charset=utf-8"],
  "/owner.css": [css, "text/css; charset=utf-8"],
  "/owner-app.js": [script, "text/javascript; charset=utf-8"],
};

export function ownerFile(path) {
  if (!Object.hasOwn(files, path)) return null;
  const [body, type] = files[path];
  return new Response(body, {
    headers: {
      "content-type": type,
      "cache-control": "no-store",
      "content-security-policy": "default-src 'none'; script-src 'self'; style-src 'self'; img-src data:; connect-src 'self' https://api.github.com; form-action 'self'; frame-ancestors 'none'; base-uri 'none'",
      "referrer-policy": "no-referrer",
      "x-content-type-options": "nosniff",
    },
  });
}
