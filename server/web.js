// The phone website at /m: chats, groups, calls, friends and starting games on the PC.
// Everything a friend wrote is put on the page as text, never as markup.

import { icon } from "./icon.js";
import { pcScript } from "./remote.js";

const html = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no, viewport-fit=cover">
<meta name="theme-color" content="#0E0B1C">
<meta name="apple-mobile-web-app-capable" content="yes">
<meta name="apple-mobile-web-app-title" content="STXCORE">
<link rel="apple-touch-icon" href="/m/icon.png">
<link rel="manifest" href="/m/manifest.json">
<link rel="stylesheet" href="/m/style.css">
<title>STXCORE</title>
</head>
<body>
<main id="app"></main>
<script src="/m/pc.js"></script>
<script src="/m/app.js"></script>
</body>
</html>`;

const css = `
* { box-sizing:border-box; margin:0; padding:0; -webkit-tap-highlight-color:transparent; }
html, body { height:100%; }
body { background:radial-gradient(120% 70% at 80% -10%, #1C1440, #0E0B1C 55%, #08070E) fixed; color:#F2F4F8; font:16px/1.4 system-ui, -apple-system, "Segoe UI", sans-serif; overflow:hidden; }
#app { height:100%; height:100dvh; display:flex; flex-direction:column; max-width:640px; margin:0 auto; padding-top:env(safe-area-inset-top); }
header { display:flex; align-items:center; gap:10px; padding:12px 16px; min-height:64px; }
h1 { font-size:24px; flex:1; min-width:0; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.chat h1 { font-size:18px; }
.body { flex:1; overflow-y:auto; padding:4px 14px 14px; display:flex; flex-direction:column; gap:8px; }
nav { display:flex; gap:6px; padding:8px 10px calc(8px + env(safe-area-inset-bottom)); background:#131022; border-top:1px solid #2A2446; }
nav button { flex:1; background:none; border:0; color:#9A95B5; font-size:12px; font-weight:600; padding:10px 0; border-radius:12px; }
nav button.on { background:linear-gradient(135deg,#6E63F5,#9A6BFF); color:#fff; }
button { font:inherit; font-weight:600; color:#E2DFF2; background:#1D1833; border:1px solid #332C54; border-radius:12px; padding:10px 14px; min-height:44px; cursor:pointer; }
button:active { transform:scale(.96); }
button.go { background:linear-gradient(135deg,#6E7BFF,#9A6BFF); border-color:transparent; color:#fff; }
button.icon { width:44px; padding:0; flex:none; }
input { font:inherit; color:#F2F4F8; background:#161228; border:1px solid #2A2446; border-radius:12px; padding:11px 14px; min-height:46px; width:100%; min-width:0; outline:none; }
input:focus { border-color:#8B7BFF; }
.card { background:linear-gradient(#191430,#110E20); border:1px solid #2A2446; border-radius:18px; padding:14px; display:flex; flex-direction:column; gap:10px; }
.row { display:flex; align-items:center; gap:12px; padding:10px 12px; background:#151126; border:1px solid #241F3D; border-radius:16px; min-height:68px; }
.row .words { flex:1; min-width:0; }
.row b, .row small { display:block; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
small, .dim { color:#9A95B5; font-size:13px; }
.face { width:44px; height:44px; border-radius:50%; background:#4B3FA8; display:flex; align-items:center; justify-content:center; font-weight:700; flex:none; overflow:hidden; position:relative; }
.face img { width:100%; height:100%; object-fit:cover; }
.dot { width:9px; height:9px; border-radius:50%; background:#5E5A78; display:inline-block; margin-right:6px; }
.dot.on { background:#3DDC97; }
.badge { background:#6D4CFF; border-radius:10px; padding:1px 8px; font-size:12px; font-weight:700; flex:none; }
.line { max-width:82%; padding:9px 13px; border-radius:16px; background:#1D1833; align-self:flex-start; overflow-wrap:anywhere; white-space:pre-wrap; }
.line.mine { background:#3B2A99; align-self:flex-end; }
.line.gone { color:#9A95B5; font-style:italic; }
.line img { max-width:100%; border-radius:10px; display:block; }
.line .who { font-size:12px; color:#B7A9FF; font-weight:700; }
.chips { display:flex; gap:4px; flex-wrap:wrap; margin-top:4px; }
.chips span { background:#0E0B1C; border-radius:10px; padding:0 7px; font-size:13px; }
.emojis { display:flex; flex-wrap:wrap; gap:4px; align-self:center; }
.emojis button { padding:0; width:44px; font-size:20px; }
form.say { display:flex; gap:8px; padding:8px 10px calc(8px + env(safe-area-inset-bottom)); background:#131022; border-top:1px solid #2A2446; }
.games { display:grid; grid-template-columns:repeat(auto-fill,minmax(140px,1fr)); gap:12px; }
.games button { padding:0; overflow:hidden; display:flex; flex-direction:column; align-items:stretch; }
.cover { aspect-ratio:2/3; display:flex; align-items:center; justify-content:center; background:linear-gradient(160deg,#2B2160,#120E24); font-size:40px; color:#8B7BFF; }
.cover img { width:100%; height:100%; object-fit:cover; }
.cover img.wide { object-fit:contain; padding:8px; }
.games span { padding:9px 10px; font-size:14px; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.center { margin:auto; width:100%; max-width:360px; display:flex; flex-direction:column; gap:14px; text-align:center; padding:20px; }
.center img { width:96px; height:96px; margin:0 auto; border-radius:20px; }
.code { text-transform:uppercase; text-align:center; font-size:26px; letter-spacing:6px; }
#toast { position:fixed; left:16px; right:16px; bottom:96px; background:#2A2350; border:1px solid #4A3A99; border-radius:14px; padding:12px; text-align:center; z-index:5; }
.tiles { display:grid; grid-template-columns:1fr 1fr; gap:10px; }
.tile { gap:2px; }
.tile b { font-size:28px; }
.tile small { white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.keys { display:flex; flex-wrap:wrap; gap:8px; flex:none; }
.keys button { flex:1; padding:8px; }
.keys.tall { flex-direction:column; }
.typing { display:flex; gap:8px; }
.screen { overflow:auto; flex:none; background:#000; border-radius:12px; min-height:120px; }
.screen video { width:100%; display:block; touch-action:pan-x pan-y; user-select:none; -webkit-user-select:none; -webkit-touch-callout:none; }
.screen.zoomed video { width:300%; }
.screen.drag video { touch-action:none; }
.file { min-height:56px; flex:none; }
a.save { text-align:center; padding:12px; border-radius:12px; background:#6E63F5; color:#fff; font-weight:600; text-decoration:none; }
.body > .card, .body > button { flex:none; }
.tabs { display:flex; gap:6px; overflow-x:auto; flex:none; }
.tabs button { flex:none; padding:8px 12px; }
.grid { display:grid; grid-template-columns:repeat(6,1fr); gap:6px; flex:none; }
.grid.three { grid-template-columns:repeat(3,1fr); }
.grid button { padding:6px 2px; font-size:14px; }
.trackpad { flex:none; height:38vh; border:1px solid #332C54; border-radius:18px; background:#151126; display:flex; align-items:center; justify-content:center; color:#4A4470; touch-action:none; user-select:none; -webkit-user-select:none; -webkit-touch-callout:none; }
input[type=range] { padding:0; min-height:34px; border:0; background:none; accent-color:#8B7BFF; }
select { font:inherit; color:#F2F4F8; background:#161228; border:1px solid #2A2446; border-radius:12px; min-height:44px; padding:8px; }
.clip { overflow-wrap:anywhere; max-height:80px; overflow-y:auto; }
.gamepad { position:relative; flex:none; width:100%; height:46vh; min-height:300px; touch-action:none; user-select:none; -webkit-user-select:none; }
.part { position:absolute; transform:translate(-50%,-50%); width:calc(44px * var(--size)); height:calc(44px * var(--size)); border-radius:50%; background:#1D1833; border:1px solid #4A3A99; display:flex; align-items:center; justify-content:center; font-weight:700; font-size:13px; touch-action:none; -webkit-touch-callout:none; }
.part.on { background:#6E63F5; }
.part.stick { width:calc(104px * var(--size)); height:calc(104px * var(--size)); }
.part.stick i { width:46%; height:46%; border-radius:50%; background:#8B7BFF; }
body.full #app { max-width:none; padding:env(safe-area-inset-top) env(safe-area-inset-right) env(safe-area-inset-bottom) env(safe-area-inset-left); }
body.full header, body.full nav { display:none; }
body.full .body { padding:4px; justify-content:center; }
body.full .gamepad { flex:1; height:auto; min-height:0; }
body.full .screen:not(.zoomed) video { max-height:calc(100dvh - 70px); width:auto; max-width:100%; margin:0 auto; }
@media (orientation:landscape) and (max-height:500px) { .gamepad { height:70vh; min-height:0; } }
#ring { position:fixed; inset:0; background:#08070Ef2; z-index:6; display:flex; }
`;

const script = `"use strict";
const EMOJI = ["\\u{1F602}","\\u{1F923}","\\u{1F44D}","\\u2705","\\u274C","\\u{1F44E}","\\u2764\\uFE0F","\\u{1F62E}","\\u{1F480}","\\u{1F525}"];
const app = document.getElementById("app");
let token = localStorage.getItem("stx"), myName = localStorage.getItem("stxName") || "";
let tab = "chats", open = null, list = null, after = 0, drawn = 0, socket = null, ringing = false, busy = false;
const faces = new Map(), pictures = new Map(), covers = new Map();
let said = [];

const el = (tag, props = {}, ...kids) => {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) if (k === "onclick") e.addEventListener("click", v); else e[k] = v;
  e.append(...kids.filter((k) => k !== null && k !== undefined && k !== false));
  return e;
};
const toast = (text) => {
  document.getElementById("toast")?.remove();
  const t = el("div", { id: "toast", textContent: text });
  document.body.append(t);
  setTimeout(() => t.remove(), 3500);
};

async function api(path, body) {
  const response = await fetch(path, {
    method: body ? "POST" : "GET",
    headers: { ...(token ? { authorization: "Bearer " + token } : {}), "content-type": "application/json" },
    body: body ? JSON.stringify(body) : undefined,
  });
  const data = await response.json().catch(() => ({}));
  if (response.status === 401 && token && path !== "/phone/pair") { signOut(); throw new Error("This phone was unlinked."); }
  if (!response.ok) throw new Error(data.error || "That did not work.");
  return data;
}
const attempt = async (work) => { try { await work(); } catch (e) { toast(e.message || "No connection."); } };

function signOut() {
  token = null;
  pc.close();
  localStorage.removeItem("stx");
  caches.delete("stx").catch(() => {});
  socket?.close();
  draw();
}

// ------------------------------------------------------------ linking

function linkScreen() {
  const code = el("input", { className: "code", maxLength: 8, placeholder: "CODE", autocapitalize: "characters", autocomplete: "off" });
  const link = el("button", { className: "go", textContent: "Link this phone", onclick: () => attempt(() => pair(code.value)) });
  const iphone = /iPhone|iPad/.test(navigator.userAgent) && !navigator.standalone;
  app.replaceChildren(el("div", { className: "center" },
    el("img", { src: "/m/icon.png", alt: "" }),
    el("h1", { textContent: "STXCORE" }),
    iphone && el("div", { className: "card", textContent: "On iPhone: tap Share, then Add to Home Screen, and open STXCORE from there. Then type the code from your PC." }),
    el("p", { className: "dim", textContent: "On your PC open Settings, then Phone. Scan the QR code, or type the code shown under it." }),
    code, link));
}

async function pair(code) {
  const label = /iPhone/.test(navigator.userAgent) ? "iPhone" : /iPad/.test(navigator.userAgent) ? "iPad" : /Android/.test(navigator.userAgent) ? "Android phone" : "Browser";
  const got = await api("/phone/pair", { code, label });
  token = got.token;
  myName = got.name;
  localStorage.setItem("stx", token);
  localStorage.setItem("stxName", myName);
  start();
}

// ------------------------------------------------------------ pictures of people

function face(name) {
  const circle = el("div", { className: "face", textContent: name.slice(0, 1).toUpperCase() });
  const version = list?.pictures?.[name];
  if (version) {
    const key = name + version;
    if (!faces.has(key)) faces.set(key, api("/avatar?name=" + encodeURIComponent(name)).then((p) => "data:image/jpeg;base64," + p.data).catch(() => ""));
    faces.get(key).then((src) => { if (src) circle.replaceChildren(el("img", { src, alt: "" })); });
  }
  return circle;
}

// ------------------------------------------------------------ pages

const header = (title, ...extra) => el("header", {}, el("h1", { textContent: title }), ...extra);
const menu = () => el("nav", {}, ...[["chats", "Chats"], ["friends", "Friends"], ["games", "Games"], ["pc", "PC"], ["me", "Me"]].map(([id, name]) =>
  el("button", { textContent: name, className: tab === id ? "on" : "", onclick: () => { tab = id; draw(); } })));

function row(name, about, online, right, click) {
  return el("div", { className: "row", onclick: click }, face(name),
    el("div", { className: "words" }, el("b", { textContent: name }),
      el("small", {}, online === null ? null : el("span", { className: online ? "dot on" : "dot" }), about)),
    right);
}

function chats(body) {
  const unread = new Map((list.unread || []).map((u) => [u.from.toLowerCase(), u]));
  for (const f of [...list.friends].sort((a, b) => b.online - a.online)) {
    const u = unread.get(f.name.toLowerCase());
    const about = f.game ? "Playing " + f.game : f.online ? "Online" : "Offline";
    body.append(row(f.name, about, f.online, u && el("span", { className: "badge", textContent: u.count }), () => openChat({ friend: f.name })));
  }
  for (const g of list.groups || [])
    body.append(row(g.name, g.calling.length ? "In a call: " + g.calling.join(", ") : g.members.join(", "), null,
      g.unread > 0 && el("span", { className: "badge", textContent: g.unread }), () => openChat({ group: g.id, name: g.name })));
  if (!body.children.length) body.append(el("p", { className: "dim", textContent: "No friends yet. Add one on the Friends tab." }));
}

function friendsPage(body) {
  const name = el("input", { placeholder: "Username", autocomplete: "off", autocapitalize: "none" });
  const change = (what, who) => attempt(async () => { list = await api("/friends/" + what, { name: who }); draw(); });
  body.append(el("div", { className: "card" }, el("b", { textContent: "Add a friend" }), name,
    el("button", { className: "go", textContent: "Send request", onclick: () => name.value.trim() && change("request", name.value.trim()) })));
  for (const who of list.incoming)
    body.append(row(who, "Wants to be your friend", null, el("span", {}, el("button", { className: "go", textContent: "Accept", onclick: () => change("accept", who) }), " ",
      el("button", { textContent: "No", onclick: () => change("remove", who) }))));
  for (const who of list.outgoing) body.append(row(who, "Request sent", null, el("button", { textContent: "Cancel", onclick: () => change("remove", who) })));
}

function cover(game) {
  const box = el("div", { className: "cover", textContent: game.title.slice(0, 1).toUpperCase() });
  if (!game.art) return box;
  const key = game.key + " " + game.art;
  if (!covers.has(key)) covers.set(key, api("/phone/art?key=" + encodeURIComponent(game.key)).then((p) => "data:image/jpeg;base64," + p.data).catch(() => { covers.delete(key); return ""; }));
  covers.get(key).then((src) => {
    if (!src) return;
    const img = el("img", { alt: "" });
    img.onload = () => { if (img.naturalWidth > img.naturalHeight) img.className = "wide"; };
    img.src = src;
    box.replaceChildren(img);
  });
  return box;
}

async function gamesPage(body) {
  const got = await api("/phone/games");
  if (tab !== "games" || open) return;
  body.append(el("p", { className: "dim", textContent: got.pc ? "Tap a game to start it on your PC." : "Your PC isn't on, or STXCORE isn't running there." }));
  body.append(el("div", { className: "games" }, ...got.games.map((g) => el("button", { ariaLabel: "Start " + g.title, onclick: () => attempt(async () => {
    await api("/phone/launch", { key: g.key });
    toast("Starting " + g.title + " on your PC");
  }) }, cover(g), el("span", { textContent: g.title })))));
  if (!got.games.length) body.append(el("p", { className: "dim", textContent: "No games yet. Open STXCORE on your PC once." }));
}

function mePage(body) {
  const can = "Notification" in window && "serviceWorker" in navigator && "PushManager" in window;
  body.append(el("div", { className: "card" }, el("b", { textContent: "Signed in as " + myName }),
    el("button", { className: "go", textContent: can && Notification.permission === "granted" ? "Notifications are on" : "Turn on notifications", onclick: () => attempt(notify) }),
    !can && el("p", { className: "dim", textContent: "On iPhone, add this page to your home screen first (iOS 16.4 or newer)." }),
    el("button", { textContent: "Unlink this phone", onclick: () => attempt(async () => { if (confirm("Unlink this phone?")) { await api("/phone/logout", {}); signOut(); } }) })));
}

function draw() {
  if (!token) return linkScreen();
  if (open) return;
  // the PC tab keeps itself up to date; rebuilding it would interrupt the picture
  if (tab === "pc" && app.querySelector(".pc")) return;
  if (!list) return app.replaceChildren(el("div", { className: "center", textContent: "Loading..." }));
  // don't wipe a name being typed
  if (tab === "friends" && document.activeElement?.tagName === "INPUT") return;
  const body = el("div", { className: "body" });
  app.className = "";
  app.replaceChildren(header({ chats: "Chats", friends: "Friends", games: "Games", pc: "My PC", me: "Me" }[tab]), body, menu());
  if (tab === "chats") chats(body);
  else if (tab === "friends") friendsPage(body);
  else if (tab === "games") attempt(() => gamesPage(body));
  else if (tab === "pc") { body.classList.add("pc"); pc.view(body); }
  else mePage(body);
}

async function refresh() {
  if (!token || document.hidden) return;
  try {
    list = await api("/phone/friends");
    if (open) await messages();
    else draw();
  } catch (e) { if (!list) toast(e.message); }
}

// ------------------------------------------------------------ a chat

function openChat(chat) {
  open = chat;
  after = 0;
  said = [];
  const title = chat.friend || chat.name;
  const body = el("div", { className: "body" });
  const box = el("input", { placeholder: "Type a message...", maxLength: 500, autocomplete: "off" });
  const file = el("input", { type: "file", accept: "image/*", hidden: true });
  file.addEventListener("change", () => attempt(() => sendPicture(file.files[0])));
  const form = el("form", { className: "say" },
    el("button", { type: "button", className: "icon", textContent: "+", ariaLabel: "Send a picture", onclick: () => file.click() }),
    file, box, el("button", { className: "go", textContent: "Send" }));
  form.addEventListener("submit", (e) => {
    e.preventDefault();
    const text = box.value.trim();
    if (!text) return;
    box.value = "";
    attempt(async () => { try { await send(text); } catch (error) { box.value = text; throw error; } });
  });
  app.className = "chat";
  app.replaceChildren(header(title,
    el("button", { className: "go", textContent: "Call", onclick: () => attempt(() => call(chat)) })), body, form);
  app.firstChild.prepend(el("button", { className: "icon", textContent: "\\u2039", ariaLabel: "Back", onclick: () => { open = null; refresh(); draw(); } }));
  app.thread = body;
  attempt(messages);
}

const send = async (text) => {
  if (open.friend) await api("/message", { to: open.friend, text });
  else await api("/group/message", { id: open.group, text });
  await messages();
};

async function messages() {
  if (!open || busy) return;
  busy = true;
  const chat = open;
  try {
    const got = await api(chat.friend ? "/messages?with=" + encodeURIComponent(chat.friend) + "&after=0" : "/group/messages?id=" + chat.group + "&after=0");
    if (open !== chat) return;
    const stamp = JSON.stringify(got.messages.map((m) => [m.id, m.text]));
    if (stamp === said.stamp) return;
    said = got.messages;
    said.stamp = stamp;
    thread();
  } finally { busy = false; }
}

function thread() {
  const reactions = new Map();
  for (const m of said) {
    const r = /^\\[re:(\\d+):(.+)\\]$/.exec(m.text);
    if (!r) continue;
    const on = reactions.get(Number(r[1])) || new Set();
    const key = (m.mine ? "me" : m.from || "them") + " " + r[2];
    on.has(key) ? on.delete(key) : on.add(key);
    reactions.set(Number(r[1]), on);
  }
  const lines = [];
  for (const m of said) {
    if (/^\\[(re|del):/.test(m.text)) continue;
    const gone = m.text === "[deleted]";
    const line = el("div", { className: "line" + (m.mine ? " mine" : "") + (gone ? " gone" : "") });
    if (open.group && !m.mine) line.append(el("div", { className: "who", textContent: m.from }));
    const picture = /^\\[img:(\\d+)\\]$/.exec(m.text);
    if (picture) line.append(image(picture[1]));
    else line.append(gone ? "Message deleted" : m.text);
    const on = reactions.get(m.id);
    if (on?.size) line.append(el("div", { className: "chips" }, ...[...on].map((k) => el("span", { textContent: k.slice(k.lastIndexOf(" ") + 1) }))));
    if (!gone) line.addEventListener("click", () => actions(line, m));
    lines.push(line);
  }
  if (!lines.length) lines.push(el("p", { className: "dim", textContent: "No messages yet. Say hello." }));
  const body = app.thread;
  const atEnd = body.scrollHeight - body.scrollTop - body.clientHeight < 120 || !body.children.length;
  body.replaceChildren(...lines);
  if (atEnd) body.scrollTop = body.scrollHeight;
}

function actions(line, m) {
  const had = line.nextSibling?.classList?.contains("emojis");
  app.thread.querySelector(".emojis")?.remove();
  if (had) return;
  const bar = el("div", { className: "emojis" },
    ...EMOJI.map((e) => el("button", { textContent: e, onclick: () => attempt(() => send("[re:" + m.id + ":" + e + "]")) })),
    m.mine && el("button", { textContent: "\\u{1F5D1}", ariaLabel: "Delete for everyone", onclick: () => attempt(async () => {
      if (!confirm("Delete this message for everyone?")) return;
      await api("/message/delete", { id: m.id, group: open.group || 0 });
      await send("[del:" + m.id + "]");
    }) }));
  line.after(bar);
}

function image(id) {
  const img = el("img", { alt: "Picture" });
  if (!pictures.has(id)) pictures.set(id, api("/media?id=" + id).then((p) => "data:image/jpeg;base64," + p.data).catch(() => ""));
  pictures.get(id).then((src) => { if (src) img.src = src; else img.alt = "That picture is gone."; });
  return img;
}

async function sendPicture(file) {
  if (!file) return;
  const bitmap = await createImageBitmap(file);
  let side = 1400, quality = 0.85, data = "";
  do {
    const scale = Math.min(1, side / Math.max(bitmap.width, bitmap.height));
    const canvas = el("canvas", { width: Math.round(bitmap.width * scale), height: Math.round(bitmap.height * scale) });
    canvas.getContext("2d").drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    data = canvas.toDataURL("image/jpeg", quality).split(",")[1];
    side = Math.round(side * 0.75);
    quality -= 0.05;
  } while (data.length > 540000 && side > 200);
  const made = await api("/media", { to: open.friend || "", group: open.group || 0, data });
  await send("[img:" + made.id + "]");
}

// ------------------------------------------------------------ calls

const callPage = (path, ticket) => { location.href = path + "#" + ticket + "&phone=1"; };

async function call(chat) {
  if (chat.friend) callPage("/call", (await api("/call/start", { to: chat.friend })).ticket);
  else callPage("/room", (await api("/group/call", { id: chat.group })).ticket);
}

let declined = 0;
async function ring() {
  if (!token || document.hidden) return;
  const got = await api("/ring").catch(() => null);
  if (!got) return;
  const id = got.id || got.room?.id || 0;
  const shown = document.getElementById("ring");
  if (!id || id === declined) return shown?.remove();
  if (shown) return;
  const from = got.id ? got.from : got.room.from + " (" + got.room.name + ")";
  document.body.append(el("div", { id: "ring" }, el("div", { className: "center" },
    el("h1", { textContent: from }), el("p", { className: "dim", textContent: "is calling you" }),
    el("button", { className: "go", textContent: "Answer", onclick: () => attempt(async () => {
      if (got.id) callPage("/call", (await api("/call/answer", { id: got.id })).ticket);
      else callPage("/room", (await api("/group/call", { id: got.room.group })).ticket);
    }) }),
    el("button", { textContent: "Decline", onclick: () => { declined = id; document.getElementById("ring").remove(); if (got.id) attempt(() => api("/call/decline", { id: got.id })); } }))));
}

// ------------------------------------------------------------ live updates and notifications

function live() {
  if (!token || socket && socket.readyState < 2) return;
  socket = new WebSocket("wss://" + location.host + "/live", "stx." + token);
  socket.onmessage = (e) => {
    if (e.data === "ring") ring();
    else if (e.data !== "pong" && !e.data.startsWith("typing|")) refresh();
  };
}

async function notify() {
  if (!("PushManager" in window)) throw new Error("Add this page to your home screen first.");
  if (await Notification.requestPermission() !== "granted") throw new Error("Notifications were not allowed.");
  const worker = await navigator.serviceWorker.ready;
  const key = (await api("/phone/key")).key.replace(/-/g, "+").replace(/_/g, "/");
  const bytes = Uint8Array.from(atob(key), (c) => c.charCodeAt(0));
  const subscription = await worker.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: bytes });
  await api("/phone/push", { endpoint: subscription.endpoint });
  toast("Notifications are on");
  draw();
}

async function start() {
  // the notification worker has no access to localStorage, so it reads the sign-in from here
  if (window.caches) caches.open("stx").then((c) => c.put("/m/token", new Response(token))).catch(() => {});
  if ("serviceWorker" in navigator) navigator.serviceWorker.register("/m-sw.js", { scope: "/" }).catch(() => {});
  draw();
  live();
  await refresh();
  ring();
}

document.addEventListener("visibilitychange", () => { if (!document.hidden) { live(); refresh(); ring(); } });
addEventListener("pageshow", (e) => { if (e.persisted) { live(); refresh(); } });
setInterval(() => { if (socket?.readyState === 1) socket.send("ping"); else live(); }, 60000);
setInterval(ring, 8000);
setInterval(() => { if (open && !document.hidden) attempt(messages); }, 10000);

// the QR code carries the one-time code after the #, which is never sent to the server with the page
const scanned = /^#pair=([A-Z0-9]{8})$/.exec(location.hash);
if (scanned) history.replaceState(null, "", "/m");
if (scanned && !token) { draw(); attempt(() => pair(scanned[1])); }
else if (token) start();
else draw();
`;

const worker = `"use strict";
self.addEventListener("install", () => self.skipWaiting());
self.addEventListener("activate", (e) => e.waitUntil(self.clients.claim()));

// a push carries nothing: ask what is waiting, then show it
self.addEventListener("push", (event) => event.waitUntil((async () => {
  let lines = [], call = false;
  try {
    const saved = await (await caches.open("stx")).match("/m/token");
    const got = await (await fetch("/phone/pending", { headers: { authorization: "Bearer " + await saved.text() } })).json();
    lines = got.lines || [];
    call = got.call;
  } catch {}
  await self.registration.showNotification("STXCORE", {
    body: lines.join("\\n") || "Something new for you", icon: "/m/icon.png", badge: "/m/icon.png",
    tag: call ? "call" : "news", renotify: true, requireInteraction: call,
  });
})()));

self.addEventListener("notificationclick", (event) => {
  event.notification.close();
  event.waitUntil((async () => {
    const windows = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
    const mine = windows.find((w) => new URL(w.url).pathname.startsWith("/m"));
    return mine ? mine.focus() : self.clients.openWindow("/m");
  })());
});
`;

const manifest = JSON.stringify({
  name: "STXCORE", short_name: "STXCORE", start_url: "/m", scope: "/", display: "standalone",
  background_color: "#08070E", theme_color: "#0E0B1C", icons: [{ src: "/m/icon.png", sizes: "192x192", type: "image/png" }],
});

const files = {
  "/m": [html, "text/html; charset=utf-8"],
  "/m/": [html, "text/html; charset=utf-8"],
  "/m/style.css": [css, "text/css; charset=utf-8"],
  "/m/pc.js": [pcScript, "text/javascript; charset=utf-8"],
  "/m/app.js": [script, "text/javascript; charset=utf-8"],
  "/m-sw.js": [worker, "text/javascript; charset=utf-8"],
  "/m/manifest.json": [manifest, "application/manifest+json"],
};

const headers = (type) => ({
  "content-type": type,
  "cache-control": "no-store",
  "content-security-policy": "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self' wss:; img-src 'self' data:; manifest-src 'self'; worker-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'",
  "referrer-policy": "no-referrer",
  "x-content-type-options": "nosniff",
});

export function webFile(path) {
  if (path === "/m/icon.png") return new Response(Uint8Array.from(atob(icon), (c) => c.charCodeAt(0)), { headers: headers("image/png") });
  if (!Object.hasOwn(files, path)) return null;
  const [body, type] = files[path];
  return new Response(body, { headers: headers(type) });
}
