import 'dart:io';
import 'dart:typed_data';

import 'package:file_selector/file_selector.dart';
import 'package:flutter/material.dart' hide Page;

import 'common.dart';
import 'theme.dart';

/// Looking after a register kept on this computer. A server is backed up by its administrator instead.
class BackupPage extends StatefulWidget {
  const BackupPage({super.key});
  @override
  State<BackupPage> createState() => _BackupPageState();
}

class _BackupPageState extends State<BackupPage> {
  String get _today => DateTime.now().toIso8601String().substring(0, 10);

  Future<void> _save(String name, Uint8List Function() make) => attempt(context, () async => saveFile(context, name, make()));

  Future<void> _restore() async {
    final file = await openFile(
      acceptedTypeGroups: const [
        XTypeGroup(label: 'Custodia backup', extensions: ['custodia']),
      ],
    );
    if (file == null || !mounted) return;
    if (!await confirm(
          context,
          'Replace this register with ${file.name}?',
          'Everything shown now is replaced by what is in the backup. The current register is kept as a separate file.',
          'Restore backup',
        ) ||
        !mounted) {
      return;
    }
    String? kept;
    if (await attempt(context, () async => kept = await context.session.restoreLocal(await file.readAsBytes())) && mounted) {
      say(context, 'Backup restored. The previous register is at $kept');
    }
  }

  @override
  Widget build(BuildContext context) {
    final register = SessionScope.of(context).local;
    if (register == null) return const SizedBox.shrink();
    Widget part(String title, String help, String action, VoidCallback go) => Padding(
      padding: const EdgeInsets.only(bottom: 14),
      child: Panel(
        title: title,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(help),
            const SizedBox(height: 12),
            OutlinedButton(onPressed: go, child: Text(action)),
          ],
        ),
      ),
    );
    return Page(
      title: 'Backup',
      child: ListView(
        padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
        children: [
          part(
            'Back up',
            'Saves the whole register, photos included, as one file. Keep it on another drive: a copy on this computer is lost with it.',
            'Save a backup',
            () => _save('Custodia $_today.custodia', register.backup),
          ),
          part('Restore', 'Replaces this register with a backup. The backup is checked first.', 'Choose a backup', _restore),
          part(
            'Export to a spreadsheet',
            'Saves every current asset as a CSV file for Excel. Photos, history and archived assets are not included.',
            'Save as CSV',
            () => _save('Assets $_today.csv', register.exportCsv),
          ),
          const SizedBox(height: 6),
          SelectableText(
            'Kept in ${register.path} (${(File(register.path).lengthSync() / 1048576).toStringAsFixed(1)} MB)',
            style: const TextStyle(color: Palette.quiet),
          ),
        ],
      ),
    );
  }
}
