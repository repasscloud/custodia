import 'dart:convert';

import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import '../data/models.dart';
import '../data/session.dart';
import 'asset_form.dart';
import 'common.dart';
import 'labels.dart';
import 'maintenance_page.dart';
import 'photos.dart';
import 'table.dart';
import 'theme.dart';

Widget assetDetail(BuildContext context, String id, Future<void> Function() onChanged, VoidCallback onClose) =>
    AssetDetailView(id: id, onChanged: onChanged, onClose: onClose);

/// Opens an asset on its own page. Returns true if anything was changed.
Future<bool> openAsset(BuildContext context, String id) => openDetail(context, id, assetDetail);

class AssetDetailView extends StatelessWidget {
  const AssetDetailView({super.key, required this.id, required this.onChanged, required this.onClose});
  final String id;
  final Future<void> Function() onChanged;
  final VoidCallback onClose;

  @override
  Widget build(BuildContext context) => Loader(
    load: () => context.session.assets.get(id),
    builder: (context, asset, reload) => _Detail(
      asset: asset,
      onClose: onClose,
      refresh: () async {
        await reload();
        await onChanged();
      },
    ),
  );
}

class _Detail extends StatelessWidget {
  const _Detail({required this.asset, required this.refresh, required this.onClose});
  final AssetFull asset;
  final Future<void> Function() refresh;
  final VoidCallback onClose;

  AssetRow get row => asset.row;

  Future<void> _then(Future<bool> done) async {
    if (await done) await refresh();
  }

  Future<void> _assign(BuildContext context) async {
    final person = await pickPerson(context);
    if (person == null || !context.mounted) return;
    await _then(attempt(context, () => context.session.assets.assign(row, person.id, null), done: 'Assigned to ${person.name}'));
  }

