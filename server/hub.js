// One live connection from each open app, so the server can say "something changed" the moment it does.
// Without it every app had to keep asking, which used up the free daily allowance.
//
// It is a Durable Object with hibernating WebSockets: an idle connection costs nothing.

const STALE = 6 * 60 * 1000; // the app pings every two minutes

export class Hub {
  constructor(state, env) {
    this.state = state;
    this.env = env;
    // answered without waking the object up
    if (typeof WebSocketRequestResponsePair !== "undefined") state.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
  }

  live(name, except) {
    return this.state.getWebSockets(name.toLowerCase()).filter((ws) => {
      if (ws === except) return false;
      const pinged = this.state.getWebSocketAutoResponseTimestamp(ws);
      const at = pinged ? pinged.getTime() : ws.deserializeAttachment()?.at ?? 0;
      return Date.now() - at < STALE;
    });
  }

  tell(names, what) {
    for (const name of names)
      for (const ws of [...this.state.getWebSockets(String(name).toLowerCase()), ...this.state.getWebSockets(String(name).toLowerCase() + "~phone")])
        try { ws.send(what); } catch {}
  }

  async friendsOf(name) {
    const rows = await this.env.DB
      .prepare("SELECT CASE WHEN low = ? THEN high ELSE low END AS name FROM friends WHERE accepted = 1 AND (low = ? OR high = ?)")
      .bind(name, name, name)
      .all();
    return rows.results.map((r) => r.name);
  }

  async fetch(request) {
    const path = new URL(request.url).pathname;
    if (path === "/tell") {
      const { names, what } = await request.json();
      this.tell(names, what);
      return new Response("{}");
    }
    if (path === "/online") {
      const { names } = await request.json();
      return Response.json({ online: names.filter((n) => this.live(n).length > 0) });
    }

    // a new connection; the Worker has already checked who this is
    const name = request.headers.get("x-user");
    if (!name) return new Response("", { status: 400 });
    const [client, server] = Object.values(new WebSocketPair());
    // a phone listens under its own tag, so it never makes someone look online on their PC
    const phone = request.headers.get("x-phone") === "1";
    const tag = name.toLowerCase() + (phone ? "~phone" : "");
    const had = this.state.getWebSockets(tag);
    if (had.length >= 3) try { had[0].close(1000, "newer connection"); } catch {}
    this.state.acceptWebSocket(server, [tag]);
    server.serializeAttachment({ name, at: Date.now(), phone });
    if (!phone) this.tell(await this.friendsOf(name), "changed");
    const asked = request.headers.get("sec-websocket-protocol");
    return new Response(null, { status: 101, webSocket: client, headers: asked ? { "sec-websocket-protocol": asked } : {} });
  }

  async webSocketMessage() {}

  async gone(ws) {
    const { name, phone } = ws.deserializeAttachment() ?? {};
    if (!name || phone || this.live(name, ws).length > 0) return;
    await this.env.DB.prepare("UPDATE users SET game = '', online = 0 WHERE name = ?").bind(name).run();
    this.tell(await this.friendsOf(name), "changed");
  }

  async webSocketClose(ws) {
    try { ws.close(1000, "bye"); } catch {}
    await this.gone(ws);
  }

  async webSocketError(ws) {
    await this.gone(ws);
  }
}

const stub = (env) => env.HUB.get(env.HUB.idFromName("all"));

// Telling people is a convenience: if it fails, their app still finds out at its next check.
export async function tell(env, names, what = "changed") {
  if (!env.HUB || !names.length) return;
  try { await stub(env).fetch("https://hub/tell", { method: "POST", body: JSON.stringify({ names, what }) }); } catch {}
}

export async function connected(env, names) {
  if (!env.HUB || !names.length) return new Set();
  try {
    const r = await stub(env).fetch("https://hub/online", { method: "POST", body: JSON.stringify({ names }) });
    return new Set((await r.json()).online.map((n) => n.toLowerCase()));
  } catch { return new Set(); }
}

export const connect = (env, name, request, phone = false) => {
  const headers = new Headers(request.headers);
  headers.set("x-user", name);
  headers.set("x-phone", phone ? "1" : "0");
  return stub(env).fetch(new Request("https://hub/connect", { headers }));
};
