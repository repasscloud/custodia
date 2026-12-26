import 'package:flutter/material.dart' hide Page;

import '../data/models.dart';
import 'common.dart';
import 'loans_page.dart';
import 'table.dart';
import 'theme.dart';

class ChecklistsPage extends StatelessWidget {
  const ChecklistsPage({super.key});
  @override
  Widget build(BuildContext context) =>
      const TabbedPage(title: 'Checklists', tabs: [('Checklists', _ChecklistsTab()), ('Kits', _KitsTab())]);
}

const _kinds = [('Onboarding', 'Onboarding'), ('Return', 'Return')];

class _ChecklistsTab extends StatefulWidget {
  const _ChecklistsTab();
  @override
  State<_ChecklistsTab> createState() => _ChecklistsTabState();
}

class _ChecklistsTabState extends State<_ChecklistsTab> {
  static const _shows = [('open', 'Open'), ('overdue', 'Overdue'), ('finished', 'Finished'), ('all', 'All')];
  String _show = 'open', _text = '', _sort = 'due';
  String? _kind;
  bool _descending = false;
  final _search = TextEditingController();
  late final RowList<Checklist> _list = RowList(
    fetch: (page, size) async => Paged.of(
      await context.session.api.get('/api/checklists/search', {
        'show': _show,
        'kind': _kind,
        'search': _text,
        'sort': _sort,
        'descending': _descending,
        'page': page,
        'pageSize': size,
      }),
      Checklist.new,
    ),
    idOf: (c) => c.id,
  )..reload();

  @override
  void dispose() {
    _list.dispose();
    _search.dispose();
    super.dispose();
  }

  void _change(VoidCallback change) {
    setState(change);
    _list.restart();
  }

  Future<void> _start({required bool returning}) async {
    final api = context.session.api;
    var kits = <Kit>[];
    if (!returning) {
      if (!await attempt(context, () async => kits = listOf(await api.get('/api/kits'), Kit.new)) || !mounted) return;
      if (kits.isEmpty) return say(context, 'Add a kit first, on the Kits tab. It lists what a new starter receives.');
    }
    final person = await pickPerson(context, leavers: returning);
    if (person == null || !mounted) return;
    String? id;
    final saved = await askAndSave(
      context,
      title: returning ? 'Collect everything from ${person.name}' : 'Onboard ${person.name}',
      action: 'Start checklist',
      asks: [
        if (!returning) Ask.choice('kitId', 'Kit', [for (final k in kits) (k.id, k.name)], required: true),
        const Ask.date('due', 'Due'),
      ],
      save: (v) async =>
          id = (await api.post('/api/checklists', {...v, 'kind': returning ? 'Return' : 'Onboarding', 'personId': person.id}))['id'],
    );
    if (!saved || !mounted) return;
    await _list.reload();
    // Straight into the new checklist, ready to tick.
    if (mounted) await openRow(context, _list, id!, checklistDetail);
  }

  @override
  Widget build(BuildContext context) => TablePage<Checklist>(
    list: _list,
    columns: [
      (title: 'Person', sort: 'person', width: 190, grow: false, cell: (c) => plainCell(c.person)),
      (title: 'Checklist', sort: 'title', width: 200, grow: true, cell: (c) => plainCell(c.title)),
      (title: 'Type', sort: null, width: 110, grow: false, cell: (c) => plainCell(words(c.kind))),
      (title: 'Progress', sort: null, width: 170, grow: false, cell: _Progress.new),
      (
        title: 'Due',
        sort: 'due',
        width: 110,
        grow: false,
        cell: (c) => plainCell(showDate(c.due), color: c.isOverdue ? Palette.bad : null),
      ),
      (title: 'Status', sort: null, width: 100, grow: false, cell: _ChecklistState.new),
    ],
    compact: (c) => CompactRow(
      title: c.title,
      details: [
        _ChecklistState(c),
        Text([if (c.due != null) 'due ${showDate(c.due)}', '${c.done} / ${c.total}'].join(', '), overflow: TextOverflow.ellipsis),
      ],
    ),
    nameOf: (c) => c.title,
    detail: checklistDetail,
    search: _search,
    searchHint: 'Person, email, ID or title',
    onSearch: (text) => _change(() => _text = text),
    empty: 'No checklists match. Clear the search, or choose All.',
    sort: _sort,
    descending: _descending,
    onSort: (sort, descending) => _change(() {
      _sort = sort;
      _descending = descending;
    }),
    onAdd: () => _start(returning: false),
    filters: [
      ...oneOf(_shows, _show, (v) => _change(() => _show = v)),
      PickFilter(label: 'Type', choices: _kinds, value: _kind, onChanged: (v) => _change(() => _kind = v)),
    ],
    actions: [
      OutlinedButton(onPressed: () => _start(returning: true), child: const Text('Collect equipment')),
      FilledButton(onPressed: () => _start(returning: false), child: const Text('Onboard someone')),
    ],
  );
}

