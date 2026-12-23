import 'dart:ui' as ui;

import 'package:file_selector/file_selector.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart' hide Page;
import 'package:image_picker/image_picker.dart' hide PickedFile;

import '../data/local.dart';
import '../data/models.dart';
import '../data/session.dart';
import '../data/uuid.dart';
import 'common.dart';
import 'theme.dart';

const _kinds = [('Photo', 'Photo'), ('SerialLabel', 'Serial label'), ('Damage', 'Damage'), ('Condition', 'Condition')];
const _maxBytes = 20 * 1024 * 1024;

/// A file the user chose. The ID is kept for every retry, so the server never stores it twice.
class PickedFile {
  PickedFile(this.name, this.bytes);
  final String name;
  final Uint8List bytes;
  final uploadId = newId();
  bool get isPdf => name.toLowerCase().endsWith('.pdf');
}

/// Asks for a photo. On a phone, [camera] picks the source; leave it out to let the user choose.
Future<PickedFile?> pickPhoto(BuildContext context, {bool? camera, bool documents = false}) async {
  if (!isDesktop && camera == null) {
    camera = await showDialog<bool>(
      context: context,
      builder: (dialog) => SimpleDialog(
        title: const Text('Add photo'),
        children: [
          SimpleDialogOption(onPressed: () => Navigator.pop(dialog, true), child: const Text('Take photo')),
          SimpleDialogOption(onPressed: () => Navigator.pop(dialog, false), child: const Text('Choose from library')),
        ],
      ),
    );
    if (camera == null) return null;
  }
  final PickedFile picked;
  try {
    if (isDesktop) {
      final file = await openFile(
        acceptedTypeGroups: [
          XTypeGroup(label: documents ? 'Photos and PDFs' : 'Photos', extensions: ['jpg', 'jpeg', 'png', 'webp', if (documents) 'pdf']),
        ],
      );
      if (file == null) return null;
      picked = PickedFile(file.name, await file.readAsBytes());
    } else {
      // Asking for a size makes iPhones hand over a JPEG instead of HEIC, and keeps uploads small on mobile data.
      final photo = await ImagePicker().pickImage(
        source: camera! ? ImageSource.camera : ImageSource.gallery,
        maxWidth: 3000,
        maxHeight: 3000,
        imageQuality: 88,
        requestFullMetadata: false,
      );
      if (photo == null) return null;
      picked = PickedFile(photo.name, await photo.readAsBytes());
    }
  } on Exception {
    if (context.mounted) {
      say(
        context,
        camera ?? false ? 'Custodia cannot use the camera. Allow it in your device settings.' : 'That file could not be opened.',
      );
    }
    return null;
  }
  if (picked.bytes.length > _maxBytes) {
    if (context.mounted) say(context, 'That file is larger than 20 MB.');
    return null;
  }
  return picked;
}

Future<void> uploadPhoto(Session session, String assetId, PickedFile file, {String kind = 'Photo', String? caption}) => session.api.upload(
  '/api/assets/$assetId/attachments',
  files: {'file': (file.name, file.bytes)},
  fields: {'kind': file.isPdf ? 'Document' : kind, 'uploadId': file.uploadId, 'caption': ?caption},
);

/// Chooses a file, asks what it shows and uploads it. Returns true once it is saved.
Future<bool> addPhoto(BuildContext context, String assetId, {bool? camera, bool documents = false}) async {
  final file = await pickPhoto(context, camera: camera, documents: documents);
  if (file == null || !context.mounted) return false;
  return askAndSave(
    context,
    title: file.isPdf ? 'Add document' : 'Add photo',
    action: 'Upload',
    asks: [
      if (!file.isPdf) const Ask.choice('kind', 'Type', _kinds, initial: 'Photo', required: true),
      const Ask.text('caption', 'Caption'),
    ],
    save: (v) => uploadPhoto(context.session, assetId, file, kind: v['kind'] as String? ?? 'Photo', caption: v['caption'] as String?),
  );
}

