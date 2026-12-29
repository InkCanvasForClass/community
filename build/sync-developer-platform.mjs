import process from "node:process";
import { createCipheriv, createDecipheriv, randomBytes } from "node:crypto";

const apiBase = (process.env.DY_DISTRIBUTE_API_BASE || "https://dev-api.dy.ci/api").replace(/\/+$/, "");
let accessToken = (process.env.DY_DISTRIBUTE_TOKEN || "").trim();
const refreshTokenSeed = (process.env.DY_DISTRIBUTE_REFRESH_TOKEN || "").trim();
const stateKeyText = (process.env.DY_DISTRIBUTE_STATE_KEY || "").trim();
const stateToken = (process.env.STATE_GITHUB_TOKEN || "").trim();
const stateRepo = (process.env.DY_DISTRIBUTE_STATE_REPO || "InkCanvasForClass/community-release").trim();
const stateBranch = (process.env.DY_DISTRIBUTE_STATE_BRANCH || "update-policy").trim();
const statePath = (process.env.DY_DISTRIBUTE_STATE_PATH || "automation/dyci-refresh-token.json").trim();
const refreshOnly = /^(1|true|yes)$/i.test(process.env.DY_DISTRIBUTE_REFRESH_ONLY || "");
const softwareId = (process.env.DY_DISTRIBUTE_SOFTWARE_ID || "7ee6a502").trim();
const sourceRepository = (process.env.SOURCE_REPOSITORY || "").trim();
const version = (process.env.RELEASE_VERSION || "").trim();
const releaseTag = (process.env.RELEASE_TAG || "").trim() || version;
const ghToken = (process.env.GH_TOKEN || "").trim();
const dryRun = /^(1|true|yes)$/i.test(process.env.DY_DISTRIBUTE_DRY_RUN || "");
const stateAad = Buffer.from("dyci-refresh-token-v1", "utf8");

async function requestJson(url, options = {}) {
  const response = await fetch(url, {
    ...options,
    signal: AbortSignal.timeout(30000),
  });
  if (!response.ok) {
    const body = await response.text().catch(() => "");
    throw new Error(`${options.method || "GET"} ${url} failed: HTTP ${response.status} ${body.slice(0, 300)}`);
  }
  if (response.status === 204) return null;
  const text = await response.text();
  return text ? JSON.parse(text) : null;
}

function githubHeaders(token) {
  return {
    Accept: "application/vnd.github+json",
    "User-Agent": "InkCanvasForClass-release-sync",
    Authorization: `Bearer ${token}`,
  };
}

function platformRequest(path, options = {}) {
  return requestJson(`${apiBase}${path}`, {
    ...options,
    headers: {
      Accept: "application/json",
      "Content-Type": "application/json",
      "User-Agent": "InkCanvasForClass-release-sync",
      Authorization: `Bearer ${accessToken}`,
      ...(options.headers || {}),
    },
  });
}

function encryptRefreshToken(refreshToken, key) {
  const iv = randomBytes(12);
  const cipher = createCipheriv("aes-256-gcm", key, iv);
  cipher.setAAD(stateAad);
  const encrypted = Buffer.concat([cipher.update(refreshToken, "utf8"), cipher.final()]);
  const tag = cipher.getAuthTag();
  return JSON.stringify({
    version: 1,
    algorithm: "aes-256-gcm",
    iv: iv.toString("base64"),
    tag: tag.toString("base64"),
    data: encrypted.toString("base64"),
  });
}

function decryptRefreshToken(payload, key) {
  const document = JSON.parse(payload);
  if (document.version !== 1 || document.algorithm !== "aes-256-gcm") {
    throw new Error("Unsupported developer platform token state format.");
  }
  const decipher = createDecipheriv(
    "aes-256-gcm",
    key,
    Buffer.from(document.iv, "base64"),
  );
  decipher.setAAD(stateAad);
  decipher.setAuthTag(Buffer.from(document.tag, "base64"));
  return Buffer.concat([
    decipher.update(Buffer.from(document.data, "base64")),
    decipher.final(),
  ]).toString("utf8");
}

async function readRemoteStateFile() {
  if (!stateToken) return null;
  const url = `https://api.github.com/repos/${stateRepo}/contents/${statePath}?ref=${encodeURIComponent(stateBranch)}`;
  const response = await fetch(url, {
    headers: githubHeaders(stateToken),
    signal: AbortSignal.timeout(30000),
  });
  if (response.status === 404) return null;
  if (!response.ok) {
    const body = await response.text().catch(() => "");
    throw new Error(`GET ${url} failed: HTTP ${response.status} ${body.slice(0, 300)}`);
  }
  const document = await response.json();
  return {
    sha: document.sha,
    content: Buffer.from(document.content || "", "base64").toString("utf8"),
  };
}

