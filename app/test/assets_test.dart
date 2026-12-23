import 'dart:convert';

import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:custodia/ui/asset_detail.dart';
import 'package:custodia/ui/theme.dart';
import 'package:file_selector_platform_interface/file_selector_platform_interface.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';

Session? _session;

class _Files extends FileSelectorPlatform {
  @override
  Future<XFile?> openFile({List<XTypeGroup>? acceptedTypeGroups, String? initialDirectory, String? confirmButtonText}) async =>
      XFile.fromData(base64Decode(_png), name: 'front.png', path: 'front.png');
}

const _png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==';

/// Stops the heartbeat before the framework checks for leftover timers.
void screenTest(String name, Future<void> Function(WidgetTester) body) => testWidgets(name, (tester) async {
  await body(tester);
  await tester.pumpWidget(const SizedBox());
  _session?.dispose();
  _session = null;
});

Future<void> open(WidgetTester tester, FakeServer server, {Size size = const Size(1200, 800)}) async {
  tester.view
    ..physicalSize = size
    ..devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  final session = _session = sessionFor(server, signedIn);
  await session.start();
  await tester.pumpWidget(CustodiaApp(session: session));
  await tester.pumpAndSettle();
  await tester.tap(find.byIcon(Icons.inventory_2_outlined));
  await tester.pumpAndSettle();
}