ImageProvider _full(Session session, String id) => session.local != null
    ? ResizeImage(MemoryImage(session.local!.picture(id)), width: 1600, policy: ResizeImagePolicy.fit)
    : NetworkImage('${session.api.url('/api/attachments/$id/content')}', headers: session.api.headers());

/// The small copy that a standalone register keeps beside each photo.
@immutable
class _LocalThumbnail extends ImageProvider<_LocalThumbnail> {
  const _LocalThumbnail(this.register, this.id);
  final LocalServer register;
  final String id;

  @override
  Future<_LocalThumbnail> obtainKey(ImageConfiguration configuration) => SynchronousFuture(this);

  @override
  ImageStreamCompleter loadImage(_LocalThumbnail key, ImageDecoderCallback decode) =>
      MultiFrameImageStreamCompleter(codec: register.thumbnail(id).then(ui.ImmutableBuffer.fromUint8List).then(decode), scale: 1);

  @override
  bool operator ==(Object other) => other is _LocalThumbnail && other.id == id && other.register == register;
  @override
  int get hashCode => Object.hash(register, id);
}

/// A small square picture. Shows an icon when the photo cannot be loaded.
class Thumbnail extends StatelessWidget {
  const Thumbnail(this.id, {super.key, required this.size});
  final String id;
  final double size;

  @override
  Widget build(BuildContext context) {
    final session = context.session, local = session.local;
    return ExcludeSemantics(
      child: Container(
        width: size,
        height: size,
        clipBehavior: Clip.antiAlias,
        decoration: BoxDecoration(color: Palette.raised, borderRadius: BorderRadius.circular(size < 60 ? 3 : 5)),
        child: Image(
          image: local != null
              ? _LocalThumbnail(local, id)
              : NetworkImage('${session.api.url('/api/attachments/$id/thumbnail')}', headers: session.api.headers()),
          fit: BoxFit.cover,
          errorBuilder: (_, _, _) => Icon(Icons.broken_image_outlined, size: size / 2, color: Palette.quiet),
        ),
      ),
    );
  }
}

/// The asset's main photo. Opens full size.
class MainPhoto extends StatelessWidget {
  const MainPhoto({super.key, required this.assetId, required this.photoId, required this.onChanged});
  final String assetId, photoId;
  final Future<void> Function() onChanged;

  @override
  Widget build(BuildContext context) => Semantics(
    button: true,
    label: 'Main photo',
    child: InkWell(
      onTap: () => attempt(context, () async {
        final all = listOf(await context.session.api.get('/api/assets/$assetId/attachments'), Attachment.new);
        final photo = all.where((a) => a.id == photoId).firstOrNull;
        if (photo != null && context.mounted) await _show(context, photo, isMain: true, onChanged: onChanged);
      }),
      child: Thumbnail(photoId, size: 112),
    ),
  );
}

