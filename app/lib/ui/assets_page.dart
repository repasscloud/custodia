import 'package:flutter/material.dart' hide Page;

import '../data/assets.dart';
import '../data/models.dart';
import 'asset_detail.dart';
import 'asset_form.dart';
import 'common.dart';
import 'labels.dart';
import 'photos.dart';
import 'table.dart';
import 'theme.dart';

final _columns = <TableColumn<AssetRow>>[
  (
    title: 'Photo',
    sort: null,
    width: 54,
    grow: false,
    cell: (a) => a.photoId == null ? const SizedBox() : Align(alignment: Alignment.centerLeft, child: Thumbnail(a.photoId!, size: 28)),
  ),
  (title: 'Tag', sort: 'tag', width: 118, grow: false, cell: (a) => tagCell(a.tag)),
  (title: 'Name', sort: 'name', width: 210, grow: true, cell: (a) => plainCell(a.name)),
  (title: 'Status', sort: 'status', width: 142, grow: false, cell: (a) => StatusMark(a.status, a.statusKind)),
  (title: 'Location', sort: 'location', width: 160, grow: false, cell: (a) => plainCell(a.location)),
  (title: 'Held by', sort: 'custodian', width: 150, grow: false, cell: (a) => plainCell(a.custodian)),
  (title: 'Category', sort: 'category', width: 120, grow: false, cell: (a) => plainCell(a.category)),
  (title: 'Serial number', sort: null, width: 140, grow: false, cell: (a) => plainCell(a.serialNumber)),
  (title: 'Department', sort: null, width: 150, grow: false, cell: (a) => plainCell(a.department)),
  (title: 'Condition', sort: null, width: 90, grow: false, cell: (a) => plainCell(a.condition)),
  (title: 'Warranty ends', sort: 'warranty', width: 116, grow: false, cell: (a) => plainCell(showDate(a.warrantyExpiry))),
];

class AssetsPage extends StatefulWidget {
  const AssetsPage({super.key});
  @override
  State<AssetsPage> createState() => _AssetsPageState();
}

class _AssetsPageState extends State<AssetsPage> {
  AssetFilter _filter = const AssetFilter();
  late final RowList<AssetRow> _list = RowList(
    fetch: (page, size) => context.session.assets.search(_filter, page: page, pageSize: size),
    idOf: (a) => a.id,
  )..reload();
  final _search = TextEditingController();

  @override
  void dispose() {
    _list.dispose();
    _search.dispose();
    super.dispose();
  }

  void _show(AssetFilter next) {
    setState(() => _filter = next);
    _list.restart();
  }

  Future<void> _add() async {
    final id = await editAsset(context);
    if (id == null || !mounted) return; // a resize can replace this page while the form is open
    await _list.reload();
    if (mounted && isWide(context)) _list.open(id);
  }

  @override
  Widget build(BuildContext context) {
    final session = context.session, f = _filter, l = session.lookups, tree = MediaQuery.sizeOf(context).width >= 1100;
    return TablePage<AssetRow>(
      title: 'Assets',
      list: _list,
      columns: _columns,
      compact: (a) => CompactRow(
        leading: a.photoId == null ? null : Thumbnail(a.photoId!, size: 48),
        tag: a.tag,
        title: a.name,
        details: [
          StatusMark(a.status, a.statusKind),
          Text(a.custodian ?? a.location ?? '', overflow: TextOverflow.ellipsis),
        ],
      ),
      nameOf: (a) => a.tag,
      detail: assetDetail,
      search: _search,
      searchHint: 'Tag, name, serial number, person or place',
      onSearch: (text) => _show(f.copy(search: text)),
      empty: 'No assets match. Clear a filter, or add the first asset.',
      sort: f.sort,
      descending: f.descending,
      onSort: (sort, descending) => _show(f.copy(sort: sort, descending: descending)),
      selectable: true,
      onAdd: session.can('assets.write') ? _add : null,
      leading: tree && l.locations.isNotEmpty
          ? LocationTree(
              nodes: l.locations,
              selected: f.locationId,
              onSelect: (id) => _show(f.copy(location: (id,))),
            )
          : null,
      bar: ListenableBuilder(
        listenable: _list,
        builder: (_, _) => _list.selected.isEmpty ? const SizedBox.shrink() : _BulkBar(_list, archived: f.archived),
      ),
      actions: [
        if (session.can('assets.write'))
          FilledButton.icon(onPressed: _add, icon: const Icon(Icons.add, size: 18), label: const Text('Add asset')),
      ],
      filters: [
        PickFilter(
          label: 'Status',
          choices: [for (final s in l.statuses) (s.id, s.name)],
          value: f.statusId,
          onChanged: (v) => _show(f.copy(status: (v,))),
        ),
        PickFilter(
          label: 'Category',
          choices: nodeChoices(l.categories),
          value: f.categoryId,
          onChanged: (v) => _show(f.copy(category: (v,))),
        ),
        if (!tree)
          PickFilter(
            label: 'Location',
            choices: nodeChoices(l.locations),
            value: f.locationId,
            onChanged: (v) => _show(f.copy(location: (v,))),
          ),
        PickFilter(
          label: 'Department',
          choices: nodeChoices(l.departments),
          value: f.departmentId,
          onChanged: (v) => _show(f.copy(department: (v,))),
        ),
        FilterChip(
          label: const Text('Archived'),
          selected: f.archived,
          onSelected: (v) => _show(f.copy(archived: v)),
        ),
        _Views(
          filter: f,
          apply: (next) {
            _search.text = next.search;
            _show(next);
          },
        ),
      ],
    );
  }
}

