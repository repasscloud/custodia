import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:custodia/ui/theme.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';

const _iPhone = TargetPlatformVariant({TargetPlatform.iOS});
const _folded = Size(466, 678), _open = Size(951, 669);

Future<Session> _start(WidgetTester tester, Size size, FakeViewPadding free) async {
  tester.view
    ..physicalSize = size
    ..devicePixelRatio = 1
    ..padding = free
    ..viewPadding = free;
  addTearDown(tester.view.reset);
  final session = sessionFor(FakeServer()..assetCount = 250, signedIn);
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
          expect(tester.getRect(find.byIcon(page)).top, greaterThan(172));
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
