import 'dart:convert';
import 'dart:typed_data';

import 'package:file_selector/file_selector.dart';
import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import '../data/local.dart';
import 'common.dart';
import 'theme.dart';

/// Moves a standalone register to the server: choose it, check, move, then send its photos.
/// Everything can be sent again, so a move that was cut short continues where it stopped.
class MovePage extends StatefulWidget {
  const MovePage({super.key, required this.close, this.pickFile});
  final VoidCallback close;

  /// Replaced in tests, which cannot open the system's file window.
  final Future<XFile?> Function()? pickFile;
  @override
  State<MovePage> createState() => _MovePageState();
}

class _MovePageState extends State<MovePage> {
  LocalServer? _register;
  late Json _contents;
  List<Json> _files = [];
  Json? _check, _done;
  bool _busy = false, _leaveOut = false;
  int _sent = 0;
  final _failed = <(Json, String)>[];

  @override
  void dispose() {
    _register?.close();
    super.dispose();
  }

  List<Json> get _problems => (_check!['problems'] as List).cast<Json>();

  Future<void> _run(Future<void> Function() work) async {
    setState(() => _busy = true);
    await attempt(context, work);
    if (mounted) setState(() => _busy = false);
  }

  Future<void> _choose({required bool backup}) async {
    Uint8List? bytes;
    if (backup) {
      final file =
          await (widget.pickFile?.call() ??
              openFile(
                acceptedTypeGroups: const [
                  XTypeGroup(label: 'Custodia backup', extensions: ['custodia']),
                ],
              ));
      if (file == null || !mounted) return;
      bytes = await file.readAsBytes();
      if (!mounted) return;
    }
    final session = context.session;
    await _run(() async {
      // First, because the copy of the next backup takes its place.
      _register?.close();
      _register = null;
      final register = await session.registerToMove(bytes);
      if (register == null) {
        throw const ApiError(0, 'none', 'There is no register on this computer. Choose a backup from the computer that has it.');
      }
      if (!mounted) return register.close();
      _register = register;
      _contents = register.toMove();
      _files = register.files();
      if (utf8.encode(jsonEncode(_contents)).length > 20 * 1024 * 1024) {
        throw const ApiError(
          0,
          'size',
          'This register is too large to move in one go. Export it to a spreadsheet and import that in parts.',
        );
      }
      _check = await session.api.postLong('/api/imports/register', _contents, {'check': true}) as Json;
    });
  }

  Future<void> _move() => _run(() async {
    final session = context.session;
    final done = await session.api.postLong('/api/imports/register', {..._contents, 'leaveOutProblems': _leaveOut}) as Json;
    if (!mounted) return;
    final stay = {for (final p in (done['problems'] as List)) p['id']};
    setState(() {
      _done = done;
      _files = [
        for (final f in _files)
          if (!stay.contains(f['assetId'])) f,
      ];
    });
    await _send(_files);
    await session.refreshLookups();
  });

  Future<void> _send(List<Json> files) async {
    final api = context.session.api;
    _failed.clear();
    _sent = _files.length - files.length;
    for (final (i, file) in files.indexed) {
      if (!mounted) return;
      try {
        final kept = await api.upload(
          '/api/assets/${file['assetId']}/attachments',
          files: {'file': (file['fileName'], _register!.picture(file['id']))},
          // The server keeps one copy however often the same upload arrives.
          fields: {'kind': file['kind'], 'uploadId': file['uploadId'], 'caption': ?file['caption']},
        );
        // Sent out of order after a failure, another photo could take its place. One that somebody chose on the server stays.
        if (file['isMain']) {
          await api.send(
            'POST',
            '/api/attachments/${kept['id']}/main',
            query: {'unlessChosen': true},
            body: const <String, Object?>{},
            version: kept['version'],
          );
        }
        if (mounted) setState(() => _sent++);
      } on ApiError catch (e) {
        _failed.add((file, e.message));
        // Offline, signed out or no seat: the rest would fail in the same way.
        if (e.status == 0 || e.status == 401 || e.code == 'seats_full' || e.code == 'licence_required') {
          _failed.addAll([for (final rest in files.skip(i + 1)) (rest, 'Not sent yet.')]);
          return;
        }
      }
    }
  }

  @override
  Widget build(BuildContext context) => Page(
    title: 'Move a standalone register',
    actions: [TextButton(onPressed: _busy ? null : widget.close, child: Text(_done == null ? 'Back to import' : 'Close'))],
    child: ListView(
      padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
      children: [
        if (_busy && _done == null) const Padding(padding: EdgeInsets.only(bottom: 14), child: LinearProgressIndicator()),
        if (_done != null) ..._finished() else if (_check != null) ..._review() else _start(),
      ],
    ),
  );

