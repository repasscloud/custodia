import 'dart:convert';
import 'dart:typed_data';

import 'package:file_selector/file_selector.dart';
import 'package:flutter/material.dart' hide Page;
import 'package:image_picker/image_picker.dart';

import '../data/api.dart';
import '../data/models.dart';
import '../data/session.dart';
import '../data/uuid.dart';
import 'asset_form.dart';
import 'common.dart';
import 'labels.dart';
import 'maintenance_page.dart';
import 'theme.dart';

/// Opens an asset on its own page. Returns true if anything was changed.
Future<bool> openAsset(BuildContext context, String id) async {
  var changed = false;
  await Navigator.push(
    context,
    MaterialPageRoute<void>(
      builder: (context) => Scaffold(
        body: SafeArea(
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 760),
              child: AssetDetailView(id: id, onChanged: () async => changed = true, onClose: () => Navigator.pop(context)),
            ),
          ),
        ),
      ),
    ),
  );
  return changed;
}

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
    Widget fact(String label, String? value) => value == null || value.isEmpty
        ? const SizedBox.shrink()
        : Padding(
            padding: const EdgeInsets.symmetric(vertical: 4),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                SizedBox(
                  width: 128,
                  child: Text(label, style: const TextStyle(color: Palette.quiet)),
                ),
                Expanded(child: SelectableText(value)),
              ],
            ),
          );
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
                    fact('Held by', row.custodian),
                    fact(
                      'Location',
                      Lookups.path(l.locations, row.locationId).isEmpty ? row.location : Lookups.path(l.locations, row.locationId),
                    ),
                    fact('Department', row.department),
                    fact('Category', row.category),
                    fact('Serial number', row.serialNumber),
                    fact('Manufacturer', row.manufacturer),
                    fact('Model', row.model),
                    for (final f in asset.fields)
                      fact(f.name, switch (f.type) {
                        'Date' => showDate(f.value),
                        'DateTime' => showDate(f.value, time: true),
                        'Checkbox' => f.value == 'true' ? 'Yes' : 'No',
                        _ => f.value,
                      }),
                    fact('Supplier', asset.supplier),
                    fact('Purchased', showDate(asset.purchaseDate)),
                    fact('Price', asset.purchasePrice == null ? null : '${asset.purchasePrice!.toStringAsFixed(2)} ${asset.currency}'),
                    fact('Warranty ends', showDate(row.warrantyExpiry)),
                    fact('Description', asset.description),
                    fact('Notes', asset.notes),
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
              AttachmentsPanel(assetId: row.id),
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

class AttachmentsPanel extends StatefulWidget {
  const AttachmentsPanel({super.key, required this.assetId});
  final String assetId;
  @override
  State<AttachmentsPanel> createState() => _AttachmentsPanelState();
}

class _AttachmentsPanelState extends State<AttachmentsPanel> {
  static const _kinds = [('Photo', 'Photo'), ('SerialLabel', 'Serial label'), ('Damage', 'Damage'), ('Condition', 'Condition')];
  int _shown = 0;
  bool _sending = false;

  Future<void> _add({required bool camera}) async {
    final String name;
    final Uint8List bytes;
    try {
      if (isDesktop) {
        final file = await openFile(
          acceptedTypeGroups: const [
            XTypeGroup(label: 'Photos and PDFs', extensions: ['jpg', 'jpeg', 'png', 'webp', 'pdf']),
          ],
        );
        if (file == null) return;
        (name, bytes) = (file.name, await file.readAsBytes());
      } else {
        // Asking for a size makes iPhones hand over a JPEG instead of HEIC, and keeps uploads small on mobile data.
        final photo = await ImagePicker().pickImage(
          source: camera ? ImageSource.camera : ImageSource.gallery,
          maxWidth: 3000,
          maxHeight: 3000,
          imageQuality: 88,
          requestFullMetadata: false,
        );
        if (photo == null) return;
        (name, bytes) = (photo.name, await photo.readAsBytes());
      }
    } on Exception {
      if (mounted) {
        say(context, camera ? 'Custodia cannot use the camera. Allow it in your device settings.' : 'That file could not be opened.');
      }
      return;
    }
    if (!mounted) return;
    final pdf = name.toLowerCase().endsWith('.pdf');
    // Kept for every retry of this photo, so the server never stores it twice.
    final uploadId = newId();
    final saved = await askAndSave(
      context,
      title: pdf ? 'Add document' : 'Add photo',
      action: 'Upload',
      asks: [
        if (!pdf) const Ask.choice('kind', 'Type', _kinds, initial: 'Photo', required: true),
        const Ask.text('caption', 'Caption'),
      ],
      save: (v) async {
        setState(() => _sending = true);
        try {
          await context.session.api.upload(
            '/api/assets/${widget.assetId}/attachments',
            files: {'file': (name, bytes)},
            fields: {
              'kind': pdf ? 'Document' : v['kind'] as String,
              'uploadId': uploadId,
              if (v['caption'] != null) 'caption': v['caption'] as String,
            },
          );
        } finally {
          if (mounted) setState(() => _sending = false);
        }
      },
    );
    if (saved && mounted) setState(() => _shown++);
  }

