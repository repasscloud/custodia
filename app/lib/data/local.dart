import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:http/http.dart' as http;
import 'package:sqlite3/sqlite3.dart';

import 'api.dart';
import 'field_values.dart';
import 'models.dart';
import 'uuid.dart';

const _applicationId = 0x43555354; // "CUST": tells our files from other SQLite files
const _schema = [
  // Version 1. Never edit a released step: add another to the list.
  '''
CREATE TABLE locations(id TEXT PRIMARY KEY, version INTEGER NOT NULL DEFAULT 1, name TEXT NOT NULL, parentId TEXT REFERENCES locations(id), isActive INTEGER NOT NULL DEFAULT 1, kind TEXT NOT NULL DEFAULT 'Other');
CREATE TABLE departments(id TEXT PRIMARY KEY, version INTEGER NOT NULL DEFAULT 1, name TEXT NOT NULL, parentId TEXT REFERENCES departments(id), isActive INTEGER NOT NULL DEFAULT 1);
CREATE TABLE categories(id TEXT PRIMARY KEY, version INTEGER NOT NULL DEFAULT 1, name TEXT NOT NULL, parentId TEXT REFERENCES categories(id), isActive INTEGER NOT NULL DEFAULT 1);
CREATE TABLE suppliers(id TEXT PRIMARY KEY, version INTEGER NOT NULL DEFAULT 1, name TEXT NOT NULL, parentId TEXT CHECK(parentId IS NULL), isActive INTEGER NOT NULL DEFAULT 1);
CREATE TABLE statuses(id TEXT PRIMARY KEY, version INTEGER NOT NULL DEFAULT 1, name TEXT NOT NULL, kind TEXT NOT NULL, sortOrder INTEGER NOT NULL DEFAULT 100, isActive INTEGER NOT NULL DEFAULT 1);
CREATE TABLE customFields(id TEXT PRIMARY KEY, version INTEGER NOT NULL DEFAULT 1, name TEXT NOT NULL, type TEXT NOT NULL, categoryId TEXT REFERENCES categories(id), options TEXT NOT NULL DEFAULT '[]', isRequired INTEGER NOT NULL DEFAULT 0, isUnique INTEGER NOT NULL DEFAULT 0, isSearchable INTEGER NOT NULL DEFAULT 1, isFilterable INTEGER NOT NULL DEFAULT 1, isActive INTEGER NOT NULL DEFAULT 1, sortOrder INTEGER NOT NULL DEFAULT 100);
CREATE TABLE people(id TEXT PRIMARY KEY, version INTEGER NOT NULL DEFAULT 1, name TEXT NOT NULL, email TEXT, externalId TEXT, departmentId TEXT REFERENCES departments(id), isActive INTEGER NOT NULL DEFAULT 1);
CREATE UNIQUE INDEX locationNames ON locations(up(name), ifnull(parentId, ''));
CREATE UNIQUE INDEX departmentNames ON departments(up(name), ifnull(parentId, ''));
CREATE UNIQUE INDEX categoryNames ON categories(up(name), ifnull(parentId, ''));
CREATE UNIQUE INDEX supplierNames ON suppliers(up(name));
CREATE UNIQUE INDEX statusNames ON statuses(up(name));
CREATE TABLE assets(id TEXT PRIMARY KEY, version INTEGER NOT NULL DEFAULT 1, tag TEXT NOT NULL, tagKey TEXT NOT NULL UNIQUE, name TEXT NOT NULL, categoryId TEXT NOT NULL REFERENCES categories(id), statusId TEXT NOT NULL REFERENCES statuses(id), condition TEXT NOT NULL, manufacturer TEXT, model TEXT, serialNumber TEXT, description TEXT, notes TEXT, locationId TEXT REFERENCES locations(id), departmentId TEXT REFERENCES departments(id), custodianId TEXT REFERENCES people(id), parentId TEXT REFERENCES assets(id), purchaseDate TEXT, purchasePrice NUMERIC, currency TEXT, supplierId TEXT REFERENCES suppliers(id), warrantyExpiry TEXT, archivedAt TEXT, createdAt TEXT NOT NULL, updatedAt TEXT NOT NULL);
CREATE TABLE fieldValues(assetId TEXT NOT NULL REFERENCES assets(id), fieldId TEXT NOT NULL REFERENCES customFields(id), value TEXT NOT NULL, uniqueKey TEXT, PRIMARY KEY(assetId, fieldId), UNIQUE(fieldId, uniqueKey));
CREATE TABLE attachments(id TEXT PRIMARY KEY, version INTEGER NOT NULL DEFAULT 1, assetId TEXT NOT NULL REFERENCES assets(id), uploadId TEXT NOT NULL, kind TEXT NOT NULL, caption TEXT, fileName TEXT NOT NULL, contentType TEXT NOT NULL, createdAt TEXT NOT NULL, content BLOB NOT NULL, UNIQUE(assetId, uploadId));
CREATE TABLE history(id INTEGER PRIMARY KEY, recordId TEXT NOT NULL, at TEXT NOT NULL, action TEXT NOT NULL, changes TEXT);
CREATE INDEX historyRecord ON history(recordId, id);
''',
  // Version 2. Small pictures are kept apart, so a list never reads full-size photos.
  '''
ALTER TABLE assets ADD COLUMN mainPhotoId TEXT;
CREATE TABLE thumbnails(id TEXT PRIMARY KEY REFERENCES attachments(id) ON DELETE CASCADE, content BLOB NOT NULL);
''',
];

const _statuses = [
  ('Ordered', 'Incoming'), ('Received', 'Incoming'), ('Available', 'Available'), ('Reserved', 'Reserved'), ('Assigned', 'Assigned'), //
  ('On loan', 'OnLoan'), ('In transit', 'InTransit'), ('Under maintenance', 'OutOfService'), ('Under repair', 'OutOfService'), //
  ('Damaged', 'OutOfService'),
  ('Missing', 'Lost'),
  ('Stolen', 'Lost'),
  ('Retired', 'Retired'),
  ('Disposed', 'Retired'),
  ('Sold', 'Retired'),
];

