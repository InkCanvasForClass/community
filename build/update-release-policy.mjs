import { createHash } from "node:crypto";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { basename, join } from "node:path";
import { pathToFileURL } from "node:url";
import { parseArgs } from "node:util";

const VERSION_PATTERN =
  /^[vV]?(?<base>\d+\.\d+\.\d+(?:\.\d+)?)(?:-(?<channel>beta|preview)(?<sequence>[1-9]\d*))?$/;
const CHANNELS = new Set(["stable", "beta", "preview"]);
const SCOPES = new Set(["both", "net6-only", "net10-only"]);
const SEVERITIES = new Set(["optional", "recommended", "required", "critical"]);

export function parseReleaseVersion(value) {
  const match = VERSION_PATTERN.exec(String(value ?? "").trim());
  if (!match) {
    throw new Error(`Invalid release version '${value}'.`);
  }
  const parts = match.groups.base.split(".").map((part) => Number.parseInt(part, 10));
  while (parts.length < 4) parts.push(-1);
  const channel = (match.groups.channel ?? "").toLowerCase();
  return {
    normalized: String(value).trim().replace(/^[vV]/, ""),
    parts,
    channel,
    sequence: channel ? Number.parseInt(match.groups.sequence, 10) : 0,
    stable: channel ? 0 : 1
  };
}

export function compareReleaseVersions(left, right) {
  const a = typeof left === "string" ? parseReleaseVersion(left) : left;
  const b = typeof right === "string" ? parseReleaseVersion(right) : right;
  for (let index = 0; index < 4; index++) {
    if (a.parts[index] !== b.parts[index]) {
      return a.parts[index] < b.parts[index] ? -1 : 1;
    }
  }
  if (a.stable !== b.stable) return a.stable < b.stable ? -1 : 1;
  if (!a.channel) return 0;
  if (a.sequence !== b.sequence) return a.sequence < b.sequence ? -1 : 1;
  return a.channel === b.channel ? 0 : a.channel < b.channel ? -1 : 1;
}

export function rangesOverlap(left, right) {
  if (
    left.maxExclusive &&
    right.minInclusive &&
    compareReleaseVersions(left.maxExclusive, right.minInclusive) <= 0
  ) {
    return false;
  }
  if (
    right.maxExclusive &&
    left.minInclusive &&
    compareReleaseVersions(right.maxExclusive, left.minInclusive) <= 0
  ) {
    return false;
  }
  return true;
}

export function updatePolicyDocument(document, input, now) {
  if (!document || document.schemaVersion !== 1) {
    throw new Error("Update policy schemaVersion must be 1.");
  }
  if (document.channel !== input.channel || document.track !== input.track) {
    throw new Error(
      `Policy identity mismatch: expected ${input.channel}/${input.track}, got ${document.channel}/${document.track}.`
    );
  }
  if (!Number.isSafeInteger(document.revision) || document.revision <= 0) {
    throw new Error("Update policy revision must be a positive integer.");
  }
  if (!Array.isArray(document.steps) || !Array.isArray(document.revokedVersions)) {
    throw new Error("Update policy steps and revokedVersions must be arrays.");
  }
  if (!document.packages || typeof document.packages !== "object" || Array.isArray(document.packages)) {
    throw new Error("Update policy packages must be an object.");
  }

  parseReleaseVersion(document.latest);
  if (document.revokedVersions.includes(input.version)) {
    throw new Error(`Refusing to publish policy route for revoked version ${input.version}.`);
  }

  const existingPackage = document.packages[input.version];
  if (existingPackage) {
    if (
      existingPackage.releaseTag !== input.releaseTag ||
      existingPackage.manifest !== input.manifestName ||
      String(existingPackage.manifestSha256).toLowerCase() !== input.manifestSha256
    ) {
      throw new Error(
        `Release ${input.version} is already recorded with different immutable package metadata.`
      );
    }
  }

  let changed = false;
  if (!existingPackage) {
    document.packages[input.version] = {
      releaseTag: input.releaseTag,
      manifest: input.manifestName,
      manifestSha256: input.manifestSha256
    };
    changed = true;
  }

  const comparison = compareReleaseVersions(input.version, document.latest);
  if (comparison > 0) {
    const candidate = {
      id: `release-${input.version}`,
      from: {
        minInclusive: document.latest,
        maxExclusive: input.version
      },
      target: input.version,
      severity: input.severity,
      targetRuntime: input.track,
      reason: `Published ${input.channel} release ${input.version}`
    };

    const duplicateId = document.steps.find((step) => step?.id === candidate.id);
    if (duplicateId) {
      throw new Error(`Policy step id '${candidate.id}' already exists for another route.`);
    }
    for (const step of document.steps) {
      if (step?.from && rangesOverlap(step.from, candidate.from)) {
        throw new Error(
          `Policy step '${step.id ?? "unknown"}' overlaps automatic route ${candidate.from.minInclusive} -> ${input.version}.`
        );
      }
    }

    document.steps.push(candidate);
    document.latest = input.version;
    changed = true;
  } else if (comparison < 0) {
    console.log(
      `Keeping policy latest ${document.latest}; adding metadata for historical release ${input.version}.`
    );
  }

  if (changed) {
    document.revision += 1;
    document.issuedAt = now.toISOString().replace(/\.\d{3}Z$/, "Z");
    document.expiresAt = new Date(now.getTime() + 180 * 24 * 60 * 60 * 1000)
      .toISOString()
      .replace(/\.\d{3}Z$/, "Z");
  }
  return changed;
}

