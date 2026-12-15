// Everything the round does to the project checkout: git, build, tests. One interface, two
// implementations - the real one, and the fake one for --fake (nothing is touched or pushed).
import fs from "node:fs";
import path from "node:path";
import { RoundFailure } from "./errors.mjs";
import { run, runShell, tail } from "./exec.mjs";

// The project's changelog file (DESIGN.md, "Changelog"): a JSON array, newest first. Adds the
// entry for a done conversation at the top, unless it's already there. Returns whether it changed.
// hidden: the owner left the work out of the changelog; the entry is written all the same, since it
// is what marks the work as in, but the app doesn't show it.
export function addChangelogEntry(file, { conversationId, date, text, hidden = false }, { readFile = fs.readFileSync, writeFile = fs.writeFileSync } = {}) {
  let entries = [];
  try {
    entries = JSON.parse(readFile(file, "utf8"));
  } catch (e) {
    if (e.code !== "ENOENT") throw new Error(`Kunde inte läsa changelogen ${file}: ${e.message}`);
  }
  if (!Array.isArray(entries)) throw new Error(`Changelogen ${file} är inte en JSON-lista.`);
  if (entries.some((e) => e.conversationId === conversationId)) return false;

  entries.unshift(hidden ? { date, items: [text], conversationId, hidden: true } : { date, items: [text], conversationId });
  writeFile(file, JSON.stringify(entries, null, 2) + "\n");
  return true;
}

// Hides the credentials of a URL like https://user:password@host/… in anything logged.
export function redact(text) {
  return String(text ?? "").replace(/(https?:\/\/)[^@\s/]+@/g, "$1***@");
}