const _summary = '''
SELECT a.*, c.name category, s.name status, s.kind statusKind, l.name location, d.name department, p.name custodian, v.name supplier,
  ifnull((SELECT m.id FROM attachments m WHERE m.id = a.mainPhotoId),
    (SELECT f.id FROM attachments f WHERE f.assetId = a.id AND f.contentType LIKE 'image/%' ORDER BY f.createdAt, f.id LIMIT 1)) photoId
FROM assets a JOIN categories c ON c.id = a.categoryId JOIN statuses s ON s.id = a.statusId LEFT JOIN locations l ON l.id = a.locationId
LEFT JOIN departments d ON d.id = a.departmentId LEFT JOIN people p ON p.id = a.custodianId LEFT JOIN suppliers v ON v.id = a.supplierId''';

/// A single-user register in one SQLite file, photos included. It answers the same requests as the customer's server, so
/// every screen works on either and moving to a server later keeps the same IDs and meanings.
class LocalServer extends http.BaseClient {
  LocalServer._(this.path, this._db);

  final String path;
  Database _db;

  static const permissions = [
    'assets.read',
    'assets.write',
    'assets.archive',
    'assets.assign',
    'attachments.write',
    'structure.read',
    'structure.write',
    'fields.write',
  ];

  factory LocalServer.open(String path) => LocalServer._(path, _open(path));

  static Database _open(String path, {bool readOnly = false}) {
    final db = sqlite3.open(path, mode: readOnly ? OpenMode.readOnly : OpenMode.readWriteCreate);
    try {
      db.createFunction(
        functionName: 'up',
        argumentCount: const AllowedArgumentCount(1),
        deterministic: true,
        directOnly: false,
        function: (args) => (args[0] as String?)?.trim().toUpperCase(),
      );
      final version = db.userVersion;
      if (version > _schema.length) {
        throw const ApiError(0, 'version', 'This register was saved by a newer version of Custodia. Update the app to open it.');
      }
      final hasTables = db.select('SELECT 1 FROM sqlite_master LIMIT 1').isNotEmpty;
      if (hasTables && db.select('PRAGMA application_id').first.values.first != _applicationId) {
        throw const ApiError(0, 'file', 'That file is not a Custodia register.');
      }
      if (readOnly) return db;
      db.execute('PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA busy_timeout = 3000');
      for (var step = version; step < _schema.length; step++) {
        db.execute('BEGIN IMMEDIATE');
        db.execute(_schema[step]);
        if (step == 0) _seed(db);
        db.execute('PRAGMA application_id = $_applicationId; PRAGMA user_version = ${step + 1}; COMMIT');
      }
      return db;
    } on SqliteException {
      db.close();
      throw const ApiError(0, 'file', 'That file is damaged or is not a Custodia register.');
    } on ApiError {
      db.close();
      rethrow;
    }
  }

  static void _seed(Database db) {
    // An asset needs a category, so a new register starts with a few. They can be renamed or deleted.
    for (final name in const ['Computers', 'Phones and tablets', 'Furniture', 'Tools and equipment', 'Vehicles', 'Other']) {
      db.execute('INSERT INTO categories(id, name) VALUES(?, ?)', [newId(), name]);
    }
    for (final (i, (name, kind)) in _statuses.indexed) {
      db.execute('INSERT INTO statuses(id, name, kind, sortOrder) VALUES(?, ?, ?, ?)', [newId(), name, kind, (i + 1) * 10]);
    }
  }

  /// One complete, checked copy of the register, safe to take while the app is in use.
  Uint8List backup() {
    final copy = File('$path.backup');
    if (copy.existsSync()) copy.deleteSync();
    try {
      _db.execute('VACUUM INTO ?', [copy.path]);
      _check(copy.path);
      return copy.readAsBytesSync();
    } finally {
      if (copy.existsSync()) copy.deleteSync();
    }
  }

  static void _check(String path) {
    final db = _open(path, readOnly: true);
    try {
      if (db.userVersion == 0) throw const ApiError(0, 'file', 'That file is not a Custodia register.');
      if (db.select('PRAGMA integrity_check').first.values.first != 'ok') {
        throw const ApiError(0, 'file', 'That backup is damaged, so it was not restored.');
      }
    } finally {
      db.close();
    }
  }

  /// Replaces the register with a backup, once the backup proves sound. Returns where the previous register was kept.
  String restore(Uint8List bytes) {
    final incoming = File('$path.restore')..writeAsBytesSync(bytes, flush: true);
    try {
      _check(incoming.path);
      final kept = '$path.before-${DateTime.now().toUtc().toIso8601String().substring(0, 19).replaceAll(':', '')}';
      File(kept).writeAsBytesSync(backup(), flush: true);
      _db.close();
      for (final extra in ['-wal', '-shm']) {
        final file = File('$path$extra');
        if (file.existsSync()) file.deleteSync();
      }
      try {
        incoming.renameSync(path);
      } finally {
        _db = _open(path); // whichever file is there now, so the app is never left without a register
      }
      return kept;
    } on SqliteException {
      throw const ApiError(0, 'file', 'That file is damaged or is not a Custodia register.');
    } finally {
      if (incoming.existsSync()) incoming.deleteSync();
    }
  }

  /// A backup opened beside whatever is in use, to read from. [close] deletes it.
  static LocalServer openBackup(String path, Uint8List bytes) {
    final file = File(path)..writeAsBytesSync(bytes, flush: true);
    try {
      _check(path);
      return LocalServer.open(path).._isCopy = true;
    } on Object catch (e) {
      if (file.existsSync()) file.deleteSync();
      if (e is SqliteException) throw const ApiError(0, 'file', 'That file is damaged or is not a Custodia register.');
      rethrow;
    }
  }

