import 'package:flutter/material.dart' hide Page;

import '../data/models.dart';
import 'asset_detail.dart';
import 'common.dart';
import 'loans_page.dart';
import 'table.dart';
import 'theme.dart';

const _planKinds = [
  ('Service', 'Service'),
  ('Inspection', 'Inspection'),
  ('Calibration', 'Calibration'),
  ('Certification', 'Certification'),
];

const _jobKinds = [('Repair', 'Repair'), ..._planKinds];

Future<bool> editPlan(BuildContext context, String assetId, String tag, [Plan? plan]) {
  final session = context.session;
  return askAndSave(
    context,
    title: plan == null ? 'Plan work for $tag' : 'Edit ${plan.name}',
    action: plan == null ? 'Add plan' : 'Save changes',
    asks: [
      Ask.choice('kind', 'Type', _planKinds, initial: plan?.kind ?? 'Service', required: true),
      Ask.text('name', 'Name', initial: plan?.name, required: true),
      Ask.date('nextDue', 'Next due', initial: plan?.nextDue, required: true),
      Ask.number('intervalMonths', 'Repeat every how many months (blank for once)', initial: plan?.intervalMonths),
      Ask.choice('supplierId', 'Supplier', nodeChoices(session.lookups.suppliers), initial: plan?.j['supplierId']),
      if (plan != null) Ask.yes('isActive', 'Active', initial: plan.isActive),
    ],
    save: (v) => plan == null
        ? session.api.post('/api/assets/$assetId/maintenance-plans', v)
        : session.api.put('/api/maintenance/plans/${plan.id}', v, plan.version),
  );
}

Future<bool> openJob(BuildContext context, String assetId, String tag, [Plan? plan]) {
  final session = context.session;
  return askAndSave(
    context,
    title: plan == null ? 'Repair $tag' : 'Start ${plan.name}',
    action: plan == null ? 'Open repair' : 'Start work',
    asks: [
      if (plan == null) const Ask.text('title', 'What is wrong', required: true),
      Ask.choice('supplierId', 'Supplier', nodeChoices(session.lookups.suppliers), initial: plan?.j['supplierId']),
      const Ask.text('notes', 'Notes', lines: 3),
      Ask.yes('outOfService', 'Take it out of service meanwhile', initial: plan == null),
    ],
    save: (v) =>
        session.api.post('/api/maintenance/jobs', {...v, 'assetId': assetId, 'planId': plan?.id, if (plan == null) 'kind': 'Repair'}),
  );
}

Future<bool> completeJob(BuildContext context, Job job) => askAndSave(
  context,
  title: 'Finish ${job.title}',
  action: 'Finish',
  asks: [
    Ask.date('completedOn', 'Finished on', initial: isoDate(DateTime.now()), required: true),
    const Ask.choice('outcome', 'Result', [('Passed', 'Passed, or repaired'), ('Failed', 'Failed')], initial: 'Passed', required: true),
    const Ask.number('cost', 'Cost'),
    const Ask.text('currency', 'Currency, such as AUD'),
    const Ask.text('reference', 'Certificate or invoice number'),
    const Ask.date('validUntil', 'Valid until (blank to use the plan)'),
    const Ask.text('notes', 'Notes', lines: 3),
  ],
  save: (v) => context.session.api.post('/api/maintenance/jobs/${job.id}/complete', v, job.version),
);

Future<bool> _cancelJob(BuildContext context, Job job) async =>
    await confirm(context, 'Cancel this work?', 'Nothing is recorded as done.', 'Cancel work') &&
    context.mounted &&
    await attempt(context, () => context.session.api.post('/api/maintenance/jobs/${job.id}/cancel', null, job.version));

class MaintenancePage extends StatelessWidget {
  const MaintenancePage({super.key});
  @override
  Widget build(BuildContext context) => const TabbedPage(title: 'Maintenance', tabs: [('Work', _WorkTab()), ('Plans', _PlansTab())]);
}

