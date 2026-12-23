import 'package:flutter/material.dart' hide Page;

import '../data/models.dart';
import 'common.dart';
import 'loans_page.dart';
import 'theme.dart';

class ChecklistsPage extends StatefulWidget {
  const ChecklistsPage({super.key});
  @override
  State<ChecklistsPage> createState() => _ChecklistsPageState();
}

class _ChecklistsPageState extends State<ChecklistsPage> {
  bool _closed = false;

  Future<bool> _start(BuildContext context, List<Kit> kits, {required bool returning}) async {
    final person = await pickPerson(context);
    if (person == null || !context.mounted) return false;
    return askAndSave(
      context,
      title: returning ? 'Collect everything from ${person.name}' : 'Onboard ${person.name}',
      action: 'Start checklist',
      asks: [
        if (!returning) Ask.choice('kitId', 'Kit', [for (final k in kits) (k.id, k.name)], required: true),
        const Ask.date('due', 'Due'),
      ],
      save: (v) => context.session.api.post('/api/checklists', {...v, 'kind': returning ? 'Return' : 'Onboarding', 'personId': person.id}),
    );
  }

  Future<bool> _editKit(BuildContext context, [Kit? kit]) {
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

  @override
  Widget build(BuildContext context) {
    final session = context.session, api = session.api;
    return Loader(
      key: ValueKey(_closed),
      load: () async =>
          (listOf(await api.get('/api/checklists', {'closed': _closed}), Checklist.new), listOf(await api.get('/api/kits'), Kit.new)),
      builder: (context, data, reload) {
        final (lists, kits) = data;
        Future<void> then(Future<bool> done) async {
          if (await done) await reload();
        }

        return Page(
          title: 'Checklists',
          actions: [
            FilterChip(label: const Text('Finished'), selected: _closed, onSelected: (v) => setState(() => _closed = v)),
            OutlinedButton(onPressed: () => then(_start(context, kits, returning: true)), child: const Text('Collect equipment')),
            FilledButton(onPressed: () => then(_start(context, kits, returning: false)), child: const Text('Onboard someone')),
          ],
          child: ListView(
            padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
            children: [
              if (lists.isEmpty) Empty(_closed ? 'No finished checklists.' : 'No open checklists.'),
              for (final list in lists) Padding(padding: const EdgeInsets.only(bottom: 14), child: ChecklistCard(list, reload)),
              Panel(
                title: 'Kits',
                action: session.can('structure.write')
                    ? TextButton(onPressed: () => then(_editKit(context)), child: const Text('Add kit'))
                    : null,
                child: kits.isEmpty
                    ? const Text(
                        'A kit lists what a new starter receives. Add one to onboard people.',
                        style: TextStyle(color: Palette.quiet),
                      )
                    : Column(
                        children: [
                          for (final k in kits)
                            ListTile(
                              contentPadding: EdgeInsets.zero,
                              dense: true,
                              title: Text(k.name),
                              subtitle: Text(k.items.map((i) => i['description']).join(', ')),
                              onTap: session.can('structure.write') ? () => then(_editKit(context, k)) : null,
                            ),
                        ],
                      ),
              ),
            ],
          ),
        );
      },
    );
  }
}

class ChecklistCard extends StatelessWidget {
  const ChecklistCard(this.list, this.reload, {super.key});
  final Checklist list;
  final Future<void> Function() reload;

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
          const Ask.choice('condition', 'Condition', [
            ('New', 'New'),
            ('Good', 'Good'),
            ('Fair', 'Fair'),
            ('Poor', 'Poor'),
            ('Broken', 'Broken'),
          ]),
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

    return Panel(
      title: list.title,
      action: Text('${list.done} / ${list.total}', style: Theme.of(context).textTheme.titleMedium),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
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
      ),
    );
  }
}
