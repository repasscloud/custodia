import 'package:file_selector/file_selector.dart';
import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import '../data/models.dart';
import 'common.dart';
import 'theme.dart';

class ReportsPage extends StatelessWidget {
  const ReportsPage({super.key});

  @override
  Widget build(BuildContext context) {
    final session = context.session;
    return Loader(
      load: () async => listOf(await session.api.get('/api/reports'), Report.new),
      builder: (context, reports, reload) => Page(
        title: 'Reports',
        actions: [
          if (session.can('reports.manage'))
            OutlinedButton(
              onPressed: () async {
                await Navigator.push(
                  context,
                  MaterialPageRoute<void>(
                    builder: (_) => const Scaffold(body: SafeArea(child: _Manage())),
                  ),
                );
                await reload();
              },
              child: const Text('Manage reports'),
            ),
        ],
        child: reports.isEmpty
            ? const Empty('No reports are turned on. An administrator can turn them on under Manage reports.')
            : ListView(
                padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
                children: [
                  Card(
                    clipBehavior: Clip.antiAlias,
                    child: Column(
                      children: [
                        for (final r in reports)
                          ListTile(
                            title: Text(r.name),
                            subtitle: r.description == null ? null : Text(r.description!),
                            trailing: const Icon(Icons.chevron_right),
                            onTap: () => Navigator.push(context, MaterialPageRoute<void>(builder: (_) => ReportView(r))),
                          ),
                      ],
                    ),
                  ),
                ],
              ),
      ),
    );
  }
}

class ReportView extends StatefulWidget {
  const ReportView(this.report, {super.key});
  final Report report;
  @override
  State<ReportView> createState() => _ReportViewState();
}

class _ReportViewState extends State<ReportView> {
  late final Map<String, String?> _values = {for (final p in widget.report.parameters) p.name: p.initial};
  Json? _data;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    if (widget.report.parameters.every((p) => !p.required || p.initial != null)) _run();
  }

  Future<void> _run() async {
    setState(() => _busy = true);
    await attempt(
      context,
      () async =>
          _data = await context.session.api.post('/api/reports/${widget.report.slug}/run', {'format': 'json', 'parameters': _values}),
    );
    if (mounted) setState(() => _busy = false);
  }

  Future<void> _save(String format) async {
    setState(() => _busy = true);
    await attempt(context, () async {
      final bytes = await context.session.api.raw(
        'POST',
        '/api/reports/${widget.report.slug}/run',
        body: {'format': format, 'parameters': _values},
      );
      if (mounted) await saveFile(context, '${widget.report.slug}.$format', bytes);
    });
    if (mounted) setState(() => _busy = false);
  }

  Widget _parameter(ReportParameter p) {
    void set(String? v) => setState(() => _values[p.name] = v);
    if (p.type == 'date') return DateField(label: p.label, value: _values[p.name], onChanged: set, required: p.required);
    return TextFormField(
      initialValue: _values[p.name],
      decoration: InputDecoration(labelText: p.label),
      onChanged: (v) => _values[p.name] = v.trim().isEmpty ? null : v.trim(),
      onFieldSubmitted: (_) => _run(),
    );
  }

  @override
  Widget build(BuildContext context) {
    final data = _data,
        columns = (data?['columns'] as List? ?? const []).cast<Json>(),
        rows = (data?['rows'] as List? ?? const []).cast<List>();
    return Scaffold(
      appBar: AppBar(
        title: Text(widget.report.name),
        actions: [
          if (isDesktop)
            for (final (format, label) in const [('xlsx', 'Excel'), ('csv', 'CSV'), ('pdf', 'PDF')])
              TextButton(onPressed: _busy ? null : () => _save(format), child: Text(label)),
          const SizedBox(width: 12),
        ],
      ),
      body: SafeArea(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            if (widget.report.parameters.isNotEmpty)
              Padding(
                padding: const EdgeInsets.fromLTRB(20, 4, 20, 12),
                child: Wrap(
                  spacing: 10,
                  runSpacing: 10,
                  crossAxisAlignment: WrapCrossAlignment.center,
                  children: [
                    for (final p in widget.report.parameters) SizedBox(width: 240, child: _parameter(p)),
                    FilledButton(onPressed: _busy ? null : _run, child: const Text('Run report')),
                  ],
                ),
              ),
            SizedBox(height: 3, child: _busy ? const LinearProgressIndicator() : null),
            if (data != null)
              Padding(
                padding: const EdgeInsets.fromLTRB(20, 6, 20, 10),
                child: Text(
                  '${rows.length} rows${data['truncated'] == true ? '. The report was cut short; narrow it to see everything.' : ''}',
                  style: TextStyle(color: data['truncated'] == true ? Palette.wait : Palette.quiet),
                ),
              ),
            Expanded(
              child: data == null
                  ? const SizedBox()
                  : rows.isEmpty
                  ? const Empty('Nothing matches.')
                  : _Table(columns, rows),
            ),
          ],
        ),
      ),
    );
  }
}

/// Builds only the visible rows, because reports can have thousands.
class _Table extends StatefulWidget {
  const _Table(this.columns, this.rows);
  final List<Json> columns;
  final List<List> rows;
  @override
  State<_Table> createState() => _TableState();
}

