# Update Control And Migration Plan

Date: 2026-12-28

This document records the update behavior of every published `1.8.0.x` and
`1.8.1.x` build, defines the compatibility boundary between the main
`InkCanvasForClass/community` repository and the dedicated
`InkCanvasForClass/community-release` update repository, and lists the
implementation plan for controlled mandatory and multi-step updates.

## 1. Hard Constraints Discovered From Published Builds

The behavior below was read directly from the `AutoUpdateHelper.cs` and
`Settings.cs` committed at each Git tag. It is not inferred from release notes.

### 1.1 `1.8.0.0` through `1.8.0.16`

- `IsSmartUpdate` defaults to `true`.
- Smart update is attempted first when enabled.
- The smart update request does not send `dotnet`.
- The smart update response has no runtime or intermediate-version check.
- If smart update is disabled or fails:
  - Stable reads `community/releases/latest`.
  - Preview reads `community-beta/releases/latest`.
  - Beta reads the first item returned by `community-beta/releases`.
- None of these builds understands `dotnet`, runtime markers, channel markers,
  or intermediate update steps.
- All these builds can accept a newer package from the wrong runtime.
- These builds do understand `AutomaticUpdateVersionControl.txt`, but GitHub
  API detection runs before the text-pointer fallback.

Tag build target reference:

| Tags | Project TFM at tag |
| --- | --- |
| `1.8.0.0`, `.2`, `.4`, `.6`, `.8`, `.9`, `.11`, `.13`, `.15`, `.16` | `net10.0-windows` |
| `1.8.0.1`, `.3`, `.5`, `.7`, `.10`, `.12`, `.14` | `net6.0-windows` |

### 1.8.1.x Matrix

| Tag | Project TFM | Smart update | Runtime guard | Legacy channel marker guard | GitHub fallback |
| --- | --- | --- | --- | --- | --- |
| `1.8.1.0` | net6 | Yes, first | No | No | Stable `community/releases/latest`; Beta/Preview `community-beta` |
| `1.8.1.1` | net10 | Yes, first | No | No | Same as `.0` |
| `1.8.1.2` | net10 | Yes, first | No | No | Same as `.0` |
| `1.8.1.3` | net6 | Yes, first | No | No | Same as `.0` |
| `1.8.1.4` | net10 | Yes, first | No | No | Same as `.0` |
| `1.8.1.5` | net10 | Yes, first when runtime repair is not required | Yes | No | `community` or `community-beta` `/releases?per_page=30` |
| `1.8.1.6` | net6 | No; `CheckSmartUpdate` is unused | Yes | Yes | `community` for stable; `community-update` for beta/preview; `/releases?per_page=30` |
| `1.8.1.7` | net10 | Only explicit stable + net6 pin | Yes | Yes | `community` for stable; `community-update` for beta/preview; `/releases?per_page=30` |

Important consequences:

1. `1.8.1.0` through `.4` trust the smart-update platform result directly.
   Freezing the platform records at the final bridge versions is mandatory.
2. `1.8.1.5` scans the full release list, not only `/releases/latest`.
   Setting `make_latest=false` does not hide a release from `.5`.
   A non-prerelease release with a compatible runtime in `community` can be
   selected directly by `.5`.
3. `1.8.1.6` and `.7` reject a release whose body contains an unrecognized
   `icc-update-channel:` marker. They also reject prerelease releases on the
   stable channel.
4. None of the published builds can enforce a JSON update graph. A new engine
   can only be delivered by a new version; existing installed builds cannot be
   retroactively changed.
5. `1.8.1.6` has no smart-update call site. Editing only that method does not
   affect update checks unless the call site is intentionally wired.

## 2. Compatibility Boundary Between Repositories

Migration bridge releases remain in `InkCanvasForClass/community`. All
post-migration releases move to a newly created
`InkCanvasForClass/community-release` repository. The former
`community-update` repository has been deleted and returns HTTP 404. It must
not be recreated, renamed or reused: old `.6/.7` clients still hard-code that
name, so recreating it would let them bypass the bridge boundary.

### 2.1 Final Bridge Releases

- `1.8.1.8`: net6 bridge built from the `1.8.1.6` baseline plus update-engine
  changes only.
- `1.8.1.9`: net10 bridge built from the `1.8.1.7` baseline plus the same
  update-engine changes.