void main() {
  List<String?> pages(FakeServer s) => [
    for (final r in s.requests)
      if (r.url.path == '/api/assets' && r.method == 'GET') r.url.queryParameters['page'],
  ];

  screenTest('a large register loads only the pages scrolled to', (tester) async {
    final server = FakeServer()..assetCount = 100000;
    await open(tester, server);
    expect(find.text('100000 found'), findsOneWidget);
    expect(pages(server), ['1']);
    await tester.sendKeyEvent(LogicalKeyboardKey.end);
    await tester.pumpAndSettle();
    expect(pages(server), containsAll(['1', '1000']));
    expect(pages(server).length, lessThan(5));
    expect(find.text('IT-99999'), findsOneWidget);
  });

  screenTest('typing searches once, after a pause', (tester) async {
    final server = FakeServer();
    await open(tester, server);
    server.requests.clear();
    for (final text in ['d', 'de', 'dell']) {
      await tester.enterText(find.byType(TextField), text);
      await tester.pump(const Duration(milliseconds: 50));
    }
    await tester.pumpAndSettle(const Duration(milliseconds: 300));
    expect([for (final r in server.requests) r.url.queryParameters['search']], ['dell']);
  });

  screenTest('selected rows are changed together with their versions', (tester) async {
    final server = FakeServer();
    await open(tester, server);
    await tester.sendKeyEvent(LogicalKeyboardKey.space);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowDown);
    await tester.sendKeyEvent(LogicalKeyboardKey.space);
    await tester.pumpAndSettle();
    expect(find.text('2 selected'), findsOneWidget);
    await tester.tap(find.widgetWithText(TextButton, 'Status'));
    await tester.pumpAndSettle();
    await tester.tap(find.descendant(of: find.byType(AlertDialog), matching: find.byType(InputDecorator)).first);
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(ListTile, 'Available'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Change 2 assets'));
    await tester.pumpAndSettle();
    final body = jsonDecode(server.requests.singleWhere((r) => r.url.path == '/api/assets/bulk').body);
    expect(body['assets'], [
      {'id': 'asset-0', 'version': 1},
      {'id': 'asset-1', 'version': 1},
    ]);
    expect(body['statusId'], 's1');
    expect(find.text('2 selected'), findsNothing);
  });

  screenTest('a wide window opens a row beside the list, and Escape closes it', (tester) async {
    final server = FakeServer()
      ..replies['GET /api/assets/asset-1'] = (_) => {'summary': FakeServer().asset(1), 'fields': <Object>[], 'children': <Object>[]};
    for (final path in ['plans', 'jobs']) {
      server.replies['GET /api/maintenance/$path'] = (_) => {'items': <Object>[], 'total': 0};
    }
    await open(tester, server, size: const Size(1500, 900));
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowDown);
    await tester.sendKeyEvent(LogicalKeyboardKey.enter);
    await tester.pumpAndSettle();
    expect(find.byType(AssetDetailView), findsOneWidget);
    expect(find.text('250 found'), findsOneWidget);
    await tester.sendKeyEvent(LogicalKeyboardKey.escape);
    await tester.pumpAndSettle();
    expect(find.byType(AssetDetailView), findsNothing);
  });

  screenTest('a heading sorts, then reverses', (tester) async {
    final server = FakeServer();
    await open(tester, server);
    for (var i = 0; i < 2; i++) {
      await tester.tap(find.text('Name'));
      await tester.pumpAndSettle();
    }
    final last = server.requests.lastWhere((r) => r.url.path == '/api/assets').url.queryParameters;
    expect((last['sort'], last['descending']), ('name', 'true'));
  });

  screenTest('a refused save keeps what was typed and marks the field', (tester) async {
    final server = FakeServer()
      ..replies['POST /api/assets'] = (_) => FakeServer.refuse(409, 'duplicate', 'Asset tag IT-1 is already used.', 'Tag');
    await open(tester, server);
    await tester.tap(find.widgetWithText(FilledButton, 'Add asset'));
    await tester.pumpAndSettle();
    final save = find.descendant(of: find.byType(Dialog), matching: find.widgetWithText(FilledButton, 'Add asset'));
    await tester.tap(save);
    await tester.pumpAndSettle();
    expect(find.text('Asset tag is required'), findsOneWidget);
    await tester.enterText(find.widgetWithText(TextFormField, 'Asset tag'), 'IT-1');
    await tester.enterText(find.widgetWithText(TextFormField, 'Name'), 'Spare laptop');
    await tester.tap(find.descendant(of: find.byType(Dialog), matching: find.widgetWithText(InputDecorator, 'Category')));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Computers').last);
    await tester.pumpAndSettle();
    expect(find.text('RAM'), findsOneWidget);
    await tester.tap(save);
    await tester.pumpAndSettle();
    expect(find.text('Asset tag IT-1 is already used.'), findsNWidgets(2));
    expect(find.text('Spare laptop'), findsOneWidget);
  });

  testWidgets('a photo that fails to upload is tried again without adding the asset twice', (tester) async {
    FileSelectorPlatform.instance = _Files();
    var tries = 0;
    final server = FakeServer()
      ..permissions = const ['assets.read', 'assets.write', 'attachments.write', 'structure.read']
      ..replies['POST /api/assets'] = ((_) => {'id': 'asset-1', 'version': 1})
      ..replies['POST /api/assets/asset-1/attachments'] = ((_) =>
          ++tries == 1 ? FakeServer.refuse(503, 'busy', 'The server is busy.') : {'id': 'p1'})
      ..replies['GET /api/assets/asset-1'] = ((_) => FakeServer.refuse(404, 'not_found', 'Gone'));
    await open(tester, server);
    await tester.tap(find.widgetWithText(FilledButton, 'Add asset'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Add photo'));
    await tester.pumpAndSettle();
    expect(find.bySemanticsLabel('Chosen photo'), findsOneWidget);
    // The photo's buttons stay in view on the narrowest phone with large text.
    final size = tester.view.physicalSize;
    tester.view.physicalSize = const Size(320, 700);
    tester.platformDispatcher.textScaleFactorTestValue = 1.6;
    await tester.pumpAndSettle();
    expect(tester.takeException(), isNull);
    expect(tester.getRect(find.widgetWithText(TextButton, 'Remove')).right, lessThanOrEqualTo(320));
    tester.platformDispatcher.clearTextScaleFactorTestValue();
    tester.view.physicalSize = size;
    await tester.pumpAndSettle();
    await tester.enterText(find.widgetWithText(TextFormField, 'Asset tag'), 'IT-1');
    await tester.enterText(find.widgetWithText(TextFormField, 'Name'), 'Spare laptop');
    await tester.tap(find.descendant(of: find.byType(Dialog), matching: find.widgetWithText(InputDecorator, 'Category')));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Computers').last);
    await tester.pumpAndSettle();
    await tester.tap(find.descendant(of: find.byType(Dialog), matching: find.widgetWithText(FilledButton, 'Add asset')));
    await tester.pumpAndSettle();
    expect(find.text('The server is busy.'), findsOneWidget);
    await tester.tap(find.text('Try the photo again'));
    await tester.pumpAndSettle();
    expect(find.byType(Dialog), findsNothing);
    expect(server.requests.where((r) => r.method == 'POST' && r.url.path == '/api/assets'), hasLength(1));
    final ids = [
      for (final r in server.requests)
        if (r.url.path.endsWith('/attachments') && r.method == 'POST')
          RegExp('name="uploadId"\\s+([0-9a-f-]+)').firstMatch(latin1.decode(r.bodyBytes))!.group(1),
    ];
    expect(ids, hasLength(2));
    expect(ids.toSet(), hasLength(1));
    await tester.pumpWidget(const SizedBox());
    _session?.dispose();
    _session = null;
  }, variant: TargetPlatformVariant.only(TargetPlatform.macOS));

  screenTest('read-only users are not offered changes', (tester) async {
    final server = FakeServer()..permissions = const ['assets.read', 'structure.read'];
    await open(tester, server);
    expect(find.text('Add asset'), findsNothing);
  });

  screenTest('a phone shows a list and a bottom bar without overflowing, even with large text', (tester) async {
    tester.platformDispatcher.textScaleFactorTestValue = 1.6;
    addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
    await open(tester, FakeServer(), size: const Size(360, 740));
    expect(find.byType(NavigationBar), findsOneWidget);
    expect(find.byType(TagLabel), findsWidgets);
    expect(tester.takeException(), isNull);
  });
}
