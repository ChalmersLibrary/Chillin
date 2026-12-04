// The per-conversation branches against real git repositories (a bare "origin", a bare "azure" and
// a clone), since it's all about what git does: rounds on the conversation's branch, "klar" into
// test as one commit, cancel as a deleted branch - and test untouched whenever something fails.
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { RoundFailure } from "../lib/errors.mjs";
import { createWorkspace } from "../lib/workspace.mjs";

function git(cwd, ...args) {
  return execFileSync("git", args, { cwd, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim();
}

function repo({ testCommand = "true", buildCommand = "true" } = {}) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "claudeborgen-branches-"));
  const origin = path.join(dir, "origin.git");
  const azure = path.join(dir, "azure.git");
  const work = path.join(dir, "work");
  git(dir, "init", "-q", "--bare", "-b", "test", origin);
  git(dir, "init", "-q", "--bare", "-b", "master", azure);
  git(dir, "clone", "-q", origin, work);
  git(work, "checkout", "-q", "-b", "test");
  git(work, "config", "user.name", "Test");
  git(work, "config", "user.email", "test@example.com");
  fs.writeFileSync(path.join(work, "app.txt"), "rad 1\n");
  fs.writeFileSync(path.join(work, "changelog.json"), "[]\n");
  git(work, "add", "-A");
  git(work, "commit", "-q", "-m", "start");
  git(work, "push", "-q", "origin", "test");

  // Someone else's commit straight on test, from another clone.
  const other = path.join(dir, "other");
  const pushToTest = (file, content, message) => {
    if (!fs.existsSync(other)) {
      git(dir, "clone", "-q", "-b", "test", origin, other);
      git(other, "config", "user.name", "Annan");
      git(other, "config", "user.email", "annan@example.com");
    }
    git(other, "pull", "-q", "origin", "test");
    fs.writeFileSync(path.join(other, file), content);
    git(other, "add", "-A");
    git(other, "commit", "-q", "-m", message);
    git(other, "push", "-q", "origin", "test");
    return git(other, "rev-parse", "HEAD");
  };

  const ws = createWorkspace({ cwd: work, branch: "test", buildCommand, testCommand, testGreenTag: "test-green", commandTimeoutMinutes: 1, changelogFile: "changelog.json", deployGitUrl: azure });
  const write = (file, content) => fs.writeFileSync(path.join(work, file), content);
  const remote = (ref) => { try { return git(origin, "rev-parse", "--verify", "--quiet", ref); } catch { return null; } };
  return { work, origin, azure, ws, write, remote, pushToTest };
}

test("round: work goes to the conversation's own branch and is deployed from there; test is untouched", async () => {
  const { work, azure, ws, write, remote } = repo();
  const testBefore = remote("test");

  await ws.prepare(12);
  write("export.txt", "knapp\n");
  const sha = await ws.commitAndPush("#12: Exportknapp");

  assert.equal(remote("claudeborgen/12"), sha);
  assert.equal(remote("test"), testBefore, "Nothing on test.");
  assert.equal(git(azure, "rev-parse", "master"), sha, "The fast test server runs the conversation's branch.");
  assert.equal(git(work, "status", "--porcelain"), "");
});

test("round: the next round continues the branch, with what has reached test since merged in", async () => {
  const { work, ws, write, remote, pushToTest } = repo();
  await ws.prepare(12);
  write("export.txt", "knapp\n");
  const first = await ws.commitAndPush("#12: Exportknapp");
  pushToTest("annat.txt", "annat arbete\n", "#13: Annat");

  await ws.prepare(12);
  write("export.txt", "knapp, grön\n");
  const second = await ws.commitAndPush("#12: Exportknapp");

  assert.equal(remote("claudeborgen/12"), second);
  git(work, "merge-base", "--is-ancestor", first, second);
  assert.equal(fs.readFileSync(path.join(work, "annat.txt"), "utf8"), "annat arbete\n", "Tried against the latest test.");
});

test("round: a conflict with test fails the round before Claude, leaving the branch and tree as they were", async () => {
  const { work, ws, write, remote, pushToTest } = repo();
  await ws.prepare(12);
  write("app.txt", "rad 1\nfrån arbete 12\n");
  const pushed = await ws.commitAndPush("#12: Lägg till rad");
  pushToTest("app.txt", "rad 1\nnågot helt annat\n", "#13: Krock");

  await assert.rejects(ws.prepare(12), (e) => e instanceof RoundFailure && /krockar/.test(e.message));

  assert.equal(remote("claudeborgen/12"), pushed);
  assert.equal(git(work, "status", "--porcelain"), "");
});

