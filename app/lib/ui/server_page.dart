import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import 'common.dart';
import 'directory_panel.dart';
import 'sso_panel.dart';
import 'table.dart';
import 'theme.dart';

/// A mail service with its details filled in. [user] is the name that service always uses.
typedef _MailService = ({String name, String host, String? user, String userLabel, String secretLabel});

const _services = <_MailService>[
  (name: 'Mailgun', host: 'smtp.mailgun.org', user: null, userLabel: 'SMTP user name', secretLabel: 'SMTP password'),
  (name: 'SendGrid', host: 'smtp.sendgrid.net', user: 'apikey', userLabel: 'User name (always apikey)', secretLabel: 'API key'),
  (
    name: 'Amazon SES',
    host: 'email-smtp.us-east-1.amazonaws.com',
    user: null,
    userLabel: 'SMTP user name (not an access key)',
    secretLabel: 'SMTP password',
  ),
  (
    name: 'Postmark',
    host: 'smtp.postmarkapp.com',
    user: null,
    userLabel: 'Access key (only if the stream has its own)',
    secretLabel: 'Server API token, or the secret key',
  ),
  (name: 'Another mail server', host: '', user: null, userLabel: 'User name (blank if none)', secretLabel: 'Password'),
];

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
          _Email(settings['email'], reload),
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

const _managed = Padding(
  padding: EdgeInsets.only(top: 10),
  child: Text("Set in the server's own configuration, so it cannot be changed here.", style: TextStyle(color: Palette.quiet)),
);

class _Email extends StatelessWidget {
  const _Email(this.now, this.reload);
  final Json now;
  final Future<void> Function() reload;

  Future<void> _change(BuildContext context) async {
    final choice = await pickOne(context, 'How should Custodia send email?', [
      for (final s in _services) (s.name, s.name),
      ('Microsoft365', 'Microsoft 365'),
      ('Off', 'Do not send email'),
    ]);
    if (choice == null || !context.mounted) return;
    final api = context.session.api;
    Future<void> save(Json v) => api.put('/api/settings/email', v, now['version']);
    if (choice == 'Off') {
      if (await confirm(context, 'Stop sending email?', 'The daily reminder email stops. Reminders still show in the app.', 'Stop email') &&
          context.mounted &&
          await attempt(context, () => save({'method': 'Off'}), done: 'Email is off')) {
        await reload();
      }
      return;
    }
    final service = _services.where((s) => s.name == choice).firstOrNull;
    // Saved details are only offered again for the service they belong to.
    final same = service == null ? now['method'] == 'Microsoft365' : now['method'] == 'Smtp' && _serviceOf(now['host']) == service.name;
    final keep = same && now['hasSecret'] == true ? ' (blank keeps the saved one)' : '';
    if (await askAndSave(
      context,
      title: service?.name ?? 'Microsoft 365',
      action: 'Save email settings',
      asks: [
        if (service == null) ...[
          Ask.text('tenantId', 'Directory (tenant) ID', initial: same ? now['tenantId'] : null, required: true),
          Ask.text('clientId', 'Application (client) ID', initial: same ? now['clientId'] : null, required: true),
          Ask.text('secret', 'Client secret$keep', secret: true, required: keep.isEmpty),
        ] else ...[
          Ask.text('host', 'Mail server', initial: same ? now['host'] : service.host, required: true),
          Ask.number('port', 'Port', initial: same ? now['port'] : 587, required: true),
          Ask.choice(
            'security',
            'Encryption',
            const [
              ('StartTls', 'STARTTLS (usual for port 587)'),
              ('SslOnConnect', 'TLS from the start (usual for port 465)'),
              ('None', 'None, for a private network without a password'),
            ],
            initial: same ? now['security'] : 'StartTls',
            required: true,
          ),
          Ask.text(
            'userName',
            service.userLabel,
            initial: same ? now['userName'] : service.user,
            required: service.host.isNotEmpty && service.name != 'Postmark',
          ),
          Ask.text('secret', '${service.secretLabel}$keep', secret: true, required: service.host.isNotEmpty && keep.isEmpty),
        ],
        Ask.text('from', service == null ? 'Send from this mailbox' : 'Send from this address', initial: now['from'], required: true),
        Ask.text('to', 'Send daily reminders to (optional)', initial: now['to']),
        Ask.number('hour', 'Hour to send reminders (0 to 23)', initial: now['hour'], required: true),
        Ask.number('days', 'Days ahead to include', initial: now['days'], required: true),
      ],
      save: (v) => save({...v, 'method': service == null ? 'Microsoft365' : 'Smtp'}),
    )) {
      if (context.mounted) say(context, 'Email settings saved. Send a test to check them.');
      await reload();
    }
  }

  static String _serviceOf(String? host) => _services
      .firstWhere(
        (s) =>
            s.host == host ||
            s.name == 'Amazon SES' && RegExp(r'^email-smtp\..*\.amazonaws\.com$').hasMatch(host ?? '') ||
            s.name == 'Mailgun' && host == 'smtp.eu.mailgun.org',
        orElse: () => _services.last,
      )
      .name;

  @override
  Widget build(BuildContext context) {
    final off = now['method'] == 'Off', managed = now['managedByServer'] == true, to = now['to'] as String?;
    return Panel(
      title: 'Email',
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          if (off)
            const Text('Off. Set it up to get a daily email of overdue and upcoming work.', style: TextStyle(color: Palette.quiet))
          else ...[
            Fact('Sent through', now['method'] == 'Smtp' ? '${now['host']}, port ${now['port']}' : 'Microsoft 365'),
            Fact('Account', now['userName'] ?? now['clientId']),
            Fact('From', now['from']),
            Fact(
              'Daily reminders',
              to == null ? 'Not sent, because nobody is listed' : '$to, from ${now['hour']}:00, ${now['days']} days ahead',
            ),
          ],
          if (managed) _managed,
          const SizedBox(height: 14),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              if (!managed) FilledButton(onPressed: () => _change(context), child: Text(off ? 'Set up email' : 'Change')),
              if (!off)
                OutlinedButton(
                  onPressed: () async {
                    if (await askAndSave(
                          context,
                          title: 'Send a test email',
                          action: 'Send test',
                          asks: const [Ask.text('to', 'Send to', required: true)],
                          save: (v) => context.session.api.post('/api/settings/email/test', v),
                        ) &&
                        context.mounted) {
                      say(context, 'The mail service accepted the test. Check the inbox.');
                    }
                  },
                  child: const Text('Send a test'),
                ),
            ],
          ),
        ],
      ),
    );
  }
}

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
          if (managed) _managed,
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
