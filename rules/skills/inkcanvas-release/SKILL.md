---
name: inkcanvas-release
description: Publish, stage, withdraw, or verify InkCanvasForClass releases and update-policy routes. Use when asked to release or tag a build, publish a net6 or net10 stable/beta/preview version, change policy severity, repair release assets, or diagnose channel routing.
---

# InkCanvas Release

Read `docs/release-runbook.md`, the active branch's
`.github/workflows/prerelease.yml`, and `docs/release-process.md` before
acting. Use the runbook as the human-facing procedure and verify its claims
against the current workflow on the selected branch.

## Supported Routes

| Target | Source branch | Trigger | Policy |
| --- | --- | --- | --- |
| Net10 preview | `net10` | tag `x.y.z.w-previewN` | `preview/net10.json` |
| Net10 beta | `net10` | tag `x.y.z.w-betaN` | `beta/net10.json` |
| Net10 stable only | `net10` | `workflow_dispatch`, `net10-only` | `stable/net10.json` |
| Net6 stable only | `net6` | `workflow_dispatch`, `net6-only` | `stable/net6.json` |
| Joint stable | `net6` then `net10` | Net6 `both` draft, then Net10 stable tag | both `stable/*.json` |
| Net6 preview/beta | unsupported | stop and report the missing support | none |

## Hard Gates

- Publish through the workflow only. Never hand-create a GitHub Release or
  upload release assets.
- The workflow targets `InkCanvasForClass/community-release`. Keep
  `community-update` deleted and do not publish policy releases to the source
  repository `InkCanvasForClass/community`.
- Match the source branch to the runtime. A tag runs the workflow committed at
  the tagged commit.
- Stable tags use four numeric parts. Preview and beta require `-previewN` or
  `-betaN`, with `N >= 1`. Preview and beta share the next sequence number for
  one base version.
- Treat published tags and assets as immutable. If a release is wrong, publish
  the next sequence or version. Never reuse, move, or force-push a release tag.
- A published release must have the same tag in the source
  `InkCanvasForClass/community` repository. The source tag must point to the
  exact commit built by the successful workflow run. A manual
  `workflow_dispatch` release is incomplete until that source tag exists.
- Publish exactly one canonical Release per version. Compatibility archive
  names belong in that same Release. Never create a second Release titled
  `legacy alias`. The existing `-net10` / `-net6` alias Releases are historical
  migration artifacts referenced by old policy; do not delete them or copy the
  pattern for new releases.
- Leave the net6 `release_tag` override empty unless the user explicitly needs a
  complete compatibility release. A policy target must contain both canonical
  `*-net6.zip` assets and legacy `*-x64.zip`-style assets.
- Use `optional` for normal releases. Use `required` only for an intentional
  forced update. Use `critical` only when the old version must be blocked until
  the update is installed or the user exits. A `deadline` escalates the route to
  critical automatically when it expires.
- CNB lag is expected. Never block or fail a release because CNB has not synced.
  The `downloads` mirror and INKEYS are also not policy-release gates.
- Stop instead of improvising when asked for Net6 preview or beta. The net6
  workflow, policy branch, and client channel mapping do not support it.

## Execution

Before dispatching anything, verify the worktree is clean and the target commit
is on the correct branch:

```powershell
git status --short --branch
git log -1 --oneline
```

### Net10 preview or beta

Create the next valid tag on the reviewed `net10` commit and push only that
tag:

```powershell
git tag <x.y.z.w-previewN>
git push origin refs/tags/<x.y.z.w-previewN>
```

Use `-betaN` for beta. If both channels already exist for the same base, the
next number is shared.

### Net10 stable only

Use `workflow_dispatch` on branch `net10`:

- `release_channel=stable`
- `release_scope=net10-only`
- `draft=false`
- exact four-part `release_version`

Do not push a bare stable tag for this route: a tag-triggered stable release
defaults to `scope=both` and waits for Net6 assets.

### Net6 stable only

Use `workflow_dispatch` on branch `net6`:

- `release_scope=net6-only`
- `draft=false`
- exact four-part `release_version`
- empty `release_tag` and `mirror_version`

The resulting release must include both `*-net6.zip` canonical assets and the
legacy architecture aliases used by existing Net6 updaters.

### Joint stable

1. Dispatch the net6 workflow first with `release_scope=both`,
   `release_version=<version>`, and `draft=true`. Confirm the net6 assets were
   staged and the release remains draft.
2. Create and push the bare stable tag on the reviewed `net10` commit.
3. Confirm the Net10 run appends its assets, publishes the release, and updates
   both stable policy files.

### Draft review

Use `workflow_dispatch` with `draft=true` when pre-publication review is needed.
After approval, rerun with the same version and `draft=false`. For joint stable,
the Net6 draft is required before the Net10 stable tag is pushed.

## Completion Checks

Do not report success until all applicable checks pass:

1. The release workflow and policy job are successful.
2. The Release has `draft=false`, the expected `prerelease` flag, and all
   required assets.
3. The matching tag exists in `InkCanvasForClass/community` and points to the
   workflow run's `head_sha`.
4. The matching `update-policy` file has the expected `latest`, incremented
   `revision`, package release tag, and manifest SHA-256.
5. No second `legacy alias` Release was created for the version.
6. Net6 retains both canonical `*-net6` and legacy architecture ZIPs. Net10
   resolves x64, x86, and arm64 through the manifest.
7. At least one available GitHub-backed download URL returns HTTP `206` for a
   Range request. Check CNB only when the user asks to wait for sync.
8. If updater or policy code changed, run
   `node build/update-release-policy.test.mjs`, the relevant C# update tests,
   and the production-code update simulator before publishing.

Report the version, tag, source branch, release URL, verified asset set, policy
file/revision, and whether CNB is still awaiting sync.

