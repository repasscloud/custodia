import 'dart:convert';
import 'dart:io';

import 'package:custodia/data/api.dart';
import 'package:custodia/data/local.dart';
import 'package:custodia/ui/common.dart';
import 'package:custodia/ui/import_page.dart';
import 'package:custodia/ui/move_page.dart';
import 'package:file_selector/file_selector.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart' hide Page;
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';

final png = base64Decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==');

void main() {
  late Directory folder;
  late Uint8List backup;
  late String first, second, later;

  /// Two assets. The first has two photos, and the one added later is its main photo.
  setUp(() async {
    folder = Directory.systemTemp.createTempSync('custodia-move');
    final register = LocalServer.open('${folder.path}/source.db'), api = ApiClient(Uri.parse('http://localhost'), client: register);
    final category = (await api.get('/api/categories') as List).first['id'], status = (await api.get('/api/statuses') as List).first['id'];
    final field = await api.post('/api/custom-fields', {'name': 'Colour', 'type': 'Text'});
    Future<String> asset(String tag) async => (await api.post('/api/assets', {
      'tag': tag,
      'name': 'Laptop',
      'categoryId': category,
      'statusId': status,
      'fields': {field['id']: 'Red'},
    }))['id'];
    first = await asset('IT-1');
    second = await asset('IT-2');
    Future<Json> photo(String id, String name) async =>
        await api.upload('/api/assets/$id/attachments', files: {'file': (name, png)}, fields: {'kind': 'Photo', 'caption': 'Front'})
            as Json;
    await photo(first, 'old.png');
    later = (await photo(first, 'main.png'))['id'];
    await photo(second, 'other.png');
    await api.post('/api/attachments/$later/main', const <String, Object?>{}, 1);
    await api.post('/api/assets/bulk', {
      'assets': [
        {'id': second, 'version': 1},
      ],
      'archived': true,
    });
    backup = register.backup();
    register.close();
  });
  tearDown(() => folder.deleteSync(recursive: true));

  test('a backup is read beside the register in use, and its copy is deleted afterwards', () {
    final path = '${folder.path}/copy.move', copy = LocalServer.openBackup(path, backup);
    final sent = jsonDecode(jsonEncode(copy.toMove())) as Json, assets = (sent['assets'] as List).cast<Json>();
    expect({for (final a in assets) a['asset']['tag']: a['isArchived']}, {'IT-1': false, 'IT-2': true});
    expect((assets.first['asset']['fields'] as Json).values, ['Red']);
    expect((sent['fields'] as List).single, containsPair('isActive', true));
    expect({for (final f in copy.files()) f['fileName']: f['isMain']}, {'main.png': true, 'old.png': false, 'other.png': false});
    copy.close();
    expect(folder.listSync().where((f) => f.path.contains('copy.move')), isEmpty);
    expect(() => LocalServer.openBackup(path, utf8.encode('not a register')), throwsA(isA<ApiError>()));
    expect(File(path).existsSync(), isFalse);
  });

  /// Shows the page and gives real time to the file and database work behind it.
  Future<void> show(WidgetTester tester, FakeServer server, Future<void> Function(Future<void> Function() settle) body) async {
    tester.view
      ..physicalSize = const Size(1100, 1400)
      ..devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    final session = sessionFor(server, signedIn, const Duration(days: 1), () async => Directory('${folder.path}/app'));
    await session.start();
    await tester.pumpWidget(
      SessionScope(
        session: session,
        child: MaterialApp(
          home: Scaffold(
            body: MovePage(
              close: () {},
              pickFile: () async => XFile.fromData(backup, name: 'a.custodia'),
            ),
          ),
        ),
      ),
    );
    await body(() async {
      for (var i = 0; i < 8; i++) {
        await tester.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 20)));
        await tester.pump(const Duration(milliseconds: 50));
      }
    });
    await tester.pumpWidget(const SizedBox());
    session.dispose();
  }

  FakeServer serverWith(List<Json> problems) {
    Json reply(bool done) => {
      'importId': done ? 'i1' : null,
      'moved': 2 - problems.length,
      'alreadyHere': 0,
      'problems': problems,
      'willCreate': ['Custom field: Colour'],
    };
    return FakeServer()
      ..permissions = const ['assets.read', 'structure.read', 'structure.write', 'assets.import']
      ..replies['POST /api/imports/register'] = ((r) => reply(!r.url.queryParameters.containsKey('check')))
      ..replies.addAll({
        for (final id in [first, second])
          'POST /api/assets/$id/attachments': (r) => {
            'id': 'server-${RegExp('filename="([^"]+)"').firstMatch(latin1.decode(r.bodyBytes))![1]}',
            'version': 1,
          },
      });
  }

  Iterable<String> uploads(FakeServer server) => server.requests
      .where((r) => r.url.path.endsWith('/attachments'))
      .map((r) => RegExp('filename="([^"]+)"').firstMatch(latin1.decode(r.bodyBytes))![1]!);

  Iterable<String> mains(FakeServer server) => server.requests.where((r) => r.url.path.endsWith('/main')).map((r) => r.url.path);

  testWidgets('a register is checked, moved, and its photos follow with the main one first', (tester) async {
    final server = serverWith(const []);
    await show(tester, server, (settle) async {
      await tester.tap(find.text('Choose a backup'));
      await settle();
      expect(find.text('Custom field: Colour'), findsOneWidget);
      expect(uploads(server), isEmpty);
      await tester.tap(find.text('Move 2 assets'));
      await settle();
      expect(find.text('Move finished'), findsOneWidget);
      expect(find.textContaining('3 of 3 photos'), findsOneWidget);
    });
    expect(uploads(server), ['main.png', 'old.png', 'other.png']);
    expect(mains(server), ['/api/attachments/server-main.png/main']);
    expect(server.requests.firstWhere((r) => r.url.path.endsWith('/attachments')).url.path, '/api/assets/$first/attachments');
    expect(Directory('${folder.path}/app').listSync(), isEmpty); // the copy is gone
  }, variant: TargetPlatformVariant.only(TargetPlatform.macOS));

  testWidgets('assets with problems must be left out first, and their photos stay behind', (tester) async {
    final server = serverWith([
      {'id': first, 'tag': 'IT-1', 'message': 'Another asset already has this tag.'},
    ]);
    await show(tester, server, (settle) async {
      await tester.tap(find.text('Choose a backup'));
      await settle();
      expect(find.text('IT-1: Another asset already has this tag.'), findsOneWidget);
      final move = find.widgetWithText(FilledButton, 'Move 1 assets');
      expect(tester.widget<FilledButton>(move).onPressed, isNull);
      await tester.tap(find.byType(Switch));
      await tester.pump();
      await tester.tap(move);
      await settle();
    });
    expect(uploads(server), ['other.png']);
    final sent = jsonDecode(server.requests.lastWhere((r) => r.url.path == '/api/imports/register').body);
    expect(sent['leaveOutProblems'], true);
  }, variant: TargetPlatformVariant.only(TargetPlatform.macOS));

  testWidgets('when the server goes away, the rest of the photos can be sent again', (tester) async {
    final server = serverWith(const []);
    var full = true;
    server.replies['POST /api/assets/$first/attachments'] = (_) =>
        full ? FakeServer.refuse(409, 'seats_full', 'All seats are in use.') : {'id': 'x', 'version': 2};
    await show(tester, server, (settle) async {
      await tester.tap(find.text('Choose a backup'));
      await settle();
      await tester.tap(find.text('Move 2 assets'));
      await settle();
      expect(find.text('Some files were not sent'), findsOneWidget);
      expect(find.textContaining('0 of 3 photos'), findsOneWidget);
      expect(uploads(server), ['main.png']); // the others would have failed too
      full = false;
      await tester.tap(find.text('Try these again'));
      await settle();
      expect(find.textContaining('3 of 3 photos'), findsOneWidget);
    });
    // It was changed on the server meanwhile, and only the server knows whether somebody chose another.
    final main = server.requests.singleWhere((r) => r.url.path == '/api/attachments/x/main');
    expect((main.url.query, main.headers['If-Match']), ('unlessChosen=true', '"2"'));
  }, variant: TargetPlatformVariant.only(TargetPlatform.macOS));

  testWidgets('another backup can be chosen after the first', (tester) async {
    final server = serverWith(const []);
    await show(tester, server, (settle) async {
      for (var i = 0; i < 2; i++) {
        await tester.tap(find.text('Choose a backup'));
        await settle();
        expect(find.text('Move 2 assets'), findsOneWidget);
        if (i == 0) await tester.tap(find.text('Choose another register'));
        await tester.pump();
      }
      await tester.tap(find.text('Move 2 assets'));
      await settle();
      expect(find.textContaining('3 of 3 photos'), findsOneWidget);
    });
  }, variant: TargetPlatformVariant.only(TargetPlatform.macOS));

  testWidgets('a computer without a register says so, and none is created', (tester) async {
    await show(tester, serverWith(const []), (settle) async {
      await tester.tap(find.text('Use the register on this computer'));
      await settle();
      expect(find.textContaining('There is no register on this computer'), findsOneWidget);
    });
    expect(Directory('${folder.path}/app').listSync(), isEmpty);
  }, variant: TargetPlatformVariant.only(TargetPlatform.macOS));

  for (final (name, permissions, shown) in [
    ('offered', const ['assets.read', 'structure.read', 'structure.write', 'assets.import'], findsOneWidget),
    ('not offered without the right to add places', const ['assets.read', 'structure.read', 'assets.import'], findsNothing),
  ]) {
    testWidgets('moving a register is $name', (tester) async {
      final session = sessionFor(FakeServer()..permissions = permissions, signedIn);
      await session.start();
      await tester.pumpWidget(
        SessionScope(
          session: session,
          child: const MaterialApp(home: Scaffold(body: ImportPage())),
        ),
      );
      await tester.pumpAndSettle();
      expect(find.text('Move a register'), shown);
      await tester.pumpWidget(const SizedBox());
      session.dispose();
    }, variant: TargetPlatformVariant.only(TargetPlatform.macOS));
  }
}