class _JobState extends StatelessWidget {
  const _JobState(this.job);
  final Job job;
  @override
  Widget build(BuildContext context) => switch (job.status) {
    'Open' => plainCell('In progress', color: Palette.wait),
    'Completed' => plainCell(words(job.outcome ?? 'Completed'), color: job.outcome == 'Failed' ? Palette.bad : Palette.good),
    _ => plainCell(words(job.status), color: Palette.quiet),
  };
}

class _WorkTab extends StatefulWidget {
  const _WorkTab();
  @override
  State<_WorkTab> createState() => _WorkTabState();
}

class _WorkTabState extends State<_WorkTab> {
  static const _shows = [('Open', 'In progress'), ('Completed', 'Finished'), ('Cancelled', 'Cancelled'), ('', 'All')];
  String _status = 'Open', _text = '', _sort = 'opened';
  String? _kind, _supplier;
  bool _descending = true;
  final _search = TextEditingController();
  late final RowList<Job> _list = RowList(
    fetch: (page, size) async => Paged.of(
      await context.session.api.get('/api/maintenance/jobs', {
        'status': _status.isEmpty ? null : _status,
        'kind': _kind,
        'supplierId': _supplier,
        'search': _text,
        'sort': _sort,
        'descending': _descending,
        'page': page,
        'pageSize': size,
      }),
      Job.new,
    ),
    idOf: (j) => j.id,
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

  Future<void> _then(Future<bool> done) async {
    if (await done && mounted) await _list.reload();
  }

  Future<void> _repair() async {
    final asset = await findAsset(context, 'What needs repair?');
    if (asset != null && mounted) await _then(openJob(context, asset.id, asset.tag));
  }

  Widget? _next(Job job) =>
      job.status == 'Open' && context.session.can('maintenance.write') ? RowButton('Finish', () => _then(completeJob(context, job))) : null;

  @override
  Widget build(BuildContext context) {
    final session = context.session, write = session.can('maintenance.write');
    return TablePage<Job>(
      list: _list,
      columns: [
        (title: 'Tag', sort: 'tag', width: 118, grow: false, cell: (j) => tagCell(j.assetTag)),
        (title: 'Asset', sort: 'asset', width: 160, grow: false, cell: (j) => plainCell(j.assetName)),
        (title: 'Work', sort: 'title', width: 180, grow: true, cell: (j) => plainCell(j.title)),
        (title: 'Type', sort: null, width: 100, grow: false, cell: (j) => plainCell(words(j.kind))),
        (title: 'Supplier', sort: 'supplier', width: 140, grow: false, cell: (j) => plainCell(j.supplier)),
        (title: 'Opened', sort: 'opened', width: 106, grow: false, cell: (j) => plainCell(showDate(j.openedAt))),
        (title: 'Finished', sort: 'completed', width: 106, grow: false, cell: (j) => plainCell(showDate(j.completedOn))),
        (title: 'Status', sort: null, width: 100, grow: false, cell: _JobState.new),
        (title: '', sort: null, width: 90, grow: false, cell: (j) => _next(j) ?? const SizedBox.shrink()),
      ],
      compact: (j) => CompactRow(
        tag: j.assetTag,
        title: j.title,
        details: [
          _JobState(j),
          Text(j.assetName, overflow: TextOverflow.ellipsis),
        ],
        trailing: _next(j),
      ),
      nameOf: (j) => j.title,
      detail: jobDetail,
      search: _search,
      searchHint: 'Tag, asset, work, supplier or reference',
      onSearch: (text) => _change(() => _text = text),
      empty: 'No work matches. Clear the search, or choose All.',
      sort: _sort,
      descending: _descending,
      onSort: (sort, descending) => _change(() {
        _sort = sort;
        _descending = descending;
      }),
      onAdd: write ? _repair : null,
      filters: [
        ...oneOf(_shows, _status, (v) => _change(() => _status = v)),
        PickFilter(label: 'Type', choices: _jobKinds, value: _kind, onChanged: (v) => _change(() => _kind = v)),
        PickFilter(
          label: 'Supplier',
          choices: nodeChoices(session.lookups.suppliers),
          value: _supplier,
          onChanged: (v) => _change(() => _supplier = v),
        ),
      ],
      actions: [if (write) FilledButton(onPressed: _repair, child: const Text('Report a repair'))],
    );
  }
}

class _PlansTab extends StatefulWidget {
  const _PlansTab();
  @override
  State<_PlansTab> createState() => _PlansTabState();
}

class _PlansTabState extends State<_PlansTab> {
  String _text = '', _sort = 'due';
  String? _kind, _supplier;
  bool _descending = false, _overdue = false, _inactive = false;
  final _search = TextEditingController();
  late final RowList<Plan> _list = RowList(
    fetch: (page, size) async => Paged.of(
      await context.session.api.get('/api/maintenance/plans', {
        'kind': _kind,
        'supplierId': _supplier,
        'overdue': _overdue,
        'includeInactive': _inactive,
        'search': _text,
        'sort': _sort,
        'descending': _descending,
        'page': page,
        'pageSize': size,
      }),
      Plan.new,
    ),
    idOf: (p) => p.id,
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

  Future<void> _then(Future<bool> done) async {
    if (await done && mounted) await _list.reload();
  }

  Future<void> _add() async {
    final asset = await findAsset(context, 'Plan work for which asset?');
    if (asset != null && mounted) await _then(editPlan(context, asset.id, asset.tag));
  }

  Widget? _next(Plan plan) => plan.isActive && context.session.can('maintenance.write')
      ? RowButton('Start work', () => _then(openJob(context, plan.assetId, plan.assetTag, plan)))
      : null;

  @override
  Widget build(BuildContext context) {
    final session = context.session, write = session.can('maintenance.write');
    Widget due(Plan p) => plainCell(showDate(p.nextDue), color: p.isOverdue ? Palette.bad : null);
    return TablePage<Plan>(
      list: _list,
      columns: [
        (title: 'Tag', sort: 'tag', width: 118, grow: false, cell: (p) => tagCell(p.assetTag)),
        (title: 'Asset', sort: 'asset', width: 200, grow: false, cell: (p) => plainCell(p.assetName)),
        (title: 'Plan', sort: 'name', width: 160, grow: true, cell: (p) => plainCell(p.name)),
        (title: 'Type', sort: null, width: 110, grow: false, cell: (p) => plainCell(words(p.kind))),
        (title: 'Supplier', sort: 'supplier', width: 140, grow: false, cell: (p) => plainCell(p.supplier)),
        (title: 'Next due', sort: 'due', width: 106, grow: false, cell: due),
        (title: 'Repeats', sort: null, width: 142, grow: false, cell: (p) => plainCell(_repeats(p))),
        (title: '', sort: null, width: 116, grow: false, cell: (p) => _next(p) ?? const SizedBox.shrink()),
      ],
      compact: (p) => CompactRow(
        tag: p.assetTag,
        title: p.name,
        details: [
          due(p),
          Text(p.assetName, overflow: TextOverflow.ellipsis),
        ],
        trailing: _next(p),
      ),
      nameOf: (p) => p.name,
      detail: planDetail,
      search: _search,
      searchHint: 'Tag, asset, plan or supplier',
      onSearch: (text) => _change(() => _text = text),
      empty: 'No plans match. Add regular servicing, inspections or certificates here, or from an asset.',
      sort: _sort,
      descending: _descending,
      onSort: (sort, descending) => _change(() {
        _sort = sort;
        _descending = descending;
      }),
      onAdd: write ? _add : null,
      filters: [
        FilterChip(label: const Text('Overdue'), selected: _overdue, onSelected: (v) => _change(() => _overdue = v)),
        PickFilter(label: 'Type', choices: _planKinds, value: _kind, onChanged: (v) => _change(() => _kind = v)),
        PickFilter(
          label: 'Supplier',
          choices: nodeChoices(session.lookups.suppliers),
          value: _supplier,
          onChanged: (v) => _change(() => _supplier = v),
        ),
        FilterChip(label: const Text('Include stopped'), selected: _inactive, onSelected: (v) => _change(() => _inactive = v)),
      ],
      actions: [if (write) FilledButton(onPressed: _add, child: const Text('Add plan'))],
    );
  }
}

String _repeats(Plan p) => switch (p.intervalMonths) {
  _ when !p.isActive => 'Stopped',
  null => 'Once',
  1 => 'Every month',
  final n => 'Every $n months',
};

Widget jobDetail(BuildContext context, String id, Future<void> Function() onChanged, VoidCallback onClose) => Loader(
  load: () async => Job(await context.session.api.get('/api/maintenance/jobs/$id')),
  builder: (context, job, reload) {
    Future<void> then(Future<bool> done) async {
      if (!await done) return;
      await reload();
      await onChanged();
    }

    return _MaintenanceDetail(
      tag: job.assetTag,
      assetId: job.assetId,
      title: job.title,
      state: _JobState(job),
      onClose: onClose,
      onAssetChanged: () => then(Future.value(true)),
      buttons: [
        if (job.status == 'Open' && context.session.can('maintenance.write')) ...[
          FilledButton(onPressed: () => then(completeJob(context, job)), child: const Text('Finish')),
          OutlinedButton(onPressed: () => then(_cancelJob(context, job)), child: const Text('Cancel work')),
        ],
      ],
      facts: [
        Fact('Asset', job.assetName),
        Fact('Type', words(job.kind)),
        Fact('Supplier', job.supplier),
        Fact('Opened', showDate(job.openedAt, time: true)),
        Fact('Finished', showDate(job.completedOn)),
        Fact('Cost', job.cost == null ? null : '${job.cost!.toStringAsFixed(2)} ${job.currency ?? ''}'),
        Fact('Reference', job.reference),
        Fact('Valid until', showDate(job.validUntil)),
        Fact('Notes', job.notes),
      ],
    );
  },
);

Widget planDetail(BuildContext context, String id, Future<void> Function() onChanged, VoidCallback onClose) => Loader(
  load: () async => Plan(await context.session.api.get('/api/maintenance/plans/$id')),
  builder: (context, plan, reload) {
    Future<void> then(Future<bool> done) async {
      if (!await done) return;
      await reload();
      await onChanged();
    }

    return _MaintenanceDetail(
      tag: plan.assetTag,
      assetId: plan.assetId,
      title: plan.name,
      state: plan.isOverdue ? plainCell('Overdue', color: Palette.bad) : plainCell(_repeats(plan), color: Palette.quiet),
      onClose: onClose,
      onAssetChanged: () => then(Future.value(true)),
      buttons: [
        if (context.session.can('maintenance.write')) ...[
          if (plan.isActive)
            FilledButton(onPressed: () => then(openJob(context, plan.assetId, plan.assetTag, plan)), child: const Text('Start work')),
          OutlinedButton(onPressed: () => then(editPlan(context, plan.assetId, plan.assetTag, plan)), child: const Text('Edit plan')),
        ],
      ],
      facts: [
        Fact('Asset', plan.assetName),
        Fact('Type', words(plan.kind)),
        Fact('Next due', showDate(plan.nextDue)),
        Fact('Repeats', _repeats(plan)),
        Fact('Supplier', plan.supplier),
      ],
    );
  },
);

class _MaintenanceDetail extends StatelessWidget {
  const _MaintenanceDetail({
    required this.tag,
    required this.assetId,
    required this.title,
    required this.state,
    required this.buttons,
    required this.facts,
    required this.onClose,
    required this.onAssetChanged,
  });
  final String tag, assetId, title;
  final Widget state;
  final List<Widget> buttons, facts;
  final VoidCallback onClose, onAssetChanged;

