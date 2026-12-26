import 'package:flutter/material.dart' hide Page;

import 'admin.dart';
import 'assets_page.dart';
import 'backup.dart';
import 'common.dart';
import 'checklists_page.dart';
import 'loans_page.dart';
import 'dashboard.dart';
import 'import_page.dart';
import 'maintenance_page.dart';
import 'reports_page.dart';
import 'scan.dart';
import 'server_page.dart';
import 'stocktakes_page.dart';
import 'theme.dart';

/// [on] says where a page exists: only with a server, only for a register on this computer, or both.
enum On { server, computer, both }

typedef Destination = ({String name, IconData icon, String? needs, On on, Widget Function() page});

final destinations = <Destination>[
  (name: 'Home', icon: Icons.space_dashboard_outlined, needs: 'assets.read', on: On.both, page: () => const DashboardPage()),
  (name: 'Assets', icon: Icons.inventory_2_outlined, needs: 'assets.read', on: On.both, page: () => const AssetsPage()),
  (name: 'Scan', icon: Icons.qr_code_scanner, needs: 'assets.read', on: On.both, page: () => const ScanPage()),
  (name: 'Stocktakes', icon: Icons.fact_check_outlined, needs: 'stocktake.run', on: On.server, page: () => const StocktakesPage()),
  (name: 'Loans', icon: Icons.swap_horiz, needs: 'assets.read', on: On.server, page: () => const LoansPage()),
  (name: 'Checklists', icon: Icons.checklist, needs: 'assets.assign', on: On.server, page: () => const ChecklistsPage()),
  (name: 'Maintenance', icon: Icons.build_outlined, needs: 'assets.read', on: On.server, page: () => const MaintenancePage()),
  (name: 'Reports', icon: Icons.summarize_outlined, needs: 'reports.run', on: On.server, page: () => const ReportsPage()),
  (name: 'Import', icon: Icons.upload_file, needs: 'assets.import', on: On.server, page: () => const ImportPage()),
  (name: 'Setup', icon: Icons.tune, needs: 'structure.read', on: On.both, page: () => const SetupPage()),
  (name: 'Backup', icon: Icons.save_outlined, needs: null, on: On.computer, page: () => const BackupPage()),
  (name: 'Users and seats', icon: Icons.admin_panel_settings_outlined, needs: 'users.manage', on: On.server, page: () => const UsersPage()),
  (name: 'Server settings', icon: Icons.dns_outlined, needs: 'system.manage', on: On.server, page: () => const ServerPage()),
];

/// A sidebar on computers and tablets; a bottom bar on phones, with everything past the fourth item under More.
class Shell extends StatefulWidget {
  const Shell({super.key});
  @override
  State<Shell> createState() => _ShellState();
}

class _ShellState extends State<Shell> {
  int _at = 0;

  @override
  Widget build(BuildContext context) {
    final session = SessionScope.of(context);
    final shown = [
      for (final d in destinations)
        if (d.on != (session.isLocal ? On.server : On.computer) && (d.needs == null || session.can(d.needs!))) d,
    ];
    if (shown.isEmpty) {
      return Scaffold(
        body: Center(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              const Empty('Your role has no access yet. Ask your administrator.'),
              TextButton(onPressed: session.signOut, child: const Text('Sign out')),
            ],
          ),
        ),
      );
    }
    final at = _at.clamp(0, shown.length - 1);
    final body = SafeArea(
      child: Column(
        children: [
          if (session.seatProblem != null) _SeatBanner(session.seatProblem!),
          Expanded(
            child: KeyedSubtree(key: ValueKey(shown[at].name), child: shown[at].page()),
          ),
        ],
      ),
    );
    void go(int i) => setState(() => _at = i);
    if (sideStrip(context) case (:final width, :final left)) {
      final menu = Drawer(
        width: _Sidebar.width + width,
        shape: const RoundedRectangleBorder(),
        child: Builder(
          builder: (context) => _Sidebar(
            shown: shown,
            at: at,
            go: (i) {
              Navigator.pop(context);
              go(i);
            },
          ),
        ),
      );
      final strip = SizedBox(
        width: width,
        child: _Strip(shown: shown, at: at, go: go, left: left),
      );
      final page = Expanded(
        child: MediaQuery.removePadding(context: context, removeLeft: left, removeRight: !left, child: body),
      );
      return Scaffold(
        drawer: left ? menu : null,
        endDrawer: left ? null : menu,
        body: Row(children: left ? [strip, page] : [page, strip]),
      );
    }
    if (isWide(context)) {
      return Scaffold(
        body: Row(
          children: [
            MediaQuery.removePadding(
              context: context,
              removeRight: true,
              child: _Sidebar(shown: shown, at: at, go: go),
            ),
            const VerticalDivider(),
            Expanded(
              child: MediaQuery.removePadding(context: context, removeLeft: true, child: body),
            ),
          ],
        ),
      );
    }
    final direct = shown.length > 5 ? 4 : shown.length;
    return Scaffold(
      body: body,
      bottomNavigationBar: NavigationBar(
        selectedIndex: at < direct ? at : direct,
        height: 64,
        backgroundColor: Palette.panel,
        indicatorColor: Palette.raised,
        onDestinationSelected: (i) async {
          if (i < direct) return setState(() => _at = i);
          final chosen = await showModalBottomSheet<int>(
            context: context,
            isScrollControlled: true,
            backgroundColor: Palette.panel,
            useSafeArea: true,
            builder: (context) => ListView(
              shrinkWrap: true,
              children: [
                for (var n = direct; n < shown.length; n++)
                  ListTile(leading: Icon(shown[n].icon), title: Text(shown[n].name), onTap: () => Navigator.pop(context, n)),
                const Divider(),
                ListTile(
                  leading: const Icon(Icons.logout),
                  title: Text(session.isLocal ? 'Close register' : 'Sign out'),
                  subtitle: Text(session.user!.displayName),
                  onTap: () => Navigator.pop(context, -1),
                ),
              ],
            ),
          );
          if (chosen == -1) await session.signOut();
          if (chosen != null && chosen >= 0 && mounted) setState(() => _at = chosen);
        },
        destinations: [
          for (final d in shown.take(direct)) NavigationDestination(icon: Icon(d.icon), label: d.name),
          const NavigationDestination(icon: Icon(Icons.menu), label: 'More'),
        ],
      ),
    );
  }
}

