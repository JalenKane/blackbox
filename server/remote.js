// The phone's "PC" tab: a direct, encrypted connection to your own PC. The PC checks the PIN and does the work.
// Served as /m/pc.js; it uses el, api, toast and attempt from app.js.

export const pcScript = String.raw`"use strict";
const pc = (() => {
  let peer, channel, root, page = "stats", ready = false, stream = null, stats = null, listing = null, getting = null, saved = null, zoom = false, drag = false;

  const send = (message) => { if (channel?.readyState === "open") channel.send(JSON.stringify(message)); };
  const size = (n) => n > 1048576 ? (n / 1048576).toFixed(1) + " MB" : Math.max(1, Math.round(n / 1024)) + " KB";

  function close() {
    ready = false;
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
      channel.onopen = () => send({ t: "pin", pin });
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
  }

  function show(next) {
    if (page === "screen" && next !== "screen") send({ t: "screen", on: false });
    page = next;
    if (next === "screen") send({ t: "screen", on: true });
    if (next === "files" && !listing) send({ t: "roots" });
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

  function screenPage() {
    const video = el("video", { muted: true, autoplay: true, playsInline: true });
    video.srcObject = stream;
    video.play?.().catch(() => {});
    const at = (e) => { const r = video.getBoundingClientRect(); return { x: (e.clientX - r.left) / r.width, y: (e.clientY - r.top) / r.height }; };
    let from = null, hold = 0, last = 0;
    video.addEventListener("contextmenu", (e) => e.preventDefault());
    video.addEventListener("pointerdown", (e) => {
      from = { x: e.clientX, y: e.clientY };
      if (drag) { video.setPointerCapture(e.pointerId); send({ t: "input", k: "down", ...at(e) }); return; }
      const where = at(e);
      hold = setTimeout(() => { from = null; send({ t: "input", k: "right", ...where }); toast("Right click"); }, 550);
    });
    video.addEventListener("pointermove", (e) => {
      if (drag && from && Date.now() - last > 40) { last = Date.now(); send({ t: "input", k: "move", ...at(e) }); }
      else if (!drag && from && Math.hypot(e.clientX - from.x, e.clientY - from.y) > 12) { clearTimeout(hold); from = null; }
    });
    video.addEventListener("pointerup", (e) => {
      clearTimeout(hold);
      if (!from) return;
      from = null;
      send({ t: "input", k: drag ? "up" : "click", ...at(e) });
    });
    video.addEventListener("pointercancel", () => { clearTimeout(hold); from = null; if (drag) send({ t: "input", k: "up" }); });

    const box = el("div", { className: "screen" + (zoom ? " zoomed" : "") + (drag ? " drag" : "") }, video);
    const words = el("input", { placeholder: "Type on your PC...", autocomplete: "off", autocapitalize: "none", maxLength: 500 });
    const type = () => { if (words.value) send({ t: "input", k: "type", text: words.value }); words.value = ""; };
    words.addEventListener("keydown", (e) => { if (e.key === "Enter") type(); });
    const key = (label, name) => el("button", { textContent: label, onclick: () => send({ t: "input", k: "key", key: name }) });
    return [box,
      el("p", { className: "dim", textContent: "Tap to click. Press and hold to right click." }),
      el("div", { className: "keys" },
        el("button", { textContent: zoom ? "Fit" : "Zoom", onclick: () => { zoom = !zoom; render(); } }),
        el("button", { textContent: "Drag", className: drag ? "go" : "", onclick: () => { drag = !drag; render(); } }),
        el("button", { textContent: "Scroll up", onclick: () => send({ t: "input", k: "scroll", y: -1 }) }),
        el("button", { textContent: "Scroll down", onclick: () => send({ t: "input", k: "scroll", y: 1 }) })),
      el("div", { className: "typing" }, words, el("button", { className: "go", textContent: "Type", onclick: type })),
      el("div", { className: "keys" }, key("Enter", "enter"), key("Delete", "back"), key("Esc", "esc"), key("Tab", "tab"), key("Windows", "win"))];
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
    if (page === "screen" && !busy && root.contains(document.activeElement) && document.activeElement.tagName === "INPUT") return;
    const body = page === "stats" ? statsPage() : page === "screen" ? screenPage() : page === "files" ? filesPage() : powerPage();
    const tabs = el("div", { className: "keys" }, ...[["stats", "Stats"], ["screen", "Screen"], ["files", "Files"], ["power", "Power"]].map(([id, name]) =>
      el("button", { textContent: name, className: page === id ? "go" : "", onclick: () => show(id) })));
    root.replaceChildren(tabs, ...body, el("button", { textContent: "Disconnect", onclick: () => { close(); render(); } }));
  }

  return { view(into) { root = into; render(); if (ready && page === "screen") send({ t: "screen", on: true }); }, close };
})();
`;
