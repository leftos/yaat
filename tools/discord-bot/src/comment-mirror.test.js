import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { MESSAGE_LIMIT, mirrorCommentMessages, postCommentMirror, retryClock } from "./comment-mirror.js";

const ISSUE_LINK = "[#408](https://github.com/leftos/yaat/issues/408)";
const COMMENT_URL = "https://github.com/leftos/yaat/issues/408#issuecomment-1";
const TRAILER = `\n\nThe rest is on GitHub: ${COMMENT_URL}`;
const RECORD_KEY = "comment-mirror:1";
const NINETY_DAYS = 90 * 24 * 60 * 60;
const THREAD_ID = "555";
const WEBHOOK_SECRET = "test-webhook-secret";

const comment = (body, user = { login: "leftos" }) => ({ id: 1, user, html_url: COMMENT_URL, body });
const messagesFor = (body) => mirrorCommentMessages(comment(body), ISSUE_LINK);
const header = () => messagesFor("")[0];
/** A body that renders to `count` messages, each filled by one letter. */
const paragraphs = (count) => Array.from({ length: count }, (_, i) => "abc"[i].repeat(1500)).join("\n\n");

const json = (value, status = 200) => new Response(JSON.stringify(value), { status });
const noContent = () => new Response(null, { status: 204 });
const refused = (status, code) => () => json({ code, message: "refused" }, status);
const limited = (seconds) => () => json({ message: "You are being rate limited.", retry_after: seconds }, 429);
const gone = refused(404, 10008);
const archivedThread = (call) => (call.method === "GET" ? () => json({ thread_metadata: { archived: true } }) : undefined);
const CONTINUED = `\u{1F4AC} **leftos** (continued, [comment](${COMMENT_URL})):\n\n`;
const writesOf = (calls) => calls.filter((call) => call.method !== "GET");
const networkError = () => {
  throw new Error("socket hang up");
};

/** In-memory stand-in for the THREAD_ISSUES KV namespace. */
function fakeKv() {
  const store = new Map();
  const puts = [];
  return {
    store,
    puts,
    async get(key, options) {
      const raw = store.get(key);
      if (raw === undefined) return null;
      return options?.type === "json" ? JSON.parse(raw) : raw;
    },
    async put(key, value, options) {
      puts.push({ key, options });
      store.set(key, value);
    },
    async delete(key) {
      store.delete(key);
    },
    async list({ prefix = "" } = {}) {
      const names = [...store.keys()].filter((name) => name.startsWith(prefix)).sort();
      return { keys: names.map((name) => ({ name })), list_complete: true };
    },
  };
}

/** Records Discord calls. `answer(call)` may return a canned response factory to override the success. */
function stubDiscord(answer = () => undefined) {
  const calls = [];
  let nextId = 100;
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url, options = {}) => {
      const method = options.method || "GET";
      const path = url.replace("https://discord.com/api/v10", "");
      const call = { method, path, body: options.body ? JSON.parse(options.body) : null };
      calls.push(call);
      const canned = answer(call, calls);
      if (canned) return canned();
      if (method === "DELETE") return noContent();
      if (method === "POST") return json({ id: String(++nextId) });
      return json({});
    }),
  );
  return calls;
}

const brief = (calls) => calls.map((call) => `${call.method} ${call.path}`);
const record = (env) => JSON.parse(env.THREAD_ISSUES.store.get(RECORD_KEY));
const seed = (env, messageIds, continued = []) =>
  env.THREAD_ISSUES.store.set(RECORD_KEY, JSON.stringify({ threadId: THREAD_ID, messageIds, continued }));
const messagePath = (id) => `/channels/${THREAD_ID}/messages/${id}`;
const POST_PATH = `/channels/${THREAD_ID}/messages`;
const CHANNEL_PATH = `/channels/${THREAD_ID}`;

let env;
/** Every rate-limit wait asked for, in milliseconds. */
let waits;

const skipWaits = (clock) =>
  vi.spyOn(clock, "wait").mockImplementation(async (ms) => {
    waits.push(ms);
  });

beforeEach(() => {
  waits = [];
  skipWaits(retryClock);
  env = { THREAD_ISSUES: fakeKv(), DISCORD_BOT_TOKEN: "bot-token", GITHUB_WEBHOOK_SECRET: WEBHOOK_SECRET };
  vi.spyOn(console, "log").mockImplementation(() => {});
  vi.spyOn(console, "error").mockImplementation(() => {});
});

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