  /// Everything but the files, in the form `POST /api/imports/register` takes. IDs stay the same.
  Json toMove() {
    List<Json> all(String table) => [for (final r in _db.select('SELECT * FROM $table')) _out(r)];
    final values = <String, Map<String, String>>{};
    for (final v in _db.select('SELECT assetId, fieldId, value FROM fieldValues')) {
      (values[v['assetId']] ??= {})[v['fieldId']] = v['value'];
    }
    return {
      for (final table in ['locations', 'departments', 'categories', 'suppliers', 'statuses', 'people']) table: all(table),
      'fields': all('customFields'),
      'assets': [
        for (final a in all('assets'))
          {
            'id': a['id'],
            'isArchived': a['archivedAt'] != null,
            'asset': {...a, 'fields': values[a['id']] ?? const <String, String>{}},
          },
      ],
    };
  }

  /// Photos and documents without their contents, the photo that each asset shows first. It is marked when the asset has other photos to confuse it with.
  List<Json> files() {
    final found = [
      for (final f in _db.select(
        "SELECT f.id, f.assetId, a.tag, f.uploadId, f.kind, f.caption, f.fileName, f.contentType LIKE 'image/%' AS isPhoto FROM attachments f "
        'JOIN assets a ON a.id = f.assetId ORDER BY a.tagKey, isPhoto DESC, f.id IS NOT a.mainPhotoId, f.createdAt, f.id',
      ))
        _out(f),
    ];
    return [
      for (final (i, f) in found.indexed)
        {
          ...f,
          'isMain':
              f['isPhoto'] &&
              (i == 0 || found[i - 1]['assetId'] != f['assetId']) &&
              i + 1 < found.length &&
              found[i + 1]['assetId'] == f['assetId'] &&
              found[i + 1]['isPhoto'],
        },
    ];
  }

  /// The whole register as a spreadsheet file. Text that a spreadsheet would run as a formula is made harmless.
  Uint8List exportCsv() {
    const columns = {
      'Asset tag': 'tag',
      'Name': 'name',
      'Category': 'category',
      'Status': 'status',
      'Condition': 'condition',
      'Location': 'location',
      'Department': 'department', //
      'Custodian': 'custodian',
      'Manufacturer': 'manufacturer',
      'Model': 'model',
      'Serial number': 'serialNumber',
      'Purchase date': 'purchaseDate', //
      'Purchase price': 'purchasePrice',
      'Currency': 'currency',
      'Supplier': 'supplier',
      'Warranty expiry': 'warrantyExpiry',
      'Description': 'description',
      'Notes': 'notes',
    };
    final paths = {
      for (final table in ['locations', 'departments', 'categories']) table: _paths(table),
    };
    final fields = _db.select('SELECT id, name FROM customFields ORDER BY sortOrder, up(name)');
    final values = <String, Map<String, String>>{};
    for (final v in _db.select('SELECT assetId, fieldId, value FROM fieldValues')) {
      (values[v['assetId']] ??= {})[v['fieldId']] = v['value'];
    }
    String cell(Object? value) {
      var text = '${value ?? ''}';
      if (value is String && RegExp(r'^[=+\-@\t\r]').hasMatch(text)) text = "'$text";
      return '"${text.replaceAll('"', '""')}"';
    }

    final out = StringBuffer('\uFEFF')
      ..write([...columns.keys, for (final f in fields) f['name']].map(cell).join(','))
      ..write('\r\n');
    for (final a in _db.select('$_summary WHERE a.archivedAt IS NULL ORDER BY a.tagKey')) {
      final row = [
        for (final key in columns.values)
          switch (key) {
            'location' => paths['locations']![a['locationId']],
            'department' => paths['departments']![a['departmentId']],
            'category' => paths['categories']![a['categoryId']],
            _ => a[key],
          },
        for (final f in fields) values[a['id']]?[f['id']],
      ];
      out
        ..write(row.map(cell).join(','))
        ..write('\r\n');
    }
    return utf8.encode('$out');
  }

  Map<String, String> _paths(String table) {
    final byId = {for (final r in _db.select('SELECT id, name, parentId FROM $table')) r['id'] as String: r};
    String path(String id) {
      final names = <String>[];
      for (Row? r = byId[id]; r != null; r = byId[r['parentId']]) {
        names.insert(0, r['name']);
      }
      return names.join(' > ');
    }

    return {for (final id in byId.keys) id: path(id)};
  }

  bool _isCopy = false;

  @override
  void close() {
    _db.close();
    if (!_isCopy) return;
    for (final end in ['', '-wal', '-shm']) {
      final file = File('$path$end');
      if (file.existsSync()) file.deleteSync();
    }
  }

  @override
  Future<http.StreamedResponse> send(http.BaseRequest request) async {
    final Object? body;
    if (request is http.MultipartRequest) {
      final file = request.files.single;
      body = {...request.fields, 'fileName': file.filename, 'bytes': await file.finalize().toBytes()};
      request.finalize();
    } else {
      final text = utf8.decode(await request.finalize().toBytes());
      body = text.isEmpty ? null : jsonDecode(text);
    }
    final match = request.headers['If-Match']?.replaceAll('"', '');
    try {
      final change = request.method != 'GET';
      if (change) _db.execute('BEGIN IMMEDIATE');
      final Object? reply;
      try {
        reply = _route(
          request.method,
          request.url.pathSegments.skip(1).toList(),
          request.url.queryParameters,
          body as Json? ?? const {},
          match == null ? null : int.tryParse(match),
        );
        if (change) _db.execute('COMMIT');
      } catch (_) {
        if (change && !_db.autocommit) _db.execute('ROLLBACK');
        rethrow;
      }
      return _reply(200, reply is Uint8List ? reply : utf8.encode(jsonEncode(reply)));
    } on ApiError catch (e) {
      return _reply(e.status, utf8.encode(jsonEncode({'title': e.message, 'code': e.code, 'field': e.field})));
    } on SqliteException catch (e) {
      final (status, code, title) = switch (e.extendedResultCode) {
        2067 || 1555 => (409, 'duplicate', 'Another record already uses this value.'),
        787 || 1811 => (409, 'in_use', 'A linked record does not exist, or this record is still in use.'),
        _ when e.resultCode == 13 => (507, 'full', 'The disk is full, so nothing was saved.'),
        _ => (500, 'error', 'The register could not be read or saved (SQLite ${e.extendedResultCode}).'),
      };
      return _reply(status, utf8.encode(jsonEncode({'title': title, 'code': code})));
    }
  }

