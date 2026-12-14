// One round of a conversation (PROTOCOL.md, "Ett varv, sett från runnern"). The rules that must
// not depend on the model live here as code: build before push, tests after, at most N build-fix
// attempts, nothing pushed on failure. Rounds push to the conversation's own branch; only "klar"
// brings the work into `test`, after green tests (DESIGN.md, "Grenar per samtal").
import fs from "node:fs";
import path from "node:path";
import { QuotaExhausted, RoundFailure } from "./errors.mjs";
import { buildFixPrompt, buildPrompt, parseChangelog, parseQuestion } from "./prompt.mjs";

export { RoundFailure };

// Guards against paying for rounds nobody asked for. They hold even if the app gets the state
// wrong (found the hard way: a clock mix-up made the app hand out the same conversation 62 times).
export function guardRound({ conversation, round, guards, now = Date.now() }) {
  const messages = conversation.messages ?? [];
  const lastClaude = messages.map((m) => m.authorKind).lastIndexOf("claude");
  // Only a person's message is new input. System messages (a crash, red tests) come from the round
  // itself; counting them let a crash start a new round of its own. A fix round after red tests is
  // allowed separately (isFixRound).
  const newInput = messages.slice(lastClaude + 1).some((m) => m.authorKind === "human");
  if (!newInput && !round.isFixRound)
    return "Inget nytt meddelande att svara på sedan Claudes senaste svar, så runnern startade inte Claude. Appen lämnade ut samtalet ändå - IT behöver titta på det.";

  const hour = 60 * 60 * 1000;
  const recent = guards.roundsFor(conversation.id).filter((t) => now - t < hour);
  if (recent.length >= guards.maxRoundsPerConversationPerHour)
    return `Samtalet har fått ${recent.length} varv den senaste timmen, vilket är runnerns tak (maxRoundsPerConversationPerHour). Runnern startar inga fler varv i det just nu.`;

  const recentAll = guards.allRounds().filter((t) => now - t < hour);
  if (recentAll.length >= guards.maxRoundsPerHour)
    return `Runnern har kört ${recentAll.length} varv den senaste timmen, över alla samtal, vilket är taket (maxRoundsPerHour). Det tyder på en loop; inga fler varv startas just nu.`;

  // Optional, for an API key with a real budget - off by default (null).
  if (guards.maxBudgetUsdPerDay != null && guards.spentToday(now) >= guards.maxBudgetUsdPerDay)
    return `Dagens budgettak för runnern (${guards.maxBudgetUsdPerDay} USD, maxBudgetUsdPerDay) är nått. Inga fler varv startas förrän i morgon.`;

  return null;
}

// What the guards count: rounds per conversation (one list per kind of loop) and spend per UTC day,
// shared by both loops so there is one daily cap, not one per loop. Kept in a file, so a restarted
// runner (or one restarted in a crash loop) still remembers the last hour's rounds and today's spend.
export function createGuardStore({ file = null, readFile = fs.readFileSync, writeFile = fs.writeFileSync, mkdir = fs.mkdirSync, log = () => {} } = {}) {
  let state = {};
  if (file) {
    try { state = JSON.parse(readFile(file, "utf8")) ?? {}; } catch { state = {}; }
  }
  state.rounds ??= {};
  state.spent ??= {};
  return {
    state,
    save() {
      if (!file) return;
      try {
        mkdir(path.dirname(file), { recursive: true });
        writeFile(file, JSON.stringify(state));
      } catch (e) {
        log(`Kunde inte spara runnerns räknare i ${file}: ${e.message}`);
      }
    },
  };
}