- These are the last releases in `community` that use legacy channel markers
  and are exposed through legacy text pointers.
- After both releases are live, freeze all legacy pointers and smart-update
  records at `.8/.9`.

The planned route is:

```text
legacy clients -> 1.8.1.8 (net6) / 1.8.1.9 (net10)
1.8.1.8/.9 -> policy-controlled versions -> 1.8.1.99
```

### 2.2 Releases After The Boundary

Starting with the first policy-only release, currently
`1.8.1.10-preview2`:

- Publish assets, the unified package manifest, and the GitHub Release in
  `InkCanvasForClass/community-release`, not `community` or the old
  `community-update`.
- Publish preview and beta builds with `prerelease=true`; stable builds use
  `prerelease=false`.
- Use the normal version tag, for example `1.8.1.10-preview2`. Immutable
  Release names cannot be reused after deletion, so a withdrawn prerelease is
  superseded with the next sequence.
- Do not update legacy `AutomaticUpdateVersionControl.txt` pointers in
  `community` or `community-beta`. Channel branches inside `community-release`
  are only compatibility pointers for policy clients and do not replace
  `update-policy`.
- Do not add these releases to the old smart-update platform.
- Each package entry in `update-policy.json` records its `releaseTag`; new
  builds use that tag in release asset URLs.

Why this works:

- `1.8.0.x` and `1.8.1.0-.5` do not know the
  `InkCanvasForClass/community-release` repository at all.
- No published build of `1.8.1.6/.7` contains the `community-release` name.
  They only read `community`, `community-beta`, and the old
  `community-update`.
- The old `community-update` repository is deleted; no release list or branch
  remains that can expose future policy releases.
- Legacy smart-update platform records must not receive `.10+` releases.
- New policy-capable builds read only the separate `update-policy` branch and
  accept normal version tags in `community-release`.

## 3. Controlled Policy Document

The existing `InkCanvasForClass.CE.<version>.manifest.json` describes immutable
package contents, hashes, and incremental ranges. It must remain immutable.

Update routing belongs in a separate small document stored on a fixed branch
of `community-release`, named `update-policy`:

```text
stable/net6.json
stable/net10.json
beta/net6.json
beta/net10.json
preview/net6.json
preview/net10.json
```

Each document contains:

- `schemaVersion`
- `channel` and `track`
- monotonically increasing `revision`
- `issuedAt` and `expiresAt`
- `latest`
- `rolloutPercent`
- `minimumUpdaterVersion`
- ordered `steps` with one non-overlapping source range per step
- `revokedVersions`
- artifact manifest names and manifest SHA-256 values

Each step contains:

- `id`
- `from.minInclusive` and `from.maxExclusive`
- exactly one `target`
- `severity`: `optional`, `recommended`, `required`, or `critical`
- optional `deadline`, `reason`, and `targetRuntime`

Evaluation rules:

1. Fetch and validate the policy from GitHub and CNB mirrors.
2. Reject mismatched channel/track, expired policy, malformed ranges, duplicate
   IDs, or overlapping matching steps.
3. Never select `latest` directly when the current version matches a step.
4. Install only the matched step's `target`.
5. Re-evaluate after restart before selecting the next hop.
6. A missing policy is a controlled failure, not permission to scan all future
   releases.

Example for the requested `1/2/3 -> 4 -> 5` route:

```json
{
  "schemaVersion": 1,
  "channel": "stable",
  "track": "net10",
  "revision": 2026122801,
  "issuedAt": "2026-12-28T00:00:00Z",
  "expiresAt": "2027-01-28T00:00:00Z",
  "latest": "1.8.1.5",
  "rolloutPercent": 100,
  "minimumUpdaterVersion": "1.8.1.9",
  "steps": [
    {
      "id": "bridge-to-4",
      "from": {
        "minInclusive": "0.0.0.0",
        "maxExclusive": "1.8.1.4"
      },
      "target": "1.8.1.4",
      "severity": "required",
      "reason": "A migration step is required before version 5"
    },
    {
      "id": "from-4-to-5",
      "from": {
        "minInclusive": "1.8.1.4",
        "maxExclusive": "1.8.1.5"
      },
      "target": "1.8.1.5",
      "severity": "optional"
    }
  ],
  "revokedVersions": [],
  "packages": {
    "1.8.1.4": {
      "releaseTag": "1.8.1.4",
      "manifest": "InkCanvasForClass.CE.1.8.1.4.manifest.json",
      "manifestSha256": "..."
    },
    "1.8.1.5": {
      "releaseTag": "1.8.1.5",
      "manifest": "InkCanvasForClass.CE.1.8.1.5.manifest.json",
      "manifestSha256": "..."
    }
  }
}
```

