import 'dart:async';

import 'package:flutter/material.dart' hide Page;
import 'package:flutter/services.dart';

import '../data/api.dart';
import '../data/assets.dart';
import '../data/models.dart';
import '../data/session.dart';
import 'asset_detail.dart';
import 'asset_form.dart';
import 'common.dart';
import 'labels.dart';
import 'theme.dart';

typedef _Column = ({String title, String? sort, double width, Widget Function(AssetRow) cell});

Widget _plain(String? text) => Text(text ?? '', overflow: TextOverflow.ellipsis, maxLines: 1);

final _columns = <_Column>[
  (title: 'Tag', sort: 'tag', width: 118, cell: (a) => Align(alignment: Alignment.centerLeft, child: TagLabel(a.tag))),
  (title: 'Name', sort: 'name', width: 210, cell: (a) => _plain(a.name)),
  (title: 'Status', sort: 'status', width: 142, cell: (a) => StatusMark(a.status, a.statusKind)),
  (title: 'Location', sort: 'location', width: 160, cell: (a) => _plain(a.location)),
  (title: 'Held by', sort: 'custodian', width: 150, cell: (a) => _plain(a.custodian)),
  (title: 'Category', sort: 'category', width: 120, cell: (a) => _plain(a.category)),
  (title: 'Serial number', sort: null, width: 140, cell: (a) => _plain(a.serialNumber)),
  (title: 'Department', sort: null, width: 150, cell: (a) => _plain(a.department)),
  (title: 'Condition', sort: null, width: 90, cell: (a) => _plain(a.condition)),
  (title: 'Warranty ends', sort: 'warranty', width: 116, cell: (a) => _plain(showDate(a.warrantyExpiry))),
];

/// Holds the filter and the pages fetched so far. Only pages scrolled into view are requested, so a register of any size opens quickly.
class AssetList extends ChangeNotifier {
  AssetList(this.assets);
  static const pageSize = 100;
  final AssetRepository assets;
  AssetFilter filter = const AssetFilter();
  final _rows = <int, AssetRow>{};
  final _asked = <int>{};
  final selected = <String, AssetRow>{};
  int? total;
  ApiError? error;
  int _run = 0;
  bool _gone = false;

  AssetRow? at(int index) {
    final row = _rows[index];
    if (row == null) unawaited(_fetch(index ~/ pageSize));
    return row;
  }

  Future<void> show(AssetFilter next) {
    filter = next;
    selected.clear();
    return reload();
  }

  Future<void> reload() {
    _run++;
    _rows.clear();
    _asked.clear();
    error = null;
    selected.clear();
    return _fetch(0);
  }

  Future<void> _fetch(int page) async {
    if (!_asked.add(page)) return;
    final run = _run;
    try {
      final found = await assets.search(filter, page: page + 1, pageSize: pageSize);
      if (run != _run || _gone) return;
      total = found.total;
      for (final (i, row) in found.items.indexed) {
        _rows[page * pageSize + i] = row;
      }
    } on ApiError catch (e) {
      if (run != _run || _gone) return;
      error = e;
      _asked.remove(page);
    }
    notifyListeners();
  }

  void toggle(AssetRow row) {
    if (selected.remove(row.id) == null) selected[row.id] = row;
    notifyListeners();
  }

  void selectLoaded(bool all) {
    selected.clear();
    if (all) selected.addAll({for (final r in _rows.values) r.id: r});
    notifyListeners();
  }

  @override
  void dispose() {
    _gone = true;
    super.dispose();
  }
}

class AssetsPage extends StatefulWidget {
  const AssetsPage({super.key});
  @override
  State<AssetsPage> createState() => _AssetsPageState();
}

class _AssetsPageState extends State<AssetsPage> {
  late final AssetList _list = AssetList(context.session.assets)..reload();
  final _search = TextEditingController(), _searchFocus = FocusNode(), _gridFocus = FocusNode();
  final _scroll = ScrollController(), _across = ScrollController();
  static const _rowHeight = 38.0;
  Timer? _wait;
  int _cursor = 0;
  String? _openId;

  @override
  void dispose() {
    _wait?.cancel();
    for (final c in <ChangeNotifier>[_list, _search, _searchFocus, _gridFocus, _scroll, _across]) {
      c.dispose();
    }
    super.dispose();
  }

  void _typed(String text) {
    _wait?.cancel();
    _wait = Timer(const Duration(milliseconds: 250), () {
      _cursor = 0;
      _list.show(_list.filter.copy(search: text.trim()));
    });
  }

