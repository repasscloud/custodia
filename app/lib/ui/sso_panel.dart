import 'package:flutter/material.dart' hide Page;
import 'package:flutter/services.dart';

import '../data/api.dart';
import 'common.dart';
import 'table.dart';
import 'theme.dart';

/// Single sign-on: the provider, and which of its groups get which role.
class SsoPanel extends StatelessWidget {
  const SsoPanel(this.now, this.reload, {super.key});
  final Json now;
  final Future<void> Function() reload;

  List<Json> get _groups => (now['groups'] as List).cast<Json>();

  Future<void> _save(BuildContext context, Json changes) => context.session.api.put('/api/settings/sso', {
    for (final key in const ['enabled', 'name', 'authority', 'clientId', 'publicUrl', 'scopes', 'groupsClaim', 'sessionHours', 'groups'])
      key: now[key],
    ...changes,
  }, now['version']);

  Future<void> _setUp(BuildContext context) async {
    final saved = now['authority'] as String?;
    final kind = await pickOne(context, 'Who does your organisation sign in with?', const [
      ('entra', 'Microsoft Entra ID (Azure AD)'),
      ('okta', 'Okta'),
      ('other', 'Another OpenID Connect provider'),
    ]);
    if (kind == null || !context.mounted) return;
    const microsoft = 'https://login.microsoftonline.com/';
    final was = saved == null
        ? null
        : saved.startsWith(microsoft)
        ? 'entra'
        : now['name'] == 'Okta'
        ? 'okta'
        : 'other';
    final same = was == kind, keep = same && now['hasSecret'] == true ? ' (blank keeps the saved one)' : '';
    if (await askAndSave(
      context,
      title: kind == 'entra' ? 'Microsoft Entra ID' : (kind == 'okta' ? 'Okta' : 'OpenID Connect provider'),
      action: 'Check and save',
      asks: [
        if (kind == 'entra')
          Ask.text(
            'tenant',
            'Directory (tenant) ID',
            initial: same ? saved!.substring(microsoft.length).split('/').first : null,
            required: true,
          )
        else
          Ask.text(
            'authority',
            kind == 'okta' ? 'Okta address, such as https://example.okta.com' : 'Issuer address',
            initial: same ? saved : null,
            required: true,
          ),
        Ask.text(
          'clientId',
          kind == 'entra' ? 'Application (client) ID' : 'Client ID',
          initial: same ? now['clientId'] : null,
          required: true,
        ),
        Ask.text('secret', 'Client secret$keep', secret: true, required: keep.isEmpty),
        Ask.text(
          'name',
          'Name on the button: "Sign in with..."',
          initial: same ? now['name'] : const {'entra': 'Microsoft', 'okta': 'Okta'}[kind],
          required: true,
        ),
        Ask.text('publicUrl', "This server's address", initial: now['publicUrl'] ?? context.session.server?.origin, required: true),
        if (kind != 'entra') ...[
          Ask.text('scopes', 'Scopes', initial: same ? now['scopes'] : 'openid profile email groups', required: true),
          Ask.text('groupsClaim', 'Claim that lists groups', initial: same ? now['groupsClaim'] : 'groups', required: true),
        ],
        Ask.number('sessionHours', 'Hours before signing in again', initial: now['sessionHours'], required: true),
        Ask.yes('enabled', 'Show the button on the sign-in page', initial: !same || now['enabled'] == true),
      ],
      save: (v) => _save(context, {
        if (kind == 'entra') ...{'scopes': 'openid profile email', 'groupsClaim': 'groups'},
        ...{...v}..remove('tenant'),
        if (kind == 'entra') 'authority': '$microsoft${v['tenant']}/v2.0',
      }),
    )) {
      if (context.mounted) say(context, 'Single sign-on saved');
      await reload();
    }
  }

  Future<void> _group(BuildContext context, List<Json> roles, [int? at]) async {
    final old = at == null ? null : _groups[at];
    if (await askAndSave(
      context,
      title: old == null ? 'Add a group' : 'Edit group',
      action: old == null ? 'Add group' : 'Save changes',
      asks: [
        Ask.text('group', 'Group (object ID for Entra ID, name for Okta)', initial: old?['group'], required: true),
        Ask.text('name', 'Note to recognise it by (optional)', initial: old?['name']),
        Ask.choice('roleId', 'Role', [for (final r in roles) (r['id'], r['name'])], initial: old?['roleId'], required: true),
        Ask.choice(
          'departmentId',
          'Only this department (blank for all)',
          nodeChoices(context.session.lookups.departments),
          initial: old?['departmentId'],
        ),
      ],
      save: (v) => _save(context, {
        'groups': at == null ? [..._groups, v] : ([..._groups]..[at] = v),
      }),
    )) {
      await reload();
    }
  }

