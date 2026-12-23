// Runs the worker against an in-memory copy of the database: node server/test.mjs
import { DatabaseSync } from "node:sqlite";
import { readFileSync } from "node:fs";
import worker from "./worker.js";

const sql = new DatabaseSync(":memory:");
sql.exec(readFileSync(new URL("./schema.sql", import.meta.url), "utf8"));
const DB = {
  prepare(text) {
    let values = [];
    const q = {
      bind: (...v) => ((values = v), q),
      first: async () => sql.prepare(text).get(...values) ?? null,
      all: async () => ({ results: sql.prepare(text).all(...values) }),
      run: async () => { const r = sql.prepare(text).run(...values); return { meta: { changes: Number(r.changes), last_row_id: Number(r.lastInsertRowid) } }; },
    };
    return q;
  },
};
const env = { DB, ADMIN_NAME: "Owner" };

let address = 0;
async function call(method, path, body, token, from) {
  const headers = { "cf-connecting-ip": from ?? "a" + address++ };
  if (token) headers.authorization = "Bearer " + token;
  const response = await worker.fetch(new Request("https://x" + path, { method, headers, body: body && JSON.stringify(body) }), env);
  return { status: response.status, ...(await response.json()) };
}

let failed = 0;
const check = (name, ok) => { console.log((ok ? "PASS  " : "FAIL  ") + name); if (!ok) failed++; };

const key = "a".repeat(64), other = "b".repeat(64), pc1 = "1".repeat(32), pc2 = "2".repeat(32), version = "4.0.0";
const owner = await call("POST", "/register", { name: "Owner", key, device: pc1, version });
check("the owner's username is the admin", owner.status === 200 && owner.admin === true);
const sam = await call("POST", "/register", { name: "sam", key, device: pc2, version });
check("others are not admin", sam.status === 200 && sam.admin === false);
check("a username can only be taken once", (await call("POST", "/register", { name: "SAM", key, device: pc1, version })).status === 409);
check("wrong password refused", (await call("POST", "/login", { name: "sam", key: other, device: pc2, version })).status === 401);
check("same PC can sign in again", (await call("POST", "/login", { name: "sam", key, device: pc2, version })).status === 200);
check("an account works on one PC only", (await call("POST", "/login", { name: "sam", key, device: pc1, version })).status === 403);
check("the owner can sign in anywhere", (await call("POST", "/login", { name: "owner", key, device: pc2, version })).admin === true);
check("stats are the owner's only", (await call("GET", "/admin/stats", null, sam.token)).status === 403 && (await call("GET", "/admin/stats")).status === 401);
const stats = await call("GET", "/admin/stats", null, owner.token);
check("installs and accounts are counted", stats.installs === 2 && stats.accounts === 2 && stats.activeToday === 2 && stats.users.length === 2);
check("stored hash is not what the app sent", !JSON.stringify(sql.prepare("SELECT * FROM users").all()).includes(key));
await call("POST", "/admin/reset", { name: "sam" }, owner.token);
check("reset signs the account out", (await call("POST", "/ping", { device: pc2, version }, sam.token)).status === 401);
check("after a reset it works on a new PC", (await call("POST", "/login", { name: "sam", key, device: pc1, version })).status === 200);
await call("POST", "/admin/delete", { name: "sam" }, owner.token);
check("a deleted account cannot sign in", (await call("POST", "/login", { name: "sam", key, device: pc1, version })).status === 401);
check("bad usernames refused", (await call("POST", "/register", { name: "a b", key, device: pc1, version })).status === 400);
let last;
for (let i = 0; i < 25; i++) last = await call("POST", "/login", { name: "owner", key: other, device: pc1, version }, null, "guesser");
check("password guessing is slowed", last.status === 429);
const ann = await call("POST", "/register", { name: "ann", key, device: "3".repeat(32), version });
const bob = await call("POST", "/register", { name: "Bob", key, device: "4".repeat(32), version });
const asked = await call("POST", "/friends/request", { name: "bob" }, ann.token);
check("a friend request waits to be accepted", asked.outgoing[0] === "Bob" && asked.friends.length === 0);
check("strangers and requesters cannot accept or see games", (await call("POST", "/friends/accept", { name: "bob" }, ann.token)).status === 400
  && (await call("POST", "/presence", { game: "Secret" }, bob.token)).incoming[0] === "ann" && (await call("POST", "/presence", { game: "" }, ann.token)).friends.length === 0);
