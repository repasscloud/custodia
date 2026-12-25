import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import '../data/models.dart';
import '../data/session.dart';
import 'common.dart';
import 'theme.dart';

class SetupPage extends StatelessWidget {
  const SetupPage({super.key});
  @override
  Widget build(BuildContext context) => const DefaultTabController(
    length: 7,
    child: Page(
      title: 'Setup',
      child: Column(
        children: [
          TabBar(
            isScrollable: true,
            tabAlignment: TabAlignment.start,
            tabs: [
              Tab(text: 'Locations'),
              Tab(text: 'Departments'),
              Tab(text: 'Categories'),
              Tab(text: 'Custom fields'),
              Tab(text: 'Statuses'),
              Tab(text: 'People'),
              Tab(text: 'Suppliers'),
            ],
          ),
          Expanded(
            child: TabBarView(
              children: [
                NodesTab('locations'),
                NodesTab('departments'),
                NodesTab('categories'),
                _FieldsTab(),
                _StatusesTab(),
                _PeopleTab(),
                NodesTab('suppliers'),
              ],
            ),
          ),
        ],
      ),
    ),
  );
}

/// The common list with an add button, used by every setup tab.
class _Rows extends StatelessWidget {
  const _Rows({required this.add, required this.addLabel, required this.rows, required this.empty, this.top});
  final VoidCallback? add;
  final String addLabel, empty;
  final List<Widget> rows;
  final Widget? top;
  @override
  Widget build(BuildContext context) => ListView(
    padding: const EdgeInsets.all(20),
    children: [
      if (add != null)
        Align(
          alignment: Alignment.centerLeft,
          child: OutlinedButton.icon(onPressed: add, icon: const Icon(Icons.add, size: 18), label: Text(addLabel)),
        ),
      const SizedBox(height: 12),
      ?top,
      if (rows.isEmpty)
        Empty(empty)
      else
        Card(
          clipBehavior: Clip.antiAlias,
          child: Column(children: rows),
        ),
    ],
  );
}

const _locationKinds = [
  ('Site', 'Site'),
  ('Building', 'Building'),
  ('Floor', 'Floor'),
  ('Room', 'Room'),
  ('Storage', 'Storage'),
  ('Transit', 'Transit'),
  ('Other', 'Other'),
];

class NodesTab extends StatelessWidget {
  const NodesTab(this.route, {super.key});
  final String route;

  @override
  Widget build(BuildContext context) {
    final session = SessionScope.of(context), l = session.lookups, write = session.can('structure.write');
    final (nodes, one) = switch (route) {
      'locations' => (l.locations, 'location'),
      'departments' => (l.departments, 'department'),
      'categories' => (l.categories, 'category'),
      _ => (l.suppliers, 'supplier'),
    };
    Future<void> edit([Node? node, String? parent]) async {
      final saved = await askAndSave(
        context,
        title: node == null ? 'Add $one' : 'Edit ${node.name}',
        action: node == null ? 'Add $one' : 'Save changes',
        asks: [
          Ask.text('name', 'Name', initial: node?.name, required: true),
          if (route == 'locations') Ask.choice('kind', 'Type', _locationKinds, initial: node?.kind ?? 'Room', required: true),
          if (route != 'suppliers')
            Ask.choice('parentId', 'Inside', [
              for (final c in nodeChoices(nodes))
                if (c.$1 != node?.id) c,
            ], initial: node?.parentId ?? parent),
          if (node != null) Ask.yes('isActive', 'In use', initial: node.isActive),
        ],
        save: (v) => node == null ? session.api.post('/api/$route', v) : session.api.put('/api/$route/${node.id}', v, node.version),
      );
      if (saved && context.mounted) await attempt(context, session.refreshLookups);
    }

    Future<void> remove(Node node) async {
      if (!await confirm(
            context,
            'Delete ${node.name}?',
            'This works only if nothing uses it. Otherwise, edit it and turn off "In use".',
            'Delete',
          ) ||
          !context.mounted) {
        return;
      }
      if (await attempt(context, () => session.api.delete('/api/$route/${node.id}', node.version), done: 'Deleted ${node.name}') &&
          context.mounted) {
        await attempt(context, session.refreshLookups);
      }
    }

    final children = <String?, List<Node>>{};
    for (final n in nodes) {
      (children[n.parentId] ??= []).add(n);
    }
    final rows = <Widget>[];
    void add(String? parent, int depth) {
      for (final n in children[parent] ?? const <Node>[]) {
        rows.add(
          ListTile(
            dense: true,
            contentPadding: EdgeInsets.only(left: 16 + depth * 24, right: 8),
            title: Text(n.name, style: TextStyle(color: n.isActive ? null : Palette.done)),
            subtitle: n.kind == null && n.isActive ? null : Text([if (n.kind != null) n.kind!, if (!n.isActive) 'Not in use'].join(', ')),
            onTap: write ? () => edit(n) : null,
            trailing: !write
                ? null
                : Row(
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      if (route != 'suppliers')
                        IconButton(
                          tooltip: 'Add inside ${n.name}',
                          icon: const Icon(Icons.add, size: 18),
                          onPressed: () => edit(null, n.id),
                        ),
                      IconButton(tooltip: 'Delete ${n.name}', icon: const Icon(Icons.delete_outline, size: 18), onPressed: () => remove(n)),
                    ],
                  ),
          ),
        );
        if (depth < 20) add(n.id, depth + 1);
      }
    }

