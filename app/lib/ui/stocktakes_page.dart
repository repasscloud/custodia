import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import '../data/models.dart';
import 'common.dart';
import 'scan.dart';
import 'theme.dart';

class StocktakesPage extends StatefulWidget {
  const StocktakesPage({super.key});
  @override
  State<StocktakesPage> createState() => _StocktakesPageState();
}

class _StocktakesPageState extends State<StocktakesPage> {
  bool _closed = false;

  @override
  Widget build(BuildContext context) {
    final session = context.session, l = session.lookups;
    return Loader(
      key: ValueKey(_closed),
      load: () async => listOf(await session.api.get('/api/stocktakes', {'closed': _closed}), Stocktake.new),
      builder: (context, items, reload) => Page(
        title: 'Stocktakes',
        actions: [
          FilterChip(label: const Text('Finished'), selected: _closed, onSelected: (v) => setState(() => _closed = v)),
          FilledButton.icon(
            onPressed: () async {
              if (await askAndSave(
                context,
                title: 'Start stocktake',
                action: 'Start stocktake',
                asks: [
                  const Ask.text('name', 'Name', required: true),
                  Ask.choice('locationId', 'Location (blank for all)', nodeChoices(l.locations)),
                  Ask.choice('departmentId', 'Department (blank for all)', nodeChoices(l.departments)),
                  Ask.choice('categoryId', 'Category (blank for all)', nodeChoices(l.categories)),
                ],
                save: (v) => session.api.post('/api/stocktakes', v),
              )) {
                await reload();
              }
            },
            icon: const Icon(Icons.add, size: 18),
            label: const Text('Start stocktake'),
          ),
        ],
        child: items.isEmpty
            ? Empty(_closed ? 'No finished stocktakes.' : 'No stocktake is running. Start one to check what is really there.')
            : RefreshIndicator(
                onRefresh: reload,
                child: ListView.separated(
                  padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
                  itemCount: items.length,
                  separatorBuilder: (_, _) => const SizedBox(height: 14),
                  itemBuilder: (context, i) => InkWell(
                    onTap: () async {
                      await Navigator.push(context, MaterialPageRoute<void>(builder: (_) => StocktakeView(items[i].id)));
                      await reload();
                    },
                    child: StocktakeCard(items[i]),
                  ),
                ),
              ),
      ),
    );
  }
}

class StocktakeCard extends StatelessWidget {
  const StocktakeCard(this.stocktake, {super.key});
  final Stocktake stocktake;

  @override
  Widget build(BuildContext context) {
    final p = stocktake.progress, status = stocktake.status;
    final color = switch (status) {
      'InProgress' => Palette.busy,
      'Review' => Palette.wait,
      'Completed' => Palette.good,
      _ => Palette.done,
    };
    final scope = [stocktake.location, stocktake.department, stocktake.category].nonNulls.join(', ');
    return Panel(
      title: stocktake.name,
      action: Container(
        padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 3),
        decoration: BoxDecoration(
          border: Border.all(color: color),
          borderRadius: BorderRadius.circular(4),
        ),
        child: Text(words(status), style: TextStyle(color: color, fontSize: 13)),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(scope.isEmpty ? 'Everything' : scope, style: const TextStyle(color: Palette.quiet)),
          const SizedBox(height: 12),
          Text('${p.percent}%', style: Theme.of(context).textTheme.headlineMedium?.copyWith(fontWeight: FontWeight.w600)),
          const SizedBox(height: 6),
          ProgressBar(p.percent / 100, color),
          const SizedBox(height: 14),
          Wrap(
            spacing: 32,
            runSpacing: 10,
            children: [
              Figure('Expected', p.expected),
              Figure('Verified', p.verified),
              Figure('Remaining', p.remaining),
              Figure('Location discrepancies', p.locationDiscrepancies, Palette.wait),
              if (p.conditionChanges > 0) Figure('Condition changes', p.conditionChanges, Palette.wait),
              if (p.unexpected > 0) Figure('Not expected here', p.unexpected, Palette.wait),
              if (p.unknown > 0) Figure('Unknown labels', p.unknown, Palette.bad),
            ],
          ),
        ],
      ),
    );
  }
}

class StocktakeView extends StatefulWidget {
  const StocktakeView(this.id, {super.key});
  final String id;
  @override
  State<StocktakeView> createState() => _StocktakeViewState();
}