class _ChecklistState extends StatelessWidget {
  const _ChecklistState(this.list);
  final Checklist list;
  @override
  Widget build(BuildContext context) =>
      plainCell(list.isOverdue ? 'Overdue' : words(list.status), color: list.isOverdue ? Palette.bad : null);
}

class _Progress extends StatelessWidget {
  const _Progress(this.list);
  final Checklist list;
  @override
  Widget build(BuildContext context) => Row(
    children: [
      Expanded(child: ProgressBar(list.total == 0 ? 1 : list.done / list.total, Palette.good)),
      const SizedBox(width: 10),
      Text('${list.done} / ${list.total}'),
    ],
  );
}

class _KitsTab extends StatelessWidget {
  const _KitsTab();

  Future<bool> _edit(BuildContext context, [Kit? kit]) {
    final api = context.session.api, categories = nodeChoices(context.session.lookups.categories);
    return askAndSave(
      context,
      title: kit == null ? 'Add kit' : 'Edit ${kit.name}',
      action: kit == null ? 'Add kit' : 'Save changes',
      asks: [
        Ask.text('name', 'Name', initial: kit?.name, required: true),
        Ask.text('items', 'Items, one per line', initial: kit?.items.map((i) => i['description']).join('\n'), required: true, lines: 8),
      ],
      save: (v) {
        final old = {for (final i in kit?.items ?? const []) (i['description'] as String).toLowerCase(): i['categoryId']};
        final items = [
          for (final line in (v['items'] as String).split('\n').map((l) => l.trim()).where((l) => l.isNotEmpty))
            {
              'description': line,
              // An item named like a category only accepts assets from it.
              'categoryId':
                  old[line.toLowerCase()] ??
                  categories.where((c) => c.$2.split(' > ').last.toLowerCase() == line.toLowerCase()).firstOrNull?.$1,
            },
        ];
        final body = {'name': v['name'], 'items': items};
        return kit == null ? api.post('/api/kits', body) : api.put('/api/kits/${kit.id}', body, kit.version);
      },
    );
  }

  Future<bool> _delete(BuildContext context, Kit kit) async =>
      await confirm(context, 'Delete ${kit.name}?', 'Checklists already started from it stay as they are.', 'Delete') &&
      context.mounted &&
      await attempt(context, () => context.session.api.delete('/api/kits/${kit.id}', kit.version), done: 'Deleted ${kit.name}');

  @override
  Widget build(BuildContext context) => Loader(
    load: () async => listOf(await context.session.api.get('/api/kits'), Kit.new),
    builder: (context, kits, reload) {
      final write = context.session.can('structure.write');
      Future<void> then(Future<bool> done) async {
        if (await done) await reload();
      }

      return ListView(
        padding: const EdgeInsets.all(20),
        children: [
          if (write)
            Align(
              alignment: Alignment.centerLeft,
              child: FilledButton.icon(
                onPressed: () => then(_edit(context)),
                icon: const Icon(Icons.add, size: 18),
                label: const Text('Add kit'),
              ),
            ),
          const SizedBox(height: 12),
          if (kits.isEmpty)
            const Empty('A kit lists what a new starter receives. Add one to onboard people.')
          else
            Card(
              clipBehavior: Clip.antiAlias,
              child: Column(
                children: [
                  for (final k in kits)
                    ListTile(
                      title: Text(k.name),
                      subtitle: Text(k.items.map((i) => i['description']).join(', '), maxLines: 2, overflow: TextOverflow.ellipsis),
                      onTap: write ? () => then(_edit(context, k)) : null,
                      trailing: write
                          ? IconButton(
                              tooltip: 'Delete ${k.name}',
                              icon: const Icon(Icons.delete_outline, size: 18),
                              onPressed: () => then(_delete(context, k)),
                            )
                          : null,
                    ),
                ],
              ),
            ),
        ],
      );
    },
  );
}