// Each task conversation works on its own branch, <workBranchPrefix><id> (DESIGN.md, "Grenar per
// samtal"): every round is pushed there and deployed from there, and nothing reaches `branch` (test)
// until the owner says "klar" - then it goes in as one commit with the changelog entry, after a
// green build and green tests. Cancelled work is just its branch deleted.
export function createWorkspace({ cwd, branch, workBranchPrefix = "claudeborgen/", buildCommand, testCommand, testGreenTag, commandTimeoutMinutes, changelogFile, deployGitUrl = null, deployGitBranch = "master", log = () => {}, runImpl = run, shellImpl = runShell, files }) {
  const timeoutMs = commandTimeoutMinutes * 60 * 1000;
  const workBranch = (conversationId) => `${workBranchPrefix}${conversationId}`;
  // The branch the current round works on (set by prepare); commitAndPush pushes there.
  let current = null;

  async function git(...args) {
    const r = await runImpl("git", args, { cwd, timeoutMs: 5 * 60 * 1000 });
    if (r.code !== 0) throw new Error(`git ${args.join(" ")} misslyckades: ${tail(r.output, 1000)}`);
    return r.stdout.trim();
  }

  // Like git(), but the caller decides what a failure means.
  const tryGit = (...args) => runImpl("git", args, { cwd, timeoutMs: 5 * 60 * 1000 });

  async function command(line) {
    const r = await shellImpl(line, { cwd, timeoutMs });
    const summary = r.timedOut ? `Avbröts efter ${commandTimeoutMinutes} minuter.\n${tail(r.output)}` : tail(r.output);
    return { ok: r.code === 0, summary };
  }

  async function remoteBranchExists(name) {
    return (await tryGit("rev-parse", "--verify", "--quiet", `refs/remotes/origin/${name}`)).code === 0;
  }

  // A clean tree, up to date with GitHub, on `branch`. Refuses a dirty tree rather than guessing
  // whose changes those are.
  async function onCleanBranch() {
    if ((await git("status", "--porcelain")) !== "")
      throw new RoundFailure("Arbetskatalogen har oincheckade ändringar sedan tidigare. Runnern rör dem inte - någon behöver titta (git status).");
    await git("fetch", "--prune", "origin");
    await git("checkout", "-B", branch, `origin/${branch}`);
  }

  async function deleteWorkBranch(name) {
    if (await remoteBranchExists(name)) {
      const r = await tryGit("push", "origin", "--delete", name);
      if (r.code !== 0) log(`Kunde inte ta bort grenen ${name} på GitHub: ${tail(r.output, 500)}`);
    }
    await tryGit("branch", "-D", name); // there may be no local copy - fine
  }

  return {
    workBranch,

    async hasChanges() {
      return (await git("status", "--porcelain")) !== "";
    },

    // On the conversation's branch before Claude starts: the existing one, or a new one from
    // `branch`. What has reached `branch` since is merged in, so the work is always tried against
    // the latest - and so "klar" later goes in without conflicts.
    async prepare(conversationId) {
      await onCleanBranch();
      const name = workBranch(conversationId);
      const exists = await remoteBranchExists(name);
      await git("checkout", "-B", name, exists ? `origin/${name}` : `origin/${branch}`);
      if (exists) {
        const merge = await tryGit("merge", "--no-edit", `origin/${branch}`);
        if (merge.code !== 0) {
          await tryGit("merge", "--abort");
          await tryGit("reset", "--hard", `origin/${name}`);
          throw new RoundFailure(`Samtalets gren ${name} krockar med det som tillkommit på ${branch} sedan arbetet började, och git kunde inte slå ihop dem. IT behöver slå ihop dem för hand:\n${tail(merge.output, 1500)}`);
        }
      }
      current = name;
    },

    build: () => command(buildCommand),
    test: () => command(testCommand),

    // The round's changes, pushed to the conversation's branch and deployed from there. Only the
    // runner writes that branch, so there is nothing to rebase onto.
    async commitAndPush(message) {
      if (!current) throw new Error("commitAndPush utan prepare - vilken gren?");
      await git("add", "-A");
      await git("commit", "-m", message);
      const pushed = await tryGit("push", "origin", `HEAD:refs/heads/${current}`);
      if (pushed.code !== 0) {
        // The next prepare starts the branch over from origin and would drop the commit: keep the
        // changes in the stash instead, like a red build.
        const stashMessage = `${message} (push misslyckades)`;
        await git("reset", "--soft", "HEAD~1");
        await git("stash", "push", "--include-untracked", "-m", stashMessage);
        throw new RoundFailure(`Kunde inte pusha till GitHub. Inget har pushats; ändringarna ligger i git stash ("${stashMessage}") och finns inte i arbetskatalogen nästa varv.\n${tail(pushed.output, 800)}`);
      }
      await this.deploy();
      return git("rev-parse", "HEAD");
    },

    // Where the round starts from, to see afterwards that Claude didn't commit, switch branch or
    // push on its own (the system prompt forbids it; this is what makes it a rule).
    async snapshot() {
      const ref = async (name) => { const r = await tryGit("rev-parse", "--verify", "--quiet", name); return r.code === 0 ? r.stdout.trim() : null; };
      const remotes = [...new Set([branch, current].filter(Boolean))].map((b) => `refs/remotes/origin/${b}`);
      const tracking = {};
      for (const r of remotes) tracking[r] = await ref(r);
      return { head: await git("rev-parse", "HEAD"), branch: await git("rev-parse", "--abbrev-ref", "HEAD"), tracking };
    },

    // Null if git looks as at `before`. Otherwise says what moved, and puts the tree back on the
    // round's branch at `before.head`: commits Claude made are kept on a local rescue branch and
    // uncommitted changes in the stash, so nothing is lost and nothing is pushed.
    async outsideChanges(before, conversationId) {
      const now = await this.snapshot();
      const moved = [];
      if (now.branch !== before.branch) moved.push(`grenen byttes från ${before.branch} till ${now.branch}`);
      if (now.head !== before.head) moved.push(`HEAD flyttades från ${before.head.slice(0, 10)} till ${now.head.slice(0, 10)} (en commit)`);
      for (const [r, sha] of Object.entries(before.tracking))
        if (now.tracking[r] !== sha) moved.push(`${r.replace("refs/remotes/", "")} flyttades (en push eller fetch)`);
      if (moved.length === 0) return null;

      const kept = [];
      if (now.head !== before.head) {
        const rescue = `claudeborgen-raddning/${conversationId}-${Date.now()}`;
        await git("branch", "-f", rescue, now.head);
        kept.push(`Claudes commits finns på den lokala grenen ${rescue}.`);
      }
      if (await this.hasChanges()) {
        await git("stash", "push", "--include-untracked", "-m", `claudeborgen #${conversationId}: ändringar efter egen commit/grenbyte`);
        kept.push("Ändringar som inte var committade ligger i git stash.");
      }
      await git("checkout", "-f", before.branch);
      await git("reset", "--hard", before.head);
      return `Claude ändrade git på egen hand under varvet (${moved.join("; ")}). Runnern pushar inget från ett sådant varv. ${kept.join(" ")}`.trim();
    },

    // Azure Local Git: pushing there builds and deploys (DESIGN.md, "Driftsättning"). Forced - it's a
    // deploy target, not a source of truth, so it simply gets exactly what HEAD is: a conversation's
    // branch after a round, `branch` after "klar" or a cancel. A failure doesn't fail the round (the
    // change is on GitHub); the next push deploys everything anyway.
    async deploy() {
      if (!deployGitUrl) return;
      const r = await runImpl("git", ["push", "--force", deployGitUrl, `HEAD:${deployGitBranch}`], { cwd, timeoutMs: 10 * 60 * 1000 });
      if (r.code !== 0) log(`Kunde inte pusha till Azure för driftsättning: ${redact(tail(r.output, 800))}`);
      else log("Pushat till Azure för driftsättning.");
    },

    // Keeps a failed round's changes without leaving the tree dirty for the next round.
    async stash(message) {
      await git("stash", "push", "--include-untracked", "-m", message);
    },

    async markGreen(commit) {
      await git("tag", "-f", testGreenTag, commit);
      await git("push", "-f", "origin", `refs/tags/${testGreenTag}`);
    },

    // Is `commit` part of what's deployed? True also when a later commit was deployed directly
    // (CI may skip versions). Fetches first, since the deployed commit may be newer than ours.
    async isDeployed(commit, deployedCommit) {
      if (!deployedCommit) return false;
      if (commit === deployedCommit) return true;
      await runImpl("git", ["fetch", "--quiet", "origin"], { cwd, timeoutMs: 5 * 60 * 1000 });
      const r = await runImpl("git", ["merge-base", "--is-ancestor", commit, deployedCommit], { cwd, timeoutMs: 60 * 1000 });
      return r.code === 0; // 1 = not included; anything else (unknown commit) = can't tell, so not yet
    },

    // "Avbryt och ta bort arbete" (DESIGN.md, "Avbryta ett arbete"): nothing of the work reached
    // `branch`, so it's only the conversation's branch that goes. The fast test server goes back
    // to `branch`. Returns `branch`'s commit.
    async discardWork({ conversationId }) {
      await onCleanBranch();
      await deleteWorkBranch(workBranch(conversationId));
      current = null;
      await this.deploy();
      return git("rev-parse", "HEAD");
    },

    // "Klar" (DESIGN.md, "Changelog"): the conversation's branch goes into `branch` as one commit,
    // together with its changelog entry - but only with a green build and green tests. A conflict or
    // anything red throws RoundFailure and leaves `branch` untouched. Safe to repeat: work already
    // in returns `branch`'s commit. A conversation that never pushed anything gets just its entry.
    async finishWork({ conversationId, date, text, hidden }) {
      if (!changelogFile) throw new RoundFailure("claudeborgen.json saknar changelogFile.");
      await onCleanBranch();
      const name = workBranch(conversationId);
      const hasWork = await remoteBranchExists(name);

      const undo = async () => { await tryGit("reset", "--hard", `origin/${branch}`); await tryGit("clean", "-fd"); };
      if (hasWork) {
        const merge = await tryGit("merge", "--squash", `origin/${name}`);
        if (merge.code !== 0) {
          await undo();
          throw new RoundFailure(`Arbetet på ${name} krockar med det som tillkommit på ${branch}, och git kunde inte slå ihop dem. Inget har förts in:\n${tail(merge.output, 1500)}`);
        }
      }
      addChangelogEntry(path.join(cwd, changelogFile), { conversationId, date, text, hidden }, files);

      if (!(await this.hasChanges())) {
        // Already in (a repeat after the report to the app failed): just tidy up.
        if (hasWork) await deleteWorkBranch(name);
        return git("rev-parse", "HEAD");
      }

      if (hasWork) {
        const build = await this.build();
        if (!build.ok) { await undo(); throw new RoundFailure(`Bygget blev rött när arbetet slogs ihop med ${branch}. Inget har förts in:\n${build.summary}`); }
        const tests = await this.test();
        if (!tests.ok) { await undo(); throw new RoundFailure(`Testerna blev röda när arbetet slogs ihop med ${branch}. Inget har förts in:\n${tests.summary}`); }
      }

      await git("add", "-A");
      await git("commit", "-m", `#${conversationId}: ${text}`);
      try {
        await git("push", "origin", `HEAD:${branch}`);
      } catch (e) {
        await undo(); // someone pushed meanwhile - the next poll starts over from theirs
        throw e;
      }
      const commit = await git("rev-parse", "HEAD");
      current = null;
      await this.deploy();
      if (hasWork) {
        await deleteWorkBranch(name);
        try { await this.markGreen(commit); } catch (e) { log(`Kunde inte flytta ${testGreenTag}: ${e.message}`); }
      }
      return commit;
    },
  };
}