/// Filters the user named and kept on this device.
class _Views extends StatelessWidget {
  const _Views({required this.filter, required this.apply});
  final AssetFilter filter;
  final ValueChanged<AssetFilter> apply;

  @override
  Widget build(BuildContext context) => ActionChip(
    avatar: const Icon(Icons.bookmark_border, size: 18),
    label: const Text('Saved views'),
    onPressed: () async {
      final session = context.session, views = await session.savedViews();
      if (!context.mounted) return;
      await showDialog<void>(
        context: context,
        builder: (dialog) => SimpleDialog(
          title: const Text('Saved views'),
          children: [
            if (views.isEmpty)
              const Padding(
                padding: EdgeInsets.symmetric(horizontal: 24, vertical: 8),
                child: Text('Set some filters, then save them here to use again.', style: TextStyle(color: Palette.quiet)),
              ),
            for (final view in views)
              ListTile(
                contentPadding: const EdgeInsets.symmetric(horizontal: 24),
                title: Text(view.$1),
                onTap: () {
                  Navigator.pop(dialog);
                  apply(view.$2);
                },
                trailing: IconButton(
                  tooltip: 'Remove ${view.$1}',
                  icon: const Icon(Icons.delete_outline, size: 18),
                  onPressed: () async {
                    await session.saveViews([
                      for (final v in views)
                        if (v != view) v,
                    ]);
                    if (dialog.mounted) Navigator.pop(dialog);
                  },
                ),
              ),
            Padding(
              padding: const EdgeInsets.fromLTRB(24, 12, 24, 0),
              child: OutlinedButton(
                onPressed: () async {
                  Navigator.pop(dialog);
                  await askAndSave(
                    context,
                    title: 'Save this view',
                    action: 'Save view',
                    asks: const [Ask.text('name', 'Name', required: true)],
                    save: (v) => session.saveViews([...views.where((x) => x.$1 != v['name']), (v['name'] as String, filter)]),
                  );
                },
                child: const Text('Save current filters'),
              ),
            ),
          ],
        ),
      );
    },
  );
}

class _BulkBar extends StatelessWidget {
  const _BulkBar(this.list, {required this.archived});
  final RowList<AssetRow> list;

  /// Whether the list shows archived assets, which can be restored.
  final bool archived;

  Future<void> _edit(BuildContext context, String title, Ask ask, {bool reason = false}) async {
    final chosen = list.selected.values.toList();
    final saved = await askAndSave(
      context,
      title: '$title for ${chosen.length} assets',
      action: 'Change ${chosen.length} assets',
      asks: [ask, if (reason) const Ask.text('reason', 'Reason')],
      save: (v) => context.session.assets.editMany(chosen, v),
    );
    if (!saved) return;
    if (context.mounted) say(context, '${chosen.length} assets changed');
    await list.reload();
  }