await call("POST", "/friends/accept", { name: "ann" }, bob.token);
await call("POST", "/presence", { game: "Rocket League <b>" }, bob.token);
const seenByAnn = (await call("POST", "/presence", { game: "" }, ann.token)).friends[0];
check("friends see what each other plays", seenByAnn.name === "Bob" && seenByAnn.online === true && seenByAnn.game === "Rocket League b");
sql.prepare("UPDATE users SET online = 0 WHERE name = 'Bob'").run();
const gone = (await call("POST", "/presence", { game: "" }, ann.token)).friends[0];
check("someone who closed the app shows as offline with no game", gone.online === false && gone.game === "");
check("unknown names, yourself and repeats are refused", (await call("POST", "/friends/request", { name: "nobody_here" }, ann.token)).status === 404
  && (await call("POST", "/friends/request", { name: "ANN" }, ann.token)).status === 400 && (await call("POST", "/friends/request", { name: "bob" }, ann.token)).status === 409
  && (await call("POST", "/presence", { game: "x" })).status === 401);
check("removing a friend removes both sides", (await call("POST", "/friends/remove", { name: "bob" }, ann.token)).friends.length === 0
  && (await call("POST", "/presence", { game: "" }, bob.token)).friends.length === 0);
const jpeg = "/9j/" + "A".repeat(3000);
const set = await call("POST", "/avatar", { data: jpeg }, bob.token);
check("a picture can be uploaded", set.status === 200 && set.mine > 0);
check("strangers cannot fetch a picture", (await call("GET", "/avatar?name=bob", null, ann.token)).status === 404 && (await call("GET", "/avatar?name=bob")).status === 401);
check("only small JPEGs are kept", (await call("POST", "/avatar", { data: "PHN2Zz4=" }, bob.token)).status === 400
  && (await call("POST", "/avatar", { data: "/9j/" + "A".repeat(48000) }, bob.token)).status === 400
  && (await call("POST", "/presence", { game: "A".repeat(3000) }, bob.token)).status === 413);
const wanted = await call("POST", "/friends/request", { name: "ann" }, bob.token);
const asking = await call("POST", "/presence", { game: "" }, ann.token);
check("someone asking to be your friend shows their picture", wanted.status === 200 && asking.pictures.Bob === set.mine && (await call("GET", "/avatar?name=BOB", null, ann.token)).data === jpeg);
check("a picture can be removed", (await call("POST", "/avatar", { data: "" }, bob.token)).mine === 0 && (await call("GET", "/avatar?name=bob", null, ann.token)).status === 404);
const third = "c".repeat(64), fourth = "d".repeat(64), pc5 = "5".repeat(32);
const cat = await call("POST", "/register", { name: "cat", key, device: pc5, version });
check("only the owner can reset a password", (await call("POST", "/admin/password", { name: "cat", key: third }, ann.token)).status === 403);
check("the owner cannot reset their own this way", (await call("POST", "/admin/password", { name: "owner", key: third }, owner.token)).status === 400);
await call("POST", "/admin/password", { name: "CAT", key: third }, owner.token);
check("a reset signs them out and replaces the password", (await call("POST", "/presence", { game: "" }, cat.token)).status === 401
  && (await call("POST", "/login", { name: "cat", key, device: pc5, version })).status === 401);