    add(null, 0);
    return _Rows(add: write ? edit : null, addLabel: 'Add $one', rows: rows, empty: 'Add the first $one to get started.');
  }
}

/// Offers the server's ready-made categories and fields, and lists exactly what is missing before anything is added.
Future<void> _addSet(BuildContext context) async {
  final session = context.session;
  var sets = <Json>[];
  if (!await attempt(context, () async => sets = (await session.api.get('/api/field-sets') as List).cast<Json>()) || !context.mounted) {
    return;
  }
  final id = await pickOne(context, 'What kind of organisation is it?', [
    for (final s in sets) (s['id'] as String, '${s['name']}: ${s['description']}'),
  ]);
  if (id == null || !context.mounted) return;
  final set = sets.firstWhere((s) => s['id'] == id);
  final adds = <String>[];
  for (final c in (set['categories'] as List).cast<Json>()) {
    final fields = [
      for (final f in c['fields'] as List)
        if (f['isNew']) f['name'],
    ];
    if (!c['isNew'] && fields.isEmpty) continue;
    adds.add('${c['name']}${c['isNew'] ? ' (new category)' : ''}${fields.isEmpty ? '' : ': ${fields.join(', ')}'}');
  }
  if (adds.isEmpty) return say(context, 'Everything in "${set['name']}" is already here');
  if (!await confirm(
        context,
        'Add fields for ${set['name']}?',
        '${adds.join('\n')}\n\nNothing that is already here is changed. Afterwards you can edit these, or stop using them.',
        'Add',
      ) ||
      !context.mounted) {
    return;
  }
  Json? done;
  if (await attempt(context, () async => done = await session.api.post('/api/field-sets/$id')) && context.mounted) {
    say(context, '${done!['categories']} categories and ${done!['fields']} fields added');
    await attempt(context, session.refreshLookups);
  }
}

class _FieldsTab extends StatelessWidget {
  const _FieldsTab();
  static const _types = [
    'Text',
    'Integer',
    'Decimal',
    'Currency',
    'Date',
    'DateTime',
    'Checkbox',
    'Select',
    'MultiSelect',
    'Url',
    'Reference',
  ];

