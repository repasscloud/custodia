import 'package:flutter/material.dart';

import 'theme.dart';

/// The clock, signal and battery end above this, folded and open. iOS tells an app only how wide the strip is.
const underClock = 196.0;

/// How large the labels beside an iPhone Duo's clock may grow, so that every button still fits.
TextScaler sideLabel(BuildContext context) => MediaQuery.textScalerOf(context).clamp(maxScaleFactor: 1.4);
double sideButtonHeight(BuildContext context) => 44 + sideLabel(context).scale(16);

/// One icon with its name, in the free strip of an iPhone Duo.
class SideButton extends StatelessWidget {
  /// Keyed by name. Buttons come and go with the keyboard, and a tap must stay with the button it began on.
  SideButton(this.icon, this.name, this.onTap, {this.selected = false}) : super(key: ValueKey('side $name'));
  final IconData icon;
  final String name;
  final VoidCallback onTap;
  final bool selected;

  @override
  Widget build(BuildContext context) => Semantics(
    button: true,
    selected: selected,
    child: InkWell(
      onTap: onTap,
      child: SizedBox(
        height: sideButtonHeight(context),
        width: double.infinity,
        child: Column(
          mainAxisAlignment: MainAxisAlignment.center,
          children: [
            Container(
              padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 4),
              decoration: BoxDecoration(color: selected ? Palette.raised : null, borderRadius: BorderRadius.circular(16)),
              child: Icon(icon, size: 22, color: selected ? Palette.text : Palette.quiet),
            ),
            Text(
              name,
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
              textScaler: sideLabel(context),
              style: TextStyle(fontSize: 11, color: selected ? Palette.text : Palette.quiet),
            ),
          ],
        ),
      ),
    ),
  );
}

/// Something that can be done with the record on screen. [main] stands out where there is room for ordinary buttons.
typedef RecordAction = ({String name, IconData icon, VoidCallback run, bool main});

/// Lists [actions] in a bubble next to the strip, near the thumb that opened it, then runs the one chosen.
Future<void> popOutActions(BuildContext context, List<RecordAction> actions, {required bool left}) async {
  final chosen = await showDialog<RecordAction>(
    context: context,
    builder: (context) => Align(
      alignment: left ? Alignment.bottomLeft : Alignment.bottomRight,
      child: Padding(
        padding: const EdgeInsets.all(8),
        child: Material(
          color: Palette.raised,
          borderRadius: BorderRadius.circular(16),
          clipBehavior: Clip.antiAlias,
          child: SizedBox(
            width: 250,
            child: ListView(
              shrinkWrap: true,
              padding: const EdgeInsets.symmetric(vertical: 8),
              children: [
                for (final a in actions)
                  ListTile(minTileHeight: 56, leading: Icon(a.icon), title: Text(a.name), onTap: () => Navigator.pop(context, a)),
              ],
            ),
          ),
        ),
      ),
    ),
  );
  if (context.mounted) chosen?.run();
}