  static http.StreamedResponse _reply(int status, List<int> bytes) =>
      http.StreamedResponse(Stream.value(bytes), status, contentLength: bytes.length);

  static const _notFound = ApiError(404, 'not_found', 'This record was not found.');

  Object? _route(String method, List<String> path, Map<String, String> query, Json body, int? version) => switch ((method, path)) {
    ('GET', ['auth', 'me']) => {'displayName': 'This computer', 'role': 'Standalone', 'permissions': permissions},
    ('GET', ['dashboard']) => _dashboard(),
    ('GET', ['reminders']) => _reminders(int.parse(query['days'] ?? '30')),
    ('GET', ['assets']) => _search(query),
    ('POST', ['assets']) => _create(body),
    ('POST', ['assets', 'scan']) => _scan(_text(body['code'], 'Code', 500, required: true)!),
    ('POST', ['assets', 'bulk']) => _bulk(body),
    ('GET', ['assets', final id]) => _detail(id),
    ('PUT', ['assets', final id]) => _update(id, version, body),
    ('GET', ['assets', final id, 'history']) => [
      for (final h in _db.select('SELECT * FROM history WHERE recordId = ? ORDER BY id DESC LIMIT 500', [id]))
        {...h, 'actor': 'This computer', 'source': null},
    ],
    ('GET', ['assets', final id, 'attachments']) => [
      for (final a in _db.select(
        'SELECT id, version, kind, caption, fileName, contentType, createdAt FROM attachments WHERE assetId = ? ORDER BY createdAt',
        [id],
      ))
        _attachment(a),
    ],
    ('POST', ['assets', final id, 'attachments']) => _attach(id, body),
    ('POST', ['assets', final id, final action]) => _act(id, version, action, body),
    ('POST', ['attachments', final id, 'main']) => _makeMain(id, version),
    ('GET', ['attachments', final id, 'content' || 'thumbnail']) => _one('SELECT content FROM attachments WHERE id = ?', [id])['content'],
    ('DELETE', ['attachments', final id]) => _detach(id, version),
    ('GET', ['people']) => _people(query),
    ('GET', [final list]) => _list(list),
    ('POST', [final list]) => _save(list, null, null, body),
    ('PUT', [final list, final id]) => _save(list, id, version, body),
    ('DELETE', [final list, final id]) => _remove(list, id, version),
    _ => throw const ApiError(404, 'not_available', 'This needs a Custodia server. It is not part of the standalone register.'),
  };

  // Shared helpers

  Row _one(String sql, List<Object?> args) => _db.select(sql, args).firstOrNull ?? (throw _notFound);

  static String? _text(Object? value, String field, int max, {bool required = false}) {
    final text = (value as String?)?.trim() ?? '';
    if (text.isEmpty) return required ? throw invalid('$field is required.', field) : null;
    return text.length > max ? throw invalid('$field must be $max characters or fewer.', field) : text;
  }

  static String? _date(Object? value, String field) =>
      value == null || isDate('$value') ? value as String? : throw invalid('$field must be a date such as 2026-12-31.', field);

  static String _pick(Object? value, String field, List<String> allowed) =>
      allowed.contains(value) ? value! as String : throw invalid('$field must be one of: ${allowed.join(', ')}.', field);

  static String get _now => DateTime.now().toUtc().toIso8601String();

  void _match(Row row, int? version) {
    if (version == null) throw const ApiError(428, 'precondition_required', 'Send the version you are changing.');
    if (row['version'] != version) throw const ApiError(409, 'conflict', 'Someone else changed this record. Reload it and try again.');
  }

  void _write(String table, String? id, Map<String, Object?> values) {
    if (id == null) {
      _db.execute('INSERT INTO $table(${values.keys.join(', ')}) VALUES(${List.filled(values.length, '?').join(', ')})', [
        ...values.values,
      ]);
    } else {
      _db.execute('UPDATE $table SET ${values.keys.map((k) => '$k = ?').join(', ')}, version = version + 1 WHERE id = ?', [
        ...values.values,
        id,
      ]);
    }
  }

  void _record(String id, String action, [Json? changes]) => _db.execute(
    'INSERT INTO history(recordId, at, action, changes) VALUES(?, ?, ?, ?)',
    [id, _now, action, changes == null ? null : jsonEncode(changes)],
  );

  Set<String> _within(String table, String id) => {
    for (final r in _db.select(
      'WITH RECURSIVE t(id) AS (SELECT ? UNION SELECT n.id FROM $table n JOIN t ON n.parentId = t.id) SELECT id FROM t',
      [id],
    ))
      r['id'] as String,
  };

  // Lists

  static const _tables = {
    'locations': 'locations',
    'departments': 'departments',
    'categories': 'categories',
    'suppliers': 'suppliers',
    'statuses': 'statuses',
    'custom-fields': 'customFields',
    'people': 'people', //
  };

  String _table(String list) =>
      _tables[list] ??
      (throw const ApiError(404, 'not_available', 'This needs a Custodia server. It is not part of the standalone register.'));

  static Json _out(Row row) => {
    for (final MapEntry(:key, :value) in row.entries)
      key: key.startsWith('is')
          ? value == 1
          : key == 'options'
          ? jsonDecode(value)
          : value,
  };

  List<Json> _list(String list) {
    final table = _table(list), sorted = list == 'statuses' || list == 'custom-fields';
    return [for (final r in _db.select('SELECT * FROM $table ORDER BY ${sorted ? 'sortOrder, ' : ''}up(name)')) _out(r)];
  }

  Json _people(Map<String, String> q) {
    final size = int.parse(q['pageSize'] ?? '50').clamp(1, 200),
        page = int.parse(q['page'] ?? '1'),
        search = (q['search'] ?? '').trim().toUpperCase();
    const where =
        "WHERE (? OR isActive = 1) AND instr(up(name || char(31) || ifnull(email, '') || char(31) || ifnull(externalId, '')), ?) > 0";
    final args = [q['includeInactive'] == 'true' ? 1 : 0, search];
    return {
      'items': [
        for (final r in _db.select('SELECT * FROM people $where ORDER BY up(name), id LIMIT ? OFFSET ?', [
          ...args,
          size,
          (page - 1) * size,
        ]))
          _out(r),
      ],
      'total': _one('SELECT count(*) n FROM people $where', args)['n'],
    };
  }

