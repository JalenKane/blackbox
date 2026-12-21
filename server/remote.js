// The phone's "PC" tab: a direct, encrypted connection to your own PC. The PC checks the PIN and does the work.
// Served as /m/pc.js; it uses el, api, toast and attempt from app.js.

export const pcScript = String.raw`"use strict";
const pc = (() => {
  let peer, channel, root, page = "screen", ready = false, stream = null, stats = null, listing = null, getting = null, saved = null, zoom = false, drag = false, full = false;
  let info = null, windows = null, clip = "", follow = false, pin_ = "", mods = [], editing = false;
  const load = (key, or) => { try { return JSON.parse(localStorage.getItem("stx." + key)) ?? or; } catch { return or; } };
  const keep = (key, value) => localStorage.setItem("stx." + key, JSON.stringify(value));
  const prefs = load("mouse", { speed: 1.4, precise: false, gestures: { up: "win+tab", down: "win+d", left: "alt+shift+tab", right: "alt+tab" } });

  const send = (message) => { if (channel?.readyState === "open") channel.send(JSON.stringify(message)); };
  const size = (n) => n > 1048576 ? (n / 1048576).toFixed(1) + " MB" : Math.max(1, Math.round(n / 1024)) + " KB";

  function close() {
    ready = full = false;
    info = windows = null;
    mods = [];
    document.body.classList.remove("full");
    stream = stats = listing = getting = saved = null;
    const old = peer;
    peer = channel = null;
    old?.close();
  }

  async function connect(pin) {
    close();
    render("Connecting...");
    const mine = peer = new RTCPeerConnection({ iceServers: [{ urls: "stun:stun.cloudflare.com:3478" }, { urls: "stun:stun.l.google.com:19302" }] });
    try {
      mine.addTransceiver("video", { direction: "recvonly" });
      mine.ontrack = (e) => { stream = new MediaStream([e.track]); if (page === "screen") render(); };
      channel = mine.createDataChannel("cmd");
      channel.onopen = () => { pin_ = pin; send({ t: "pin", pin }); };
      channel.onmessage = (e) => heard(JSON.parse(e.data));
      channel.onclose = () => { if (peer === mine) { close(); render(); toast("Disconnected from your PC"); } };
      await mine.setLocalDescription(await mine.createOffer());
      await new Promise((done) => {
        if (mine.iceGatheringState === "complete") return done();
        mine.addEventListener("icegatheringstatechange", () => mine.iceGatheringState === "complete" && done());
        setTimeout(done, 3000);
      });
      await api("/phone/remote", { offer: mine.localDescription.sdp });
      let answer = "";
      for (let i = 0; i < 30 && !answer && peer === mine; i++) {
        await new Promise((r) => setTimeout(r, 1000));
        answer = (await api("/phone/remote")).answer;
      }
      if (peer !== mine) return;
      if (answer.startsWith("no:")) throw new Error(answer.slice(3));
      if (!answer) throw new Error("Your PC didn't answer. Is STXCORE up to date and running?");
      await mine.setRemoteDescription({ type: "answer", sdp: answer });
      setTimeout(() => { if (peer === mine && !ready) { close(); render(); toast("Couldn't reach your PC from this network."); } }, 20000);
    } catch (e) {
      if (peer === mine) { close(); render(); }
      throw e;
    }
  }

  function heard(m) {
    if (m.t === "pin") {
      if (!m.ok) { const locked = m.locked; close(); render(); toast(locked ? "Too many wrong PINs. Wait 15 minutes." : "Wrong PIN."); return; }
      ready = true;
      send({ t: "stats" });
      send({ t: "info" });
      if (follow) send({ t: "clip-follow", on: true });
      show(page);
    } else if (m.t === "stats") { stats = m; if (page === "stats") render(); }
    else if (m.t === "list") { listing = m; if (page === "files") render(); }
    else if (m.t === "file") { getting = { name: m.name, size: m.size, got: 0, parts: [] }; saved = null; render(); }
    else if (m.t === "chunk" && getting) {
      const bytes = Uint8Array.from(atob(m.d), (c) => c.charCodeAt(0));
      getting.parts.push(bytes);
      getting.got += bytes.length;
      const line = root.querySelector(".progress");
      if (line) line.textContent = getting.name + ": " + Math.floor(100 * getting.got / Math.max(1, getting.size)) + "%";
    } else if (m.t === "eof" && getting) {
      if (saved) URL.revokeObjectURL(saved.url);
      saved = { name: getting.name, url: URL.createObjectURL(new Blob(getting.parts, { type: "application/octet-stream" })) };
      getting = null;
      render();
    } else if (m.t === "error") { getting = null; toast(m.text); }
    else if (m.t === "note") toast(m.text);
    else if (m.t === "info") { info = m; if (page === "tools") render(); }
    else if (m.t === "windows") { windows = m.items; if (page === "apps") render(); }
    else if (m.t === "clip") { clip = m.text; navigator.clipboard?.writeText(m.text).catch(() => {}); toast("PC clipboard received"); if (page === "tools") render(); }
    else if (m.t === "reconnect") { const again = pin_; setTimeout(() => attempt(() => connect(again)), 800); }
  }

  function show(next) {
    if (page === "screen" && next !== "screen") send({ t: "screen", on: false });
    page = next;
    if (next === "screen") send({ t: "screen", on: true });
    if (next === "files" && !listing) send({ t: "roots" });
    if (next === "apps") send({ t: "windows" });
    if (next === "tools") send({ t: "info" });
    render();
  }

  const tile = (name, value, about) => el("div", { className: "card tile" }, el("small", { textContent: name }), el("b", { textContent: value }), el("small", { textContent: about || " " }));
  const number = (v, unit) => v === null || v === undefined ? "-" : Math.round(v) + unit;

  function statsPage() {
    if (!stats) return [el("p", { className: "dim", textContent: "Reading..." })];
    return [el("div", { className: "tiles" },
      tile("FPS", number(stats.fps, ""), stats.game || "No game running"),
      tile("CPU", number(stats.cpu, "%")),
      tile("GPU", number(stats.gpu, "%"), stats.gpuName),
      tile("GPU temperature", number(stats.temp, "\u00B0C")),
      tile("RAM", stats.ram.toFixed(1) + " GB", "of " + stats.ramTotal.toFixed(0) + " GB"),
      tile("Video memory", stats.vram === null ? "-" : stats.vram.toFixed(1) + " GB"))];
  }

  const input = (k, more) => send({ t: "input", k, ...more });
  // "ctrl+shift+esc" -> modifiers and a key
  function combo(text) {
    const parts = text.split("+");
    const last = parts.pop();
    if (["ctrl", "alt", "shift", "win"].includes(last)) input("combo", { mods: [...parts, last], key: "" });
    else input("combo", { mods: parts, key: last });
  }
  // a macro is steps separated by commas: ctrl+c, wait 500, "hello", enter
  async function run(macro) {
    for (const raw of macro.split(",")) {
      const step = raw.trim();
      if (!step) continue;
      const wait = /^wait (\d+)$/i.exec(step);
      if (wait) await new Promise((r) => setTimeout(r, Math.min(5000, Number(wait[1]))));
      else if (step.length > 1 && step.startsWith('"') && step.endsWith('"')) input("type", { text: step.slice(1, -1) });
      else combo(step.toLowerCase());
      await new Promise((r) => setTimeout(r, 60));
    }
  }
  const button = (label, click, on) => el("button", { textContent: label, className: on ? "go" : "", onclick: click });
  const keys = (...kids) => el("div", { className: "keys" }, ...kids);
  const head = (text) => el("small", { textContent: text });

  // finger handling for the touchpad and for the picture in trackpad mode
  function touchpad(area) {
    const fingers = new Map();
    let count = 0, moved = 0, began = 0, held = false, holding = 0, lastTap = 0, total = { x: 0, y: 0 }, pending = { x: 0, y: 0 }, wheel = 0, sent = 0;
    area.addEventListener("contextmenu", (e) => e.preventDefault());
    area.addEventListener("pointerdown", (e) => {
      area.setPointerCapture?.(e.pointerId);
      fingers.set(e.pointerId, { x: e.clientX, y: e.clientY });
      if (fingers.size === 1) {
        count = 1; moved = 0; began = Date.now(); total = { x: 0, y: 0 };
        // tap, then touch again and stay: hold the button to drag
        holding = setTimeout(() => { if (moved < 8 && fingers.size === 1) { held = true; input("down"); toast("Holding. Lift to let go."); } }, began - lastTap < 350 ? 120 : 600);
      } else { count = Math.max(count, fingers.size); clearTimeout(holding); }
    });
    area.addEventListener("pointermove", (e) => {
      const was = fingers.get(e.pointerId);
      if (!was) return;
      const dx = e.clientX - was.x, dy = e.clientY - was.y;
      fingers.set(e.pointerId, { x: e.clientX, y: e.clientY });
      moved += Math.abs(dx) + Math.abs(dy);
      if (moved > 8 && !held) clearTimeout(holding);
      if (count === 1) {
        const speed = prefs.speed * (prefs.precise ? 0.35 : 1);
        pending.x += dx * speed; pending.y += dy * speed;
      } else if (count === 2) wheel += dy / 2;
      else { total.x += dx / count; total.y += dy / count; }
      if (Date.now() - sent < 30) return;
      sent = Date.now();
      const x = Math.trunc(pending.x), y = Math.trunc(pending.y);
      if (x || y) { input("by", { x, y }); pending.x -= x; pending.y -= y; }
      if (Math.abs(wheel) >= 1) { input("scroll", { y: -Math.round(wheel * 12) }); wheel = 0; }
    });
    const up = (e) => {
      if (!fingers.delete(e.pointerId) || fingers.size) return;
      clearTimeout(holding);
      if (held) { held = false; input("up"); return; }
      if (count >= 3 && Math.max(Math.abs(total.x), Math.abs(total.y)) > 30) {
        const way = Math.abs(total.x) > Math.abs(total.y) ? (total.x > 0 ? "right" : "left") : (total.y > 0 ? "down" : "up");
        if (prefs.gestures[way]) run(prefs.gestures[way]);
      } else if (moved < 10 && Date.now() - began < 400 && e.type === "pointerup") {
        input(count === 2 ? "right" : count === 3 ? "middle" : "click");
        lastTap = Date.now();
      }
    };
    area.addEventListener("pointerup", up);
    area.addEventListener("pointercancel", up);
    return area;
  }

  function toolbar() {
    const items = load("bar", ["ctrl+c", "ctrl+v", "ctrl+z", "alt+tab", "win+d", "esc"]);
    return keys(
      ...items.map((item, i) => button(item.includes(":") ? item.slice(0, item.indexOf(":")) : item, () => {
        if (editing) { items.splice(i, 1); keep("bar", items); render(); }
        else run(item.includes(":") ? item.slice(item.indexOf(":") + 1) : item);
      }, editing)),
      button(editing ? "Done" : "Edit", () => { editing = !editing; render(); }),
      editing && button("+ Add", () => {
        const macro = prompt('Shortcut or macro. Examples:\nctrl+shift+esc\nwin+r, wait 500, "notepad", enter');
        if (!macro) return;
        const name = prompt("Name for the button", macro.slice(0, 12));
        items.push((name || macro).replace(/:/g, " ") + ":" + macro);
        keep("bar", items);
        render();
      }));
  }

  const mouseKeys = () => keys(
    button("Left", () => input("click")), button("Middle", () => input("middle")), button("Right", () => input("right")),
    button("Double", () => input("double")), button("Hold", (e) => { const on = e.target.classList.toggle("go"); input(on ? "down" : "up"); }));

  function padPage() {
    const slider = el("input", { type: "range", min: "0.4", max: "3.5", step: "0.1", value: prefs.speed });
    slider.addEventListener("input", () => { prefs.speed = Number(slider.value); keep("mouse", prefs); });
    const gesture = (way) => button("3 fingers " + way + ": " + (prefs.gestures[way] || "off"), () => {
      const macro = prompt("What should a three finger swipe " + way + " do?", prefs.gestures[way]);
      if (macro === null) return;
      prefs.gestures[way] = macro;
      keep("mouse", prefs);
      render();
    });
    return [touchpad(el("div", { className: "trackpad", textContent: "Touchpad" })), mouseKeys(), toolbar(),
      head("Tap: click. Two fingers: right click or scroll. Three: middle click or swipe. Tap then hold: drag."),
      el("div", { className: "card" }, head("Pointer speed"), slider,
        button(prefs.precise ? "Precision mode is on" : "Precision mode", () => { prefs.precise = !prefs.precise; keep("mouse", prefs); render(); }, prefs.precise),
        keys(gesture("up"), gesture("down")), keys(gesture("left"), gesture("right")))];
  }

  function screenPage() {
    const video = el("video", { muted: true, autoplay: true, playsInline: true });
    video.srcObject = stream;
    video.play?.().catch(() => {});
    const direct = load("direct", true);
    const at = (e) => { const r = video.getBoundingClientRect(); return { x: (e.clientX - r.left) / r.width, y: (e.clientY - r.top) / r.height }; };
    let from = null, hold = 0, last = 0, tapped = 0;
    const box = el("div", { className: "screen" + (zoom ? " zoomed" : "") + (drag || !direct ? " drag" : "") }, video);
    if (!direct) touchpad(video);
    else {
      video.addEventListener("contextmenu", (e) => e.preventDefault());
      video.addEventListener("pointerdown", (e) => {
        from = { x: e.clientX, y: e.clientY };
        if (drag) { video.setPointerCapture(e.pointerId); input("down", at(e)); return; }
        const where = at(e);
        hold = setTimeout(() => { from = null; input("right", where); toast("Right click"); }, 550);
      });
      video.addEventListener("pointermove", (e) => {
        if (drag && from && Date.now() - last > 40) { last = Date.now(); input("move", at(e)); }
        else if (!drag && from && Math.hypot(e.clientX - from.x, e.clientY - from.y) > 12) { clearTimeout(hold); from = null; }
      });
      video.addEventListener("pointerup", (e) => {
        clearTimeout(hold);
        if (!from) return;
        from = null;
        if (drag) return input("up", at(e));
        // two quick taps are a double click: the first click is already sent
        input("click", at(e));
        tapped = Date.now();
      });
      video.addEventListener("pointercancel", () => { clearTimeout(hold); from = null; if (drag) input("up"); });
    }
    const fill = () => {
      full = !full;
      document.body.classList.toggle("full", full);
      if (full) document.documentElement.requestFullscreen?.().catch(() => {});
      else if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
      render();
    };
    const tools = keys(
      button(full ? "Exit full screen" : "Full screen", fill),
      button(direct ? "Direct" : "Trackpad", () => { keep("direct", !direct); render(); }),
      button(zoom ? "Fit" : "Zoom", () => { zoom = !zoom; render(); }),
      direct && button("Drag", () => { drag = !drag; render(); }, drag),
      button("Keys", () => show("keys")));
    return full ? [box, tools] : [box, tools, mouseKeys(), toolbar()];
  }

  function keysPage() {
    const words = el("input", { placeholder: "Type on your PC...", autocomplete: "off", autocapitalize: "none", maxLength: 500 });
    const release = () => { if (mods.length) { mods = []; root.querySelectorAll(".mod").forEach((b) => b.classList.remove("go")); } };
    const press = (name) => { input("combo", { mods, key: name }); release(); };
    words.addEventListener("input", () => {
      // with a modifier lit, the next letter is a shortcut instead of text
      if (mods.length && words.value) { press(words.value.slice(-1).toLowerCase()); words.value = ""; }
    });
    const type = () => { if (words.value) input("type", { text: words.value }); else press("enter"); words.value = ""; };
    words.addEventListener("keydown", (e) => { if (e.key === "Enter") type(); });
    const mod = (label, name) => el("button", { textContent: label, className: "mod" + (mods.includes(name) ? " go" : ""), onclick: (e) => {
      mods = mods.includes(name) ? mods.filter((m) => m !== name) : [...mods, name];
      e.target.classList.toggle("go");
    } });
    const key = (label, name) => button(label, () => press(name));
    const short = (label) => button(label, () => combo(label.toLowerCase().replace(/ /g, "")));
    return [el("div", { className: "typing" }, words, button("Type", type, true)),
      keys(mod("Ctrl", "ctrl"), mod("Alt", "alt"), mod("Shift", "shift"), mod("Win", "win")),
      keys(key("Esc", "esc"), key("Tab", "tab"), key("Caps", "caps"), key("Backspace", "back"), key("Delete", "del")),
      keys(key("Space", "space"), key("Enter", "enter"), key("PrtSc", "prtsc"), button("Windows", () => { input("combo", { mods: ["win", ...mods.filter((m) => m !== "win")], key: "" }); release(); })),
      keys(key("\u2190", "left"), key("\u2191", "up"), key("\u2193", "down"), key("\u2192", "right")),
      keys(key("Home", "home"), key("End", "end"), key("PgUp", "pgup"), key("PgDn", "pgdn")),
      el("div", { className: "grid" }, ...Array.from({ length: 12 }, (_, i) => key("F" + (i + 1), "f" + (i + 1)))),
      head("Shortcuts"),
      el("div", { className: "grid three" }, ...["Ctrl + C", "Ctrl + V", "Ctrl + X", "Ctrl + Z", "Ctrl + Y", "Ctrl + A", "Alt + Tab", "Alt + F4", "Ctrl + Shift + Esc", "Win + D", "Win + E", "Win + L"].map(short)),
      head("Letters and numbers work with Ctrl, Alt, Shift and Win: light one up, then type.")];
  }

  function appsPage() {
    return [button("Refresh", () => send({ t: "windows" })),
      ...(windows || []).map((w) => el("div", { className: "row file", onclick: () => { send({ t: "focus", id: w.id }); toast("Switched"); } }, el("div", { className: "words" }, el("b", { textContent: w.title })))),
      !windows && el("p", { className: "dim", textContent: "Loading..." })].filter(Boolean);
  }

  function toolsPage() {
    if (!info) return [el("p", { className: "dim", textContent: "Loading..." })];
    const sound = (title, level, muted, mic) => {
      if (level === null) return el("div", { className: "card" }, head(title + ": none found"));
      const slider = el("input", { type: "range", min: "0", max: "1", step: "0.02", value: level });
      slider.addEventListener("change", () => send({ t: "volume", mic, level: Number(slider.value) }));
      return el("div", { className: "card" }, head(title), slider, button(muted ? "Unmute" : "Mute", () => send({ t: "volume", mic, mute: !muted }), muted));
    };
    const paste = el("input", { placeholder: "Text for the PC clipboard", maxLength: 20000 });
    const modes = el("select", {}, ...info.modes.map((m) => el("option", { textContent: m.w + " x " + m.h, value: m.w + "x" + m.h, selected: m.w === info.width && m.h === info.height })));
    return [sound("Volume", info.volume, info.muted, false), sound("Microphone", info.micVolume, info.micMuted, true),
      el("div", { className: "card" }, head("Clipboard"), paste,
        keys(button("Send to PC", () => paste.value && send({ t: "clip-set", text: paste.value })),
          button("Send my phone's", () => attempt(async () => { const text = await navigator.clipboard.readText(); if (text) send({ t: "clip-set", text }); })),
          button("Get PC's", () => send({ t: "clip-get" }))),
        button(follow ? "Following the PC clipboard" : "Follow the PC clipboard", () => { follow = !follow; send({ t: "clip-follow", on: follow }); render(); }, follow),
        clip && el("p", { className: "dim clip", textContent: clip })),
      el("div", { className: "card" }, head("Screens"),
        keys(...info.screens.map((s) => button(s.name, () => s.shown || send({ t: "monitor", n: s.n }), s.shown))),
        modes, button("Change resolution", () => { const [w, h] = modes.value.split("x").map(Number); if (confirm("Change the PC's resolution to " + modes.value + "?")) send({ t: "resolution", w, h }); })),
      button("Take a screenshot", () => { send({ t: "shot" }); show("files"); }),
      button("Show or hide the Windows keyboard", () => send({ t: "osk" }))];
  }

  // ------------------------------------------------------------ gamepad

  const PAD = [["ls", "L", 18, 34], ["rs", "R", 66, 72], ["up", "\u25B2", 22, 63], ["down", "\u25BC", 22, 83], ["left", "\u25C0", 12, 73], ["right", "\u25B6", 32, 73],
    ["a", "A", 82, 46], ["b", "B", 92, 34], ["x", "X", 72, 34], ["y", "Y", 82, 22], ["lt", "LT", 9, 7], ["lb", "LB", 26, 7], ["rb", "RB", 74, 7], ["rt", "RT", 91, 7],
    ["back", "View", 40, 24], ["guide", "\u25CF", 50, 12], ["start", "Menu", 60, 24], ["l3", "L3", 40, 52], ["r3", "R3", 52, 52]];
  const BITS = { a: 1, b: 2, x: 4, y: 8, lb: 16, rb: 32, l3: 256, r3: 512, up: 1024, down: 2048, left: 4096, right: 8192, back: 16384, start: 32768, guide: 65536 };

  function gamepadPage() {
    const layout = load("pad", { size: 1, at: {} });
    const state = { b: 0, lx: 0, ly: 0, rx: 0, ry: 0, lt: 0, rt: 0 };
    let queued = 0;
    const push = () => { if (!queued) queued = setTimeout(() => { queued = 0; send({ t: "pad", ...state }); }, 16); };
    const field = el("div", { className: "gamepad" });
    for (const [id, label, x, y] of PAD) {
      const stick = id === "ls" || id === "rs";
      const knob = stick ? el("i") : null;
      const part = el("div", { className: "part " + (stick ? "stick" : "") }, stick ? knob : label);
      const [px, py] = layout.at[id] || [x, y];
      part.style.left = px + "%";
      part.style.top = py + "%";
      part.style.setProperty("--size", layout.size);
      let finger = null;
      const move = (e) => {
        if (e.pointerId !== finger) return;
        if (editing) {
          const r = field.getBoundingClientRect();
          layout.at[id] = [Math.min(97, Math.max(3, 100 * (e.clientX - r.left) / r.width)), Math.min(96, Math.max(4, 100 * (e.clientY - r.top) / r.height))];
          part.style.left = layout.at[id][0] + "%";
          part.style.top = layout.at[id][1] + "%";
        } else if (stick) {
          const r = part.getBoundingClientRect(), reach = r.width / 2;
          let dx = (e.clientX - r.left - reach) / reach, dy = (e.clientY - r.top - reach) / reach;
          const length = Math.hypot(dx, dy);
          if (length > 1) { dx /= length; dy /= length; }
          knob.style.transform = "translate(" + dx * reach * 0.55 + "px," + dy * reach * 0.55 + "px)";
          state[id === "ls" ? "lx" : "rx"] = dx;
          state[id === "ls" ? "ly" : "ry"] = -dy;
          push();
        }
      };
      const set = (on) => {
        part.classList.toggle("on", on);
        if (editing) return;
        if (id === "lt" || id === "rt") state[id] = on ? 1 : 0;
        else if (BITS[id]) state.b = on ? state.b | BITS[id] : state.b & ~BITS[id];
        else if (!on) { knob.style.transform = ""; state[id === "ls" ? "lx" : "rx"] = 0; state[id === "ls" ? "ly" : "ry"] = 0; }
        push();
      };
      part.addEventListener("pointerdown", (e) => { e.preventDefault(); finger = e.pointerId; part.setPointerCapture?.(finger); set(true); move(e); });
      part.addEventListener("pointermove", move);
      const off = (e) => { if (e.pointerId !== finger) return; finger = null; set(false); if (editing) keep("pad", layout); };
      part.addEventListener("pointerup", off);
      part.addEventListener("pointercancel", off);
      part.addEventListener("contextmenu", (e) => e.preventDefault());
      field.append(part);
    }
    push();
    const size = (by) => { layout.size = Math.min(1.6, Math.max(0.6, layout.size + by)); keep("pad", layout); render(); };
    return [field, keys(
      button(full ? "Exit" : "Full screen", () => { full = !full; document.body.classList.toggle("full", full); render(); }),
      button(editing ? "Done" : "Move buttons", () => { editing = !editing; render(); }, editing),
      editing && button("Smaller", () => size(-0.1)), editing && button("Bigger", () => size(0.1)),
      editing && button("Reset", () => { localStorage.removeItem("stx.pad"); render(); })),
      !full && head("Turn your phone sideways. Your PC sees this as an Xbox controller.")].filter(Boolean);
  }

  function filesPage() {
    const out = [];
    if (getting) out.push(el("div", { className: "card" }, el("b", { className: "progress", textContent: getting.name }),
      el("button", { textContent: "Cancel", onclick: () => { send({ t: "cancel" }); getting = null; render(); } })));
    if (saved) out.push(el("div", { className: "card" }, el("b", { textContent: saved.name }),
      el("a", { className: "save", href: saved.url, download: saved.name, textContent: "Save to this phone" })));
    if (!listing) return [...out, el("p", { className: "dim", textContent: "Loading..." })];
    if (listing.path) out.push(el("button", { textContent: "\u2039 Back", onclick: () => {
      const up = listing.path.slice(0, listing.path.lastIndexOf("\\"));
      // above a shared folder is the list of shared folders
      send(listing.from ? { t: "list", path: up } : { t: "roots" });
    } }));
    for (const item of listing.items) out.push(el("div", { className: "row file", onclick: () => {
      if (item.dir) send({ t: "list", path: item.path });
      else { send({ t: "get", path: item.path }); toast("Getting " + item.name); }
    } }, el("div", { className: "words" }, el("b", { textContent: item.name }), el("small", { textContent: item.dir ? "Folder" : size(item.size) }))));
    if (!listing.items.length) out.push(el("p", { className: "dim", textContent: listing.path ? "Empty folder." : "No shared folders. Add one on your PC: Settings, then Phone." }));
    return out;
  }

  function powerPage() {
    const power = (label, what, sure) => el("button", { textContent: label, onclick: () => { if (!sure || confirm(sure)) { send({ t: "power", what }); toast(label + " sent"); } } });
    return [el("div", { className: "keys tall" },
      power("Lock", "lock"),
      power("Sleep", "sleep", "Put the PC to sleep? You can't wake it from here."),
      power("Restart", "restart", "Restart the PC?"),
      power("Shut down", "shutdown", "Shut down the PC?"),
      power("Cancel shut down", "cancel")),
      el("div", { className: "card" }, el("b", { textContent: "Turning it on" }),
        el("p", { className: "dim", textContent: "This page can't switch on a PC that is off. Set up Wake-on-LAN in your router's app; your PC shows the steps under Settings, then Phone." }))];
  }

  function render(busy) {
    if (!root?.isConnected) return;
    if (!ready) {
      const pin = el("input", { type: "password", inputMode: "numeric", maxLength: 12, placeholder: "PIN", autocomplete: "off", className: "code" });
      const go = () => attempt(() => connect(pin.value));
      pin.addEventListener("keydown", (e) => { if (e.key === "Enter") go(); });
      root.replaceChildren(el("div", { className: "center" },
        el("p", { className: "dim", textContent: busy || "Enter the remote access PIN you set on your PC (Settings, then Phone)." }),
        busy ? el("button", { textContent: "Cancel", onclick: () => { close(); render(); } }) : pin,
        busy ? null : el("button", { className: "go", textContent: "Connect", onclick: go })));
      return;
    }
    // don't wipe what is being typed
    if (!busy && root.contains(document.activeElement) && document.activeElement.tagName === "INPUT" && root.dataset.page === page) return;
    root.dataset.page = page;
    const pages = { pad: padPage, screen: screenPage, keys: keysPage, gamepad: gamepadPage, apps: appsPage, tools: toolsPage, stats: statsPage, files: filesPage, power: powerPage };
    const body = pages[page]().filter(Boolean);
    const tabs = el("div", { className: "tabs" }, ...[["screen", "Screen"], ["pad", "Touchpad"], ["keys", "Keyboard"], ["gamepad", "Gamepad"], ["apps", "Apps"], ["tools", "Tools"], ["stats", "Stats"], ["files", "Files"], ["power", "Power"]].map(([id, name]) =>
      el("button", { textContent: name, className: page === id ? "go" : "", onclick: () => show(id) })));
    if (full) root.replaceChildren(...body);
    else root.replaceChildren(tabs, ...body, el("button", { textContent: "Disconnect", onclick: () => { close(); render(); } }));
  }

  return { view(into) { root = into; render(); if (ready && page === "screen") send({ t: "screen", on: true }); }, close };
})();
`;
