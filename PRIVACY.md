# Privacy Policy

This privacy policy explains how InkCanvasForClass Community Edition ("the Software", "we", or "us") handles information when you use the Software. The same practices are described in the in-app Chinese version at [Ink Canvas/privacy.txt](Ink%20Canvas/privacy.txt).

Last updated: December 26, 2026

## 1. Local data

The Software is a local Windows desktop application. It does not require an account.

The following information is stored locally on your device and is not uploaded unless explicitly described below:

- Settings, preferences, plugin configuration, and saved ink/whiteboard files.
- Application logs and crash logs under the application's data/log directories.
- `device_id.dat`: a generated 25-character device identifier and the local hardware fingerprint string used to detect hardware changes. The raw hardware fingerprint is used only on the local device to generate and validate the identifier and is not uploaded.
- `usage_stats.enc`: usage statistics (launch count, usage duration, update priority, update channel, and related timestamps). This local file is obfuscated with a key derived from the device identifier and includes a checksum; this is local obfuscation and is not a substitute for operating-system disk encryption.

The device identifier may be used locally for update prioritization and is included in telemetry or smart-update requests only as described below.

## 2. Optional telemetry

Telemetry is **off by default** (`TelemetryUploadLevel.None`) and is sent only when both of the following are true:

1. You have read and accepted the privacy notice (`HasAcceptedTelemetryPrivacy`).
2. You select Basic or Extended telemetry in **Settings > Privacy & Telemetry**.

When enabled, telemetry is sent over HTTPS to:

`https://dev-api.dy.ci/api/telemetry/client/upload/`

### Basic telemetry

- Device ID, application version, telemetry level, update channel.
- Normalized Windows version (for example, Windows 11), 64-bit OS/process flags, logical processor count, CLR version.
- Machine name, current process uptime, and process working-set memory.
- Usage statistics: launch count, total usage time, average session duration, weekly launch/usage statistics, last launch/update-check timestamps, usage frequency, and update priority.
- The latest crash log file, if one exists.

### Extended telemetry

- Everything included in Basic telemetry.
- A filtered excerpt (up to the last 200 matching lines) of the latest runtime log, containing errors, warnings, exceptions, failures, or crash-related messages.

Crash and runtime logs can contain file paths, window titles, usernames, or other data that appears in diagnostic messages. Review this before enabling telemetry.

You can disable telemetry or revoke consent at any time in **Settings > Privacy & Telemetry**. Disabling telemetry stops subsequent uploads. Preview/Test update channels require telemetry; switching telemetry off moves the update channel back to Release.

## 3. Network features and service providers

The Software contacts the following services for the stated purposes:

- **Update checks and downloads:** GitHub (`github.com`, `api.github.com`, `raw.githubusercontent.com`), CNB (`cnb.cool`), gh-proxy mirrors (`gh-proxy.org` and subdomains), Smart Education Alliance (`get.smart-teach.cn`), and inkeys (`iccce.inkeys.top`). These requests check version information and download installer/update files.
- **Smart update check:** When the GitHub release check is unavailable or smart update is selected, the Software may contact `https://dev-api.dy.ci/api/distribute/check/ICC-CE/` with the device ID, application version, operating system, architecture, update channel, and .NET branch to return update metadata.
- **Announcements and notifications:** If announcements are enabled, the Software fetches announcement data from `dev-api.dy.ci`.
- **Plugin marketplace:** If opened or refreshed, the Software fetches the public plugin index from GitHub.
- **Feedback and user-initiated uploads:** If you submit feedback or use features that upload screenshots, ink files, logs, or settings, the selected content is sent to the service or provider you choose (for example GitHub, a configured web upload endpoint, or a configured WebDAV server). Device ID is included only when you choose to include it in a feedback report.

The Software does not upload ink content, documents, screenshots, or input data automatically to project servers, except the diagnostic logs described under optional telemetry when enabled.

## 4. Disclosure and third parties

We do not sell, rent, or trade personal information. Information is disclosed only:

- With your consent or at your direction.
- To the service providers listed above solely to operate the requested feature.
- When required by applicable law, regulation, legal process, or government request.
- To protect the rights, safety, or security of users or the public, or in connection with a merger or transfer of the project.

Third-party services operate under their own privacy policies.

## 5. Your rights and choices

You may:

- Review and change telemetry settings in the Software.
- Withdraw telemetry consent at any time.
- Inspect or delete local application data by removing the application's data directory or uninstalling the Software.
- Request access, correction, or deletion of uploaded telemetry associated with your device ID by opening an issue at <https://github.com/InkCanvasForClass/community/issues>.

We aim to respond to privacy requests within 15 business days.

## 6. Security

We use HTTPS for network transmission, restrict access to telemetry data, and limit project access to trusted maintainers. Local application data is stored on your device under your operating system account's protections. No method of transmission or storage is completely secure.

## 7. Changes and contact

We may update this policy as the Software changes. Material changes will be reflected in this file and in the in-app privacy notice, with the updated date shown above.

Contact: <https://github.com/InkCanvasForClass/community/issues>

