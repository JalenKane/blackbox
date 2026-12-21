// Group chats, and group voice calls of up to six people.
// In a group call every PC connects straight to every other one; this only introduces them.

const SEATS = 6;
const MEMBERS = 12;
const RING = 45; // seconds a new group call rings
const GONE = 15; // a call window that has not asked for this long has been closed

const reply = (status, body) =>
  new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json", "cache-control": "no-store" } });
const fail = (status, message) => reply(status, { error: message });
const now = () => Math.floor(Date.now() / 1000);
const validTicket = (v) => typeof v === "string" && /^[0-9a-f]{64}$/.test(v);
const random = () => [...crypto.getRandomValues(new Uint8Array(32))].map((b) => b.toString(16).padStart(2, "0")).join("");
const sha = async (text) => [...new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text)))].map((b) => b.toString(16).padStart(2, "0")).join("");
const clean = (v, most) => (typeof v === "string" ? v.replace(/[\u0000-\u001f\u007f<>]/g, "").trim().slice(0, most) : "");

async function tidy(db) {
  await db.prepare("DELETE FROM room_peers WHERE seen < ?").bind(now() - GONE).run();
  await db.prepare("DELETE FROM rooms WHERE id NOT IN (SELECT room FROM room_peers)").run();
  await db.prepare("DELETE FROM room_signals WHERE recipient NOT IN (SELECT id FROM room_peers)").run();
}

async function membersOf(db, group) {
  return (await db.prepare("SELECT name FROM group_members WHERE grp = ? ORDER BY name").bind(group).all()).results.map((r) => r.name);
}

async function friendOf(db, me, name, pair) {
  const [low, high] = pair(me, name);
  const row = await db.prepare("SELECT accepted FROM friends WHERE low = ? AND high = ?").bind(low, high).first();
  return !!(row && row.accepted);
}

// The groups someone is in, sent along with their friends list.
export async function groupsFor(db, me) {
  const mine = await db.prepare("SELECT g.id, g.name, m.read FROM group_members m JOIN chat_groups g ON g.id = m.grp WHERE m.name = ? ORDER BY g.id").bind(me).all();
  const groups = [];
  for (const g of mine.results) {
    const unread = await db.prepare("SELECT COUNT(*) AS n FROM group_messages WHERE grp = ? AND id > ? AND sender != ?").bind(g.id, g.read, me).first();
    const last = unread.n ? await db.prepare("SELECT id, sender, text FROM group_messages WHERE grp = ? ORDER BY id DESC LIMIT 1").bind(g.id).first() : null;
    const live = await db.prepare("SELECT p.name FROM room_peers p JOIN rooms r ON r.id = p.room WHERE r.grp = ? AND p.seen >= ?").bind(g.id, now() - GONE).all();
    groups.push({
      id: g.id, name: g.name, members: await membersOf(db, g.id), calling: live.results.map((r) => r.name),
      unread: unread.n, lastId: last ? last.id : 0, from: last ? last.sender : "", text: last ? last.text : "",
    });
  }
  return groups;
}

// A group call that has just started and has not been joined yet.
export async function ringingRoom(db, me) {
  const room = await db
    .prepare(`SELECT r.id, r.starter, g.name, g.id AS grp FROM rooms r JOIN chat_groups g ON g.id = r.grp JOIN group_members m ON m.grp = g.id AND m.name = ?
      WHERE r.at >= ? AND r.starter != ? AND EXISTS (SELECT 1 FROM room_peers p WHERE p.room = r.id AND p.seen >= ?)
      AND NOT EXISTS (SELECT 1 FROM room_peers p WHERE p.room = r.id AND p.name = ?) ORDER BY r.id DESC LIMIT 1`)
    .bind(me, now() - RING, me, now() - GONE, me).first();
  return room ? { id: room.id, group: room.grp, name: room.name, from: room.starter } : null;
}

