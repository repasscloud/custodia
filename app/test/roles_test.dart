import 'dart:convert';

import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';

void main() {
  late Session session;
  Future<FakeServer> open(WidgetTester tester, List<String> permissions, {Size size = const Size(1200, 2600)}) async {
    tester.view
      ..physicalSize = size
      ..devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    final server = FakeServer()
      ..permissions = permissions
      ..replies['GET /api/users'] = ((_) => [
        {
          'id': 'u1',
          'version': 1,
          'userName': 'sam',
          'displayName': 'Sam Lee',
          'roleId': 'viewer',
          'roleName': 'Read-only User',
          'isActive': true,
        },
      ])
      ..replies['GET /api/roles'] = (_) => [
        {
          'id': 'audit',
          'version': 3,
          'name': 'Auditor',
          'isBuiltIn': false,
          'permissions': ['assets.read', 'new.right'],
        },
        {
          'id': 'viewer',
          'version': 1,
          'name': 'Read-only User',
          'isBuiltIn': true,
          'permissions': ['assets.read'],
        },
        {
          'id': 'boss',
          'version': 1,
          'name': 'Server boss',
          'isBuiltIn': false,
          'permissions': ['system.manage'],
        },
      ];
    session = sessionFor(server, signedIn);
    await session.start();
    await tester.pumpWidget(CustodiaApp(session: session));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Users and seats').last);
    await tester.pumpAndSettle();
    return server;
  }

  Future<void> tap(WidgetTester tester, Finder what) async {
    await tester.ensureVisible(what.last);
    await tester.tap(what.last);
    await tester.pumpAndSettle();
  }

  Future<void> close(WidgetTester tester) async {
    await tester.pumpWidget(const SizedBox());
    session.dispose();
  }

  testWidgets('a role is added from permissions in plain words', (tester) async {
    final server = await open(tester, const ['assets.read', 'assets.write', 'users.manage']);
    await tap(tester, find.text('Add role'));
    expect(find.widgetWithText(SwitchListTile, 'Change server settings'), findsNothing, reason: 'you cannot give what you do not have');
    await tester.enterText(find.widgetWithText(TextFormField, 'Name'), 'Clerk');
    await tap(tester, find.text('Add and edit assets'));
    await tap(tester, find.widgetWithText(FilledButton, 'Add role'));
    final sent = server.requests.lastWhere((r) => r.method == 'POST' && r.url.path == '/api/roles');
    expect(jsonDecode(sent.body), {
      'name': 'Clerk',
      'permissions': ['assets.write'],
    });
    await close(tester);
  });

  testWidgets('editing keeps a permission that this app does not know', (tester) async {
    final server = await open(tester, const ['assets.read', 'assets.write', 'users.manage', 'new.right']);
    await tap(tester, find.text('Auditor'));
    await tap(tester, find.text('Add and edit assets'));
    await tap(tester, find.text('Save changes'));
    final sent = server.requests.lastWhere((r) => r.method == 'PUT');
    expect((sent.url.path, sent.headers['If-Match'] ?? sent.headers['if-match']), ('/api/roles/audit', '"3"'));
    expect(jsonDecode(sent.body)['permissions'], ['assets.read', 'assets.write', 'new.right']);
    await close(tester);
  });

  testWidgets('stronger roles are shown but cannot be changed, deleted or given', (tester) async {
    await open(tester, const ['assets.read', 'users.manage', 'new.right']);
    expect(find.text('Server boss'), findsOneWidget);
    expect(find.byTooltip('Delete Server boss'), findsNothing);
    expect(find.byTooltip('Delete Auditor'), findsOneWidget);
    expect(find.text('Copy'), findsOneWidget);
    await tap(tester, find.text('Add user'));
    await tap(tester, find.text('Role'));
    expect(find.text('Auditor'), findsNWidgets(2));
    expect(find.text('Server boss'), findsOneWidget, reason: 'only in the list behind');
    await close(tester);
  });

  testWidgets('it fits a phone', (tester) async {
    await open(tester, const ['assets.read', 'users.manage'], size: const Size(1200, 2600));
    tester.view.physicalSize = const Size(360, 740);
    await tester.pumpAndSettle();
    expect(tester.takeException(), isNull);
    await close(tester);
  });
}