class _StocktakeViewState extends State<StocktakeView> {
  static const _shows = [('discrepancies', 'To look at'), ('Pending', 'Not seen yet'), ('Verified', 'Verified'), ('', 'Everything')];
  String _show = 'discrepancies';
  String? _place, _condition;
  (String, Color)? _message;
  int _run = 0;

  String get _path => '/api/stocktakes/${widget.id}';

  Future<void> _count(String? code, [String? assetId]) async {
    final api = context.session.api;
    try {
      final reply =
          await api.post('$_path/counts', {'code': code, 'assetId': assetId, 'locationId': _place, 'condition': _condition}) as Json;
      if (!mounted) return;
      final choices = listOf(reply['choices'], AssetRow.new);
      if (choices.isNotEmpty) {
        final chosen = await chooseAsset(context, choices);
        if (chosen != null && mounted) await _count(null, chosen.id);
        return;
      }
      final item = StocktakeItem(reply['item']);
      final again = reply['countedBefore'] == true ? ' It had been counted already.' : '';
      setState(() {
        _run++;
        _message = switch (item.outcome) {
          'Verified' => ('${item.tag} is where it should be.$again', Palette.good),
          'WrongLocation' => ('${item.tag} belongs in ${item.expectedLocation ?? 'no set place'}. Recorded here.$again', Palette.wait),
          'Unexpected' => ('${item.tag} is not on the list for this stocktake. Recorded.$again', Palette.wait),
          _ => ('No asset matches ${item.code}. Recorded as unknown.$again', Palette.bad),
        };
      });
    } on ApiError catch (e) {
      if (mounted) setState(() => _message = (e.message, Palette.bad));
    }
  }

  Future<void> _finish(Stocktake s) async {
    final saved = await askAndSave(
      context,
      title: 'Approve ${s.name}',
      action: 'Approve and update assets',
      asks: [
        Ask.yes('updateLocations', 'Move ${s.progress.locationDiscrepancies} assets to where they were found', initial: true),
        const Ask.yes('updateConditions', 'Save the conditions recorded', initial: true),
        Ask.yes('markMissing', 'Mark ${s.progress.remaining} assets not seen as missing', initial: true),
      ],
      save: (v) => context.session.api.post('$_path/complete', v, s.version),
    );
    if (saved && mounted) {
      say(context, 'Stocktake approved');
      setState(() => _run++);
    }
  }

  Future<void> _act(Stocktake s, String action, String done) async {
    if (await attempt(context, () => context.session.api.post('$_path/$action', null, s.version), done: done) && mounted) {
      setState(() => _run++);
    }
  }

