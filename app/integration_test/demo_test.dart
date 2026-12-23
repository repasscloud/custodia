import 'dart:io';
import 'dart:ui' as ui;

import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:custodia/ui/theme.dart';
import 'package:flutter/material.dart';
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

void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();

  testWidgets('sign in, add an asset, edit it and find its history', (tester) async {
    final frame = GlobalKey();
    var shot = 0;
    Future<void> settle([int milliseconds = 1200]) async {
      for (var i = 0; i < milliseconds ~/ 100; i++) {
        await tester.pump(const Duration(milliseconds: 100));
      }
    }

    Future<void> picture(String name) async {
      await settle();
      final image = await (frame.currentContext!.findRenderObject()! as RenderRepaintBoundary).toImage(pixelRatio: 1.5);
      final bytes = await image.toByteData(format: ui.ImageByteFormat.png);
      final file = File('${(await getTemporaryDirectory()).path}/custodia-${++shot}-$name.png')..createSync(recursive: true);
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
    await settle(3000);
    expect(session.stage, Stage.ready);
    await picture('home');

    await tester.tap(find.text('Assets').first);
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

    await tester.enterText(find.byType(TextField).first, tag);
    await settle();
    expect(find.text('1 found'), findsOneWidget);
    await tester.tap(find.byType(TagLabel).last);
    await settle(2000);
    expect(find.text('Added by the app test'), findsWidgets);
    expect(find.textContaining('Created'), findsWidgets);
    await picture('detail');
    await tester.tap(find.text('Edit'));
    await settle();
    await tester.enterText(find.widgetWithText(TextFormField, 'Model'), 'Mark 2');
    await tester.tap(find.text('Save changes'));
    await settle(2500);
    expect(find.text('Mark 2'), findsOneWidget);
    expect(find.textContaining('Model'), findsWidgets);

    if (find.byType(NavigationBar).evaluate().isEmpty) {
      await tester.sendKeyEvent(LogicalKeyboardKey.escape);
      await tester.tap(find.text('Setup'));
      await picture('setup');
      await tester.tap(find.text('Users and seats'));
      await picture('users');
      expect(find.textContaining('Seats in use'), findsOneWidget);
    }
    await session.signOut();
  });
}