  @override
  Widget build(BuildContext context) => DetailFrame(
    heading: TagLabel(tag, large: true),
    onClose: onClose,
    children: [
      Text(title, style: Theme.of(context).textTheme.headlineSmall),
      const SizedBox(height: 8),
      state,
      const SizedBox(height: 14),
      Wrap(
        spacing: 8,
        runSpacing: 8,
        children: [
          ...buttons,
          OutlinedButton(
            onPressed: () async {
              if (await openAsset(context, assetId)) onAssetChanged();
            },
            child: const Text('Open asset'),
          ),
        ],
      ),
      const SizedBox(height: 16),
      Panel(child: Column(children: facts)),
    ],
  );
}

class JobRow extends StatelessWidget {
  const JobRow(this.job, this.reload, {super.key});
  final Job job;
  final Future<void> Function() reload;

  @override
  Widget build(BuildContext context) => ListTile(
    contentPadding: EdgeInsets.zero,
    dense: true,
    title: Text(job.title),
    subtitle: Text(
      job.status == 'Open'
          ? '${words(job.kind)}, in progress'
          : [
              words(job.outcome ?? job.status),
              if (job.completedOn != null) showDate(job.completedOn),
              if (job.cost != null) '${job.cost} ${job.currency}',
            ].join(', '),
      style: TextStyle(color: job.outcome == 'Failed' ? Palette.bad : Palette.quiet),
    ),
    trailing: job.status == 'Open' && context.session.can('maintenance.write')
        ? Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              TextButton(
                onPressed: () async {
                  if (await completeJob(context, job)) await reload();
                },
                child: const Text('Finish'),
              ),
              TextButton(
                onPressed: () async {
                  if (await _cancelJob(context, job)) await reload();
                },
                child: const Text('Cancel'),
              ),
            ],
          )
        : null,
  );
}