export function createGuards({ maxRoundsPerConversationPerHour, maxRoundsPerHour, maxBudgetUsdPerDay, store = createGuardStore(), kind = "task" }) {
  const hour = 60 * 60 * 1000;
  const day = (t) => new Date(t).toISOString().slice(0, 10);
  const rounds = () => (store.state.rounds[kind] ??= {});
  return {
    maxRoundsPerConversationPerHour,
    maxRoundsPerHour,
    maxBudgetUsdPerDay,
    roundsFor: (id) => rounds()[id] ?? [],
    allRounds: () => Object.values(rounds()).flat(),
    recordRound(id, now = Date.now()) {
      const all = rounds();
      // Only the last hour is ever looked at.
      for (const key of Object.keys(all)) {
        all[key] = all[key].filter((t) => now - t < hour);
        if (all[key].length === 0) delete all[key];
      }
      all[id] = [...(all[id] ?? []), now];
      store.save();
    },
    spentToday: (now = Date.now()) => store.state.spent[day(now)] ?? 0,
    recordCost(usd, now = Date.now()) {
      if (!usd) return;
      const spent = store.state.spent;
      for (const d of Object.keys(spent)) if (d < day(now - 7 * 24 * hour)) delete spent[d];
      spent[day(now)] = (spent[day(now)] ?? 0) + usd;
      store.save();
    },
  };
}