  Future<void> _rearrange(BuildContext context, List<Json> groups) async {
    if (await attempt(context, () => _save(context, {'groups': groups}))) await reload();
  }

  @override
  Widget build(BuildContext context) {
    final set = now['authority'] != null, departments = context.session.lookups.departments, groups = _groups;
    return Panel(
      title: 'Single sign-on',
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          if (!set)
            const Text(
              'Off. Set it up so people sign in with their work account, and get their role from a group.',
              style: TextStyle(color: Palette.quiet),
            )
          else ...[
            Fact('Button', now['enabled'] == true ? 'Sign in with ${now['name']}' : 'Off'),
            Fact('Provider', now['authority']),
            Fact('Client ID', now['clientId']),
            Fact('Sign in again after', '${now['sessionHours']} hours'),
            if (now['hasSecret'] != true)
              const Text('The client secret cannot be read. Choose Change and enter it again.', style: TextStyle(color: Palette.bad)),
            const SizedBox(height: 10),
            const Text('Register this redirect address with the provider:', style: TextStyle(color: Palette.quiet)),
            Row(
              children: [
                Expanded(child: SelectableText('${now['redirectUrl']}')),
                IconButton(
                  tooltip: 'Copy redirect address',
                  icon: const Icon(Icons.copy, size: 18),
                  onPressed: () => attempt(context, () => Clipboard.setData(ClipboardData(text: '${now['redirectUrl']}')), done: 'Copied'),
                ),
              ],
            ),
          ],
          const SizedBox(height: 14),
          Align(
            alignment: Alignment.centerLeft,
            child: FilledButton(onPressed: () => _setUp(context), child: Text(set ? 'Change' : 'Set up single sign-on')),
          ),
          if (set && context.session.can('users.manage'))
            Loader(
              load: () async => (await context.session.api.get('/api/roles') as List).cast<Json>(),
              builder: (context, roles, _) {
                final names = {for (final r in roles) r['id']: r['name'] as String};
                final places = {for (final d in nodeChoices(departments)) d.$1: d.$2};
                return Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    const SizedBox(height: 18),
                    Text('Groups that may sign in', style: Theme.of(context).textTheme.titleSmall),
                    const SizedBox(height: 4),
                    Text(
                      groups.isEmpty
                          ? 'Nobody can use single sign-on until you add a group.'
                          : 'If someone is in several, the first one here decides their role.',
                      style: const TextStyle(color: Palette.quiet),
                    ),
                    for (final (i, g) in groups.indexed)
                      ListTile(
                        contentPadding: EdgeInsets.zero,
                        dense: true,
                        title: Text('${i + 1}. ${g['name'] ?? g['group']}'),
                        subtitle: Text(
                          [
                            names[g['roleId']] ?? 'Role no longer exists',
                            if (g['departmentId'] != null) 'only ${places[g['departmentId']] ?? 'a department that is not in use'}',
                          ].join(', '),
                        ),
                        onTap: () => _group(context, roles, i),
                        trailing: Row(
                          mainAxisSize: MainAxisSize.min,
                          children: [
                            if (i > 0)
                              IconButton(
                                tooltip: 'Move up',
                                icon: const Icon(Icons.arrow_upward, size: 18),
                                onPressed: () => _rearrange(
                                  context,
                                  [...groups]
                                    ..insert(i - 1, ([...groups]).removeAt(i))
                                    ..removeAt(i + 1),
                                ),
                              ),
                            IconButton(
                              tooltip: 'Remove',
                              icon: const Icon(Icons.delete_outline, size: 18),
                              onPressed: () async {
                                if (await confirm(
                                      context,
                                      'Remove this group?',
                                      'Its members lose access at their next sign-in, unless another group here includes them.',
                                      'Remove group',
                                    ) &&
                                    context.mounted) {
                                  await _rearrange(context, [...groups]..removeAt(i));
                                }
                              },
                            ),
                          ],
                        ),
                      ),
                    const SizedBox(height: 8),
                    Align(
                      alignment: Alignment.centerLeft,
                      child: OutlinedButton.icon(
                        onPressed: () => _group(context, roles),
                        icon: const Icon(Icons.add, size: 18),
                        label: const Text('Add group'),
                      ),
                    ),
                  ],
                );
              },
            ),
        ],
      ),
    );
  }
}