const back = await call("POST", "/login", { name: "cat", key: third, device: pc5, version });
check("the temporary password works", back.status === 200);
check("changing a password needs the current one", (await call("POST", "/password", { key, newKey: fourth }, back.token)).status === 403);
check("a password can be changed", (await call("POST", "/password", { key: third, newKey: fourth }, back.token)).status === 200
  && (await call("POST", "/presence", { game: "" }, back.token)).status === 200
  && (await call("POST", "/login", { name: "cat", key: fourth, device: pc5, version })).status === 200);
const dan = await call("POST", "/register", { name: "dan", key, device: "6".repeat(32), version });
check("a report can be sent", (await call("POST", "/report", { message: "it <b>broke</b>", log: "line\n".repeat(9000), version }, dan.token)).status === 200);
check("reports need a sign-in and something in them", (await call("POST", "/report", { message: "x" })).status === 401 && (await call("POST", "/report", {}, dan.token)).status === 400);
check("only the owner reads reports", (await call("GET", "/admin/reports", null, dan.token)).status === 403);
const boss = await call("POST", "/owner/login", { name: "OWNER", key }, null, "phone");
check("the owner signs in on the web page", boss.status === 200 && boss.admin === true);
check("nobody else can sign in there", (await call("POST", "/owner/login", { name: "dan", key }, null, "other")).status === 401
  && (await call("POST", "/owner/login", { name: "owner", key: other }, null, "other2")).status === 401);
const got = (await call("GET", "/admin/reports", null, boss.token)).reports;
check("the owner sees who sent what", got.length === 1 && got[0].name === "dan" && got[0].message === "it <b>broke</b>" && got[0].log.length <= 30000);
for (let i = 0; i < 12; i++) await call("POST", "/report", { message: "n" + i }, dan.token);
check("only the last ten from one person are kept", (await call("GET", "/admin/reports", null, boss.token)).reports.length === 10);
await call("POST", "/admin/report-delete", { id: (await call("GET", "/admin/reports", null, boss.token)).reports[0].id }, boss.token);
check("a report can be deleted", (await call("GET", "/admin/reports", null, boss.token)).reports.length === 9);
const page = await worker.fetch(new Request("https://x/owner"), env);
check("the page is served with no data in it", page.status === 200 && !(await page.text()).includes("dan") && page.headers.get("content-security-policy").includes("script-src 'self'"));
const eve = await call("POST", "/register", { name: "eve", key, device: "7".repeat(32), version });
const fay = await call("POST", "/register", { name: "fay", key, device: "8".repeat(32), version });
const profiles = JSON.stringify({ Profiles: [{ Name: "Freestyle" }] });
check("profiles are kept for their owner only", (await call("POST", "/sync", { data: profiles }, eve.token)).status === 200
  && (await call("GET", "/sync", null, eve.token)).data === profiles && (await call("GET", "/sync", null, fay.token)).status === 404 && (await call("GET", "/sync")).status === 401);
check("strangers cannot send a profile", (await call("POST", "/gift", { to: "fay", label: "A", data: "{}" }, eve.token)).status === 403);
await call("POST", "/friends/request", { name: "fay" }, eve.token);
await call("POST", "/friends/accept", { name: "eve" }, fay.token);
check("a friend can send one", (await call("POST", "/gift", { to: "fay", label: "Freestyle <x>", data: "{\"Name\":\"Freestyle\"}" }, eve.token)).status === 200);
const inbox = (await call("POST", "/presence", { game: "" }, fay.token)).gifts;
check("it waits for them by name", inbox.length === 1 && inbox[0].from === "eve" && inbox[0].label === "Freestyle x");
check("only they can open it", (await call("GET", "/gift?id=" + inbox[0].id, null, eve.token)).status === 404 && (await call("GET", "/gift?id=" + inbox[0].id, null, fay.token)).data.includes("Freestyle"));
await call("POST", "/gift/done", { id: inbox[0].id }, fay.token);
check("once answered it is gone", (await call("POST", "/presence", { game: "" }, fay.token)).gifts.length === 0);
check("strangers cannot message", (await call("POST", "/message", { to: "ann", text: "hi" }, eve.token)).status === 403);
check("a friend can", (await call("POST", "/message", { to: "fay", text: "  want to play? <b> " }, eve.token)).status === 200);
const told = (await call("POST", "/presence", { game: "" }, fay.token)).unread;
check("it shows as unread", told.length === 1 && told[0].from === "eve" && told[0].count === 1 && told[0].text === "want to play? <b>");
const read = (await call("GET", "/messages?with=eve", null, fay.token)).messages;
check("reading it gives it and marks it read", read.length === 1 && read[0].mine === false && (await call("POST", "/presence", { game: "" }, fay.token)).unread.length === 0);
check("the sender sees it as theirs, and only newer ones are fetched", (await call("GET", "/messages?with=fay", null, eve.token)).messages[0].mine === true
  && (await call("GET", "/messages?with=eve&after=" + read[0].id, null, fay.token)).messages.length === 0);