// Requests from the signed-in app. Paths start with /group/.
export async function groupApp(request, path, body, db, me, pair, validName, tell, env) {
  const post = request.method === "POST";

  if (path === "/group/create" && post) {
    const name = clean(body.name, 30);
    const wanted = Array.isArray(body.members) ? [...new Set(body.members.filter(validName))] : [];
    if (!name) return fail(400, "Give the group a name.");
    if (wanted.length < 1 || wanted.length >= MEMBERS) return fail(400, `Pick between 1 and ${MEMBERS - 1} friends.`);
    for (const who of wanted) if (!(await friendOf(db, me.name, who, pair))) return fail(403, "You can only add friends.");
    const mine = await db.prepare("SELECT COUNT(*) AS n FROM group_members WHERE name = ?").bind(me.name).first();
    if (mine.n >= 20) return fail(429, "You are in too many groups. Leave one first.");
    const made = await db.prepare("INSERT INTO chat_groups (name, owner) VALUES (?, ?)").bind(name, me.name).run();
    const id = made.meta.last_row_id ?? (await db.prepare("SELECT MAX(id) AS id FROM chat_groups WHERE owner = ?").bind(me.name).first()).id;
    for (const who of [me.name, ...wanted]) await db.prepare("INSERT OR IGNORE INTO group_members (grp, name, read) VALUES (?, ?, 0)").bind(id, who).run();
    await tell(env, wanted);
    return reply(200, { id });
  }

  const id = Number(post ? body.id : new URL(request.url).searchParams.get("id")) || 0;
  const member = await db.prepare("SELECT read FROM group_members WHERE grp = ? AND name = ?").bind(id, me.name).first();
  if (!member) return fail(404, "You are not in that group.");

  if (path === "/group/add" && post) {
    if (!validName(body.name) || !(await friendOf(db, me.name, body.name, pair))) return fail(403, "You can only add friends.");
    if ((await membersOf(db, id)).length >= MEMBERS) return fail(429, "That group is full.");
    await db.prepare("INSERT OR IGNORE INTO group_members (grp, name, read) VALUES (?, ?, 0)").bind(id, body.name).run();
    await tell(env, await membersOf(db, id));
    return reply(200, {});
  }
  if (path === "/group/leave" && post) {
    await db.prepare("DELETE FROM group_members WHERE grp = ? AND name = ?").bind(id, me.name).run();
    await db.prepare("DELETE FROM room_peers WHERE name = ? AND room IN (SELECT id FROM rooms WHERE grp = ?)").bind(me.name, id).run();
    const left = await membersOf(db, id);
    if (!left.length) {
      await db.prepare("DELETE FROM chat_groups WHERE id = ?").bind(id).run();
      await db.prepare("DELETE FROM group_messages WHERE grp = ?").bind(id).run();
    }
    await tell(env, left);
    return reply(200, {});
  }
  if (path === "/group/message" && post) {
    const text = typeof body.text === "string" ? body.text.replace(/[\u0000-\u0009\u000b-\u001f\u007f]/g, "").trim().slice(0, 500) : "";
    if (!text) return fail(400, "There is nothing to send.");
    const recent = await db.prepare("SELECT COUNT(*) AS n FROM group_messages WHERE sender = ? AND at >= ?").bind(me.name, now() - 60).first();
    if (recent.n >= 30) return fail(429, "Slow down a little.");
    await db.prepare("INSERT INTO group_messages (grp, sender, text, at) VALUES (?, ?, ?, ?)").bind(id, me.name, text, now()).run();
    await db.prepare("DELETE FROM group_messages WHERE grp = ? AND id NOT IN (SELECT id FROM group_messages WHERE grp = ? ORDER BY id DESC LIMIT 200)").bind(id, id).run();
    await tell(env, (await membersOf(db, id)).filter((n) => n.toLowerCase() !== me.name.toLowerCase()), "message");
    return reply(200, {});
  }
  if (path === "/group/messages" && !post) {
    const after = Number(new URL(request.url).searchParams.get("after")) || 0;
    const rows = await db.prepare("SELECT id, sender, text, at FROM group_messages WHERE grp = ? AND id > ? ORDER BY id").bind(id, after).all();
    const newest = rows.results.length ? rows.results[rows.results.length - 1].id : 0;
    if (newest > member.read) await db.prepare("UPDATE group_members SET read = ? WHERE grp = ? AND name = ?").bind(newest, id, me.name).run();
    return reply(200, { messages: rows.results.map((m) => ({ id: m.id, mine: m.sender.toLowerCase() === me.name.toLowerCase(), text: m.text, at: m.at, from: m.sender })) });
  }
  if (path === "/group/call" && post) {
    await tidy(db);
    // one call at a time: joining hangs up whatever else was open
    await db.prepare("DELETE FROM room_peers WHERE name = ?").bind(me.name).run();
    await db.prepare("UPDATE calls SET ended = 1 WHERE caller = ? OR (callee = ? AND answered = 1)").bind(me.name, me.name).run();
    await tidy(db);
    let room = await db.prepare("SELECT id FROM rooms WHERE grp = ?").bind(id).first();
    const fresh = !room;
    if (fresh) {
      await db.prepare("INSERT OR IGNORE INTO rooms (grp, at, starter) VALUES (?, ?, ?)").bind(id, now(), me.name).run();
      room = await db.prepare("SELECT id FROM rooms WHERE grp = ?").bind(id).first();
    }
    const inside = await db.prepare("SELECT COUNT(*) AS n FROM room_peers WHERE room = ?").bind(room.id).first();
    if (inside.n >= SEATS) return fail(429, `That call is full (${SEATS} people).`);
    const ticket = random();
    await db.prepare("INSERT INTO room_peers (room, name, ticket, seen) VALUES (?, ?, ?, ?)").bind(room.id, me.name, await sha(ticket), now()).run();
    if (fresh) await tell(env, (await membersOf(db, id)).filter((n) => n.toLowerCase() !== me.name.toLowerCase()), "ring");
    return reply(200, { ticket });
  }
  return fail(404, "Not found.");
}