describe("mirrorCommentMessages", () => {
  it("attributes an ordinary comment to its GitHub author", () => {
    const [msg] = messagesFor("just a normal reply");

    expect(msg.startsWith("\u{1F4AC} **leftos** commented on")).toBe(true);
    expect(msg).toContain("just a normal reply");
  });

  it("attributes an agent-marked comment to the agent, keeping the account name", () => {
    const [msg] = messagesFor("> \u{1F916} Posted by Claude Code on behalf of @leftos.\n\nFixed in: abc123");

    expect(msg.startsWith("\u{1F916} **Claude Code** (for **leftos**) commented on")).toBe(true);
    expect(msg).not.toContain("\u{1F4AC} **leftos** commented");
  });

  it("falls back to Unknown when the comment has no author", () => {
    const [msg] = mirrorCommentMessages({ html_url: "https://example.invalid/c", body: "hi" }, ISSUE_LINK);

    expect(msg).toContain("**Unknown**");
  });

  it("gives one message for an empty or missing body", () => {
    const missing = mirrorCommentMessages({ user: { login: "leftos" }, html_url: COMMENT_URL }, ISSUE_LINK);

    expect(messagesFor("")).toHaveLength(1);
    expect(missing).toEqual(messagesFor(""));
    expect(missing[0].endsWith(":\n\n")).toBe(true);
  });

  it("keeps a message of exactly the limit whole", () => {
    const msgs = messagesFor("x".repeat(MESSAGE_LIMIT - header().length));

    expect(msgs).toHaveLength(1);
    expect(msgs[0]).toHaveLength(MESSAGE_LIMIT);
  });

  it("splits a message one character over the limit", () => {
    const msgs = messagesFor("x".repeat(MESSAGE_LIMIT - header().length + 1));

    expect(msgs.map((m) => m.length)).toEqual([MESSAGE_LIMIT, 1]);
  });

  it("splits at the last blank line that fits", () => {
    const first = `${"a".repeat(800)}\n\n${"b".repeat(800)}`;
    const second = `${"c".repeat(100)}\n${"d".repeat(800)}`;

    expect(messagesFor(`${first}\n\n${second}`)).toEqual([header() + first, second]);
  });

  it("falls back to the last line break, then the last space", () => {
    const a = "a".repeat(1000);
    const b = "b".repeat(1000);

    expect(messagesFor(`${a}\n${b}`)).toEqual([header() + a, b]);
    expect(messagesFor(`${a} ${b}`)).toEqual([header() + a, b]);
  });

  it("closes a fence at a split and reopens it with the same info string", () => {
    const code = Array.from({ length: 60 }, (_, i) => `line ${i} ${"x".repeat(60)}`);
    const msgs = messagesFor(["```js", ...code, "```"].join("\n"));

    expect(msgs.length).toBeGreaterThan(1);
    expect(msgs.every((m) => m.length <= MESSAGE_LIMIT)).toBe(true);
    expect(msgs[0].endsWith("\n```")).toBe(true);
    expect(msgs.slice(1).every((m) => m.startsWith("```js\n") && m.endsWith("\n```"))).toBe(true);
    const kept = msgs.flatMap((m) => m.split("\n")).filter((line) => line.startsWith("line "));
    expect(kept).toEqual(code);
  });

  it("never splits a surrogate pair at a hard split", () => {
    const lead = "x".repeat(MESSAGE_LIMIT - header().length - 1);
    const msgs = messagesFor(`${lead}\u{1F600}${"y".repeat(100)}`);

    expect(msgs).toEqual([header() + lead, `\u{1F600}${"y".repeat(100)}`]);
  });

  it("stops at five messages and points at GitHub for the rest", () => {
    const msgs = messagesFor("x".repeat(20000));

    expect(msgs).toHaveLength(5);
    expect(msgs.every((m) => m.length <= MESSAGE_LIMIT)).toBe(true);
    expect(msgs[4].endsWith(TRAILER)).toBe(true);
  });

  it("fills a message past half rather than cut after a short first paragraph", () => {
    const lines = Array.from({ length: 60 }, (_, i) => `- item ${i} ${"x".repeat(50)}`);
    const msgs = messagesFor(`<!-- marker -->\n\n${lines.join("\n")}`);

    expect(msgs[0].length).toBeGreaterThan(MESSAGE_LIMIT / 2);
    expect(msgs[0]).toContain("- item 0 ");
  });

  it("shows no empty code block before a first code line too long to fit", () => {
    const msgs = messagesFor(`\`\`\`\n${"x".repeat(3000)}\n\`\`\``);

    expect(msgs[0]).toContain("\`\`\`\nxxx");
  });

  it.each([
    ["a list item", "- ```js", "  ```"],
    ["a numbered item in a quote", "> 1. ```js", ">    ```"],
    ["a tilde block holding backticks", "~~~\n```", "~~~"],
  ])("adds no fence to the prose after a block opened in %s", (_name, opener, closer) => {
    const prose = "word ".repeat(600).trim();
    const msgs = messagesFor(`${opener}\ncode\n${closer}\n\n${prose}`);

    expect(msgs.length).toBeGreaterThan(1);
    expect(msgs.slice(1).join("")).not.toMatch(/```|~~~/);
    expect(msgs[0].split(closer.trim())).not.toHaveLength(1);
  });

  it("closes and reopens a quoted fence behind the same quote prefix", () => {
    const code = Array.from({ length: 60 }, (_, i) => `> line ${i} ${"x".repeat(60)}`);
    const msgs = messagesFor(["> ```js", ...code, "> ```"].join("\n"));

    expect(msgs.length).toBeGreaterThan(1);
    expect(msgs.every((m) => m.length <= MESSAGE_LIMIT)).toBe(true);
    expect(msgs[0].endsWith("\n> ```")).toBe(true);
    expect(msgs.slice(1).every((m) => m.startsWith("> ```js\n") && m.endsWith("\n> ```"))).toBe(true);
    expect(msgs.flatMap((m) => m.split("\n")).filter((line) => line.startsWith("> line "))).toEqual(code);
  });

  it("repeats a quoted line's marks where a cut falls inside it", () => {
    const msgs = messagesFor(`> ${"word ".repeat(500).trim()}\n\nthe reply`);

    expect(msgs).toHaveLength(2);
    expect(msgs[1].startsWith("> word")).toBe(true);
    expect(msgs[1].endsWith("\n\nthe reply")).toBe(true);
    expect(msgs.every((m) => m.length <= MESSAGE_LIMIT)).toBe(true);
    expect(msgs[1]).not.toContain("> the reply");
  });

  it("ends an unclosed quoted fence where the quote ends", () => {
    const code = Array.from({ length: 50 }, (_, i) => `line ${i} ${"x".repeat(50)}`);
    const reply = ["```js", ...code, "```"].join("\n");
    const msgs = messagesFor(["> ```", "> quoted code", "", reply].join("\n"));

    expect(msgs.length).toBeGreaterThan(1);
    expect(msgs.slice(1).join("\n")).not.toContain("> ```");
    expect(msgs.slice(1).every((m) => m.startsWith("```js\n") && m.endsWith("\n```"))).toBe(true);
  });

  it("does not carry a quoted fence over a cut where the quote ends", () => {
    const quoted = ["> ```", ...Array.from({ length: 24 }, () => `> ${"x".repeat(60)}`)].join("\n");
    const reply = "word ".repeat(120).trim();
    const msgs = messagesFor(`${quoted}\n${reply}`);

    expect(msgs).toHaveLength(2);
    expect(msgs[1]).toBe(reply);
  });

  it("adds no pointer when the text fits in five messages", () => {
    const msgs = messagesFor("x".repeat(5 * MESSAGE_LIMIT - header().length));

    expect(msgs).toHaveLength(5);
    expect(msgs.join("")).not.toContain("The rest is on GitHub");
  });
});

describe("postCommentMirror", () => {
  it("posts each message with embeds suppressed and records the ids for 90 days", async () => {
    const calls = stubDiscord();

    await postCommentMirror(env, THREAD_ID, comment(paragraphs(3)), ISSUE_LINK);

    expect(brief(calls)).toEqual(Array(3).fill(`POST ${POST_PATH}`));
    expect(calls.every((call) => call.body.flags === 4)).toBe(true);
    expect(record(env)).toEqual({ threadId: THREAD_ID, messageIds: ["101", "102", "103"], continued: [] });
    expect(env.THREAD_ISSUES.puts).toEqual([{ key: RECORD_KEY, options: { expirationTtl: NINETY_DAYS } }]);
  });

  it("stops at the first failed POST and records what was posted", async () => {
    const calls = stubDiscord((call, all) => ([2, 3].includes(all.length) ? refused(500, 0) : undefined));

    await postCommentMirror(env, THREAD_ID, comment(paragraphs(3)), ISSUE_LINK);

    expect(calls.filter((call) => call.method === "POST")).toHaveLength(3);
    expect(record(env).messageIds).toEqual(["101"]);
  });

  it("waits out a rate limit and posts again", async () => {
    const calls = stubDiscord((call, all) => (all.length === 1 ? limited(1.5) : undefined));

    await postCommentMirror(env, THREAD_ID, comment("hi"), ISSUE_LINK);

    expect(calls).toHaveLength(2);
    expect(waits).toEqual([1500]);
    expect(record(env).messageIds).toEqual(["101"]);
  });

  it.each([
    ["a wait longer than the budget", 11, 1, []],
    ["three tries refused", 1, 3, [1000, 1000]],
  ])("gives up on %s", async (_name, seconds, tries, waited) => {
    const calls = stubDiscord(() => limited(seconds));

    await postCommentMirror(env, THREAD_ID, comment("hi"), ISSUE_LINK);

    expect(calls).toHaveLength(tries);
    expect(waits).toEqual(waited);
    expect(env.THREAD_ISSUES.store.size).toBe(0);
  });

  it("spends one waiting budget across all the calls of a comment", async () => {
    const calls = stubDiscord((call, all) => ([1, 3].includes(all.length) ? limited(6) : undefined));

    await postCommentMirror(env, THREAD_ID, comment(paragraphs(3)), ISSUE_LINK);

    expect(brief(calls)).toEqual([...Array(3).fill(`POST ${POST_PATH}`), `PATCH ${messagePath(101)}`]);
    expect(waits).toEqual([6000]);
    expect(record(env).messageIds).toEqual(["101"]);
  });

  it.each([
    ["a 5xx", refused(502, 0)],
    ["a network error", networkError],
  ])("posts again a second after %s", async (_name, failure) => {
    const calls = stubDiscord((call, all) => (all.length === 1 ? failure : undefined));

    await postCommentMirror(env, THREAD_ID, comment("hi"), ISSUE_LINK);

    expect(calls).toHaveLength(2);
    expect(waits).toEqual([1000]);
    expect(record(env).messageIds).toEqual(["101"]);
  });

  it.each([
    ["a short piece", paragraphs(2)],
    ["a full piece", "x".repeat(3000)],
  ])("ends %s with a pointer to GitHub when the next one cannot be posted", async (_name, body) => {
    const calls = stubDiscord((call, all) => (call.method === "POST" && all.length > 1 ? refused(500, 0) : undefined));

    await postCommentMirror(env, THREAD_ID, comment(body), ISSUE_LINK);

    const edit = calls.at(-1);
    expect(`${edit.method} ${edit.path}`).toBe(`PATCH ${messagePath(101)}`);
    expect(edit.body.content.endsWith(TRAILER)).toBe(true);
    expect(edit.body.content.length).toBeLessThanOrEqual(MESSAGE_LIMIT);
    expect(edit.body.allowed_mentions).toEqual({ parse: [] });
    expect(record(env).messageIds).toEqual(["101"]);
  });

  it("logs a pointer that cannot be written and keeps the record", async () => {
    stubDiscord((call, all) => (all.length > 1 ? refused(500, 0) : undefined));

    await postCommentMirror(env, THREAD_ID, comment(paragraphs(2)), ISSUE_LINK);

    expect(console.error).toHaveBeenCalledWith(expect.stringContaining(`PATCH ${messagePath(101)} failed (500)`));
    expect(record(env).messageIds).toEqual(["101"]);
  });

  it("lets no mirrored message mention anyone", async () => {
    const calls = stubDiscord();

    await postCommentMirror(env, THREAD_ID, comment("@everyone look"), ISSUE_LINK);

    expect(calls[0].body.allowed_mentions).toEqual({ parse: [] });
  });

  it("stores nothing when nothing was posted", async () => {
    stubDiscord(() => refused(403, 50013));

    await postCommentMirror(env, THREAD_ID, comment("hi"), ISSUE_LINK);

    expect(env.THREAD_ISSUES.store.size).toBe(0);
  });
});

async function hmac(body) {
  const encoder = new TextEncoder();
  const key = await crypto.subtle.importKey("raw", encoder.encode(WEBHOOK_SECRET), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  return hex(await crypto.subtle.sign("HMAC", key, encoder.encode(body)));
}

const hex = (buffer) => [...new Uint8Array(buffer)].map((byte) => byte.toString(16).padStart(2, "0")).join("");

/** Sends a request through the worker and drains its ctx.waitUntil() work. */
async function send(request) {
  vi.resetModules();
  const mirror = await import("./comment-mirror.js");
  skipWaits(mirror.retryClock);
  const worker = await import("./worker.js");
  const pending = [];
  const response = await worker.default.fetch(request, env, { waitUntil: (promise) => pending.push(promise) });
  await Promise.all(pending);
  return response;
}

async function deliverComment(action, body, { changes = { body: { from: "old" } }, user = { login: "leftos", type: "User" } } = {}) {
  const payload = JSON.stringify({
    action,
    changes,
    comment: comment(body, user),
    issue: { number: 408, html_url: "https://github.com/leftos/yaat/issues/408" },
  });
  const headers = { "x-github-event": "issue_comment", "x-hub-signature-256": `sha256=${await hmac(payload)}` };
  return send(new Request("https://bot.example/github", { method: "POST", headers, body: payload }));
}

/** Makes every write of a mirror record fail, leaving other keys alone. */
function failRecordWrites(env) {
  const { put } = env.THREAD_ISSUES;
  env.THREAD_ISSUES.put = async (key, value, options) => {
    if (key.startsWith("comment-mirror:")) throw new Error("KV PUT failed: 429");
    await put(key, value, options);
  };
}

describe("issue_comment webhook", () => {
  beforeEach(() => {
    env.THREAD_ISSUES.store.set("issue:408", THREAD_ID);
  });

  it("archives a pending thread once after a new comment is posted", async () => {
    env.THREAD_ISSUES.store.set(`pending-archive:${THREAD_ID}`, "1");
    const calls = stubDiscord();

    await deliverComment("created", paragraphs(3));

    expect(brief(calls)).toEqual([...Array(3).fill(`POST ${POST_PATH}`), `PATCH ${CHANNEL_PATH}`]);
    expect(env.THREAD_ISSUES.store.has(`pending-archive:${THREAD_ID}`)).toBe(false);
  });

  it("grows one mirrored message into three on an edit", async () => {
    seed(env, ["1"]);
    const calls = stubDiscord();

    await deliverComment("edited", paragraphs(3));

    expect(brief(writesOf(calls))).toEqual([`PATCH ${messagePath(1)}`, `POST ${POST_PATH}`, `POST ${POST_PATH}`]);
    expect(writesOf(calls).every((call) => call.body.flags === 4)).toBe(true);
    expect(record(env).messageIds).toEqual(["1", "101", "102"]);
  });

  it("shrinks three mirrored messages to one, deleting last first", async () => {
    seed(env, ["1", "2", "3"]);
    const calls = stubDiscord();

    await deliverComment("edited", "short now");

    expect(brief(writesOf(calls))).toEqual([`PATCH ${messagePath(1)}`, `DELETE ${messagePath(3)}`, `DELETE ${messagePath(2)}`]);
    expect(writesOf(calls)[0].body.content).toContain("short now");
    expect(record(env).messageIds).toEqual(["1"]);
  });

  it("logs and skips an edit to a comment with no record", async () => {
    const calls = stubDiscord();

    await deliverComment("edited", "new text");

    expect(calls).toHaveLength(0);
    expect(console.log).toHaveBeenCalledTimes(1);
  });

  it.each([
    ["without a body change", { changes: {} }],
    ["by a bot user", { user: { login: "app[bot]", type: "Bot" } }],
  ])("ignores an edit %s", async (_name, options) => {
    seed(env, ["1"]);
    const calls = stubDiscord();

    await deliverComment("edited", "new text", options);

    expect(calls).toHaveLength(0);
  });

  it("ignores a deleted comment", async () => {
    seed(env, ["1"]);
    const calls = stubDiscord();

    await deliverComment("deleted", "text");

    expect(calls).toHaveLength(0);
  });

  it("unarchives an archived thread for an edit and archives it again", async () => {
    seed(env, ["1", "2"]);
    env.THREAD_ISSUES.store.set(`pending-archive:${THREAD_ID}`, "1");
    const calls = stubDiscord(archivedThread);

    await deliverComment("edited", paragraphs(2));

    expect(brief(calls)).toEqual([
      `GET ${CHANNEL_PATH}`,
      `PATCH ${CHANNEL_PATH}`,
      `PATCH ${messagePath(1)}`,
      `PATCH ${messagePath(2)}`,
      `PATCH ${CHANNEL_PATH}`,
    ]);
    expect(calls[1].body).toEqual({ archived: false });
    expect(calls[4].body).toEqual({ archived: true });
    expect(env.THREAD_ISSUES.store.has(`pending-archive:${THREAD_ID}`)).toBe(true);
  });

  it("unarchives before posting over a message that is gone", async () => {
    seed(env, ["1"]);
    const calls = stubDiscord((call) => (call.path === messagePath(1) ? gone : archivedThread(call)));

    await deliverComment("edited", "new text");

    expect(brief(calls)).toEqual([
      `GET ${CHANNEL_PATH}`,
      `PATCH ${CHANNEL_PATH}`,
      `PATCH ${messagePath(1)}`,
      `POST ${POST_PATH}`,
      `PATCH ${CHANNEL_PATH}`,
    ]);
    expect(calls[4].body).toEqual({ archived: true });
    expect(record(env).messageIds).toEqual(["101"]);
  });

  it("takes a thread it cannot read as open, and logs that", async () => {
    seed(env, ["1"]);
    const calls = stubDiscord((call) => (call.method === "GET" ? refused(500, 0) : undefined));

    await deliverComment("edited", "new text");

    expect(brief(calls)).toEqual([`GET ${CHANNEL_PATH}`, `PATCH ${messagePath(1)}`]);
    expect(console.error).toHaveBeenCalledWith(expect.stringContaining(`GET ${CHANNEL_PATH} failed (500)`));
  });

  it("archives the thread again when the write fails", async () => {
    seed(env, ["1"]);
    const calls = stubDiscord((call) => (call.path === messagePath(1) ? refused(500, 0) : archivedThread(call)));

    await deliverComment("edited", "new text");

    expect(calls.at(-1)).toEqual({ method: "PATCH", path: CHANNEL_PATH, body: { archived: true } });
    expect(record(env).messageIds).toEqual(["1"]);
  });

  it("heads each message an edit adds as a continuation and remembers which", async () => {
    seed(env, ["1"]);
    const calls = stubDiscord();

    await deliverComment("edited", "x".repeat(5000));

    const posts = calls.filter((call) => call.method === "POST");
    expect(posts).toHaveLength(2);
    expect(posts.every((call) => call.body.content.startsWith(CONTINUED))).toBe(true);
    expect(writesOf(calls).every((call) => call.body.content.length <= MESSAGE_LIMIT)).toBe(true);
    expect(writesOf(calls).map((call) => call.body.content.replace(/^.*:\n\n/u, "")).join("")).toBe("x".repeat(5000));
    expect(record(env).continued).toEqual(["101", "102"]);
  });

  it("keeps the header of a continuation it edits, and adds none to other messages", async () => {
    seed(env, ["1", "2", "101"], ["101"]);
    const calls = stubDiscord();

    await deliverComment("edited", paragraphs(3));

    const [, second, third] = writesOf(calls).map((call) => call.body.content);
    expect(second).toBe("b".repeat(1500));
    expect(third).toBe(CONTINUED + "c".repeat(1500));
    expect(record(env).continued).toEqual(["101"]);
  });

  it("gives a continuation the first header when it becomes the first message", async () => {
    seed(env, ["1", "101"], ["101"]);
    const calls = stubDiscord((call) => (call.path === messagePath(1) ? gone : undefined));

    await deliverComment("edited", "new text");

    expect(writesOf(calls).at(-1).body.content).toContain("**leftos** commented on");
    expect(record(env)).toEqual({ threadId: THREAD_ID, messageIds: ["101"], continued: [] });
  });

  it("points the last standing message at GitHub when an edit cannot post the rest", async () => {
    seed(env, ["1"]);
    const calls = stubDiscord((call) => (call.method === "POST" ? refused(500, 0) : undefined));

    await deliverComment("edited", paragraphs(2));

    expect(calls.at(-1).path).toBe(messagePath(1));
    expect(calls.at(-1).body.content.endsWith(TRAILER)).toBe(true);
  });

  it.each([
    ["PATCH", paragraphs(3), ["1", "2"], ["1", "2"]],
    ["POST", paragraphs(3), ["1", "2"], ["1", "2"]],
    ["DELETE", "short", ["1", "2", "3"], ["1", "2", "3"]],
  ])("logs a failed %s and records what stands", async (method, body, before, after) => {
    seed(env, before);
    stubDiscord((call) => (call.method === method ? refused(500, 0) : undefined));

    await deliverComment("edited", body);

    expect(record(env).messageIds).toEqual(after);
    expect(console.error).toHaveBeenCalledWith(expect.stringContaining("(500)"));
  });

  it("lays the new text over the messages left when one is gone", async () => {
    seed(env, ["1", "2", "3"]);
    const calls = stubDiscord((call) => (call.path === messagePath(2) ? gone : undefined));

    await deliverComment("edited", paragraphs(3));

    const writes = writesOf(calls);
    expect(brief(writes)).toEqual([
      `PATCH ${messagePath(1)}`,
      `PATCH ${messagePath(2)}`,
      `PATCH ${messagePath(3)}`,
      `POST ${POST_PATH}`,
    ]);
    expect(writes[2].body.content).toBe("b".repeat(1500));
    expect(writes[3].body.content).toBe(CONTINUED + "c".repeat(1500));
    expect(record(env).messageIds).toEqual(["1", "3", "101"]);
  });

  it("posts the whole comment again when every mirrored message is gone", async () => {
    seed(env, ["1", "2"]);
    stubDiscord((call) => (call.method === "PATCH" ? gone : undefined));

    await deliverComment("edited", paragraphs(2));

    expect(record(env).messageIds).toEqual(["101", "102"]);
  });

  it("lets no edited message mention anyone", async () => {
    seed(env, ["1"]);
    const calls = stubDiscord();

    await deliverComment("edited", paragraphs(2));

    expect(writesOf(calls).map((call) => call.body.allowed_mentions)).toEqual([{ parse: [] }, { parse: [] }]);
  });

  it.each([
    ["PATCH", "new text", ["1"]],
    ["POST", paragraphs(2), ["1"]],
    ["DELETE", "short", ["1", "2"]],
  ])("repeats a rate-limited %s", async (method, body, before) => {
    seed(env, before);
    let refusals = 1;
    const calls = stubDiscord((call) => (call.method === method && refusals-- > 0 ? limited(1) : undefined));

    await deliverComment("edited", body);

    expect(calls.filter((call) => call.method === method)).toHaveLength(2);
    expect(waits).toEqual([1000]);
  });

  it("repeats a rate-limited unarchive and archive", async () => {
    seed(env, ["1"]);
    const answers = [undefined, limited(1), undefined, undefined, limited(2)];
    const calls = stubDiscord((call, all) => answers[all.length - 1] ?? archivedThread(call));

    await deliverComment("edited", "new text");

    expect(writesOf(calls).map((call) => call.body.archived)).toEqual([false, false, undefined, true, true]);
    expect(waits).toEqual([1000, 2000]);
    expect(env.THREAD_ISSUES.store.has(`pending-archive:${THREAD_ID}`)).toBe(false);
  });

  it("queues the archive for the sweep when the thread cannot be closed again", async () => {
    seed(env, ["1"]);
    stubDiscord((call) => (call.body?.archived === true ? refused(500, 0) : archivedThread(call)));

    await deliverComment("edited", "new text");

    expect(env.THREAD_ISSUES.puts).toContainEqual({ key: `pending-archive:${THREAD_ID}`, options: { expirationTtl: 1800 } });
  });

  it.each([
    ["the thread was disconnected", null],
    ["the issue now has another thread", "777"],
  ])("edits nothing once %s", async (_name, linked) => {
    env.THREAD_ISSUES.store.delete("issue:408");
    if (linked) env.THREAD_ISSUES.store.set("issue:408", linked);
    seed(env, ["1"]);
    const calls = stubDiscord();

    await deliverComment("edited", "new text");

    expect(calls).toHaveLength(0);
  });

  it("still archives a pending thread when the record cannot be written", async () => {
    env.THREAD_ISSUES.store.set(`pending-archive:${THREAD_ID}`, "1");
    failRecordWrites(env);
    const calls = stubDiscord();

    await deliverComment("created", "hi");

    expect(brief(calls)).toEqual([`POST ${POST_PATH}`, `PATCH ${CHANNEL_PATH}`]);
    expect(console.error).toHaveBeenCalled();
  });

  it("logs a record that cannot be written after an edit", async () => {
    seed(env, ["1"]);
    failRecordWrites(env);
    stubDiscord();

    await deliverComment("edited", "new text");

    expect(console.error).toHaveBeenCalled();
  });

  it.each([
    ["by GitHub", false],
    ["by the /reopen command", true],
  ])("drops a queued archive when the issue is reopened %s", async (_name, flagged) => {
    env.THREAD_ISSUES.store.set(`pending-archive:${THREAD_ID}`, "1");
    if (flagged) env.THREAD_ISSUES.store.set("reopen:408", "1");
    stubDiscord((call) => (call.method === "GET" ? () => json({ name: "Stuck" }) : undefined));
    const payload = JSON.stringify({
      action: "reopened",
      issue: { number: 408, html_url: "https://github.com/leftos/yaat/issues/408" },
    });
    const headers = { "x-github-event": "issues", "x-hub-signature-256": `sha256=${await hmac(payload)}` };

    await send(new Request("https://bot.example/github", { method: "POST", headers, body: payload }));

    expect(env.THREAD_ISSUES.store.has(`pending-archive:${THREAD_ID}`)).toBe(false);
  });
});

describe("/track-issue backfill", () => {
  let publicKey;
  let privateKey;
  let pem;

  beforeAll(async () => {
    const discord = await crypto.subtle.generateKey({ name: "Ed25519" }, true, ["sign", "verify"]);
    publicKey = hex(await crypto.subtle.exportKey("raw", discord.publicKey));
    privateKey = discord.privateKey;
    const rsa = { name: "RSASSA-PKCS1-v1_5", modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]), hash: "SHA-256" };
    const app = await crypto.subtle.generateKey(rsa, true, ["sign", "verify"]);
    const der = new Uint8Array(await crypto.subtle.exportKey("pkcs8", app.privateKey));
    pem = `-----BEGIN PRIVATE KEY-----\n${btoa(String.fromCharCode(...der))}\n-----END PRIVATE KEY-----`;
  });

  /** Runs /track-issue against an issue holding `comments`; returns the URLs of the messages posted. */
  async function track(comments, { state = "open", onPost = () => undefined } = {}) {
    Object.assign(env, {
      DISCORD_PUBLIC_KEY: publicKey,
      DISCORD_ALLOWED_USER_ID: "u1",
      GITHUB_REPO: "leftos/yaat",
      GITHUB_APP_ID: "1",
      GITHUB_APP_PRIVATE_KEY: pem,
      GITHUB_APP_INSTALLATION_ID: "42",
    });
    const issue = { number: 408, title: "Stuck", html_url: "https://github.com/leftos/yaat/issues/408", state };
    let nextId = 100;
    const posted = [];
    const sent = [];
    vi.stubGlobal(
      "fetch",
      vi.fn(async (url, options = {}) => {
        sent.push({ url, body: options.body });
        if (url.includes("/access_tokens")) return json({ token: "gh", expires_at: new Date(Date.now() + 3600000).toISOString() });
        if (url.includes("/comments?")) return json(comments);
        if (url.endsWith("/issues/408")) return json(issue);
        if (url.endsWith("/threads")) return json({ id: THREAD_ID });
        if (url.endsWith("/messages") && options.method === "POST") {
          posted.push(url);
          const canned = onPost(posted.length);
          if (canned) return canned();
          return json({ id: String(++nextId) });
        }
        return json({ name: "Stuck" });
      }),
    );
    const body = JSON.stringify({
      type: 2,
      data: { name: "track-issue", options: [{ name: "issue_number", value: 408 }] },
      member: { user: { id: "u1" } },
      guild_id: "g1",
      channel: { id: "1", type: 0 },
      application_id: "app",
      token: "token",
    });
    const signature = hex(await crypto.subtle.sign("Ed25519", privateKey, new TextEncoder().encode(`0${body}`)));
    const headers = { "x-signature-ed25519": signature, "x-signature-timestamp": "0" };

    await send(new Request("https://bot.example/", { method: "POST", headers, body }));
    return { posted, sent };
  }

  it("records the mirrored messages of each existing comment", async () => {
    await track([comment("from before")]);

    expect(record(env)).toEqual({ threadId: THREAD_ID, messageIds: ["101"], continued: [] });
  });

  it("goes on to the next comment when a record cannot be written", async () => {
    failRecordWrites(env);

    const { posted } = await track([comment("first"), { ...comment("second"), id: 2 }]);

    expect(posted).toHaveLength(2);
  });

  it("waits at most ten seconds for all the comments, and still finishes the command", async () => {
    const comments = Array.from({ length: 12 }, (_, i) => ({ ...comment(`reply ${i}`), id: i + 1 }));

    const { sent } = await track(comments, { state: "closed", onPost: (count) => (count % 2 === 0 ? limited(3) : undefined) });

    expect(waits.reduce((total, ms) => total + ms, 0)).toBeLessThanOrEqual(10000);
    expect(sent.some((call) => call.body?.includes('"archived":true'))).toBe(true);
    expect(sent.at(-1).url).toContain("/webhooks/app/token/messages/@original");
    expect(sent.at(-1).body).toContain("Created thread for issue #408");
  });
});
