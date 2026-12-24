# Contributing

This is commercial software with public source. It is not open source: see the notice in [README](README.md). Start with README, requirements, architecture, decisions and roadmap. Use feature branches and PRs for implementation changes. Each PR should name its tracked issue, document impacts to schema/contracts and include tests for security, permissions and concurrency where relevant.

Expected validation once scaffolds exist: `flutter analyze`, `flutter test`, `dotnet test`, web lint/tests, provider integration tests, and container image build. Do not claim these commands already work in this bootstrap repository.

`dotnet test` starts a database in Docker each time. To save that wait, start one yourself and set `CUSTODIA_TEST_PROVIDER` and `CUSTODIA_TEST_CONNECTION`. Test runs leave their databases there, so use a throwaway server.

`tests/deployment/run.sh PostgreSQL SMB` and `tests/deployment/run.sh SqlServer S3` test the finished Docker image beside real services in containers, and remove them afterwards. GitHub runs both on every change that affects the image.

Use clean design boundaries: domain/application/infrastructure/API, shared Flutter services with local and remote adapters, customer-operated storage, and server-verified licensing. No vendor asset-data hosting.