// Requests from a group call window, which has a ticket and no sign-in.
export async function roomWindow(request, path, body, db) {
  const get = request.method === "GET";
  const query = new URL(request.url).searchParams;
  const ticket = get ? query.get("ticket") : body.ticket;
  if (!validTicket(ticket)) return fail(401, "This call is over.");
  const me = await db.prepare("SELECT id, room, name, seen FROM room_peers WHERE ticket = ?").bind(await sha(ticket)).first();
  if (!me) return fail(404, "This call is over.");

  if (path === "/room/state" && get) {
    if (me.seen < now() - 4) await db.prepare("UPDATE room_peers SET seen = ? WHERE id = ?").bind(now(), me.id).run();
    const have = new Set((query.get("have") || "").split(",").map(Number));
    const rows = await db.prepare("SELECT id, name FROM room_peers WHERE room = ? AND seen >= ? ORDER BY id").bind(me.room, now() - GONE).all();
    const peers = [];
    for (const p of rows.results) {
      // a picture is big, so it is sent once
      const picture = have.has(p.id) ? null : await db.prepare("SELECT data FROM avatars WHERE name = ?").bind(p.name).first();
      peers.push({ id: p.id, name: p.name, picture: picture ? picture.data : "" });
    }
    const signals = await db.prepare("SELECT id, sender, kind, sdp FROM room_signals WHERE recipient = ? ORDER BY id").bind(me.id).all();
    for (const s of signals.results) await db.prepare("DELETE FROM room_signals WHERE id = ?").bind(s.id).run();
    const group = await db.prepare("SELECT g.name FROM rooms r JOIN chat_groups g ON g.id = r.grp WHERE r.id = ?").bind(me.room).first();
    return reply(200, { me: me.id, group: group ? group.name : "Group", peers, signals: signals.results.map((s) => ({ from: s.sender, kind: s.kind, sdp: s.sdp })) });
  }
  if (path === "/room/signal" && !get) {
    const { sdp, kind } = body;
    if (typeof sdp !== "string" || !sdp.startsWith("v=0") || sdp.length > 20000 || (kind !== "offer" && kind !== "answer")) return fail(400, "Bad request.");
    const to = await db.prepare("SELECT id FROM room_peers WHERE id = ? AND room = ?").bind(Number(body.to) || 0, me.room).first();
    if (to) await db.prepare("INSERT INTO room_signals (sender, recipient, kind, sdp) VALUES (?, ?, ?, ?)").bind(me.id, to.id, kind, sdp).run();
    return reply(200, {});
  }
  if (path === "/room/leave" && !get) {
    await db.prepare("DELETE FROM room_peers WHERE id = ?").bind(me.id).run();
    await tidy(db);
    return reply(200, {});
  }
  return fail(404, "Not found.");
}

// ------------------------------------------------------------ the group call window

export const roomHtml = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>STXCORE group call</title>
<link rel="stylesheet" href="/room.css">
</head>
<body>
<header><b>STXCORE</b><button id="popout" hidden title="Pop out into its own window">Pop out</button></header>
<main>
  <h1 id="group">Group call</h1>
  <p id="state">Joining...</p>
  <div id="screens" hidden></div>
  <div id="people"></div>
