import 'dart:async';
import 'dart:convert';

import 'package:custodia/ui/admin.dart';
import 'package:custodia/ui/common.dart';
import 'package:custodia/ui/import_page.dart';
import 'package:custodia/ui/maintenance_page.dart';
import 'package:custodia/ui/scan.dart';
import 'package:custodia/ui/table.dart';
import 'package:custodia/ui/stocktakes_page.dart';
import 'package:custodia/ui/checklists_page.dart';
import 'package:custodia/ui/loans_page.dart';
import 'package:file_selector/file_selector.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';

/// Shows one screen on its own, on a desktop unless told otherwise.
void screenTest(
  String name,
  Widget screen,
  FakeServer server,
  Future<void> Function(WidgetTester) body, {
  Size size = const Size(1100, 1400),
  double text = 1,
}) => testWidgets(name, (tester) async {
  tester.view
    ..physicalSize = size
    ..devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  tester.platformDispatcher.textScaleFactorTestValue = text;
  addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
  final session = sessionFor(server, signedIn);
  await session.start();
  await tester.pumpWidget(
    SessionScope(
      session: session,
      child: MaterialApp(home: Scaffold(body: screen)),
    ),
  );
  await tester.pumpAndSettle();
  await body(tester);
  await tester.pumpWidget(const SizedBox());
  session.dispose();
}, variant: TargetPlatformVariant.only(TargetPlatform.macOS));

Map<String, Object?> sent(FakeServer server, String path) => jsonDecode(server.requests.lastWhere((r) => r.url.path == path).body);

