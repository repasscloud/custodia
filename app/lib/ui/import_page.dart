import 'package:file_selector/file_selector.dart';
import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import 'common.dart';
import 'move_page.dart';
import 'theme.dart';

/// Upload, match columns, check, import. Nothing in the register changes until the last step.
class ImportPage extends StatefulWidget {
  const ImportPage({super.key, this.pickFile});

  /// Replaced in tests, which cannot open the system's file window.
  final Future<XFile?> Function()? pickFile;
  @override
  State<ImportPage> createState() => _ImportPageState();
}

class _ImportPageState extends State<ImportPage> {
  static const _steps = ['Upload', 'Match columns', 'Check', 'Done'];
  int _step = 0;
  bool _busy = false;
  Json? _upload, _result;
  Map<String, String> _mapping = {};
  String _mode = 'Upsert', _dates = 'yyyy-MM-dd';
  String? _category, _status;
  bool _create = true, _skip = false, _moving = false;
  List<Json> _layouts = [];
  String? _layout;

  /// What the last check used. The import sends the same, even if someone changed an option while the check ran.
  Json? _checked;

  Json get _options => {
    'mapping': {..._mapping},
    'mode': _mode,
    'createMissing': _create,
    'dateFormat': _dates,
    'defaultCategoryId': _category,
    'defaultStatusId': _status,
    'skipInvalidRows': _skip,
  };

  Future<void> _run(Future<void> Function() work) async {
    setState(() => _busy = true);
    await attempt(context, work);
    if (mounted) setState(() => _busy = false);
  }

  Future<void> _choose() async {
    final file =
        await (widget.pickFile?.call() ??
            openFile(
              acceptedTypeGroups: const [
                XTypeGroup(label: 'Spreadsheets', extensions: ['csv', 'xlsx']),
              ],
            ));
    if (file == null || !mounted) return;
    final api = context.session.api;
    await _run(() async {
      final bytes = await file.readAsBytes();
      final reply = await api.upload('/api/imports', files: {'file': (file.name, bytes)}) as Json;
      _layouts = (await api.get('/api/import-presets') as List).cast<Json>();
      _layout = null;
      _skip = false;
      _upload = reply;
      _mapping = (reply['suggestedMapping'] as Json).cast();
      _step = 1;
    });
  }

  /// Fills in what this file and server still have. Leaving out problem rows is never remembered: it is decided for each file.
  void _use(String? id) => setState(() {
    _layout = id;
    if (id == null) return;
    final options = _layouts.firstWhere((l) => l['id'] == id)['options'] as Json, l = context.session.lookups;
    final targets = {for (final t in _upload!['targets'] as List) t['target']};
    final saved = {for (final e in (options['mapping'] as Json).entries) e.key.toLowerCase(): e.value as String};
    _mapping = {
      for (final column in (_upload!['columns'] as List).cast<String>())
        if (targets.contains(saved[column.toLowerCase()])) column: saved[column.toLowerCase()]!,
    };
    _mode = options['mode'];
    _dates = options['dateFormat'];
    _create = options['createMissing'];
    _category = l.categories.any((c) => c.id == options['defaultCategoryId'] && c.isActive) ? options['defaultCategoryId'] : null;
    _status = l.statuses.any((s) => s.id == options['defaultStatusId']) ? options['defaultStatusId'] : null;
  });

  List<String> get _absent {
    if (_layout == null) return const [];
    final here = {for (final c in _upload!['columns'] as List) '$c'.toLowerCase()};
    return [
      for (final column in (_layouts.firstWhere((l) => l['id'] == _layout)['options']['mapping'] as Json).keys)
        if (!here.contains(column.toLowerCase())) column,
    ];
  }

  Future<void> _saveLayout() async {
    final api = context.session.api;
    String? saved;
    await askAndSave(
      context,
      title: 'Save this layout',
      asks: [Ask.text('name', 'Name', initial: _layouts.where((l) => l['id'] == _layout).firstOrNull?['name'], required: true)],
      action: 'Save',
      save: (values) async {
        final name = values['name'] as String;
        final body = {
          'name': name,
          'options': {..._options, 'skipInvalidRows': false},
        };
        final old = _layouts.where((l) => (l['name'] as String).toLowerCase() == name.toLowerCase()).firstOrNull;
        if (old != null &&
            !await confirm(
              context,
              'Replace this layout?',
              '"${old['name']}" is already saved. Everyone who imports uses the same layouts.',
              'Replace',
            )) {
          throw const ApiError(0, 'kept', 'Choose another name, or replace the saved layout.', 'name');
        }
        final reply = old == null
            ? await api.post('/api/import-presets', body)
            : await api.put('/api/import-presets/${old['id']}', body, old['version']);
        saved = reply['id'];
      },
    );
    if (saved == null || !mounted) return;
    say(context, 'Layout saved');
    await _loadLayouts(saved);
  }