  @override
  Widget build(BuildContext context) {
    final session = SessionScope.of(context), l = session.lookups, write = session.can('fields.write');
    Future<void> edit([CustomField? f]) async {
      final saved = await askAndSave(
        context,
        title: f == null ? 'Add custom field' : 'Edit ${f.name}',
        action: f == null ? 'Add field' : 'Save changes',
        asks: [
          Ask.text('name', 'Name', initial: f?.name, required: true),
          // The server fixes these once a field exists, because assets already hold values.
          if (f == null) ...[
            Ask.choice('type', 'Type', [for (final t in _types) (t, words(t))], initial: 'Text', required: true),
            Ask.choice('categoryId', 'Only for category (blank for all)', nodeChoices(l.categories)),
          ],
          if (f == null || f.options.isNotEmpty)
            Ask.text('options', 'Choices, one per line (for select types)', initial: f?.options.join('\n'), lines: 4),
          Ask.yes('isRequired', 'Must be filled in', initial: f?.isRequired ?? false),
          Ask.yes('isUnique', 'No two assets may share a value', initial: f?.isUnique ?? false),
          if (f != null) Ask.yes('isActive', 'In use', initial: f.isActive),
        ],
        save: (v) {
          final body = {
            'type': f?.type,
            'categoryId': f?.categoryId,
            ...v,
            'options': [
              for (final o in (v['options'] as String? ?? '').split('\n'))
                if (o.trim().isNotEmpty) o.trim(),
            ],
            if (f != null) ...{'isSearchable': f.j['isSearchable'], 'isFilterable': f.j['isFilterable'], 'sortOrder': f.j['sortOrder']},
          };
          return f == null ? session.api.post('/api/custom-fields', body) : session.api.put('/api/custom-fields/${f.id}', body, f.version);
        },
      );
      if (saved && context.mounted) await attempt(context, session.refreshLookups);
    }

    return _Rows(
      add: write ? edit : null,
      addLabel: 'Add field',
      top: write && session.can('structure.write') && !session.isLocal
          ? Align(
              alignment: Alignment.centerLeft,
              child: Padding(
                padding: const EdgeInsets.only(bottom: 12),
                child: TextButton(onPressed: () => _addSet(context), child: const Text('Add ready-made fields')),
              ),
            )
          : null,
      empty: 'Custom fields record details that only your organisation needs, such as RAM or registration number.',
      rows: [
        for (final f in l.fields)
          ListTile(
            dense: true,
            title: Text(f.name, style: TextStyle(color: f.isActive ? null : Palette.done)),
            onTap: write ? () => edit(f) : null,
            subtitle: Text(
              [
                words(f.type),
                f.categoryId == null ? 'All categories' : Lookups.path(l.categories, f.categoryId),
                if (f.isRequired) 'required',
                if (f.isUnique) 'unique',
                if (!f.isActive) 'not in use',
              ].join(', '),
            ),
          ),
      ],
    );
  }
}

class _StatusesTab extends StatelessWidget {
  const _StatusesTab();
  static const _kinds = ['Incoming', 'Available', 'Reserved', 'Assigned', 'OnLoan', 'InTransit', 'OutOfService', 'Lost', 'Retired'];

  @override
  Widget build(BuildContext context) {
    final session = SessionScope.of(context), write = session.can('structure.write');
    Future<void> edit([Status? s]) async {
      final saved = await askAndSave(
        context,
        title: s == null ? 'Add status' : 'Edit ${s.name}',
        action: s == null ? 'Add status' : 'Save changes',
        asks: [
          Ask.text('name', 'Name', initial: s?.name, required: true),
          Ask.choice('kind', 'What it means', [for (final k in _kinds) (k, words(k))], initial: s?.kind, required: true),
          Ask.number('sortOrder', 'Position in lists', initial: s?.sortOrder ?? 100, required: true),
          if (s != null) Ask.yes('isActive', 'In use', initial: s.isActive),
        ],
        save: (v) => s == null ? session.api.post('/api/statuses', v) : session.api.put('/api/statuses/${s.id}', v, s.version),
      );
      if (saved && context.mounted) await attempt(context, session.refreshLookups);
    }

    return _Rows(
      add: write ? edit : null,
      addLabel: 'Add status',
      empty: 'No statuses.',
      rows: [
        for (final s in session.lookups.statuses)
          ListTile(
            dense: true,
            title: StatusMark(s.name, s.kind),
            subtitle: Text('${words(s.kind)}${s.isActive ? '' : ', not in use'}'),
            onTap: write ? () => edit(s) : null,
          ),
      ],
    );
  }
}

