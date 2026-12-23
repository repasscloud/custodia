# Custodia app

One Flutter codebase for Windows, macOS, Android and iOS. It works in one of two ways:

- **With a server:** a client of the customer's own Custodia API. It stores only the server address, the sign-in token and saved views, in the operating system's protected storage.
- **Standalone (Windows and macOS):** one person's register in a single SQLite file on their computer. Nothing is sent anywhere. See [standalone mode](../docs/standalone.md).

- `lib/data`: API client, session and seats, JSON models. `LocalServer` answers the same requests from SQLite, so screens do not know which one they use.
- `lib/ui`: screens. Wide windows get a sidebar and data grid; phones get a bottom bar and lists.

```sh
flutter run -d macos          # or windows, or a phone
flutter analyze && flutter test
```

`integration_test/demo_test.dart` drives the real app against the [demo server](../deploy/demo/compose.yaml):

```sh
flutter test integration_test -d macos --dart-define=CUSTODIA_PASSWORD=<demo password>
```

`integration_test/standalone_test.dart` does the same for standalone mode.

Server addresses must use HTTPS, except for a server on the same computer.
