# Contributing

Private commercial repository. Start with README, requirements, architecture, decisions and roadmap. Use feature branches and PRs for implementation changes. Each PR should name its tracked issue, document impacts to schema/contracts and include tests for security, permissions and concurrency where relevant.

Expected validation once scaffolds exist: `flutter analyze`, `flutter test`, `dotnet test`, web lint/tests, provider integration tests, and container image build. Do not claim these commands already work in this bootstrap repository.

Use clean design boundaries: domain/application/infrastructure/API, shared Flutter services with local and remote adapters, customer-operated storage, and server-verified licensing. No vendor asset-data hosting.