Future<void> _show(BuildContext context, Attachment item, {required bool isMain, required Future<void> Function() onChanged}) {
  final session = context.session, api = session.api;
  return showDialog<void>(
    context: context,
    builder: (dialog) => AlertDialog(
      title: Text(item.caption ?? item.fileName),
      content: SizedBox(
        width: 720,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            if (item.hasThumbnail)
              Flexible(
                child: InteractiveViewer(
                  child: Image(image: _full(session, item.id), errorBuilder: (_, _, _) => const Empty('The photo could not be loaded.')),
                ),
              ),
            const SizedBox(height: 10),
            Text(
              '${words(item.kind)}, added ${showDate(item.createdAt, time: true)}${item.addedBy == null ? '' : ' by ${item.addedBy}'}',
              style: Theme.of(context).textTheme.bodySmall,
            ),
          ],
        ),
      ),
      actions: [
        if (session.can('assets.write'))
          TextButton(
            onPressed: () async {
              if (!await confirm(
                    dialog,
                    'Delete this ${item.hasThumbnail ? 'photo' : 'document'}?',
                    'It cannot be brought back. The asset history keeps a note that it was deleted.',
                    'Delete',
                  ) ||
                  !dialog.mounted) {
                return;
              }
              if (await attempt(dialog, () => api.delete('/api/attachments/${item.id}', item.version)) && dialog.mounted) {
                Navigator.pop(dialog);
                await onChanged();
              }
            },
            child: const Text('Delete'),
          ),
        if (item.hasThumbnail && !isMain && session.can('attachments.write'))
          TextButton(
            onPressed: () async {
              if (await attempt(dialog, () => api.post('/api/attachments/${item.id}/main', null, item.version)) && dialog.mounted) {
                Navigator.pop(dialog);
                await onChanged();
              }
            },
            child: const Text('Make main photo'),
          ),
        if (isDesktop)
          TextButton(
            onPressed: () => attempt(dialog, () async {
              final bytes = await api.raw('GET', '/api/attachments/${item.id}/content');
              if (dialog.mounted) await saveFile(dialog, item.fileName, bytes);
            }),
            child: const Text('Save a copy'),
          ),
        FilledButton(onPressed: () => Navigator.pop(dialog), child: const Text('Close')),
      ],
    ),
  );
}

class AttachmentsPanel extends StatefulWidget {
  const AttachmentsPanel({super.key, required this.assetId, required this.mainId, required this.onChanged});
  final String assetId;
  final String? mainId;
  final Future<void> Function() onChanged;
  @override
  State<AttachmentsPanel> createState() => _AttachmentsPanelState();
}

class _AttachmentsPanelState extends State<AttachmentsPanel> {
  int _shown = 0;

  Future<void> _changed() async {
    if (mounted) setState(() => _shown++);
    await widget.onChanged();
  }

  Future<void> _add({required bool camera}) async {
    if (await addPhoto(context, widget.assetId, camera: camera, documents: true)) await _changed();
  }

  @override
  Widget build(BuildContext context) {
    final session = context.session;
    return Panel(
      title: 'Photos and documents',
      action: !session.can('attachments.write')
          ? null
          : Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                if (!isDesktop)
                  IconButton(tooltip: 'Take photo', onPressed: () => _add(camera: true), icon: const Icon(Icons.photo_camera_outlined)),
                IconButton(
                  tooltip: 'Choose a file',
                  onPressed: () => _add(camera: false),
                  icon: const Icon(Icons.add_photo_alternate_outlined),
                ),
              ],
            ),
      child: Loader(
        key: ValueKey(_shown),
        load: () async => listOf(await session.api.get('/api/assets/${widget.assetId}/attachments'), Attachment.new),
        builder: (context, items, _) => items.isEmpty
            ? const Text('None yet.', style: TextStyle(color: Palette.quiet))
            : Wrap(spacing: 10, runSpacing: 10, children: [for (final a in items) _tile(context, a)]),
      ),
    );
  }

  Widget _tile(BuildContext context, Attachment item) {
    final isMain = item.id == widget.mainId;
    return Semantics(
      button: true,
      label: '${item.caption ?? item.fileName}${isMain ? ', main photo' : ''}',
      child: InkWell(
        onTap: () => _show(context, item, isMain: isMain, onChanged: _changed),
        child: item.hasThumbnail
            ? Stack(
                children: [
                  Thumbnail(item.id, size: 92),
                  if (isMain)
                    Positioned(
                      left: 4,
                      bottom: 4,
                      child: Container(
                        padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 1),
                        decoration: BoxDecoration(color: Palette.base, borderRadius: BorderRadius.circular(3)),
                        child: const Text('Main', style: TextStyle(fontSize: 12)),
                      ),
                    ),
                ],
              )
            : Container(
                width: 92,
                height: 92,
                decoration: BoxDecoration(color: Palette.raised, borderRadius: BorderRadius.circular(5)),
                child: const Icon(Icons.picture_as_pdf_outlined, size: 34),
              ),
      ),
    );
  }
}
