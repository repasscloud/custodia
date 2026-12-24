import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:crypto/crypto.dart';
import 'package:custodia/data/browser_sign_in.dart';
import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';

class FakeBrowser implements BrowserSignIn {
  Uri? opened;
  Completer<String?> answer = Completer();
  @override
  void cancel() => answer.complete(null);
  @override
  Future<String?> run(Uri Function(String returnTo) start) {
    opened = start('app');
    return (answer = Completer()).future;
  }
}

final code = 'AB' * 32;

void main() {
  test('on a computer, only the right address with a real code finishes the sign-in', () async {
    HttpOverrides.global = null; // widget tests replace the network with one that refuses everything
    final client = HttpClient();
    addTearDown(client.close);
    late int port;
    final statuses = <int>[];
    final browser = ComputerSignIn((address) async {
      port = int.parse(address.path.substring(1));
      unawaited(() async {
        for (final path in ['/favicon.ico', '/sign-in?code=short', '/other?code=$code', '/sign-in?code=$code']) {
          statuses.add((await (await client.getUrl(Uri.parse('http://127.0.0.1:$port$path'))).close()).statusCode);
        }
      }());
      return true;
    });
    expect(await browser.run((returnTo) => Uri.parse('https://example.com/$returnTo')), code);
    expect(statuses.take(3), [404, 404, 404]);
    await expectLater(Socket.connect('127.0.0.1', port), throwsA(isA<SocketException>())); // closed afterwards
  });

  test('cancelling on a computer stops waiting', () async {
    late final ComputerSignIn browser;
    browser = ComputerSignIn((_) async {
      Timer.run(browser.cancel);
      return true;
    });
    expect(await browser.run((_) => Uri.parse('https://example.com')), isNull);
  });

  Future<(FakeServer, FakeBrowser, Session)> open(WidgetTester tester, {bool offered = true}) async {
    final server = FakeServer(), browser = FakeBrowser();
    if (offered) server.replies['GET /api/auth/options'] = (_) => {'singleSignOn': 'Microsoft'};
    final session = Session(
      MemoryVault({'server': 'https://assets.example.com'}),
      newClient: server.client,
      beat: const Duration(days: 1),
      browser: browser,
    );
    await session.start();
    await tester.pumpWidget(CustodiaApp(session: session));
    await tester.pumpAndSettle();
    return (server, browser, session);
  }

  testWidgets('single sign-on keeps its secret, and signs in with the code', (tester) async {
    final (server, browser, session) = await open(tester);
    server.replies['POST /api/auth/sso/finish'] = (_) => {'token': 'from-sso', 'user': server.user};
    await tester.tap(find.text('Sign in with Microsoft'));
    await tester.pump();
    expect(find.text('Finish signing in in your browser.'), findsOneWidget);
    browser.answer.complete(code);
    await tester.pumpAndSettle();
    final sent = jsonDecode(server.requests.lastWhere((r) => r.url.path == '/api/auth/sso/finish').body) as Map;
    expect(sent['code'], code);
    expect(browser.opened!.path, '/sign-in/start');
    expect(browser.opened!.queryParameters, {'return': 'app', 'challenge': '${sha256.convert(utf8.encode(sent['verifier']))}'});
    expect(session.stage, Stage.ready);
    expect(session.api.token, 'from-sso');
    await tester.pumpWidget(const SizedBox());
    session.dispose();
  });

  testWidgets('a refusal is explained, and cancelling leaves the page as it was', (tester) async {
    final (server, browser, session) = await open(tester);
    server.replies['POST /api/auth/sso/finish'] = (_) =>
        FakeServer.refuse(401, 'sign_in_failed', 'You are not in a group that may use Custodia. Ask your administrator.');
    await tester.tap(find.text('Sign in with Microsoft'));
    await tester.pump();
    browser.answer.complete(code);
    await tester.pumpAndSettle();
    expect(find.textContaining('not in a group'), findsOneWidget);
    await tester.tap(find.text('Sign in with Microsoft'));
    await tester.pump();
    await tester.tap(find.text('Cancel'));
    await tester.pumpAndSettle();
    expect(find.text('Sign in with Microsoft'), findsOneWidget);
    await tester.pumpWidget(const SizedBox());
    session.dispose();
  });

  testWidgets('the button is hidden when the server does not offer it', (tester) async {
    final (_, _, session) = await open(tester, offered: false);
    expect(find.textContaining('Sign in with'), findsNothing);
    await tester.pumpWidget(const SizedBox());
    session.dispose();
  });
}