async function writeRemoteStateFile(content, sha) {
  if (!stateToken) return;
  const url = `https://api.github.com/repos/${stateRepo}/contents/${statePath}`;
  let currentSha = sha;
  for (let attempt = 0; attempt < 3; attempt++) {
    const body = {
      message: "chore(automation): rotate developer platform token",
      content: Buffer.from(content, "utf8").toString("base64"),
      branch: stateBranch,
    };
    if (currentSha) body.sha = currentSha;
    const response = await fetch(url, {
      method: "PUT",
      headers: {
        ...githubHeaders(stateToken),
        "Content-Type": "application/json",
      },
      body: JSON.stringify(body),
      signal: AbortSignal.timeout(30000),
    });
    if (response.ok) return;
    if (response.status === 409 && attempt < 2) {
      const current = await readRemoteStateFile();
      currentSha = current?.sha;
      continue;
    }
    const text = await response.text().catch(() => "");
    throw new Error(`PUT ${url} failed: HTTP ${response.status} ${text.slice(0, 300)}`);
  }
}

async function ensureAccessToken() {
  if (accessToken) return true;
  if (!refreshTokenSeed && !(stateKeyText && stateToken)) return false;

  let key = null;
  let refreshToken = null;
  let stateSha = null;
  if (stateKeyText) {
    key = Buffer.from(stateKeyText, "base64");
    if (key.length !== 32) {
      throw new Error("DY_DISTRIBUTE_STATE_KEY must be a base64-encoded 32-byte key.");
    }
  }

  if (key && stateToken) {
    const remoteState = await readRemoteStateFile();
    if (remoteState) {
      stateSha = remoteState.sha;
      try {
        refreshToken = decryptRefreshToken(remoteState.content, key);
      } catch (error) {
        console.log(`::warning title=Developer platform token state unreadable::${error.message}`);
      }
    }
  }

  if (!refreshToken) refreshToken = refreshTokenSeed;
  if (!refreshToken) {
    console.log("::warning title=Developer platform sync skipped::No refresh token state or seed is available.");
    return false;
  }

  const refreshed = await requestJson(`${apiBase}/accounts/token/refresh/`, {
    method: "POST",
    headers: { "Content-Type": "application/json", "User-Agent": "InkCanvasForClass-release-sync" },
    body: JSON.stringify({ refresh: refreshToken }),
  });
  accessToken = (refreshed?.access || "").trim();
  if (!accessToken) throw new Error("Developer platform refresh response missing access token.");

  if (key && stateToken && refreshed?.refresh) {
    const encrypted = encryptRefreshToken(refreshed.refresh, key);
    await writeRemoteStateFile(encrypted, stateSha);
  } else if (refreshed?.refresh) {
    console.log(
      "::warning title=Developer platform token rotation not persisted::Configure DY_DISTRIBUTE_STATE_KEY and STATE_GITHUB_TOKEN.",
    );
  }
  return true;
}

function normalizeVersion(value) {
  return String(value || "").trim().replace(/^[vV]+/, "");
}

function parseReleaseVersion(value) {
  const match = normalizeVersion(value).match(
    /^(\d+)\.(\d+)\.(\d+)\.(\d+)(?:-(beta|preview)([1-9]\d*))?$/i,
  );
  if (!match) throw new Error(`Unsupported release version: ${value}`);
  return {
    base: [Number(match[1]), Number(match[2]), Number(match[3]), Number(match[4])],
    channel: (match[5] || "").toLowerCase(),
    sequence: match[6] ? Number(match[6]) : 0,
  };
}

function getVersionCode(parsed) {
  const [major, minor, patch, build] = parsed.base;
  const baseCode = major * 100000 + minor * 10000 + patch * 1000 + build;
  return parsed.sequence > 0 ? baseCode * 10 + parsed.sequence : baseCode;
}

function compareVersionTuple(left, right) {
  for (let index = 0; index < left.length; index++) {
    if (left[index] !== right[index]) return left[index] - right[index];
  }
  return 0;
}

