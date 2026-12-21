import { worklet, wasm } from "./rnnoise.js";
import { ringingRoom, roomHtml, roomCss, roomScript } from "./groups.js";
// Voice calls between friends. The sound goes straight between the two PCs (WebRTC, encrypted);
// this only passes along how to reach each other, rings the other person and says when a call is over.
//
// The app, signed in, starts or answers a call and gets a ticket. The call window holds nothing but that
// ticket, which works for this one call only.

const RING = 45; // seconds a call rings
const LONGEST = 6 * 3600;

const reply = (status, body) =>
  new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json", "cache-control": "no-store" } });
const fail = (status, message) => reply(status, { error: message });
const now = () => Math.floor(Date.now() / 1000);
const validTicket = (v) => typeof v === "string" && /^[0-9a-f]{64}$/.test(v);
const random = () => [...crypto.getRandomValues(new Uint8Array(32))].map((b) => b.toString(16).padStart(2, "0")).join("");
const sha = async (text) => [...new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text)))].map((b) => b.toString(16).padStart(2, "0")).join("");
const validSdp = (v) => typeof v === "string" && v.startsWith("v=0") && v.length <= 20000;

const tidy = (db) => db.prepare("DELETE FROM calls WHERE (answered = 0 AND at < ?) OR at < ?").bind(now() - RING - 15, now() - LONGEST).run();

// Requests from the call window, which has a ticket and no sign-in.
export async function callWindow(request, path, body, db) {
  const ticket = request.method === "GET" ? new URL(request.url).searchParams.get("ticket") : body.ticket;
  if (!validTicket(ticket)) return fail(401, "This call is over.");
  const hash = await sha(ticket);
  const call = await db.prepare("SELECT * FROM calls WHERE caller_ticket = ? OR callee_ticket = ?").bind(hash, hash).first();
  if (!call) return fail(404, "This call is over.");
  const calling = call.caller_ticket === hash;

  if (path === "/call/state" && request.method === "GET") {
    // the picture is big, so it is only sent when asked for
    const other = calling ? call.callee : call.caller;
    const face = new URL(request.url).searchParams.has("picture") ? await db.prepare("SELECT data FROM avatars WHERE name = ?").bind(other).first() : null;
    const me = calling ? call.caller : call.callee;
    const own = new URL(request.url).searchParams.has("picture") ? await db.prepare("SELECT data FROM avatars WHERE name = ?").bind(me).first() : null;
    return reply(200, {
      picture: face ? face.data : "", mine: own ? own.data : "", me,
      role: calling ? "caller" : "callee", other: calling ? call.callee : call.caller, ended: !!call.ended,
      offer: calling ? "" : call.offer, answer: calling ? call.answer : "",
      missed: !call.answered && call.at < now() - RING,
    });
  }
  if (path === "/call/signal" && request.method === "POST") {
    if (!validSdp(body.sdp)) return fail(400, "Bad request.");
    await db.prepare(calling ? "UPDATE calls SET offer = ? WHERE id = ?" : "UPDATE calls SET answer = ? WHERE id = ?").bind(body.sdp, call.id).run();
    return reply(200, {});
  }
  if (path === "/call/end" && request.method === "POST") {
    await db.prepare("UPDATE calls SET ended = 1 WHERE id = ?").bind(call.id).run();
    return reply(200, {});
  }
  return fail(404, "Not found.");
}

// Requests from the signed-in app.
export async function callApp(request, path, body, db, me, pair, validName) {
  if (path === "/call/start" && request.method === "POST") {
    const { to } = body;
    if (!validName(to)) return fail(400, "Bad request.");
    const [low, high] = pair(me.name, to);
    const friend = await db.prepare("SELECT accepted FROM friends WHERE low = ? AND high = ?").bind(low, high).first();
    if (!friend || !friend.accepted) return fail(403, "You can only call friends.");
    await tidy(db);
    // one call at a time: starting another hangs up whatever was open
    await db.prepare("UPDATE calls SET ended = 1 WHERE caller = ? OR callee = ?").bind(me.name, me.name).run();
    const ticket = random();
    await db.prepare("INSERT INTO calls (caller, callee, at, answered, ended, offer, answer, caller_ticket, callee_ticket) VALUES (?, ?, ?, 0, 0, '', '', ?, '')")
      .bind(me.name, to, now(), await sha(ticket)).run();
    return reply(200, { ticket });
  }
  if (path === "/ring" && request.method === "GET") {
    const call = await db.prepare("SELECT id, caller FROM calls WHERE callee = ? AND answered = 0 AND ended = 0 AND at >= ? ORDER BY id DESC LIMIT 1")
      .bind(me.name, now() - RING).first();
    if (call) return reply(200, { id: call.id, from: call.caller });
    return reply(200, { id: 0, from: "", room: await ringingRoom(db, me.name) });
  }
  if ((path === "/call/answer" || path === "/call/decline") && request.method === "POST") {
    const call = await db.prepare("SELECT id FROM calls WHERE id = ? AND callee = ? AND answered = 0 AND ended = 0").bind(Number(body.id) || 0, me.name).first();
    if (!call) return fail(404, "That call is over.");
    if (path === "/call/decline") {
      await db.prepare("UPDATE calls SET ended = 1 WHERE id = ?").bind(call.id).run();
      return reply(200, {});
    }
    const ticket = random();
    await db.prepare("UPDATE calls SET answered = 1, callee_ticket = ? WHERE id = ?").bind(await sha(ticket), call.id).run();
    return reply(200, { ticket });
  }
  return fail(404, "Not found.");
}

// ------------------------------------------------------------ the call window itself

const html = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>STXCORE call</title>
<link rel="stylesheet" href="/call.css">
</head>
<body>
<header>
  <b>STXCORE</b>
  <nav>
    <button id="popout" class="top" aria-label="Pop out into its own window" title="Pop out into its own window" hidden><svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M14 4h6v6M20 4l-8 8M18 14v5H5V6h5"/></svg></button>
    <button id="shield" class="top" aria-label="Is this call private?" title="Is this call private?" ><svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3l8 3v5c0 5-3.500 8.500-8 10-4.500-1.500-8-5-8-10V6z"/><path d="M9 12l2 2 4-4"/></svg></button>
    <button id="help" class="top" aria-label="Help" title="Help" ><svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M9.500 9.500a2.500 2.500 0 1 1 3.500 2.300c-.7.3-1 .8-1 1.700M12 17v.01"/></svg></button>
    <button id="gear" class="top" aria-label="Call settings" title="Call settings" aria-expanded="false"><svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="3"/><path d="M10.3 3h3.4l.5 2.6 1.7 1 2.5-.9 1.7 3-2 1.7v2l2 1.7-1.7 3-2.5-.9-1.7 1-.5 2.6h-3.4l-.5-2.6-1.7-1-2.5.9-1.7-3 2-1.7v-2l-2-1.7 1.7-3 2.5.9 1.7-1z"/></svg></button>
  </nav>
  <div id="note" role="note" hidden></div>
