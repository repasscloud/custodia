import 'dart:convert';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:custodia/data/assets.dart';
import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:custodia/ui/common.dart';
import 'package:custodia/ui/import_page.dart';
import 'package:custodia/ui/photos.dart';
import 'package:custodia/ui/stocktakes_page.dart';
import 'package:custodia/ui/table.dart';
import 'package:custodia/ui/theme.dart';
import 'package:file_selector/file_selector.dart';
import 'package:flutter/material.dart' hide Page;
import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:integration_test/integration_test.dart';
import 'package:path_provider/path_provider.dart';

import '../test/fakes.dart';

/// Drives the real app against the demo server. Run it with:
/// flutter test integration_test -d macos --dart-define=CUSTODIA_PASSWORD=...
const password = String.fromEnvironment('CUSTODIA_PASSWORD');
const address = String.fromEnvironment('CUSTODIA_SERVER', defaultValue: 'http://localhost:8080');

/// Where to keep pictures. Simulators delete the app's own files when the test ends.
const pictures = String.fromEnvironment('CUSTODIA_PICTURES');

void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();

  testWidgets('every screen works against the demo server', (tester) async {
    final frame = GlobalKey();
    var shot = 0;
    Future<void> settle([int milliseconds = 1200]) async {
      for (var i = 0; i < milliseconds ~/ 100; i++) {
        await tester.pump(const Duration(milliseconds: 100));
        // Moves on early once nothing is moving or loading, after long enough for a search to start and be answered.
        if (i >= (Platform.isAndroid ? 15 : 6) &&
            !tester.binding.hasScheduledFrame &&
            find.byType(CircularProgressIndicator).evaluate().isEmpty) {
          return;
        }
      }
    }

    Future<void> picture(String name) async {
      await settle();
      final image = await (frame.currentContext!.findRenderObject()! as RenderRepaintBoundary).toImage(pixelRatio: 1.5);
      final bytes = await image.toByteData(format: ui.ImageByteFormat.png);
      final file = File('${pictures.isEmpty ? (await getTemporaryDirectory()).path : pictures}/custodia-${++shot}-$name.png')
        ..createSync(recursive: true);
      file.writeAsBytesSync(bytes!.buffer.asUint8List());
      debugPrint('PICTURE ${file.path}');
    }

    if (Platform.isMacOS || Platform.isWindows) {
      tester.view.physicalSize = const Size(1440, 900) * tester.view.devicePixelRatio;
      addTearDown(tester.view.reset);
    }
    final session = Session(MemoryVault())..start();
    await tester.pumpWidget(
      RepaintBoundary(
        key: frame,
        child: CustodiaApp(session: session),
      ),
    );
    await settle();
    await tester.enterText(find.byType(TextField), address);
    await tester.tap(find.text('Connect'));
    await settle();
    await tester.enterText(find.byType(TextField).first, 'admin');
    await tester.enterText(find.byType(TextField).last, password);
    await picture('sign-in');
    await tester.tap(find.widgetWithText(FilledButton, 'Sign in'));
    // An emulator can take several seconds to answer.
    for (var i = 0; i < 20 && session.stage != Stage.ready; i++) {
      await settle(1000);
    }
    expect(session.stage, Stage.ready);
    await picture('home');
    final phone = find.byType(NavigationBar).evaluate().isNotEmpty;

    await tester.tap(find.byIcon(Icons.inventory_2_outlined));
    await picture('assets');
    final tag = 'APP-${DateTime.now().millisecondsSinceEpoch}';
    await tester.tap(find.widgetWithText(FilledButton, 'Add asset'));
    await settle();
    await tester.enterText(find.widgetWithText(TextFormField, 'Asset tag'), tag);
    await tester.enterText(find.widgetWithText(TextFormField, 'Name'), 'Added by the app test');
    await tester.tap(find.descendant(of: find.byType(Dialog), matching: find.widgetWithText(InputDecorator, 'Category')));
    await settle();
    await tester.tap(find.descendant(of: find.byType(AlertDialog), matching: find.byType(ListTile)).first);
    await picture('form');
    await tester.tap(find.descendant(of: find.byType(Dialog), matching: find.widgetWithText(FilledButton, 'Add asset')));
    await settle(2500);
    expect(find.byType(Dialog), findsNothing);

    if (find.byTooltip('Close').evaluate().isNotEmpty) await tester.tap(find.byTooltip('Close'));
    // Two photos, so the main one can be changed on the asset.
    final added = (await session.assets.search(AssetFilter(search: tag))).items.single;
    for (final color in const [Color(0xFF3B6E8F), Color(0xFFB5533C)]) {
      final recorder = ui.PictureRecorder();
      Canvas(recorder).drawRect(const Rect.fromLTWH(0, 0, 800, 600), Paint()..color = color);
      final drawn = await (await recorder.endRecording().toImage(800, 600)).toByteData(format: ui.ImageByteFormat.png);
      await uploadPhoto(session, added.id, PickedFile('photo.png', drawn!.buffer.asUint8List()));
    }

    await tester.enterText(find.byType(TextField).first, tag);
    await settle();
    expect(find.text('1 found'), findsOneWidget);
    await tester.tap(find.byType(TagLabel).last);
    await settle(2000);
    expect(find.text('Added by the app test'), findsWidgets);
    expect(find.textContaining('Created'), findsWidgets);
    await picture('detail');
    final scroll = find.ancestor(of: find.text('Change status'), matching: find.byType(Scrollable)).first;
    final photos = find.descendant(of: find.byType(AttachmentsPanel), matching: find.byType(Thumbnail));
    await tester.scrollUntilVisible(find.byType(AttachmentsPanel), 200, scrollable: scroll);
    await settle();
    expect(photos, findsNWidgets(2));
    await tester.tap(photos.first); // newest first, and the oldest is the main one
    await settle();
    await picture('photo');
    await tester.tap(find.text('Make main photo'));
    await settle(2000);
    expect(find.byType(AlertDialog), findsNothing);
    expect((await session.assets.get(added.id)).row.photoId, isNot(added.photoId));
    await tester.drag(scroll, const Offset(0, 2000));
    await settle();
    await picture('main-photo');
    await tester.tap(find.text('Edit'));
    await settle();
    await tester.enterText(find.widgetWithText(TextFormField, 'Model'), 'Mark 2');
    await tester.tap(find.text('Save changes'));
    await settle(2500);
    expect(find.text('Mark 2'), findsOneWidget);
    expect(find.textContaining('Model'), findsWidgets);

    if (phone) {
      await tester.tap(find.byTooltip('Close'));
    } else {
      await tester.sendKeyEvent(LogicalKeyboardKey.escape);
    }
    await settle();
    Future<void> go(String name) async {
      final direct = find.descendant(of: find.byType(phone ? NavigationBar : ListTile), matching: find.text(name));
      if (direct.evaluate().isEmpty) {
        await tester.tap(find.text('More'));
        await settle();
        await tester.ensureVisible(find.widgetWithText(ListTile, name));
        await tester.tap(find.widgetWithText(ListTile, name));
      } else {
        await tester.tap(direct.first);
      }
      await settle(2000);
      expect(find.byType(CircularProgressIndicator), findsNothing, reason: '$name should finish loading');
      expect(find.text('Try again'), findsNothing, reason: '$name should load');
      await picture(name.toLowerCase().replaceAll(' ', '-'));
    }

    await go('Scan');
    await tester.enterText(find.byType(TextField), tag);
    await tester.testTextInput.receiveAction(TextInputAction.go);
    await settle(2500);
    expect(find.text('Added by the app test'), findsWidgets);
    await tester.tap(find.byTooltip('Close'));
    await settle();

    await go('Stocktakes');
    await tester.tap(find.byType(StocktakeCard).first);
    await settle(2000);
    await tester.ensureVisible(find.byType(TextField));
    await tester.enterText(find.byType(TextField), tag);
    await tester.testTextInput.receiveAction(TextInputAction.go);
    await settle(2500);
    expect(find.textContaining('$tag is not on the list for this stocktake'), findsOneWidget);
    await picture('stocktake');
    await tester.tap(find.byType(BackButton));
    await settle();

    /// Opens a row, keeps a picture of its details, then closes them.
    Future<void> row(Finder what, String name) async {
      await tester.tap(what.first);
      await settle(2000);
      expect(find.byTooltip('Close'), findsOneWidget);
      await picture(name);
      await tester.tap(find.byTooltip('Close'));
      await settle();
    }

    await go('Loans');
    final lent = tester.widget<TagLabel>(find.byType(TagLabel).last).tag;
    await tester.enterText(find.byType(TextField), lent);
    await settle();
    expect(find.text('1 found'), findsOneWidget);
    await tester.tap(find.text('All'));
    await settle();
    await row(find.byType(TagLabel).last, 'loan');
    await go('Checklists');
    await row(phone ? find.byType(CompactRow) : find.byType(ProgressBar), 'checklist');
    await tester.tap(find.text('Kits'));
    await settle();
    expect(find.text('New office employee'), findsOneWidget);
    await picture('kits');
    await go('Maintenance');
    await tester.tap(find.text('Plans'));
    await settle(2000);
    await picture('plans');
    await row(phone ? find.byType(CompactRow) : find.byType(TagLabel).last, 'plan');

    for (final page in ['Reports', 'Import', 'Setup', 'Users and seats']) {
      await go(page);
      if (page != 'Reports') continue;
      await tester.tap(find.text('Asset register'));
      await settle(2500);
      expect(find.textContaining(' rows'), findsOneWidget);
      await picture('report');
      await tester.tap(find.byType(BackButton));
      await settle();
    }

    await go('Server settings');
    await tester.tap(find.text('Test storage'));
    await settle(2000);
    expect(find.textContaining('Storage works'), findsOneWidget);
    await picture('server');
    await tester.drag(find.text('File storage'), const Offset(0, -600));
    await settle();
    await picture('sso');
    if (find.text('Preview import').evaluate().isNotEmpty) {
      await tester.ensureVisible(find.text('Preview import'));
      await settle();
      await picture('directory');
      await tester.tap(find.text('Choose groups'));
      await settle(1500);
      await picture('directory-groups');
      await tester.tap(find.text('Cancel'));
      await settle();
      await tester.tap(find.text('Preview import'));
      await settle(2500);
      expect(find.textContaining('people found'), findsOneWidget);
      await picture('directory-preview');
      final import = find.textContaining(RegExp(r'^Import \d'));
      await tester.tap(import.evaluate().isEmpty ? find.text('Close') : import);
      await settle(3000);
      expect(find.text('Preview import'), findsOneWidget);
      await tester.drag(find.text('People from Entra ID'), const Offset(0, 900));
      await settle();
    }
    await tester.drag(find.text('Single sign-on'), const Offset(0, 900));
    await settle();
    await tester.tap(find.text('Set up email'));
    await settle();
    await tester.tap(find.text('Mailgun'));
    await settle();
    await picture('email');
    await tester.tap(find.text('Cancel'));
    await settle();

    // The system's file window cannot be driven from a test, so the file is handed over directly.
    final sheet = 'Asset tag,Name,Category\n$tag-A,Imported by the app test,Laptop\n';
    await tester.pumpWidget(
      SessionScope(
        session: session,
        child: MaterialApp(
          theme: buildTheme(),
          home: Scaffold(
            body: ImportPage(
              pickFile: () async => XFile.fromData(utf8.encode(sheet), name: 'assets.csv', path: 'assets.csv'),
            ),
          ),
        ),
      ),
    );
    await settle(2000);
    await tester.tap(find.text('Choose file'));
    await settle(2000);
    await tester.scrollUntilVisible(find.text('Check the file'), 300, scrollable: find.byType(Scrollable).first);
    await tester.tap(find.text('Check the file'));
    await settle(2000);
    await tester.tap(find.text('Import 1 assets'));
    await settle(2500);
    expect(find.text('1 assets added, 0 updated, 0 rows left out.'), findsOneWidget);
    await session.signOut();
  });
}