void main() {
  final importing = FakeServer()..permissions = const ['assets.read', 'structure.read', 'assets.import'];
  Map<String, Object?> result(String status, int invalid) => {
    'id': 'i1',
    'status': status,
    'created': 2,
    'updated': 0,
    'unchanged': 0,
    'invalid': invalid,
    'errors': [
      if (invalid > 0) {'row': 4, 'tag': 'IT-3', 'column': 'Bought', 'message': "'31/31/2026' is not a date."},
    ],
    'sample': [
      {'row': 2, 'tag': 'IT-1', 'name': 'Laptop', 'action': 'Create'},
    ],
    'willCreate': ['Location: Darwin'],
  };
  importing.replies.addAll({
    'POST /api/imports': (_) => {
      'id': 'i1',
      'fileName': 'assets.csv',
      'rows': 3,
      'columns': ['Tag', 'Name', 'Bought'],
      'sample': [
        ['IT-1', 'Laptop', '2026-01-01'],
      ],
      'suggestedMapping': {'Tag': 'tag', 'Name': 'name'},
      'targets': [
        {'target': 'tag', 'label': 'Asset tag', 'required': true},
        {'target': 'name', 'label': 'Name', 'required': true},
        {'target': 'purchaseDate', 'label': 'Purchase date', 'required': false},
      ],
    },
    'POST /api/imports/i1/preview': (_) => result('Uploaded', 1),
    'POST /api/imports/i1/commit': (_) => result('Committed', 1),
  });
  screenTest(
    'an import shows problems and saves only after the user accepts leaving rows out',
    ImportPage(
      pickFile: () async => XFile.fromData(Uint8List.fromList(utf8.encode('Tag,Name')), name: 'assets.csv', path: 'assets.csv'),
    ),
    importing,
    (tester) async {
      await tester.tap(find.text('Choose file'));
      await tester.pumpAndSettle();
      await tester.tap(find.byType(ChoiceField).at(2));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Purchase date'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Check the file'));
      await tester.pumpAndSettle();
      expect(sent(importing, '/api/imports/i1/preview')['mapping'], {'Tag': 'tag', 'Name': 'name', 'Bought': 'purchaseDate'});
      expect(find.textContaining('Row 4 (IT-3)'), findsOneWidget);
      final import = find.widgetWithText(FilledButton, 'Import 2 assets');
      expect(tester.widget<FilledButton>(import).onPressed, isNull);
      await tester.tap(find.byType(SwitchListTile));
      await tester.pumpAndSettle();
      await tester.tap(import);
      await tester.pumpAndSettle();
      expect(sent(importing, '/api/imports/i1/commit')['skipInvalidRows'], true);
      expect(find.text('2 assets added, 0 updated, 1 rows left out.'), findsOneWidget);
    },
  );

  final checking = FakeServer()
    ..permissions = importing.permissions
    ..replies.addAll(importing.replies);
  screenTest(
    'an import saves what was checked, even if an option changed during the check',
    ImportPage(
      pickFile: () async => XFile.fromData(Uint8List.fromList(utf8.encode('Tag,Name')), name: 'assets.csv', path: 'assets.csv'),
    ),
    checking,
    (tester) async {
      final slow = Completer<Object?>();
      checking.replies['POST /api/imports/i1/preview'] = (_) => slow.future;
      await tester.tap(find.text('Choose file'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Check the file'));
      await tester.pump();
      await tester.tap(find.byType(ChoiceField).at(2));
      for (var i = 0; i < 5; i++) {
        await tester.pump(const Duration(milliseconds: 200)); // the progress bar never settles
      }
      await tester.tap(find.text('Purchase date'));
      for (var i = 0; i < 5; i++) {
        await tester.pump(const Duration(milliseconds: 200));
      }
      slow.complete(result('Uploaded', 0));
      await tester.pumpAndSettle();
      await tester.tap(find.widgetWithText(FilledButton, 'Import 2 assets'));
      await tester.pumpAndSettle();
      expect(sent(checking, '/api/imports/i1/commit'), sent(checking, '/api/imports/i1/preview'));
    },
  );

  Map<String, Object?> layout(int version, Map<String, String> mapping) => {
    'id': 'p1',
    'version': version,
    'name': 'Head office',
    'options': {
      'mapping': mapping,
      'mode': 'Update',
      'createMissing': false,
      'dateFormat': 'dd/MM/yyyy',
      'defaultCategoryId': 'gone',
      'defaultStatusId': 's1',
      'skipInvalidRows': true,
    },
  };
  // This file has no Colour column, and the server no longer has the field that Name went into.
  final layouts = FakeServer()..permissions = const ['assets.read', 'structure.read', 'assets.import'];
  layouts.replies.addAll({
    'POST /api/imports': importing.replies['POST /api/imports']!,
    'POST /api/imports/i1/preview': (_) => result('Uploaded', 0),
    'GET /api/import-presets': (_) => [
      layout(4, {'TAG': 'tag', 'Name': 'field:gone', 'Bought': 'purchaseDate', 'Colour': 'notes'}),
    ],
    'PUT /api/import-presets/p1': (_) => layout(5, {'Tag': 'tag'}),
    'POST /api/import-presets': (_) => layout(1, {'Tag': 'tag'}),
  });
  Future<void> upload(WidgetTester tester) async {
    await tester.tap(find.text('Choose file'));
    await tester.pumpAndSettle();
  }

  Widget importPage() => ImportPage(
    pickFile: () async => XFile.fromData(Uint8List.fromList(utf8.encode('Tag,Name')), name: 'assets.csv', path: 'assets.csv'),
  );
  Future<void> press(WidgetTester tester, String text) async {
    await tester.tap(find.text(text).last);
    await tester.pumpAndSettle();
  }

  screenTest('a saved layout fills in the columns this file has, and never skips problem rows by itself', importPage(), layouts, (
    tester,
  ) async {
    await upload(tester);
    await press(tester, 'Saved layout');
    await press(tester, 'Head office');
    expect(find.textContaining('Not in this file: Colour'), findsOneWidget);
    await press(tester, 'Check the file');
    expect(sent(layouts, '/api/imports/i1/preview'), {
      'mapping': {'Tag': 'tag', 'Bought': 'purchaseDate'},
      'mode': 'Update',
      'createMissing': false,
      'dateFormat': 'dd/MM/yyyy',
      'defaultCategoryId': null,
      'defaultStatusId': 's1',
      'skipInvalidRows': false,
    });
  });

  screenTest('saved layouts fit a phone with large text', importPage(), layouts, size: const Size(360, 3000), text: 1.6, (tester) async {
    await upload(tester);
    await press(tester, 'Saved layout');
    await press(tester, 'Head office');
    expect(find.text('Delete layout'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  screenTest('saving a layout under a name in use replaces it only after a yes', importPage(), layouts, (tester) async {
    await upload(tester);
    await press(tester, 'Save this layout');
    await tester.enterText(find.byType(TextFormField).last, 'head OFFICE');
    await press(tester, 'Save');
    expect(find.text('Replace this layout?'), findsOneWidget);
    await press(tester, 'Replace');
    final put = layouts.requests.lastWhere((r) => r.method == 'PUT');
    expect(put.headers['If-Match'], '"4"');
    expect(jsonDecode(put.body)['options']['mapping'], {'Tag': 'tag', 'Name': 'name'});
    await press(tester, 'Save this layout');
    await tester.enterText(find.byType(TextFormField).last, 'Depot');
    await press(tester, 'Save');
    final post = layouts.requests.lastWhere((r) => r.method == 'POST' && r.url.path == '/api/import-presets');
    expect(jsonDecode(post.body)['name'], 'Depot');
  });

  final undoing = FakeServer()..permissions = const ['assets.read', 'structure.read', 'assets.import', 'assets.archive'];
  undoing.replies.addAll({
    'GET /api/imports': (_) => [
      {
        'id': 'i9',
        'fileName': 'april.csv',
        'createdBy': 'Sam',
        'createdAt': '2026-04-01T00:00:00Z',
        'committedAt': '2026-04-01T00:00:00Z',
        'status': 'Committed',
        'created': 2,
        'updated': 41,
        'skipped': 0,
      },
    ],
    'POST /api/imports/i9/undo': (_) => {
      'restored': 40,
      'archived': 2,
      'skipped': 1,
      'problems': [
        {'tag': 'IT-7', 'message': 'Changed since the import.'},
      ],
    },
  });
  screenTest('undoing an import says what will happen, and does it only after a yes', importPage(), undoing, (tester) async {
    List<String> calls() => [
      for (final r in undoing.requests)
        if (r.url.path.endsWith('/undo')) r.url.query,
    ];
    await press(tester, 'Undo');
    expect(find.textContaining('IT-7'), findsOneWidget);
    expect(find.textContaining('earlier values back: 40.'), findsOneWidget);
    await press(tester, 'Cancel');
    expect(calls(), ['check=true']);
    await press(tester, 'Undo');
    await press(tester, 'Undo import');
    expect(calls(), ['check=true', 'check=true', '']);
    expect(find.textContaining('40 put back, 2 archived, 1 left as they are'), findsOneWidget);
  });

  Map<String, Object?> category(String name, bool isNew, Map<String, bool> fields) => {
    'name': name,
    'isNew': isNew,
    'fields': [
      for (final f in fields.entries) {'name': f.key, 'type': 'Text', 'isNew': f.value},
    ],
  };
  final setup = FakeServer()..permissions = const ['assets.read', 'structure.read', 'structure.write', 'fields.write'];
  setup.replies.addAll({
    'GET /api/field-sets': (_) => [
      {
        'id': 'office',
        'name': 'Office',
        'description': 'Computers and vehicles.',
        'categories': [
          category('Computers', false, {'RAM': false, 'Processor': true}),
          category('Vehicles', false, {'Registration': false}),
          category('Printers', true, {'Toner or ink': true}),
        ],
      },
      {
        'id': 'done',
        'name': 'School',
        'description': 'Nothing new.',
        'categories': [
          category('Computers', false, {'RAM': false}),
        ],
      },
    ],
    'POST /api/field-sets/office': (_) => {'categories': 1, 'fields': 2},
  });
  screenTest('ready-made fields list only what is missing, and are added after a yes', const SetupPage(), setup, (tester) async {
    bool added() => setup.requests.any((r) => r.method == 'POST' && r.url.path.startsWith('/api/field-sets'));
    await press(tester, 'Custom fields');
    await press(tester, 'Add ready-made fields');
    await press(tester, 'School: Nothing new.');
    expect(find.text('Everything in "School" is already here'), findsOneWidget);
    await press(tester, 'Add ready-made fields');
    await press(tester, 'Office: Computers and vehicles.');
    expect(find.textContaining('Computers: Processor\nPrinters (new category): Toner or ink\n\n'), findsOneWidget);
    expect(added(), isFalse);
    await press(tester, 'Add');
    expect(added(), isTrue);
    expect(find.text('1 categories and 2 fields added'), findsOneWidget);
  });

  final counting = FakeServer()..permissions = const ['assets.read', 'structure.read', 'stocktake.run'];
  final progress = {
    'expected': 500,
    'verified': 392,
    'remaining': 108,
    'locationDiscrepancies': 14,
    'conditionChanges': 0,
    'unexpected': 0,
    'unknown': 0,
    'percentComplete': 78.4,
  };
  Map<String, Object?> item(String outcome) => {
    'id': 'x',
    'assetId': 'asset-1',
    'tag': 'IT-0001',
    'name': 'Laptop 1',
    'code': 'IT-0001',
    'isExpected': true,
    'outcome': outcome,
    'expectedLocation': 'Reception',
    'foundLocation': 'Warehouse',
    'resolution': 'None',
  };
  counting.replies.addAll({
    'GET /api/stocktakes/s1': (_) => {'id': 's1', 'version': 3, 'name': 'December count', 'status': 'InProgress', 'progress': progress},
    'GET /api/stocktakes/s1/items': (_) => {
      'items': [item('WrongLocation')],
      'total': 1,
    },
    'POST /api/stocktakes/s1/counts': (_) => {'item': item('WrongLocation'), 'countedBefore': false, 'choices': [], 'progress': progress},
  });
  screenTest('a handheld scanner counts, says what is wrong and is ready for the next label', const StocktakeView('s1'), counting, (
    tester,
  ) async {
    expect(find.text('78.4%'), findsOneWidget);
    expect(find.text('14'), findsOneWidget);
    for (var i = 0; i < 2; i++) {
      await tester.enterText(find.byType(TextField), 'IT-0001');
      await tester.testTextInput.receiveAction(TextInputAction.go);
      await tester.pumpAndSettle();
      expect(find.text('IT-0001 belongs in Reception. Recorded here.'), findsOneWidget);
      expect(tester.widget<TextField>(find.byType(TextField)).controller!.text, '');
      expect(tester.widget<TextField>(find.byType(TextField)).focusNode!.hasFocus, true);
    }
    expect(counting.requests.where((r) => r.url.path.endsWith('/counts')).length, 2);
    expect(find.text('Approve'), findsNothing);
  });

  final scanning = FakeServer();
  scanning.replies['POST /api/assets/scan'] = (r) => switch (jsonDecode(r.body)['code']) {
    'SHARED' => {
      'matchedBy': 'SerialNumber',
      'assets': [scanning.asset(1), scanning.asset(2)],
    },
    _ => {'matchedBy': null, 'assets': <Object>[]},
  };
  screenTest('an unknown label is explained, and a shared serial number asks which asset', const ScanPage(), scanning, (tester) async {
    await tester.enterText(find.byType(TextField), 'NOPE');
    await tester.testTextInput.receiveAction(TextInputAction.go);
    await tester.pumpAndSettle();
    expect(find.textContaining('No asset matches "NOPE"'), findsOneWidget);
    await tester.enterText(find.byType(TextField), 'SHARED');
    await tester.testTextInput.receiveAction(TextInputAction.go);
    // The progress ring behind the question never settles.
    await tester.pump(const Duration(milliseconds: 500));
    await tester.pump(const Duration(milliseconds: 500));
    expect(find.text('Which asset?'), findsOneWidget);
    expect(find.text('IT-0002: Laptop 2'), findsOneWidget);
    await tester.tapAt(const Offset(5, 5));
    await tester.pumpAndSettle();
  });

  final starting = FakeServer()..permissions = const ['assets.read', 'assets.assign', 'structure.read'];
  Map<String, Object?> entry(int i, bool done) => {'id': 'e$i', 'position': i, 'description': 'Item $i', 'isDone': done};
  var done = 4;
  Map<String, Object?> checklist() => {
    'id': 'k1',
    'version': 1,
    'kind': 'Onboarding',
    'status': 'Open',
    'person': 'Sam',
    'title': 'Onboarding: Sam',
    'due': '2026-12-01',
    'isOverdue': true,
    'done': done,
    'total': 8,
  };
  starting.replies.addAll({
    'GET /api/checklists/search': (_) => {
      'items': [checklist()],
      'total': 1,
    },
    'GET /api/checklists/k1': (_) => {
      ...checklist(),
      'items': [for (var i = 0; i < 8; i++) entry(i, i < done)],
    },
    'POST /api/checklists/k1/items/e4/complete': (_) => {'ok': done = 5},
    'GET /api/kits': (_) => [
      {
        'id': 'kit1',
        'version': 2,
        'name': 'Office',
        'items': [
          {'description': 'Laptop'},
          {'description': 'Pass'},
        ],
      },
    ],
  });
  screenTest('a checklist is a row that opens its items, and ticks one', const ChecklistsPage(), starting, (tester) async {
    expect(find.text('4 / 8'), findsOneWidget);
    expect(find.text('Item 4'), findsNothing);
    await tester.tap(find.text('Onboarding: Sam'));
    await tester.pumpAndSettle();
    expect(tester.widget<FilledButton>(find.widgetWithText(FilledButton, 'Finish')).onPressed, isNull);
    await tester.tap(find.text('Item 4'));
    await tester.pumpAndSettle();
    expect(find.text('5 / 8'), findsOneWidget);
    await tester.tap(find.byTooltip('Close'));
    await tester.pumpAndSettle();
    expect(find.text('5 / 8'), findsOneWidget);
  });

  screenTest('equipment can be collected from someone who has left', const ChecklistsPage(), starting, (tester) async {
    starting.replies['GET /api/people'] = (r) => {
      'items': [
        if (r.url.queryParameters['includeInactive'] == 'true') {'id': 'p9', 'version': 1, 'name': 'Lee Gone', 'isActive': false},
      ],
      'total': 1,
    };
    await tester.tap(find.text('Collect equipment'));
    await tester.pumpAndSettle();
    expect(find.text('Lee Gone'), findsOneWidget);
    expect(find.text('inactive'), findsOneWidget);
    await tester.tap(find.text('Cancel'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Onboard someone'));
    await tester.pumpAndSettle();
    expect(find.text('Lee Gone'), findsNothing);
  });

  screenTest('checklists are filtered by type, and kits are one click away', const ChecklistsPage(), starting, (tester) async {
    await tester.tap(find.widgetWithText(InputChip, 'Type'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Return'));
    await tester.pumpAndSettle();
    expect(starting.requests.lastWhere((r) => r.url.path == '/api/checklists/search').url.queryParameters['kind'], 'Return');
    await tester.tap(find.text('Kits'));
    await tester.pumpAndSettle();
    expect(find.text('Laptop, Pass'), findsOneWidget);
  });

  final lending = FakeServer()..assetCount = 0;
  Map<String, Object?> loan(int i, String status, {bool overdue = false}) => {
    'id': 'l$i',
    'version': 3,
    'status': status,
    'isOverdue': overdue,
    'assetId': 'asset-$i',
    'assetTag': 'IT-$i',
    'assetName': 'Camera $i',
    'person': 'Person $i',
    'from': '2026-12-01',
    'due': '2026-12-20',
  };
  lending.replies.addAll({
    'GET /api/loans': (r) => {
      'items': r.url.queryParameters['assetId'] == 'asset-2'
          ? <Object>[]
          : [loan(1, 'OnLoan', overdue: true), if (r.url.queryParameters['assetId'] == null) loan(2, 'Reserved')],
      'total': r.url.queryParameters['assetId'] == 'asset-2'
          ? 0
          : r.url.queryParameters['assetId'] == null
          ? 2
          : 1,
    },
    'GET /api/loans/l1': (_) => loan(1, 'OnLoan', overdue: true),
    'POST /api/assets/scan': (r) {
      final code = jsonDecode(r.body)['code'];
      final hit = {'IT-1': 1, 'IT-2': 2}[code];
      return {
        'matchedBy': 'Tag',
        'assets': [
          if (hit != null) {...lending.asset(hit), 'tag': code},
        ],
      };
    },
  });
  Map<String, String> asked() => lending.requests.lastWhere((r) => r.url.path == '/api/loans').url.queryParameters;
  Future<void> scan(WidgetTester tester, String code) async {
    await tester.enterText(find.byType(TextField), code);
    await tester.testTextInput.receiveAction(TextInputAction.done);
    await tester.pumpAndSettle();
  }

  screenTest('loans are rows; scanning one opens it ready to return, without returning it', const LoansPage(), lending, (tester) async {
    expect(tester.widget<TextField>(find.byType(TextField)).focusNode!.hasFocus, true);
    expect(find.widgetWithText(TextButton, 'Return'), findsOneWidget);
    expect(find.widgetWithText(TextButton, 'Hand over'), findsOneWidget);
    await tester.tap(find.text('Overdue').first);
    await tester.pumpAndSettle();
    expect(asked()['show'], 'overdue');
    await scan(tester, 'IT-1');
    expect(find.widgetWithText(FilledButton, 'Return'), findsOneWidget);
    expect(lending.requests.where((r) => r.url.path.endsWith('/return')), isEmpty);
  });

  screenTest('an asset that is not on loan says so, and a name is searched for', const LoansPage(), lending, (tester) async {
    await scan(tester, 'IT-2');
    expect(find.text('IT-2 is not on loan.'), findsOneWidget);
    expect(asked()['search'], 'IT-2');
    await scan(tester, 'person 1');
    expect(asked()['search'], 'person 1');
  });

  lending.replies['POST /api/loans/l1/return'] = (_) => loan(1, 'Returned');
  screenTest('a loan is returned from its row', const LoansPage(), lending, (tester) async {
    await tester.tap(find.widgetWithText(TextButton, 'Return'));
    await tester.pumpAndSettle();
    await tester.tap(find.descendant(of: find.byType(AlertDialog), matching: find.widgetWithText(FilledButton, 'Return')));
    await tester.pumpAndSettle();
    expect(lending.requests.singleWhere((r) => r.url.path == '/api/loans/l1/return').headers['if-match'], '"3"');
  });

  final fixing = FakeServer()..permissions = const ['assets.read', 'structure.read', 'maintenance.write'];
  Map<String, Object?> job(String status) => {
    'id': 'j1',
    'version': 4,
    'assetId': 'asset-1',
    'assetTag': 'IT-1',
    'assetName': 'Van',
    'kind': 'Repair',
    'status': status,
    'title': 'Flat tyre',
    'supplier': 'Harbour Tools',
    'openedAt': '2026-12-01T00:00:00Z',
  };
  final plan = {
    'id': 'p1',
    'version': 2,
    'assetId': 'asset-1',
    'assetTag': 'IT-1',
    'assetName': 'Van',
    'kind': 'Service',
    'name': 'Oil change',
    'nextDue': '2026-12-01',
    'isOverdue': true,
    'intervalMonths': 6,
    'isActive': true,
  };
  Object page(Object item) => {
    'items': [item],
    'total': 1,
  };
  fixing.replies.addAll({
    'GET /api/maintenance/jobs': (_) => page(job('Open')),
    'GET /api/maintenance/jobs/j1': (_) => job('Open'),
    'GET /api/maintenance/plans': (_) => page(plan),
  });
  screenTest('maintenance work and plans are filtered tables', const MaintenancePage(), fixing, (tester) async {
    Map<String, String> asked(String what) => fixing.requests.lastWhere((r) => r.url.path == '/api/maintenance/$what').url.queryParameters;
    expect(asked('jobs')['status'], 'Open');
    expect(find.widgetWithText(TextButton, 'Finish'), findsOneWidget);
    await tester.tap(find.widgetWithText(ChoiceChip, 'All'));
    await tester.pumpAndSettle();
    expect(asked('jobs').containsKey('status'), false);
    await tester.tap(find.text('Flat tyre'));
    await tester.pumpAndSettle();
    expect(find.text('Cancel work'), findsOneWidget);
    await tester.tap(find.byTooltip('Close'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Plans'));
    await tester.pumpAndSettle();
    expect(find.text('Every 6 months'), findsOneWidget);
    await tester.tap(find.widgetWithText(FilterChip, 'Overdue'));
    await tester.pumpAndSettle();
    expect(asked('plans')['overdue'], 'true');
  });

  for (final (name, screen, server) in [
    ('Loans', const LoansPage() as Widget, lending),
    ('Checklists', const ChecklistsPage(), starting),
    ('Maintenance', const MaintenancePage(), fixing),
  ]) {
    screenTest(
      '$name fits a phone with large text',
      screen,
      server,
      (tester) async {
        expect(find.byType(CompactRow), findsWidgets);
        expect(tester.takeException(), isNull);
      },
      size: const Size(360, 740),
      text: 1.6,
    );
  }

  screenTest('the open loan follows a change made from its row', const LoansPage(), lending, (tester) async {
    tester.view.physicalSize = const Size(1500, 1000); // wide enough for the side panel
    var status = 'Reserved';
    lending.replies['GET /api/loans/l2'] = (_) => loan(2, status);
    lending.replies['POST /api/loans/l2/lend'] = (_) => loan(2, status = 'OnLoan');
    await tester.pumpAndSettle();
    await tester.tap(find.text('Camera 2'));
    await tester.pumpAndSettle();
    expect(find.widgetWithText(FilledButton, 'Hand over'), findsOneWidget);
    await tester.tap(find.widgetWithText(TextButton, 'Hand over'));
    await tester.pumpAndSettle();
    final dialog = find.byType(AlertDialog);
    if (dialog.evaluate().isNotEmpty) {
      await tester.tap(find.descendant(of: dialog, matching: find.byType(FilledButton)));
      await tester.pumpAndSettle();
    }
    expect(status, 'OnLoan');
    expect(find.widgetWithText(FilledButton, 'Return'), findsOneWidget);

    // Typing a search leaves the panel alone.
    int asks() => lending.requests.where((r) => r.url.path == '/api/loans/l2').length;
    final before = asks();
    await tester.enterText(find.byType(TextField), 'camera');
    await tester.pumpAndSettle(const Duration(milliseconds: 300));
    expect(asks(), before);
  });
}
