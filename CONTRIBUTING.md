# Contributing

Private commercial repository. Start with README, requirements, architecture, decisions and roadmap. Use feature branches and PRs for implementation changes. Each PR should name its tracked issue, document impacts to schema/contracts and include tests for security, permissions and concurrency where relevant.

## Checks
GitHub runs only the web checks, to save Actions minutes. The other jobs are commented out in `.github/workflows`. Run these on your own computer before merging, and list the results in the PR:

```sh
dotnet build -c Release
CUSTODIA_TEST_PROVIDER=PostgreSQL dotnet test -c Release --no-build
CUSTODIA_TEST_PROVIDER=SqlServer dotnet test -c Release --no-build
dotnet list package --vulnerable --include-transitive
docker build -f deploy/Dockerfile -t custodia:ci .
(cd app && flutter pub get --enforce-lockfile && dart format --output none --set-exit-if-changed lib test integration_test && flutter analyze && flutter test)
```

App changes also need a Windows check now and then, on a Windows computer, in `app`: `flutter test test/local_test.dart`, then `flutter build windows --release`. Windows locks open files, which backup and restore must cope with.

`dotnet test` starts a database in Docker each time. To save that wait, start one yourself and set `CUSTODIA_TEST_PROVIDER` and `CUSTODIA_TEST_CONNECTION`. Test runs leave their databases there, so use a throwaway server.

Use clean design boundaries: domain/application/infrastructure/API, shared Flutter services with local and remote adapters, customer-operated storage, and server-verified licensing. No vendor asset-data hosting.