  Json _save(String list, String? id, int? version, Json b) {
    final table = _table(list);
    final old = id == null ? null : _one('SELECT * FROM $table WHERE id = ?', [id]);
    if (old != null) _match(old, version);
    final values = <String, Object?>{'name': _text(b['name'], 'Name', 200, required: true), 'isActive': b['isActive'] == false ? 0 : 1};
    switch (list) {
      case 'people':
        values.addAll({
          'email': _text(b['email'], 'Email', 320),
          'externalId': _text(b['externalId'], 'External ID', 100),
          'departmentId': b['departmentId'],
        });
      case 'statuses':
        const kinds = ['Incoming', 'Available', 'Reserved', 'Assigned', 'OnLoan', 'InTransit', 'OutOfService', 'Lost', 'Retired'];
        values.addAll({'kind': _pick(b['kind'], 'Kind', kinds), 'sortOrder': (b['sortOrder'] as num? ?? 100).toInt()});
      case 'custom-fields':
        const types = [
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
        final type = _pick(b['type'], 'Type', types),
            options = [for (final o in b['options'] as List? ?? const []) _text(o, 'Option', 200, required: true)!];
        if (old != null && old['type'] != type) throw invalid('The type of a field cannot be changed.', 'Type');
        if (old != null && old['categoryId'] != b['categoryId']) throw invalid('The category of a field cannot be changed.', 'CategoryId');
        final select = type == 'Select' || type == 'MultiSelect';
        if (select && options.isEmpty) throw invalid('Add at least one option.', 'Options');
        if (select && options.any((o) => o.contains(';'))) throw invalid('Options cannot contain a semicolon.', 'Options');
        final unique = b['isUnique'] == true;
        if (old != null &&
            unique &&
            old['isUnique'] == 0 &&
            _db.select('SELECT 1 FROM fieldValues WHERE fieldId = ? LIMIT 1', [id]).isNotEmpty) {
          throw invalid('A field that already has values cannot be made unique.', 'IsUnique');
        }
        if (old != null && !unique) _db.execute('UPDATE fieldValues SET uniqueKey = NULL WHERE fieldId = ?', [id]);
        values.addAll({
          'type': type, 'categoryId': b['categoryId'], 'options': jsonEncode(select ? options.toSet().toList() : const <String>[]), //
          'isRequired': b['isRequired'] == true ? 1 : 0, 'isUnique': unique ? 1 : 0, 'isSearchable': b['isSearchable'] == false ? 0 : 1, //
          'isFilterable': b['isFilterable'] == false ? 0 : 1, 'sortOrder': (b['sortOrder'] as num? ?? 100).toInt(),
        });
      default:
        final parent = b['parentId'];
        if (id != null && parent != null && _within(table, id).contains(parent)) {
          throw invalid('A record cannot be placed inside itself.', 'ParentId');
        }
        values['parentId'] = parent;
        if (list == 'locations') {
          values['kind'] = _pick(b['kind'] ?? 'Other', 'Kind', const ['Site', 'Building', 'Floor', 'Room', 'Storage', 'Transit', 'Other']);
        }
    }
    final saved = id ?? newId();
    _write(table, id, {if (id == null) 'id': saved, ...values});
    _record(saved, id == null ? 'created' : 'updated');
    return _out(_one('SELECT * FROM $table WHERE id = ?', [saved]));
  }

  Object? _remove(String list, String id, int? version) {
    final table = _table(list);
    _match(_one('SELECT * FROM $table WHERE id = ?', [id]), version);
    _db.execute('DELETE FROM $table WHERE id = ?', [id]);
    _record(id, 'deleted');
    return null;
  }

  // Assets

  static Json _row(Row a) => {
    for (final key in const [
      'id',
      'version',
      'tag',
      'name',
      'categoryId',
      'category',
      'statusId',
      'status',
      'statusKind',
      'condition',
      'manufacturer',
      'model',
      'serialNumber',
      'locationId',
      'location', //
      'departmentId', 'department', 'custodianId', 'custodian', 'warrantyExpiry', 'updatedAt', 'photoId',
    ])
      key: a[key],
    'isArchived': a['archivedAt'] != null,
  };

  Json _search(Map<String, String> q) {
    final where = [q['archived'] == 'true' ? 'a.archivedAt IS NOT NULL' : 'a.archivedAt IS NULL'], args = <Object?>[];
    for (final key in const ['statusId', 'custodianId', 'condition']) {
      if (q[key] case final value?) {
        where.add('a.$key = ?');
        args.add(value);
      }
    }
    // Choosing a building includes its rooms, and a category includes its subcategories.
    for (final (key, table) in const [('categoryId', 'categories'), ('locationId', 'locations'), ('departmentId', 'departments')]) {
      if (q[key] case final value?) {
        final ids = _within(table, value);
        where.add('a.$key IN (${List.filled(ids.length, '?').join(', ')})');
        args.addAll(ids);
      }
    }
    // Every word must match somewhere, so "dell adelaide" narrows the list.
    for (final word in (q['search'] ?? '').split(' ').where((w) => w.isNotEmpty).take(8)) {
      where.add('''(instr(up(a.tag || char(31) || a.name || char(31) || ifnull(a.serialNumber, '') || char(31) || ifnull(a.manufacturer, '') || char(31) || ifnull(a.model, '')
        || char(31) || ifnull(l.name, '') || char(31) || ifnull(p.name, '')), ?) > 0 OR EXISTS (SELECT 1 FROM fieldValues f JOIN customFields c ON c.id = f.fieldId
        WHERE f.assetId = a.id AND c.isSearchable = 1 AND c.isActive = 1 AND instr(up(f.value), ?) > 0))''');
      args.addAll([word.toUpperCase(), word.toUpperCase()]);
    }
    final sort = const {
      'tag': 'a.tagKey',
      'name': 'up(a.name)',
      'updated': 'a.updatedAt',
      'warranty': 'a.warrantyExpiry',
      'status': 's.sortOrder',
      'category': 'up(c.name)',
      'location': 'up(l.name)',
      'custodian': 'up(p.name)', //
    }[q['sort'] ?? 'tag'];
    if (sort == null) throw invalid('Unknown sort order.', 'sort');
    final size = int.parse(q['pageSize'] ?? '50').clamp(1, 200),
        page = int.parse(q['page'] ?? '1'),
        filter = 'WHERE ${where.join(' AND ')}';
    return {
      'items': [
        for (final a in _db.select(
          '$_summary $filter ORDER BY $sort ${q['descending'] == 'true' ? 'DESC' : 'ASC'}, a.id LIMIT ? OFFSET ?',
          [...args, size, (page - 1) * size],
        ))
          _row(a),
      ],
      'total': _one('SELECT count(*) n FROM (SELECT a.id FROM ${_summary.split('FROM').last} $filter)', args)['n'],
    };
  }

  Json _detail(String id) {
    final a = _one('$_summary WHERE a.id = ?', [id]);
    return {
      'summary': _row(a),
      for (final key in const [
        'description',
        'notes',
        'parentId',
        'purchaseDate',
        'purchasePrice',
        'currency',
        'supplierId',
        'supplier',
        'createdAt',
      ])
        key: a[key],
      'fields': [
        for (final f in _db.select(
          'SELECT f.fieldId, c.name, c.type, f.value FROM fieldValues f JOIN customFields c ON c.id = f.fieldId WHERE f.assetId = ? ORDER BY c.sortOrder, up(c.name)',
          [id],
        ))
          {...f},
      ],
      'children': [
        for (final c in _db.select('$_summary WHERE a.parentId = ? ORDER BY a.tagKey', [id])) _row(c),
      ],
    };
  }

  Json _saved(String id) => {
    'id': id,
    'version': _one('SELECT version FROM assets WHERE id = ?', [id])['version'],
  };

  Map<String, Object?> _values(Json b, String? id) {
    final price = b['purchasePrice'] as num?, currency = _text(b['currency'], 'Currency', 3);
    if (price != null && price < 0) throw invalid('Purchase price cannot be negative.', 'PurchasePrice');
    final parent = b['parentId'] as String?;
    if (id != null && parent != null && _within('assets', id).contains(parent)) {
      throw invalid('An asset cannot be placed inside itself.', 'ParentId');
    }
    if (b['categoryId'] == null) throw invalid('Choose a category.', 'CategoryId');
    if (b['statusId'] == null) throw invalid('Choose a status.', 'StatusId');
    final tag = _text(b['tag'], 'Asset tag', 64, required: true)!;
    if (_db.select('SELECT 1 FROM assets WHERE tagKey = ? AND id <> ?', [tag.toUpperCase(), id ?? '']).isNotEmpty) {
      throw ApiError(409, 'duplicate', 'Asset tag $tag is already used.', 'Tag');
    }
    return {
      'tag': tag,
      'tagKey': tag.toUpperCase(),
      'name': _text(b['name'], 'Name', 200, required: true),
      'categoryId': b['categoryId'],
      'statusId': b['statusId'], //
      'condition': _pick(b['condition'] ?? 'Good', 'Condition', const ['New', 'Good', 'Fair', 'Poor', 'Broken']),
      'manufacturer': _text(b['manufacturer'], 'Manufacturer', 200), //
      'model': _text(b['model'], 'Model', 200),
      'serialNumber': _text(b['serialNumber'], 'Serial number', 200),
      'description': _text(b['description'], 'Description', 2000), //
      'notes': _text(b['notes'], 'Notes', 4000),
      'locationId': b['locationId'],
      'departmentId': b['departmentId'],
      'custodianId': b['custodianId'],
      'parentId': parent, //
      'purchaseDate': _date(b['purchaseDate'], 'Purchase date'),
      'purchasePrice': price,
      'supplierId': b['supplierId'],
      'warrantyExpiry': _date(b['warrantyExpiry'], 'Warranty expiry'), //
      'currency': price == null && currency == null ? null : parseCurrency(currency, 'Currency'),
    };
  }

  Json _create(Json body) {
    final id = newId(), now = _now;
    _write('assets', null, {'id': id, ..._values(body, null), 'createdAt': now, 'updatedAt': now});
    _saveFields(id, body['fields'] as Json? ?? const {}, null);
    _record(id, 'created');
    return _saved(id);
  }

  Json _update(String id, int? version, Json body) {
    final old = _one('SELECT * FROM assets WHERE id = ?', [id]);
    _match(old, version);
    final changes = <String, dynamic>{};
    if (body['fields'] case final Json fields) _saveFields(id, fields, changes, category: body['categoryId']);
    _change(old, _values(body, id), changes);
    return _saved(id);
  }

  /// Saves only when something differs, and records what it was and what it became.
  void _change(Row old, Map<String, Object?> values, [Json? also]) {
    final changes = {
      ...?also,
      for (final MapEntry(:key, :value) in values.entries)
        if (key != 'tagKey' && old[key] != value) key[0].toUpperCase() + key.substring(1): [old[key], value],
    };
    if (changes.isEmpty) return;
    _write('assets', old['id'], {...values, 'updatedAt': _now});
    _record(old['id'], 'updated', changes);
  }

  void _saveFields(String assetId, Json input, Json? changes, {String? category}) {
    final categoryId = category ?? _one('SELECT categoryId FROM assets WHERE id = ?', [assetId])['categoryId'];
    final above = {
      for (final r in _db.select(
        'WITH RECURSIVE t(id, parentId) AS (SELECT id, parentId FROM categories WHERE id = ? UNION SELECT c.id, c.parentId FROM categories c JOIN t ON c.id = t.parentId) SELECT id FROM t',
        [categoryId],
      ))
        r['id'],
    };
    final fields = {
      for (final f in _list('custom-fields').map(CustomField.new))
        if (f.isActive && (f.categoryId == null || above.contains(f.categoryId))) f.id: f,
    };
    final current = {
      for (final r in _db.select('SELECT fieldId, value FROM fieldValues WHERE assetId = ?', [assetId]))
        r['fieldId'] as String: r['value'] as String,
    };
    for (final MapEntry(key: id, value: raw) in input.entries) {
      final field = fields[id] ?? (throw invalid('A custom field does not apply to this category.', 'Fields.$id'));
      final text = (raw as String?)?.trim() ?? '';
      final value = text.isEmpty ? null : parseFieldValue(field, text);
      if (value == current[id]) continue;
      if (value == null) {
        _db.execute('DELETE FROM fieldValues WHERE assetId = ? AND fieldId = ?', [assetId, id]);
      } else {
        if (field.isUnique &&
            _db.select('SELECT 1 FROM fieldValues WHERE fieldId = ? AND uniqueKey = ? AND assetId <> ?', [
              id,
              value.toUpperCase(),
              assetId,
            ]).isNotEmpty) {
          throw ApiError(409, 'duplicate', 'Another asset already has this ${field.name}.', 'Fields.$id');
        }
        _db.execute(
          'INSERT INTO fieldValues(assetId, fieldId, value, uniqueKey) VALUES(?, ?, ?, ?) ON CONFLICT(assetId, fieldId) DO UPDATE SET value = excluded.value, uniqueKey = excluded.uniqueKey',
          [assetId, id, value, field.isUnique ? value.toUpperCase() : null],
        );
      }
      changes?['field:$id'] = [current[id], value];
      value == null ? current.remove(id) : current[id] = value;
    }
    final missing = fields.values.where((f) => f.isRequired && !current.containsKey(f.id)).firstOrNull;
    if (missing != null) throw invalid('${missing.name} is required.', 'Fields.${missing.id}');
  }

  String _statusOf(String kind) =>
      _db.select('SELECT id FROM statuses WHERE kind = ? AND isActive = 1 ORDER BY sortOrder LIMIT 1', [kind]).firstOrNull?['id'] ??
      (throw invalid('Add a status that means "$kind" under Setup first.'));

  Json _act(String id, int? version, String action, Json b) {
    final old = _one('SELECT a.*, s.kind statusKind FROM assets a JOIN statuses s ON s.id = a.statusId WHERE a.id = ?', [id]);
    _match(old, version);
    final reason = _text(b['reason'], 'Reason', 500),
        note = reason == null
            ? null
            : <String, dynamic>{
                'Reason': [null, reason],
              };
    switch (action) {
      case 'status':
        if (_db.select('SELECT 1 FROM statuses WHERE id = ? AND isActive = 1', [b['statusId']]).isEmpty) {
          throw invalid('The status does not exist.', 'StatusId');
        }
        _change(old, {'statusId': b['statusId']}, note);
      case 'assign':
        if (_db.select('SELECT 1 FROM people WHERE id = ? AND isActive = 1', [b['custodianId']]).isEmpty) {
          throw invalid('Choose an active person.', 'CustodianId');
        }
        if (old['archivedAt'] != null || const {'Retired', 'Lost', 'OutOfService'}.contains(old['statusKind'])) {
          throw invalid('This asset cannot be assigned while it is archived, retired, lost or out of service.');
        }
        _change(old, {'custodianId': b['custodianId'], 'statusId': _statusOf('Assigned')}, note);
      case 'return':
        if (old['custodianId'] == null) throw invalid('This asset is not assigned to anyone.');
        _change(old, {'custodianId': null, 'locationId': b['locationId'] ?? old['locationId'], 'statusId': _statusOf('Available')}, note);
      case 'archive':
        _change(old, {'archivedAt': old['archivedAt'] ?? _now});
      case 'restore':
        _change(old, {'archivedAt': null});
      default:
        throw _notFound;
    }
    return _saved(id);
  }

  List<Json> _bulk(Json b) {
    final assets = (b['assets'] as List).cast<Json>();
    if (assets.isEmpty || assets.length > 1000) throw invalid('Choose between 1 and 1000 assets.', 'Assets');
    for (final asset in assets) {
      final old = _one('SELECT * FROM assets WHERE id = ?', [asset['id']]);
      _match(old, asset['version']);
      _change(old, {
        for (final key in const ['statusId', 'categoryId', 'locationId', 'departmentId', 'custodianId'])
          if (b[key] != null) key: b[key],
        if (b['archived'] == true) 'archivedAt': old['archivedAt'] ?? _now,
        if (b['archived'] == false) 'archivedAt': null,
      });
    }
    return [for (final a in assets) _saved(a['id'])];
  }

  Json _scan(String code) {
    final link = RegExp(r'^(?:custodia:|https?://.*/a/)([0-9a-f]{32})/?$', caseSensitive: false).firstMatch(code)?[1]?.toLowerCase();
    if (link != null) {
      final found = _db.select("$_summary WHERE replace(a.id, '-', '') = ?", [link]);
      return {
        'matchedBy': found.isEmpty ? null : 'Label',
        'assets': [for (final a in found) _row(a)],
      };
    }
    for (final (by, where) in const [('Tag', 'a.tagKey = ?'), ('SerialNumber', 'up(a.serialNumber) = ?')]) {
      final found = _db.select('$_summary WHERE $where ORDER BY a.tagKey LIMIT 20', [code.toUpperCase()]);
      if (found.isNotEmpty) {
        return {
          'matchedBy': by,
          'assets': [for (final a in found) _row(a)],
        };
      }
    }
    return {'matchedBy': null, 'assets': const <Object>[]};
  }

  // Photos and documents

  Uint8List picture(String id) => _one('SELECT content FROM attachments WHERE id = ?', [id])['content'];

  /// A small copy for lists, made the first time it is needed.
  Future<Uint8List> thumbnail(String id) async {
    final kept = _db.select('SELECT content FROM thumbnails WHERE id = ?', [id]).firstOrNull;
    if (kept != null) return kept['content'];
    final buffer = await ui.ImmutableBuffer.fromUint8List(picture(id));
    final codec = await ui.instantiateImageCodecWithSize(
      buffer,
      getTargetSize: (width, height) {
        const edge = 320;
        if (width <= edge && height <= edge) return ui.TargetImageSize(width: width, height: height);
        return width > height ? const ui.TargetImageSize(width: edge) : const ui.TargetImageSize(height: edge);
      },
    );
    final image = (await codec.getNextFrame()).image;
    codec.dispose();
    final bytes = (await image.toByteData(format: ui.ImageByteFormat.png))!.buffer.asUint8List();
    image.dispose();
    // The photo may have been deleted, or the register replaced, while this was being made.
    _db.execute('INSERT OR IGNORE INTO thumbnails(id, content) SELECT id, ? FROM attachments WHERE id = ?', [bytes, id]);
    return bytes;
  }

  static Json _attachment(Row a) => {...a, 'hasThumbnail': (a['contentType'] as String).startsWith('image/'), 'addedBy': null};

  Json _attach(String assetId, Json b) {
    _one('SELECT id FROM assets WHERE id = ?', [assetId]);
    const columns = 'id, version, kind, caption, fileName, contentType, createdAt';
    final upload = b['uploadId'] ?? newId(), bytes = b['bytes'] as Uint8List;
    final before = _db.select('SELECT $columns FROM attachments WHERE assetId = ? AND uploadId = ?', [assetId, upload]).firstOrNull;
    if (before != null) return _attachment(before);
    if (bytes.length > 20 * 1024 * 1024) throw invalid('The file is larger than 20 MB.');
    bool starts(List<int> magic, [int at = 0]) =>
        bytes.length >= at + magic.length && [for (var i = 0; i < magic.length; i++) bytes[at + i] == magic[i]].every((m) => m);
    // The contents decide the type. A file name can say anything.
    final type = starts([0xFF, 0xD8, 0xFF])
        ? 'image/jpeg'
        : starts([0x89, 0x50, 0x4E, 0x47])
        ? 'image/png'
        : starts([0x52, 0x49, 0x46, 0x46]) && starts([0x57, 0x45, 0x42, 0x50], 8)
        ? 'image/webp'
        : starts([0x25, 0x50, 0x44, 0x46])
        ? 'application/pdf'
        : throw invalid('Choose a JPEG, PNG or WebP photo, or a PDF.');
    final kind = type == 'application/pdf' ? 'Document' : _pick(b['kind'], 'Kind', const ['Photo', 'SerialLabel', 'Damage', 'Condition']),
        id = newId();
    _write('attachments', null, {
      'id': id, 'assetId': assetId, 'uploadId': upload, 'kind': kind, 'caption': _text(b['caption'], 'Caption', 500), //
      'fileName': (b['fileName'] as String? ?? 'file').split(RegExp(r'[/\\]')).last,
      'contentType': type,
      'createdAt': _now,
      'content': bytes,
    });
    _record(assetId, 'attachment_added');
    return _attachment(_one('SELECT $columns FROM attachments WHERE id = ?', [id]));
  }

  Json _makeMain(String id, int? version) {
    final a = _one('SELECT assetId, version, contentType FROM attachments WHERE id = ?', [id]);
    _match(a, version);
    if (!(a['contentType'] as String).startsWith('image/')) throw invalid('Only a photo can be the main photo.');
    _db.execute('UPDATE assets SET mainPhotoId = ? WHERE id = ?', [id, a['assetId']]);
    _record(a['assetId'], 'main_photo_chosen');
    return {'id': id, 'version': version};
  }

  Object? _detach(String id, int? version) {
    final a = _one('SELECT assetId, version FROM attachments WHERE id = ?', [id]);
    _match(a, version);
    _db.execute('DELETE FROM attachments WHERE id = ?', [id]);
    _record(a['assetId'], 'attachment_deleted');
    return null;
  }

  // Home

  static String _day(int ahead) {
    final now = DateTime.now();
    return DateTime(now.year, now.month, now.day + ahead).toIso8601String().substring(0, 10);
  }

  Json _dashboard() {
    List<Json> count(String id, String name, String join, String order) => [
      for (final r in _db.select(
        'SELECT $id id, $name name, count(*) count FROM assets a $join WHERE a.archivedAt IS NULL GROUP BY $id ORDER BY $order',
      ))
        {...r},
    ];
    int of(List<String> kinds) => _one(
      'SELECT count(*) n FROM assets a JOIN statuses s ON s.id = a.statusId WHERE a.archivedAt IS NULL AND s.kind IN (${List.filled(kinds.length, '?').join(', ')})',
      kinds,
    )['n'];
    return {
      'totalAssets': _one('SELECT count(*) n FROM assets WHERE archivedAt IS NULL', const [])['n'],
      'assigned': of(['Assigned', 'OnLoan']),
      'outOfService': of(['OutOfService']),
      'missing': of(['Lost']),
      'warrantyExpiring90Days': _one('SELECT count(*) n FROM assets WHERE archivedAt IS NULL AND warrantyExpiry BETWEEN ? AND ?', [
        _day(0),
        _day(90),
      ])['n'],
      'byStatus': count('s.id', 's.name', 'JOIN statuses s ON s.id = a.statusId', 's.sortOrder'),
      'byCategory': count('c.id', 'c.name', 'JOIN categories c ON c.id = a.categoryId', 'count DESC'),
      'byLocation': count('l.id', "ifnull(l.name, 'No location')", 'LEFT JOIN locations l ON l.id = a.locationId', 'count DESC'),
    };
  }

  List<Json> _reminders(int days) => [
    for (final a in _db.select(
      'SELECT id, tag, name, warrantyExpiry FROM assets WHERE archivedAt IS NULL AND warrantyExpiry BETWEEN ? AND ? ORDER BY warrantyExpiry LIMIT 200',
      [_day(0), _day(days)],
    ))
      {
        'type': 'Warranty',
        'recordId': a['id'],
        'assetId': a['id'],
        'assetTag': a['tag'],
        'title': 'Warranty ends: ${a['name']}',
        'due': a['warrantyExpiry'],
        'isOverdue': false,
      },
  ];
}
