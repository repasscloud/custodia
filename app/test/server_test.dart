import 'dart:convert';

import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:custodia/ui/common.dart';
import 'package:flutter/material.dart' hide Page;
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';

Session? _session;

Map<String, Object?> settings({bool managed = false}) => {
  'canKeepSecrets': true,
  'email': {
    'version': 3, 'managedByServer': managed, 'method': 'Smtp', 'host': 'smtp.mailgun.org', 'port': 587, 'security': 'StartTls', //
    'userName': 'postmaster@example.com', 'hasSecret': true, 'from': 'custodia@example.com', 'to': 'it@example.com', 'hour': 7, 'days': 14,
  },
  'storage': {
    'version': 0, 'managedByServer': managed, 'kind': 'Folder', 'hasSecret': false, 'pathStyle': true, 'allowHttp': false, //
    'older': ['old-bucket'],
  },
  'singleSignOn': {
    'version': 2,
    'enabled': true,
    'name': 'Microsoft',
    'authority': 'https://login.microsoftonline.com/tenant-1/v2.0',
    'clientId': 'client-1', //
    'hasSecret': true, 'scopes': 'openid profile email', 'groupsClaim': 'groups', 'publicUrl': 'https://assets.example.com',
    'redirectUrl': 'https://assets.example.com/sign-in/callback', 'sessionHours': 12,
    'groups': [
      {'group': 'g1', 'name': 'Everyone', 'roleId': 'r1', 'departmentId': null},
      {'group': 'g2', 'name': 'IT team', 'roleId': 'r2', 'departmentId': null},
    ],
  },
};

void main() {
  Future<FakeServer> open(
    WidgetTester tester, {
    bool managed = false,
    Size size = const Size(1200, 1000),
    Map<String, Object?>? email,
  }) async {
    tester.view
      ..physicalSize = size
      ..devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    final server = FakeServer()
      ..permissions = const ['system.manage', 'users.manage']
      ..replies['GET /api/roles'] = ((_) => [
        {'id': 'r1', 'name': 'Read-only User'},
        {'id': 'r2', 'name': 'System Administrator'},
      ])
      ..replies['GET /api/licence'] = ((_) => {'isValid': true, 'organisation': 'Example'})
      ..replies['GET /api/settings'] = (_) => {...settings(managed: managed), 'email': ?email};
    final session = sessionFor(server, signedIn);
    await session.start();
    await tester.pumpWidget(CustodiaApp(session: session));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Server settings').last);
    await tester.pumpAndSettle();
    _session = session;
    return server;
  }

  Map<String, dynamic> sent(FakeServer server, String path) => jsonDecode(server.requests.lastWhere((r) => r.url.path == path).body);

  testWidgets('a saved password can be kept for the same service, and is asked for with a new one', (tester) async {
    final server = await open(tester);
    expect(find.textContaining('old-bucket'), findsOneWidget);
    await tester.tap(find.text('Change').first);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Mailgun'));
    await tester.pumpAndSettle();
    expect(find.widgetWithText(TextFormField, 'SMTP password (blank keeps the saved one)'), findsOneWidget);
    await tester.tap(find.text('Save email settings'));
    await tester.pumpAndSettle();
    final put = server.requests.lastWhere((r) => r.method == 'PUT');
    expect(put.headers['If-Match'], '"3"');
    expect(
      sent(server, '/api/settings/email'),
      allOf(containsPair('host', 'smtp.mailgun.org'), containsPair('secret', null), containsPair('method', 'Smtp')),
    );

    await tester.tap(find.text('Change').first);
    await tester.pumpAndSettle();
    await tester.tap(find.text('SendGrid'));
    await tester.pumpAndSettle();
    expect(find.text('apikey'), findsOneWidget);
    await tester.tap(find.text('Save email settings'));
    await tester.pumpAndSettle();
    expect(find.text('API key is required'), findsOneWidget);
    await tester.pumpWidget(const SizedBox());
    _session!.dispose();
  });

  testWidgets("Postmark's one token is asked for once, and can be kept", (tester) async {
    final saved = {...settings()['email'] as Map<String, Object?>, 'host': 'smtp.postmarkapp.com', 'userName': null};
    final server = await open(tester, email: saved);
    await tester.tap(find.text('Change').first);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Postmark'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Save email settings'));
    await tester.pumpAndSettle();
    expect(
      sent(server, '/api/settings/email'),
      allOf(containsPair('host', 'smtp.postmarkapp.com'), containsPair('userName', null), containsPair('secret', null)),
    );
    await tester.pumpWidget(const SizedBox());
    _session!.dispose();
  });

  testWidgets('a failed test says why', (tester) async {
    final server = await open(tester);
    server.replies['POST /api/settings/email/test'] = (_) =>
        FakeServer.refuse(422, 'integration_failed', 'The mail server refused the user name or password.');
    await tester.tap(find.text('Send a test'));
    await tester.pumpAndSettle();
    await tester.enterText(find.widgetWithText(TextFormField, 'Send to'), 'me@example.com');
    await tester.tap(find.text('Send test'));
    await tester.pumpAndSettle();
    expect(find.text('The mail server refused the user name or password.'), findsOneWidget);
    await tester.pumpWidget(const SizedBox());
    _session!.dispose();
  });

  testWidgets('settings from the server itself can be tested but not changed, on a phone with large text', (tester) async {
    tester.platformDispatcher.textScaleFactorTestValue = 1.6;
    addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
    await open(tester, managed: true, size: const Size(360, 740));
    expect(find.text('Change'), findsNothing);
    expect(find.text('Send a test'), findsOneWidget);
    await tester.scrollUntilVisible(
      find.text('Test storage'),
      200,
      scrollable: find.descendant(of: find.byType(Page), matching: find.byType(Scrollable)).first,
    );
    expect(tester.takeException(), isNull);
    await tester.pumpWidget(const SizedBox());
    _session!.dispose();
  });

  testWidgets('groups can be put in order, and the saved secret is kept for the same provider', (tester) async {
    final server = await open(tester, size: const Size(1200, 1600));
    expect(find.text('https://assets.example.com/sign-in/callback'), findsOneWidget);
    await tester.tap(find.byTooltip('Move up'));
    await tester.pumpAndSettle();
    expect([for (final g in sent(server, '/api/settings/sso')['groups']) g['group']], ['g2', 'g1']);
    expect(sent(server, '/api/settings/sso')['secret'], isNull);

    await tester.tap(find.text('Change').last);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Microsoft Entra ID (Azure AD)'));
    await tester.pumpAndSettle();
    expect(find.text('tenant-1'), findsOneWidget);
    await tester.tap(find.text('Check and save'));
    await tester.pumpAndSettle();
    final saved = sent(server, '/api/settings/sso');
    expect(saved['authority'], 'https://login.microsoftonline.com/tenant-1/v2.0');
    expect(saved['groups'], hasLength(2));
    expect(saved.containsKey('tenant'), isFalse);
    await tester.pumpWidget(const SizedBox());
    _session!.dispose();
  });
}
