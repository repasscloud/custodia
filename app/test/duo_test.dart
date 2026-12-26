import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:custodia/ui/side_bar.dart';
import 'package:custodia/ui/theme.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';

const _iPhone = TargetPlatformVariant({TargetPlatform.iOS});
const _folded = Size(466, 678), _open = Size(951, 669);

Future<Session> _start(WidgetTester tester, Size size, FakeViewPadding free, [FakeServer? server]) async {
  tester.view
    ..physicalSize = size
    ..devicePixelRatio = 1
    ..padding = free
    ..viewPadding = free;
  addTearDown(tester.view.reset);
  final session = sessionFor((server ?? FakeServer())..assetCount = 250, signedIn);
  await session.start();
  await tester.pumpWidget(CustodiaApp(session: session));
  await tester.pumpAndSettle();
  return session;
}

/// Stops the heartbeat before the framework checks for leftover timers.
Future<void> _close(WidgetTester tester, Session session) async {
  await tester.pumpWidget(const SizedBox());
  session.dispose();
}

void main() {
  for (final (name, size) in [('folded', _folded), ('open', _open)]) {
    for (final left in [false, true]) {
      testWidgets('iPhone Duo $name: navigation is in the strip on the ${left ? 'left' : 'right'}, under the clock', (tester) async {
        final session = await _start(tester, size, FakeViewPadding(left: left ? 84 : 0, right: left ? 0 : 84, bottom: 34));
        bool inStrip(Finder f) => left ? tester.getRect(f).right <= 84 : tester.getRect(f).left >= size.width - 84;
        expect(find.byType(NavigationBar), findsNothing);
        for (final page in [Icons.inventory_2_outlined, Icons.qr_code_scanner, Icons.menu]) {
          expect(inStrip(find.byIcon(page)), isTrue, reason: '$page');
          expect(tester.getRect(find.byIcon(page)).top, greaterThan(underClock));
          expect(tester.getRect(find.byIcon(page)).bottom, lessThan(size.height - 34));
        }
        await tester.tap(find.byIcon(Icons.inventory_2_outlined));
        await tester.pumpAndSettle();
        final search = tester.getRect(find.byType(TextField)), content = left ? search.left - 84 : size.width - 84 - search.right;
        expect(content, 20); // the page uses all the room beside the strip
        await tester.tap(find.text('Menu'));
        await tester.pumpAndSettle();
        final labels = find.descendant(of: find.byType(Drawer), matching: find.byType(ListTile));
        expect(labels, findsWidgets);
        final scan = find.descendant(of: find.byType(Drawer), matching: find.widgetWithText(ListTile, 'Scan'));
        expect(tester.getSize(scan).width, 192); // as wide as in the sidebar on a computer
        await tester.tap(scan);
        await tester.pumpAndSettle();
        expect(find.byType(Drawer), findsNothing);
        expect(find.textContaining('250 found'), findsNothing);
        await _close(tester, session);
      }, variant: _iPhone);
    }
  }

  testWidgets('iPhone Duo: large text still fits', (tester) async {
    tester.platformDispatcher.textScaleFactorTestValue = 2;
    addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
    final session = await _start(tester, _folded, const FakeViewPadding(right: 84, bottom: 34));
    expect(tester.takeException(), isNull);
    expect(tester.getRect(find.text('Menu')).bottom, lessThan(_folded.height - 34));
    await _close(tester, session);
  }, variant: _iPhone);

  testWidgets('iPhone Duo: Menu is marked when the page is not one of the icons', (tester) async {
    final session = await _start(tester, _folded, const FakeViewPadding(right: 84, bottom: 34));
    Color? menu() => tester.widget<Icon>(find.byIcon(Icons.menu)).color;
    expect(menu(), Palette.quiet);
    await tester.tap(find.byIcon(Icons.menu));
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(ListTile, 'Setup'));
    await tester.pump(const Duration(seconds: 1));
    expect(menu(), Palette.text);
    await _close(tester, session);
  }, variant: _iPhone);

  testWidgets('iPhone Duo: while typing only Menu is left, and it closes the keyboard and lists every page', (tester) async {
    final session = await _start(tester, _folded, const FakeViewPadding(right: 84, bottom: 34));
    await tester.tap(find.byIcon(Icons.inventory_2_outlined));
    await tester.pumpAndSettle();
    expect(find.byType(SideButton).evaluate().length, greaterThan(3));
    await tester.tap(find.byType(TextField));
    tester.view
      ..viewInsets = const FakeViewPadding(bottom: 267)
      ..padding = const FakeViewPadding(right: 84);
    await tester.pumpAndSettle();
    expect(tester.widgetList<SideButton>(find.byType(SideButton)).map((b) => b.name), ['Menu']);
    final menu = tester.getRect(find.byType(SideButton));
    expect(menu.top, greaterThan(underClock));
    expect(menu.bottom, lessThanOrEqualTo(_folded.height - 267));

    // The keyboard closes and the icons come back while the finger is still down. The tap still belongs to Menu.
    final finger = await tester.startGesture(menu.center);
    await tester.pump();
    tester.view
      ..viewInsets = FakeViewPadding.zero
      ..padding = const FakeViewPadding(right: 84, bottom: 34);
    await tester.pump();
    expect(find.byType(SideButton).evaluate().length, greaterThan(3));
    await finger.up();
    await tester.pumpAndSettle();
    expect(tester.widget<EditableText>(find.byType(EditableText)).focusNode.hasFocus, isFalse);
    expect(find.descendant(of: find.byType(Drawer), matching: find.text('Maintenance')), findsOneWidget);
    await _close(tester, session);
  }, variant: _iPhone);

  for (final (name, size, left) in [('folded', _folded, false), ('open', _open, true)]) {
    testWidgets('iPhone Duo $name: an asset has Edit, Actions and Close in the strip', (tester) async {
      final server = FakeServer()
        ..permissions = const ['assets.read', 'assets.write', 'assets.assign', 'assets.archive', 'attachments.write'];
      server.replies['GET /api/assets/asset-0'] = (_) => {'summary': server.asset(0), 'fields': <Object>[], 'children': <Object>[]};
      server.replies['GET /api/maintenance/plans'] = (_) => {'items': <Object>[], 'total': 0};
      server.replies['GET /api/maintenance/jobs'] = (_) => {'items': <Object>[], 'total': 0};
      final session = await _start(tester, size, FakeViewPadding(left: left ? 84 : 0, right: left ? 0 : 84, bottom: 34), server);
      await tester.tap(find.byIcon(Icons.inventory_2_outlined));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Laptop 0'));
      await tester.pumpAndSettle();
      expect(tester.widgetList<SideButton>(find.byType(SideButton)).map((b) => b.name), ['Edit', 'Actions', 'Close']);
      for (final b in find.byType(SideButton).evaluate()) {
        final at = tester.getRect(find.byWidget(b.widget));
        expect(left ? at.right <= 84 : at.left >= size.width - 84, isTrue);
        expect(at.top, greaterThan(underClock));
        expect(at.bottom, lessThanOrEqualTo(size.height - 34));
        expect(at.height, greaterThanOrEqualTo(44)); // Apple's smallest comfortable target
      }
      expect(find.text('Change status'), findsNothing);
      await tester.tap(find.text('Actions'));
      await tester.pumpAndSettle();
      final bubble = tester.getRect(find.widgetWithText(ListTile, 'Change status'));
      expect(left ? bubble.left >= 84 : bubble.right <= size.width - 84, isTrue); // beside the strip, not over it
      for (final action in ['Assign', 'Lend', 'Add photo', 'Archive']) {
        expect(find.widgetWithText(ListTile, action), findsOneWidget);
      }
      await tester.tap(find.widgetWithText(ListTile, 'Archive'));
      await tester.pumpAndSettle();
      expect(find.text('Archive IT-0000?'), findsOneWidget);
      await tester.tap(find.text('Cancel'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Edit'));
      await tester.pumpAndSettle();
      expect(find.byType(Dialog), findsOneWidget);
      await tester.tap(find.text('Cancel'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Close'));
      await tester.pumpAndSettle();
      expect(find.text('Menu'), findsOneWidget);
      await _close(tester, session);
    }, variant: _iPhone);
  }

  testWidgets('an asset keeps its ordinary buttons on other phones', (tester) async {
    final server = FakeServer();
    server.replies['GET /api/assets/asset-0'] = (_) => {'summary': server.asset(0), 'fields': <Object>[], 'children': <Object>[]};
    server.replies['GET /api/maintenance/plans'] = (_) => {'items': <Object>[], 'total': 0};
    server.replies['GET /api/maintenance/jobs'] = (_) => {'items': <Object>[], 'total': 0};
    final session = await _start(tester, const Size(402, 874), const FakeViewPadding(top: 62, bottom: 34), server);
    await tester.tap(find.byIcon(Icons.inventory_2_outlined));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Laptop 0'));
    await tester.pumpAndSettle();
    expect(find.byType(SideButton), findsNothing);
    expect(find.widgetWithText(FilledButton, 'Assign'), findsOneWidget);
    expect(find.widgetWithText(OutlinedButton, 'Change status'), findsOneWidget);
    expect(find.byTooltip('Close'), findsOneWidget);
    await _close(tester, session);
  }, variant: _iPhone);

  testWidgets('a phone on its side keeps the width of the sidebar', (tester) async {
    final session = await _start(tester, const Size(956, 440), const FakeViewPadding(left: 62, right: 62, bottom: 20));
    expect(find.text('Menu'), findsNothing);
    expect(tester.getSize(find.widgetWithText(ListTile, 'Maintenance')).width, 192);
    await _close(tester, session);
  }, variant: _iPhone);

  testWidgets('other phones keep the bar at the bottom', (tester) async {
    final session = await _start(tester, const Size(402, 874), const FakeViewPadding(top: 62, bottom: 34));
    expect(find.byType(NavigationBar), findsOneWidget);
    await _close(tester, session);
  }, variant: _iPhone);

  testWidgets('with fingers, the search box has a row to itself', (tester) async {
    final session = await _start(tester, _open, const FakeViewPadding(right: 84, bottom: 34));
    await tester.tap(find.byIcon(Icons.inventory_2_outlined));
    await tester.pumpAndSettle();
    final search = tester.getRect(find.byType(TextField));
    expect(tester.getRect(find.text('Status').first).top, greaterThan(search.bottom));
    await _close(tester, session);
  }, variant: _iPhone);
}
