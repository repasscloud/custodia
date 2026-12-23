import 'package:flutter/material.dart' hide Page;

import '../data/models.dart';
import 'asset_detail.dart';
import 'common.dart';
import 'custody_page.dart';
import 'theme.dart';

const _planKinds = [
  ('Service', 'Service'),
  ('Inspection', 'Inspection'),
  ('Calibration', 'Calibration'),
  ('Certification', 'Certification'),
];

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
      if (plan != null) const Ask.yes('isActive', 'Active', initial: true),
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

class MaintenancePage extends StatefulWidget {
  const MaintenancePage({super.key});
  @override
  State<MaintenancePage> createState() => _MaintenancePageState();
}

class _MaintenancePageState extends State<MaintenancePage> {
  bool _finished = false;

  @override
  Widget build(BuildContext context) {
    final session = context.session, api = session.api, write = session.can('maintenance.write');
    return Loader(
      key: ValueKey(_finished),
      load: () async => (
        Paged.of(await api.get('/api/maintenance/jobs', {'status': _finished ? 'Completed' : 'Open', 'pageSize': 200}), Job.new),
        Paged.of(await api.get('/api/maintenance/plans', {'pageSize': 200}), Plan.new),
      ),
      builder: (context, data, reload) {
        final (jobs, plans) = data;
        Future<void> then(Future<bool> done) async {
          if (await done) await reload();
        }

        return Page(
          title: 'Maintenance',
          actions: [
            FilterChip(label: const Text('Finished work'), selected: _finished, onSelected: (v) => setState(() => _finished = v)),
            if (write)
              FilledButton(
                onPressed: () async {
                  final asset = await findAsset(context, 'What needs repair?');
                  if (asset != null && context.mounted) await then(openJob(context, asset.id, asset.tag));
                },
                child: const Text('Report a repair'),
              ),
          ],
          child: ListView(
            padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
            children: [
              Panel(
                title: _finished ? 'Finished work' : 'Work in progress',
                child: jobs.items.isEmpty
                    ? const Text('None.', style: TextStyle(color: Palette.quiet))
                    : Column(children: [for (final j in jobs.items) JobRow(j, reload)]),
              ),
              const SizedBox(height: 14),
              Panel(
                title: 'Coming up',
                child: plans.items.isEmpty
                    ? const Text(
                        'No plans. Open an asset to add regular servicing, inspections or certificates.',
                        style: TextStyle(color: Palette.quiet),
                      )
                    : Column(
                        children: [
                          for (final p in plans.items) PlanRow(p, reload, showAsset: true),
                          if (plans.total > plans.items.length)
                            Text('and ${plans.total - plans.items.length} more', style: const TextStyle(color: Palette.quiet)),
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

Widget _asset(BuildContext context, String id, String tag, String text) => Row(
  children: [
    Flexible(
      child: InkWell(onTap: () => openAsset(context, id), child: TagLabel(tag)),
    ),
    const SizedBox(width: 10),
    Expanded(child: Text(text, overflow: TextOverflow.ellipsis)),
  ],
);

class JobRow extends StatelessWidget {
  const JobRow(this.job, this.reload, {super.key, this.showAsset = true});
  final Job job;
  final Future<void> Function() reload;
  final bool showAsset;

  @override
  Widget build(BuildContext context) => ListTile(
    contentPadding: EdgeInsets.zero,
    dense: true,
    title: showAsset ? _asset(context, job.assetId, job.assetTag, job.title) : Text(job.title),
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
                  if (!await confirm(context, 'Cancel this work?', 'Nothing is recorded as done.', 'Cancel work') || !context.mounted) {
                    return;
                  }
                  if (await attempt(context, () => context.session.api.post('/api/maintenance/jobs/${job.id}/cancel', null, job.version))) {
                    await reload();
                  }
                },
                child: const Text('Cancel'),
              ),
            ],
          )
        : null,
  );
}

class PlanRow extends StatelessWidget {
  const PlanRow(this.plan, this.reload, {super.key, this.showAsset = false});
  final Plan plan;
  final Future<void> Function() reload;
  final bool showAsset;

  @override
  Widget build(BuildContext context) {
    final write = context.session.can('maintenance.write');
    return ListTile(
      contentPadding: EdgeInsets.zero,
      dense: true,
      title: showAsset ? _asset(context, plan.assetId, plan.assetTag, '${plan.name}: ${plan.assetName}') : Text(plan.name),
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
                  children: [
                    for (final p in plans.items) PlanRow(p, refresh),
                    for (final j in jobs.items.take(10)) JobRow(j, refresh, showAsset: false),
                  ],
                ),
        );
      },
    );
  }
}