</main>
<footer>
  <button id="camera">Camera</button>
  <button id="screen">Share screen</button>
  <button id="mute">Mute</button>
  <button id="deafen">Deafen</button>
  <button id="hangup">Leave</button>
</footer>
<div id="menu" hidden><label><span id="menuName"></span><input id="menuVolume" type="range" min="0" max="200"></label></div>
<script src="/room-app.js"></script>
</body>
</html>`;

export const roomCss = `:root { color-scheme:dark; }
* { box-sizing:border-box; }
[hidden] { display:none !important; }
body { margin:0; height:100vh; display:flex; flex-direction:column; background:#0b0a12; color:#fff; font:14px "Segoe UI Variable Display","Segoe UI",sans-serif; user-select:none; }
header { display:flex; justify-content:space-between; align-items:center; padding:12px 16px; letter-spacing:4px; border-bottom:1px solid #1f1d2e; }
main { flex:1; overflow:auto; text-align:center; padding:12px; }
h1 { margin:8px 0 2px; font-size:20px; }
#state { color:#8d8aa5; margin:0 0 16px; }
#people { display:flex; flex-wrap:wrap; justify-content:center; gap:20px; }
#screens { display:flex; flex-wrap:wrap; justify-content:center; gap:12px; margin-bottom:18px; }
.share { position:relative; width:min(560px,100%); }
.share video { width:100%; max-height:46vh; background:#000; border-radius:12px; display:block; cursor:zoom-in; }
.share b { position:absolute; left:8px; top:8px; padding:3px 9px; border-radius:8px; background:#000b; font-size:12px; font-weight:600; }
.share.big { width:100%; }
.share.big video { max-height:78vh; cursor:zoom-out; }
.cam { width:96px; height:96px; margin:0 auto 8px; border-radius:50%; object-fit:cover; border:3px solid #6d4cff; display:block; transition:box-shadow .12s; }
.talking .cam { border-color:#3ddc97; box-shadow:0 0 0 5px #3ddc97, 0 0 28px #3ddc97aa; }
.person { width:120px; }
.face { width:96px; height:96px; margin:0 auto 8px; border-radius:50%; display:flex; align-items:center; justify-content:center; font-size:40px; font-weight:700; background:#241d3f; border:3px solid #6d4cff; overflow:hidden; transition:box-shadow .12s; }
.face img { width:100%; height:100%; object-fit:cover; }
.talking .face { border-color:#3ddc97; box-shadow:0 0 0 5px #3ddc97, 0 0 28px #3ddc97aa; }
.person small { display:block; color:#8d8aa5; }
footer { display:flex; justify-content:center; gap:10px; padding:14px; }
button { background:#1b1930; color:#fff; border:1px solid #2e2b45; border-radius:12px; padding:10px 18px; font:inherit; cursor:pointer; letter-spacing:0; }
button.on { background:#6d4cff; border-color:#6d4cff; }
#hangup { background:#d63045; border-color:#d63045; }
#menu { position:fixed; background:#1b1930; border:1px solid #2e2b45; border-radius:12px; padding:12px; width:220px; }
#menu input { width:100%; accent-color:#7c5cff; }`;

export const roomScript = `"use strict";
const $ = (id) => document.getElementById(id);
const chosen = new URLSearchParams(location.hash.slice(1));
const ticket = location.hash.slice(1).split("&")[0];
history.replaceState(null, "", location.pathname); // the ticket is not left in the address
const app = window.chrome && window.chrome.webview;
const leave = () => (app ? app.postMessage("close") : chosen.has("phone") ? location.replace("/m") : window.close());
const number = (name, usual, most) => {
  const v = Number(chosen.get(name) ?? usual);
  return Number.isFinite(v) ? Math.min(most, Math.max(0, v)) : usual;
};
const strength = number("iso", 70, 100) / 100, sensitivity = number("sens", 65, 100) / 100, usualVolume = number("vol", 100, 200);
const people = new Map(); // by their seat number
let camTrack, screenTrack, soundTrack;
let audio, mic, send, micLevel, me = 0, over = false, muted = false, deaf = false, menuFor, told = "";

// the mic goes through the AI noise filter and the gate; if this browser can't, it is sent as it is
async function openMic() {
  const name = chosen.get("mic");
  let id;
  const ask = (deviceId) => navigator.mediaDevices.getUserMedia({ audio: { ...(deviceId ? { deviceId: { exact: deviceId } } : {}), echoCancellation: true, autoGainControl: true, noiseSuppression: false } });
  mic = await ask();
  if (name) {
    id = (await navigator.mediaDevices.enumerateDevices()).find((d) => d.kind === "audioinput" && d.label.includes(name))?.deviceId;
    if (id) { for (const t of mic.getTracks()) t.stop(); mic = await ask(id); }
  }
  send = mic.getAudioTracks()[0];
  try {
    audio = new AudioContext({ sampleRate: 48000 });
    await Promise.race([audio.resume(), new Promise((r) => setTimeout(r, 1000))]);
    if (audio.state !== "running") return;
    await audio.audioWorklet.addModule("/call-gate.js");
    const source = audio.createMediaStreamSource(mic);
    const rumble = new BiquadFilterNode(audio, { type: "highpass", frequency: strength ? 60 + 100 * strength : 10 });
    const gate = new AudioWorkletNode(audio, "gate");
    let denoiser;
    if (strength) try {
      const file = await fetch("/rnnoise.wasm");
      if (!file.ok) throw new Error("no filter");
      const wasmBinary = await file.arrayBuffer();
      await audio.audioWorklet.addModule("/call-rnnoise.js");
      denoiser = new AudioWorkletNode(audio, "@sapphi-red/web-noise-suppressor/rnnoise",
        { channelCount: 1, channelCountMode: "explicit", outputChannelCount: [1], processorOptions: { maxChannels: 1, wasmBinary } });
    } catch { denoiser = undefined; }
    gate.port.postMessage({ level: sensitivity, strength, spectral: !denoiser });
    const out = audio.createMediaStreamDestination();
    micLevel = new AnalyserNode(audio, { fftSize: 256 });
    if (denoiser) source.connect(rumble).connect(denoiser).connect(gate);
    else source.connect(rumble).connect(gate);
    gate.connect(out);
    gate.connect(micLevel);
    send = out.stream.getAudioTracks()[0];
  } catch {}
}

async function speakers(element) {
  const name = chosen.get("out");
  if (!name) return;
  try {
    const id = (await navigator.mediaDevices.enumerateDevices()).find((d) => d.kind === "audiooutput" && d.label.includes(name))?.deviceId;
    if (!id) return;
    if (element.setSinkId) await element.setSinkId(id);
    if (audio && audio.setSinkId) await audio.setSinkId(id);
  } catch {}
}

function tile(id, name, picture) {
  const box = document.createElement("div"), face = document.createElement("div"), label = document.createElement("div"), note = document.createElement("small");
  box.className = "person";
  face.className = "face";
  face.textContent = name.slice(0, 1).toUpperCase();
  if (picture) {
    const image = new Image();
    image.alt = "";
    image.src = "data:image/jpeg;base64," + picture;
    face.replaceChildren(image);
  }
  label.textContent = id === me ? name + " (you)" : name;
  const video = document.createElement("video");
  video.className = "cam";
  video.autoplay = video.muted = video.hidden = true;
  video.playsInline = true;
  box.append(face, video, label, note);
  $("people").append(box);
  return { id, name, picture, box, face, camVideo: video, note, volume: usualVolume, spoke: 0 };
}

// up to 100% plays the normal way, which echo cancelling knows best; louder goes through an amplifier
function loudness(p) {
  if (!p.sound) return;
  const volume = p.volume / 100, louder = volume > 1 && audio && audio.state === "running";
  if (louder && !p.boost) {
    const limiter = new DynamicsCompressorNode(audio, { threshold: -3, knee: 0, ratio: 20 });
    p.boost = new GainNode(audio);
    audio.createMediaStreamSource(p.sound.srcObject).connect(p.boost).connect(limiter).connect(audio.destination);
  }
  if (p.boost) p.boost.gain.value = louder && !deaf ? volume : 0;
  p.sound.volume = Math.min(1, volume);
  p.sound.muted = deaf || !!louder;
}

function connectTo(p, offering) {
  p.peer = new RTCPeerConnection({ iceServers: [{ urls: "stun:stun.cloudflare.com:3478" }, { urls: "stun:stun.l.google.com:19302" }] });
  p.peer.addTrack(send, mic);
  // the same four lines are made on both sides, in the same order: voice, camera, screen, the screen's sound
  if (offering) {
    p.peer.addTransceiver("video", { direction: "sendrecv" });
    p.peer.addTransceiver("video", { direction: "sendrecv" });
    p.peer.addTransceiver("audio", { direction: "sendrecv" });
    wire(p);
  }
  // what is switched on right now travels on a small side channel, so a stopped camera disappears at once
  p.chan = p.peer.createDataChannel("c", { negotiated: true, id: 0 });
  p.chan.onopen = () => tellState(p);
  p.chan.onmessage = (e) => {
    try { const s = JSON.parse(e.data); p.camOn = !!s.cam; p.scrOn = !!s.scr; show(p); } catch {}
  };
  p.peer.ontrack = (e) => {
    if (e.track.kind === "audio" && p.peer.getTransceivers().indexOf(e.transceiver) === 3) {
      p.shareSound = new Audio();
      p.shareSound.autoplay = true;
      p.shareSound.srcObject = new MediaStream([e.track]);
      p.shareSound.muted = deaf;
      speakers(p.shareSound);
      return;
    }
    if (e.track.kind === "video") {
      const mine = p.peer.getTransceivers().indexOf(e.transceiver) === 1 ? "cam" : "scr";
      if (mine === "cam") p.camVideo.srcObject = new MediaStream([e.track]);
      else {
        if (!p.scrWrap) {
          const wrap = document.createElement("div"), screen = document.createElement("video"), tag = document.createElement("b");
          wrap.className = "share";
          screen.autoplay = screen.muted = screen.playsInline = true;
          tag.textContent = p.name + "'s screen";
          wrap.onclick = () => wrap.classList.toggle("big");
          wrap.append(screen, tag);
          $("screens").append(wrap);
          p.scrWrap = wrap;
          p.scrVideo = screen;
          wrap.hidden = !p.scrOn;
        }
        p.scrVideo.srcObject = new MediaStream([e.track]);
      }
      return;
    }
    const stream = e.streams[0] || new MediaStream([e.track]);
    p.sound = new Audio();
    p.sound.autoplay = true;
    p.sound.srcObject = stream;
    speakers(p.sound);
    if (audio && audio.state === "running") {
      p.level = new AnalyserNode(audio, { fftSize: 256 });
      audio.createMediaStreamSource(stream).connect(p.level);
    }
    loudness(p);
  };
  p.peer.onconnectionstatechange = () => {
    p.note.textContent = p.peer.connectionState === "failed" ? "can't connect" : p.peer.connectionState === "connected" ? "" : "connecting...";
  };
  p.note.textContent = "connecting...";
}

// every way of reaching this PC is gathered first, so one message each way is enough
const gathered = (peer) => new Promise((done) => {
  if (peer.iceGatheringState === "complete") return done();
  peer.addEventListener("icegatheringstatechange", () => peer.iceGatheringState === "complete" && done());
  setTimeout(done, 4000);
});

const post = (path, body) => fetch(path, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify({ ticket, ...body }) });

async function describe(p, kind) {
  await p.peer.setLocalDescription(kind === "offer" ? await p.peer.createOffer() : await p.peer.createAnswer());
  await gathered(p.peer);
  await post("/room/signal", { to: p.id, kind, sdp: p.peer.localDescription.sdp });
}

// finds the camera and screen lines (the 2nd and 3rd), turns them both ways and puts on what is already being sent
function wire(p) {
  const lines = p.peer.getTransceivers();
  [p.cam, p.scr, p.snd] = [lines[1], lines[2], lines[3]];
  for (const line of [p.cam, p.scr, p.snd]) if (line) line.direction = "sendrecv";
  if (camTrack && p.cam) p.cam.sender.replaceTrack(camTrack).catch(() => {});
  if (screenTrack && p.scr) { p.scr.sender.replaceTrack(screenTrack).catch(() => {}); tune(p); }
  if (soundTrack && p.snd) p.snd.sender.replaceTrack(soundTrack).catch(() => {});
}

const tellState = (p) => { if (p.chan && p.chan.readyState === "open") p.chan.send(JSON.stringify({ cam: !!camTrack, scr: !!screenTrack })); };
const tellAll = () => { for (const p of people.values()) tellState(p); };

// someone's camera replaces their picture in their circle, and a shared screen goes above the circles
function show(p) {
  p.camVideo.hidden = !p.camOn;
  p.face.hidden = !!p.camOn;
  if (p.scrWrap) p.scrWrap.hidden = !p.scrOn;
  $("screens").hidden = ![...people.values()].some((x) => x.scrWrap && x.scrOn);
  if (p.camOn) p.camVideo.play().catch(() => {});
}

// the screen is sent to everyone, so the size and speed are kept modest
async function tune(p) {
  try {
    const q = p.scr.sender.getParameters();
    q.degradationPreference = "maintain-resolution";
    if (q.encodings && q.encodings[0]) Object.assign(q.encodings[0], { maxBitrate: 3500000, maxFramerate: 30 });
    await p.scr.sender.setParameters(q);
  } catch {}
}

async function camera() {
  if (camTrack) { camTrack.stop(); camTrack = undefined; }
  else {
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ video: { width: { ideal: 1280 }, height: { ideal: 720 } } });
      if (over) return stream.getTracks().forEach((t) => t.stop());
      camTrack = stream.getVideoTracks()[0];
    } catch { $("state").textContent = "No camera found, or it is not allowed."; return; }
  }
  for (const p of people.values()) if (p.cam) p.cam.sender.replaceTrack(camTrack || null).catch(() => {});
  const mine = people.get(me);
  if (mine) { mine.camOn = !!camTrack; mine.camVideo.srcObject = camTrack ? new MediaStream([camTrack]) : null; show(mine); }
  $("camera").classList.toggle("on", !!camTrack);
  tellAll();
}

async function stopScreen() {
  if (!screenTrack) return;
  screenTrack.stop();
  screenTrack = undefined;
  for (const p of people.values()) {
    if (p.scr) p.scr.sender.replaceTrack(null).catch(() => {});
    if (p.snd) p.snd.sender.replaceTrack(null).catch(() => {});
  }
  if (soundTrack) soundTrack.stop();
  soundTrack = undefined;
  $("screen").classList.remove("on");
  $("screen").textContent = "Share screen";
  tellAll();
}

async function screen() {
  if (screenTrack) return stopScreen();
  try {
    // the PC's sound goes along only where the call's own sound can be left out, or everyone would hear themselves
    const canSkipCall = !!navigator.mediaDevices.getSupportedConstraints().restrictOwnAudio;
    const stream = await navigator.mediaDevices.getDisplayMedia({
      video: { cursor: "always", frameRate: { ideal: 30, max: 30 }, width: { max: 1920 }, height: { max: 1080 } },
      audio: canSkipCall ? { restrictOwnAudio: true, echoCancellation: false, noiseSuppression: false, autoGainControl: false } : false,
    });
    if (over) return stream.getTracks().forEach((t) => t.stop());
    screenTrack = stream.getVideoTracks()[0];
    soundTrack = stream.getAudioTracks()[0];
    screenTrack.contentHint = "motion";
    screenTrack.onended = () => stopScreen();
    for (const p of people.values()) if (p.scr) {
      await p.scr.sender.replaceTrack(screenTrack).catch(() => {});
      if (soundTrack && p.snd) p.snd.sender.replaceTrack(soundTrack).catch(() => {});
      tune(p);
    }
    $("screen").classList.add("on");
    $("screen").textContent = "Stop sharing";
    tellAll();
  } catch { $("state").textContent = "Could not share the screen."; }
}
$("camera").onclick = camera;
$("screen").onclick = screen;

function drop(p) {
  if (p.scrWrap) p.scrWrap.remove();
  if (p.peer) p.peer.close();
  if (p.sound) p.sound.srcObject = null;
  if (p.shareSound) p.shareSound.srcObject = null;
  if (p.boost) p.boost.disconnect();
  p.box.remove();
  people.delete(p.id);
}

async function poll() {
  if (over) return;
  try {
    const response = await fetch("/room/state?ticket=" + ticket + "&have=" + [...people.keys()].join(","));
    const now = await response.json();
    if (!response.ok) return finish(now.error || "This call is over.");
    me = now.me;
    $("group").textContent = now.group;
    for (const other of now.peers) {
      if (people.has(other.id)) continue;
      const p = tile(other.id, other.name, other.picture);
      people.set(p.id, p);
      // whoever joined later rings the ones already there
      if (p.id < me) { connectTo(p, true); describe(p, "offer").catch(() => {}); }
    }
    for (const p of [...people.values()]) if (!now.peers.some((o) => o.id === p.id)) drop(p);
    for (const s of now.signals) {
      const p = people.get(s.from);
      if (!p) continue;
      if (s.kind === "offer") {
        if (p.peer) p.peer.close();
        connectTo(p, false);
        await p.peer.setRemoteDescription({ type: "offer", sdp: s.sdp });
        wire(p);
        describe(p, "answer").catch(() => {});
      } else if (p.peer && p.peer.signalingState === "have-local-offer") await p.peer.setRemoteDescription({ type: "answer", sdp: s.sdp });
    }
    $("state").textContent = people.size > 1 ? people.size + " in the call" : "Waiting for others to join...";
  } catch {}
  setTimeout(poll, 1500);
}

function level(analyser) {
  if (!analyser) return 0;
  const samples = new Float32Array(analyser.fftSize);
  analyser.getFloatTimeDomainData(samples);
  let total = 0;
  for (const v of samples) total += v * v;
  return Math.min(1, Math.sqrt(total / samples.length) * 6);
}

// rings round whoever is talking, and the same for the overlay STXCORE puts on the screen
setInterval(() => {
  if (over) return;
  const shown = [];
  for (const p of people.values()) {
    const loud = p.id === me ? (muted || deaf ? 0 : level(micLevel)) : level(p.level);
    if (loud > 0.06) p.spoke = Date.now();
    const talking = Date.now() - p.spoke < 350;
    p.box.classList.toggle("talking", talking);
    shown.push({ n: p.name, t: talking, p: p.picture });
  }
  const text = JSON.stringify(shown);
  if (app && text !== told) { told = text; app.postMessage("overlay:" + text); }
}, 80);

function quiet() {
  if (send) send.enabled = !muted && !deaf;
  $("mute").classList.toggle("on", muted || deaf);
  $("deafen").classList.toggle("on", deaf);
  for (const p of people.values()) { loudness(p); if (p.shareSound) p.shareSound.muted = deaf; }
}
$("mute").onclick = () => { if (deaf) deaf = muted = false; else muted = !muted; quiet(); };
$("deafen").onclick = () => { deaf = !deaf; quiet(); };

function finish(text) {
  if (over) return;
  over = true;
  for (const p of [...people.values()]) drop(p);
  if (mic) for (const t of mic.getTracks()) t.stop();
  for (const t of [camTrack, screenTrack, soundTrack]) t && t.stop();
  $("camera").disabled = $("screen").disabled = true;
  $("mute").disabled = $("deafen").disabled = true;
  $("state").textContent = text;
  if (app) app.postMessage("overlay:[]");
  if (text === "Call ended.") setTimeout(leave, 600);
}
$("hangup").onclick = () => {
  if (over) return leave();
  post("/room/leave", {}).catch(() => {});
  finish("Call ended.");
};
addEventListener("pagehide", () => { if (!over) navigator.sendBeacon("/room/leave", JSON.stringify({ ticket })); });

addEventListener("contextmenu", (e) => {
  e.preventDefault();
  const p = [...people.values()].find((x) => x.box.contains(e.target));
  if (!p || p.id === me) return;
  menuFor = p;
  $("menuName").textContent = p.name + "'s volume";
  $("menuVolume").value = p.volume;
  $("menu").hidden = false;
  $("menu").style.left = Math.max(8, Math.min(e.clientX, innerWidth - 230)) + "px";
  $("menu").style.top = Math.max(8, Math.min(e.clientY, innerHeight - 90)) + "px";
});
addEventListener("pointerdown", (e) => { if (!$("menu").contains(e.target)) $("menu").hidden = true; });
$("menuVolume").oninput = () => { if (menuFor) { menuFor.volume = Number($("menuVolume").value); loudness(menuFor); } };

if (app) {
  $("popout").hidden = false;
  $("popout").onclick = () => app.postMessage("popout");
  app.addEventListener("message", (e) => {
    if (e.data === "end") { post("/room/leave", {}).catch(() => {}); return finish("Call ended."); }
    $("popout").textContent = e.data === "popped" ? "Put back" : "Pop out";
  });
}
openMic().then(poll, () => finish("No microphone. Allow it in Windows settings, then join again."));`;