test("klar: the branch goes into test as one commit with the changelog entry, deployed, tagged green, branch gone", async () => {
  const { work, azure, ws, write, remote } = repo();
  await ws.prepare(12);
  write("export.txt", "knapp\n");
  await ws.commitAndPush("#12: Exportknapp");
  write("export.txt", "knapp, grön\n");
  await ws.commitAndPush("#12: Exportknapp");
  const testBefore = remote("test");

  const commit = await ws.finishWork({ conversationId: 12, date: "2026-12-03", text: "Exportknapp på listan" });

  assert.equal(remote("test"), commit);
  assert.equal(git(work, "rev-parse", `${commit}~1`), testBefore, "One commit on top of test.");
  assert.equal(git(work, "log", "-1", "--format=%s", commit), "#12: Exportknapp på listan");
  assert.equal(git(work, "show", `${commit}:export.txt`), "knapp, grön");
  assert.equal(JSON.parse(git(work, "show", `${commit}:changelog.json`))[0].conversationId, 12);
  assert.equal(remote("claudeborgen/12"), null, "Branch deleted.");
  assert.equal(git(azure, "rev-parse", "master"), commit);
  assert.equal(remote("refs/tags/test-green"), commit);
});

test("klar: red tests bring nothing in - test and the branch stay as they were", async () => {
  const { work, ws, write, remote } = repo({ testCommand: "false" });
  await ws.prepare(12);
  write("export.txt", "knapp\n");
  const pushed = await ws.commitAndPush("#12: Exportknapp");
  const testBefore = remote("test");

  await assert.rejects(ws.finishWork({ conversationId: 12, date: "2026-12-03", text: "Exportknapp" }), (e) => e instanceof RoundFailure && /Testerna blev röda/.test(e.message));

  assert.equal(remote("test"), testBefore);
  assert.equal(remote("claudeborgen/12"), pushed);
  assert.equal(git(work, "status", "--porcelain"), "");
});

test("klar: a conflict with test brings nothing in", async () => {
  const { work, ws, write, remote, pushToTest } = repo();
  await ws.prepare(12);
  write("app.txt", "rad 1\nfrån arbete 12\n");
  await ws.commitAndPush("#12: Lägg till rad");
  const testBefore = pushToTest("app.txt", "rad 1\nnågot helt annat\n", "#13: Krock");

  await assert.rejects(ws.finishWork({ conversationId: 12, date: "2026-12-03", text: "Rad" }), (e) => e instanceof RoundFailure && /krockar/.test(e.message));

  assert.equal(remote("test"), testBefore);
  assert.equal(git(work, "status", "--porcelain"), "");
});

test("klar: repeated (the report to the app failed) -> nothing new, test's commit back", async () => {
  const { ws, write, remote } = repo();
  await ws.prepare(12);
  write("export.txt", "knapp\n");
  await ws.commitAndPush("#12: Exportknapp");
  const first = await ws.finishWork({ conversationId: 12, date: "2026-12-03", text: "Exportknapp" });

  assert.equal(await ws.finishWork({ conversationId: 12, date: "2026-12-03", text: "Exportknapp" }), first);
  assert.equal(remote("test"), first);
});

test("klar: a conversation that never pushed anything gets just its changelog entry", async () => {
  const { work, ws, remote } = repo();
  const commit = await ws.finishWork({ conversationId: 5, date: "2026-12-03", text: "Bara en fråga" });

  assert.equal(remote("test"), commit);
  assert.equal(JSON.parse(git(work, "show", `${commit}:changelog.json`))[0].conversationId, 5);
});

test("cancel: the branch is deleted, test untouched, and the fast test server back on test", async () => {
  const { azure, ws, write, remote } = repo();
  await ws.prepare(12);
  write("export.txt", "knapp\n");
  await ws.commitAndPush("#12: Exportknapp");
  const testHead = remote("test");

  const result = await ws.discardWork({ conversationId: 12, title: "Exportknapp", commits: [] });

  assert.equal(result, testHead);
  assert.equal(remote("claudeborgen/12"), null);
  assert.equal(remote("test"), testHead);
  assert.equal(git(azure, "rev-parse", "master"), testHead);
});

test("cancel: already gone (deleted by hand) is fine", async () => {
  const { ws, remote } = repo();
  assert.equal(await ws.discardWork({ conversationId: 99 }), remote("test"));
});

test("deploy: Azure Local Git gets exactly what was pushed, even if it had diverged", async () => {
  const { work, azure, ws, write } = repo();
  git(work, "push", "-q", azure, "HEAD:master");
  git(work, "commit", "-q", "--allow-empty", "-m", "bara i azure");
  git(work, "push", "-q", "-f", azure, "HEAD:master");
  git(work, "reset", "-q", "--hard", "HEAD~1");

  await ws.prepare(7);
  write("ny.txt", "x\n");
  const sha = await ws.commitAndPush("#7: Ny fil");

  assert.equal(git(azure, "rev-parse", "master"), sha);
});
