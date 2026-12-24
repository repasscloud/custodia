import 'dart:async';

import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import 'common.dart';
import 'table.dart';
import 'theme.dart';

/// Brings people in from Entra ID, so assets can be handed to them. They do not get a login.
class DirectoryPanel extends StatelessWidget {
  const DirectoryPanel(this.now, this.reload, {super.key});
  final Json now;
  final Future<void> Function() reload;

  List<Json> get _groups => (now['groups'] as List).cast<Json>();

  Future<void> _save(BuildContext context, Json changes) => context.session.api.put('/api/settings/directory', {
    for (final key in const ['tenantId', 'clientId', 'daily', 'groups']) key: now[key],
    ...changes,
  }, now['version']);

  Future<void> _setUp(BuildContext context) async {
    final keep = now['hasSecret'] == true ? ' (blank keeps the saved one)' : '';
    if (await askAndSave(
      context,
      title: 'Microsoft Entra ID',
      action: 'Check and save',
      asks: [
        Ask.text('tenantId', 'Directory (tenant) ID', initial: now['tenantId'], required: true),
        Ask.text('clientId', 'Application (client) ID', initial: now['clientId'], required: true),
        Ask.text('secret', 'Client secret$keep', secret: true, required: keep.isEmpty),
      ],
      save: (v) => _save(context, v),
    )) {
      await reload();
    }
  }

  Future<void> _choose(BuildContext context) async {
    final chosen = await showDialog<List<Json>>(context: context, builder: (_) => _GroupsDialog(_groups));
    if (chosen == null || !context.mounted) return;
    // Nothing to import from without a group, so the daily import goes off with the last one.
    if (await attempt(context, () => _save(context, {'groups': chosen, if (chosen.isEmpty) 'daily': false}))) await reload();
  }

  Future<void> _daily(BuildContext context, bool on) async {
    if (await attempt(context, () => _save(context, {'daily': on}))) await reload();
  }

  Future<void> _preview(BuildContext context) async {
    if (await showDialog<bool>(context: context, builder: (_) => const _PreviewDialog()) == true) await reload();
  }

  @override
  Widget build(BuildContext context) {
    final set = now['tenantId'] != null, last = now['lastRun'] as Json?, problem = last?['problem'] as String?;
    return Panel(
      title: 'People from Entra ID',
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            set
                ? 'People in these groups can hold assets. They do not get a login or use a seat.'
                : 'Off. Set it up to bring in the people who hold assets. They do not get a login or use a seat.',
            style: const TextStyle(color: Palette.quiet),
          ),
          if (set) ...[
            const SizedBox(height: 10),
            Fact('Groups', _groups.isEmpty ? 'None chosen yet' : _groups.map((g) => g['name']).join(', ')),
            if (last != null)
              Fact(
                'Last import',
                '${showDate(DateTime.parse(last['at']).toLocal().toIso8601String().substring(0, 10))}${last['daily'] == true ? ', daily' : ''}: '
                    '${problem == null ? '${last['added']} added, ${last['updated']} updated, ${last['left']} left' : 'nothing changed'}',
              ),
            if (problem != null) Text(problem, style: const TextStyle(color: Palette.bad)),
            if (now['hasSecret'] != true)
              const Text('The client secret cannot be read. Choose Change and enter it again.', style: TextStyle(color: Palette.bad)),
            if (_groups.isNotEmpty)
              SwitchListTile(
                contentPadding: EdgeInsets.zero,
                title: const Text('Import every night'),
                subtitle: const Text('It stops without changing anything if unusually many people would leave.'),
                value: now['daily'] == true,
                onChanged: (on) => _daily(context, on),
              ),
          ],
          const SizedBox(height: 14),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              if (set && _groups.isNotEmpty) FilledButton(onPressed: () => _preview(context), child: const Text('Preview import')),
              if (set) OutlinedButton(onPressed: () => _choose(context), child: const Text('Choose groups')),
              if (set)
                OutlinedButton(onPressed: () => _setUp(context), child: const Text('Change'))
              else
                FilledButton(onPressed: () => _setUp(context), child: const Text('Set up Entra ID import')),
            ],
          ),
        ],
      ),
    );
  }
}

class _GroupsDialog extends StatefulWidget {
  const _GroupsDialog(this.chosen);
  final List<Json> chosen;
  @override
  State<_GroupsDialog> createState() => _GroupsDialogState();
}

class _GroupsDialogState extends State<_GroupsDialog> {
  late final Map<String, Json> _chosen = {for (final g in widget.chosen) g['id']: g};
  List<Json>? _found;
  String? _problem;
  Timer? _wait;
  int _run = 0;

  @override
  void initState() {
    super.initState();
    _search('');
  }

  void _show(List<Json> found, String? problem) => setState(() {
    _found = found;
    _problem = problem;
  });

  Future<void> _search(String text) async {
    final run = ++_run;
    try {
      final found = (await context.session.api.get('/api/directory/groups', {'search': text}) as List).cast<Json>();
      if (mounted && run == _run) _show(found, null);
    } on ApiError catch (e) {
      if (mounted && run == _run) _show(const [], e.message);
    }
  }