  Future<void> _lend(BuildContext context) async {
    final person = await pickPerson(context);
    if (person == null || !context.mounted) return;
    await _then(
      askAndSave(
        context,
        title: 'Lend to ${person.name}',
        action: 'Lend',
        asks: const [Ask.date('due', 'Due back', required: true), Ask.text('note', 'Note')],
        save: (v) => context.session.api.post('/api/loans', {'assetId': row.id, 'personId': person.id, 'lendNow': true, ...v}),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final session = context.session, l = session.lookups;
    final active = !row.isArchived;
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 14, 8, 6),
          child: Row(
            children: [
              Expanded(
                child: Align(alignment: Alignment.centerLeft, child: TagLabel(row.tag, large: true)),
              ),
              if (session.can('assets.write') && active)
                TextButton.icon(
                  onPressed: () async {
                    if (await editAsset(context, asset) != null) await refresh();
                  },
                  icon: const Icon(Icons.edit_outlined, size: 18),
                  label: const Text('Edit'),
                ),
              IconButton(tooltip: 'Close', onPressed: onClose, icon: const Icon(Icons.close)),
            ],
          ),
        ),
        Expanded(
          child: ListView(
            padding: const EdgeInsets.fromLTRB(16, 4, 16, 24),
            children: [
              Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  if (row.photoId case final photo?) ...[
                    MainPhoto(assetId: row.id, photoId: photo, onChanged: refresh),
                    const SizedBox(width: 14),
                  ],
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(row.name, style: Theme.of(context).textTheme.headlineSmall),
                        const SizedBox(height: 8),
                        Wrap(
                          spacing: 16,
                          runSpacing: 6,
                          children: [
                            StatusMark(row.status, row.statusKind),
                            if (row.isArchived) const Text('Archived', style: TextStyle(color: Palette.wait)),
                            Text('Condition: ${row.condition}', style: const TextStyle(color: Palette.quiet)),
                          ],
                        ),
                      ],
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 14),
              Wrap(
                spacing: 8,
                runSpacing: 8,
                children: [
                  if (active && session.can('assets.assign')) ...[
                    if (row.custodianId == null) ...[
                      FilledButton(onPressed: () => _assign(context), child: const Text('Assign')),
                      if (!session.isLocal) OutlinedButton(onPressed: () => _lend(context), child: const Text('Lend')),
                    ] else
                      FilledButton(
                        onPressed: () => _then(
                          askAndSave(
                            context,
                            title: 'Return ${row.tag}',
                            action: 'Return',
                            asks: [
                              Ask.choice('locationId', 'Location', nodeChoices(l.locations), initial: row.locationId),
                              const Ask.text('reason', 'Note'),
                            ],
                            save: (v) => session.assets.giveBack(row, v['locationId'], v['reason']),
                          ),
                        ),
                        child: const Text('Return'),
                      ),
                  ],
                  if (active && session.can('assets.write'))
                    OutlinedButton(
                      onPressed: () => _then(
                        askAndSave(
                          context,
                          title: 'Change status',
                          action: 'Change status',
                          asks: [
                            Ask.choice(
                              'statusId',
                              'Status',
                              [
                                for (final s in l.statuses)
                                  if (s.isActive) (s.id, s.name),
                              ],
                              initial: row.statusId,
                              required: true,
                            ),
                            const Ask.text('reason', 'Reason'),
                          ],
                          save: (v) => session.assets.changeStatus(row, v['statusId'], v['reason']),
                        ),
                      ),
                      child: const Text('Change status'),
                    ),
                  if (active && row.photoId == null && session.can('attachments.write'))
                    OutlinedButton(onPressed: () => _then(addPhoto(context, row.id)), child: const Text('Add photo')),
                  if (isDesktop && active && !session.isLocal && session.can('assets.write'))
                    OutlinedButton(onPressed: () => printLabels(context, [row]), child: const Text('Print label')),
                  if (session.can('assets.archive'))
                    OutlinedButton(
                      onPressed: () async {
                        final ok =
                            !active ||
                            await confirm(
                              context,
                              'Archive ${row.tag}?',
                              'It leaves the register but keeps its history, and can be restored.',
                              'Archive',
                            );
                        if (ok && context.mounted) {
                          await _then(
                            attempt(context, () => session.assets.setArchived(row, active), done: active ? 'Archived' : 'Restored'),
                          );
                        }
                      },
                      child: Text(active ? 'Archive' : 'Restore'),
                    ),
                ],
              ),
              const SizedBox(height: 16),
              Panel(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    Fact('Held by', row.custodian),
                    Fact(
                      'Location',
                      Lookups.path(l.locations, row.locationId).isEmpty ? row.location : Lookups.path(l.locations, row.locationId),
                    ),
                    Fact('Department', row.department),
                    Fact('Category', row.category),
                    Fact('Serial number', row.serialNumber),
                    Fact('Manufacturer', row.manufacturer),
                    Fact('Model', row.model),
                    for (final f in asset.fields)
                      Fact(f.name, switch (f.type) {
                        'Date' => showDate(f.value),
                        'DateTime' => showDate(f.value, time: true),
                        'Checkbox' => f.value == 'true' ? 'Yes' : 'No',
                        _ => f.value,
                      }),
                    Fact('Supplier', asset.supplier),
                    Fact('Purchased', showDate(asset.purchaseDate)),
                    Fact('Price', asset.purchasePrice == null ? null : '${asset.purchasePrice!.toStringAsFixed(2)} ${asset.currency}'),
                    Fact('Warranty ends', showDate(row.warrantyExpiry)),
                    Fact('Description', asset.description),
                    Fact('Notes', asset.notes),
                  ],
                ),
              ),
              if (asset.children.isNotEmpty) ...[
                const SizedBox(height: 14),
                Panel(
                  title: 'Contains',
                  child: Column(
                    children: [
                      for (final c in asset.children)
                        ListTile(
                          contentPadding: EdgeInsets.zero,
                          dense: true,
                          title: Row(
                            children: [
                              Flexible(child: TagLabel(c.tag)),
                              const SizedBox(width: 10),
                              Expanded(child: Text(c.name)),
                            ],
                          ),
                          onTap: () => openAsset(context, c.id),
                        ),
                    ],
                  ),
                ),
              ],
              const SizedBox(height: 14),
              if (!session.isLocal)
                AssetMaintenance(key: ValueKey('maintenance ${row.version}'), assetId: row.id, tag: row.tag, onChanged: refresh),
              const SizedBox(height: 14),
              AttachmentsPanel(key: ValueKey('photos ${row.photoId}'), assetId: row.id, mainId: row.photoId, onChanged: refresh),
              const SizedBox(height: 14),
              // Rebuilt after each change so the newest entry shows.
              Panel(
                title: 'History',
                child: Loader(
                  key: ValueKey(row.version),
                  load: () => session.assets.history(row.id),
                  builder: (context, entries, _) => _History(entries),
                ),
              ),
            ],
          ),
        ),
      ],
    );
  }
}

class _History extends StatefulWidget {
  const _History(this.entries);
  final List<HistoryEntry> entries;
  @override
  State<_History> createState() => _HistoryState();
}

class _HistoryState extends State<_History> {
  bool _all = false;

  /// "Custodian, Status" from the recorded changes, using names a person would recognise.
  String _changed(HistoryEntry e) {
    if (e.changes == null || e.action != 'updated') return '';
    try {
      final fields = {for (final f in context.session.lookups.fields) f.id: f.name};
      return (jsonDecode(e.changes!) as Json).keys
          .map(
            (k) => k.startsWith('field:')
                ? fields[k.substring(6)] ?? 'Custom field'
                : k == 'CustodianId'
                ? 'Held by'
                : words(k.replaceFirst(RegExp(r'Id$'), '')),
          )
          .join(', ');
    } on Object {
      return '';
    }
  }

  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.start,
    children: [
      for (final e in _all ? widget.entries : widget.entries.take(6))
        Padding(
          padding: const EdgeInsets.symmetric(vertical: 5),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text([words(e.action), if (_changed(e).isNotEmpty) _changed(e)].join(': ')),
              Text('${e.actor}, ${showDate(e.at, time: true)}', style: Theme.of(context).textTheme.bodySmall),
            ],
          ),
        ),
      if (!_all && widget.entries.length > 6)
        TextButton(onPressed: () => setState(() => _all = true), child: Text('Show all ${widget.entries.length}')),
    ],
  );
}