class _PeopleTab extends StatefulWidget {
  const _PeopleTab();
  @override
  State<_PeopleTab> createState() => _PeopleTabState();
}

class _PeopleTabState extends State<_PeopleTab> {
  String _search = '';
  int _run = 0;

  @override
  Widget build(BuildContext context) {
    final session = context.session, write = session.can('structure.write');
    return Loader(
      key: ValueKey('$_search $_run'),
      load: () async =>
          Paged.of(await session.api.get('/api/people', {'search': _search, 'includeInactive': true, 'pageSize': 100}), Person.new),
      builder: (context, page, reload) {
        Future<void> edit([Person? p]) async {
          if (await askAndSave(
            context,
            title: p == null
                ? 'Add person'
                : p.fromDirectory
                ? 'Edit ${p.name} (the next Entra ID import replaces changes)'
                : 'Edit ${p.name}',
            action: p == null ? 'Add person' : 'Save changes',
            asks: [
              Ask.text('name', 'Name', initial: p?.name, required: true),
              Ask.text('email', 'Email', initial: p?.email),
              Ask.text('externalId', 'Employee or student number', initial: p?.externalId),
              Ask.choice('departmentId', 'Department', nodeChoices(session.lookups.departments), initial: p?.departmentId),
              if (p != null) Ask.yes('isActive', 'Can hold assets', initial: p.isActive),
            ],
            save: (v) => p == null ? session.api.post('/api/people', v) : session.api.put('/api/people/${p.id}', v, p.version),
          )) {
            await reload();
          }
        }

        return _Rows(
          add: write ? edit : null,
          addLabel: 'Add person',
          empty: 'No one matches.',
          top: Padding(
            padding: const EdgeInsets.only(bottom: 12),
            child: TextFormField(
              initialValue: _search,
              decoration: InputDecoration(
                hintText: 'Name, email or ID, then Enter',
                prefixIcon: const Icon(Icons.search),
                helperText: page.total > page.items.length
                    ? 'Showing ${page.items.length} of ${page.total}. Search to narrow the list.'
                    : 'People hold assets. They do not need a login or use a seat.',
              ),
              onFieldSubmitted: (v) => setState(() {
                _search = v.trim();
                _run++;
              }),
            ),
          ),
          rows: [
            for (final p in page.items)
              ListTile(
                dense: true,
                title: Text(p.name, style: TextStyle(color: p.isActive ? null : Palette.done)),
                subtitle: Text(
                  [p.email, p.externalId, if (p.fromDirectory) 'from Entra ID', if (!p.isActive) 'inactive'].nonNulls.join(', '),
                ),
                onTap: write ? () => edit(p) : null,
              ),
          ],
        );
      },
    );
  }
}

class UsersPage extends StatelessWidget {
  const UsersPage({super.key});
  @override
  Widget build(BuildContext context) {
    final system = context.session.can('system.manage');
    return Page(
      title: 'Users and seats',
      child: ListView(
        padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
        children: [
          if (system) ...[const _Seats(), const SizedBox(height: 14)],
          const _Users(),
        ],
      ),
    );
  }
}

class _Seats extends StatelessWidget {
  const _Seats();
  @override
  Widget build(BuildContext context) {
    final api = context.session.api;
    return Loader(
      load: () async => ((await api.get('/api/licence')) as Json, (await api.get('/api/seats') as List).cast<Json>()),
      builder: (context, data, reload) {
        final (licence, seats) = data;
        final max = licence['maxConcurrentUsers'] as int?;
        return Panel(
          title: 'Seats in use: ${seats.length}${max == null ? '' : ' of $max'}',
          action: IconButton(tooltip: 'Refresh', onPressed: reload, icon: const Icon(Icons.refresh, size: 20)),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              if (licence['isValid'] != true)
                Text('${licence['problem']}', style: const TextStyle(color: Palette.bad))
              else
                Text(
                  'Licensed to ${licence['organisation']}${licence['expiresAt'] == null ? '' : ' until ${showDate(licence['expiresAt'])}'}${licence['isDemoBuild'] == true ? '. This is a demonstration server.' : ''}',
                  style: const TextStyle(color: Palette.quiet),
                ),
              for (final s in seats)
                ListTile(
                  contentPadding: EdgeInsets.zero,
                  dense: true,
                  title: Text(s['displayName']),
                  subtitle: Text('Last active ${showDate(s['lastActivityAt'], time: true)}'),
                  trailing: TextButton(
                    onPressed: () async {
                      if (!await confirm(
                            context,
                            "Release ${s['displayName']}'s seat?",
                            'They stay signed in and take a seat again on their next action, if one is free.',
                            'Release seat',
                          ) ||
                          !context.mounted) {
                        return;
                      }
                      if (await attempt(context, () => api.delete('/api/seats/${s['userId']}'), done: 'Seat released')) await reload();
                    },
                    child: const Text('Release seat'),
                  ),
                ),
            ],
          ),
        );
      },
    );
  }
}

