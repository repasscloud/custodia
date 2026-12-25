import 'dart:convert';
import 'dart:io';

import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:custodia/ui/common.dart';
import 'package:custodia/ui/email_panel.dart';
import 'package:flutter/material.dart' hide Page;
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;

import 'fakes.dart';

Session? _session;

Map<String, Object?> settings({bool managed = false}) => {
  'canKeepSecrets': true,
  'emailProviders': jsonDecode(File('test/email_providers.json').readAsStringSync()), // what the server really sends
  'email': {
    'version': 3,
    'managedByServer': managed,
    'provider': 'Mailgun',
    'method': 'Smtp',
    'host': 'smtp.mailgun.org',
    'port': 587,
    'security': 'StartTls', //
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
    bool certificate = false,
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
      ..replies['GET /api/settings'] = (_) => {...settings(managed: managed), 'email': ?email, 'hasMicrosoftCertificate': certificate};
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

  Future<void> choose(WidgetTester tester, String name) async {
    await tester.tap(find.text('Set up email').evaluate().isEmpty ? find.text('Change').first : find.text('Set up email'));
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(SimpleDialogOption, name));
    await tester.pumpAndSettle();
  }

  Finder box(String label) => find.widgetWithText(TextFormField, label);
  Finder pick(String label) => find.widgetWithText(InputDecorator, label);

  Future<void> answer(WidgetTester tester, String label, String choice) async {
    await tester.ensureVisible(pick(label));
    await tester.tap(pick(label));
    await tester.pumpAndSettle();
    await tester.enterText(find.descendant(of: find.byType(AlertDialog).last, matching: find.byType(TextField)), choice);
    await tester.pumpAndSettle();
    await tester.tap(find.descendant(of: find.byType(AlertDialog).last, matching: find.textContaining(choice)).last);
    await tester.pumpAndSettle();
  }

  Future<void> submit(WidgetTester tester) async {
    await tester.tap(find.text('Save email settings'));
    await tester.pumpAndSettle();
  }

  Future<void> close(WidgetTester tester) async {
    expect(tester.takeException(), isNull);
    await tester.pumpWidget(const SizedBox());
    _session!.dispose();
  }

  Map<String, Object?> email(Map<String, Object?> changes) => {...settings()['email'] as Map<String, Object?>, ...changes};
  final off = email({'method': 'Off', 'provider': null, 'host': null, 'userName': null, 'hasSecret': false, 'from': null, 'to': null});

  testWidgets('settings from before providers keep their way of sending, region and password', (tester) async {
    final server = await open(tester, email: email({'host': 'smtp.eu.mailgun.org', 'provider': 'Mailgun'}));
    expect(find.text('Mailgun, SMTP mail server'), findsOneWidget);
    await choose(tester, 'Mailgun');
    expect(box('SMTP password (blank keeps the saved one)'), findsOneWidget);
    expect(find.text('EU'), findsOneWidget);
    await submit(tester);
    expect(server.requests.lastWhere((r) => r.method == 'PUT').headers['If-Match'], '"3"');
    expect(
      sent(server, '/api/settings/email'),
      allOf(
        containsPair('provider', 'Mailgun'),
        containsPair('method', 'Smtp'),
        containsPair('region', 'EU'),
        containsPair('secret', null),
        containsPair('port', 587),
      ),
    );
    await close(tester);
  });

  testWidgets('a Google relay without a password is not shown as a lost password', (tester) async {
    final relay = email({
      'provider': 'GoogleWorkspace',
      'region': 'Relay',
      'host': 'smtp-relay.gmail.com',
      'userName': null,
      'hasSecret': false,
    });
    await open(tester, email: relay);
    expect(find.text('Google Workspace, SMTP mail server'), findsOneWidget);
    expect(find.textContaining('cannot be read'), findsNothing);
    await close(tester);
    await open(tester, email: {...relay, 'userName': 'it@example.com'});
    expect(find.textContaining('cannot be read'), findsOneWidget);
    await close(tester);
  });

  testWidgets('a new set-up starts with the web API, and a typed key never goes to another way of sending', (tester) async {
    final server = await open(tester, email: off);
    await choose(tester, 'Mailgun');
    expect(find.text('Web API (recommended)'), findsOneWidget);
    expect(box('SMTP user name'), findsNothing);
    await submit(tester);
    expect(find.text('Domain sending key is required'), findsOneWidget);
    await tester.enterText(box('Domain sending key'), 'api-key');
    await answer(tester, 'Way to send', 'SMTP mail server');
    expect(box('Domain sending key'), findsNothing);
    expect(box('Sending domain, such as mg.example.com'), findsNothing);
    await tester.enterText(box('SMTP user name'), 'postmaster@mg.example.com');
    await tester.enterText(box('Send from this address'), 'custodia@example.com');
    await submit(tester);
    expect(find.text('SMTP password is required'), findsOneWidget);
    await tester.enterText(box('SMTP password'), 'smtp-password');
    await tester.enterText(box('Sender name (optional)'), 'Assets, IT');
    await submit(tester);
    final put = sent(server, '/api/settings/email');
    expect(
      put,
      allOf(
        containsPair('secret', 'smtp-password'),
        containsPair('from', '"Assets, IT" <custodia@example.com>'),
        containsPair('port', 587),
      ),
    );
    for (final hidden in ['domain', 'connection', 'otherPort', 'fromName']) {
      expect(put.containsKey(hidden), isFalse, reason: hidden);
    }
    await close(tester);
  });

  testWidgets('what was typed is still there after changing the way of sending and back', (tester) async {
    final server = await open(tester);
    await choose(tester, 'Mailgun');
    await tester.enterText(box('SMTP user name'), 'new@mg.example.com');
    await answer(tester, 'Way to send', 'Web API');
    await answer(tester, 'Way to send', 'SMTP mail server');
    expect(find.descendant(of: find.byType(AlertDialog), matching: find.text('new@mg.example.com')), findsOneWidget);
    await submit(tester);
    expect(sent(server, '/api/settings/email')['userName'], 'new@mg.example.com');
    await close(tester);
  });

  testWidgets('another service does not see the saved details, and the port is only asked for when wanted', (tester) async {
    final server = await open(tester);
    await choose(tester, 'SendGrid');
    expect(box('API key'), findsOneWidget);
    expect(find.descendant(of: find.byType(AlertDialog), matching: find.text('postmaster@example.com')), findsNothing);
    await answer(tester, 'Way to send', 'SMTP mail server');
    expect(box('SMTP user name'), findsNothing); // always the same, so the server fills it in
    expect(pick('Port and encryption'), findsNothing);
    await tester.tap(find.text('Choose the port and encryption'));
    await tester.pumpAndSettle();
    await answer(tester, 'Port and encryption', 'Port 465');
    await tester.enterText(box('API key'), 'k');
    await submit(tester);
    expect(
      sent(server, '/api/settings/email'),
      allOf(containsPair('port', 465), containsPair('security', 'SslOnConnect'), containsPair('region', 'Global')),
    );
    await close(tester);
  });

  testWidgets('Amazon asks for a region, and can use the role of the server', (tester) async {
    final server = await open(tester, email: off);
    await choose(tester, 'Amazon SES');
    await tester.enterText(box('Send from this address'), 'custodia@example.com');
    await submit(tester);
    expect(find.text('Choose a region'), findsOneWidget);
    expect(server.requests.where((r) => r.method == 'PUT'), isEmpty);
    await answer(tester, 'Region', 'Sydney');
    await submit(tester);
    expect(
      sent(server, '/api/settings/email'),
      allOf(
        containsPair('region', 'ap-southeast-2'),
        containsPair('method', 'Api'),
        containsPair('userName', null),
        containsPair('secret', null),
      ),
    );
    await close(tester);
  });

  testWidgets("Postmark's one token is asked for once, and can be kept", (tester) async {
    final server = await open(tester, email: email({'host': 'smtp.postmarkapp.com', 'userName': null, 'provider': 'Postmark'}));
    await choose(tester, 'Postmark');
    await submit(tester);
    expect(
      sent(server, '/api/settings/email'),
      allOf(containsPair('region', 'Transactional'), containsPair('userName', null), containsPair('secret', null)),
    );
    await close(tester);
  });

  testWidgets("Microsoft 365 offers the server's certificate only when there is one", (tester) async {
    final server = await open(tester, email: off);
    await choose(tester, 'Microsoft 365');
    expect(find.text('Microsoft Graph (recommended)'), findsOneWidget);
    expect(find.text("Sign in with the server's certificate"), findsNothing);
    expect(box('Sender name (optional)'), findsNothing);
    await tester.tap(find.text('Cancel'));
    await tester.pumpAndSettle();
    await close(tester);

    final other = await open(tester, email: off, certificate: true);
    await choose(tester, 'Microsoft 365');
    await tester.enterText(box('Directory (tenant) ID'), 'contoso.example.com');
    await tester.enterText(box('Application (client) ID'), 'app-1');
    await tester.enterText(box('Client secret'), 'typed by mistake');
    await tester.enterText(box('Send from this mailbox'), 'custodia@example.com');
    await tester.tap(find.text("Sign in with the server's certificate"));
    await tester.pumpAndSettle();
    expect(box('Client secret'), findsNothing);
    await submit(tester);
    final put = sent(other, '/api/settings/email');
    expect(put, allOf(containsPair('useCertificate', true), containsPair('method', 'Microsoft365')));
    expect(put.containsKey('secret'), isFalse);
    expect(server.requests.where((r) => r.method == 'PUT'), isEmpty);
    await close(tester);
  });

  testWidgets("the server's reason is shown on its field, and nothing typed is lost", (tester) async {
    final server = await open(tester);
    server.replies['PUT /api/settings/email'] = (_) => FakeServer.refuse(422, 'validation', 'Enter the password again.', 'Secret');
    await choose(tester, 'Another mail server');
    await tester.enterText(box('Mail server'), 'mail.example.com');
    await submit(tester);
    expect(find.text('Enter the password again.'), findsOneWidget);
    expect(find.text('mail.example.com'), findsOneWidget);
    await close(tester);
  });

  testWidgets('every service fits a small phone with large text', (tester) async {
    tester.platformDispatcher.textScaleFactorTestValue = 1.6;
    addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
    await open(tester, email: off, size: const Size(360, 640), certificate: true);
    for (final name in [
      'Mailgun',
      'SendGrid',
      'Amazon SES',
      'Postmark',
      'Resend',
      'SMTP2GO',
      'Brevo',
      'SparkPost',
      'Mailjet',
      'Microsoft 365',
      'Google Workspace',
      'Another mail server',
    ]) {
      await tester.tap(find.text('Set up email'));
      await tester.pumpAndSettle();
      await tester.ensureVisible(find.widgetWithText(SimpleDialogOption, name));
      await tester.tap(find.widgetWithText(SimpleDialogOption, name));
      await tester.pumpAndSettle();
      // Some have only one way.
      if (!{'SparkPost', 'Google Workspace', 'Another mail server'}.contains(name)) await answer(tester, 'Way to send', 'SMTP');
      expect(tester.takeException(), isNull, reason: name);
      await tester.tap(find.text('Cancel'));
      await tester.pumpAndSettle();
    }
    await close(tester);
  });

  testWidgets('the form works from the keyboard', (tester) async {
    final server = await open(tester);
    await choose(tester, 'Mailgun');
    // Tab to the first choice, open it and leave it, then save with Enter from a text box.
    for (var i = 0; i < 10 && find.text('Search').evaluate().isEmpty; i++) {
      await tester.sendKeyEvent(LogicalKeyboardKey.tab);
      await tester.sendKeyEvent(LogicalKeyboardKey.enter);
      await tester.pumpAndSettle();
    }
    expect(find.byType(AlertDialog), findsNWidgets(2));
    await tester.sendKeyEvent(LogicalKeyboardKey.escape);
    await tester.pumpAndSettle();
    await tester.tap(box('SMTP user name'));
    await tester.testTextInput.receiveAction(TextInputAction.done);
    await tester.pumpAndSettle();
    expect(sent(server, '/api/settings/email')['provider'], 'Mailgun');
    await close(tester);
  });

  testWidgets('only a system administrator sees server settings', (tester) async {
    final server = FakeServer()..permissions = const ['users.manage', 'assets.read'];
    final session = sessionFor(server, signedIn);
    await session.start();
    await tester.pumpWidget(CustodiaApp(session: session));
    await tester.pumpAndSettle();
    expect(find.text('Server settings'), findsNothing);
    expect(server.requests.where((r) => r.url.path == '/api/settings'), isEmpty);
    _session = session;
    await close(tester);
  });

  test('a sender keeps its name and address', () {
    for (final (from, name, address) in [
      ('a@example.com', null, 'a@example.com'),
      ('Custodia <a@example.com>', 'Custodia', 'a@example.com'),
      (r'"Assets, \"IT\"" <a@example.com>', 'Assets, "IT"', 'a@example.com'),
    ]) {
      expect(splitSender(from), (name, address));
      expect(joinSender(name, address), from);
    }
  });

  testWidgets('replies can go elsewhere, and a test shows its message ID', (tester) async {
    final server = await open(tester, email: email({'provider': 'Mailgun', 'replyTo': 'help@example.com'}));
    expect(find.text('help@example.com'), findsOneWidget);
    await choose(tester, 'Mailgun');
    await tester.enterText(box('Send replies to (optional)'), 'desk@example.com');
    await submit(tester);
    expect(sent(server, '/api/settings/email')['replyTo'], 'desk@example.com');
    await choose(tester, 'Mailgun');
    await tester.enterText(box('Send replies to (optional)'), '');
    await submit(tester);
    expect(sent(server, '/api/settings/email')['replyTo'], ''); // null would keep the saved one
    server.replies['POST /api/settings/email/test'] = (_) =>
        http.Response(jsonEncode({'delivery': 'Accepted', 'messageId': 'abc.123'}), 200);
    await tester.tap(find.text('Send a test'));
    await tester.pumpAndSettle();
    await tester.enterText(box('Send to'), 'me@example.com');
    await tester.tap(find.text('Send test'));
    await tester.pumpAndSettle();
    expect(find.textContaining('Message ID: abc.123'), findsOneWidget);
    await close(tester);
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