## 4. Severity Semantics

| Severity | Auto-update off | Skip version | Rollout | Runtime behavior |
| --- | --- | --- | --- | --- |
| `optional` | No automatic install | Allowed | Applies | Normal prompt |
| `recommended` | No automatic install | Allowed temporarily | Applies | Prominent prompt |
| `required` | Still required | Not allowed | Bypassed or policy-controlled | Install at a safe idle/exit point |
| `critical` | Still required | Not allowed | Bypassed | Block continued use until installed, while preserving export/manual recovery |

`critical` must not attempt to close the application while the user is actively
writing. It should require a save/restart confirmation first.

## 5. Policy Sources And CNB Fallback

- CNB synchronization delay is normal and must not be treated as an error.
- Fetch GitHub and CNB policy copies independently.
- Accept only a fully validated document.
- Keep the highest valid revision seen; a lagging mirror must never replace a
  newer cached policy.
- If only a lagging CNB policy is reachable, do not claim the software is fully
  up to date; report that the mirror is synchronized to an earlier revision.
- Download candidates: local verified cache, CNB, GitHub, existing gh-proxy
  mirrors.
- Verify package and manifest SHA-256 regardless of download source.
- Update CNB policy pointers only after release assets and manifests are
  confirmed present with matching hashes.
- Do not enable incremental Range updates for a source until HTTP 206 and
  range behavior are verified; fall back to a complete archive otherwise.

## 6. Implementation Plan

- [x] P0: Record the legacy update behavior and release gates in this document.
- [x] P1: Add policy models, strict JSON validation, version-range matching,
      severity semantics, rollout selection, and unit tests.
- [x] P2: Fetch the policy from GitHub and CNB, preserve the newest valid cached
      revision, and expose diagnostics for mirror lag and invalid policies.
- [x] P3: Route policy-capable builds through the policy engine only. A policy
      failure must not fall back to discovering arbitrary future releases.
- [ ] P4: Apply severity behavior to automatic checks, update UI, skipped
      versions, pause dates, and safe restart handling.
      In progress: mandatory policy checks now run even when auto-update is
      disabled; required/critical levels override skipped version, pause date,
      and silent-update gating. Critical blocking UI and deadline handling are
      still pending.
- [ ] P5: Add repository release gates:
      `.8/.9` remain in `community`, `.10+` publish only in
      `community-release`, and `community-update` is deleted. Release
      immutability is enabled. Remaining: keep legacy smart-update platform
      records away from post-migration releases.
- [ ] P6: Verify CNB policy/assets and delayed publication. Completed:
      `post_release` verifies the published GitHub manifest, writes its
      SHA-256 into `update-policy`, and adds the single-hop route
      automatically. Remaining: confirm CNB mirror behavior after it catches
      up; GitHub remains the immediate policy source.
- [x] P7: Build and verify the net6 `.8` bridge, the net10 `.9` bridge, and
      `1.8.1.10-preview2` against the live policy files using the compiled
      policy engine.

## 7. Verification Matrix

Automated and release checks must prove:

1. `1.8.0.0-.16` cannot see `community-release` policy releases.
2. `1.8.1.0-.4` cannot see `community-release` policy releases.
3. `1.8.1.5` cannot see `community-release` policy releases.
4. `1.8.1.6/.7` only know `community`, `community-beta`, and the deleted
   `community-update`; none contains future policy releases.
5. `1.8.1.8/.9` select only the exact next policy target.
6. A `1 -> 4 -> 5` chain never installs version 5 directly from version 1.
7. Required and critical policies override auto-update-off, skipped version,
   pause date, and normal rollout as specified.
8. A stale CNB policy never downgrades a newer cached GitHub policy.
9. A malformed, expired, or channel/track-mismatched policy fails closed.
10. CNB-only network conditions can update through CNB assets and manifests
    with verified hashes.