  Future<void> _open(AssetRow asset) async {
    if (MediaQuery.sizeOf(context).width >= 1240) return setState(() => _openId = asset.id);
    if (await openAsset(context, asset.id)) await _list.reload();
  }

  Future<void> _add() async {
    final id = await editAsset(context);
    if (id == null) return;
    await _list.reload();
    if (mounted && isWide(context)) setState(() => _openId = id);
  }

  void _move(int by) {
    final total = _list.total ?? 0;
    if (total == 0) return;
    setState(() => _cursor = (_cursor + by).clamp(0, total - 1));
    final top = _cursor * _rowHeight, view = _scroll.position;
    if (top < view.pixels) _scroll.jumpTo(top);
    if (top + _rowHeight > view.pixels + view.viewportDimension) {
      _scroll.jumpTo((top + _rowHeight - view.viewportDimension).clamp(0, double.infinity));
    }
  }

  KeyEventResult _key(FocusNode _, KeyEvent event) {
    if (event is KeyUpEvent) return KeyEventResult.ignored;
    final page = _scroll.hasClients ? _scroll.position.viewportDimension ~/ _rowHeight : 10;
    switch (event.logicalKey) {
      case LogicalKeyboardKey.arrowDown:
        _move(1);
      case LogicalKeyboardKey.arrowUp:
        _move(-1);
      case LogicalKeyboardKey.pageDown:
        _move(page);
      case LogicalKeyboardKey.pageUp:
        _move(-page);
      case LogicalKeyboardKey.home:
        _move(-(_list.total ?? 0));
      case LogicalKeyboardKey.end:
        _move(_list.total ?? 0);
      case LogicalKeyboardKey.space:
        if (_list.at(_cursor) case final row?) _list.toggle(row);
      case LogicalKeyboardKey.enter:
        if (_list.at(_cursor) case final row?) _open(row);
      case LogicalKeyboardKey.escape when _openId != null:
        setState(() => _openId = null);
      default:
        return KeyEventResult.ignored;
    }
    return KeyEventResult.handled;
  }

  @override
  Widget build(BuildContext context) {
    final session = context.session, wide = isWide(context);
    return CallbackShortcuts(
      bindings: {
        shortcut(LogicalKeyboardKey.keyF): _searchFocus.requestFocus,
        if (session.can('assets.write')) shortcut(LogicalKeyboardKey.keyN): _add,
        shortcut(LogicalKeyboardKey.keyR): _list.reload,
      },
      child: ListenableBuilder(
        listenable: _list,
        builder: (context, _) => Row(
          children: [
            if (MediaQuery.sizeOf(context).width >= 1100 && session.lookups.locations.isNotEmpty) ...[
              SizedBox(
                width: 226,
                child: LocationTree(
                  nodes: session.lookups.locations,
                  selected: _list.filter.locationId,
                  onSelect: (id) => _list.show(_list.filter.copy(location: (id,))),
                ),
              ),
              const VerticalDivider(),
            ],
            Expanded(
              child: Page(
                title: 'Assets',
                actions: [
                  if (_list.total != null)
                    Padding(
                      padding: const EdgeInsets.symmetric(vertical: 10),
                      child: Text('${_list.total} found', style: const TextStyle(color: Palette.quiet)),
                    ),
                  if (session.can('assets.write'))
                    FilledButton.icon(onPressed: _add, icon: const Icon(Icons.add, size: 18), label: const Text('Add asset')),
                ],
                child: Column(
                  children: [
                    Container(alignment: Alignment.centerLeft, padding: const EdgeInsets.fromLTRB(20, 0, 20, 12), child: _filters(session)),
                    if (_list.selected.isNotEmpty) _BulkBar(_list),
                    const Divider(),
                    Expanded(child: _body(wide)),
                  ],
                ),
              ),
            ),
            if (_openId != null && MediaQuery.sizeOf(context).width >= 1240) ...[
              const VerticalDivider(),
              SizedBox(
                width: 430,
                child: AssetDetailView(
                  key: ValueKey(_openId),
                  id: _openId!,
                  onChanged: _list.reload,
                  onClose: () => setState(() => _openId = null),
                ),
              ),
            ],
          ],
        ),
      ),
    );
  }

