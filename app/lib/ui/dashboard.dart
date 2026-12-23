import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import '../data/models.dart';
import 'asset_detail.dart';
import 'common.dart';
import 'theme.dart';

class DashboardPage extends StatelessWidget {
  const DashboardPage({super.key});

  @override
  Widget build(BuildContext context) {
    final api = context.session.api;
    return Page(
      title: 'Home',
      child: Loader(
        load: () async => ((await api.get('/api/dashboard')) as Json, listOf(await api.get('/api/reminders', {'days': 30}), Reminder.new)),
        builder: (context, data, reload) {
          final (board, reminders) = data;
          final statuses = {for (final s in context.session.lookups.statuses) s.id: s.kind};
          final panels = [
            Panel(title: 'Needs attention', child: _Reminders(reminders, reload)),
            Panel(title: 'By status', child: _Bars(listOf(board['byStatus'], Counted.new), (c) => Palette.status(statuses[c.id] ?? ''))),
            Panel(title: 'By location', child: _Bars(listOf(board['byLocation'], Counted.new), (_) => Palette.busy)),
            Panel(title: 'By category', child: _Bars(listOf(board['byCategory'], Counted.new), (_) => Palette.busy)),
          ];
          return RefreshIndicator(
            onRefresh: reload,
            child: ListView(
              padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
              children: [
                Panel(
                  child: Wrap(
                    spacing: 36,
                    runSpacing: 16,
                    children: [
                      _Figure('Assets', board['totalAssets']),
                      _Figure('With people', board['assigned']),
                      _Figure('Out of service', board['outOfService'], Palette.wait),
                      _Figure('Missing', board['missing'], Palette.bad),
                      _Figure('Warranties ending in 90 days', board['warrantyExpiring90Days'], Palette.wait),
                    ],
                  ),
                ),
                const SizedBox(height: 14),
                LayoutBuilder(
                  builder: (context, box) {
                    if (box.maxWidth < 760) {
                      return Column(
                        children: [for (final p in panels) Padding(padding: const EdgeInsets.only(bottom: 14), child: p)],
                      );
                    }
                    Widget column(List<Widget> items) => Expanded(
                      child: Column(
                        children: [for (final p in items) Padding(padding: const EdgeInsets.only(bottom: 14), child: p)],
                      ),
                    );
                    return Row(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        column([panels[0], panels[3]]),
                        const SizedBox(width: 14),
                        column([panels[1], panels[2]]),
                      ],
                    );
                  },
                ),
              ],
            ),
          );
        },
      ),
    );
  }
}

class _Figure extends StatelessWidget {
  const _Figure(this.label, this.value, [this.alert]);
  final String label;
  final int value;
  final Color? alert;
  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.start,
    children: [
      Text(
        '$value',
        style: Theme.of(context).textTheme.headlineMedium?.copyWith(fontWeight: FontWeight.w600, color: value > 0 ? alert : null),
      ),
      Text(label, style: const TextStyle(color: Palette.quiet)),
    ],
  );
}

class _Bars extends StatelessWidget {
  const _Bars(this.items, this.color);
  final List<Counted> items;
  final Color Function(Counted) color;
  @override
  Widget build(BuildContext context) {
    if (items.isEmpty) return const Text('No assets yet.', style: TextStyle(color: Palette.quiet));
    final most = items.map((i) => i.count).reduce((a, b) => a > b ? a : b);
    return Column(
      children: [
        for (final item in items.take(8))
          Padding(
            padding: const EdgeInsets.symmetric(vertical: 4),
            child: Row(
              children: [
                SizedBox(width: 140, child: Text(item.name, overflow: TextOverflow.ellipsis)),
                Expanded(
                  child: Align(
                    alignment: Alignment.centerLeft,
                    child: FractionallySizedBox(
                      widthFactor: (item.count / most).clamp(0.01, 1),
                      child: Container(
                        height: 10,
                        decoration: BoxDecoration(color: color(item), borderRadius: BorderRadius.circular(2)),
                      ),
                    ),
                  ),
                ),
                SizedBox(width: 52, child: Text('${item.count}', textAlign: TextAlign.right)),
              ],
            ),
          ),
        if (items.length > 8)
          Padding(
            padding: const EdgeInsets.only(top: 6),
            child: Text('and ${items.length - 8} more', style: Theme.of(context).textTheme.bodySmall),
          ),
      ],
    );
  }
}

class _Reminders extends StatelessWidget {
  const _Reminders(this.items, this.reload);
  final List<Reminder> items;
  final Future<void> Function() reload;
  @override
  Widget build(BuildContext context) => items.isEmpty
      ? const Text('Nothing is due in the next 30 days.', style: TextStyle(color: Palette.quiet))
      : Column(
          children: [
            for (final r in items.take(12))
              InkWell(
                onTap: r.assetId == null
                    ? null
                    : () async {
                        await openAsset(context, r.assetId!);
                        await reload();
                      },
                child: Padding(
                  padding: const EdgeInsets.symmetric(vertical: 6),
                  child: Row(
                    children: [
                      SizedBox(
                        width: 96,
                        child: Text(
                          r.isOverdue ? 'Overdue' : showDate(r.due),
                          style: TextStyle(color: r.isOverdue ? Palette.bad : Palette.quiet),
                        ),
                      ),
                      if (r.assetTag != null) ...[TagLabel(r.assetTag!), const SizedBox(width: 10)],
                      Expanded(child: Text(r.title, overflow: TextOverflow.ellipsis)),
                    ],
                  ),
                ),
              ),
            if (items.length > 12)
              Align(
                alignment: Alignment.centerLeft,
                child: Padding(
                  padding: const EdgeInsets.only(top: 6),
                  child: Text('and ${items.length - 12} more', style: Theme.of(context).textTheme.bodySmall),
                ),
              ),
          ],
        );
}
