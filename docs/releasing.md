# Releasing
The rules for a release. **No release has been made yet**, and signed builds are not automated ([#37](https://github.com/repasscloud/custodia/issues/37)).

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
- Demo images accept a sample licence and are never published.

## Before tagging
1. Move the **Unreleased** lines in the [changelog](../CHANGELOG.md) under the new version and its date. Put anything a customer must do first.
2. Every check passes on `main`: server and deployment tests on PostgreSQL and SQL Server, the install guide, app and web tests, and the image scan.
3. Upgrade a copy of the previous release's data on both databases, then [restore a backup](backup.md) of it.
4. Update [what is tested and what is not](status.md).

## Signing
Unsigned builds are not given to customers. Keys stay in the owner's accounts or GitHub's encrypted secrets, never in this repository.

| Platform | Signed with | Sent through |
| --- | --- | --- |
| macOS | Developer ID Application certificate, then notarised by Apple | Download |
| iPhone and iPad | Apple Distribution certificate | App Store |
| Android | Upload key, with Play App Signing | Google Play |
| Windows | Authenticode certificate. Not bought yet | Download |
| Container image | The digest is published with the release | Registry. Not chosen yet |