class PlanRow extends StatelessWidget {
  const PlanRow(this.plan, this.reload, {super.key});
  final Plan plan;
  final Future<void> Function() reload;

  @override
  Widget build(BuildContext context) {
    final write = context.session.can('maintenance.write');
    return ListTile(
      contentPadding: EdgeInsets.zero,
      dense: true,
      title: Text(plan.name),
      subtitle: Text(
        '${plan.isOverdue ? 'Overdue since' : 'Due'} ${showDate(plan.nextDue)}${plan.intervalMonths == null ? '' : ', every ${plan.intervalMonths} months'}',
        style: TextStyle(color: plan.isOverdue ? Palette.bad : Palette.quiet),
      ),
      onTap: write
          ? () async {
              if (await editPlan(context, plan.assetId, plan.assetTag, plan)) await reload();
            }
          : null,
      trailing: write
          ? TextButton(
              onPressed: () async {
                if (await openJob(context, plan.assetId, plan.assetTag, plan)) await reload();
              },
              child: const Text('Start work'),
            )
          : null,
    );
  }
}

/// Plans and work for one asset, shown on its page.
class AssetMaintenance extends StatelessWidget {
  const AssetMaintenance({super.key, required this.assetId, required this.tag, required this.onChanged});
  final String assetId, tag;

