import assert from "node:assert/strict";
import { mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import {
  compareReleaseVersions,
  updateReleasePolicy
} from "./update-release-policy.mjs";

const NOW = new Date("2026-12-28T08:00:00Z");

function createFixture() {
  const root = mkdtempSync(join(tmpdir(), "icc-policy-"));
  const policyRepo = join(root, "policy");
  for (const channel of ["stable", "beta", "preview"]) {
    mkdirSync(join(policyRepo, channel), { recursive: true });
  }
  const documents = {
    "stable/net6.json": makeDocument("stable", "net6", "1.8.1.8"),
    "stable/net10.json": makeDocument("stable", "net10", "1.8.1.9"),
    "beta/net10.json": makeDocument("beta", "net10", "1.8.1.9"),
    "preview/net10.json": makeDocument("preview", "net10", "1.8.1.9")
  };
  for (const [relativePath, document] of Object.entries(documents)) {
    writeFileSync(join(policyRepo, relativePath), `${JSON.stringify(document, null, 2)}\n`);
  }
  return { root, policyRepo };
}

function makeDocument(channel, track, latest) {
  return {
    schemaVersion: 1,
    channel,
    track,
    revision: 2026122802,
    issuedAt: "2026-12-28T00:00:00Z",
    expiresAt: "2027-06-28T00:00:00Z",
    latest,
    rolloutPercent: 100,
    minimumUpdaterVersion: "1.8.1.8",
    steps: [],
    revokedVersions: [],
    packages: {},
    deviceOverrides: {}
  };
}

function writeManifest(root, version) {
  const path = join(root, `InkCanvasForClass.CE.${version}.manifest.json`);
  writeFileSync(path, JSON.stringify({ version, files: [] }));
  return path;
}

test("version ordering treats stable as newer than prerelease", () => {
  assert.ok(compareReleaseVersions("1.8.1.10-preview1", "1.8.1.9") > 0);
  assert.ok(compareReleaseVersions("1.8.1.10", "1.8.1.10-preview1") > 0);
  assert.ok(compareReleaseVersions("1.8.1.10-preview2", "1.8.1.10-preview1") > 0);
  assert.ok(compareReleaseVersions("1.8.1.10-beta1", "1.8.1.10-preview1") < 0);
  assert.ok(compareReleaseVersions("1.8.1.10-beta2", "1.8.1.10-preview1") > 0);
});

test("stable both publishes both tracks atomically", () => {
  const { root, policyRepo } = createFixture();
  try {
    const manifest = writeManifest(root, "1.8.1.10");
    const result = updateReleasePolicy({
      repo: policyRepo,
      version: "1.8.1.10",
      channel: "stable",
      scope: "both",
      manifest,
      now: NOW
    });
    assert.deepEqual(result.changedTracks, ["net6", "net10"]);
    for (const track of ["net6", "net10"]) {
      const document = JSON.parse(readFileSync(join(policyRepo, "stable", `${track}.json`), "utf8"));
      assert.equal(document.latest, "1.8.1.10");
      assert.equal(document.revision, 2026122803);
      assert.equal(document.steps.length, 1);
      assert.equal(document.steps[0].from.minInclusive, track === "net6" ? "1.8.1.8" : "1.8.1.9");
      assert.equal(document.steps[0].from.maxExclusive, "1.8.1.10");
      assert.equal(document.packages["1.8.1.10"].manifestSha256, result.manifestSha256);
    }
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test("stable net6-only publishes only net6 with a supported release tag", () => {
  const { root, policyRepo } = createFixture();
  try {
    const manifest = writeManifest(root, "1.8.1.10");
    const result = updateReleasePolicy({
      repo: policyRepo,
      version: "1.8.1.10",
      channel: "stable",
      scope: "net6-only",
      releaseTag: "1.8.1.10-net6",
      manifest,
      now: NOW
    });
    assert.deepEqual(result.changedTracks, ["net6"]);
    const net6 = JSON.parse(readFileSync(join(policyRepo, "stable", "net6.json"), "utf8"));
    const net10 = JSON.parse(readFileSync(join(policyRepo, "stable", "net10.json"), "utf8"));
    assert.equal(net6.latest, "1.8.1.10");
    assert.equal(net6.packages["1.8.1.10"].releaseTag, "1.8.1.10-net6");
    assert.equal(net10.latest, "1.8.1.9");
    assert.equal(net10.packages["1.8.1.10"], undefined);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test("preview release only publishes net10 and is idempotent", () => {
  const { root, policyRepo } = createFixture();
  try {
    const manifest = writeManifest(root, "1.8.1.10-preview1");
    const options = {
      repo: policyRepo,
      version: "1.8.1.10-preview1",
      channel: "preview",
      scope: "net10-only",
      manifest,
      now: NOW
    };
    assert.deepEqual(updateReleasePolicy(options).changedTracks, ["net10"]);
    const before = readFileSync(join(policyRepo, "preview", "net10.json"), "utf8");
    assert.deepEqual(updateReleasePolicy(options).changedTracks, []);
    assert.equal(readFileSync(join(policyRepo, "preview", "net10.json"), "utf8"), before);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test("mismatched manifest hash fails without writing any policy", () => {
  const { root, policyRepo } = createFixture();
  try {
    const firstManifest = writeManifest(root, "1.8.1.10");
    updateReleasePolicy({
      repo: policyRepo,
      version: "1.8.1.10",
      channel: "stable",
      scope: "both",
      manifest: firstManifest,
      now: NOW
    });
    const beforeNet6 = readFileSync(join(policyRepo, "stable", "net6.json"), "utf8");
    const changedManifest = join(root, "changed.json");
    writeFileSync(changedManifest, JSON.stringify({ version: "1.8.1.10", files: ["changed"] }));
    writeFileSync(
      join(root, "InkCanvasForClass.CE.1.8.1.10.manifest.json"),
      readFileSync(changedManifest)
    );
    assert.throws(
      () =>
        updateReleasePolicy({
          repo: policyRepo,
          version: "1.8.1.10",
          channel: "stable",
          scope: "both",
          manifest: firstManifest,
          now: NOW
        }),
      /different immutable package metadata/
    );
    assert.equal(readFileSync(join(policyRepo, "stable", "net6.json"), "utf8"), beforeNet6);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test("overlapping policy route is rejected", () => {
  const { root, policyRepo } = createFixture();
  try {
    const path = join(policyRepo, "preview", "net10.json");
    const document = JSON.parse(readFileSync(path, "utf8"));
    document.steps.push({
      id: "manual",
      from: { minInclusive: "1.8.1.8", maxExclusive: "1.8.1.10-preview1" },
      target: "1.8.1.10-preview1",
      severity: "optional"
    });
    writeFileSync(path, `${JSON.stringify(document, null, 2)}\n`);
    const manifest = writeManifest(root, "1.8.1.10-preview1");
    assert.throws(
      () =>
        updateReleasePolicy({
          repo: policyRepo,
          version: "1.8.1.10-preview1",
          channel: "preview",
          scope: "net10-only",
          manifest,
          now: NOW
        }),
      /overlaps automatic route/
    );
    const after = JSON.parse(readFileSync(path, "utf8"));
    assert.equal(after.packages["1.8.1.10-preview1"], undefined);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});
