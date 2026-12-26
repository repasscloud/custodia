import 'dart:io';

import 'package:custodia/ui/theme.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  test('the logo in the app is the one in assets/branding', () {
    const name = 'custodia-logo-dark.png';
    expect(File('assets/$name').readAsBytesSync(), File('../assets/branding/$name').readAsBytesSync());
  });

  testWidgets('the logo loads, and screen readers say its name', (tester) async {
    await tester.pumpWidget(const MaterialApp(home: Center(child: Logo())));
    await tester.runAsync(() => precacheImage(const AssetImage('assets/custodia-logo-dark.png'), tester.element(find.byType(Logo))));
    await tester.pump();
    expect(tester.takeException(), isNull);
    expect(tester.getSize(find.byType(Image)), within(distance: .1, from: const Size(34 * 1596 / 360, 34)));
    expect(find.bySemanticsLabel('Custodia'), findsOneWidget);
  });
}
