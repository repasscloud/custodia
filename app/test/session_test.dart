import 'package:custodia/data/api.dart';
import 'package:custodia/data/session.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;

import 'fakes.dart';

void main() {
  test('only encrypted addresses are accepted, except on this computer', () {
    expect('${parseServer('assets.example.com')}', 'https://assets.example.com');
    expect('${parseServer(' https://example.com/custodia/ ')}', 'https://example.com/custodia');
    expect('${parseServer('http://localhost:8080')}', 'http://localhost:8080');
    for (final bad in ['', 'http://assets.example.com', 'ftp://example.com', 'https://', 'https://user:pass@example.com']) {
      expect(() => parseServer(bad), throwsA(isA<ApiError>()), reason: bad);
    }
  });

  test('connecting, signing in and signing out keep only what is needed', () async {
    final server = FakeServer(), vault = MemoryVault(), session = Session(vault, newClient: server.client, beat: const Duration(days: 1));
    await session.start();
    expect(session.stage, Stage.connect);
    await session.connect('assets.example.com');
    expect(session.stage, Stage.signIn);
    await session.signIn('sam', 'a long password');
    expect(session.stage, Stage.ready);
    expect(vault.values, signedIn);
    final last = server.requests.last;
    expect(last.headers['Authorization'], 'Bearer secret-token');
    expect(last.headers['X-API-Version'], '2026-12');
    await session.signOut();
    expect(session.stage, Stage.signIn);
    expect(vault.values.containsKey('token'), false);
    session.dispose();
  });

  test('a web page or an incompatible server is refused before a password is typed', () async {
    final server = FakeServer()..replies['GET /api/system/capabilities'] = (_) => http.Response('<html>', 200);
    final session = sessionFor(server);
    await expectLater(session.connect('example.com'), throwsA(isA<ApiError>().having((e) => e.code, 'code', 'address')));
    server.replies['GET /api/system/capabilities'] = (_) => {
      'supportedApiVersions': ['2030-01'],
      'minimumClientBuild': 1,
    };
    await expectLater(session.connect('example.com'), throwsA(isA<ApiError>().having((e) => e.code, 'code', 'version')));
    server.replies['GET /api/system/capabilities'] = (_) => {
      'supportedApiVersions': ['2026-12'],
      'minimumClientBuild': clientBuild + 1,
    };
    await expectLater(session.connect('example.com'), throwsA(isA<ApiError>().having((e) => e.code, 'code', 'version')));
  });

  test('an ended session returns to sign-in, but being offline keeps the saved sign-in', () async {
    final server = FakeServer()..replies['GET /api/auth/me'] = (_) => throw http.ClientException('offline');
    final vault = MemoryVault(signedIn), session = Session(vault, newClient: server.client);
    await session.start();
    expect(session.notice, contains('Cannot reach the server'));
    expect(vault.values['token'], 'secret-token');
    server.replies['GET /api/auth/me'] = (_) => FakeServer.refuse(401, 'unauthorized', 'Sign in to continue.');
    final second = Session(vault, newClient: server.client);
    await second.start();
    expect(second.stage, Stage.signIn);
    expect(vault.values.containsKey('token'), false);
  });

  test('a full server shows the reason, keeps the user signed in, and clears once a seat is free', () async {
    final server = FakeServer(), session = sessionFor(server, signedIn);
    await session.start();
    server.replies['GET /api/people'] = (_) => FakeServer.refuse(409, 'seats_full', 'All 3 seats are in use.');
    await expectLater(session.api.get('/api/people'), throwsA(isA<ApiError>()));
    expect((session.stage, session.seatProblem), (Stage.ready, 'All 3 seats are in use.'));
    await session.api.get('/api/roles');
    expect(session.seatProblem, isNull);
    session.dispose();
  });

  testWidgets('the heartbeat reports activity only when the person did something', (tester) async {
    final server = FakeServer(), session = sessionFor(server, signedIn, const Duration(seconds: 60));
    await session.start();
    List<String> beats() => [
      for (final r in server.requests)
        if (r.url.path.endsWith('heartbeat')) r.body,
    ];
    session.touched();
    await tester.pump(const Duration(seconds: 61));
    await tester.pump(const Duration(seconds: 60));
    expect(beats(), ['{"active":true}', '{"active":false}']);
    session.dispose();
  });

  test('custom fields come from the category and the ones above it', () async {
    final session = sessionFor(FakeServer(), signedIn);
    await session.start();
    expect([for (final f in session.lookups.fieldsFor('c1')) f.name], ['RAM']);
    expect([for (final f in session.lookups.fieldsFor('c2')) f.name], ['Registration']);
    expect(session.lookups.fieldsFor(null), isEmpty);
    session.dispose();
  });
}