class _TableState extends State<_Table> {
  final _across = ScrollController();
  @override
  void dispose() {
    _across.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    bool number(Json c) => const {'number', 'money', 'integer', 'decimal', 'currency'}.contains((c['type'] as String).toLowerCase());
    final widths = [for (final (i, c) in widget.columns.indexed) _width(c['label'], i)];
    Widget row(List<String> cells, {bool heading = false}) => Row(
      children: [
        for (final (i, text) in cells.indexed)
          SizedBox(
            width: widths[i],
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 8),
              child: Text(
                text,
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
                textAlign: number(widget.columns[i]) ? TextAlign.right : null,
                style: heading ? const TextStyle(color: Palette.quiet, fontWeight: FontWeight.w600) : null,
              ),
            ),
          ),
      ],
    );
    return LayoutBuilder(
      builder: (context, box) {
        final needed = widths.fold(24.0, (a, b) => a + b);
        return Scrollbar(
          controller: _across,
          child: SingleChildScrollView(
            controller: _across,
            scrollDirection: Axis.horizontal,
            child: SizedBox(
              width: needed > box.maxWidth ? needed : box.maxWidth,
              child: Padding(
                padding: const EdgeInsets.symmetric(horizontal: 12),
                child: Column(
                  children: [
                    SizedBox(height: 34, child: row([for (final c in widget.columns) c['label']], heading: true)),
                    const Divider(),
                    Expanded(
                      child: ListView.builder(
                        itemExtent: 32,
                        itemCount: widget.rows.length,
                        itemBuilder: (_, i) => row([
                          for (final (n, v) in widget.rows[i].indexed)
                            (widget.columns[n]['type'] as String).toLowerCase() == 'date' ? showDate(v as String?) : '${v ?? ''}',
                        ]),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
        );
      },
    );
  }

  double _width(String label, int column) {
    var longest = label.length;
    for (final r in widget.rows.take(50)) {
      final length = '${r[column] ?? ''}'.length;
      if (length > longest) longest = length;
    }
    return (longest * 8.2 + 24).clamp(80, 320);
  }
}

class _Manage extends StatelessWidget {
  const _Manage();

  Future<bool> _upload(BuildContext context) async {
    final files = await openFiles(
      acceptedTypeGroups: const [
        XTypeGroup(label: 'Report files', extensions: ['yaml', 'yml', 'html', 'liquid']),
      ],
    );
    if (files.isEmpty || !context.mounted) return false;
    bool yaml(XFile f) => f.name.endsWith('.yaml') || f.name.endsWith('.yml');
    final definition = files.where(yaml).firstOrNull, template = files.where((f) => !yaml(f)).firstOrNull;
    if (definition == null) {
      say(context, 'Choose the report.yaml file, with its template if it has one.');
      return false;
    }
    final parts = {
      'definition': (definition.name, await definition.readAsBytes()),
      if (template != null) 'template': (template.name, await template.readAsBytes()),
    };
    if (!context.mounted) return false;
    return askAndSave(
      context,
      title: 'Upload report',
      action: 'Upload',
      asks: const [Ask.text('slug', 'Folder name (small letters, numbers and dashes)', required: true)],
      save: (v) => context.session.api.upload('/api/reports', files: parts, fields: {'slug': v['slug']}),
    );
  }

  @override
  Widget build(BuildContext context) {
    final api = context.session.api;
    return Loader(
      load: () async => listOf(await api.get('/api/reports/manage'), Report.new),
      builder: (context, reports, reload) => Page(
        title: 'Manage reports',
        actions: [
          FilledButton(
            onPressed: () async {
              if (await _upload(context)) await reload();
            },
            child: const Text('Upload report'),
          ),
          OutlinedButton(onPressed: () => Navigator.pop(context), child: const Text('Close')),
        ],
        child: ListView(
          padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
          children: [
            const Text(
              'Reports you upload stay off until you turn them on. If a report file changes on the server, it turns off again until you have reviewed it.',
              style: TextStyle(color: Palette.quiet),
            ),
            const SizedBox(height: 12),
            Card(
              child: Column(
                children: [
                  for (final r in reports)
                    ListTile(
                      title: Text(r.name),
                      subtitle: Text(
                        r.problems.isNotEmpty
                            ? r.problems.join('\n')
                            : r.needsApproval
                            ? 'Changed since it was last reviewed. Turn it on to approve this version.'
                            : r.isBuiltIn
                            ? 'Included with Custodia'
                            : 'Your report, in the folder ${r.slug}',
                        style: TextStyle(
                          color: r.problems.isNotEmpty
                              ? Palette.bad
                              : r.needsApproval
                              ? Palette.wait
                              : Palette.quiet,
                        ),
                      ),
                      trailing: Row(
                        mainAxisSize: MainAxisSize.min,
                        children: [
                          if (!r.isBuiltIn)
                            IconButton(
                              tooltip: 'Delete ${r.name}',
                              icon: const Icon(Icons.delete_outline),
                              onPressed: () async {
                                if (!await confirm(context, 'Delete ${r.name}?', 'Its files are removed from the server.', 'Delete') ||
                                    !context.mounted) {
                                  return;
                                }
                                if (await attempt(context, () => api.delete('/api/reports/${r.slug}'), done: 'Report deleted')) {
                                  await reload();
                                }
                              },
                            ),
                          Switch(
                            value: r.isEnabled,
                            onChanged: r.problems.isNotEmpty
                                ? null
                                : (on) async {
                                    await attempt(
                                      context,
                                      () => api.send(
                                        'PUT',
                                        '/api/reports/${r.slug}/enabled',
                                        body: {'enabled': on, 'contentHash': r.contentHash},
                                      ),
                                    );
                                    await reload();
                                  },
                          ),
                        ],
                      ),
                    ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}