  Future<void> _deleteLayout() async {
    final layout = _layouts.firstWhere((l) => l['id'] == _layout);
    if (!await confirm(
          context,
          'Delete this layout?',
          '"${layout['name']}" is deleted for everyone. Earlier imports are not affected.',
          'Delete',
        ) ||
        !mounted) {
      return;
    }
    final api = context.session.api;
    if (await attempt(context, () => api.delete('/api/import-presets/${layout['id']}'), done: 'Layout deleted')) await _loadLayouts(null);
  }

  Future<void> _loadLayouts(String? chosen) => _run(() async {
    _layouts = (await context.session.api.get('/api/import-presets') as List).cast<Json>();
    _layout = _layouts.any((l) => l['id'] == chosen) ? chosen : null;
  });

  /// Asks the server first, so the question says exactly what will happen.
  Future<void> _undo(Json job, Future<void> Function() reload) async {
    final api = context.session.api, path = '/api/imports/${job['id']}/undo';
    Json? plan;
    await _run(() async => plan = await api.send('POST', path, query: {'check': true}, body: const <String, Object?>{}));
    if (plan == null || !mounted) return;
    final int restored = plan!['restored'], archived = plan!['archived'], skipped = plan!['skipped'];
    final tags = [for (final p in (plan!['problems'] as List).take(5)) p['tag'] ?? 'one you cannot see'].join(', ');
    final detail = [
      if (restored > 0) 'Assets that get their earlier values back: $restored.',
      if (archived > 0) 'Added assets that are archived: $archived.',
      if (skipped > 0)
        'Assets left as they are, because they have changed since or cannot be put back: $skipped ($tags${skipped > 5 ? ' and more' : ''}).',
      'Categories, locations and people that it added stay. An import can be undone only once.',
    ];
    if (!await confirm(context, 'Undo this import?', detail.join('\n\n'), 'Undo import')) return;
    await _run(() async {
      final done = await api.post(path) as Json;
      if (mounted) {
        say(context, 'Import undone: ${done['restored']} put back, ${done['archived']} archived, ${done['skipped']} left as they are');
      }
      await reload();
    });
  }

  Future<void> _check() => _run(() async {
    final options = _options;
    _result = await context.session.api.post('/api/imports/${_upload!['id']}/preview', options);
    _checked = options;
    _step = 2;
  });

  Future<void> _commit() => _run(() async {
    final session = context.session;
    _result = await session.api.post('/api/imports/${_upload!['id']}/commit', {..._checked!, 'skipInvalidRows': _skip});
    _step = 3;
    await session.refreshLookups();
  });

  void _again() => setState(() {
    _step = 0;
    _upload = _result = null;
  });

  @override
  Widget build(BuildContext context) => _moving
      ? MovePage(close: () => setState(() => _moving = false))
      : Page(
          title: 'Import assets',
          child: ListView(
            padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
            children: [
              Wrap(
                spacing: 22,
                runSpacing: 8,
                children: [
                  for (final (i, name) in _steps.indexed)
                    Semantics(
                      selected: i == _step,
                      child: Row(
                        mainAxisSize: MainAxisSize.min,
                        children: [
                          Icon(
                            i < _step ? Icons.check_circle : Icons.circle_outlined,
                            size: 18,
                            color: i < _step
                                ? Palette.good
                                : i == _step
                                ? Palette.label
                                : Palette.done,
                          ),
                          const SizedBox(width: 6),
                          Flexible(
                            child: Text(
                              '${i + 1}. $name',
                              style: TextStyle(
                                color: i == _step ? Palette.text : Palette.quiet,
                                fontWeight: i == _step ? FontWeight.w600 : null,
                              ),
                            ),
                          ),
                        ],
                      ),
                    ),
                ],
              ),
              const SizedBox(height: 16),
              if (_busy) const LinearProgressIndicator(),
              switch (_step) {
                0 => _start(),
                1 => _match(),
                2 => _review(),
                _ => _done(),
              },
            ],
          ),
        );

