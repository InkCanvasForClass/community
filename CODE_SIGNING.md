# Code signing policy

Free code signing provided by SignPath.io, certificate by SignPath Foundation.

This policy applies to release binaries published by the InkCanvasForClass Community Edition project from the [InkCanvasForClass/community](https://github.com/InkCanvasForClass/community) repository.

## Project and scope

- **Project:** InkCanvasForClass Community Edition
- **Source repository:** <https://github.com/InkCanvasForClass/community>
- **License:** GNU General Public License v3.0 ([LICENSE](LICENSE))
- **Signed artifacts:** Windows application executables, helper executables, project-owned assemblies, and installers built from this repository by GitHub Actions on GitHub-hosted runners.
- **Third-party components:** Binaries and libraries from other projects remain under their respective licenses and are not submitted for signing with the SignPath Foundation certificate unless permitted by SignPath policy and authorized by their maintainers.

## Roles and responsibilities

- **Authors and committers:** [InkCanvasForClass organization members and repository maintainers](https://github.com/orgs/InkCanvasForClass/people) with write access to the repository.
- **Reviewers:** Project maintainers review proposed changes from non-committers before they are merged into a release branch.
- **Approvers:** [InkCanvasForClass organization owners](https://github.com/orgs/InkCanvasForClass/people?query=role%3Aowner) and maintainers assigned as approvers in the SignPath project. Every signing request requires manual approval by an authorized approver before signing completes.

All project team members with access to the repository or SignPath must enable multi-factor authentication on both their GitHub and SignPath accounts.

## Build and signing controls

- Release builds run on GitHub-hosted runners in GitHub Actions using the repository's committed source code and workflow definitions.
- Signing requests are submitted from CI only after the binaries have been built from the audited workflow.
- Signed application binaries are produced before creating update archives and manifest files; manifests and ZIP archives are generated from the signed files so their hashes match the published binaries.
- Installers are signed after they are built.
- Each release artifact has consistent product name and product version metadata and is tested/verified before publication.
- Published release artifacts must not contain malware, potentially unwanted programs, or code intended to compromise users' security or privacy.

## Privacy and security

- **Privacy policy:** [PRIVACY.md](PRIVACY.md) and the in-app Chinese policy [Ink Canvas/privacy.txt](Ink%20Canvas/privacy.txt).
- **Security and privacy reports:** Open an issue at <https://github.com/InkCanvasForClass/community/issues> or use the contact options listed in the privacy policy.
- **Code signing provider:** Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