check("no one else can read it", (await call("GET", "/messages?with=eve", null, ann.token)).messages.length === 0 && (await call("GET", "/messages?with=eve")).status === 401);
await call("POST", "/friends/remove", { name: "eve" }, fay.token);
check("unfriending removes the messages", (await call("GET", "/messages?with=fay", null, eve.token)).messages.length === 0);
await call("POST", "/friends/request", { name: "fay" }, eve.token);
await call("POST", "/friends/accept", { name: "eve" }, fay.token);
check("strangers cannot be called", (await call("POST", "/call/start", { to: "fay" }, ann.token)).status === 403);
const made = await call("POST", "/call/start", { to: "fay" }, eve.token);
const ring = await call("GET", "/ring", null, fay.token);
check("the friend is rung", made.status === 200 && ring.from === "eve" && (await call("GET", "/ring", null, ann.token)).id === 0);
await call("POST", "/call/signal", { ticket: made.ticket, sdp: "v=0 offer" });
check("only the one rung can answer", (await call("POST", "/call/answer", { id: ring.id }, ann.token)).status === 404);
const taken = await call("POST", "/call/answer", { id: ring.id }, fay.token);
const theirs = await call("GET", "/call/state?ticket=" + taken.ticket);
check("answering gives a ticket that sees the offer", theirs.role === "callee" && theirs.other === "eve" && theirs.offer === "v=0 offer");
await call("POST", "/call/signal", { ticket: taken.ticket, sdp: "v=0 answer" });
check("the caller gets the answer", (await call("GET", "/call/state?ticket=" + made.ticket)).answer === "v=0 answer");
check("a made-up ticket opens nothing", (await call("GET", "/call/state?ticket=" + "f".repeat(64))).status === 404 && (await call("GET", "/call/state?ticket=x")).status === 401);
await call("POST", "/call/end", { ticket: taken.ticket });
check("hanging up ends it for both", (await call("GET", "/call/state?ticket=" + made.ticket)).ended === true && (await call("GET", "/ring", null, fay.token)).id === 0);
const told2 = [];
env.HUB = { idFromName: () => "x", get: () => ({ fetch: async (url, init) => {
  const b = JSON.parse(init.body);
  if (url.endsWith("/online")) return Response.json({ online: b.names.filter((n) => n === "eve") });
  told2.push(b.what + " " + b.names.join(","));
  return new Response("{}");
} }) };
const gil = await call("POST", "/register", { name: "gil", key, device: "9".repeat(32), version });
await call("POST", "/friends/request", { name: "gil" }, eve.token);
await call("POST", "/friends/accept", { name: "eve" }, gil.token);
check("asking and accepting tell the other person", told2.includes("changed gil") && told2.includes("changed eve"));
sql.prepare("UPDATE users SET online = 0 WHERE name = 'eve'").run();
check("someone with an open line shows as online", (await call("POST", "/presence", { game: "" }, gil.token)).friends.find((f) => f.name === "eve").online === true);
told2.length = 0;
await call("POST", "/presence", { game: "Rocket League" }, gil.token);
await call("POST", "/presence", { game: "Rocket League" }, gil.token);
check("friends are told when a game changes, once", told2.filter((x) => x.startsWith("changed")).length === 1);
await call("POST", "/message", { to: "eve", text: "rude thing" }, gil.token);
await call("POST", "/call/start", { to: "eve" }, gil.token);
check("messages and calls are pushed", told2.includes("message eve") && told2.includes("ring eve"));
await call("POST", "/avatar", { data: "/9j/" + "A".repeat(100) }, gil.token);
const done = await call("POST", "/friends/report", { name: "gil", reason: "rude <b>" }, eve.token);
check("reporting blocks them", done.blocked.join() === "gil" && !done.friends.some((f) => f.name === "gil"));
const again = await call("POST", "/friends/request", { name: "eve" }, gil.token);
check("a blocked person cannot reach you and is not told why", again.status === 200 && again.outgoing.length === 0 && (await call("POST", "/presence", { game: "" }, eve.token)).incoming.length === 0
  && (await call("POST", "/message", { to: "eve", text: "x" }, gil.token)).status === 403 && (await call("POST", "/call/start", { to: "eve" }, gil.token)).status === 403);