Widget checklistDetail(BuildContext context, String id, Future<void> Function() onChanged, VoidCallback onClose) => Loader(
  load: () async => Checklist(await context.session.api.get('/api/checklists/$id')),
  builder: (context, list, reload) => _ChecklistDetail(list, () async {
    await reload();
    await onChanged();
  }, onClose),
);

class _ChecklistDetail extends StatelessWidget {
  const _ChecklistDetail(this.list, this.reload, this.onClose);
  final Checklist list;
  final Future<void> Function() reload;
  final VoidCallback onClose;

  bool get _open => list.status == 'Open';

  Future<bool> _complete(BuildContext context, ChecklistItem item) async {
    final api = context.session.api, path = '/api/checklists/${list.id}/items/${item.id}/complete';
    if (list.kind == 'Return') {
      return askAndSave(
        context,
        title: 'Return ${item.assetTag ?? item.description}',
        action: 'Return',
        asks: [
          Ask.choice('locationId', 'Location', nodeChoices(context.session.lookups.locations)),
          const Ask.choice('condition', 'Condition', conditions),
        ],
        save: (v) => api.post(path, v),
      );
    }
    // Things that are not tracked as assets, such as a building pass, are simply ticked.
    if (item.categoryId == null) return attempt(context, () => api.post(path));
    final asset = await findAsset(context, item.description);
    if (asset == null || !context.mounted) return false;
    return attempt(context, () => api.post(path, {'assetId': asset.id}), done: '${asset.tag} handed over');
  }

  @override
  Widget build(BuildContext context) {
    final api = context.session.api;
    Future<void> then(Future<bool> done) async {
      if (await done) await reload();
    }

    return DetailFrame(
      heading: Text(list.title, style: Theme.of(context).textTheme.titleLarge),
      action: Text('${list.done} / ${list.total}', style: Theme.of(context).textTheme.titleMedium),
      onClose: onClose,
      children: [
        Text(
          [if (list.due != null) 'Due ${showDate(list.due)}', if (!_open) words(list.status)].join(', '),
          style: const TextStyle(color: Palette.quiet),
        ),
        const SizedBox(height: 8),
        ProgressBar(list.total == 0 ? 1 : list.done / list.total, Palette.good),
        const SizedBox(height: 6),
        for (final i in list.items)
          ListTile(
            contentPadding: EdgeInsets.zero,
            dense: true,
            leading: Icon(
              i.skipReason != null
                  ? Icons.remove_circle_outline
                  : i.isDone
                  ? Icons.check_circle
                  : Icons.circle_outlined,
              color: i.isDone && i.skipReason == null ? Palette.good : Palette.done,
            ),
            title: Text([i.description, ?i.assetTag].join(': ')),
            subtitle: i.skipReason != null
                ? Text('Skipped: ${i.skipReason}')
                : i.doneBy != null
                ? Text('Done by ${i.doneBy}')
                : null,
            onTap: _open && !i.isDone && i.skipReason == null ? () => then(_complete(context, i)) : null,
            trailing: _open && !i.isDone && i.skipReason == null
                ? TextButton(
                    onPressed: () => then(
                      askAndSave(
                        context,
                        title: 'Skip ${i.description}',
                        action: 'Skip',
                        asks: const [Ask.text('reason', 'Reason', required: true)],
                        save: (v) => api.post('/api/checklists/${list.id}/items/${i.id}/skip', v),
                      ),
                    ),
                    child: const Text('Skip'),
                  )
                : null,
          ),
        if (_open)
          Wrap(
            spacing: 8,
            children: [
              FilledButton(
                onPressed: list.done < list.total
                    ? null
                    : () => then(attempt(context, () => api.post('/api/checklists/${list.id}/complete'), done: 'Checklist finished')),
                child: const Text('Finish'),
              ),
              if (list.kind == 'Return')
                TextButton(
                  onPressed: () => then(attempt(context, () => api.post('/api/checklists/${list.id}/refresh'))),
                  child: const Text('Check for newer items'),
                ),
              TextButton(
                onPressed: () async {
                  if (await confirm(
                        context,
                        'Cancel this checklist?',
                        'Items already handed over or returned stay as they are.',
                        'Cancel checklist',
                      ) &&
                      context.mounted) {
                    await then(attempt(context, () => api.post('/api/checklists/${list.id}/cancel')));
                  }
                },
                child: const Text('Cancel checklist'),
              ),
            ],
          ),
      ],
    );
  }
}
