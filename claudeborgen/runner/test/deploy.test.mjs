import assert from "node:assert/strict";
import { test } from "node:test";
import { loadConfig, loadDeployConfig } from "../lib/config.mjs";
import { createWorkspace, redact } from "../lib/workspace.mjs";

const URL_WITH_CREDS = "https://$chillin-snabbtest:hemligt@chillin-snabbtest.scm.azurewebsites.net/chillin-snabbtest.git";

function workspace(gitResult = () => ({ code: 0, stdout: "", output: "" })) {
  const calls = [];
  const logs = [];
  const runImpl = async (cmd, args) => {
    calls.push(args.join(" "));
    if (args[0] === "rev-parse") return { code: 0, stdout: "abc\n", output: "" };
    return gitResult(args);
  };
  const ws = createWorkspace({ cwd: "/p", branch: "test", buildCommand: "b", testCommand: "t", testGreenTag: "g", commandTimeoutMinutes: 1, deployGitUrl: URL_WITH_CREDS, log: (m) => logs.push(m), runImpl });
  return { ws, calls, logs };
}

// A round on conversation 7's branch (a new one: origin has no such branch).
async function prepared(ws) {
  await ws.prepare(7);
  return ws;
}

test("deploy: every push to the conversation's branch is pushed to Azure Local Git too, forced", async () => {
  const { ws, calls } = workspace((args) => ({ code: args[0] === "rev-parse" ? 1 : 0, stdout: "", output: "" }));
  await (await prepared(ws)).commitAndPush("#7: X");

  const pushes = calls.filter((c) => c.startsWith("push"));
  assert.deepEqual(pushes, ["push origin HEAD:refs/heads/claudeborgen/7", `push --force ${URL_WITH_CREDS} HEAD:master`]);
});

test("deploy: a failed Azure push is logged without the password, and doesn't fail the round", async () => {
  const { ws, logs } = workspace((args) => args.includes("--force")
    ? { code: 128, stdout: "", output: `fatal: unable to access '${URL_WITH_CREDS}': 401` }
    : { code: args[0] === "rev-parse" ? 1 : 0, stdout: "", output: "" });

  assert.equal(await (await prepared(ws)).commitAndPush("#7: X"), "abc");
  assert.ok(logs.some((l) => l.includes("Kunde inte pusha till Azure")));
  assert.ok(!logs.join("\n").includes("hemligt"), "Password never logged.");
});

test("deploy: no Azure URL configured -> only GitHub", async () => {
  const calls = [];
  const runImpl = async (cmd, args) => { calls.push(args.join(" ")); return { code: args[1] === "--verify" ? 1 : 0, stdout: args[0] === "status" ? "" : "x", output: "" }; };
  const ws = createWorkspace({ cwd: "/p", branch: "test", buildCommand: "b", testCommand: "t", testGreenTag: "g", commandTimeoutMinutes: 1, runImpl });
  await (await prepared(ws)).commitAndPush("#7: X");
  assert.deepEqual(calls.filter((c) => c.startsWith("push")), ["push origin HEAD:refs/heads/claudeborgen/7"]);
});

test("redact: credentials in URLs are hidden", () => {
  assert.equal(redact(`x ${URL_WITH_CREDS} y`), "x https://***@chillin-snabbtest.scm.azurewebsites.net/chillin-snabbtest.git y");
  assert.equal(redact("https://github.com/a/b.git"), "https://github.com/a/b.git");
});

test("config: the Azure URL comes from a file outside the repo, and must carry credentials", () => {
  const files = (map) => (p) => { for (const [k, v] of Object.entries(map)) if (p.endsWith(k)) return v; throw new Error("ENOENT"); };
  const base = JSON.stringify({ apiUrl: "https://a/", buildCommand: "b", testCommand: "t", deployGitUrlFile: "/secrets/azure" });

  const ok = loadConfig({ configPath: "/p/claudeborgen.json", env: { CLAUDEBORGEN_TOKEN: "t" }, readFile: files({ "claudeborgen.json": base, "/secrets/azure": URL_WITH_CREDS + "\n" }) });
  assert.equal(ok.deployGitUrl, URL_WITH_CREDS);

  assert.throws(() => loadConfig({ configPath: "/p/claudeborgen.json", env: { CLAUDEBORGEN_TOKEN: "t" }, readFile: files({ "claudeborgen.json": base, "/secrets/azure": "https://chillin.scm.azurewebsites.net/chillin.git" }) }), /med uppgifter/);

  const missing = loadConfig({ configPath: "/p/claudeborgen.json", env: { CLAUDEBORGEN_TOKEN: "t" }, readFile: files({ "claudeborgen.json": base }) });
  assert.equal(missing.deployGitUrl, null, "A missing file doesn't stop the runner...");
  assert.match(missing.deployGitWarning, /ingen driftsättning/, "...but it says so.");
});