  @override
  Widget build(BuildContext context) {
    final session = context.session, api = session.api;
    return Panel(
      title: 'Photos and documents',
      action: !session.can('attachments.write')
          ? null
          : _sending
          ? const SizedBox.square(dimension: 18, child: CircularProgressIndicator(strokeWidth: 2))
          : Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                if (!isDesktop)
                  IconButton(tooltip: 'Take photo', onPressed: () => _add(camera: true), icon: const Icon(Icons.photo_camera_outlined)),
                IconButton(
                  tooltip: 'Choose a file',
                  onPressed: () => _add(camera: false),
                  icon: const Icon(Icons.add_photo_alternate_outlined),
                ),
              ],
            ),
      child: Loader(
        key: ValueKey(_shown),
        load: () async => listOf(await api.get('/api/assets/${widget.assetId}/attachments'), Attachment.new),
        builder: (context, items, reload) => items.isEmpty
            ? const Text('None yet.', style: TextStyle(color: Palette.quiet))
            : Wrap(spacing: 10, runSpacing: 10, children: [for (final a in items) _Thumb(a, reload)]),
      ),
    );
  }
}

ImageProvider _picture(Session session, String id, String size) => session.local != null
    ? ResizeImage(MemoryImage(session.local!.picture(id)), width: size == 'thumbnail' ? 184 : 1600, policy: ResizeImagePolicy.fit)
    : NetworkImage('${session.api.url('/api/attachments/$id/$size')}', headers: session.api.headers());

class _Thumb extends StatelessWidget {
  const _Thumb(this.item, this.reload);
  final Attachment item;
  final Future<void> Function() reload;

  @override
  Widget build(BuildContext context) {
    final session = context.session, api = session.api;
    return Semantics(
      button: true,
      label: item.caption ?? item.fileName,
      child: InkWell(
        onTap: () => showDialog<void>(
          context: context,
          builder: (dialog) => AlertDialog(
            title: Text(item.caption ?? item.fileName),
            content: SizedBox(
              width: 720,
              child: Column(
                mainAxisSize: MainAxisSize.min,
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  if (item.hasThumbnail)
                    Flexible(
                      child: InteractiveViewer(
                        child: Image(
                          image: _picture(session, item.id, 'content'),
                          errorBuilder: (_, _, _) => const Empty('The photo could not be loaded.'),
                        ),
                      ),
                    ),
                  const SizedBox(height: 10),
                  Text(
                    '${words(item.kind)}, added ${showDate(item.createdAt, time: true)}${item.addedBy == null ? '' : ' by ${item.addedBy}'}',
                    style: Theme.of(context).textTheme.bodySmall,
                  ),
                ],
              ),
            ),
            actions: [
              if (session.can('assets.write'))
                TextButton(
                  onPressed: () async {
                    if (!await confirm(
                          dialog,
                          'Delete this ${item.hasThumbnail ? 'photo' : 'document'}?',
                          'It cannot be brought back. The asset history keeps a note that it was deleted.',
                          'Delete',
                        ) ||
                        !dialog.mounted) {
                      return;
                    }
                    if (await attempt(dialog, () => api.delete('/api/attachments/${item.id}', item.version)) && dialog.mounted) {
                      Navigator.pop(dialog);
                      await reload();
                    }
                  },
                  child: const Text('Delete'),
                ),
              if (isDesktop)
                TextButton(
                  onPressed: () => attempt(dialog, () async {
                    final bytes = await api.raw('GET', '/api/attachments/${item.id}/content');
                    if (dialog.mounted) await saveFile(dialog, item.fileName, bytes);
                  }),
                  child: const Text('Save a copy'),
                ),
              FilledButton(onPressed: () => Navigator.pop(dialog), child: const Text('Close')),
            ],
          ),
        ),
        child: Container(
          width: 92,
          height: 92,
          clipBehavior: Clip.antiAlias,
          decoration: BoxDecoration(color: Palette.raised, borderRadius: BorderRadius.circular(5)),
          child: item.hasThumbnail
              ? Image(
                  image: _picture(session, item.id, 'thumbnail'),
                  fit: BoxFit.cover,
                  errorBuilder: (_, _, _) => const Icon(Icons.broken_image_outlined),
                )
              : const Icon(Icons.picture_as_pdf_outlined, size: 34),
        ),
      ),
    );
  }
}
