import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import 'common.dart';
import 'server_page.dart';
import 'table.dart';
import 'theme.dart';

const _names = {
  'AmazonSes': 'Amazon SES',
  'Smtp2Go': 'SMTP2GO',
  'Microsoft365': 'Microsoft 365',
  'GoogleWorkspace': 'Google Workspace',
  'Custom': 'Another mail server',
};
String _name(Object? provider) => _names[provider] ?? '$provider';

String _way(Object? provider, Object? method) => switch (method) {
  'Api' => 'Web API',
  'Microsoft365' => 'Microsoft Graph',
  _ => provider == 'Microsoft365' ? 'SMTP with OAuth' : 'SMTP mail server',
};

/// Amazon's names for places, for the regions people know by city. Any other shows its code alone.
const _places = {
  'us-east-1': 'N. Virginia', 'us-east-2': 'Ohio', 'us-west-1': 'N. California', 'us-west-2': 'Oregon', 'ca-central-1': 'Montreal', //
  'ca-west-1': 'Calgary',
  'mx-central-1': 'Mexico',
  'sa-east-1': 'São Paulo',
  'eu-west-1': 'Ireland',
  'eu-west-2': 'London',
  'eu-west-3': 'Paris',
  'eu-central-1': 'Frankfurt', 'eu-central-2': 'Zurich', 'eu-north-1': 'Stockholm', 'eu-south-1': 'Milan', 'eu-south-2': 'Spain',
  'il-central-1': 'Tel Aviv', 'me-south-1': 'Bahrain', 'af-south-1': 'Cape Town', 'ap-south-1': 'Mumbai', 'ap-south-2': 'Hyderabad',
  'ap-southeast-1': 'Singapore',
  'ap-southeast-2': 'Sydney',
  'ap-southeast-3': 'Jakarta',
  'ap-southeast-4': 'Melbourne',
  'ap-southeast-5': 'Malaysia',
  'ap-southeast-6': 'New Zealand',
  'ap-southeast-7': 'Thailand',
  'ap-northeast-1': 'Tokyo',
  'ap-northeast-2': 'Seoul',
  'ap-northeast-3': 'Osaka',
  'ap-east-2': 'Taipei', 'us-gov-east-1': 'GovCloud East', 'us-gov-west-1': 'GovCloud West',
};

const _encryption = {'StartTls': 'STARTTLS', 'SslOnConnect': 'TLS from the start', 'None': 'no encryption'};

/// "Name <address>", as the server keeps it, in its two parts.
(String?, String?) splitSender(String? from) {
  final parts = RegExp(r'^\s*(.*?)\s*<([^<>]*)>\s*$').firstMatch(from ?? '');
  if (parts == null) return (null, from);
  var name = parts[1]!;
  if (name.length > 1 && name.startsWith('"') && name.endsWith('"')) {
    name = name.substring(1, name.length - 1).replaceAllMapped(RegExp(r'\\(.)'), (m) => m[1]!);
  }
  return (name.isEmpty ? null : name, parts[2]);
}

