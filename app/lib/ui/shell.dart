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
    if (isWide(context)) {
      return Scaffold(
        body: Row(
          children: [
            _Sidebar(shown: shown, at: at, go: (i) => setState(() => _at = i)),
            const VerticalDivider(),
            Expanded(child: body),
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

  @override
  Widget build(BuildContext context) {
    final user = context.session.user!;
    return Container(
      width: 208,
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
