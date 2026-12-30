// A GitHub comment mirrored into a Discord thread: how its text is cut into messages, and how an edit
// on GitHub reaches the messages already posted.

export const MESSAGE_LIMIT = 1900;
const MAX_MESSAGES = 5;
const RECORD_PREFIX = "comment-mirror:";
export const PENDING_ARCHIVE_TTL_SECONDS = 1800;
// Rate limits are waited out, within what a webhook's background time can spare for one comment.
const RATE_LIMIT_TRIES = 3;
const RATE_LIMIT_BUDGET_MS = 10000;
// A post that met an outage is tried once more, this much later.
const SERVER_RETRY_MS = 1000;
const RECORD_TTL_SECONDS = 90 * 24 * 60 * 60;
// Keeps the links in a mirrored comment from unfurling into embeds.
const SUPPRESS_EMBEDS = 4;
// An info string is repeated on every message a code block spans, so a runaway one is cut.
const FENCE_INFO_MAX = 100;
// A fence may stand behind list markers and quote marks, in any nesting.
const FENCE_LINE = /^((?:\s|>|[-*+](?=\s)|\d{1,9}[.)](?=\s))*)(`{3,}|~{3,})(.*)$/;
// What stands before a line's own text: its quote marks and list markers.
const LINE_PREFIX = /^(?:\s|>|[-*+](?=\s)|\d{1,9}[.)](?=\s))*/;
// The quote marks a line starts with, repeated where a message ends inside it.
const QUOTE_PREFIX = /^[ \t]*(?:>[ \t]*)+/;

/** The wait before a call is repeated, on an object so tests can make it take no time. */
export const retryClock = {
  wait: (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
};

// A comment written by an agent is posted through the maintainer's GitHub account,
// so the default "**leftos** commented" header reads in Discord as the maintainer
// speaking personally. The agent marks its own comments in the comment body; carry
// that through to the header, which is where the misattribution actually lands.
const AGENT_COMMENT_MARKER = "Posted by Claude Code on behalf of";

/**
 * Renders a GitHub comment as the Discord messages that mirror it when first posted.
 *
 * Args:
 *   comment: The GitHub comment (user, body, html_url).
 *   issueLink: Markdown link to the issue, used in the header.
 *
 * Returns:
 *   One to five message texts, each at most MESSAGE_LIMIT characters; only the first has a header.
 */
export function mirrorCommentMessages(comment, issueLink) {
  const plan = mirrorPlan(comment, issueLink);
  const messages = [];
  for (let cursor = plan.start; hasMore(cursor); ) {
    const piece = renderMessage(plan, cursor, false);
    messages.push(piece.content);
    cursor = piece.next;
  }
  return messages;
}

/** What every message of one comment is rendered from; `start` is the cursor at the first of them. */
function mirrorPlan(comment, issueLink) {
  const author = comment.user?.login || "Unknown";
  const who = comment.body?.includes(AGENT_COMMENT_MARKER)
    ? `🤖 **Claude Code** (for **${author}**)`
    : `💬 **${author}**`;
  const commentLink = `[comment](${comment.html_url})`;
  return {
    header: `${who} commented on ${issueLink} (${commentLink}):\n\n`,
    continuation: `${who} (continued, ${commentLink}):\n\n`,
    trailer: `\n\nThe rest is on GitHub: ${comment.html_url}`,
    start: { text: tidyBody(comment.body), fence: null, index: 0 },
  };
}

// An empty comment still has its first message, the one with the header.
function hasMore(cursor) {
  return cursor.index === 0 || (cursor.text !== "" && cursor.index < MAX_MESSAGES);
}

/**
 * Renders the message at `cursor` and returns it with the cursor after it. `continued` says whether a
 * message past the first starts with the continuation header, which takes its room from the text.
 */
function renderMessage(plan, cursor, continued) {
  let lead = "";
  if (cursor.index === 0) lead = plan.header;
  else if (continued) lead = plan.continuation;
  const room = MESSAGE_LIMIT - lead.length;
  let piece = takePiece(cursor, room);
  if (cursor.index === MAX_MESSAGES - 1 && piece.next.text) {
    piece = takePiece(cursor, room - plan.trailer.length);
    piece.message += plan.trailer;
  }
  return { content: lead + piece.message, next: { ...piece.next, index: cursor.index + 1 } };
}

// Discord refuses a message that is only whitespace, so no piece may be left with nothing but that.
function tidyBody(body) {
  return (body || "").replace(/\r\n/g, "\n").replace(/^(?:[ \t]*\n)+/, "").trimEnd();
}

/** Takes one message's worth off the text, keeping a code fence balanced on both sides of the cut. */
function takePiece({ text, fence }, room) {
  const reopen = fence ? `${fence.opener}\n` : "";
  let reserve = 0;
  let cut;
  let open;
  // Closing a fence takes room of its own, which can move the cut; the reserve only ever grows.
  for (;;) {
    cut = cutAt(text, room - reopen.length - reserve);
    open = cut.rest ? fenceAfter(reopen + cut.piece) : null;
    const needed = open ? closingLine(open).length + 1 : 0;
    if (needed <= reserve) break;
    reserve = needed;
  }
  const close = open ? `\n${closingLine(open)}` : "";
  const next = skipClosingLine(cut, open);
  return { message: reopen + cut.piece + close, next };
}

/**
 * The text and fence the next message starts from. A quoted block that ends with its quote is not
 * reopened; the block's own closing line, when it comes next, is dropped: reopening would show an
 * empty block.
 */
function skipClosingLine({ rest, blank }, fence) {
  const [first, ...others] = rest.split("\n");
  const quoteEnded = fence !== null && fence.quote !== "" && (blank || quoteMarks(first) < quoteMarks(fence.quote));
  const closes = !quoteEnded && fence !== null && closesFence(fence, readFence(first));
  const text = closes ? others.join("\n") : rest;
  return { text: /\S/.test(text) ? text : "", fence: closes || quoteEnded ? null : fence };
}

// A break in the first half of the room would leave a message mostly empty, so the next kind is tried.
function cutAt(text, room) {
  if (text.length <= room) return { piece: text, rest: "", blank: false };
  const paragraph = lastBreak(text, room, /\n(?:[ \t]*\n)+/g);
  const line = paragraph ?? lastBreak(text, room, /\n/g);
  if (line) {
    const rest = text.slice(line.index + line[0].length);
    return { piece: text.slice(0, line.index), rest, blank: line === paragraph };
  }
  const space = lastBreak(text, room, / /g);
  if (space) return cutInsideLine(text, space.index, space.index + 1);
  // A high surrogate at the edge would be parted from its other half.
  const end = /[\uD800-\uDBFF]/.test(text[room - 1]) ? room - 1 : room;
  return cutInsideLine(text, end, end);
}

// The rest of a quoted line repeats its quote marks, or it would read as the reply to the quote.
function cutInsideLine(text, end, resume) {
  const lineStart = text.lastIndexOf("\n", end - 1) + 1;
  const quote = QUOTE_PREFIX.exec(text.slice(lineStart))?.[0] ?? "";
  const repeated = end > lineStart + quote.length ? quote : "";
  return { piece: text.slice(0, end), rest: repeated + text.slice(resume), blank: false };
}

function lastBreak(text, room, pattern) {
  return [...text.matchAll(pattern)].findLast(
    (match) => match.index > room / 2 && match.index <= room && /\S/.test(text.slice(0, match.index)),
  );
}

/** The code fence left open at the end of the text, or null. */
function fenceAfter(text) {
  let open = null;
  for (const line of text.split("\n")) {
    // A block behind quote marks ends where its quote does, closed or not.
    if (open && quoteMarks(line) < quoteMarks(open.quote)) open = null;
    const fence = readFence(line);
    if (!fence) continue;
    if (!open) {
      open = { ...fence, opener: fence.quote + fence.marker + fence.info.slice(0, FENCE_INFO_MAX) };
    } else if (closesFence(open, fence)) {
      open = null;
    }
  }
  return open;
}

function quoteMarks(line) {
  return LINE_PREFIX.exec(line)[0].split(">").length - 1;
}

/** The fence a line holds, with the quote marks it stands behind, or null. */
function readFence(line) {
  const match = FENCE_LINE.exec(line);
  if (!match) return null;
  const [, prefix, marker, info] = match;
  // Three backticks with another backtick after them are inline code.
  if (marker.startsWith("`") && info.includes("`")) return null;
  return { marker, info, quote: "> ".repeat(quoteMarks(prefix)) };
}

// A fence at another quote depth is content of the open block, or belongs to another block.
function closesFence(open, fence) {
  return (
    fence !== null &&
    fence.marker[0] === open.marker[0] &&
    fence.marker.length >= open.marker.length &&
    fence.quote === open.quote &&
    !fence.info.trim()
  );
}

const closingLine = (fence) => fence.quote + fence.marker;

/** Posts a new comment's messages in order and records the ids, so a later edit can reach them. */
export async function postCommentMirror(env, threadId, comment, issueLink) {
  await mirrorNewComment(discordSession(env), env, threadId, comment, issueLink);
}

/** Mirrors the comments an issue already has, all of them sharing one budget of waiting. */
export async function backfillCommentMirrors(env, threadId, comments, issueLink) {
  const send = discordSession(env);
  for (const comment of comments) {
    await mirrorNewComment(send, env, threadId, comment, issueLink);
  }
}

async function mirrorNewComment(send, env, threadId, comment, issueLink) {
  const plan = mirrorPlan(comment, issueLink);
  const mirror = { threadId, messageIds: [], continued: new Set(), lastContent: null, headsPosts: false };
  await postPieces(send, plan, plan.start, mirror);
  if (mirror.messageIds.length > 0) {
    await storeRecord(env, comment.id, mirror);
  }
}

/**
 * Brings the mirrored messages of an edited comment in line with its new text.
 *
 * Args:
 *   env: The worker bindings.
 *   linkedThreadId: The thread the comment's issue is linked to now; a mirror elsewhere is left alone.
 *   comment: The edited GitHub comment.
 *   issueLink: Markdown link to the issue, used in the header.
 */
export async function updateCommentMirror(env, linkedThreadId, comment, issueLink) {
  const record = await env.THREAD_ISSUES.get(`${RECORD_PREFIX}${comment.id}`, { type: "json" });
  if (!record) {
    console.log(`Comment ${comment.id} has no mirror record; edit not applied`);
    return;
  }
  if (record.threadId !== linkedThreadId) {
    console.log(`Comment ${comment.id} is mirrored in a thread its issue is no longer linked to; edit not applied`);
    return;
  }
  const send = discordSession(env);
  const opened = await openArchivedThread(send, record.threadId);
  const mirror = {
    threadId: record.threadId,
    messageIds: [...record.messageIds],
    continued: new Set(record.continued),
    lastContent: null,
    headsPosts: true,
  };
  try {
    await rewriteMessages(send, mirrorPlan(comment, issueLink), mirror);
    await storeRecord(env, comment.id, mirror);
  } finally {
    if (opened) await archiveThread(send, env, record.threadId);
  }
}

// A failed write is only logged: it must not stop the backfill or the pending archive behind it.
async function storeRecord(env, commentId, { threadId, messageIds, continued }) {
  const record = { threadId, messageIds, continued: messageIds.filter((id) => continued.has(id)) };
  try {
    await env.THREAD_ISSUES.put(`${RECORD_PREFIX}${commentId}`, JSON.stringify(record), {
      expirationTtl: RECORD_TTL_SECONDS,
    });
  } catch (err) {
    console.error(`Failed to record the mirror of comment ${commentId}:`, err);
  }
}

// Each step changes the mirror as Discord confirms, so it matches the thread wherever a call fails.
async function rewriteMessages(send, plan, mirror) {
  const cursor = await patchPieces(send, plan, mirror);
  if (!cursor) return;
  if (hasMore(cursor)) await postPieces(send, plan, cursor, mirror);
  else await deleteMessages(send, mirror, cursor.index);
}

/**
 * Lays the new text over the messages that still stand, forgetting any that are gone. Returns the cursor
 * after the last message written, or null when a write failed.
 */
async function patchPieces(send, plan, mirror) {
  const { messageIds, continued } = mirror;
  let cursor = plan.start;
  let i = 0;
  while (i < messageIds.length && hasMore(cursor)) {
    const id = messageIds[i];
    const piece = renderMessage(plan, cursor, continued.has(id));
    const result = await send("PATCH", `/channels/${mirror.threadId}/messages/${id}`, messageBody(piece.content));
    if (result.ok) {
      if (cursor.index === 0) continued.delete(id);
      mirror.lastContent = piece.content;
      cursor = piece.next;
      i++;
    } else if (result.status === 404) {
      messageIds.splice(i, 1);
    } else {
      return null;
    }
  }
  return cursor;
}

/** Posts the pieces from `cursor` on. */
async function postPieces(send, plan, cursor, mirror) {
  for (let at = cursor; hasMore(at); ) {
    const piece = renderMessage(plan, at, mirror.headsPosts);
    const result = await send("POST", `/channels/${mirror.threadId}/messages`, messageBody(piece.content));
    if (!result.ok) {
      await pointAtGitHub(send, plan, mirror);
      return;
    }
    mirror.messageIds.push(result.data.id);
    if (mirror.headsPosts && at.index > 0) mirror.continued.add(result.data.id);
    mirror.lastContent = piece.content;
    at = piece.next;
  }
}

/** Ends the last message that stands with where to read what could not be posted. */
async function pointAtGitHub(send, plan, mirror) {
  if (mirror.lastContent === null) return;
  const room = MESSAGE_LIMIT - plan.trailer.length;
  const content = takePiece({ text: mirror.lastContent, fence: null }, room).message + plan.trailer;
  const id = mirror.messageIds.at(-1);
  await send("PATCH", `/channels/${mirror.threadId}/messages/${id}`, messageBody(content));
}

/** A mirrored comment is someone else's text: it must not ping anyone. */
function messageBody(content) {
  return { content, flags: SUPPRESS_EMBEDS, allowed_mentions: { parse: [] } };
}

/** Deletes the messages past `keep`, last first. */
async function deleteMessages(send, { threadId, messageIds }, keep) {
  while (messageIds.length > keep) {
    const result = await send("DELETE", `/channels/${threadId}/messages/${messageIds.at(-1)}`, null);
    if (!result.ok && result.status !== 404) return;
    messageIds.pop();
  }
}

/** Opens the thread if it is archived, and says whether it did. An unreadable thread is taken as open. */
async function openArchivedThread(send, threadId) {
  const channel = `/channels/${threadId}`;
  const thread = await send("GET", channel, null);
  if (!thread.ok || !thread.data?.thread_metadata?.archived) return false;
  return (await send("PATCH", channel, { archived: false })).ok;
}

async function archiveThread(send, env, threadId) {
  const closed = await send("PATCH", `/channels/${threadId}`, { archived: true });
  if (!closed.ok) await queueArchive(env, threadId);
}

/** Leaves the archive to the cron sweep. */
async function queueArchive(env, threadId) {
  try {
    await env.THREAD_ISSUES.put(`pending-archive:${threadId}`, "1", { expirationTtl: PENDING_ARCHIVE_TTL_SECONDS });
  } catch (err) {
    console.error(`Failed to queue the archive of thread ${threadId}:`, err);
  }
}

/** Discord calls that share one budget of waiting: those of one edit, one new comment or one backfill. */
function discordSession(env) {
  let waitedMs = 0;
  return async (method, path, body) => {
    const tried = { limited: 0, failed: 0 };
    for (;;) {
      const result = await callDiscord(env, method, path, body);
      const waitMs = retryWaitMs(method, result, tried);
      // NaN, for a call that is not repeated, fits no budget.
      if (!(waitedMs + waitMs <= RATE_LIMIT_BUDGET_MS)) return result;
      waitedMs += waitMs;
      await retryClock.wait(waitMs);
    }
  };
}

/** How long to wait before repeating a call, or NaN when it is not to be repeated. */
function retryWaitMs(method, result, tried) {
  if (result.status === 429) {
    tried.limited++;
    // A 429 that names no wait gives NaN here too.
    return tried.limited < RATE_LIMIT_TRIES ? Math.ceil(result.retryAfter * 1000) : NaN;
  }
  // Only a post is lost for good by an outage: an edit can be made again.
  if (method === "POST" && (result.status === 0 || result.status >= 500)) {
    tried.failed++;
    return tried.failed === 1 ? SERVER_RETRY_MS : NaN;
  }
  return NaN;
}

/** Never throws: a failure is logged and returned, so the caller can record what did get through. */
async function callDiscord(env, method, path, body) {
  try {
    const res = await fetch(`https://discord.com/api/v10${path}`, {
      method,
      headers: { Authorization: `Bot ${env.DISCORD_BOT_TOKEN}`, "Content-Type": "application/json" },
      body: body ? JSON.stringify(body) : undefined,
    });
    const text = await res.text();
    if (!res.ok) {
      console.error(`Discord ${method} ${path} failed (${res.status}): ${text}`);
      return { ok: false, status: res.status, retryAfter: errorDetails(text).retry_after };
    }
    return { ok: true, status: res.status, data: text ? JSON.parse(text) : null };
  } catch (err) {
    console.error(`Discord ${method} ${path} failed:`, err);
    return { ok: false, status: 0 };
  }
}

function errorDetails(text) {
  try {
    return JSON.parse(text) ?? {};
  } catch {
    // An outage answers with an HTML page; the status already logged says what happened.
    return {};
  }
}
