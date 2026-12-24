// Signs in through a real OpenID Connect provider and server, with everything but the browser window itself.
//
//   flutter test integration_test/sso_test.dart -d macos --dart-define=CUSTODIA_SERVER=http://127.0.0.1:5099
//
// On a phone, add --dart-define=CUSTODIA_REAL_BROWSER=true to use the real browser and the way back into the app.
//
// The provider must sign in without asking anything, as Dex does with its mockCallback connector.
import 'dart:async';
import 'dart:io';

import 'package:custodia/data/browser_sign_in.dart';
import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:integration_test/integration_test.dart';

class _Memory implements Vault {
  final _values = {'server': const String.fromEnvironment('CUSTODIA_SERVER')};
  @override
  Future<String?> read(String key) async => _values[key];
  @override
  Future<void> write(String key, String? value) async => value == null ? _values.remove(key) : _values[key] = value;
}

/// Follows links and keeps cookies, as a browser does.
Future<bool> _browse(Uri address) async {
  unawaited(() async {
    final client = HttpClient(), cookies = <String, Cookie>{};
    for (var i = 0; i < 12; i++) {
      final request = await client.getUrl(address);
      request.followRedirects = false;
      request.cookies.addAll(cookies.values);
      final reply = await request.close();
      for (final c in reply.cookies) {
        cookies[c.name] = c;
      }
      final next = reply.headers.value('location');
      if (next == null) break;
      address = address.resolve(next);
    }
    client.close(force: true);
  }());
  return true;
}

void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();
  testWidgets('single sign-on through a real provider', (tester) async {
    final session = Session(_Memory(), browser: const bool.fromEnvironment('CUSTODIA_REAL_BROWSER') ? null : ComputerSignIn(_browse));
    await session.start();
    await tester.pumpWidget(CustodiaApp(session: session));
    Future<void> waitFor(Finder what) async {
      for (var i = 0; i < 300 && what.evaluate().isEmpty; i++) {
        await tester.pump(const Duration(milliseconds: 100));
      }
      expect(what, findsWidgets);
    }

    final button = find.textContaining('Sign in with');
    await waitFor(button);
    await tester.tap(button);
    await waitFor(find.text('Assets'));
    expect(session.stage, Stage.ready);
    expect(session.user!.displayName, 'Kilgore Trout');
    await tester.pumpWidget(const SizedBox());
    session.dispose();
  });
}