</header>
<div id="app">
  <main>
    <div id="stage">
      <div id="videos" hidden>
        <div id="screenBox" hidden>
          <video id="theirScreen" autoplay playsinline muted></video>
          <div class="over"><span>Screen sound</span><input id="screenVol" type="range" min="0" max="100" value="100" aria-label="Screen share volume"><button id="closeScreen" title="Stop watching" aria-label="Stop watching">X</button></div>
        </div>
        <video id="theirCam" autoplay playsinline muted hidden></video>
        <video id="myVideo" autoplay playsinline muted hidden></video>
      </div>
      <button id="watch" hidden>Watch their screen</button>
      <div class="faces"><div id="face" title="Right-click for volume">?</div><div id="myFace" title="You">?</div></div>
      <h1 id="who">STXCORE</h1>
      <p id="state" role="status">Getting your microphone...</p>
      <div id="quality" title="Ping and lost sound" hidden><i></i><i></i><i></i><i></i><span id="ping"></span></div>
    </div>
    <div id="buttons">
      <button id="mute" class="tool" disabled aria-label="Mute" title="Mute"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/><path class="slash" d="M4 4l16 16"/></svg><span>Mute</span></button>
      <button id="deafen" class="tool" disabled aria-label="Deafen" title="Deafen"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 14v-2a8 8 0 0 1 16 0v2"/><rect x="3" y="14" width="4" height="6" rx="2"/><rect x="17" y="14" width="4" height="6" rx="2"/><path class="slash" d="M4 4l16 16"/></svg><span>Deafen</span></button>
      <button id="camera" class="tool" disabled aria-label="Camera" title="Camera"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3" y="6" width="12" height="12" rx="2"/><path d="M15 10l6-3v10l-6-3"/></svg><span>Camera</span></button>
      <button id="screen" class="tool" disabled aria-label="Screen Share" title="Screen Share"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4M9 11l3-3 3 3M12 8v5"/></svg><span>Screen Share</span></button>
      <button id="chat" class="tool" disabled aria-label="Chat" title="Chat"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 5h16v11H9l-5 4z"/></svg><span>Chat</span></button>
      <button id="hangup" class="tool"  aria-label="Hang up" title="Hang up"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 15c-.5-2 .5-3.500 2-4.500 4.500-2.500 9.500-2.500 14 0 1.500 1 2.500 2.500 2 4.500l-.5 1.500-4.500-1v-3a12 12 0 0 0-8 0v3l-4.500 1z"/></svg><span>Hang up</span></button>
    </div>
  </main>
  <aside id="side">
    <section id="tune">
      <h2>AUDIO SETTINGS</h2>
      <label>MICROPHONE <select id="input"></select></label>
      <label>Mic volume <output id="gainText"></output><input id="gain" type="range" min="0" max="200" value="100"></label>
      <div id="meter" aria-hidden="true"><i></i></div>
      <small id="inLevel">Input level: 0%</small>
      <label>SPEAKERS <select id="output"></select></label>
      <label>Their volume <output id="volumeText"></output><input id="volume" type="range" min="0" max="200"></label>
      <label class="switch">Noise suppression <input id="noise" type="checkbox" checked></label>
      <details>
        <summary>ADVANCED AUDIO</summary>
        <label>Voice isolation <output id="isolationText"></output><input id="isolation" type="range" min="0" max="100"></label>
        <label>Mic sensitivity <output id="levelText"></output><input id="level" type="range" min="0" max="100"></label>
        <label class="switch">Ask before hanging up <input id="sure" type="checkbox" checked></label>
      </details>
      <h2>IN THIS CALL</h2>
      <ul id="people"><li>You <span id="mine"></span></li><li><b id="other">...</b> <span id="their"></span></li></ul>
      <small>Audio settings apply to this call.</small>
    </section>
    <section id="talk" hidden>
      <h2>CHAT</h2>
      <div id="lines" aria-live="polite"></div>
      <form id="say"><input id="words" maxlength="500" autocomplete="off" placeholder="Message..." aria-label="Message"><button>Send</button></form>
      <small>Messages are gone when the call ends.</small>
    </section>
  </aside>
</div>
<audio id="sound" autoplay></audio>
<audio id="screenSound" autoplay></audio>
<div id="menu" hidden>
  <label>Their voice <input id="menuVoice" type="range" min="0" max="200"></label>
  <label id="menuScreenRow">Screen sound <input id="menuScreen" type="range" min="0" max="100"></label>
  <button id="menuMute">Mute them</button>
  <button id="menuClose">Stop watching</button>