  Widget _start() => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: [
      Panel(
        title: 'Choose a CSV or Excel file',
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            const Text(
              'The first row must hold column names. Only the asset tag and name are needed to start. You will see every change before anything is saved.',
              style: TextStyle(color: Palette.quiet),
            ),
            const SizedBox(height: 14),
            FilledButton.icon(
              onPressed: _busy ? null : _choose,
              icon: const Icon(Icons.upload_file, size: 18),
              label: const Text('Choose file'),
            ),
          ],
        ),
      ),
      // It brings people and places that everyone shares, so it covers the whole organisation.
      if (isDesktop && context.session.can('structure.write') && context.session.user?.departmentScopeId == null) ...[
        const SizedBox(height: 14),
        Panel(
          title: 'Move a standalone register',
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              const Text(
                'Brings the assets, people, places and photos that were kept on one computer. The register there is not changed.',
                style: TextStyle(color: Palette.quiet),
              ),
              const SizedBox(height: 14),
              OutlinedButton(onPressed: _busy ? null : () => setState(() => _moving = true), child: const Text('Move a register')),
            ],
          ),
        ),
      ],
      const SizedBox(height: 14),
      Panel(
        title: 'Earlier imports',
        child: Loader(
          load: () async => (await context.session.api.get('/api/imports') as List).cast<Json>(),
          builder: (context, jobs, reload) {
            final kept = [
              for (final j in jobs)
                if (j['status'] != 'Uploaded') j,
            ];
            if (kept.isEmpty) return const Text('None yet.', style: TextStyle(color: Palette.quiet));
            return Column(
              children: [
                for (final j in kept.take(20))
                  ListTile(
                    contentPadding: EdgeInsets.zero,
                    dense: true,
                    title: Text(j['fileName']),
                    subtitle: Text(
                      '${j['created']} added, ${j['updated']} updated, ${j['skipped']} skipped. ${j['createdBy']}, ${showDate(j['committedAt'] ?? j['createdAt'], time: true)}',
                    ),
                    trailing: j['status'] == 'Committed' && context.session.can('assets.archive')
                        ? TextButton(onPressed: _busy ? null : () => _undo(j, reload), child: const Text('Undo'))
                        : j['status'] == 'Committed'
                        ? null
                        : Text(words(j['status']), style: const TextStyle(color: Palette.quiet)),
                  ),
              ],
            );
          },
        ),
      ),
    ],
  );

  Widget _match() {
    final columns = (_upload!['columns'] as List).cast<String>(), sample = (_upload!['sample'] as List).cast<List>();
    final targets = (_upload!['targets'] as List).cast<Json>(), l = context.session.lookups;
    final choices = [for (final t in targets) (t['target'] as String, '${t['label']}${t['required'] == true ? ' (required)' : ''}')];
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Panel(
          title: '${_upload!['fileName']}: ${_upload!['rows']} rows',
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              if (_layouts.isNotEmpty) ...[
                ChoiceField(
                  label: 'Saved layout',
                  value: _layout,
                  choices: [for (final l in _layouts) (l['id'], l['name'])],
                  onChanged: _use,
                ),
                if (_absent.isNotEmpty)
                  Padding(
                    padding: const EdgeInsets.only(top: 6),
                    child: Text('Not in this file: ${_absent.join(', ')}', style: const TextStyle(color: Palette.quiet)),
                  ),
              ],
              Wrap(
                children: [
                  TextButton(onPressed: _busy || _mapping.isEmpty ? null : _saveLayout, child: const Text('Save this layout')),
                  if (_layout != null) TextButton(onPressed: _busy ? null : _deleteLayout, child: const Text('Delete layout')),
                ],
              ),
              for (final (i, column) in columns.indexed)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 6),
                  child: Row(
                    children: [
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(column, overflow: TextOverflow.ellipsis),
                            Text(
                              sample.map((r) => i < r.length ? '${r[i]}' : '').where((v) => v.isNotEmpty).take(3).join(', '),
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                              style: Theme.of(context).textTheme.bodySmall,
                            ),
                          ],
                        ),
                      ),
                      const SizedBox(width: 12),
                      Expanded(
                        child: ChoiceField(
                          label: 'Goes into',
                          value: _mapping[column],
                          choices: choices,
                          onChanged: (v) => setState(() {
                            if (v == null) {
                              _mapping.remove(column);
                            } else {
                              // One field can only be filled from one column.
                              _mapping
                                ..removeWhere((_, target) => target == v)
                                ..[column] = v;
                            }
                          }),
                        ),
                      ),
                    ],
                  ),
                ),
            ],
          ),
        ),
        const SizedBox(height: 14),
        Panel(
          title: 'Options',
          child: Column(
            children: [
              ChoiceField(
                label: 'When a tag already exists',
                value: _mode,
                required: true,
                onChanged: (v) => setState(() => _mode = v!),
                choices: const [
                  ('Upsert', 'Update it, and add the rest'),
                  ('Create', 'Report a problem, and only add new assets'),
                  ('Update', 'Update it, and never add assets'),
                ],
              ),
              const SizedBox(height: 14),
              ChoiceField(
                label: 'Dates are written as',
                value: _dates,
                required: true,
                onChanged: (v) => setState(() => _dates = v!),
                choices: const [
                  ('yyyy-MM-dd', '2026-12-31 (year first)'),
                  ('dd/MM/yyyy', '31/12/2026 (day first)'),
                  ('MM/dd/yyyy', '12/31/2026 (month first)'),
                ],
              ),
              const SizedBox(height: 14),
              ChoiceField(
                label: 'Category when a row has none',
                value: _category,
                choices: nodeChoices(l.categories),
                onChanged: (v) => setState(() => _category = v),
              ),
              const SizedBox(height: 14),
              ChoiceField(
                label: 'Status when a row has none',
                value: _status,
                choices: [for (final s in l.statuses) (s.id, s.name)],
                onChanged: (v) => setState(() => _status = v),
              ),
              SwitchListTile(
                contentPadding: EdgeInsets.zero,
                title: const Text('Add categories, locations, departments, suppliers and people that are missing'),
                value: _create,
                onChanged: (v) => setState(() => _create = v),
              ),
            ],
          ),
        ),
        const SizedBox(height: 14),
        _buttons(
          back: _again,
          backLabel: 'Choose another file',
          next: FilledButton(onPressed: _busy ? null : _check, child: const Text('Check the file')),
        ),
      ],
    );
  }

  Widget _review() {
    final r = _result!, errors = (r['errors'] as List).cast<Json>(), sample = (r['sample'] as List).cast<Json>();
    final adds = (r['willCreate'] as List).cast<String>(),
        changes = (r['created'] as int) + (r['updated'] as int),
        bad = r['invalid'] as int;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Panel(
          title: 'What will happen',
          child: Wrap(
            spacing: 36,
            runSpacing: 14,
            children: [
              Figure('Added', r['created']),
              Figure('Updated', r['updated']),
              Figure('Unchanged', r['unchanged']),
              Figure('With problems', bad, Palette.bad),
            ],
          ),
        ),
        if (errors.isNotEmpty) ...[
          const SizedBox(height: 14),
          Panel(
            title: 'Problems to fix',
            action: isDesktop
                ? TextButton(
                    onPressed: () => attempt(context, () async {
                      final csv = await context.session.api.raw('POST', '/api/imports/${_upload!['id']}/errors.csv', body: _checked);
                      if (mounted) await saveFile(context, 'import-problems.csv', csv);
                    }),
                    child: const Text('Save as CSV'),
                  )
                : null,
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                for (final e in errors.take(20))
                  Padding(
                    padding: const EdgeInsets.symmetric(vertical: 3),
                    child: Text('Row ${e['row']}${e['tag'] == null ? '' : ' (${e['tag']})'}: ${e['message']}'),
                  ),
                if (errors.length > 20) Text('and ${errors.length - 20} more', style: const TextStyle(color: Palette.quiet)),
                SwitchListTile(
                  contentPadding: EdgeInsets.zero,
                  title: const Text('Leave these rows out and import the rest'),
                  value: _skip,
                  onChanged: (v) => setState(() => _skip = v),
                ),
              ],
            ),
          ),
        ],
        if (adds.isNotEmpty) ...[
          const SizedBox(height: 14),
          Panel(
            title: 'New list entries',
            child: Text(adds.take(40).join('\n') + (adds.length > 40 ? '\nand ${adds.length - 40} more' : '')),
          ),
        ],
        if (sample.isNotEmpty) ...[
          const SizedBox(height: 14),
          Panel(
            title: 'First rows',
            child: Column(
              children: [
                for (final s in sample.take(10))
                  Padding(
                    padding: const EdgeInsets.symmetric(vertical: 4),
                    child: Row(
                      children: [
                        SizedBox(
                          width: 130,
                          child: Align(alignment: Alignment.centerLeft, child: TagLabel(s['tag'])),
                        ),
                        Expanded(child: Text(s['name'], overflow: TextOverflow.ellipsis)),
                        Text(words(s['action']), style: const TextStyle(color: Palette.quiet)),
                      ],
                    ),
                  ),
              ],
            ),
          ),
        ],
        const SizedBox(height: 14),
        _buttons(
          back: () => setState(() => _step = 1),
          backLabel: 'Back to columns',
          next: FilledButton(
            onPressed: _busy || changes == 0 || (bad > 0 && !_skip) ? null : _commit,
            child: Text('Import $changes assets'),
          ),
        ),
      ],
    );
  }

  Widget _done() => Panel(
    title: 'Import finished',
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text('${_result!['created']} assets added, ${_result!['updated']} updated, ${_result!['invalid']} rows left out.'),
        const SizedBox(height: 14),
        FilledButton(onPressed: _again, child: const Text('Import another file')),
      ],
    ),
  );

  Widget _buttons({required VoidCallback back, required String backLabel, required Widget next}) => Wrap(
    spacing: 10,
    runSpacing: 10,
    children: [
      next,
      OutlinedButton(onPressed: _busy ? null : back, child: Text(backLabel)),
    ],
  );
}