export function updateReleasePolicy(options) {
  const {
    repo,
    version,
    channel,
    scope,
    releaseTag,
    manifest,
    severity = "optional",
    now = new Date(),
    dryRun = false
  } = options;

  const parsedVersion = parseReleaseVersion(version);
  const normalizedVersion = parsedVersion.normalized;
  const derivedChannel = parsedVersion.channel || "stable";
  if (derivedChannel !== channel) {
    throw new Error(`Version ${normalizedVersion} resolves to channel ${derivedChannel}, not ${channel}.`);
  }
  if (!CHANNELS.has(channel)) throw new Error(`Invalid channel '${channel}'.`);
  if (!SCOPES.has(scope)) throw new Error(`Invalid release scope '${scope}'.`);
  if (channel !== "stable" && scope !== "net10-only") {
    throw new Error(`Channel '${channel}' only supports the net10-only scope.`);
  }
  if (!SEVERITIES.has(severity)) throw new Error(`Invalid policy severity '${severity}'.`);
  if (!(now instanceof Date) || Number.isNaN(now.getTime())) {
    throw new Error("Invalid current timestamp.");
  }
  if (!repo || !existsSync(repo)) throw new Error(`Policy repository path does not exist: ${repo}`);
  if (!manifest || !existsSync(manifest)) throw new Error(`Manifest does not exist: ${manifest}`);

  const manifestName = basename(manifest);
  const expectedManifestName = `InkCanvasForClass.CE.${normalizedVersion}.manifest.json`;
  if (manifestName !== expectedManifestName) {
    throw new Error(`Manifest file name must be ${expectedManifestName}, got ${manifestName}.`);
  }
  const manifestBytes = readFileSync(manifest);
  JSON.parse(manifestBytes.toString("utf8"));
  const manifestSha256 = createHash("sha256").update(manifestBytes).digest("hex");
  const resolvedReleaseTag = String(releaseTag || normalizedVersion).trim();
  if (
    resolvedReleaseTag !== normalizedVersion &&
    !resolvedReleaseTag.startsWith(`${normalizedVersion}-`)
  ) {
    throw new Error(
      `Release tag '${resolvedReleaseTag}' must equal ${normalizedVersion} or start with ${normalizedVersion}-.`
    );
  }

  const tracks =
    channel !== "stable"
      ? ["net10"]
      : scope === "both"
        ? ["net6", "net10"]
        : scope === "net6-only"
          ? ["net6"]
          : ["net10"];
  const pendingWrites = [];
  const changedTracks = [];

  for (const track of tracks) {
    const relativePath = join(channel, `${track}.json`);
    const absolutePath = join(repo, relativePath);
    if (!existsSync(absolutePath)) {
      throw new Error(`Policy file does not exist: ${relativePath}`);
    }
    const document = JSON.parse(readFileSync(absolutePath, "utf8"));
    const changed = updatePolicyDocument(
      document,
      {
        version: normalizedVersion,
        channel,
        track,
        releaseTag: resolvedReleaseTag,
        manifestName,
        manifestSha256,
        severity
      },
      now
    );
    if (changed) {
      pendingWrites.push({
        absolutePath,
        relativePath,
        content: `${JSON.stringify(document, null, 2)}\n`
      });
      changedTracks.push(track);
    }
  }

  if (!dryRun) {
    for (const write of pendingWrites) {
      writeFileSync(write.absolutePath, write.content, "utf8");
    }
  }

  return {
    version: normalizedVersion,
    channel,
    manifestSha256,
    changedTracks,
    dryRun
  };
}

function main() {
  const { values } = parseArgs({
    options: {
      repo: { type: "string" },
      version: { type: "string" },
      channel: { type: "string" },
      scope: { type: "string", default: "net10-only" },
      "release-tag": { type: "string" },
      manifest: { type: "string" },
      severity: { type: "string", default: "optional" },
      now: { type: "string" },
      "dry-run": { type: "boolean", default: false }
    }
  });

  requireOption(values.repo, "repo");
  requireOption(values.version, "version");
  requireOption(values.channel, "channel");
  requireOption(values.manifest, "manifest");
  const now = values.now ? new Date(values.now) : new Date();

  const result = updateReleasePolicy({
    repo: values.repo,
    version: values.version,
    channel: values.channel,
    scope: values.scope,
    releaseTag: values["release-tag"],
    manifest: values.manifest,
    severity: values.severity,
    now,
    dryRun: values["dry-run"]
  });
  console.log(JSON.stringify(result));
}

function requireOption(value, name) {
  if (!value) throw new Error(`Missing required option --${name}.`);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    main();
  } catch (error) {
    console.error(error instanceof Error ? error.message : String(error));
    process.exitCode = 1;
  }
}