// --fake: no git, no build, no Claude changes. Tests are red/green per the markers in the latest
// human message, same markers as the app's in-process FakeClaude ([röd], [röd!], [krasch] - the
// last one handled in the fake Claude). Lets the whole runner <-> app chain be tried on the
// isolated fast test server.
export function createFakeWorkspace({ markers }) {
  let counter = 0;
  return {
    // A question round changes nothing, like the real thing.
    hasChanges: async () => { const m = markers(); return !(m.instruction.includes("[fråga]") && !m.isFixRound); },
    prepare: async () => {},
    build: async () => ({ ok: true, summary: "Bygget grönt (fejkat)." }),
    async test() {
      const m = markers();
      const red = m.instruction.includes("[röd!]") || (m.instruction.includes("[röd]") && !m.isFixRound);
      return red ? { ok: false, summary: "Fejkrunnern låtsades att 1 test är rött." } : { ok: true, summary: "Alla tester gröna (fejkat)." };
    },
    commitAndPush: async () => `fejk${Date.now().toString(16).slice(-5)}${++counter}`,
    deploy: async () => {},
    finishWork: async () => `fejk-klar${++counter}`,
    discardWork: async () => `fejk-borttaget${++counter}`,
    isDeployed: async () => true,
    stash: async () => {},
    markGreen: async () => {},
  };
}