/// Quoted when it must be, so that a comma or another sign in the name does not end it.
String? joinSender(String? name, String? address) => name == null || address == null
    ? address
    : RegExp(r'[()<>\[\]:;@\\,."]').hasMatch(name)
    ? '"${name.replaceAllMapped(RegExp(r'[\\"]'), (m) => '\\${m[0]}')}" <$address>'
    : '$name <$address>';

/// How this server sends email. The server lists the providers, and what each needs.
class EmailPanel extends StatelessWidget {
  const EmailPanel(this.now, this.providers, this.reload, {super.key, required this.certificate});
  final Json now;
  final List<Json> providers;
  final Future<void> Function() reload;

  /// The server has a certificate to sign in to Microsoft with.
  final bool certificate;

  List<Ask> _asks(Json provider) {
    final name = provider['provider'] as String, methods = (provider['methods'] as List).cast<Json>();
    final before = now['provider'] == name ? methods.where((m) => m['method'] == now['method']).firstOrNull : null;
    final (sender, address) = splitSender(now['from']);
    return [
      if (methods.length > 1)
        Ask.choice(
          'method',
          'Way to send',
          [for (final (i, m) in methods.indexed) (m['method'], '${_way(name, m['method'])}${i == 0 ? ' (recommended)' : ''}')],
          initial: (before ?? methods.first)['method'],
          required: true,
        ),
      for (final m in methods) ..._details(name, m, m == before, (above) => methods.length == 1 || above['method'] == m['method'], sender),
      Ask.text('from', name == 'Microsoft365' ? 'Send from this mailbox' : 'Send from this address', initial: address, required: true),
      // Servers before this setting do not list it, and would drop it without saying so.
      if (methods.every((m) => (m['optional'] as List).contains('replyTo')))
        Ask.text('replyTo', 'Send replies to (optional)', initial: now['replyTo']),
      Ask.text('to', 'Send daily reminders to (optional)', initial: now['to']),
      Ask.number('hour', 'Hour to send reminders (0 to 23)', initial: now['hour'], required: true),
      Ask.number('days', 'Days ahead to include', initial: now['days'], required: true),
    ];
  }

  /// What one way of sending needs. [same] when it is the way in use, so its details can be shown again.
  List<Ask> _details(String name, Json method, bool same, bool Function(Json) chosen, String? sender) {
    final needs = (method['required'] as List).cast<String>(), takes = {...needs, ...(method['optional'] as List).cast<String>()};
    final regions = (method['regions'] as List).cast<Json>(), ports = (method['ports'] as List).cast<Json>();
    final api = method['method'] == 'Api',
        amazon = name == 'AmazonSes',
        postmark = name == 'Postmark',
        microsoft = name == 'Microsoft365',
        google = name == 'GoogleWorkspace';
    Object? was(String key) => same ? now[key] : null;
    final keep = same && now['hasSecret'] == true ? ' (blank keeps the saved one)' : '';
    Ask text(String key, String label, {bool secret = false, bool? required, bool Function(Json)? when}) => Ask.text(
      key,
      label,
      initial: secret ? null : was(key),
      secret: secret,
      required: required ?? needs.contains(key),
      when: when ?? chosen,
    );
    String connection(Object? port, Object? security) => '$port $security';
    final choices = [for (final p in ports) (connection(p['port'], p['security']), 'Port ${p['port']}, ${_encryption[p['security']]}')];
    final used = same ? connection(now['port'], now['security']) : choices.firstOrNull?.$1;
    return [
      if (regions.isNotEmpty)
        Ask.choice(
          'region',
          postmark
              ? 'Kind of stream'
              : google
              ? 'Google server'
              : 'Region',
          [
            for (final r in regions)
              (
                r['region'],
                switch (r['region']) {
                  'Broadcast' => 'Broadcast (not for reminders)',
                  'Relay' => 'SMTP relay (recommended)',
                  'Gmail' => 'Gmail, with one account',
                  final String code => _places[code] == null ? code : '${_places[code]} ($code)',
                  _ => '',
                },
              ),
          ],
          // Older settings only have the mail server. Nobody is given an Amazon region they did not choose.
          initial:
              was('region') ??
              (same ? regions.where((r) => r['host'] == now['host']).firstOrNull : (amazon ? null : regions.first))?['region'],
          required: true,
          when: chosen,
        ),
      if (takes.contains('domain')) text('domain', 'Sending domain, such as mg.example.com'),
      if (needs.contains('host')) text('host', 'Mail server'),
      if (takes.contains('port') && ports.isEmpty) ...[
        Ask.number('port', 'Port', initial: was('port') ?? 587, required: true, when: chosen),
        Ask.choice(
          'security',
          'Encryption',
          const [
            ('StartTls', 'STARTTLS (usual for port 587)'),
            ('SslOnConnect', 'TLS from the start (usual for port 465)'),
            ('None', 'None, for a private network without a password'),
          ],
          initial: was('security') ?? 'StartTls',
          required: true,
          when: chosen,
        ),
      ],
      if (takes.contains('tenantId')) text('tenantId', 'Directory (tenant) ID'),
      if (takes.contains('clientId')) text('clientId', 'Application (client) ID'),
      if (takes.contains('userName'))
        text(
          'userName',
          amazon && api
              ? "Access key ID (blank uses the server's AWS role)"
              : amazon
              ? 'SMTP user name (not an access key)'
              : postmark
              ? 'Access key (only if the stream has its own)'
              : microsoft
              ? 'Mailbox that signs in, if it is another one'
              : name == 'Mailjet'
              ? 'API key'
              : google
              ? "Google account (blank if the relay allows this server's address)"
              : needs.contains('userName')
              ? 'SMTP user name'
              : 'User name (blank if none)',
        ),
      if (takes.contains('useCertificate') && (certificate || was('useCertificate') == true))
        Ask.yes('useCertificate', "Sign in with the server's certificate", initial: was('useCertificate') == true, when: chosen),
      if (takes.contains('secret'))
        text(
          'secret',
          '${microsoft
              ? 'Client secret'
              : amazon && api
              ? 'Secret access key'
              : name == 'Mailgun' && api
              ? 'Domain sending key'
              : name == 'SendGrid' || name == 'Resend' || name == 'SparkPost' || (name == 'Smtp2Go' || name == 'Brevo') && api
              ? 'API key'
              : postmark
              ? (api ? 'Server API token' : 'Server API token, or the secret key')
              : name == 'Mailjet'
              ? 'Secret key'
              : google
              ? 'App password'
              : needs.contains('userName')
              ? 'SMTP password'
              : 'Password'}$keep',
          secret: true,
          required: needs.contains('secret') && keep.isEmpty,
          when: (above) => chosen(above) && above['useCertificate'] != true,
        ),
      if (takes.contains('sessionToken')) text('sessionToken', 'Session token (temporary keys only)', secret: true),
      if (takes.contains('stream')) text('stream', 'Message stream ID (blank for the usual one)'),
      if (takes.contains('configurationSet')) text('configurationSet', 'Configuration set (optional)'),
      if (choices.length > 1) ...[
        Ask.yes('otherPort', 'Choose the port and encryption', initial: used != choices.first.$1, when: chosen),
        Ask.choice(
          'connection',
          'Port and encryption',
          choices,
          initial: choices.any((c) => c.$1 == used) ? used : null,
          required: true,
          when: (above) => chosen(above) && above['otherPort'] == true,
        ),
      ],
      // Graph always uses the mailbox's own name.
      if (method['method'] != 'Microsoft365') Ask.text('fromName', 'Sender name (optional)', initial: sender, when: chosen),
    ];
  }

  Future<void> _change(BuildContext context) async {
    final choice = await pickOne<Json>(context, 'How should Custodia send email?', [
      for (final p in providers) (p, _name(p['provider'])),
      (const {}, 'Do not send email'),
    ]);
    if (choice == null || !context.mounted) return;
    final api = context.session.api;
    Future<void> save(Json v) => api.put('/api/settings/email', v, now['version']);
    if (choice.isEmpty) {
      if (await confirm(context, 'Stop sending email?', 'The daily reminder email stops. Reminders still show in the app.', 'Stop email') &&
          context.mounted &&
          await attempt(context, () => save({'method': 'Off'}), done: 'Email is off')) {
        await reload();
      }
      return;
    }
    final methods = (choice['methods'] as List).cast<Json>();
    if (await askAndSave(
      context,
      title: _name(choice['provider']),
      action: 'Save email settings',
      asks: _asks(choice),
      save: (v) {
        final method = methods.firstWhere((m) => m['method'] == (v['method'] ?? methods.first['method']));
        final usual = (method['ports'] as List).cast<Json>().firstOrNull;
        final connection =
            (v['connection'] as String?)?.split(' ') ?? (usual == null ? null : ['${usual['port']}', '${usual['security']}']);
        return save({
          ...{...v}..removeWhere((key, _) => const {'connection', 'otherPort', 'fromName'}.contains(key)),
          if (connection != null) ...{'port': int.parse(connection[0]), 'security': connection[1]},
          'provider': choice['provider'],
          'method': method['method'],
          'from': joinSender(v['fromName'], v['from']),
          if (v.containsKey('replyTo')) 'replyTo': v['replyTo'] ?? '', // null would keep the saved one
        });
      },
    )) {
      if (context.mounted) say(context, 'Email settings saved. Send a test to check them.');
      await reload();
    }
  }

  @override
  Widget build(BuildContext context) {
    final off = now['method'] == 'Off', managed = now['managedByServer'] == true, to = now['to'] as String?, provider = now['provider'];
    final custom = provider == 'Custom', role = provider == 'AmazonSes' && now['method'] == 'Api' && now['userName'] == null;
    // These two may know the server by its address, with no user name or password.
    final saved = now['hasSecret'] == true, open = (custom || provider == 'GoogleWorkspace') && now['userName'] == null;
    return Panel(
      title: 'Email',
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          if (off)
            const Text('Off. Set it up to get a daily email of overdue and upcoming work.', style: TextStyle(color: Palette.quiet))
          else ...[
            Fact('Sent through', custom ? '${now['host']}, port ${now['port']}' : '${_name(provider)}, ${_way(provider, now['method'])}'),
            Fact('Region', now['region']),
            Fact('Domain', now['domain']),
            Fact('Stream', now['stream']),
            Fact('Account', now['userName'] ?? now['clientId']),
            if (now['useCertificate'] == true)
              const Fact('Signs in with', "The server's certificate")
            else if (role)
              const Fact('Signs in with', "The server's AWS role")
            else if (saved)
              const Fact('Signs in with', 'A saved password or key, which is never shown')
            else if (!open && !managed)
              const Text('The password or key cannot be read. Enter it again.', style: TextStyle(color: Palette.bad)),
            Fact('From', now['from']),
            Fact('Replies go to', now['replyTo']),
            Fact(
              'Daily reminders',
              to == null ? 'Not sent, because nobody is listed' : '$to, from ${now['hour']}:00, ${now['days']} days ahead',
            ),
          ],
          if (managed) managedNote,
          const SizedBox(height: 14),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              if (!managed && providers.isNotEmpty)
                FilledButton(onPressed: () => _change(context), child: Text(off ? 'Set up email' : 'Change')),
              if (!off)
                OutlinedButton(
                  onPressed: () async {
                    String? id;
                    if (await askAndSave(
                          context,
                          title: 'Send a test email',
                          action: 'Send test',
                          asks: const [Ask.text('to', 'Send to', required: true)],
                          save: (v) async => id = (await context.session.api.post('/api/settings/email/test', v))?['messageId'],
                        ) &&
                        context.mounted) {
                      say(context, 'The mail service accepted the test. Check the inbox.${id == null ? '' : ' Message ID: $id'}');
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
