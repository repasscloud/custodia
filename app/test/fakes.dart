import 'dart:convert';
import 'dart:io';

import 'package:custodia/data/session.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';

class MemoryVault implements Vault {
  MemoryVault([Map<String, String>? start]) : values = {...?start};
  final Map<String, String> values;
  @override
  Future<String?> read(String key) async => values[key];
  @override
  Future<void> write(String key, String? value) async => value == null ? values.remove(key) : values[key] = value;
}

/// Answers like the real server for the few routes a test needs, and records what was asked.
class FakeServer {
  final requests = <http.Request>[];
  final replies = <String, Object? Function(http.Request)>{};
  List<String> permissions = const ['assets.read', 'assets.write', 'assets.assign', 'structure.read'];
  int assetCount = 250;

  Map<String, Object?> asset(int i) => {
    'id': 'asset-$i',
    'version': 1,
    'tag': 'IT-${'$i'.padLeft(4, '0')}',
    'name': 'Laptop $i',
    'categoryId': 'c1',
    'category': 'Computers',
    'statusId': 's1',
    'status': 'Available',
    'statusKind': 'Available',
    'condition': 'Good',
    'updatedAt': '2026-12-01T00:00:00Z',
    'isArchived': false,
  };

  http.Client client() => MockClient((request) async {
    requests.add(request);
    final path = request.url.path, key = '${request.method} $path';
    Object? body = switch (key) {
      _ when replies.containsKey(key) => replies[key]!(request),
      'GET /api/system/capabilities' => {
        'supportedApiVersions': ['2026-12'],
        'minimumClientBuild': 1,
      },
      'POST /api/auth/sign-in' => {'token': 'secret-token', 'user': user},
      'GET /api/auth/me' => user,
      'POST /api/session/heartbeat' => {'hasSeat': true, 'nextInSeconds': 60},
      'GET /api/statuses' => [
        {'id': 's1', 'version': 1, 'name': 'Available', 'kind': 'Available', 'sortOrder': 1, 'isActive': true},
      ],
      'GET /api/categories' => [
        {'id': 'c1', 'version': 1, 'name': 'Computers', 'parentId': null, 'isActive': true},
        {'id': 'c2', 'version': 1, 'name': 'Vehicles', 'parentId': null, 'isActive': true},
      ],
      'GET /api/custom-fields' => [
        {
          'id': 'f1',
          'version': 1,
          'name': 'RAM',
          'type': 'Integer',
          'categoryId': 'c1',
          'options': <String>[],
          'isRequired': false,
          'isUnique': false,
          'isActive': true,
        },
        {
          'id': 'f2',
          'version': 1,
          'name': 'Registration',
          'type': 'Text',
          'categoryId': 'c2',
          'options': <String>[],
          'isRequired': false,
          'isUnique': false,
          'isActive': true,
        },
      ],
      'GET /api/dashboard' => {
        'totalAssets': assetCount,
        'assigned': 0,
        'outOfService': 0,
        'missing': 0,
        'warrantyExpiring90Days': 0,
        'byStatus': [],
        'byLocation': [],
        'byCategory': [],
      },
      'GET /api/assets' => _page(request.url.queryParameters),
      _ => <Object>[],
    };
    if (body is Future) body = await body;
    if (body is http.Response) return body;
    return http.Response(jsonEncode(body), 200, headers: {'content-type': 'application/json'});
  });

  Map<String, Object?> get user => {'displayName': 'Sam Lee', 'role': 'Asset Manager', 'permissions': permissions};

  Object _page(Map<String, String> query) {
    final page = int.parse(query['page']!), size = int.parse(query['pageSize']!), start = (page - 1) * size;
    return {
      'items': [for (var i = start; i < start + size && i < assetCount; i++) asset(i)],
      'total': assetCount,
    };
  }

  static http.Response refuse(int status, String code, String title, [String? field]) =>
      http.Response(jsonEncode({'title': title, 'code': code, 'field': ?field}), status, headers: {'content-type': 'application/json'});
}

Session sessionFor(
  FakeServer server, [
  Map<String, String>? saved,
  Duration beat = const Duration(days: 1),
  Future<Directory> Function()? localFolder,
]) => Session(MemoryVault(saved), newClient: server.client, beat: beat, localFolder: localFolder);

const signedIn = {'server': 'https://assets.example.com', 'token': 'secret-token'};