check("you must unblock before asking them", (await call("POST", "/friends/request", { name: "gil" }, eve.token)).status === 409);
check("only the owner sees who was reported", (await call("GET", "/admin/flags", null, eve.token)).status === 403);
const flags = (await call("GET", "/admin/flags", null, boss.token)).flags;
check("the owner gets the reason, picture and messages", flags.length === 1 && flags[0].about === "gil" && flags[0].reason === "rude <b>" && flags[0].picture.startsWith("/9j/") && flags[0].messages === "rude thing");
await call("POST", "/admin/remove-picture", { name: "gil" }, boss.token);
await call("POST", "/admin/flag-done", { id: flags[0].id }, boss.token);
check("the owner can remove the picture and clear the report", (await call("GET", "/avatar?name=gil", null, gil.token)).status === 404 && (await call("GET", "/admin/flags", null, boss.token)).flags.length === 0);
check("unblocking works", (await call("POST", "/friends/unblock", { name: "gil" }, eve.token)).blocked.length === 0);
check("only the owner sets the support link", (await call("POST", "/admin/support", { url: "https://ko-fi.com/me" }, eve.token)).status === 403);
check("only tip pages are accepted", (await call("POST", "/admin/support", { url: "https://evil.example/pay" }, boss.token)).status === 400
  && (await call("POST", "/admin/support", { url: "https://ko-fi.com/me?x=<y>" }, boss.token)).status === 400);