</div>
<script src="/call-app.js"></script>
</body>
</html>`;

const css = `* { box-sizing:border-box; margin:0; padding:0; }
[hidden] { display:none !important; }
html, body { height:100%; }
:root { color-scheme:dark; }
body { display:flex; flex-direction:column; background:#0b0a12; color:#f2f4f8; font:14px/1.45 "Segoe UI",system-ui,sans-serif; overflow:hidden; }
header { position:relative; display:flex; align-items:center; justify-content:space-between; padding:8px 14px; border-bottom:1px solid #201d30; }
header b { letter-spacing:4px; }
header nav { display:flex; gap:6px; }
button { font:inherit; font-weight:600; color:#fff; border:0; border-radius:10px; background:#1a1826; cursor:pointer; padding:8px 14px; }
button:disabled { opacity:.45; cursor:default; }
button.top { padding:7px; line-height:0; background:transparent; }
button.top:hover, button.top.on { background:#2b2446; }
#note { position:absolute; right:14px; top:46px; z-index:5; max-width:280px; padding:12px 14px; border-radius:12px; background:#1a1826; border:1px solid #362f55; white-space:pre-line; }
#app { flex:1; min-height:0; display:flex; position:relative; }
main { flex:1; min-width:0; display:flex; flex-direction:column; }
#stage { flex:1; min-height:0; overflow:auto; display:flex; flex-direction:column; align-items:center; justify-content:safe center; gap:8px; padding:14px; text-align:center; }
.kind { font-size:11px; font-weight:700; letter-spacing:1.5px; color:#9d86ff; }
.kind span { display:inline-block; width:6px; height:6px; border-radius:50%; background:#8b6cff; margin:0 8px 1px; }
#face { flex:none; width:128px; height:128px; border-radius:50%; display:flex; align-items:center; justify-content:center; font-size:58px; font-weight:700; background:#241d3f; border:3px solid #6d4cff; box-shadow:0 0 34px #6d4cff55; position:relative; }
.faces { display:flex; gap:22px; align-items:center; justify-content:center; flex:none; }
#myFace { flex:none; width:128px; height:128px; border-radius:50%; display:flex; align-items:center; justify-content:center; font-size:58px; font-weight:700; background:#241d3f; border:3px solid #6d4cff; }
#myFace img { width:100%; height:100%; border-radius:50%; object-fit:cover; }
#face, #myFace { transition:box-shadow .12s, border-color .12s; }
#face.talking, #myFace.talking { border-color:#3ddc97; box-shadow:0 0 0 5px #3ddc97, 0 0 30px #3ddc97aa; }
#theirCam.talking, #myVideo.talking { outline:3px solid #3ddc97; }
#face.live::after { content:""; position:absolute; right:6px; bottom:8px; width:18px; height:18px; border-radius:50%; background:#3ddc97; border:3px solid #0b0a12; }
#face img { width:100%; height:100%; border-radius:50%; object-fit:cover; }
#videos { width:100%; display:flex; flex-wrap:wrap; justify-content:center; align-items:center; gap:10px; }
#videos video { background:#000; border-radius:12px; max-width:100%; }
#screenBox { position:relative; width:100%; }
#theirScreen { width:100%; max-height:56vh; display:block; }
#screenBox .over { position:absolute; right:8px; top:8px; display:flex; align-items:center; gap:8px; padding:5px 8px; border-radius:10px; background:#000b; font-size:11px; }
#screenBox input { width:90px; accent-color:#7c5cff; }
#closeScreen { padding:3px 9px; }
#watch { background:#5b3df5; }
#menu { position:fixed; z-index:9; width:210px; display:flex; flex-direction:column; gap:8px; padding:12px; border-radius:12px; background:#1a1826; border:1px solid #362f55; font-size:12px; }
#menu label { display:flex; flex-direction:column; gap:3px; }
#menu input { width:100%; accent-color:#7c5cff; }
#theirCam { width:min(360px,100%); max-height:34vh; }
#myVideo { width:150px; max-height:110px; opacity:.9; border:1px solid #6d4cff; }
#stage.video #face, #stage.video #myFace { width:52px; height:52px; font-size:22px; }
#stage.video #face::after { display:none; }
#stage.video .small { display:none; }
h1 { font-size:24px; }
#state { color:#a7a3bd; min-height:20px; max-width:340px; }
#quality { display:flex; align-items:flex-end; gap:3px; font-size:12px; font-weight:600; color:#3ddc97; }
#quality i { width:4px; border-radius:1px; background:currentColor; height:5px; }
#quality i:nth-child(2) { height:8px; } #quality i:nth-child(3) { height:11px; } #quality i:nth-child(4) { height:14px; }
#quality.fair { color:#f2c55c; } #quality.bad { color:#ff5a5f; }
#quality.fair i:nth-child(4) { opacity:.25; }
#quality.bad i:nth-child(n+3) { opacity:.25; }
#ping { margin-left:6px; line-height:14px; }
.small { font-size:10px; letter-spacing:1.5px; color:#77738f; }
#buttons { display:flex; justify-content:center; gap:8px; margin:0 12px 12px; padding:8px; border-radius:16px; background:#12111c; border:1px solid #242136; }
button.tool { flex:1; max-width:110px; min-width:0; display:flex; flex-direction:column; align-items:center; gap:4px; padding:9px 4px; font-size:11px; color:#c9c5dd; background:transparent; }
button.tool:hover:enabled { background:#201d30; }
button.tool svg { color:#a48cff; }
button.tool.on { background:#5b3df5; color:#fff; } button.tool.on svg { color:#fff; }
.slash { display:none; } .on .slash { display:inline; }
button#hangup { background:#d32f3f; color:#fff; } button#hangup svg { color:#fff; } button#hangup:hover { background:#e23b4b; }
aside { width:290px; flex:none; overflow:auto; padding:12px; border-left:1px solid #201d30; background:#100f19; }
aside section { display:flex; flex-direction:column; gap:8px; min-height:100%; }
h2 { font-size:11px; letter-spacing:1.5px; color:#a48cff; margin-top:4px; }
aside label { display:grid; grid-template-columns:1fr auto; gap:3px 8px; font-size:11px; font-weight:600; color:#a7a3bd; }
aside label select, aside label input[type=range] { grid-column:1 / -1; width:100%; accent-color:#7c5cff; }
select, #words { font:inherit; font-size:13px; color:#f2f4f8; background:#1a1826; border:1px solid #2c2842; border-radius:8px; padding:7px; }
label.switch input { width:18px; height:18px; accent-color:#7c5cff; }
#meter { height:6px; border-radius:3px; background:#1a1826; overflow:hidden; } #meter i { display:block; height:100%; width:0; background:#3ddc97; }
small { color:#77738f; font-size:11px; }
summary { cursor:pointer; font-size:11px; font-weight:700; letter-spacing:1.5px; color:#a48cff; padding:6px 0; }
details label { margin-bottom:8px; }
ul { list-style:none; } li { display:flex; justify-content:space-between; padding:4px 0; } li span { color:#a7a3bd; font-size:12px; }
#talk { height:100%; }
#lines { flex:1; overflow:auto; display:flex; flex-direction:column; gap:6px; }
#lines div { max-width:90%; padding:6px 10px; border-radius:10px; background:#1a1826; overflow-wrap:anywhere; white-space:pre-wrap; align-self:flex-start; }
#lines div.me { background:#3b2a99; align-self:flex-end; }
#say { display:flex; gap:6px; } #words { flex:1; min-width:0; } #say button { background:#5b3df5; }
@media (max-width:720px) {
  aside { position:absolute; inset:0 0 0 auto; width:min(290px,100%); display:none; z-index:3; }
  #side.open { display:block; }
  button.tool span { display:none; }
}
@media (min-width:721px) { #side.closed { display:none; } }`;

const script = `"use strict";
const $ = (id) => document.getElementById(id);
// after the ticket come the choices made in STXCORE's settings
const [ticket, ...given] = location.hash.slice(1).split("&");
const chosen = new URLSearchParams(given.join("&"));
history.replaceState(null, "", location.pathname); // the ticket is not left in the address
// inside STXCORE the page can ask to move between the app and its own window
const app = window.chrome && window.chrome.webview;
let peer, mic, over = false, started = Date.now(), answered = false, connectedAt = 0, other = "";
let audio, sender, gateNode, rumble, micSource, micGain, micOut, micLevel, theirs, theirLevel, boost, boosted, tones;
let muted = false, deaf = false, line, camTrack, screenTrack, camSender, screenSender, unread = 0, lost = 0, got = 0, sureTimer;
let denoiser, voiceSlot, screenSoundSender, soundTrack, watched = true, closed = false, sharingToThem = false, hushed = 100;

const number = (name, usual, most) => {
  const v = Number(chosen.get(name) ?? usual);
  return Number.isFinite(v) ? Math.min(most, Math.max(0, v)) : usual;
};
$("volume").value = number("vol", 100, 200);
const wanted = number("iso", 70, 100);
$("isolation").value = wanted || 70;
$("noise").checked = wanted > 0;
$("level").value = number("sens", 65, 100);
$("sure").checked = localStorage.getItem("sure") !== "no";

const say = (text) => ($("state").textContent = text);
const real = (d) => d.deviceId && d.deviceId !== "default" && d.deviceId !== "communications";
const strength = () => ($("noise").checked ? $("isolation").value / 100 : 0);

// fills the two lists
async function devices() {
  const all = await navigator.mediaDevices.enumerateDevices();
  for (const [id, kind, name] of [["input", "audioinput", chosen.get("mic")], ["output", "audiooutput", chosen.get("out")]]) {
    const list = $(id), mine = all.filter((d) => d.kind === kind && real(d));
    const before = list.value || (name && mine.find((d) => d.label.includes(name))?.deviceId) || "";
    list.replaceChildren(new Option("Windows default", ""), ...mine.map((d) => new Option(d.label, d.deviceId)));
    list.value = mine.some((d) => d.deviceId === before) ? before : "";
  }
}

const listen = (id) => navigator.mediaDevices.getUserMedia({ audio: {
  ...(id ? { deviceId: { exact: id } } : {}), echoCancellation: true, autoGainControl: true,
  // the browser's own filter only when ours could not load; one after the other sounds hollow
  noiseSuppression: strength() > 0 && !denoiser, voiceIsolation: strength() > 0 && !denoiser } });

function tune() {
  for (const id of ["volume", "isolation", "level", "gain"]) $(id + "Text").value = $(id).value + "%";
  if (rumble) rumble.frequency.value = strength() ? 60 + 100 * strength() : 10;
  if (micGain) micGain.gain.value = $("gain").value / 100;
  if (gateNode) gateNode.port.postMessage({ level: $("level").value / 100, strength: strength(), spectral: !denoiser });
  route();
}

// with suppression on, the AI filter sits between the rumble cut and the gate
function route() {
  if (!denoiser || denoiser.on === strength() > 0) return;
  denoiser.on = strength() > 0;
  rumble.disconnect();
  denoiser.disconnect();
  if (denoiser.on) rumble.connect(denoiser).connect(gateNode);
  else rumble.connect(gateNode);
}

// the mic goes through the filter; if this browser can't, it is sent as it is
async function filter() {
  try {
    audio = audio || new AudioContext({ sampleRate: 48000 }); // the rate the AI filter was trained on
    await Promise.race([audio.resume(), new Promise((r) => setTimeout(r, 1000))]);
    if (audio.state !== "running") return; // a stopped filter would send silence
    await audio.audioWorklet.addModule("/call-gate.js");
    micGain = new GainNode(audio);
    rumble = new BiquadFilterNode(audio, { type: "highpass" });
    gateNode = new AudioWorkletNode(audio, "gate");
    micOut = audio.createMediaStreamDestination();
    micLevel = new AnalyserNode(audio, { fftSize: 256 });
    micGain.connect(rumble).connect(gateNode).connect(micOut);
    gateNode.connect(micLevel);
    try {
      const file = await fetch("/rnnoise.wasm");
      if (!file.ok) throw new Error("no filter");
      const wasmBinary = await file.arrayBuffer();
      await audio.audioWorklet.addModule("/call-rnnoise.js");
      denoiser = new AudioWorkletNode(audio, "@sapphi-red/web-noise-suppressor/rnnoise",
        { channelCount: 1, channelCountMode: "explicit", outputChannelCount: [1], processorOptions: { maxChannels: 1, wasmBinary } });
    } catch { denoiser = undefined; } // the older filter still works without it
    tune();
  } catch { micOut = undefined; }
}

async function useMic() {
  const fresh = await listen($("input").value);
  if (over) return fresh.getTracks().forEach((t) => t.stop());
  if (mic) for (const t of mic.getTracks()) t.stop();
  mic = fresh;
  mic.getAudioTracks()[0].enabled = !muted && !deaf;
  if (micOut) {
    if (micSource) micSource.disconnect();
    micSource = audio.createMediaStreamSource(mic);
    micSource.connect(micGain);
  }
  if (sender) await sender.replaceTrack(micOut ? micOut.stream.getAudioTracks()[0] : mic.getAudioTracks()[0]);
}

// up to 100% the sound plays the normal way, which echo cancelling knows best; louder goes through an amplifier
function loudness() {
  const volume = $("volume").value / 100, sound = $("sound");
  const louder = volume > 1 && theirs && audio && audio.state === "running";
  if (louder && !boosted) {
    const limiter = new DynamicsCompressorNode(audio, { threshold: -3, knee: 0, ratio: 20 });
    boost = new GainNode(audio);
    boosted = audio.createMediaStreamSource(theirs);
    boosted.connect(boost).connect(limiter).connect(audio.destination);
  }
  if (boost) boost.gain.value = louder && !deaf ? volume : 0;
  sound.volume = Math.min(1, volume);
  sound.muted = deaf || !!louder; // still attached, which the amplifier needs
  $("screenSound").volume = $("screenVol").value / 100;
  $("screenSound").muted = deaf || closed;
}

async function speakers() {
  const id = $("output").value;
  try {
    for (const element of [$("sound"), $("screenSound")]) if (element.setSinkId) await element.setSinkId(id);
    if (audio && audio.setSinkId) await audio.setSinkId(id);
  } catch { say("Could not use those speakers."); }
}

// how loud right now, 0 to 1
function loudnessOf(analyser) {
  if (!analyser) return 0;
  const samples = new Float32Array(analyser.fftSize);
  analyser.getFloatTimeDomainData(samples);
  let total = 0;
  for (const v of samples) total += v * v;
  return Math.min(1, Math.sqrt(total / samples.length) * 6);
}

// a ring lights up round whoever is talking; it stays a moment so it doesn't flicker between words
const spoke = [0, 0];
let told = "", mine_name = "";
function ring(who, level, elements) {
  if (level > 0.06) spoke[who] = Date.now();
  for (const id of elements) $(id).classList.toggle("talking", Date.now() - spoke[who] < 350);
}
function draw() {
  if (over) return;
  const mine = muted || deaf ? 0 : loudnessOf(micLevel);
  $("meter").firstChild.style.width = Math.round(mine * 100) + "%";
  $("inLevel").textContent = "Input level: " + Math.round(mine * 100) + "%";
  ring(0, mine, ["myFace", "myVideo"]);
  ring(1, loudnessOf(theirLevel), ["face", "theirCam"]);
  if (!app || !connectedAt) return;
  const shown = [[ $("myFace"), mine_name ], [ $("face"), other ]].map(([face, name]) =>
    ({ n: name, t: face.classList.contains("talking"), p: (face.querySelector("img")?.src.split(",")[1]) || "" }));
  const text = JSON.stringify(shown);
  if (text !== told) { told = text; app.postMessage("overlay:" + text); }
}
const drawing = setInterval(draw, 80);

// what the caller hears while the other side rings: the same chime their PC plays
function chime(context) {
  const rate = context.sampleRate, buffer = context.createBuffer(1, rate * 5, rate), mix = buffer.getChannelData(0);
  for (const [frequency, start] of [[293.66, 0], [440, 0.22], [587.33, 0.44], [739.99, 0.66], [880, 0.88], [1318.51, 1.25]])
    for (let i = Math.floor(start * rate); i < mix.length; i++) {
      const at = i / rate - start;
      const envelope = (1 - Math.exp(-at / 0.09)) * Math.exp(-at * 1.15) * Math.min(1, (mix.length - i) / (rate * 0.8));
      const shimmer = 1 + 0.12 * Math.sin(2 * Math.PI * 4.2 * at);
      mix[i] += envelope * shimmer * (Math.sin(2 * Math.PI * frequency * at) + Math.sin(2 * Math.PI * frequency * 1.003 * at) + 0.18 * Math.sin(4 * Math.PI * frequency * at));
    }
  let loudest = 0;
  for (const v of mix) loudest = Math.max(loudest, Math.abs(v));
  for (let i = 0; i < mix.length; i++) mix[i] *= 6500 / 32767 / loudest;
  return buffer;
}

function ringing(on) {
  if (tones) { tones.close(); tones = undefined; }
  if (!on) return;
  tones = new AudioContext();
  const source = new AudioBufferSourceNode(tones, { buffer: chime(tones), loop: true });
  source.connect(tones.destination);
  source.start();
}

async function call(path, body) {
  const response = await fetch(body ? path : path + "?ticket=" + ticket,
    body ? { method: "POST", body: JSON.stringify({ ...body, ticket }) } : undefined);
  const data = await response.json();
  if (!response.ok) throw new Error(data.error || "Something went wrong.");
  return data;
}

function label(id, text) {
  $(id).title = text;
  $(id).setAttribute("aria-label", text);
  $(id).querySelector("span").textContent = text;
}

// ------------------------------------------------------------ between the two sides: chat and who is muted

function tellThem(message) {
  if (line && line.readyState === "open") line.send(JSON.stringify(message));
}

function status() {
  const words = [deaf ? "deafened" : muted ? "muted" : "", camTrack ? "camera" : "", screenTrack ? "sharing" : ""].filter(Boolean);
  $("mine").textContent = words.join(", ");
  tellThem({ state: { muted: muted || deaf, deaf, cam: !!camTrack, screen: !!screenTrack } });
}

function addLine(text, mine) {
  const row = document.createElement("div");
  row.textContent = text;
  if (mine) row.className = "me";
  $("lines").append(row);
  $("lines").scrollTop = $("lines").scrollHeight;
}

function received(data) {
  let message;
  try { message = JSON.parse(data); } catch { return; }
  if (typeof message.chat === "string") {
    addLine(message.chat.slice(0, 500), false);
    if ($("talk").hidden) label("chat", "Chat (" + ++unread + ")");
  }
  if (typeof message.watch === "boolean") { watched = message.watch; sendScreen().catch(() => {}); }
  if (message.state) {
    const s = message.state;
    $("their").textContent = [s.deaf ? "deafened" : s.muted ? "muted" : "", s.cam ? "camera" : "", s.screen ? "sharing" : ""].filter(Boolean).join(", ");
    $("theirCam").hidden = !s.cam;
    if (!s.screen && sharingToThem) { closed = false; tellThem({ watch: true }); }
    sharingToThem = !!s.screen;
    showScreen();
  }
}

function videoArea() {
  const any = !$("theirCam").hidden || !$("screenBox").hidden || !$("myVideo").hidden;
  $("videos").hidden = !any;
  $("stage").classList.toggle("video", any);
}

function showScreen() {
  $("screenBox").hidden = !sharingToThem || closed;
  $("watch").hidden = !sharingToThem || !closed;
  loudness();
  videoArea();
}

// closing their screen also tells their PC to stop sending it
function watchScreen(on) {
  closed = !on;
  tellThem({ watch: on });
  showScreen();
}

// ------------------------------------------------------------ camera and screen

function preview() {
  const track = screenTrack || camTrack;
  $("myVideo").srcObject = track ? new MediaStream([track]) : null;
  $("myVideo").hidden = !track;
  $("camera").classList.toggle("on", !!camTrack);
  $("screen").classList.toggle("on", !!screenTrack);
  videoArea();
  status();
}

async function camera() {
  if (camTrack) {
    camTrack.stop();
    camTrack = undefined;
    await camSender.replaceTrack(null);
  } else {
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ video: { width: { ideal: 1280 }, height: { ideal: 720 } } });
      if (over) return stream.getTracks().forEach((t) => t.stop());
      camTrack = stream.getVideoTracks()[0];
      await camSender.replaceTrack(camTrack);
    } catch { say("No camera found, or it is not allowed."); }
  }
  preview();
}

// puts the screen on the line while they are watching, asking for smooth movement before sharpness
async function sendScreen() {
  if (over) return;
  await screenSender.replaceTrack(watched ? screenTrack || null : null);
  await screenSoundSender.replaceTrack(watched ? soundTrack || null : null);
  if (!screenTrack || !watched) return;
  const settings = screenSender.getParameters();
  // the size is held, so it stays readable; 1080p screens are sent at 900p
  settings.degradationPreference = "maintain-resolution";
  if (settings.encodings && settings.encodings[0]) Object.assign(settings.encodings[0], { maxBitrate: 12000000, maxFramerate: 60, scaleResolutionDownBy: 1.2 });
  await screenSender.setParameters(settings);
}

async function stopScreen() {
  if (!screenTrack) return;
  screenTrack.stop();
  if (soundTrack) soundTrack.stop();
  screenTrack = soundTrack = undefined;
  await sendScreen();
  preview();
}

async function share() {
  if (screenTrack) return stopScreen();
  try {
    // the PC's sound goes along only where the call's own sound can be left out, or they would hear themselves
    const canSkipCall = !!navigator.mediaDevices.getSupportedConstraints().restrictOwnAudio;
    const stream = await navigator.mediaDevices.getDisplayMedia({
      video: { cursor: "always", frameRate: { ideal: 60, max: 60 }, width: { max: 1920 }, height: { max: 1080 } },
      audio: canSkipCall ? { restrictOwnAudio: true, echoCancellation: false, noiseSuppression: false, autoGainControl: false } : false,
    });
    if (over) return stream.getTracks().forEach((t) => t.stop());
    screenTrack = stream.getVideoTracks()[0];
    soundTrack = stream.getAudioTracks()[0];
    screenTrack.contentHint = "motion";
    screenTrack.onended = () => stopScreen();
    watched = true;
    await sendScreen();
    preview();
  } catch { say("Could not share the screen."); }
}

// ------------------------------------------------------------ the call

const leave = () => (app ? app.postMessage("close") : chosen.has("phone") ? location.replace("/m") : window.close());

function finish(text, tell) {
  if (over) return;
  over = true;
  clearInterval(clock);
  clearInterval(drawing);
  $("quality").hidden = true;
  ringing(false);
  if (audio) audio.close();
  if (tell) call("/call/end", {}).catch(() => {});
  for (const t of [...(mic ? mic.getTracks() : []), camTrack, screenTrack, soundTrack]) t && t.stop();
  $("menu").hidden = $("watch").hidden = true;
  if (peer) peer.close();
  for (const id of ["mute", "deafen", "camera", "screen", "chat"]) $(id).disabled = true;
  $("videos").hidden = true;
  $("stage").classList.remove("video");
  $("face").className = "";
  label("hangup", "Close");
  if (app) app.postMessage("overlay:[]");
  say(text);
  // an ordinary ending closes the window; a problem stays up to be read
  if (["Call ended.", "No answer.", "They did not answer."].includes(text)) setTimeout(leave, 1200);
}

const clockText = (s) => [Math.floor(s / 3600), Math.floor(s / 60) % 60, s % 60].map((n) => String(n).padStart(2, "0")).join(":");

// every second: how long the call has been going, how far away they are and how much sound got lost
async function tick() {
  if (over || !connectedAt || peer.connectionState !== "connected") return;
  say(clockText(Math.floor((Date.now() - connectedAt) / 1000)));
  let ping, nowLost = 0, nowGot = 0;
  (await peer.getStats()).forEach((r) => {
    if (r.type === "candidate-pair" && r.state === "succeeded" && r.currentRoundTripTime !== undefined && (ping === undefined || r.nominated))
      ping = Math.round(r.currentRoundTripTime * 1000);
    if (r.type === "inbound-rtp" && r.kind === "audio") { nowLost = r.packetsLost || 0; nowGot = r.packetsReceived || 0; }
  });
  const missing = Math.max(0, nowLost - lost), arrived = Math.max(0, nowGot - got);
  lost = nowLost; got = nowGot;
  if (ping === undefined || over) return;
  const loss = missing + arrived ? Math.round((100 * missing) / (missing + arrived)) : 0;
  const kind = ping >= 180 || loss >= 8 ? "bad" : ping >= 90 || loss >= 3 ? "fair" : "";
  $("ping").textContent = ping + " ms  " + loss + "% loss" + (kind === "bad" ? "  lagging" : "");
  $("quality").className = kind;
  $("quality").hidden = false;
}
const clock = setInterval(() => tick().catch(() => {}), 1000);

// video starts at a good rate instead of creeping up from a blurry one
const eager = (sdp) => sdp.replace(/(a=fmtp:\\d+ [^\\r\\n]*profile-level-id[^\\r\\n]*)/g, "$1;x-google-start-bitrate=8000;x-google-min-bitrate=2500");

// every way of reaching this PC is gathered first, so one message each way is enough
const gathered = () => new Promise((done) => {
  if (peer.iceGatheringState === "complete") return done();
  peer.addEventListener("icegatheringstatechange", () => peer.iceGatheringState === "complete" && done());
  setTimeout(done, 4000);
});

// the camera has the first video slot and the shared screen the second, on both sides
function videoSlots() {
  const [first, second] = peer.getTransceivers().filter((t) => t.receiver.track.kind === "video");
  first.direction = second.direction = "sendrecv";
  // graphics cards encode H264 themselves, which keeps the frame rate up while a game runs
  const codecs = RTCRtpSender.getCapabilities("video").codecs;
  const ordered = [...codecs].sort((x, y) => (y.mimeType === "video/H264") - (x.mimeType === "video/H264"));
  for (const slot of [first, second]) if (slot.setCodecPreferences) slot.setCodecPreferences(ordered);
  const [voice, screenSound] = peer.getTransceivers().filter((t) => t.receiver.track.kind === "audio");
  voiceSlot = voice;
  screenSound.direction = "sendrecv";
  screenSoundSender = screenSound.sender;
  $("screenSound").srcObject = new MediaStream([screenSound.receiver.track]);
  camSender = first.sender;
  screenSender = second.sender;
  $("theirCam").srcObject = new MediaStream([first.receiver.track]);
  $("theirScreen").srcObject = new MediaStream([second.receiver.track]);
  $("camera").disabled = $("screen").disabled = false;
}

async function start() {
  const response = await fetch("/call/state?picture=1&ticket=" + ticket);
  const first = await response.json();
  if (!response.ok) throw new Error(first.error || "Something went wrong.");
  other = first.other;
  $("who").textContent = $("other").textContent = other;
  $("face").textContent = other.slice(0, 1).toUpperCase();
  if (first.picture) {
    const image = new Image();
    image.alt = "";
    image.src = "data:image/jpeg;base64," + first.picture;
    $("face").replaceChildren(image);
  }
  mine_name = first.me || "You";
  $("myFace").textContent = (first.me || "?").slice(0, 1).toUpperCase();
  if (first.mine) {
    const image = new Image();
    image.alt = "";
    image.src = "data:image/jpeg;base64," + first.mine;
    $("myFace").replaceChildren(image);
  }
  try {
    mic = await listen(""); // names of devices are only given out once the mic is allowed
    await devices();
    await filter();
    tune();
    await useMic();
    await speakers();
  } catch {
    return finish("No microphone. Allow it in Windows settings, then call again.", true);
  }
  peer = new RTCPeerConnection({ iceServers: [{ urls: "stun:stun.cloudflare.com:3478" }, { urls: "stun:stun.l.google.com:19302" }] });
  sender = peer.addTrack(micOut ? micOut.stream.getAudioTracks()[0] : mic.getAudioTracks()[0], mic);
  line = peer.createDataChannel("talk", { negotiated: true, id: 0 });
  line.onopen = () => { $("chat").disabled = false; status(); };
  line.onmessage = (e) => received(e.data);
  peer.ontrack = (e) => {
    // the second sound is the shared screen's, played by its own element
    if (e.track.kind !== "audio" || e.transceiver !== peer.getTransceivers().find((t) => t.receiver.track.kind === "audio")) return;
    theirs = e.streams[0] || new MediaStream([e.track]);
    $("sound").srcObject = theirs;
    if (audio && audio.state === "running") {
      theirLevel = new AnalyserNode(audio, { fftSize: 256 });
      audio.createMediaStreamSource(theirs).connect(theirLevel);
    }
    loudness();
  };
  peer.onconnectionstatechange = () => {
    if (peer.connectionState === "connected") { connectedAt = connectedAt || Date.now(); $("face").classList.add("live"); say(clockText(0)); }
    else if (peer.connectionState === "failed") finish("Your two networks would not connect directly. Try Discord for this one.", true);
    else if (peer.connectionState === "disconnected") say("Reconnecting...");
  };
  $("mute").disabled = $("deafen").disabled = false;
  if (first.role === "caller") {
    peer.addTransceiver("video", { direction: "sendrecv" });
    peer.addTransceiver("video", { direction: "sendrecv" });
    peer.addTransceiver("audio", { direction: "sendrecv" });
    videoSlots();
    await peer.setLocalDescription(await peer.createOffer());
    await gathered();
    await call("/call/signal", { sdp: peer.localDescription.sdp });
    say("Ringing...");
    ringing(true);
  } else say("Connecting...");
  watch();
}

async function watch() {
  while (!over) {
    let now;
    try { now = await call("/call/state"); }
    catch (e) { if (e.message === "This call is over.") return finish("Call ended.", false); now = null; }
    if (now) {
      if (now.ended) return finish(connectedAt ? "Call ended." : "They did not answer.", false);
      if (now.missed) return finish("No answer.", true);
      if (now.role === "caller" && now.answer && !answered) {
        answered = true;
        ringing(false);
        say("Connecting...");
        await peer.setRemoteDescription({ type: "answer", sdp: eager(now.answer) });
      }
      if (now.role === "callee" && now.offer && !answered) {
        answered = true;
        await peer.setRemoteDescription({ type: "offer", sdp: eager(now.offer) });
        videoSlots();
        await peer.setLocalDescription(await peer.createAnswer());
        await gathered();
        await call("/call/signal", { sdp: peer.localDescription.sdp });
      }
    }
    if (!connectedAt && Date.now() - started > 90000) return finish("Could not connect.", true);
    await new Promise((r) => setTimeout(r, connectedAt ? 4000 : 1500));
  }
}

function quiet() {
  if (mic) mic.getAudioTracks()[0].enabled = !muted && !deaf;
  label("mute", muted || deaf ? "Unmute" : "Mute");
  $("mute").classList.toggle("on", muted || deaf);
  label("deafen", deaf ? "Undeafen" : "Deafen");
  $("deafen").classList.toggle("on", deaf);
  loudness();
  status();
}
// unmuting while deafened brings the sound back too
$("mute").onclick = () => { if (deaf) deaf = muted = false; else muted = !muted; quiet(); };
$("deafen").onclick = () => { deaf = !deaf; quiet(); };
$("camera").onclick = () => camera();
$("screen").onclick = () => share();
$("volume").oninput = () => { tune(); loudness(); };
$("gain").oninput = $("level").oninput = $("isolation").oninput = tune;
// the browser's own noise suppression is set when the mic is opened
let filtering = strength() > 0;
$("isolation").onchange = $("noise").onchange = () => {
  tune();
  if (filtering === strength() > 0) return;
  filtering = !filtering;
  if (mic && !over) useMic().catch(() => say("Could not change the microphone."));
};
$("input").onchange = () => useMic().catch(() => say("Could not use that microphone."));
$("output").onchange = speakers;
navigator.mediaDevices.addEventListener("devicechange", () => devices().catch(() => {}));
tune();

function menu(e) {
  e.preventDefault();
  if (over) return;
  $("menuVoice").value = $("volume").value;
  $("menuScreen").value = $("screenVol").value;
  $("menuScreenRow").hidden = $("menuClose").hidden = !sharingToThem || closed;
  $("menuMute").textContent = Number($("volume").value) ? "Mute them" : "Unmute them";
  $("menu").hidden = false;
  $("menu").style.left = Math.max(8, Math.min(e.clientX, innerWidth - $("menu").offsetWidth - 8)) + "px";
  $("menu").style.top = Math.max(8, Math.min(e.clientY, innerHeight - $("menu").offsetHeight - 8)) + "px";
}
for (const id of ["face", "who", "screenBox", "theirCam", "other"]) $(id).oncontextmenu = menu;
addEventListener("pointerdown", (e) => { if (!$("menu").contains(e.target)) $("menu").hidden = true; });
addEventListener("keydown", (e) => { if (e.key === "Escape") $("menu").hidden = true; });
$("menuVoice").oninput = () => { $("volume").value = $("menuVoice").value; tune(); loudness(); };
$("menuScreen").oninput = () => { $("screenVol").value = $("menuScreen").value; loudness(); };
$("screenVol").oninput = loudness;
$("menuMute").onclick = () => {
  if (Number($("volume").value)) { hushed = $("volume").value; $("volume").value = 0; } else $("volume").value = hushed;
  tune(); loudness(); $("menu").hidden = true;
};
$("menuClose").onclick = () => { $("menu").hidden = true; watchScreen(false); };
$("closeScreen").onclick = () => watchScreen(false);
$("watch").onclick = () => watchScreen(true);

$("chat").onclick = () => {
  const open = $("talk").hidden;
  $("talk").hidden = !open;
  $("tune").hidden = open;
  $("chat").classList.toggle("on", open);
  if (open) { unread = 0; label("chat", "Chat"); $("side").classList.add("open"); $("side").classList.remove("closed"); $("words").focus(); }
  else $("side").classList.remove("open");
};
$("say").onsubmit = (e) => {
  e.preventDefault();
  const text = $("words").value.trim();
  if (!text || !line || line.readyState !== "open") return;
  tellThem({ chat: text });
  addLine(text, true);
  $("words").value = "";
};
// wide windows show the settings from the start; narrow ones keep them behind the gear
$("gear").onclick = () => {
  const narrow = matchMedia("(max-width:720px)").matches;
  if (!$("talk").hidden) $("chat").onclick();
  else if (narrow) $("side").classList.toggle("open");
  else $("side").classList.toggle("closed");
  if (narrow && $("talk").hidden && !$("side").classList.contains("open")) $("side").classList.remove("closed");
  $("gear").setAttribute("aria-expanded", String($("side").offsetParent !== null));
};
function note(text) {
  const open = $("note").hidden || $("note").textContent !== text;
  $("note").textContent = text;
  $("note").hidden = !open;
}
$("shield").onclick = () => note("Sound, video and chat go straight between your two PCs, encrypted. STXCORE only introduces you to each other and cannot hear the call.");
$("help").onclick = () => note("Robotic or cutting out: check the ping under the timer.\\nThey can't hear you: pick your mic under Audio Settings and watch the input level.\\nBackground noise: turn on Noise suppression.\\nEcho: use headphones.");
if (app) {
  $("popout").hidden = false;
  $("popout").onclick = () => app.postMessage("popout");
  app.addEventListener("message", (e) => {
    if (e.data === "end") return finish("Call ended.", true);
    const out = e.data === "popped";
    $("popout").classList.toggle("on", out);
    $("popout").title = out ? "Put the call back in STXCORE" : "Pop out into its own window";
  });
}
$("sure").onchange = () => localStorage.setItem("sure", $("sure").checked ? "yes" : "no");
$("hangup").onclick = () => {
  if (over) return leave();
  if ($("sure").checked && connectedAt && !sureTimer) {
    label("hangup", "Sure? Click again");
    sureTimer = setTimeout(() => { sureTimer = undefined; if (!over) label("hangup", "Hang up"); }, 3000);
    return;
  }
  finish("Call ended.", true);
};
addEventListener("pagehide", () => { if (!over) navigator.sendBeacon("/call/end", JSON.stringify({ ticket })); });
start().catch((e) => finish(e.message, false));`;

const gate = `// runs on the audio thread. Learns the steady noise in each pitch band and takes it out, also while you talk,
// then shuts out what is left between words.
class Gate extends AudioWorkletProcessor {
  floor = 0.003; gain = 1; hold = 0; level = 0.65; strength = 0.7; spectral = true;

  constructor() {
    super();
    this.port.onmessage = (e) => Object.assign(this, e.data);
    const n = (this.n = 512), bins = n / 2 + 1;
    this.window = new Float32Array(n);
    for (let i = 0; i < n; i++) this.window[i] = Math.sin((Math.PI * i) / n);
    this.input = new Float32Array(n);
    this.sum = new Float32Array(n);
    this.re = new Float32Array(n);
    this.im = new Float32Array(n);
    this.power = new Float32Array(bins);
    this.noise = new Float32Array(bins).fill(-1);
    this.keep = new Float32Array(bins).fill(1);
  }

  fft(re, im, sign) {
    const n = this.n;
    for (let i = 1, j = 0; i < n; i++) {
      let bit = n >> 1;
      for (; j & bit; bit >>= 1) j ^= bit;
      j |= bit;
      if (i < j) { let t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; }
    }
    for (let size = 2; size <= n; size <<= 1) {
      const angle = (sign * 2 * Math.PI) / size, wr = Math.cos(angle), wi = Math.sin(angle);
      for (let start = 0; start < n; start += size) {
        let cr = 1, ci = 0;
        for (let k = start, m = start + size / 2; k < start + size / 2; k++, m++) {
          const tr = re[m] * cr - im[m] * ci, ti = re[m] * ci + im[m] * cr;
          re[m] = re[k] - tr; im[m] = im[k] - ti;
          re[k] += tr; im[k] += ti;
          const next = cr * wr - ci * wi;
          ci = cr * wi + ci * wr;
          cr = next;
        }
      }
    }
  }

  // takes in one block and gives back the cleaned block from a few milliseconds ago
  clean(block, out) {
    const { n, input, sum, re, im, window } = this, hop = block.length;
    input.copyWithin(0, hop);
    input.set(block, n - hop);
    for (let i = 0; i < n; i++) { re[i] = input[i] * window[i]; im[i] = 0; }
    this.fft(re, im, -1);
    const over = 1.5 + 4 * this.strength, least = Math.max(0.03, (1 - this.strength) ** 2);
    for (let b = 0; b <= n / 2; b++) {
      const now = re[b] * re[b] + im[b] * im[b];
      const power = (this.power[b] = 0.6 * this.power[b] + 0.4 * now);
      // the quietest this band gets is the noise; it may creep up slowly in case the room gets louder
      if (this.noise[b] < 0) { if (power > 0) this.noise[b] = power; }
      else this.noise[b] = power < this.noise[b] ? 0.9 * this.noise[b] + 0.1 * power : this.noise[b] * 1.0015;
      const want = this.strength && this.spectral ? Math.max(least, 1 - (over * Math.max(0, this.noise[b])) / (power + 1e-12)) : 1;
      // opens fast so words are not clipped, closes gently so it doesn't warble
      this.keep[b] += (want - this.keep[b]) * (want > this.keep[b] ? 0.7 : 0.25);
      re[b] *= this.keep[b]; im[b] *= this.keep[b];
      if (b > 0 && b < n / 2) { re[n - b] = re[b]; im[n - b] = -im[b]; }
    }
    this.fft(re, im, 1);
    const scale = hop / (n / 2) / n; // the overlapping windows add up to n / (2 * hop)
    for (let i = 0; i < n; i++) sum[i] += re[i] * window[i] * scale;
    out.set(sum.subarray(0, hop));
    sum.copyWithin(0, hop);
    sum.fill(0, n - hop);
  }

  process([input], [output]) {
    const heard = input[0];
    if (!heard) return true;
    const out = output[0];
    this.clean(heard, out);
    let total = 0;
    for (const v of out) total += v * v;
    const loud = Math.sqrt(total / out.length);
    // the floor drops to quiet at once and creeps up slowly, so talking doesn't raise it much
    this.floor = loud < this.floor ? loud : Math.min(this.floor * 1.002 + 0.000001, 0.05);
    if (loud > Math.max(this.floor * (6 - 4.5 * this.level), 0.02 - 0.019 * this.level)) this.hold = sampleRate * 0.3;
    else this.hold -= out.length;
    const want = this.hold > 0 ? 1 : Math.max(0.005, (1 - this.strength) ** 2);
    for (let i = 0; i < out.length; i++) {
      this.gain += (want - this.gain) * (want > this.gain ? 0.02 : 0.0008);
      out[i] *= this.gain;
    }
    return true;
  }
}
registerProcessor("gate", Gate);`;

const files = {
  "/room": [roomHtml, "text/html; charset=utf-8"],
  "/room.css": [roomCss, "text/css; charset=utf-8"],
  "/room-app.js": [roomScript, "text/javascript; charset=utf-8"],
  "/call-gate.js": [gate, "text/javascript; charset=utf-8"],
  "/call-rnnoise.js": [worklet, "text/javascript; charset=utf-8"],
  "/rnnoise.wasm": [wasm, "application/wasm"],
  "/call": [html, "text/html; charset=utf-8"],
  "/call.css": [css, "text/css; charset=utf-8"],
  "/call-app.js": [script, "text/javascript; charset=utf-8"],
};

export function callFile(path) {
  if (!Object.hasOwn(files, path)) return null;
  const [body, type] = files[path];
  return new Response(body, {
    headers: {
      "content-type": type,
      "cache-control": "no-store",
      "content-security-policy": "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; connect-src 'self'; media-src 'self' blob: mediastream:; img-src data:; frame-ancestors 'none'; base-uri 'none'",
      "permissions-policy": "microphone=(self), camera=(self), display-capture=(self)",
      "referrer-policy": "no-referrer",
      "x-content-type-options": "nosniff",
    },
  });
}
