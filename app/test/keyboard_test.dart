import 'package:custodia/data/session.dart';
import 'package:custodia/main.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'fakes.dart';

const _phone = TargetPlatformVariant({TargetPlatform.iOS, TargetPlatform.android});

Future<Session> _addAsset(WidgetTester tester) async {
  tester.view
    ..physicalSize = const Size(950, 669)
    ..devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  final session = sessionFor(FakeServer(), signedIn);
  await session.start();
  await tester.pumpWidget(CustodiaApp(session: session));
  await tester.pumpAndSettle();
  await tester.tap(find.byIcon(Icons.inventory_2_outlined));
  await tester.pumpAndSettle();
  await tester.tap(find.text('Add asset'));
  await tester.pumpAndSettle();
  return session;
}

/// Stops the heartbeat before the framework checks for leftover timers.
Future<void> _close(WidgetTester tester, Session session) async {
  await tester.pumpWidget(const SizedBox());
  session.dispose();
}

Finder _field(String label) => find.widgetWithText(TextFormField, label);

bool _typing(WidgetTester tester) =>
    tester.stateList<EditableTextState>(find.byType(EditableText)).any((field) => field.widget.focusNode.hasFocus);

void main() {
  testWidgets('a tap outside a text field hides the keyboard, and a tap in another keeps it', (tester) async {
    final session = await _addAsset(tester);
    await tester.tap(_field('Name'));
    await tester.pumpAndSettle();
    expect(tester.testTextInput.isVisible, isTrue);
    await tester.tap(_field('Asset tag'));
    await tester.pumpAndSettle();
    expect(tester.testTextInput.isVisible, isTrue);
    await tester.tap(find.text('Identity'));
    await tester.pumpAndSettle();
    expect(tester.testTextInput.isVisible, isFalse);
    await _close(tester, session);
  }, variant: _phone);

  testWidgets('choosing from a list keeps the choice and does not go back to the last text field', (tester) async {
    final session = await _addAsset(tester);
    await tester.enterText(_field('Name'), 'Desk');
    await tester.pumpAndSettle();
    final status = find.widgetWithText(InputDecorator, 'Status');
    await tester.scrollUntilVisible(
      status,
      200,
      scrollable: find.descendant(of: find.byType(Form), matching: find.byType(Scrollable)).first,
    );
    await tester.pumpAndSettle();
    await tester.tap(status);
    await tester.pumpAndSettle();
    if (defaultTargetPlatform != TargetPlatform.macOS) expect(tester.testTextInput.isVisible, isFalse);
    final before = tester.getTopLeft(status);
    await tester.tap(find.widgetWithText(ListTile, 'Available'));
    await tester.pumpAndSettle();
    expect(find.descendant(of: status, matching: find.text('Available')), findsOneWidget);
    expect(_typing(tester), isFalse);
    expect(tester.testTextInput.isVisible, isFalse);
    expect(tester.getTopLeft(status), before);
    await _close(tester, session);
  }, variant: const TargetPlatformVariant({TargetPlatform.iOS, TargetPlatform.android, TargetPlatform.macOS}));

  testWidgets('leaving a page while typing hides the keyboard', (tester) async {
    final session = await _addAsset(tester);
    await tester.tap(find.text('Cancel'));
    await tester.pumpAndSettle();
    await tester.tap(find.byType(TextField).first);
    await tester.pumpAndSettle();
    expect(tester.testTextInput.isVisible, isTrue);
    await tester.tap(find.text('Home'));
    await tester.pumpAndSettle();
    expect(tester.testTextInput.isVisible, isFalse);
    await _close(tester, session);
  }, variant: _phone);
}