await call("POST", "/admin/support", { url: "https://ko-fi.com/stxtic" }, boss.token);
await call("POST", "/admin/supporter", { name: "eve", on: true }, boss.token);
const seenBy = await call("POST", "/presence", { game: "" }, eve.token);
check("everyone gets the link, and a supporter gets the badge", seenBy.support === "https://ko-fi.com/stxtic" && seenBy.supporters.includes("eve"));
check("strangers' badges are not listed", !(await call("POST", "/presence", { game: "" }, ann.token)).supporters.includes("eve"));
const counted = await call("GET", "/admin/stats", null, boss.token);
check("the owner sees them", counted.supporters.includes("eve") && counted.support === "https://ko-fi.com/stxtic");
await call("POST", "/admin/supporter", { name: "eve", on: false }, boss.token);
await call("POST", "/admin/support", { url: "" }, boss.token);
const gone2 = await call("POST", "/presence", { game: "" }, eve.token);
check("both can be taken away", gone2.support === "" && gone2.supporters.length === 0);
check("only the owner makes badges", (await call("POST", "/admin/badge", { text: "MVP", color: "#FF0000" }, eve.token)).status === 403);
check("a badge needs a real colour", (await call("POST", "/admin/badge", { text: "MVP", color: "red" }, boss.token)).status === 400);
await call("POST", "/admin/badge", { text: "MVP", color: "#ff0000" }, boss.token);
const mvp = (await call("GET", "/admin/stats", null, boss.token)).badges[0];
await call("POST", "/admin/badge-give", { id: mvp.id, name: "eve", on: true }, boss.token);
check("the badge shows on its holder", (await call("POST", "/presence", { game: "" }, eve.token)).badges.eve[0].text === "MVP");
check("strangers do not see it", !(await call("POST", "/presence", { game: "" }, ann.token)).badges.eve);
await call("POST", "/admin/badge-delete", { id: mvp.id }, boss.token);
check("deleting a badge takes it off everyone", !(await call("POST", "/presence", { game: "" }, eve.token)).badges.eve);
await call("POST", "/presence", { game: "Rocket League", via: "Epic Games" }, eve.token);
const withVia = (await call("POST", "/presence", { game: "" }, fay.token)).friends.find((f) => f.name === "eve");
check("a game that was already open is not announced", withVia.since === 0);
await call("POST", "/presence", { game: "" }, eve.token);
await call("POST", "/presence", { game: "Fortnite", fresh: true }, eve.token);
const justOpened = (await call("POST", "/presence", { game: "" }, fay.token)).friends.find((f) => f.name === "eve");
check("a game just opened says when", justOpened.since > Date.now() / 1000 - 30);
check("friends see which launcher the game is on", withVia.game === "Rocket League" && withVia.via === "Epic Games");
const group = await call("POST", "/group/create", { name: "Squad", members: ["fay"] }, eve.token);
check("a group can be made with friends", group.status === 200 && group.id > 0);
check("strangers cannot be added", (await call("POST", "/group/create", { name: "x", members: ["sam_nobody"] }, eve.token)).status === 403);
check("only members can post", (await call("POST", "/group/message", { id: group.id, text: "hi" }, boss.token)).status === 404);
await call("POST", "/group/message", { id: group.id, text: "hi all" }, eve.token);
const fayList = await call("POST", "/presence", { game: "" }, fay.token);
check("members see the group and the unread message", fayList.groups.length === 1 && fayList.groups[0].unread === 1 && fayList.groups[0].from === "eve" && fayList.groups[0].members.length === 2);
const said = await call("GET", "/group/messages?id=" + group.id + "&after=0", null, fay.token);
check("messages can be read, with who said them", said.messages[0].text === "hi all" && said.messages[0].from === "eve" && !said.messages[0].mine);
check("and then count as read", (await call("POST", "/presence", { game: "" }, fay.token)).groups[0].unread === 0);
const first = await call("POST", "/group/call", { id: group.id }, eve.token);
const squadRing = await call("GET", "/ring", null, fay.token);
check("a group call rings the others", first.status === 200 && squadRing.room && squadRing.room.name === "Squad" && squadRing.room.from === "eve" && squadRing.id === 0);
check("but not the one who started it", (await call("GET", "/ring", null, eve.token)).room === null);
const second = await call("POST", "/group/call", { id: group.id }, fay.token);
check("joining stops the ringing", (await call("GET", "/ring", null, fay.token)).room === null);
const a = await call("GET", "/room/state?ticket=" + first.ticket), b = await call("GET", "/room/state?ticket=" + second.ticket);
check("both are in the room", a.peers.length === 2 && b.peers.length === 2 && a.group === "Squad" && a.me !== b.me);
await call("POST", "/room/signal", { ticket: second.ticket, to: a.me, kind: "offer", sdp: "v=0 offer" });
const delivered = await call("GET", "/room/state?ticket=" + first.ticket);
check("signals reach the right person once", delivered.signals.length === 1 && delivered.signals[0].from === b.me && (await call("GET", "/room/state?ticket=" + first.ticket)).signals.length === 0);
await call("POST", "/room/leave", { ticket: second.ticket });
check("leaving removes them", (await call("GET", "/room/state?ticket=" + first.ticket)).peers.length === 1 && (await call("GET", "/room/state?ticket=" + second.ticket)).status === 404);
const pic = Buffer.from("not really a jpeg but long enough to pass the size check ".repeat(4)).toString("base64");
const sent = await call("POST", "/media", { group: group.id, data: pic }, eve.token);
check("a picture can be sent to a group", sent.status === 200 && sent.id > 0);
check("members can open it", (await call("GET", "/media?id=" + sent.id, null, fay.token)).data === pic);
check("strangers cannot", (await call("GET", "/media?id=" + sent.id, null, boss.token)).status === 404);
check("non-members cannot send to the group", (await call("POST", "/media", { group: group.id, data: pic }, boss.token)).status === 404);
check("garbage is refused", (await call("POST", "/media", { group: group.id, data: "<script>".repeat(30) }, eve.token)).status === 400);
await call("POST", "/group/leave", { id: group.id }, fay.token);
await call("POST", "/group/leave", { id: group.id }, eve.token);
check("an empty group is removed", sql.prepare("SELECT COUNT(*) AS n FROM chat_groups").get().n === 0 && sql.prepare("SELECT COUNT(*) AS n FROM group_messages").get().n === 0);
// ------------------------------------------------------------ the phone website
const pat = await call("POST", "/register", { name: "pat", key, device: "8".repeat(32), version }, null, "p1");
const lee = await call("POST", "/register", { name: "lee", key, device: "9".repeat(32), version }, null, "p2");
await call("POST", "/friends/request", { name: "lee" }, pat.token);
await call("POST", "/friends/accept", { name: "pat" }, lee.token);
const linkCode = await call("POST", "/phone/code", {}, pat.token);
check("the PC can make a link code", linkCode.status === 200 && /^[A-Z0-9]{8}$/.test(linkCode.code));
check("a wrong code links nothing", (await call("POST", "/phone/pair", { code: "AAAAAAAA" })).status === 401);
const phone = await call("POST", "/phone/pair", { code: linkCode.code.toLowerCase(), label: "iPhone" });
check("the code links a phone", phone.status === 200 && phone.name === "pat" && phone.token.length === 64);
check("a code works only once", (await call("POST", "/phone/pair", { code: linkCode.code })).status === 401);
check("a phone sees friends and sends messages", (await call("GET", "/phone/friends", null, phone.token)).friends[0].name === "lee"
  && (await call("POST", "/message", { to: "lee", text: "from my phone" }, phone.token)).status === 200
  && (await call("GET", "/messages?with=pat", null, lee.token)).messages.at(-1).text === "from my phone");
