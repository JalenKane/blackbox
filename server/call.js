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
    return reply(200, {
      picture: face ? face.data : "",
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
    return reply(200, call ? { id: call.id, from: call.caller } : { id: 0, from: "" });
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
<main>
  <button id="gear" aria-label="Call settings" aria-expanded="false" title="Call settings">
    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><circle cx="12" cy="12" r="3"/><path d="M10.3 3h3.4l.5 2.6 1.7 1 2.5-.9 1.7 3-2 1.7v2l2 1.7-1.7 3-2.5-.9-1.7 1-.5 2.6h-3.4l-.5-2.6-1.7-1-2.5.9-1.7-3 2-1.7v-2l-2-1.7 1.7-3 2.5.9 1.7-1z"/></svg>
  </button>
  <div id="face" aria-hidden="true">?</div>
  <h1 id="who">STXCORE</h1>
  <p id="state" role="status">Getting your microphone...</p>
  <div id="ping" title="How long a sound takes to reach them and come back" hidden></div>
  <div id="buttons">
    <button id="mute" class="icon" disabled title="Mute" aria-label="Mute"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/><path class="slash" d="M4 4l16 16"/></svg></button>
    <button id="deafen" class="icon" disabled title="Deafen" aria-label="Deafen"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 14v-2a8 8 0 0 1 16 0v2"/><rect x="3" y="14" width="4" height="6" rx="2"/><rect x="17" y="14" width="4" height="6" rx="2"/><path class="slash" d="M4 4l16 16"/></svg></button>
    <button id="hangup" class="icon" title="Hang up" aria-label="Hang up"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 15c-.5-2 .5-3.500 2-4.500 4.500-2.500 9.500-2.500 14 0 1.500 1 2.500 2.500 2 4.500l-.5 1.500-4.500-1v-3a12 12 0 0 0-8 0v3l-4.500 1z"/></svg></button>
  </div>
  <div id="tune" hidden>
    <label>Microphone <select id="input"></select></label>
    <label>Speakers <select id="output"></select></label>
    <label>Their volume <output id="volumeText"></output><input id="volume" type="range" min="0" max="200"></label>
    <label>Voice isolation <output id="isolationText"></output><input id="isolation" type="range" min="0" max="100"></label>
    <label>Mic sensitivity <output id="levelText"></output><input id="level" type="range" min="0" max="100"></label>
  </div>
  <audio id="sound" autoplay></audio>
</main>
<script src="/call-app.js"></script>
</body>
</html>`;

const css = `* { box-sizing:border-box; margin:0; padding:0; }
body { background:#08090c; color:#f2f4f8; font:15px/1.5 "Segoe UI",system-ui,sans-serif; text-align:center; }
main { min-height:100vh; display:flex; flex-direction:column; align-items:center; justify-content:center; gap:14px; padding:20px; }
#face { flex:none; width:90px; height:90px; border-radius:50%; display:flex; align-items:center; justify-content:center; font-size:44px; font-weight:700; background:#6d4ae8; border:3px solid #2c3247; }
#face.live { border-color:#3ddc97; }
h1 { font-size:22px; }
p { color:#9aa3ba; min-height:22px; max-width:300px; }
#buttons { display:flex; flex-wrap:wrap; justify-content:center; gap:10px; }
button { font:inherit; font-weight:600; color:#fff; border:0; border-radius:12px; padding:12px 22px; background:#1b1f2a; cursor:pointer; }
button:disabled { opacity:.5; cursor:default; }
button.on { background:#6d4ae8; }
#gear { position:absolute; top:12px; right:12px; padding:8px; line-height:0; }
#tune[hidden] { display:none; }
#face img { width:100%; height:100%; border-radius:50%; object-fit:cover; }
#tune { width:min(320px,100%); display:flex; flex-direction:column; gap:8px; text-align:left; color:#9aa3ba; font-size:13px; }
#tune label { display:grid; grid-template-columns:1fr auto; gap:2px 8px; }
#tune select, #tune input { grid-column:1 / -1; width:100%; accent-color:#6d4ae8; }
#tune select { font:inherit; color:#f2f4f8; background:#1b1f2a; border:0; border-radius:8px; padding:6px; }
button.icon { width:56px; height:56px; border-radius:50%; padding:0; display:flex; align-items:center; justify-content:center; }
.slash { display:none; }
.on .slash { display:inline; }
#ping { font-size:13px; font-weight:600; color:#3ddc97; }
#ping.fair { color:#f2c55c; }
#ping.bad { color:#ff5a5f; }
#hangup { background:#c2414b; }`;

const script = `"use strict";
const $ = (id) => document.getElementById(id);
// after the ticket come the choices made in STXCORE's settings
const [ticket, ...given] = location.hash.slice(1).split("&");
const chosen = new URLSearchParams(given.join("&"));
history.replaceState(null, "", location.pathname); // the ticket is not left in the address
let peer, mic, over = false, started = Date.now(), answered = false, connectedAt = 0;
let audio, sender, gateNode, rumble, micSource, micOut, theirs, boost, boosted, ringer, muted = false, deaf = false;

const number = (name, usual, most) => {
  const v = Number(chosen.get(name) ?? usual);
  return Number.isFinite(v) ? Math.min(most, Math.max(0, v)) : usual;
};
$("volume").value = number("vol", 100, 200);
$("isolation").value = number("iso", 70, 100);
$("level").value = number("sens", 65, 100);

const say = (text) => ($("state").textContent = text);
const real = (d) => d.deviceId && d.deviceId !== "default" && d.deviceId !== "communications";

// fills the two lists and returns the id of the device asked for by name, if it is there
async function devices() {
  const all = await navigator.mediaDevices.enumerateDevices();
  for (const [id, kind, wanted] of [["input", "audioinput", chosen.get("mic")], ["output", "audiooutput", chosen.get("out")]]) {
    const list = $(id), mine = all.filter((d) => d.kind === kind && real(d));
    const before = list.value || (wanted && mine.find((d) => d.label.includes(wanted))?.deviceId) || "";
    list.replaceChildren(new Option("Windows default", ""), ...mine.map((d) => new Option(d.label, d.deviceId)));
    list.value = mine.some((d) => d.deviceId === before) ? before : "";
  }
}

const listen = (id) => navigator.mediaDevices.getUserMedia({ audio: {
  ...(id ? { deviceId: { exact: id } } : {}), echoCancellation: true, autoGainControl: true,
  noiseSuppression: $("isolation").value > 0, voiceIsolation: $("isolation").value > 0 } });

function tune() {
  for (const [id, text] of [["volume", "volumeText"], ["isolation", "isolationText"], ["level", "levelText"]]) $(text).value = $(id).value + "%";
  const strength = $("isolation").value / 100;
  if (rumble) rumble.frequency.value = strength ? 60 + 100 * strength : 10;
  if (gateNode) gateNode.port.postMessage({ level: $("level").value / 100, strength });
}

// the mic goes through the filter; if this browser can't, it is sent as it is
async function filter() {
  try {
    audio = audio || new AudioContext();
    await Promise.race([audio.resume(), new Promise((r) => setTimeout(r, 1000))]);
    if (audio.state !== "running") return; // a stopped filter would send silence
    await audio.audioWorklet.addModule("/call-gate.js");
    rumble = new BiquadFilterNode(audio, { type: "highpass" });
    gateNode = new AudioWorkletNode(audio, "gate");
    micOut = audio.createMediaStreamDestination();
    rumble.connect(gateNode).connect(micOut);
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
    micSource.connect(rumble);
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
}

async function speakers() {
  const id = $("output").value;
  try {
    if ($("sound").setSinkId) await $("sound").setSinkId(id);
    if (audio && audio.setSinkId) await audio.setSinkId(id);
  } catch { say("Could not use those speakers."); }
}

// what the caller hears while the other side rings: two seconds of tone, four of quiet
function ringing(on) {
  clearInterval(ringer);
  ringer = undefined;
  if (tones) { tones.close(); tones = undefined; }
  if (!on) return;
  tones = new AudioContext();
  const beep = () => {
    const level = tones.createGain(), from = tones.currentTime;
    level.connect(tones.destination);
    level.gain.setValueAtTime(0, from);
    level.gain.linearRampToValueAtTime(0.08, from + 0.05);
    level.gain.setValueAtTime(0.08, from + 1.9);
    level.gain.linearRampToValueAtTime(0, from + 2);
    for (const frequency of [440, 480]) {
      const tone = new OscillatorNode(tones, { frequency });
      tone.connect(level);
      tone.start(from);
      tone.stop(from + 2);
    }
  };
  beep();
  ringer = setInterval(beep, 6000);
}
let tones;
async function call(path, body) {
  const response = await fetch(body ? path : path + "?ticket=" + ticket,
    body ? { method: "POST", body: JSON.stringify({ ...body, ticket }) } : undefined);
  const data = await response.json();
  if (!response.ok) throw new Error(data.error || "Something went wrong.");
  return data;
}

function label(id, text) { $(id).title = text; $(id).setAttribute("aria-label", text); }

function finish(text, tell) {
  if (over) return;
  over = true;
  clearInterval(clock);
  $("ping").hidden = true;
  ringing(false);
  if (audio) audio.close();
  $("deafen").disabled = true;
  if (tell) call("/call/end", {}).catch(() => {});
  if (mic) for (const t of mic.getTracks()) t.stop();
  if (peer) peer.close();
  $("mute").disabled = true;
  $("face").className = "";
  label("hangup", "Close");
  say(text);
  // an ordinary ending closes the window; a problem stays up to be read
  if (["Call ended.", "No answer.", "They did not answer."].includes(text)) setTimeout(() => window.close(), 1200);
}

// every second: how long the call has been going and how far away they are
async function tick() {
  if (over || !connectedAt || peer.connectionState !== "connected") return;
  const s = Math.floor((Date.now() - connectedAt) / 1000);
  say("Connected  " + Math.floor(s / 60) + ":" + String(s % 60).padStart(2, "0"));
  let ping;
  (await peer.getStats()).forEach((r) => {
    if (r.type === "candidate-pair" && r.state === "succeeded" && r.currentRoundTripTime !== undefined && (ping === undefined || r.nominated))
      ping = Math.round(r.currentRoundTripTime * 1000);
  });
  if (ping === undefined || over) return;
  const kind = ping < 90 ? "" : ping < 180 ? "fair" : "bad";
  $("ping").textContent = ping + " ms ping" + (kind === "bad" ? "  -  lagging" : "");
  $("ping").className = kind;
  $("ping").hidden = false;
}
const clock = setInterval(() => tick().catch(() => {}), 1000);

// every way of reaching this PC is gathered first, so one message each way is enough
const gathered = () => new Promise((done) => {
  if (peer.iceGatheringState === "complete") return done();
  peer.addEventListener("icegatheringstatechange", () => peer.iceGatheringState === "complete" && done());
  setTimeout(done, 4000);
});

async function start() {
  const response = await fetch("/call/state?picture=1&ticket=" + ticket);
  const first = await response.json();
  if (!response.ok) throw new Error(first.error || "Something went wrong.");
  $("who").textContent = first.other;
  $("face").textContent = first.other.slice(0, 1).toUpperCase();
  if (first.picture) {
    const image = new Image();
    image.alt = "";
    image.src = "data:image/jpeg;base64," + first.picture;
    $("face").replaceChildren(image);
  }
  try {
    mic = await listen(""); // names of devices are only given out once the mic is allowed
    await devices();
    await filter();
    tune();
    await useMic();
    await speakers();
  } catch {
    return finish("No microphone. Allow it in the box at the top, then call again.", true);
  }
  peer = new RTCPeerConnection({ iceServers: [{ urls: "stun:stun.cloudflare.com:3478" }, { urls: "stun:stun.l.google.com:19302" }] });
  sender = peer.addTrack(micOut ? micOut.stream.getAudioTracks()[0] : mic.getAudioTracks()[0], mic);
  peer.ontrack = (e) => { theirs = e.streams[0]; $("sound").srcObject = theirs; loudness(); };
  peer.onconnectionstatechange = () => {
    if (peer.connectionState === "connected") { connectedAt = connectedAt || Date.now(); $("face").className = "live"; say("Connected"); }
    else if (peer.connectionState === "failed") finish("Your two networks would not connect directly. Try Discord for this one.", true);
    else if (peer.connectionState === "disconnected") say("Reconnecting...");
  };
  $("mute").disabled = $("deafen").disabled = false;
  if (first.role === "caller") {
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
        await peer.setRemoteDescription({ type: "answer", sdp: now.answer });
      }
      if (now.role === "callee" && now.offer && !answered) {
        answered = true;
        await peer.setRemoteDescription({ type: "offer", sdp: now.offer });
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
  $("mute").className = muted || deaf ? "icon on" : "icon";
  label("deafen", deaf ? "Undeafen" : "Deafen");
  $("deafen").className = deaf ? "icon on" : "icon";
  loudness();
}
// unmuting while deafened brings the sound back too
$("mute").onclick = () => { if (deaf) deaf = muted = false; else muted = !muted; quiet(); };
$("deafen").onclick = () => { deaf = !deaf; quiet(); };
$("volume").oninput = () => { tune(); loudness(); };
$("level").oninput = tune;
$("isolation").oninput = tune;
// the browser's own noise suppression is set when the mic is opened
let filtering = $("isolation").value > 0;
$("isolation").onchange = () => {
  if (filtering === $("isolation").value > 0) return;
  filtering = !filtering;
  if (mic && !over) useMic().catch(() => say("Could not change the microphone."));
};
$("input").onchange = () => useMic().catch(() => say("Could not use that microphone."));
$("output").onchange = speakers;
navigator.mediaDevices.addEventListener("devicechange", () => devices().catch(() => {}));
tune();
$("gear").onclick = () => {
  $("tune").hidden = !$("tune").hidden;
  $("gear").setAttribute("aria-expanded", String(!$("tune").hidden));
  $("gear").className = $("tune").hidden ? "" : "on";
};
$("hangup").onclick = () => { if (over) window.close(); else finish("Call ended.", true); };
addEventListener("pagehide", () => { if (!over) navigator.sendBeacon("/call/end", JSON.stringify({ ticket })); });
start().catch((e) => finish(e.message, false));`;

const gate = `// runs on the audio thread. Learns the steady noise in each pitch band and takes it out, also while you talk,
// then shuts out what is left between words.
class Gate extends AudioWorkletProcessor {
  floor = 0.003; gain = 1; hold = 0; level = 0.65; strength = 0.7;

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
      const want = this.strength ? Math.max(least, 1 - (over * Math.max(0, this.noise[b])) / (power + 1e-12)) : 1;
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
  "/call-gate.js": [gate, "text/javascript; charset=utf-8"],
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
      "content-security-policy": "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; media-src 'self' blob: mediastream:; img-src data:; frame-ancestors 'none'; base-uri 'none'",
      "permissions-policy": "microphone=(self)",
      "referrer-policy": "no-referrer",
      "x-content-type-options": "nosniff",
    },
  });
}
