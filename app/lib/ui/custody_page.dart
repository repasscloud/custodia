import 'package:flutter/material.dart' hide Page;

import '../data/models.dart';
import 'asset_detail.dart';
import 'common.dart';
import 'scan.dart';
import 'theme.dart';

class LoansPage extends StatefulWidget {
  const LoansPage({super.key});
  @override
  State<LoansPage> createState() => _LoansPageState();
}

class _LoansPageState extends State<LoansPage> {
  String _show = 'open';

  @override
  Widget build(BuildContext context) {
    final session = context.session, api = session.api;
    return Loader(
      key: ValueKey(_show),
      load: () async => Paged.of(await api.get('/api/loans', {'show': _show, 'pageSize': 200}), Loan.new),
      builder: (context, page, reload) {
        Future<void> then(Future<bool> done) async {
          if (await done) await reload();
        }

        List<Widget> actions(Loan loan) => [
          if (loan.status == 'Reserved')
            TextButton(
              onPressed: () =>
                  then(attempt(context, () => api.post('/api/loans/${loan.id}/lend', null, loan.version), done: 'Lent to ${loan.person}')),
              child: const Text('Hand over'),
            ),
          if (loan.status == 'OnLoan') ...[
            TextButton(
              onPressed: () => then(
                askAndSave(
                  context,
                  title: 'Return ${loan.assetTag}',
                  action: 'Return',
                  asks: [
                    Ask.choice('locationId', 'Location', nodeChoices(session.lookups.locations)),
                    const Ask.choice('condition', 'Condition', [
                      ('New', 'New'),
                      ('Good', 'Good'),
                      ('Fair', 'Fair'),
                      ('Poor', 'Poor'),
                      ('Broken', 'Broken'),
                    ]),
                    const Ask.text('note', 'Note'),
                  ],
                  save: (v) => api.post('/api/loans/${loan.id}/return', v, loan.version),
                ),
              ),
              child: const Text('Return'),
            ),
            if (loan.confirmedAt == null)
              TextButton(
                onPressed: () =>
                    then(attempt(context, () => api.post('/api/loans/${loan.id}/confirm', null, loan.version), done: 'Receipt recorded')),
                child: const Text('Confirm receipt'),
              ),
          ],
          if (loan.status == 'Reserved' || loan.status == 'OnLoan')
            TextButton(
              onPressed: () => then(
                askAndSave(
                  context,
                  title: 'Change the due date',
                  action: 'Change date',
                  asks: [Ask.date('due', 'Due back', initial: loan.due, required: true)],
                  save: (v) => api.post('/api/loans/${loan.id}/extend', v, loan.version),
                ),
              ),
              child: const Text('Change date'),
            ),
          if (loan.status == 'Reserved')
            TextButton(
              onPressed: () =>
                  then(attempt(context, () => api.post('/api/loans/${loan.id}/cancel', null, loan.version), done: 'Reservation cancelled')),
              child: const Text('Cancel'),
            ),
        ];

        return Page(
          title: 'Loans',
          actions: [
            for (final (value, label) in const [('open', 'Open'), ('overdue', 'Overdue'), ('reserved', 'Reserved'), ('all', 'All')])
              ChoiceChip(label: Text(label), selected: _show == value, onSelected: (_) => setState(() => _show = value)),
            if (session.can('assets.assign')) FilledButton(onPressed: () => then(_reserve(context)), child: const Text('Lend or reserve')),
          ],
          child: page.items.isEmpty
              ? const Empty('Nothing here.')
              : RefreshIndicator(
                  onRefresh: reload,
                  child: ListView(
                    padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
                    children: [
                      Card(
                        child: Column(
                          children: [
                            for (final loan in page.items)
                              Padding(
                                padding: const EdgeInsets.fromLTRB(16, 10, 8, 8),
                                child: Column(
                                  crossAxisAlignment: CrossAxisAlignment.start,
                                  children: [
                                    InkWell(
                                      onTap: () => openAsset(context, loan.assetId),
                                      child: Row(
                                        children: [
                                          Flexible(child: TagLabel(loan.assetTag)),
                                          const SizedBox(width: 10),
                                          Expanded(child: Text(loan.assetName, overflow: TextOverflow.ellipsis)),
                                        ],
                                      ),
                                    ),
                                    const SizedBox(height: 4),
                                    Text(
                                      '${loan.person}, ${showDate(loan.from)} to ${showDate(loan.due)}, ${loan.isOverdue ? 'overdue' : words(loan.status).toLowerCase()}',
                                      style: TextStyle(color: loan.isOverdue ? Palette.bad : Palette.quiet),
                                    ),
                                    if (session.can('assets.assign')) Wrap(children: actions(loan)),
                                  ],
                                ),
                              ),
                            if (page.total > page.items.length)
                              Padding(
                                padding: const EdgeInsets.all(12),
                                child: Text('Showing ${page.items.length} of ${page.total}. The loans report lists them all.'),
                              ),
                          ],
                        ),
                      ),
                    ],
                  ),
                ),
        );
      },
    );
  }

  Future<bool> _reserve(BuildContext context) async {
    final asset = await findAsset(context, 'Which asset?');
    if (asset == null || !context.mounted) return false;
    final person = await pickPerson(context);
    if (person == null || !context.mounted) return false;
    return askAndSave(
      context,
      title: '${asset.tag} for ${person.name}',
      action: 'Save',
      asks: [
        Ask.yes('lendNow', 'Hand it over now', initial: asset.custodianId == null),
        const Ask.date('from', 'From (for a reservation)'),
        const Ask.date('due', 'Due back', required: true),
        const Ask.text('note', 'Note'),
      ],
      save: (v) => context.session.api.post('/api/loans', {
        ...v,
        if (v['lendNow'] == true) 'from': null,
        'assetId': asset.id,
        'personId': person.id,
      }),
    );
  }
}

/// Finds one asset by scanning a label, or typing a tag or serial number.
Future<AssetRow?> findAsset(BuildContext context, String title) =>
    showDialog<AssetRow>(context: context, builder: (_) => _FindAsset(title));

class _FindAsset extends StatefulWidget {
  const _FindAsset(this.title);
  final String title;
  @override
  State<_FindAsset> createState() => _FindAssetState();
}

class _FindAssetState extends State<_FindAsset> {
  String? _problem;

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: Text(widget.title),
    content: SizedBox(
      width: 400,
      child: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            ScanInput(
              onCode: (code) => attempt(context, () async {
                final found = await context.session.assets.scan(code);
                if (!context.mounted) return;
                if (found.assets.isEmpty) return setState(() => _problem = 'No asset matches "$code".');
                final asset = found.assets.length == 1 ? found.assets.single : await chooseAsset(context, found.assets);
                if (asset != null && context.mounted) Navigator.pop(context, asset);
              }),
            ),
            if (_problem != null)
              Padding(
                padding: const EdgeInsets.only(top: 10),
                child: Text(_problem!, style: const TextStyle(color: Palette.wait)),
              ),
          ],
        ),
      ),
    ),
    actions: [TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel'))],
  );
}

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