check("a phone can't touch the account", (await call("POST", "/password", { key, newKey: other }, phone.token)).status === 403
  && (await call("GET", "/sync", null, phone.token)).status === 403 && (await call("POST", "/phone/code", {}, phone.token)).status === 403
  && (await call("GET", "/admin/stats", null, phone.token)).status === 403);
check("a PC sign-in can't use the phone's requests", (await call("GET", "/phone/friends", null, pat.token)).status === 404);
await call("POST", "/phone/games", { games: [{ key: "Epic:rl", title: "Rocket League" }] }, pat.token);
check("the phone lists the PC's games", (await call("GET", "/phone/games", null, phone.token)).games[0].title === "Rocket League");
const smallCover = "/9j/" + "A".repeat(200);
check("the PC can send a cover", (await call("POST", "/phone/art", { key: "Epic:rl", v: "1", data: smallCover }, pat.token)).status === 200
  && (await call("GET", "/phone/games", null, phone.token)).games[0].art === "1"
  && (await call("GET", "/phone/art?key=Epic%3Arl", null, phone.token)).data === smallCover);
check("covers must be listed games and real pictures", (await call("POST", "/phone/art", { key: "nope", v: "1", data: smallCover }, pat.token)).status === 404
  && (await call("POST", "/phone/art", { key: "Epic:rl", v: "1", data: "<svg>" }, pat.token)).status === 400
  && (await call("POST", "/phone/art", { key: "Epic:rl", v: "2", data: smallCover }, phone.token)).status !== 200);