  Widget _filters(Session session) {
    final f = _list.filter, l = session.lookups;
    Widget pick(String label, List<(String, String)> choices, String? value, ValueChanged<String?> set) {
      final name = choices.where((c) => c.$1 == value).firstOrNull?.$2;
      return InputChip(
        label: Text(name ?? label),
        selected: value != null,
        showCheckmark: false,
        onDeleted: value == null ? null : () => set(null),
        onPressed: () => showDialog<void>(
          context: context,
          builder: (context) => _Pick(label: label, choices: choices, set: set),
        ),
      );
    }

    final search = TextField(
      controller: _search,
      focusNode: _searchFocus,
      onChanged: _typed,
      onSubmitted: (_) => _gridFocus.requestFocus(),
      decoration: const InputDecoration(hintText: 'Tag, name, serial number, person or place', prefixIcon: Icon(Icons.search, size: 20)),
    );
    final chips = [
      pick('Status', [for (final s in l.statuses) (s.id, s.name)], f.statusId, (v) => _list.show(f.copy(status: (v,)))),
      pick('Category', nodeChoices(l.categories), f.categoryId, (v) => _list.show(f.copy(category: (v,)))),
      if (MediaQuery.sizeOf(context).width < 1100)
        pick('Location', nodeChoices(l.locations), f.locationId, (v) => _list.show(f.copy(location: (v,)))),
      pick('Department', nodeChoices(l.departments), f.departmentId, (v) => _list.show(f.copy(department: (v,)))),
      FilterChip(
        label: const Text('Archived'),
        selected: f.archived,
        onSelected: (v) => _list.show(f.copy(archived: v)),
      ),
      _Views(
        filter: f,
        apply: (next) {
          _search.text = next.search;
          _list.show(next);
        },
      ),
    ];
    if (isWide(context)) {
      return Wrap(
        spacing: 8,
        runSpacing: 8,
        crossAxisAlignment: WrapCrossAlignment.center,
        children: [
          SizedBox(width: 340, child: search),
          ...chips,
        ],
      );
    }
    // One row that slides sideways, so the list keeps most of a phone's screen.
    return Column(
      children: [
        search,
        const SizedBox(height: 8),
        SingleChildScrollView(
          scrollDirection: Axis.horizontal,
          child: Row(spacing: 8, children: chips),
        ),
      ],
    );
  }