class _Users extends StatelessWidget {
  const _Users();
  @override
  Widget build(BuildContext context) {
    final session = context.session, api = session.api;
    return Loader(
      load: () async => ((await api.get('/api/users') as List).cast<Json>(), (await api.get('/api/roles') as List).cast<Json>()),
      builder: (context, data, reload) {
        final (users, roles) = data;
        // The server refuses a role that can do more than your own, so do not offer it.
        bool mine(Json r) => _permissions(r).every(session.can);
        Future<void> edit([Json? u]) async {
          final choices = [
            for (final r in roles)
              if (mine(r) || r['id'] == u?['roleId']) (r['id'] as String, r['name'] as String),
          ];
          if (await askAndSave(
            context,
            title: u == null ? 'Add user' : 'Edit ${u['displayName']}',
            action: u == null ? 'Add user' : 'Save changes',
            asks: [
              if (u == null) const Ask.text('userName', 'User name', required: true),
              Ask.text('displayName', 'Display name', initial: u?['displayName'], required: true),
              if (u == null) const Ask.text('password', 'First password (12 characters or more)', required: true, secret: true),
              // With single sign-on, both come from the provider's groups.
              if (u?['singleSignOn'] != true) ...[
                Ask.choice('roleId', 'Role', choices, initial: u?['roleId'], required: true),
                Ask.choice(
                  'departmentScopeId',
                  'Only this department (blank for all)',
                  nodeChoices(session.lookups.departments),
                  initial: u?['departmentScopeId'],
                ),
              ],
              if (u != null) Ask.yes('isActive', 'Can sign in', initial: u['isActive']),
            ],
            save: (v) => u == null
                ? api.post('/api/users', v)
                : api.put('/api/users/${u['id']}', {
                    'roleId': u['roleId'],
                    'departmentScopeId': u['departmentScopeId'],
                    ...v,
                  }, u['version']),
          )) {
            await reload();
          }
        }

        final list = Panel(
          title: 'Users',
          action: TextButton.icon(onPressed: edit, icon: const Icon(Icons.add, size: 18), label: const Text('Add user')),
          child: Column(
            children: [
              for (final u in users)
                ListTile(
                  contentPadding: EdgeInsets.zero,
                  dense: true,
                  title: Text(u['displayName'], style: TextStyle(color: u['isActive'] == true ? null : Palette.done)),
                  subtitle: Text(
                    [
                      u['userName'],
                      u['roleName'],
                      if (u['singleSignOn'] == true) 'single sign-on',
                      if (u['isActive'] != true) 'cannot sign in',
                      if (u['isLocked'] == true) 'locked after failed attempts',
                    ].join(', '),
                  ),
                  onTap: () => edit(u),
                  trailing: u['singleSignOn'] == true
                      ? null
                      : TextButton(
                          onPressed: () async {
                            if (await askAndSave(
                                  context,
                                  title: 'New password for ${u['displayName']}',
                                  action: 'Set password',
                                  asks: const [
                                    Ask.text('newPassword', 'New password (12 characters or more)', required: true, secret: true),
                                  ],
                                  save: (v) => api.post('/api/users/${u['id']}/reset-password', v),
                                ) &&
                                context.mounted) {
                              say(context, 'Password set. They are signed out everywhere.');
                              await reload();
                            }
                          },
                          child: const Text('Reset password'),
                        ),
                ),
            ],
          ),
        );
        return Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [list, const SizedBox(height: 14), _Roles(roles, mine, reload)],
        );
      },
    );
  }
}

