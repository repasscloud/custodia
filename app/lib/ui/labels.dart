import 'package:flutter/material.dart' hide Page;

import '../data/models.dart';
import 'common.dart';

/// Saves a PDF of labels, ready to print at actual size.
Future<void> printLabels(BuildContext context, List<AssetRow> assets) async {
  final api = context.session.api;
  await attempt(context, () async {
    final templates = listOf(await api.get('/api/labels/templates'), LabelTemplate.new);
    if (!context.mounted) return;
    final one = assets.length == 1;
    await askAndSave(
      context,
      title: one ? 'Label for ${assets.single.tag}' : 'Labels for ${assets.length} assets',
      action: 'Save labels',
      asks: [
        Ask.choice(
          'templateId',
          'Label size',
          [for (final t in templates) (t.id, t.name)],
          initial: templates.firstOrNull?.id,
          required: true,
        ),
        const Ask.number('skip', 'Labels already used on the first sheet', initial: 0),
        const Ask.choice(
          'format',
          'File type',
          [('pdf', 'PDF'), ('html', 'Web page (if your server has no PDF service)')],
          initial: 'pdf',
          required: true,
        ),
      ],
      save: (v) async {
        final bytes = await api.raw(
          'POST',
          '/api/labels/print',
          body: {
            ...v,
            'skip': v['skip'] ?? 0,
            'assetIds': [for (final a in assets) a.id],
          },
        );
        if (context.mounted) await saveFile(context, 'labels.${v['format']}', bytes);
      },
    );
  });
}