  Widget _body(bool wide) {
    if (_list.error != null) {
      return Center(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(_list.error!.message),
            const SizedBox(height: 12),
            OutlinedButton(onPressed: _list.reload, child: const Text('Try again')),
          ],
        ),
      );
    }
    final total = _list.total;
    if (total == null) return const Center(child: CircularProgressIndicator());
    if (total == 0) return const Empty('No assets match. Clear a filter, or add the first asset.');
    if (!wide) {
      return RefreshIndicator(
        onRefresh: _list.reload,
        child: ListView.separated(
          itemCount: total,
          separatorBuilder: (_, _) => const Divider(),
          itemBuilder: (context, i) {
            final a = _list.at(i);
            if (a == null) return const SizedBox(height: 76);
            return ListTile(
              selected: _list.selected.containsKey(a.id),
              selectedTileColor: Palette.raised,
              onLongPress: () => _list.toggle(a),
              onTap: () => _list.selected.isEmpty ? _open(a) : _list.toggle(a),
              title: Row(
                children: [
                  Flexible(child: TagLabel(a.tag)),
                  const SizedBox(width: 10),
                  Expanded(child: Text(a.name, overflow: TextOverflow.ellipsis)),
                ],
              ),
              subtitle: Padding(
                padding: const EdgeInsets.only(top: 5),
                child: Row(
                  children: [
                    Flexible(child: StatusMark(a.status, a.statusKind)),
                    const SizedBox(width: 14),
                    Expanded(child: Text(a.custodian ?? a.location ?? '', overflow: TextOverflow.ellipsis)),
                  ],
                ),
              ),
            );
          },
        ),
      );
    }
    return LayoutBuilder(
      builder: (context, box) {
        final needed = _columns.fold(48.0, (sum, c) => sum + c.width), width = needed > box.maxWidth ? needed : box.maxWidth;
        // Spare width goes to the name column.
        double widthOf(_Column c) => c.title == 'Name' ? c.width + width - needed : c.width;
        return Scrollbar(
          controller: _across,
          child: SingleChildScrollView(
            controller: _across,
            scrollDirection: Axis.horizontal,
            child: SizedBox(
              width: width,
              child: Column(
                children: [
                  Container(
                    height: 36,
                    color: Palette.panel,
                    child: Row(
                      children: [
                        SizedBox(
                          width: 48,
                          child: Checkbox(
                            tristate: true,
                            value: _list.selected.isEmpty ? false : null,
                            onChanged: (_) => _list.selectLoaded(_list.selected.isEmpty),
                            semanticLabel: 'Select all loaded',
                          ),
                        ),
                        for (final c in _columns) SizedBox(width: widthOf(c), child: _heading(c)),
                      ],
                    ),
                  ),
                  const Divider(),
                  Expanded(
                    child: Focus(
                      focusNode: _gridFocus,
                      autofocus: true,
                      onKeyEvent: _key,
                      child: Scrollbar(
                        controller: _scroll,
                        notificationPredicate: (n) => n.depth == 0,
                        child: ListView.builder(
                          controller: _scroll,
                          itemExtent: _rowHeight,
                          itemCount: total,
                          itemBuilder: (context, i) {
                            final a = _list.at(i);
                            if (a == null) return const SizedBox();
                            final chosen = _list.selected.containsKey(a.id);
                            return InkWell(
                              canRequestFocus: false,
                              onTap: () {
                                _gridFocus.requestFocus();
                                setState(() => _cursor = i);
                                _open(a);
                              },
                              child: Container(
                                decoration: BoxDecoration(
                                  color: a.id == _openId
                                      ? Palette.raised
                                      : chosen
                                      ? Palette.panel
                                      : null,
                                  border: Border(
                                    bottom: const BorderSide(color: Palette.panel),
                                    left: BorderSide(width: 3, color: i == _cursor ? Palette.label : Colors.transparent),
                                  ),
                                ),
                                child: Row(
                                  children: [
                                    SizedBox(
                                      width: 45,
                                      child: Checkbox(value: chosen, onChanged: (_) => _list.toggle(a), semanticLabel: 'Select ${a.tag}'),
                                    ),
                                    for (final c in _columns)
                                      SizedBox(
                                        width: widthOf(c),
                                        child: Padding(padding: const EdgeInsets.only(right: 12), child: c.cell(a)),
                                      ),
                                  ],
                                ),
                              ),
                            );
                          },
                        ),
                      ),
                    ),
                  ),
                ],
              ),
            ),
          ),
        );
      },
    );
  }

  Widget _heading(_Column c) {
    final f = _list.filter, active = c.sort != null && f.sort == c.sort;
    final label = Row(
      children: [
        Flexible(
          child: Text(
            c.title,
            overflow: TextOverflow.ellipsis,
            style: TextStyle(color: active ? Palette.text : Palette.quiet, fontWeight: FontWeight.w600, fontSize: 13),
          ),
        ),
        if (active) Icon(f.descending ? Icons.arrow_drop_down : Icons.arrow_drop_up, size: 18),
      ],
    );
    return c.sort == null
        ? label
        : InkWell(
            onTap: () => _list.show(f.copy(sort: c.sort, descending: active && !f.descending)),
            child: SizedBox(height: 36, child: label),
          );
  }
}

class _Pick extends StatelessWidget {
  const _Pick({required this.label, required this.choices, required this.set});
  final String label;
  final List<(String, String)> choices;
  final ValueChanged<String?> set;
  @override
  Widget build(BuildContext context) => SimpleDialog(
    title: Text(label),
    children: [
      if (choices.isEmpty) const Empty('None set up yet.'),
      for (final (id, name) in choices)
        SimpleDialogOption(
          onPressed: () {
            Navigator.pop(context);
            set(id);
          },
          child: Text(name),
        ),
    ],
  );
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
  const _BulkBar(this.list);
  final AssetList list;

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
                final archived = !list.filter.archived, chosen = list.selected.values.toList(), verb = archived ? 'Archive' : 'Restore';
                if (!await confirm(
                      context,
                      '$verb ${chosen.length} assets?',
                      archived ? 'They leave the register but keep their history, and can be restored.' : 'They return to the register.',
                      verb,
                    ) ||
                    !context.mounted) {
                  return;
                }
                if (await attempt(
                  context,
                  () => session.assets.editMany(chosen, {'archived': archived}),
                  done: '${chosen.length} assets ${archived ? 'archived' : 'restored'}',
                )) {
                  await list.reload();
                }
              },
              child: Text(list.filter.archived ? 'Restore' : 'Archive'),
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