  Widget _start() => Panel(
    title: 'Choose the register',
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        const Text(
          'Use a backup saved on the Backup page of the computer that has the register. If that is this computer, you can use its register directly. You will see what happens before anything is saved.',
          style: TextStyle(color: Palette.quiet),
        ),
        const SizedBox(height: 14),
        Wrap(
          spacing: 10,
          runSpacing: 10,
          children: [
            FilledButton(onPressed: _busy ? null : () => _choose(backup: true), child: const Text('Choose a backup')),
            OutlinedButton(onPressed: _busy ? null : () => _choose(backup: false), child: const Text('Use the register on this computer')),
          ],
        ),
      ],
    ),
  );

  List<Widget> _review() {
    final adds = (_check!['willCreate'] as List).cast<String>(), moved = _check!['moved'] as int, here = _check!['alreadyHere'] as int;
    final stay = {for (final p in _problems) p['id']}, files = _files.where((f) => !stay.contains(f['assetId'])).length;
    return [
      Panel(
        title: 'What will happen',
        child: Wrap(
          spacing: 36,
          runSpacing: 14,
          children: [
            Figure('Assets moved', moved),
            Figure('Already here', here),
            Figure('With problems', _problems.length, Palette.bad),
            Figure('Photos and documents', files),
          ],
        ),
      ),
      if (_problems.isNotEmpty) ...[
        const SizedBox(height: 14),
        Panel(
          title: 'Assets that cannot be moved',
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              for (final p in _problems.take(20))
                Padding(padding: const EdgeInsets.symmetric(vertical: 3), child: Text('${p['tag']}: ${p['message']}')),
              if (_problems.length > 20) Text('and ${_problems.length - 20} more', style: const TextStyle(color: Palette.quiet)),
              SwitchListTile(
                contentPadding: EdgeInsets.zero,
                title: const Text('Leave these out and move the rest'),
                value: _leaveOut,
                onChanged: _busy ? null : (v) => setState(() => _leaveOut = v),
              ),
            ],
          ),
        ),
      ],
      if (adds.isNotEmpty) ...[
        const SizedBox(height: 14),
        Panel(title: 'New here', child: Text(adds.take(40).join('\n') + (adds.length > 40 ? '\nand ${adds.length - 40} more' : ''))),
      ],
      const SizedBox(height: 14),
      const Text(
        'History does not move, so keep a backup. Under Earlier imports you can undo the move, which archives the assets it added.',
        style: TextStyle(color: Palette.quiet),
      ),
      const SizedBox(height: 14),
      Wrap(
        spacing: 10,
        runSpacing: 10,
        children: [
          FilledButton(
            onPressed: _busy || (moved == 0 && files == 0) || (_problems.isNotEmpty && !_leaveOut) ? null : _move,
            child: Text(moved == 0 ? 'Send $files photos and documents' : 'Move $moved assets'),
          ),
          OutlinedButton(onPressed: _busy ? null : () => setState(() => _check = null), child: const Text('Choose another register')),
        ],
      ),
    ];
  }

  List<Widget> _finished() => [
    Panel(
      title: _busy ? 'Sending photos and documents' : (_failed.isEmpty ? 'Move finished' : 'Some files were not sent'),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            '${_done!['moved']} assets moved, ${(_done!['problems'] as List).length} left out. $_sent of ${_files.length} photos and documents are on the server.',
          ),
          if (_busy) ...[
            const SizedBox(height: 14),
            ProgressBar(_files.isEmpty ? 1 : _sent / _files.length, Palette.label),
            const SizedBox(height: 10),
            const Text(
              'Keep this page open. If it stops, choose the same register again to send the rest.',
              style: TextStyle(color: Palette.quiet),
            ),
          ],
          if (!_busy && _failed.isNotEmpty) ...[
            const SizedBox(height: 10),
            for (final (file, why) in _failed.take(20)) Text('${file['tag']}, ${file['fileName']}: $why'),
            if (_failed.length > 20) Text('and ${_failed.length - 20} more', style: const TextStyle(color: Palette.quiet)),
            const SizedBox(height: 14),
            FilledButton(onPressed: () => _run(() => _send([for (final (file, _) in _failed) file])), child: const Text('Try these again')),
          ],
        ],
      ),
    ),
  ];
}