  @override
  void dispose() {
    _wait?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final found = _found;
    // Chosen groups stay in view, even when the search does not find them.
    final shown = {..._chosen, for (final g in found ?? const <Json>[]) g['id'] as String: g}.values.toList();
    return AlertDialog(
      title: const Text('Choose groups'),
      content: SizedBox(
        width: 460,
        height: 440,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            TextField(
              autofocus: true,
              decoration: const InputDecoration(hintText: 'Group name', prefixIcon: Icon(Icons.search)),
              onChanged: (v) {
                _wait?.cancel();
                _wait = Timer(const Duration(milliseconds: 300), () => _search(v));
              },
            ),
            const SizedBox(height: 8),
            if (_problem != null) Text(_problem!, style: const TextStyle(color: Palette.bad)),
            Expanded(
              child: found == null
                  ? const Center(child: CircularProgressIndicator())
                  : shown.isEmpty
                  ? Empty(_problem == null ? 'No group matches.' : '')
                  : ListView(
                      children: [
                        for (final g in shown)
                          CheckboxListTile(
                            dense: true,
                            controlAffinity: ListTileControlAffinity.leading,
                            title: Text(g['name']),
                            value: _chosen.containsKey(g['id']),
                            onChanged: (on) => setState(() => on == true ? _chosen[g['id']] = g : _chosen.remove(g['id'])),
                          ),
                      ],
                    ),
            ),
          ],
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(context, _chosen.values.toList()), child: const Text('Save groups')),
      ],
    );
  }
}

/// Shows what an import would do, then does exactly that.
class _PreviewDialog extends StatefulWidget {
  const _PreviewDialog();
  @override
  State<_PreviewDialog> createState() => _PreviewDialogState();
}

class _PreviewDialogState extends State<_PreviewDialog> {
  Json? _plan;
  String? _problem;
  bool _saving = false;

  static const _words = {
    'Add': 'New',
    'Link': 'Already in Custodia, will be linked',
    'Update': 'Details changed',
    'Return': 'Back, will be active again',
    'Leave': 'Left, will become inactive',
  };

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    setState(() {
      _plan = null;
      _problem = null;
    });
    try {
      final plan = await context.session.api.post('/api/directory/preview') as Json;
      if (mounted) setState(() => _plan = plan);
    } on ApiError catch (e) {
      if (mounted) setState(() => _problem = e.message);
    }
  }

  Future<void> _import() async {
    setState(() => _saving = true);
    try {
      final run = await context.session.api.post('/api/directory/import', {'token': _plan!['token']}) as Json;
      if (!mounted) return;
      say(context, 'Imported: ${run['added']} added, ${run['updated']} updated, ${run['left']} left');
      Navigator.pop(context, true);
    } on ApiError catch (e) {
      if (!mounted) return;
      setState(() {
        _saving = false;
        _plan = null;
        _problem = e.message;
      });
    }
  }

  Widget _names(String title, List<Object?> names) => Padding(
    padding: const EdgeInsets.only(top: 10),
    child: Text('$title ${names.join(', ')}', style: const TextStyle(color: Palette.wait)),
  );

  @override
  Widget build(BuildContext context) {
    final plan = _plan, changes = (plan?['changes'] as List? ?? const []).cast<Json>();
    final total = plan == null
        ? 0
        : [
            for (final k in const ['add', 'link', 'update', 'return', 'leave']) plan[k] as int,
          ].reduce((a, b) => a + b);
    final holding = plan?['leaversWithAssets'] ?? 0;
    return AlertDialog(
      title: const Text('Preview import'),
      content: SizedBox(
        width: 560,
        height: 480,
        child: _problem != null
            ? Text(_problem!, style: const TextStyle(color: Palette.bad))
            : plan == null
            ? const Center(child: CircularProgressIndicator())
            : ListView(
                children: [
                  Text(
                    total == 0
                        ? '${plan['found']} people found. Everyone is up to date.'
                        : '${plan['found']} people found: ${[
                            for (final (key, word) in const [('add', 'new'), ('link', 'to link'), ('update', 'changed'), ('return', 'back'), ('leave', 'left')])
                              if (plan[key] > 0) '${plan[key]} $word',
                          ].join(', ')}.',
                  ),
                  if (holding > 0)
                    Padding(
                      padding: const EdgeInsets.only(top: 10),
                      child: Text(
                        '${holding == 1 ? '1 person who left still holds' : '$holding people who left still hold'} assets. The assets stay with them, and show on the dashboard until someone returns them.',
                        style: const TextStyle(color: Palette.bad),
                      ),
                    ),
                  if ((plan['unclear'] as List).isNotEmpty)
                    _names('Skipped, because their number or email matches more than one person:', plan['unclear']),
                  if ((plan['unknownDepartments'] as List).isNotEmpty)
                    _names('Departments that are not in Custodia, so people keep the one they have:', plan['unknownDepartments']),
                  const SizedBox(height: 10),
                  for (final c in changes)
                    ListTile(
                      dense: true,
                      contentPadding: EdgeInsets.zero,
                      title: Text('${c['name']}'),
                      subtitle: Text([c['email'], _words[c['action']]].nonNulls.join(', ')),
                      trailing: c['assetsHeld'] > 0
                          ? Text(
                              c['assetsHeld'] == 1 ? 'Holds 1 asset' : 'Holds ${c['assetsHeld']} assets',
                              style: const TextStyle(color: Palette.bad),
                            )
                          : null,
                    ),
                  if (total > changes.length) Text('and ${total - changes.length} more', style: const TextStyle(color: Palette.quiet)),
                ],
              ),
      ),
      actions: [
        TextButton(onPressed: _saving ? null : () => Navigator.pop(context), child: Text(total == 0 && plan != null ? 'Close' : 'Cancel')),
        if (_problem != null)
          FilledButton(onPressed: _load, child: const Text('Try again'))
        else if (total > 0)
          FilledButton(onPressed: _saving ? null : _import, child: Text(total == 1 ? 'Import 1 change' : 'Import $total changes')),
      ],
    );
  }
}
