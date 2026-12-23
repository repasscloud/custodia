import 'dart:convert';

import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:flutter/material.dart' hide Page;
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';
import 'server_test.dart' show settings;

void main() {
  late Session session;
  Future<FakeServer> open(WidgetTester tester, Map<String, Object?> directory, {Size size = const Size(1200, 2200)}) async {
    tester.view
      ..physicalSize = size
      ..devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    final server = FakeServer()
      ..permissions = const ['system.manage']
      ..replies['GET /api/licence'] = ((_) => {'isValid': true, 'organisation': 'Example'})
      ..replies['GET /api/settings'] = (_) => {...settings(), 'directory': directory};
    session = sessionFor(server, signedIn);
    await session.start();
    await tester.pumpWidget(CustodiaApp(session: session));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Server settings').last);
    await tester.pumpAndSettle();
    return server;
  }

  Future<void> tap(WidgetTester tester, String text) async {
    await tester.tap(find.text(text).last);
    await tester.pumpAndSettle();
  }

  Future<void> close(WidgetTester tester) async {
    await tester.pumpWidget(const SizedBox());
    session.dispose();
  }

  const none = {'version': 0, 'tenantId': null, 'clientId': null, 'hasSecret': false, 'daily': false, 'groups': [], 'lastRun': null};
  const ready = {
    'version': 4,
    'tenantId': 't1',
    'clientId': 'c1',
    'hasSecret': true,
    'daily': true,
    'groups': [
      {'id': 'g1', 'name': 'Staff'},
    ],
    'lastRun': {
      'at': '2026-12-01T16:00:00Z',
      'daily': true,
      'added': 0,
      'updated': 0,
      'left': 0,
      'problem': '40 of 90 people would become inactive',
    },
  };
  Map<String, dynamic> body(FakeServer server) => jsonDecode(server.requests.lastWhere((r) => r.method != 'GET').body);

  testWidgets('groups are searched, chosen and saved with what was there', (tester) async {
    final server = await open(tester, ready);
    expect(find.textContaining('40 of 90'), findsOneWidget);
    server
      ..replies['GET /api/directory/groups'] = ((r) => [
        if (r.url.queryParameters['search'] == 'con') {'id': 'g2', 'name': 'Contractors'},
      ])
      ..replies['PUT /api/settings/directory'] = (_) => null;
    await tap(tester, 'Choose groups');
    await tester.enterText(find.widgetWithText(TextField, 'Group name'), 'con');
    await tester.pump(const Duration(milliseconds: 400));
    await tester.pumpAndSettle();
    expect(find.widgetWithText(CheckboxListTile, 'Staff'), findsOneWidget);
    await tap(tester, 'Contractors');
    await tap(tester, 'Save groups');
    expect(body(server)['groups'], [
      {'id': 'g1', 'name': 'Staff'},
      {'id': 'g2', 'name': 'Contractors'},
    ]);
    expect(body(server)['daily'], true);
    expect(server.requests.lastWhere((r) => r.method == 'PUT').headers['If-Match'], '"4"');
    await close(tester);
  });

  testWidgets('the import sends the preview that was shown', (tester) async {
    final server = await open(tester, ready, size: const Size(400, 3000));
    server
      ..replies['POST /api/directory/preview'] = ((_) => {
        'token': 'T1', 'found': 300, 'add': 250, 'link': 1, 'update': 0, 'return': 0, 'leave': 1, 'leaversWithAssets': 1, //
        'changes': [
          {'action': 'Leave', 'name': 'Bob', 'email': 'bob@example.com', 'assetsHeld': 2},
          {'action': 'Link', 'name': 'Ann', 'email': null, 'assetsHeld': 0},
        ],
        'unclear': ['Sam (sam@example.com)'],
        'unknownDepartments': ['Nowhere'],
      })
      ..replies['POST /api/directory/import'] = (_) => {
        'at': '2026-12-02T00:00:00Z',
        'daily': false,
        'added': 250,
        'updated': 1,
        'left': 1,
        'problem': null,
      };
    await tap(tester, 'Preview import');
    expect(find.textContaining('Sam (sam@example.com)'), findsOneWidget);
    final list = find.descendant(of: find.byType(AlertDialog), matching: find.byType(Scrollable)).first;
    for (final text in ['Holds 2 assets', 'and 250 more']) {
      await tester.scrollUntilVisible(find.text(text), 100, scrollable: list);
    }
    await tap(tester, 'Import 252 changes');
    expect(body(server), {'token': 'T1'});
    expect(find.textContaining('250 added'), findsOneWidget);
    await close(tester);
  });

  testWidgets('setting it up asks for a secret, and nothing can be imported before that', (tester) async {
    await open(tester, none);
    expect(find.text('Preview import'), findsNothing);
    await tap(tester, 'Set up Entra ID import');
    await tap(tester, 'Check and save');
    expect(find.text('Client secret is required'), findsOneWidget);
    await close(tester);
  });
}
