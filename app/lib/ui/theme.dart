import 'package:flutter/material.dart';

/// Slate blue throughout, with the yellow of a physical asset label kept for tags and the main action.
abstract final class Palette {
  static const base = Color(0xFF13202C), panel = Color(0xFF1B2C3A), raised = Color(0xFF263B4C), line = Color(0xFF34495B);
  static const text = Color(0xFFE9F0F4), quiet = Color(0xFFA3B6C4), label = Color(0xFFF4C430), onLabel = Color(0xFF1D1A0B);
  static const good = Color(0xFF6CCB9B),
      busy = Color(0xFF7DB7F0),
      wait = Color(0xFFE5B567),
      bad = Color(0xFFF08A7E),
      done = Color(0xFF93A3AF);

  static Color status(String kind) => switch (kind) {
    'Available' => good,
    'Assigned' || 'OnLoan' => busy,
    'OutOfService' || 'Reserved' || 'InTransit' || 'Incoming' => wait,
    'Lost' => bad,
    _ => done,
  };
}

const wideLayout = 900.0;
bool isWide(BuildContext context) => MediaQuery.sizeOf(context).width >= wideLayout;

/// The strip that iOS keeps free on one side of an iPhone Duo, with the clock at its top. Null on other devices: a phone on
/// its side keeps both sides free.
({double width, bool left})? sideStrip(BuildContext context) {
  final free = MediaQuery.viewPaddingOf(context);
  if (Theme.of(context).platform != TargetPlatform.iOS) return null;
  if (free.right >= 60 && free.left == 0) return (width: free.right, left: false);
  if (free.left >= 60 && free.right == 0) return (width: free.left, left: true);
  return null;
}

const _corner = RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(6)));

ThemeData buildTheme() {
  const scheme = ColorScheme.dark(
    primary: Palette.label,
    onPrimary: Palette.onLabel,
    secondary: Palette.busy,
    onSecondary: Palette.base,
    secondaryContainer: Palette.raised,
    onSecondaryContainer: Palette.text,
    surface: Palette.panel,
    onSurface: Palette.text,
    onSurfaceVariant: Palette.quiet,
    error: Palette.bad,
    onError: Palette.base,
    outline: Palette.line,
    outlineVariant: Palette.line,
    surfaceContainerHighest: Palette.raised,
    surfaceContainerHigh: Palette.raised,
    surfaceContainer: Palette.panel,
    surfaceContainerLow: Palette.panel,
  );
  final base = ThemeData(colorScheme: scheme, scaffoldBackgroundColor: Palette.base, visualDensity: VisualDensity.standard);
  // Equal-width digits, so tags, dates and prices line up in columns.
  final text = base.textTheme.apply(bodyColor: Palette.text, displayColor: Palette.text);
  TextStyle? digits(TextStyle? s) => s?.copyWith(fontFeatures: const [FontFeature.tabularFigures()]);
  return base.copyWith(
    textTheme: text.copyWith(
      bodyMedium: digits(text.bodyMedium),
      bodySmall: digits(text.bodySmall)?.copyWith(color: Palette.quiet),
      bodyLarge: digits(text.bodyLarge),
      headlineSmall: text.headlineSmall?.copyWith(fontWeight: FontWeight.w600, letterSpacing: -0.3),
      titleMedium: text.titleMedium?.copyWith(fontWeight: FontWeight.w600),
    ),
    inputDecorationTheme: const InputDecorationTheme(
      isDense: true,
      filled: true,
      fillColor: Palette.base,
      border: OutlineInputBorder(borderSide: BorderSide(color: Palette.line)),
      enabledBorder: OutlineInputBorder(borderSide: BorderSide(color: Palette.line)),
    ),
    filledButtonTheme: FilledButtonThemeData(style: FilledButton.styleFrom(shape: _corner)),
    outlinedButtonTheme: OutlinedButtonThemeData(
      style: OutlinedButton.styleFrom(shape: _corner, foregroundColor: Palette.text),
    ),
    textButtonTheme: TextButtonThemeData(
      style: TextButton.styleFrom(shape: _corner, foregroundColor: Palette.text),
    ),
    dialogTheme: const DialogThemeData(
      backgroundColor: Palette.panel,
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(10))),
    ),
    appBarTheme: const AppBarTheme(backgroundColor: Palette.base, surfaceTintColor: Colors.transparent, scrolledUnderElevation: 0),
    dividerTheme: const DividerThemeData(color: Palette.line, space: 1, thickness: 1),
    cardTheme: const CardThemeData(
      color: Palette.panel,
      elevation: 0,
      margin: EdgeInsets.zero,
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(10))),
    ),
    snackBarTheme: const SnackBarThemeData(
      behavior: SnackBarBehavior.floating,
      backgroundColor: Palette.raised,
      contentTextStyle: TextStyle(color: Palette.text),
    ),
  );
}

/// An asset tag drawn like the label stuck on the equipment, with its punched hole.
class TagLabel extends StatelessWidget {
  const TagLabel(this.tag, {super.key, this.large = false});
  final String tag;
  final bool large;

  @override
  Widget build(BuildContext context) => Container(
    padding: EdgeInsets.fromLTRB(large ? 8 : 5, large ? 4 : 1, large ? 12 : 7, large ? 4 : 1),
    decoration: BoxDecoration(color: Palette.label, borderRadius: BorderRadius.circular(3)),
    child: Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        Container(
          width: large ? 7 : 5,
          height: large ? 7 : 5,
          decoration: const BoxDecoration(color: Palette.onLabel, shape: BoxShape.circle),
        ),
        SizedBox(width: large ? 8 : 5),
        Flexible(
          child: Text(
            tag,
            overflow: TextOverflow.ellipsis,
            maxLines: 1,
            style: TextStyle(
              color: Palette.onLabel,
              fontWeight: FontWeight.w700,
              fontSize: large ? 18 : 12.5,
              fontFeatures: const [FontFeature.tabularFigures()],
            ),
          ),
        ),
      ],
    ),
  );
}

/// A coloured dot and the word, so meaning never depends on colour alone.
class StatusMark extends StatelessWidget {
  const StatusMark(this.name, this.kind, {super.key});
  final String name, kind;

  @override
  Widget build(BuildContext context) => Row(
    mainAxisSize: MainAxisSize.min,
    children: [
      Container(
        width: 8,
        height: 8,
        decoration: BoxDecoration(color: Palette.status(kind), shape: BoxShape.circle),
      ),
      const SizedBox(width: 7),
      Flexible(child: Text(name, overflow: TextOverflow.ellipsis, maxLines: 1)),
    ],
  );
}

/// The mark and name. The original is in assets/branding.
class Logo extends StatelessWidget {
  const Logo({super.key, this.height = 34});
  final double height;

  @override
  Widget build(BuildContext context) => Image.asset(
    'assets/custodia-logo-dark.png',
    height: height,
    fit: BoxFit.contain,
    alignment: Alignment.centerLeft,
    filterQuality: FilterQuality.medium,
    semanticLabel: 'Custodia',
  );
}