test("deploy config: needs no agent token or app address - just claudeborgen.json and the Azure URL", () => {
  const files = (map) => (p) => { for (const [k, v] of Object.entries(map)) if (p.endsWith(k)) return v; throw new Error("ENOENT"); };
  const config = loadDeployConfig({
    configPath: "/p/claudeborgen.json",
    env: {},
    readFile: files({ "claudeborgen.json": JSON.stringify({ deployGitUrlFile: "/secrets/azure", deployGitBranch: "master" }), "/secrets/azure": URL_WITH_CREDS }),
  });
  assert.equal(config.deployGitUrl, URL_WITH_CREDS);
  assert.equal(config.deployGitBranch, "master");
  assert.equal(config.projectRoot, "/p");
});

test("deploy.mjs: a commit counts as on GitHub only on origin's project or conversation branch, after a fetch that worked", async () => {
  const { notOnGitHubReason } = await import("../lib/deployments.mjs");
  const config = { branch: "test", workBranchPrefix: "claudeborgen/" };
  const gitWith = ({ fetchCode = 0, branches = "" }) => {
    const calls = [];
    const git = async (...args) => {
      calls.push(args.join(" "));
      if (args[0] === "fetch") return { code: fetchCode, stdout: "", output: fetchCode ? "fatal: no network" : "" };
      return { code: 0, stdout: branches, output: "" };
    };
    return { git, calls };
  };

  const onTest = gitWith({ branches: "origin/test\norigin/HEAD\n" });
  assert.equal(await notOnGitHubReason(onTest.git, "abcdef1234567", config), null);
  assert.ok(onTest.calls[0].includes("--prune"), "Branches deleted on GitHub must not count.");

  assert.equal(await notOnGitHubReason(gitWith({ branches: "origin/claudeborgen/7\n" }).git, "abcdef1234567", config), null);
  assert.match(await notOnGitHubReason(gitWith({ branches: "" }).git, "abcdef1234567", config), /pusha dit först/);
  assert.match(await notOnGitHubReason(gitWith({ branches: "fork/test\norigin/other\n" }).git, "abcdef1234567", config), /pusha dit först/);
  assert.match(await notOnGitHubReason(gitWith({ fetchCode: 128, branches: "origin/test\n" }).git, "abcdef1234567", config), /git fetch/);
});

test("commitAndPush: a failed push keeps the changes in the stash instead of a commit the next round drops", async () => {
  const { ws, calls } = workspace((args) => {
    if (args[0] === "push" && args[1] === "origin") return { code: 1, stdout: "", output: "rejected" };
    return { code: args[0] === "rev-parse" ? 1 : 0, stdout: "", output: "" };
  });
  await prepared(ws);

  await assert.rejects(ws.commitAndPush("#7: X"), (e) => e.constructor.name === "RoundFailure" && /git stash/.test(e.message));
  const after = calls.slice(calls.findIndex((c) => c.startsWith("push origin")));
  assert.deepEqual(after.slice(1, 3), ["reset --soft HEAD~1", "stash push --include-untracked -m #7: X (push misslyckades)"]);
  assert.ok(!calls.some((c) => c.includes("--force")), "Nothing deployed.");
});

test("outsideChanges: a commit of Claude's own is kept on a local branch and the round's branch put back", async () => {
  let head = "aaaaaaaaaaaa";
  const calls = [];
  const runImpl = async (cmd, args) => {
    calls.push(args.join(" "));
    if (args[0] === "rev-parse" && args[1] === "--abbrev-ref") return { code: 0, stdout: "claudeborgen/7\n", output: "" };
    if (args[0] === "rev-parse" && args[1] === "HEAD") return { code: 0, stdout: head + "\n", output: "" };
    if (args[0] === "rev-parse") return { code: 0, stdout: "remote\n", output: "" };
    return { code: 0, stdout: "", output: "" };
  };
  const ws = createWorkspace({ cwd: "/p", branch: "test", buildCommand: "b", testCommand: "t", testGreenTag: "g", commandTimeoutMinutes: 1, runImpl });
  await ws.prepare(7);
  const before = await ws.snapshot();
  assert.equal(await ws.outsideChanges(before, 7), null, "Nothing moved.");

  head = "bbbbbbbbbbbb";
  const message = await ws.outsideChanges(before, 7);
  assert.match(message, /HEAD flyttades/);
  assert.match(message, /claudeborgen-raddning\/7-/);
  assert.ok(calls.some((c) => /^branch -f claudeborgen-raddning\/7-\d+ bbbbbbbbbbbb$/.test(c)));
  assert.ok(calls.includes("checkout -f claudeborgen/7"));
  assert.ok(calls.includes("reset --hard aaaaaaaaaaaa"));
});
