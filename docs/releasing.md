# Releasing
The rules for a release. **No release has been made yet.** Publishing the server image is automated. Signed apps are not ([#37](https://github.com/repasscloud/custodia/issues/37)).

## Version numbers
- One version for everything: server, web app, desktop and mobile. It is `MAJOR.MINOR.PATCH`, such as `1.4.2`.
- **Patch** fixes problems. **Minor** adds features. **Major** may need action from the customer, and is what a licence's `majorVersion` covers.
- It is written in `Directory.Build.props` and `app/pubspec.yaml`. A test fails if they differ.
- The number after `+` in `pubspec.yaml` is the store build number. It goes up for every build sent to a store, and is never used again.
- The API contract date and the minimum client build are separate, and change only when the [contract](api-contract.md) does.

## Tags
- A release is an annotated, signed tag on `main`: `git tag -s v1.4.2`. Test releases add a suffix, such as `v1.4.2-rc.1`.
- **A tag is never moved or used again.** A mistake gets a new patch version.
- The container image has the same version without the `v`. Customers choose an exact version. There is no `latest`, because customers decide when to upgrade.
- Demo images accept a sample licence and are never published. The release stops if the image trusts the demo key or a known test key, or lacks the production key.

## What 1.0.0 includes
The server image, which contains the web app. The desktop and mobile apps follow in a later release, once they can be signed. Until then, do not give customers unsigned builds.

## Before tagging
1. Set the version in `Directory.Build.props`, `app/pubspec.yaml` and `deploy/examples/.env.example`. Move the **Unreleased** lines in the [changelog](../CHANGELOG.md) under `## 1.4.2 - YYYY-MM-DD`. Put anything a customer must do first. `deploy/check-release.sh v1.4.2` checks all of this.
2. Every check passes on `main`: server and deployment tests on all four databases, the install guide, app and web tests, and the image scan.
3. Upgrade a copy of the previous release's data on each database, then [restore a backup](backup.md) of it.
4. Update [what is tested and what is not](status.md).

5. For the first release, compare the key in `TrustedKeys` with **Admin > Signing keys** on the production licence server.

## Publishing the server
1. Tag the commit on `main` and push the tag: `git tag -s v1.4.2 -m "Custodia 1.4.2" && git push origin v1.4.2`.
2. The [release workflow](../.github/workflows/release.yml) checks the version and that the server and deployment tests passed on that commit. It then publishes `ghcr.io/repasscloud/custodia:1.4.2` for x64 and Arm, and a GitHub release with the changelog and the image's digest. It never replaces a version.
3. **First release only:** GitHub may make a new package private. Open the package's settings, change its visibility to public, then check that `docker pull` works while signed out.
4. Install it with the [guide](deployment.md), using the published image.

Try the whole process first with a test release, such as `v1.4.2-rc.1`. It does not need a date in the changelog.

## Signing
Unsigned builds are not given to customers. Keys stay in the owner's accounts or GitHub's encrypted secrets, never in this repository.

| Platform | Signed with | Sent through |
| --- | --- | --- |
| macOS | Developer ID Application certificate, then notarised by Apple | Download |
| iPhone and iPad | Apple Distribution certificate | App Store |
| Android | Upload key, with Play App Signing | Google Play |
| Windows | Authenticode certificate. Not bought yet | Download |
| Container image | The digest is published with the release | `ghcr.io/repasscloud/custodia` |
