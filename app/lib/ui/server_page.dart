import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import 'common.dart';
import 'directory_panel.dart';
import 'email_panel.dart';
import 'sso_panel.dart';
import 'table.dart';
import 'theme.dart';

/// Email and file storage for everyone who uses this server.
class ServerPage extends StatelessWidget {
  const ServerPage({super.key});

  @override
  Widget build(BuildContext context) => Page(
    title: 'Server settings',
    child: Loader(
      load: () async => await context.session.api.get('/api/settings') as Json,
      builder: (context, settings, reload) => ListView(
        padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
        children: [
          if (settings['canKeepSecrets'] != true)
            const Padding(
              padding: EdgeInsets.only(bottom: 14),
              child: Text(
                'This server cannot save passwords yet. Give it a folder for its encryption key (Secrets__KeyPath), then restart it.',
                style: TextStyle(color: Palette.wait),
              ),
            ),
          EmailPanel(
            settings['email'],
            (settings['emailProviders'] as List? ?? const []).cast<Json>(),
            reload,
            certificate: settings['hasMicrosoftCertificate'] == true,
          ),
          const SizedBox(height: 14),
          _Storage(settings['storage'], reload),
          const SizedBox(height: 14),
          SsoPanel(settings['singleSignOn'], reload),
          if (settings['directory'] != null) ...[const SizedBox(height: 14), DirectoryPanel(settings['directory'], reload)],
        ],
      ),
    ),
  );
}

const managedNote = Padding(
  padding: EdgeInsets.only(top: 10),
  child: Text("Set in the server's own configuration, so it cannot be changed here.", style: TextStyle(color: Palette.quiet)),
);

class _Storage extends StatelessWidget {
  const _Storage(this.now, this.reload);
  final Json now;
  final Future<void> Function() reload;

  Future<void> _change(BuildContext context) async {
    final kind = await pickOne(context, 'Where should new files go?', const [
      ('Folder', "The server's folder, or a network share mounted there"),
      ('Amazon', 'Amazon S3'),
      ('Other', 'Another S3-compatible service'),
    ]);
    if (kind == null || !context.mounted) return;
    final api = context.session.api;
    Future<void> save(Json v) => api.put('/api/settings/storage', v, now['version']);
    const older = 'Files already stored stay where they are and keep opening.';
    bool saved;
    if (kind == 'Folder') {
      saved =
          await confirm(context, "Use the server's folder for new files?", older, 'Use the folder') &&
          context.mounted &&
          await attempt(context, () => save({'kind': 'Folder'}));
    } else {
      final amazon = kind == 'Amazon', same = now['kind'] == 'S3' && (now['endpoint'] == null) == amazon;
      Object? was(String key) => same ? now[key] : null;
      final keep = same && now['hasSecret'] == true ? ' (blank keeps the saved one)' : '';
      saved = await askAndSave(
        context,
        title: amazon ? 'Amazon S3' : 'S3-compatible service',
        action: 'Test and save',
        asks: [
          if (!amazon) Ask.text('endpoint', 'Address, such as https://storage.example.com', initial: was('endpoint'), required: true),
          Ask.text('bucket', 'Bucket', initial: was('bucket'), required: true),
          Ask.text(
            'region',
            amazon ? 'Region, such as ap-southeast-2' : 'Region (blank if none)',
            initial: was('region'),
            required: amazon,
          ),
          Ask.text('prefix', 'Folder inside the bucket (optional)', initial: was('prefix')),
          Ask.text(
            'accessKey',
            amazon ? "Access key (blank uses the server's AWS role)" : 'Access key',
            initial: was('accessKey'),
            required: !amazon,
          ),
          Ask.text('secretKey', 'Secret key$keep', secret: true),
          if (!amazon) ...[
            Ask.yes('pathStyle', 'Bucket name goes in the path (usual)', initial: !same || now['pathStyle'] == true),
            Ask.yes('allowHttp', 'Allow an address without HTTPS (private network only)', initial: same && now['allowHttp'] == true),
          ],
        ],
        save: (v) => save({...v, 'kind': 'S3'}),
      );
    }
    if (!saved) return;
    if (context.mounted) say(context, 'Saved and tested. $older');
    await reload();
  }

  @override
  Widget build(BuildContext context) {
    final s3 = now['kind'] == 'S3', managed = now['managedByServer'] == true, older = (now['older'] as List).cast<String>();
    return Panel(
      title: 'File storage',
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Fact('New files go to', s3 ? 'The bucket ${now['bucket']}' : "The server's folder"),
          if (s3) ...[
            Fact('Service', now['endpoint'] ?? 'Amazon S3, ${now['region']}'),
            Fact('Folder', now['prefix']),
            Fact('Access key', now['accessKey'] ?? "The server's AWS role"),
          ],
          if (older.isNotEmpty) Fact('Older files in', older.join(', ')),
          if (managed) managedNote,
          const SizedBox(height: 14),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              if (!managed) FilledButton(onPressed: () => _change(context), child: const Text('Change')),
              OutlinedButton(
                onPressed: () => attempt(
                  context,
                  () => context.session.api.post('/api/settings/storage/test'),
                  done: 'Storage works. A test file was saved, read and deleted.',
                ),
                child: const Text('Test storage'),
              ),
            ],
          ),
        ],
      ),
    );
  }
}