class _Sidebar extends StatelessWidget {
  const _Sidebar({required this.shown, required this.at, required this.go});
  final List<Destination> shown;
  final int at;
  final ValueChanged<int> go;
  static const width = 208.0;

  @override
  Widget build(BuildContext context) {
    final user = context.session.user!, beside = MediaQuery.paddingOf(context);
    return Container(
      width: width + beside.left + beside.right,
      color: Palette.panel,
      child: SafeArea(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            const Padding(
              padding: EdgeInsets.fromLTRB(16, 20, 16, 20),
              child: Align(alignment: Alignment.centerLeft, child: TagLabel('Custodia', large: true)),
            ),
            Expanded(
              child: Material(
                color: Colors.transparent,
                child: ListView(
                  padding: const EdgeInsets.symmetric(horizontal: 8),
                  children: [
                    for (final (i, d) in shown.indexed)
                      ListTile(
                        dense: true,
                        selected: i == at,
                        selectedTileColor: Palette.raised,
                        selectedColor: Palette.text,
                        iconColor: Palette.quiet,
                        horizontalTitleGap: 10,
                        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(6)),
                        leading: Icon(d.icon, size: 20),
                        title: Text(d.name, style: const TextStyle(fontSize: 14)),
                        onTap: () => go(i),
                      ),
                  ],
                ),
              ),
            ),
            const Divider(),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 10, 6, 10),
              child: Row(
                children: [
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(user.displayName, overflow: TextOverflow.ellipsis),
                        Text(user.role, overflow: TextOverflow.ellipsis, style: Theme.of(context).textTheme.bodySmall),
                      ],
                    ),
                  ),
                  IconButton(
                    tooltip: context.session.isLocal ? 'Close register' : 'Sign out',
                    icon: const Icon(Icons.logout, size: 18),
                    onPressed: context.session.signOut,
                  ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}

/// Navigation in the free strip of an iPhone Duo: as many pages as fit under the clock, and a menu with all of them.
class _Strip extends StatelessWidget {
  const _Strip({required this.shown, required this.at, required this.go, required this.left});
  final List<Destination> shown;
  final int at;
  final ValueChanged<int> go;
  final bool left;

  /// The clock, signal and battery end above this, folded and open. iOS tells an app only how wide the strip is.
  static const clock = 172.0;

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, box) {
      final label = MediaQuery.textScalerOf(context).clamp(maxScaleFactor: 1.4), each = 44 + label.scale(16);
      final bottom = MediaQuery.viewPaddingOf(context).bottom;
      final fit = ((box.maxHeight - clock - bottom) / each).floor() - 1;
      Widget button(IconData icon, String name, VoidCallback onTap, {bool selected = false}) => Semantics(
        button: true,
        selected: selected,
        child: InkWell(
          onTap: onTap,
          child: SizedBox(
            height: each,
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
                  textScaler: label,
                  style: TextStyle(fontSize: 11, color: selected ? Palette.text : Palette.quiet),
                ),
              ],
            ),
          ),
        ),
      );
      return Material(
        color: Colors.transparent,
        child: Padding(
          padding: EdgeInsets.only(bottom: bottom),
          child: Column(
            mainAxisAlignment: MainAxisAlignment.end,
            children: [
              for (final (i, d) in shown.take(fit < 0 ? 0 : fit).indexed) button(d.icon, d.name, () => go(i), selected: i == at),
              button(
                Icons.menu,
                'Menu',
                () => left ? Scaffold.of(context).openDrawer() : Scaffold.of(context).openEndDrawer(),
                selected: at >= fit,
              ),
            ],
          ),
        ),
      );
    },
  );
}

class _SeatBanner extends StatelessWidget {
  const _SeatBanner(this.problem);
  final String problem;
  @override
  Widget build(BuildContext context) => Container(
    width: double.infinity,
    color: Palette.raised,
    padding: const EdgeInsets.symmetric(horizontal: 20, vertical: 10),
    child: Row(
      children: [
        const Icon(Icons.event_seat_outlined, color: Palette.wait, size: 20),
        const SizedBox(width: 10),
        Expanded(child: Text(problem)),
      ],
    ),
  );
}