function selectArchiveAsset(release) {
  const expected = [
    `InkCanvasForClass.CE.${version}-x64-net10.zip`,
    `InkCanvasForClass.CE.${version}-x64.zip`,
  ];
  for (const name of expected) {
    const match = release.assets.find((asset) => asset.name === name);
    if (match) return match;
  }
  const fallback = release.assets.find(
    (asset) =>
      /^InkCanvasForClass\.CE\..+-x64(?:-net10)?\.zip$/i.test(asset.name) &&
      !/selfcontained/i.test(asset.name),
  );
  if (!fallback) throw new Error(`No x64 framework-dependent archive found for ${version}`);
  return fallback;
}

async function platformGetChannels() {
  return (await platformRequest(`/distribute/softwares/${encodeURIComponent(softwareId)}/channels/`)) || [];
}

async function platformGetVersions() {
  return (await platformRequest(`/distribute/softwares/${encodeURIComponent(softwareId)}/versions/`)) || [];
}

function resolveChannelTypes(currentVersion) {
  const configured = (process.env.DY_DISTRIBUTE_CHANNEL_MODE || "auto").trim().toLowerCase();
  if (configured === "community") return ["community"];
  if (configured === "legacy") return ["stable", "beta", "preview"];
  if (configured !== "auto") {
    throw new Error(`Invalid DY_DISTRIBUTE_CHANNEL_MODE: ${configured}`);
  }
  return currentVersion.channel || compareVersionTuple(currentVersion.base, [1, 8, 1, 10]) >= 0
    ? ["community"]
    : ["stable", "beta", "preview"];
}

const hasAccessToken = await ensureAccessToken();
if (!hasAccessToken) {
  console.log("::warning title=Developer platform sync skipped::DY_DISTRIBUTE_TOKEN is not configured.");
  process.exit(0);
}
if (refreshOnly) {
  console.log("Developer platform token refreshed and rotation state persisted.");
  process.exit(0);
}
if (!sourceRepository || !version || !releaseTag) {
  throw new Error("SOURCE_REPOSITORY, RELEASE_VERSION, and RELEASE_TAG are required.");
}

const githubApiHeaders = githubHeaders(ghToken || stateToken);
const release = await requestJson(
  `https://api.github.com/repos/${sourceRepository}/releases/tags/${encodeURIComponent(releaseTag)}`,
  { headers: githubApiHeaders },
);
if (!release || release.draft) {
  throw new Error(`GitHub release tag ${releaseTag} (version ${version}) is missing or still a draft.`);
}

const parsed = parseReleaseVersion(version);
const archive = selectArchiveAsset(release);
const channels = await platformGetChannels();
const targetTypes = resolveChannelTypes(parsed);
const targetChannels = channels.filter((channel) => targetTypes.includes(channel.channel_type));

for (const type of targetTypes) {
  if (!targetChannels.some((channel) => channel.channel_type === type)) {
    throw new Error(`Developer platform channel '${type}' is missing for ${softwareId}`);
  }
}

let versions = await platformGetVersions();
for (const channel of targetChannels) {
  let existing = versions.find(
    (item) => item.version === version && item.channel === channel.id,
  );
  if (!existing) {
    const payload = {
      version,
      version_code: getVersionCode(parsed),
      version_type: "patch",
      channels: [channel.id],
      title: release.name || `ICC CE ${version}`,
      release_notes: release.body || "",
      direct_download_url: archive.browser_download_url,
      file_size: archive.size,
      file_hash: "",
      target_os: "win11,win10,win7",
      target_arch: "x86,x64",
      storage: null,
      file_path: "",
      assets: [],
      software: softwareId,
    };
    if (dryRun) {
      console.log(`[dry-run] create ${version} -> ${channel.name} (${channel.id})`);
      continue;
    }
    await platformRequest("/distribute/versions/", {
      method: "POST",
      body: JSON.stringify(payload),
    });
    versions = await platformGetVersions();
    existing = versions.find(
      (item) => item.version === version && item.channel === channel.id,
    );
    if (!existing) throw new Error(`Created version ${version} but could not find it back in ${channel.name}`);
    console.log(`created ${version} in ${channel.name}: ${existing.id}`);
  } else {
    console.log(`exists ${version} in ${channel.name}: ${existing.id} status=${existing.status}`);
  }

  if (existing.status !== "released") {
    if (dryRun) {
      console.log(`[dry-run] publish ${version} in ${channel.name}: ${existing.id}`);
    } else {
      await platformRequest(`/distribute/versions/${encodeURIComponent(existing.id)}/publish/`, {
        method: "POST",
      });
      console.log(`published ${version} in ${channel.name}: ${existing.id}`);
    }
  }
}
