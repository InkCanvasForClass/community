import process from "node:process";

const apiBase = (process.env.DY_DISTRIBUTE_API_BASE || "https://dev-api.dy.ci/api").replace(/\/+$/, "");
const token = (process.env.DY_DISTRIBUTE_TOKEN || "").trim();
const softwareId = (process.env.DY_DISTRIBUTE_SOFTWARE_ID || "7ee6a502").trim();
const sourceRepository = (process.env.SOURCE_REPOSITORY || "").trim();
const version = (process.env.RELEASE_VERSION || "").trim();
const ghToken = (process.env.GH_TOKEN || "").trim();
const dryRun = /^(1|true|yes)$/i.test(process.env.DY_DISTRIBUTE_DRY_RUN || "");

if (!token) {
  console.log("::warning title=Developer platform sync skipped::DY_DISTRIBUTE_TOKEN is not configured.");
  process.exit(0);
}

if (!sourceRepository || !version) {
  throw new Error("SOURCE_REPOSITORY and RELEASE_VERSION are required.");
}

const githubHeaders = {
  Accept: "application/vnd.github+json",
  "User-Agent": "InkCanvasForClass-release-sync",
};
if (ghToken) githubHeaders.Authorization = `Bearer ${ghToken}`;

const platformHeaders = {
  Accept: "application/json",
  "Content-Type": "application/json",
  "User-Agent": "InkCanvasForClass-release-sync",
  Authorization: `Bearer ${token}`,
};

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

function githubGet(url) {
  return requestJson(url, { headers: githubHeaders });
}

function platformRequest(path, options = {}) {
  return requestJson(`${apiBase}${path}`, {
    ...options,
    headers: {
      ...platformHeaders,
      ...(options.headers || {}),
    },
  });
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

const parsed = parseReleaseVersion(version);
const release = await githubGet(
  `https://api.github.com/repos/${sourceRepository}/releases/tags/${encodeURIComponent(version)}`,
);
if (!release || release.draft) throw new Error(`GitHub release ${version} is missing or still a draft.`);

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