export async function runRound({ api, heartbeat, claude, workspace, conversationId, config, guards, log = () => {}, onRound = () => {} }) {
  const startedAt = Date.now();
  let costUsd = 0;
  let sessionId = null;
  let round = null;
  // What the crash report must say about the round's changes: pushed (commit), kept in the stash, or neither.
  let commit = null;
  let replied = false;
  let stashed = false;

  try {
    await heartbeat.working(conversationId, "läser in");
    round = await api.claim(conversationId, "task");
    const conversation = await api.conversation(conversationId);
    sessionId = conversation.sessionId ?? null;
    onRound({ conversation, round });
    log(`#${conversationId} varv ${round.number}${round.isFixRound ? " (rättning)" : ""}: ${conversation.title}`);

    if (guards) {
      const refusal = guardRound({ conversation, round, guards });
      if (refusal) throw new RoundFailure(refusal);
      guards.recordRound(conversationId);
    }

    await workspace.prepare(conversationId);
    const before = workspace.snapshot ? await workspace.snapshot() : null;
    const checkGitUntouched = async () => {
      const moved = before ? await workspace.outsideChanges(before, conversationId) : null;
      if (moved) { stashed = true; throw new RoundFailure(moved); }
    };

    await heartbeat.working(conversationId, "implementerar");
    let answer = await claude(buildPrompt(conversation, { resume: !!sessionId }), { sessionId });
    // Kept in case a build-fix answer (which then becomes the reply) has no changelog line.
    const suggestedChangelog = parseChangelog(answer.text).changelogText;
    costUsd += answer.costUsd;
    guards?.recordCost(answer.costUsd);
    sessionId = answer.sessionId ?? sessionId;
    await checkGitUntouched();

    if (await workspace.hasChanges()) {
      await heartbeat.working(conversationId, "bygger");
      let build = await workspace.build();
      for (let attempt = 1; !build.ok && attempt <= config.maxBuildFixAttempts; attempt++) {
        log(`#${conversationId}: bygget rött, rättningsförsök ${attempt}`);
        await heartbeat.working(conversationId, "rättar bygget");
        answer = await claude(buildFixPrompt(build.summary), { sessionId });
        costUsd += answer.costUsd;
        guards?.recordCost(answer.costUsd);
        sessionId = answer.sessionId ?? sessionId;
        await heartbeat.working(conversationId, "bygger");
        build = await workspace.build();
      }

      await checkGitUntouched();

      if (!build.ok) {
        await workspace.stash(`claudeborgen #${conversationId} varv ${round.number}: bygget rött`);
        stashed = true;
        throw new RoundFailure(
          `Bygget är rött efter ${config.maxBuildFixAttempts} rättningsförsök. Inget har pushats; ändringarna ligger i git stash.\n\n${build.summary}`);
      }

      await heartbeat.working(conversationId, "pushar");
      commit = await workspace.commitAndPush(`#${conversationId}: ${conversation.title}${round.isFixRound ? " (rättning)" : ""}`);
    }

    const { body: withoutChangelog, changelogText } = parseChangelog(answer.text);
    const { body, question } = parseQuestion(withoutChangelog);
    await api.reply(conversationId, {
      body: body || "(Claude lämnade inget svar.)",
      question,
      changelogText: changelogText ?? suggestedChangelog,
      commits: commit ? [commit] : [],
      links: commit && config.testServerUrl ? [config.testServerUrl] : [],
      sessionId,
      costUsd: round2(costUsd),
      durationSeconds: Math.round((Date.now() - startedAt) / 1000),
    });
    replied = true;
    log(`#${conversationId}: ${question ? "fråga" : "svar"} skickat${commit ? `, commit ${commit.slice(0, 10)}` : ", inga ändringar"}`);

    if (commit) {
      await heartbeat.working(conversationId, "kör tester");
      const tests = await workspace.test();
      await api.tests(conversationId, commit, tests.ok, tests.summary);
      log(`#${conversationId}: testerna ${tests.ok ? "gröna" : "röda"}`);
    }
  } catch (e) {
    if (e instanceof QuotaExhausted) {
      // Not the conversation's fault: keep whatever Claude got done, hand the conversation back to
      // the queue, and tell the loop to pause.
      log(`#${conversationId}: ${e.message}`);
      try {
        if (await workspace.hasChanges())
          await workspace.stash(`claudeborgen #${conversationId} varv ${round?.number}: kvoten tog slut`);
      } catch (stashError) {
        log(`#${conversationId}: kunde inte stasha ändringarna: ${stashError.message}`);
      }
      try {
        if (round) await api.release(conversationId);
      } catch (releaseError) {
        log(`#${conversationId}: kunde inte lämna tillbaka samtalet: ${releaseError.message}`);
      }
      return { paused: true, resetAt: e.resetAt };
    }

    // A half-done round's changes must not block the next one (prepare() refuses a dirty tree).
    if (!(e instanceof RoundFailure)) {
      try {
        if (round && await workspace.hasChanges()) {
          await workspace.stash(`claudeborgen #${conversationId} varv ${round.number}: avbrutet`);
          stashed = true;
        }
      } catch (stashError) {
        log(`#${conversationId}: kunde inte stasha ändringarna: ${stashError.message}`);
      }
    }

    // The app shows this to the owner and - as a system message - to Claude next round, whose
    // resumed session otherwise thinks its changes are still in the working tree.
    let summary = e instanceof RoundFailure ? e.message : `Runnern avbröt varvet: ${e.message}`;
    if (commit && !replied)
      summary += ` Commit ${commit.slice(0, 10)} hann pushas till samtalets gren men kom inte med i ett svar.`;
    else if (stashed && !/git stash/.test(summary))
      summary += " Inget har pushats; ändringarna ligger i git stash och finns inte i arbetskatalogen nästa varv.";
    else if (!/pushats/.test(summary))
      summary += " Inget har pushats.";
    log(`#${conversationId}: varvet misslyckades: ${summary}`);

    // Only a claimed round can be reported as crashed (otherwise the claim itself failed, e.g.
    // 409 because Claude already works elsewhere - nothing to report).
    if (round) {
      try {
        await api.crash(conversationId, summary);
      } catch (reportError) {
        log(`#${conversationId}: kunde inte rapportera kraschen: ${reportError.message}`);
      }
    }
  } finally {
    await heartbeat.idle();
  }
  return { paused: false };
}

function round2(n) {
  return Math.round(n * 100) / 100;
}