List<String> _permissions(Json role) => (role['permissions'] as List? ?? const []).cast();

const _permissionNames = {
  'assets.read': 'See assets',
  'assets.write': 'Add and edit assets',
  'assets.assign': 'Hand out, move and return assets',
  'assets.archive': 'Archive assets',
  'assets.import': 'Import assets',
  'attachments.write': 'Add photos and documents',
  'structure.read': 'See people, places and categories',
  'structure.write': 'Change people, places and categories',
  'fields.write': 'Change custom fields',
  'maintenance.write': 'Record maintenance',
  'stocktake.run': 'Count in stocktakes',
  'stocktake.approve': 'Approve stocktakes',
  'reports.run': 'Run reports',
  'reports.manage': 'Add and change reports',
  'audit.read': 'See the history of changes',
  'users.manage': 'Manage users and roles',
  'system.manage': 'Change server settings',
};

class _Roles extends StatelessWidget {
  const _Roles(this.roles, this.mine, this.reload);
  final List<Json> roles;
  final bool Function(Json role) mine;
  final Future<void> Function() reload;

  @override
  Widget build(BuildContext context) {
    final session = context.session, api = session.api;
    Future<void> edit([Json? role, bool copy = false]) async {
      final had = role == null ? const <String>[] : _permissions(role), old = copy ? null : role;
      if (await askAndSave(
        context,
        title: old == null ? 'Add role' : 'Edit ${old['name']}',
        action: old == null ? 'Add role' : 'Save changes',
        asks: [
          Ask.text('name', 'Name', initial: copy ? '${role!['name']} (copy)' : role?['name'], required: true),
          for (final MapEntry(:key, :value) in _permissionNames.entries)
            if (session.can(key)) Ask.yes(key, value, initial: had.contains(key)),
        ],
        save: (v) {
          final body = {
            'name': v['name'],
            'permissions': [
              for (final p in _permissionNames.keys)
                if (v[p] == true) p,
              // A newer server may have some that this app does not know. Keep them.
              ...had.where((p) => !_permissionNames.containsKey(p)),
            ],
          };
          return old == null ? api.post('/api/roles', body) : api.put('/api/roles/${old['id']}', body, old['version']);
        },
      )) {
        await reload();
      }
    }

    // Roles cover every department, so someone limited to one cannot change them.
    final write = session.user?.departmentScopeId == null;
    return Panel(
      title: 'Roles',
      action: write ? TextButton.icon(onPressed: edit, icon: const Icon(Icons.add, size: 18), label: const Text('Add role')) : null,
      child: Column(
        children: [
          for (final r in roles)
            ListTile(
              contentPadding: EdgeInsets.zero,
              dense: true,
              title: Text(r['name']),
              subtitle: Text(
                _permissions(r).length >= _permissionNames.length
                    ? 'Everything'
                    : _permissions(r).map((p) => _permissionNames[p] ?? p).join(', '),
              ),
              onTap: write && r['isBuiltIn'] != true && mine(r) ? () => edit(r) : null,
              trailing: !write || !mine(r)
                  ? null
                  : r['isBuiltIn'] == true
                  ? TextButton(onPressed: () => edit(r, true), child: const Text('Copy'))
                  : IconButton(
                      tooltip: 'Delete ${r['name']}',
                      icon: const Icon(Icons.delete_outline, size: 18),
                      onPressed: () async {
                        if (!await confirm(context, 'Delete ${r['name']}?', 'This only works if nobody has this role.', 'Delete role') ||
                            !context.mounted) {
                          return;
                        }
                        if (await attempt(context, () => api.delete('/api/roles/${r['id']}', r['version']), done: 'Role deleted')) {
                          await reload();
                        }
                      },
                    ),
            ),
        ],
      ),
    );
  }
}
