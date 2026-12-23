import 'dart:convert';
import 'dart:io';

import 'package:custodia/data/api.dart';
import 'package:custodia/data/assets.dart';
import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:flutter/material.dart' hide Page;
import 'package:flutter_test/flutter_test.dart';
import 'package:integration_test/integration_test.dart';

import '../test/fakes.dart';

const password = String.fromEnvironment('CUSTODIA_PASSWORD');
const address = String.fromEnvironment('CUSTODIA_SERVER', defaultValue: 'http://localhost:8080');

/// Drives the real desktop app with a register on this computer, then moves its export into the demo server.
void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();

  testWidgets('a standalone register works in the real app and can move to a server', (tester) async {
    tester.view.physicalSize = const Size(1440, 900) * tester.view.devicePixelRatio;
    addTearDown(tester.view.reset);
    final folder = Directory.systemTemp.createTempSync('custodia-standalone');
    addTearDown(() => folder.deleteSync(recursive: true));
    Future<void> settle([int milliseconds = 1200]) async {
      for (var i = 0; i < milliseconds ~/ 100; i++) {
        await tester.pump(const Duration(milliseconds: 100));
      }
    }

    final session = Session(MemoryVault(), localFolder: () async => folder)..start();
    await tester.pumpWidget(CustodiaApp(session: session));
    await settle();
    await tester.tap(find.text('Use on this computer only, without a server'));
    await settle(2000);
    expect((session.stage, session.isLocal), (Stage.ready, true));

    await tester.tap(find.text('Assets').first);
    await settle();
    final tag = 'LOCAL-${DateTime.now().millisecondsSinceEpoch}';
    await tester.tap(find.widgetWithText(FilledButton, 'Add asset'));
    await settle();
    await tester.enterText(find.widgetWithText(TextFormField, 'Asset tag'), tag);
    await tester.enterText(find.widgetWithText(TextFormField, 'Name'), 'Kept on this computer');
    await tester.tap(find.descendant(of: find.byType(Dialog), matching: find.widgetWithText(InputDecorator, 'Category')));
    await settle();
    await tester.tap(find.descendant(of: find.byType(AlertDialog), matching: find.byType(ListTile)).first);
    await settle();
    await tester.tap(find.descendant(of: find.byType(Dialog), matching: find.widgetWithText(FilledButton, 'Add asset')));
    await settle(2000);
    expect(find.byType(Dialog), findsNothing);

    // A photo shows from the local file, with no network address.
    final asset = (await session.assets.search(const AssetFilter())).items.single;
    final photo = base64Decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==');
    await session.api.upload('/api/assets/${asset.id}/attachments', files: {'file': ('p.png', photo)}, fields: {'kind': 'Photo'});
    if (find.byTooltip('Close').evaluate().isNotEmpty) await tester.tap(find.byTooltip('Close')); // a new asset opens by itself
    await settle();
    await tester.tap(find.text(tag).first);
    await settle(2500);
    expect(find.text('Photos and documents'), findsOneWidget);
    expect(find.textContaining('needs a Custodia server'), findsNothing);
    await tester.scrollUntilVisible(
      find.byType(Image),
      200,
      scrollable: find.ancestor(of: find.text('Photos and documents'), matching: find.byType(Scrollable)).first,
    );
    expect(find.byIcon(Icons.broken_image_outlined), findsNothing);
    expect(find.text('Lend'), findsNothing);

    await tester.tap(find.text('Backup'));
    await settle();
    expect(find.text('Save a backup'), findsOneWidget);
    final backup = session.local!.backup();
    await session.assets.setArchived(asset, true);
    await session.restoreLocal(backup);
    expect((await session.assets.search(const AssetFilter())).total, 1);
    final csv = session.local!.exportCsv();

    if (password.isNotEmpty) {
      final server = ApiClient(parseServer(address));
      final reply =
          await server.post('/api/auth/sign-in', {'userName': 'admin', 'password': password, 'deviceName': 'Standalone test'}) as Json;
      server.token = reply['token'];
      final sent = await server.upload('/api/imports', files: {'file': ('assets.csv', csv)}) as Json;
      final options = {'mapping': sent['suggestedMapping'], 'mode': 'Create', 'createMissing': true, 'dateFormat': 'yyyy-MM-dd'};
      final result = await server.post('/api/imports/${sent['id']}/commit', options) as Json;
      expect((result['created'], result['invalid']), (1, 0), reason: jsonEncode(result));
      expect((await RemoteAssets(server).scan(tag)).assets.single.name, 'Kept on this computer');
      await server.post('/api/auth/sign-out');
      server.close();
    }
    await tester.pumpWidget(const SizedBox());
    session.dispose();
  });
}