  @override
  Widget build(BuildContext context) {
    final session = context.session, l = session.lookups;
    return Container(
      color: Palette.raised,
      width: double.infinity,
      padding: const EdgeInsets.symmetric(horizontal: 20, vertical: 6),
      child: Wrap(
        spacing: 6,
        crossAxisAlignment: WrapCrossAlignment.center,
        children: [
          Text('${list.selected.length} selected'),
          const SizedBox(width: 8),
          if (session.can('assets.write')) ...[
            TextButton(
              onPressed: () => _edit(
                context,
                'Status',
                Ask.choice('statusId', 'Status', [
                  for (final s in l.statuses)
                    if (s.isActive) (s.id, s.name),
                ], required: true),
                reason: true,
              ),
              child: const Text('Status'),
            ),
            TextButton(
              onPressed: () => _edit(context, 'Location', Ask.choice('locationId', 'Location', nodeChoices(l.locations), required: true)),
              child: const Text('Location'),
            ),
            TextButton(
              onPressed: () =>
                  _edit(context, 'Department', Ask.choice('departmentId', 'Department', nodeChoices(l.departments), required: true)),
              child: const Text('Department'),
            ),
            TextButton(
              onPressed: () => _edit(context, 'Category', Ask.choice('categoryId', 'Category', nodeChoices(l.categories), required: true)),
              child: const Text('Category'),
            ),
          ],
          if (session.can('assets.archive'))
            TextButton(
              onPressed: () async {
                final archive = !archived, chosen = list.selected.values.toList(), verb = archive ? 'Archive' : 'Restore';
                if (!await confirm(
                      context,
                      '$verb ${chosen.length} assets?',
                      archive ? 'They leave the register but keep their history, and can be restored.' : 'They return to the register.',
                      verb,
                    ) ||
                    !context.mounted) {
                  return;
                }
                if (await attempt(
                  context,
                  () => session.assets.editMany(chosen, {'archived': archive}),
                  done: '${chosen.length} assets ${archive ? 'archived' : 'restored'}',
                )) {
                  await list.reload();
                }
              },
              child: Text(archived ? 'Restore' : 'Archive'),
            ),
          if (isDesktop && !session.isLocal && session.can('assets.write'))
            TextButton(onPressed: () => printLabels(context, list.selected.values.toList()), child: const Text('Print labels')),
          TextButton(onPressed: () => list.selectLoaded(false), child: const Text('Clear selection')),
        ],
      ),
    );
  }
}

class LocationTree extends StatefulWidget {
  const LocationTree({super.key, required this.nodes, required this.selected, required this.onSelect});
  final List<Node> nodes;
  final String? selected;
  final ValueChanged<String?> onSelect;
  @override
  State<LocationTree> createState() => _LocationTreeState();
}

class _LocationTreeState extends State<LocationTree> {
  final _closed = <String>{};

  static IconData _icon(String? kind) => switch (kind) {
    'Site' => Icons.place_outlined,
    'Building' => Icons.apartment,
    'Floor' => Icons.layers_outlined,
    'Storage' => Icons.warehouse_outlined,
    'Transit' => Icons.local_shipping_outlined,
    _ => Icons.meeting_room_outlined,
  };

  @override
  Widget build(BuildContext context) {
    final children = <String?, List<Node>>{};
    for (final n in widget.nodes) {
      if (n.isActive) (children[n.parentId] ??= []).add(n);
    }
    final rows = <Widget>[];
    void add(String? parent, int depth) {
      for (final n in children[parent] ?? const <Node>[]) {
        final branch = children.containsKey(n.id), open = !_closed.contains(n.id);
        rows.add(
          _row(
            n.name,
            _icon(n.kind),
            depth,
            n.id == widget.selected,
            () => widget.onSelect(n.id == widget.selected ? null : n.id),
            branch
                ? IconButton(
                    padding: EdgeInsets.zero,
                    iconSize: 18,
                    tooltip: open ? 'Collapse ${n.name}' : 'Expand ${n.name}',
                    icon: Icon(open ? Icons.expand_more : Icons.chevron_right),
                    onPressed: () => setState(() => open ? _closed.add(n.id) : _closed.remove(n.id)),
                  )
                : null,
          ),
        );
        if (branch && open && depth < 20) add(n.id, depth + 1);
      }
    }

    add(null, 0);
    return Material(
      color: Palette.base,
      child: ListView(
        padding: const EdgeInsets.fromLTRB(6, 18, 6, 18),
        children: [_row('Everywhere', Icons.public, 0, widget.selected == null, () => widget.onSelect(null), null), ...rows],
      ),
    );
  }

  Widget _row(String name, IconData icon, int depth, bool selected, VoidCallback tap, Widget? toggle) => InkWell(
    onTap: tap,
    borderRadius: BorderRadius.circular(5),
    child: Container(
      height: 32,
      padding: EdgeInsets.only(left: depth * 14.0),
      decoration: BoxDecoration(color: selected ? Palette.raised : null, borderRadius: BorderRadius.circular(5)),
      child: Row(
        children: [
          SizedBox(width: 26, child: toggle),
          Icon(icon, size: 17, color: Palette.quiet),
          const SizedBox(width: 7),
          Expanded(child: Text(name, overflow: TextOverflow.ellipsis)),
        ],
      ),
    ),
  );
}