// One answer in an idea chat (DESIGN.md, "Idéer"): no git, no build, Claude in read-only mode.
// Guarded like a task round (no new input -> no Claude; per-conversation and total limits), with
// its own, chattier limits.
export async function runIdeaRound({ api, claude, conversationId, guards, log = () => {} }) {
  let round = null;
  try {
    round = await api.claim(conversationId, "idea");
    const conversation = await api.conversation(conversationId);
    if (guards) {
      const refusal = guardRound({ conversation, round, guards });
      if (refusal) throw new RoundFailure(refusal);
      guards.recordRound(conversationId);
    }

    const sessionId = conversation.sessionId ?? null;
    const answer = await claude(buildPrompt(conversation, { resume: !!sessionId }), { sessionId, mode: "idea" });
    guards?.recordCost(answer.costUsd);
    await api.reply(conversationId, {
      body: answer.text || "(Claude lämnade inget svar.)",
      commits: [],
      links: [],
      sessionId: answer.sessionId ?? sessionId,
      costUsd: round2(answer.costUsd),
      durationSeconds: Math.round((answer.durationMs ?? 0) / 1000),
      question: false,
    });
    log(`Idé #${conversationId}: svar skickat`);
    return { paused: false };
  } catch (e) {
    if (e instanceof QuotaExhausted) {
      log(`Idé #${conversationId}: ${e.message}`);
      try { if (round) await api.release(conversationId); } catch (releaseError) { log(`Idé #${conversationId}: kunde inte lämna tillbaka: ${releaseError.message}`); }
      return { paused: true, resetAt: e.resetAt };
    }
    const summary = e instanceof RoundFailure ? e.message : `Runnern kunde inte svara: ${e.message}`;
    log(`Idé #${conversationId}: ${summary}`);
    if (round) {
      try { await api.crash(conversationId, summary); } catch (reportError) { log(`Idé #${conversationId}: kunde inte rapportera: ${reportError.message}`); }
    }
    return { paused: false };
  }
}

// "Avbryt och ta bort arbete": the conversation's branch is deleted (DESIGN.md, "Avbryta ett
// arbete") - nothing of it reached `test`. No Claude. Success removes the conversation on the
// app's side; failure flags it for IT.
export async function revertCancelledWork({ api, heartbeat, workspace, log = () => {} }) {
  let pending = [];
  try {
    pending = await api.pendingReverts();
  } catch (e) {
    log(`Kunde inte hämta avbrutna arbeten: ${e.message}`);
    return;
  }

  for (const work of pending) {
    try {
      await heartbeat.working(work.conversationId, "tar bort ändringar");
      const commit = await workspace.discardWork(work);
      await api.reverted(work.conversationId, commit);
      log(`#${work.conversationId}: avbrutet, grenen borttagen; snabbtestservern kör ${commit.slice(0, 10)} igen`);
    } catch (e) {
      const summary = e instanceof RoundFailure ? e.message : `Runnern kunde inte ta bort ändringarna: ${e.message}`;
      log(`#${work.conversationId}: ${summary}`);
      try { await api.revertFailed(work.conversationId, summary); } catch (reportError) { log(`#${work.conversationId}: kunde inte rapportera: ${reportError.message}`); }
    } finally {
      await heartbeat.idle();
    }
  }
}

// After "klar": the conversation's branch goes into `test` as one commit with its changelog entry,
// so the entry travels with the code (DESIGN.md, "Changelog"). A conflict or red build/tests is the
// work's problem: reported, and the conversation reopens for the owner and IT. Anything else (the
// network, a push race) is only logged and retried on the next poll.
export async function finishDoneWork({ api, heartbeat, workspace, log = () => {} }) {
  let pending = [];
  try {
    pending = await api.pendingChangelog();
  } catch (e) {
    log(`Kunde inte hämta changelog-poster: ${e.message}`);
    return;
  }

  for (const entry of pending) {
    try {
      await heartbeat.working(entry.conversationId, "för in arbetet i test");
      const commit = await workspace.finishWork(entry);
      await api.changelogCommitted(entry.conversationId, commit);
      log(`#${entry.conversationId}: klart och infört (${commit.slice(0, 10)})`);
    } catch (e) {
      if (e instanceof RoundFailure) {
        log(`#${entry.conversationId}: kunde inte föras in: ${e.message}`);
        try { await api.finishFailed(entry.conversationId, e.message); } catch (reportError) { log(`#${entry.conversationId}: kunde inte rapportera: ${reportError.message}`); }
      } else {
        log(`#${entry.conversationId}: kunde inte föras in, försöker igen: ${e.message}`);
      }
    } finally {
      await heartbeat.idle();
    }
  }
}