  /// Repairs can change the asset's own status.
  final Future<void> Function() onChanged;

  @override
  Widget build(BuildContext context) {
    final session = context.session, api = session.api, write = session.can('maintenance.write');
    return Loader(
      load: () async => (
        Paged.of(await api.get('/api/maintenance/plans', {'assetId': assetId}), Plan.new),
        Paged.of(await api.get('/api/maintenance/jobs', {'assetId': assetId}), Job.new),
      ),
      builder: (context, data, reload) {
        final (plans, jobs) = data;
        Future<void> refresh() async {
          await reload();
          await onChanged();
        }

        return Panel(
          title: 'Maintenance',
          action: !write
              ? null
              : Row(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    TextButton(
                      onPressed: () async {
                        if (await editPlan(context, assetId, tag)) await refresh();
                      },
                      child: const Text('Plan'),
                    ),
                    TextButton(
                      onPressed: () async {
                        if (await openJob(context, assetId, tag)) await refresh();
                      },
                      child: const Text('Repair'),
                    ),
                  ],
                ),
          child: plans.items.isEmpty && jobs.items.isEmpty
              ? const Text('Nothing planned or recorded.', style: TextStyle(color: Palette.quiet))
              : Column(
                  children: [for (final p in plans.items) PlanRow(p, refresh), for (final j in jobs.items.take(10)) JobRow(j, refresh)],
                ),
        );
      },
    );
  }
}