check("the PC is told which covers it already sent", (await call("POST", "/phone/games", { games: [{ key: "Epic:rl", title: "Rocket League" }] }, pat.token)).art["Epic:rl"] === "1");
check("only listed games can be started", (await call("POST", "/phone/launch", { key: "cmd.exe" }, phone.token)).status === 404);
const hub = env.HUB;
if (hub) check("a game can't be started while the PC is off", (await call("POST", "/phone/launch", { key: "Epic:rl" }, phone.token)).status === 409);
env.HUB = undefined;
await call("POST", "/phone/launch", { key: "Epic:rl" }, phone.token);
env.HUB = hub;
check("the PC picks up a start request once", (await call("GET", "/phone/launch", null, pat.token)).game === "Epic:rl" && (await call("GET", "/phone/launch", null, pat.token)).game === "");
check("notifications only go to real push services", (await call("POST", "/phone/push", { endpoint: "https://evil.example/x" }, phone.token)).status === 400
  && (await call("POST", "/phone/push", { endpoint: "https://web.push.apple.com/abc" }, phone.token)).status === 200);
check("the phone can ask what is waiting", (await call("GET", "/phone/pending", null, phone.token)).lines !== undefined && (await call("GET", "/phone/key", null, phone.token)).key.length > 60);
check("the PC sees and unlinks its phones", (await call("GET", "/phone/list", null, pat.token)).phones[0].label === "iPhone"
  && (await call("POST", "/phone/unlink", {}, pat.token)).status === 200 && (await call("GET", "/phone/friends", null, phone.token)).status === 401);
for (const path of ["/m", "/m/app.js", "/m/style.css", "/m-sw.js", "/m/manifest.json", "/m/icon.png"])
  check("serves " + path, (await worker.fetch(new Request("https://x" + path), env)).status === 200);
const { webFile } = await import("./web.js");
for (const path of ["/m/app.js", "/m-sw.js"]) {
  let good = true;
  try { new Function(await webFile(path).text()); } catch (e) { good = false; console.log(e.message); }
  check("the script at " + path + " parses", good);
}
// ------------------------------------------------------------ reviews
const rev = await call("POST", "/register", { name: "rita", key, device: "7".repeat(32), version }, null, "r1");
const link = await call("POST", "/reviews/ticket", {}, rev.token);
check("the app can make a review link", link.status === 200 && link.ticket.length === 48);
check("no link, no review", (await call("POST", "/reviews/send", { ticket: "0".repeat(48), stars: 5, text: "great" })).status === 401);
check("a review can be posted and is public", (await call("POST", "/reviews/send", { ticket: link.ticket, stars: 4, text: "<b>nice</b>" })).status === 200
  && (await call("POST", "/reviews/list", {})).reviews[0].name === "rita");
await call("POST", "/reviews/send", { ticket: link.ticket, stars: 5, text: "even better" });
const listed = await call("POST", "/reviews/list", { ticket: link.ticket });
check("one review each", listed.count === 1 && listed.average === 5 && listed.you === "rita");
check("stars and length are checked", (await call("POST", "/reviews/send", { ticket: link.ticket, stars: 9, text: "great" })).status === 400
  && (await call("POST", "/reviews/send", { ticket: link.ticket, stars: 5, text: "x".repeat(501) })).status === 400);
const other2 = await call("POST", "/register", { name: "omar", key, device: "6".repeat(32), version }, null, "r2");
const omars = await call("POST", "/reviews/ticket", {}, other2.token);
check("only your own can be deleted", (await call("POST", "/reviews/delete", { ticket: omars.ticket, name: "rita" })).status === 403
  && (await call("POST", "/reviews/delete", { ticket: link.ticket, name: "rita" })).status === 200 && (await call("POST", "/reviews/list", {})).count === 0);
check("the reviews page is served", (await worker.fetch(new Request("https://x/reviews"), env)).status === 200);
const { reviewFile } = await import("./reviews.js");
let parses = true;
try { new Function(await reviewFile("/reviews-page.js").text()); } catch (e) { parses = false; console.log(e.message); }
check("its script parses", parses);
process.exit(failed ? 1 : 0);
