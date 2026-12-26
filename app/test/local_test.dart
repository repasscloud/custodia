import 'dart:convert';
import 'dart:io';

import 'package:custodia/data/api.dart';
import 'package:custodia/data/assets.dart';
import 'package:custodia/data/field_values.dart';
import 'package:custodia/data/local.dart';
import 'package:custodia/data/models.dart';
import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:sqlite3/sqlite3.dart' show sqlite3;

import 'fakes.dart';

final png = base64Decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==');

void main() {
  late Directory folder;
  late LocalServer register;
  late ApiClient api;
  late RemoteAssets assets;
  late String computers, available;

  Future<String> idOf(String list, String name) async =>
      (await api.get('/api/$list') as List).cast<Json>().firstWhere((n) => n['name'] == name)['id'];
  Future<Json> add(String list, Json body) async => await api.post('/api/$list', body) as Json;
  Json input(String tag, [Json more = const {}]) => {'tag': tag, 'name': 'Laptop', 'categoryId': computers, 'statusId': available, ...more};
  Matcher fails(String code, [String? field]) =>
      throwsA(isA<ApiError>().having((e) => e.code, 'code', code).having((e) => e.field, 'field', field ?? anything));

  setUp(() async {
    folder = Directory.systemTemp.createTempSync('custodia-test');
    register = LocalServer.open('${folder.path}/custodia.db');
    api = ApiClient(Uri.parse('http://localhost'), client: register);
    assets = RemoteAssets(api);
    computers = await idOf('categories', 'Computers');
    available = await idOf('statuses', 'Available');
  });
  tearDown(() {
    register.close();
    folder.deleteSync(recursive: true);
  });

  test('an asset is kept with its details and history after closing and opening', () async {
    final id = await assets.create(
      input('IT-1', {'serialNumber': 'SN9', 'purchasePrice': 1299.95, 'currency': 'aud', 'warrantyExpiry': '2030-01-31'}),
    );
    await assets.update(id, 1, input('IT-1', {'name': 'Laptop two', 'serialNumber': 'SN9'}));
    register.close();
    register = LocalServer.open('${folder.path}/custodia.db');
    assets = RemoteAssets(api = ApiClient(Uri.parse('http://localhost'), client: register));
    final kept = await assets.get(id);
    expect((kept.row.name, kept.row.serialNumber, kept.row.version), ('Laptop two', 'SN9', 2));
    final history = await assets.history(id);
    expect(history.map((h) => h.action), ['updated', 'created']);
    expect((jsonDecode(history.first.changes!) as Json)['Name'], ['Laptop', 'Laptop two']);
  });

  test('repeated tags, old versions and wrong values are refused and change nothing', () async {
    final id = await assets.create(input('IT-1'));
    await expectLater(assets.create(input(' it-1 ')), fails('duplicate', 'Tag'));
    await assets.update(id, 1, input('IT-1', {'name': 'New name'}));
    await expectLater(assets.update(id, 1, input('IT-1', {'name': 'Late edit'})), fails('conflict'));
    await expectLater(assets.create(input('IT-2', {'name': ''})), fails('invalid', 'Name'));
    await expectLater(assets.create(input('IT-2', {'purchaseDate': '2026-02-30'})), fails('invalid'));
    await expectLater(assets.create(input('IT-2', {'purchasePrice': 5})), fails('invalid', 'Currency'));
    await expectLater(assets.create(input('IT-2', {'locationId': 'nowhere'})), fails('in_use'));
    await expectLater(assets.create(input('IT-2', {'parentId': 'nothing'})), fails('in_use'));
    expect((await assets.search(const AssetFilter())).items.single.name, 'New name');
  });

  test('search needs every word and a place includes the places inside it', () async {
    final site = await add('locations', {'name': 'Adelaide', 'kind': 'Site'});
    final room = await add('locations', {'name': 'Room 1', 'kind': 'Room', 'parentId': site['id']});
    await assets.create(input('IT-1', {'manufacturer': 'Dell', 'locationId': room['id']}));
    await assets.create(input('IT-2', {'manufacturer': 'Dell'}));
    await assets.create(input('IT-3', {'name': '100% Ünique_'}));
    Future<List<String>> found(AssetFilter f) async => [for (final a in (await assets.search(f)).items) a.tag];
    expect(await found(const AssetFilter(search: 'dell room')), ['IT-1']);
    expect(await found(AssetFilter(locationId: site['id'])), ['IT-1']);
    expect(await found(const AssetFilter(search: '%')), ['IT-3']);
    expect(await found(const AssetFilter(search: 'ünique_')), ['IT-3']);
    expect(await found(const AssetFilter(sort: 'name', descending: true)), hasLength(3));
    await expectLater(
      api.put('/api/locations/${site['id']}', {'name': 'Adelaide', 'kind': 'Site', 'parentId': room['id']}, 1),
      fails('invalid', 'ParentId'),
    );
    await expectLater(api.delete('/api/locations/${site['id']}', 1), fails('in_use'));
  });

  test('assigning and returning move the status, and a retired asset cannot be assigned', () async {
    final person = await add('people', {'name': 'Robin Smith'});
    final id = await assets.create(input('IT-1'));
    await assets.assign((await assets.get(id)).row, person['id'], null);
    var row = (await assets.get(id)).row;
    expect((row.status, row.custodian), ('Assigned', 'Robin Smith'));
    await assets.giveBack(row, null, 'Left');
    row = (await assets.get(id)).row;
    expect((row.status, row.custodianId), ('Available', null));
    await assets.changeStatus(row, await idOf('statuses', 'Retired'), null);
    await expectLater(assets.assign((await assets.get(id)).row, person['id'], null), fails('invalid'));
  });

  test('custom fields follow their category, type and uniqueness', () async {
    final mac = await add('custom-fields', {'name': 'MAC', 'type': 'Text', 'categoryId': computers, 'isUnique': true, 'isRequired': true});
    final chair = await idOf('categories', 'Furniture');
    await expectLater(assets.create(input('IT-1')), fails('invalid'));
    final id = await assets.create(
      input('IT-1', {
        'fields': {mac['id']: 'aa:bb'},
      }),
    );
    await expectLater(
      assets.create(
        input('IT-2', {
          'fields': {mac['id']: 'AA:BB'},
        }),
      ),
      fails('duplicate'),
    );
    await expectLater(
      assets.create(
        input('F-1', {
          'categoryId': chair,
          'fields': {mac['id']: 'x'},
        }),
      ),
      fails('invalid'),
    );
    await assets.create(input('F-1', {'categoryId': chair}));
    expect((await assets.search(const AssetFilter(search: 'AA:B'))).items.single.id, id);
    await assets.update(id, 1, input('IT-1', {'name': 'Fields left alone'}));
    expect(((await api.get('/api/assets/$id')) as Json)['fields'], hasLength(1));
  });

  test('a bulk change saves every asset or none', () async {
    for (final tag in ['A', 'B']) {
      await assets.create(input(tag));
    }
    final rows = (await assets.search(const AssetFilter())).items;
    await assets.update(rows[1].id, 1, input('B', {'name': 'Changed meanwhile'}));
    await expectLater(assets.editMany(rows, {'archived': true}), fails('conflict'));
    expect((await assets.search(const AssetFilter())).total, 2);
    await assets.editMany((await assets.search(const AssetFilter())).items, {'archived': true});
    expect((await assets.search(const AssetFilter())).total, 0);
    expect((await assets.search(const AssetFilter(archived: true))).total, 2);
  });

  test('photos are kept once, come back unchanged, and other files are refused', () async {
    final id = await assets.create(input('IT-1')), path = '/api/assets/$id/attachments';
    for (var again = 0; again < 2; again++) {
      await api.upload(path, files: {'file': (r'C:\x\photo.png', png)}, fields: {'kind': 'Photo', 'uploadId': 'one'});
    }
    final kept = listOf(await api.get(path), Attachment.new).single;
    expect(kept.fileName, 'photo.png');
    expect(await api.raw('GET', '/api/attachments/${kept.id}/content'), png);
    await expectLater(
      api.upload(path, files: {'file': ('photo.png', utf8.encode('<script>'))}, fields: {'kind': 'Photo'}),
      fails('invalid'),
    );
    await api.delete('/api/attachments/${kept.id}', kept.version);
    expect(await api.get(path), isEmpty);
  });

  test('the first photo is the main one until another is chosen, and small copies are kept', () async {
    final id = await assets.create(input('IT-1')), path = '/api/assets/$id/attachments';
    Future<String?> main() async => (await assets.search(const AssetFilter())).items.single.photoId;
    Future<Attachment> add(String name, List<int> bytes, [String kind = 'Photo']) async =>
        Attachment(await api.upload(path, files: {'file': (name, Uint8List.fromList(bytes))}, fields: {'kind': kind}));
    final pdf = await add('a.pdf', utf8.encode('%PDF-1.7'));
    expect(await main(), isNull);
    final first = await add('1.png', png), second = await add('2.png', png);
    expect(await main(), first.id);
    await api.post('/api/attachments/${second.id}/main', null, 1);
    expect(await main(), second.id);
    await expectLater(api.post('/api/attachments/${pdf.id}/main', null, 1), fails('invalid'));
    expect((await assets.history(id)).first.action, 'main_photo_chosen');
    final small = await register.thumbnail(second.id);
    expect(small.sublist(1, 4), utf8.encode('PNG'));
    expect(await register.thumbnail(second.id), small);
    await api.delete('/api/attachments/${second.id}', 1);
    expect(await main(), first.id);
    await expectLater(register.thumbnail(second.id), throwsA(isA<ApiError>()));
  });

  test('a register from the first version is upgraded with its photos', () async {
    final id = await assets.create(input('IT-1'));
    await api.upload('/api/assets/$id/attachments', files: {'file': ('p.png', png)}, fields: {'kind': 'Photo'});
    register.close();
    sqlite3.open('${folder.path}/custodia.db')
      ..execute('DROP TABLE thumbnails; ALTER TABLE assets DROP COLUMN mainPhotoId; PRAGMA user_version = 1')
      ..close();
    register = LocalServer.open('${folder.path}/custodia.db');
    assets = RemoteAssets(ApiClient(Uri.parse('http://localhost'), client: register));
    final row = (await assets.search(const AssetFilter())).items.single;
    expect(row.tag, 'IT-1');
    expect(row.photoId, isNotNull);
    expect(await register.thumbnail(row.photoId!), isNotEmpty);
  });

  test('scanning finds a printed label link, a tag and a serial number', () async {
    final id = await assets.create(input('IT-1', {'serialNumber': 'SN9'}));
    expect((await assets.scan('https://assets.example.com/a/${id.replaceAll('-', '')}')).matchedBy, 'Label');
    expect((await assets.scan('it-1')).assets.single.id, id);
    expect((await assets.scan('sn9')).matchedBy, 'SerialNumber');
    expect((await assets.scan('nothing')).assets, isEmpty);
  });

  test('a backup restores everything, and the replaced register is kept', () async {
    final id = await assets.create(input('IT-1'));
    await api.upload('/api/assets/$id/attachments', files: {'file': ('p.png', png)}, fields: {'kind': 'Photo'});
    final backup = register.backup();
    await assets.create(input('IT-2'));
    final previous = register.restore(backup);
    expect((await assets.search(const AssetFilter())).items.map((a) => a.tag), ['IT-1']);
    expect(await api.get('/api/assets/$id/attachments'), hasLength(1));
    final old = LocalServer.open(previous);
    final oldAssets = RemoteAssets(ApiClient(Uri.parse('http://localhost'), client: old));
    expect((await oldAssets.search(const AssetFilter())).total, 2);
    old.close();
    await assets.create(input('IT-3')); // still writable afterwards
  });

  test('a damaged, foreign or newer file is refused and the register is untouched', () async {
    await assets.create(input('IT-1'));
    final good = register.backup(), damaged = Uint8List.fromList(good)..fillRange(4096, good.length, 7);
    final foreign = sqlite3.open('${folder.path}/other.db')
      ..execute('CREATE TABLE t(x)')
      ..close();
    expect(foreign, isNotNull);
    final newer = File('${folder.path}/newer.db')..writeAsBytesSync(good);
    sqlite3.open(newer.path)
      ..execute('PRAGMA user_version = 99')
      ..close();
    for (final bytes in [
      damaged,
      utf8.encode('not a database'),
      Uint8List(0),
      File('${folder.path}/other.db').readAsBytesSync(),
      newer.readAsBytesSync(),
    ]) {
      expect(() => register.restore(bytes), throwsA(isA<ApiError>()));
    }
    expect((await assets.search(const AssetFilter())).total, 1);
    expect(folder.listSync().where((f) => f.path.contains('.restore') || f.path.contains('.backup')), isEmpty);
  });

  test('the spreadsheet export quotes text and disarms formulas', () async {
    await assets.create(input('IT-1', {'name': '=1+1, "x"', 'purchasePrice': 12.5, 'currency': 'AUD'}));
    final lines = utf8.decode(register.exportCsv()).split('\r\n');
    expect(lines.first, contains('"Asset tag","Name","Category"'));
    expect(lines[1], startsWith('"IT-1","\'=1+1, ""x""","Computers","Available"'));
    expect(lines[1], contains('"12.5","AUD"'));
  });

  test('server features say so', () async => expectLater(api.get('/api/loans'), fails('not_available')));

  test('custom field text follows the same rules as the server', () {
    CustomField of(String type) => CustomField({
      'id': 'f',
      'version': 1,
      'name': 'F',
      'type': type,
      'categoryId': null,
      'options': ['Red', 'Blue'],
      'isRequired': false,
      'isUnique': false,
      'isActive': true,
    });
    for (final (type, text, kept) in [
      ('Integer', '007', '7'), ('Decimal', '-01.50', '-1.5'), ('Decimal', '-0.0', '0'), ('Currency', '12.50 aud', '12.5 AUD'), //
      ('Date', '2028-02-29', '2028-02-29'),
      ('DateTime', '2026-12-31T09:00:00+10:30', '2026-12-30T22:30:00Z'),
      ('Checkbox', 'TRUE', 'true'), //
      ('Select', 'red', 'Red'),
      ('MultiSelect', 'blue; red', 'Red; Blue'),
      ('Url', 'https://example.com/a', 'https://example.com/a'),
      ('Text', ' x ', 'x'),
    ]) {
      expect(parseFieldValue(of(type), text), kept, reason: '$type $text');
    }
    for (final (type, text) in [
      ('Integer', '1.5'), ('Integer', '0x10'), ('Decimal', '1,5'), ('Currency', '12'), ('Date', '2027-02-29'), ('Date', '31/12/2026'), //
      ('DateTime', '2026-12-31T09:00:00'), ('Checkbox', 'yes'), ('Select', 'Green'), ('MultiSelect', ';'), ('Url', 'javascript:alert(1)'),
    ]) {
      expect(() => parseFieldValue(of(type), text), throwsA(isA<ApiError>()), reason: '$type $text');
    }
  });

  testWidgets('starts without a server, shows only what works there, and opens again next time', (tester) async {
    tester.view
      ..physicalSize = const Size(1400, 1000)
      ..devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    final vault = MemoryVault(), home = Directory('${folder.path}/app');
    Session open() => Session(vault, newClient: () => throw StateError('nothing may be sent'), localFolder: () async => home);
    final first = open();
    await tester.runAsync(first.start);
    await tester.pumpWidget(CustodiaApp(session: first));
    await tester.runAsync(() async {
      await tester.tap(find.text('Use on this computer only, without a server'));
      await Future<void>.delayed(const Duration(milliseconds: 500));
    });
    await tester.pumpAndSettle();
    expect(find.text('Backup'), findsOneWidget);
    for (final hidden in ['Loans', 'Stocktakes', 'Checklists', 'Maintenance', 'Reports', 'Import', 'Users and seats']) {
      expect(find.text(hidden), findsNothing, reason: hidden);
    }
    await tester.pumpWidget(const SizedBox());
    first.dispose();
    final second = open();
    await tester.runAsync(second.start);
    expect((second.stage, second.isLocal), (Stage.ready, true));
    second.dispose();
  }, variant: TargetPlatformVariant.only(TargetPlatform.macOS));

  testWidgets('a photo kept on this computer is shown on its asset', (tester) async {
    tester.view
      ..physicalSize = const Size(1400, 1600)
      ..devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    final session = Session(MemoryVault(), localFolder: () async => Directory('${folder.path}/app'));
    await tester.runAsync(() async {
      await session.openLocal();
      final lookups = session.lookups;
      final id = await session.assets.create({
        'tag': 'IT-1',
        'name': 'Laptop',
        'categoryId': lookups.categories.first.id,
        'statusId': lookups.statuses.first.id,
      });
      await session.api.upload('/api/assets/$id/attachments', files: {'file': ('p.png', png)}, fields: {'kind': 'Photo'});
    });
    Future<void> settle() async {
      for (var i = 0; i < 10; i++) {
        await tester.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 20)));
        await tester.pump(const Duration(milliseconds: 100));
      }
    }

    await tester.pumpWidget(CustodiaApp(session: session));
    await tester.tap(find.text('Assets').first);
    await settle();
    await tester.tap(find.text('IT-1'));
    await settle();
    expect(find.textContaining('needs a Custodia server'), findsNothing);
    expect(find.byType(Image), findsNWidgets(4)); // the logo, then in the list, at the top of the asset and among its photos
    expect(find.text('Main'), findsOneWidget);
    expect(find.byIcon(Icons.broken_image_outlined), findsNothing);
    expect(find.text('Lend'), findsNothing);
    await tester.pumpWidget(const SizedBox());
    session.dispose();
  }, variant: TargetPlatformVariant.only(TargetPlatform.macOS));
}