  @override
  Widget build(BuildContext context) {
    final session = context.session;
    return Scaffold(
      appBar: AppBar(title: const Text('Stocktake')),
      body: SafeArea(
        child: ListView(
          padding: const EdgeInsets.fromLTRB(20, 4, 20, 24),
          children: [
            _Reloading(
              run: _run,
              load: () async => Stocktake(await session.api.get(_path)),
              builder: (context, s) => Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  StocktakeCard(s),
                  const SizedBox(height: 14),
                  if (s.status == 'InProgress') ...[
                    Panel(
                      title: 'Count',
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.stretch,
                        children: [
                          ChoiceField(
                            label: 'Where you are standing',
                            value: _place,
                            choices: nodeChoices(session.lookups.locations),
                            onChanged: (v) => setState(() => _place = v),
                          ),
                          const SizedBox(height: 12),
                          ChoiceField(
                            label: 'Condition (blank to leave as it is)',
                            value: _condition,
                            choices: const [('New', 'New'), ('Good', 'Good'), ('Fair', 'Fair'), ('Poor', 'Poor'), ('Broken', 'Broken')],
                            onChanged: (v) => setState(() => _condition = v),
                          ),
                          const SizedBox(height: 12),
                          ScanInput(onCode: _count),
                          if (_message case (final text, final color))
                            Padding(
                              padding: const EdgeInsets.only(top: 12),
                              child: Semantics(
                                liveRegion: true,
                                child: Text(
                                  text,
                                  style: TextStyle(color: color, fontSize: 16, fontWeight: FontWeight.w600),
                                ),
                              ),
                            ),
                        ],
                      ),
                    ),
                    const SizedBox(height: 14),
                  ],
                  Wrap(
                    spacing: 10,
                    runSpacing: 10,
                    children: [
                      if (s.status == 'InProgress')
                        OutlinedButton(onPressed: () => _act(s, 'review', 'Sent for review'), child: const Text('Send for review')),
                      if (s.status == 'Review') ...[
                        if (session.can('stocktake.approve')) FilledButton(onPressed: () => _finish(s), child: const Text('Approve')),
                        OutlinedButton(onPressed: () => _act(s, 'reopen', 'Counting reopened'), child: const Text('Keep counting')),
                      ],
                      if (s.status == 'InProgress' || s.status == 'Review')
                        TextButton(
                          onPressed: () async {
                            if (await confirm(
                                  context,
                                  'Cancel this stocktake?',
                                  'The counts are kept for reference, but no asset is changed.',
                                  'Cancel stocktake',
                                ) &&
                                mounted) {
                              await _act(s, 'cancel', 'Stocktake cancelled');
                            }
                          },
                          child: const Text('Cancel stocktake'),
                        ),
                    ],
                  ),
                ],
              ),
            ),
            const SizedBox(height: 18),
            Wrap(
              spacing: 8,
              runSpacing: 8,
              children: [
                for (final (value, label) in _shows)
                  ChoiceChip(label: Text(label), selected: _show == value, onSelected: (_) => setState(() => _show = value)),
              ],
            ),
            const SizedBox(height: 10),
            _Reloading(
              key: ValueKey(_show),
              run: _run,
              load: () async => Paged.of(await session.api.get('$_path/items', {'show': _show, 'pageSize': 200}), StocktakeItem.new),
              builder: (context, page) => page.items.isEmpty
                  ? const Empty('Nothing here.')
                  : Card(
                      child: Column(
                        children: [
                          for (final i in page.items) _Item(i),
                          if (page.total > page.items.length)
                            Padding(
                              padding: const EdgeInsets.all(12),
                              child: Text(
                                'and ${page.total - page.items.length} more. The stocktake report lists them all.',
                                style: const TextStyle(color: Palette.quiet),
                              ),
                            ),
                        ],
                      ),
                    ),
            ),
          ],
        ),
      ),
    );
  }
}

/// Fetches again when [run] changes, keeping the old content on screen meanwhile so scanning never flickers.
class _Reloading<T> extends StatefulWidget {
  const _Reloading({super.key, required this.run, required this.load, required this.builder});
  final int run;
  final Future<T> Function() load;
  final Widget Function(BuildContext, T) builder;
  @override
  State<_Reloading<T>> createState() => _ReloadingState<T>();
}

class _ReloadingState<T> extends State<_Reloading<T>> {
  Future<void> Function()? _reload;

  @override
  void didUpdateWidget(_Reloading<T> old) {
    super.didUpdateWidget(old);
    if (old.run != widget.run) _reload?.call();
  }

  @override
  Widget build(BuildContext context) => Loader<T>(
    load: widget.load,
    builder: (context, value, reload) {
      _reload = reload;
      return widget.builder(context, value);
    },
  );
}

class _Item extends StatelessWidget {
  const _Item(this.item);
  final StocktakeItem item;

  @override
  Widget build(BuildContext context) {
    final (text, color) = switch (item.outcome) {
      'Verified' when item.foundCondition != null && item.foundCondition != item.expectedCondition => (
        'Condition ${item.expectedCondition} is now ${item.foundCondition}',
        Palette.wait,
      ),
      'Verified' => ('Verified', Palette.good),
      'WrongLocation' => (
        'Expected in ${item.expectedLocation ?? 'no set place'}, found in ${item.foundLocation ?? 'an unnamed place'}',
        Palette.wait,
      ),
      'Unexpected' => ('Not on the list. Found in ${item.foundLocation ?? 'an unnamed place'}', Palette.wait),
      'Unknown' => ('No asset has this label', Palette.bad),
      _ => ('Not seen. Expected in ${item.expectedLocation ?? 'no set place'}', Palette.quiet),
    };
    return ListTile(
      dense: true,
      title: Row(
        children: [
          Flexible(child: TagLabel(item.tag ?? item.code ?? '')),
          const SizedBox(width: 10),
          Expanded(child: Text(item.name ?? '', overflow: TextOverflow.ellipsis)),
        ],
      ),
      subtitle: Padding(
        padding: const EdgeInsets.only(top: 4),
        child: Text('$text${item.resolution == 'None' ? '' : '. ${words(item.resolution)}'}', style: TextStyle(color: color)),
      ),
    );
  }
}
