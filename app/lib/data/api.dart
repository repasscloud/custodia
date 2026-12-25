import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:http/http.dart' as http;

typedef Json = Map<String, dynamic>;

const apiVersion = '2026-12';
const clientBuild = 3;

/// A failure with words that can be shown to the user, and the server's stable code.
class ApiError implements Exception {
  const ApiError(this.status, this.code, this.message, [this.field]);
  final int status;
  final String code;
  final String message;
  final String? field;

  bool get isConflict => code == 'conflict';
  @override
  String toString() => message;
}

/// Where the customer's server is. Plain HTTP is allowed only for a server on this computer.
Uri parseServer(String text) {
  var value = text.trim();
  if (value.isEmpty) throw const ApiError(0, 'address', 'Enter the address of your Custodia server.');
  if (!value.contains('://')) value = 'https://$value';
  final uri = Uri.tryParse(value);
  if (uri == null || uri.host.isEmpty || !const {'https', 'http'}.contains(uri.scheme) || uri.userInfo.isNotEmpty) {
    throw const ApiError(0, 'address', 'That is not a valid server address.');
  }
  // 10.0.2.2 is how the Android emulator reaches the computer it runs on.
  if (uri.scheme == 'http' && !const {'localhost', '127.0.0.1', '10.0.2.2'}.contains(uri.host)) {
    throw const ApiError(0, 'address', 'Use an https:// address, so passwords and asset data are encrypted.');
  }
  return Uri(scheme: uri.scheme, host: uri.host, port: uri.hasPort ? uri.port : null, path: uri.path.replaceAll(RegExp(r'/+$'), ''));
}

class ApiClient {
  ApiClient(this.server, {http.Client? client, this.token}) : _http = client ?? http.Client();

  final Uri server;
  final http.Client _http;
  String? token;

  /// Called when the session has ended, so the app can return to sign-in.
  void Function()? onSignedOut;

  /// Called after each reply with whether the server refused because every seat is taken.
  void Function(String? seatProblem)? onSeat;

  Uri url(String path, [Map<String, Object?>? query]) {
    final clean = {
      for (final e in (query ?? const <String, Object?>{}).entries)
        if (e.value != null && '${e.value}' != '') e.key: '${e.value}',
    };
    return server.replace(path: '${server.path}$path', queryParameters: clean.isEmpty ? null : clean);
  }

  Map<String, String> headers([int? version]) => {
    'X-API-Version': apiVersion,
    'X-Client-Build': '$clientBuild',
    if (token != null) 'Authorization': 'Bearer $token',
    if (version != null) 'If-Match': '"$version"',
  };

  Future<dynamic> get(String path, [Map<String, Object?>? query]) => send('GET', path, query: query);
  Future<dynamic> post(String path, [Object? body, int? version]) =>
      send('POST', path, body: body ?? const <String, Object?>{}, version: version);

  /// For work that covers a whole register, which can take the server minutes.
  Future<dynamic> postLong(String path, Object body, [Map<String, Object?>? query]) async {
    final bytes = await raw('POST', path, body: body, query: query, timeout: const Duration(minutes: 10));
    return bytes.isEmpty ? null : jsonDecode(utf8.decode(bytes));
  }

  Future<dynamic> put(String path, Object body, int version) => send('PUT', path, body: body, version: version);
  Future<dynamic> delete(String path, [int? version]) => send('DELETE', path, version: version);

  Future<dynamic> send(String method, String path, {Object? body, int? version, Map<String, Object?>? query}) async {
    final bytes = await raw(method, path, body: body, version: version, query: query);
    return bytes.isEmpty ? null : jsonDecode(utf8.decode(bytes));
  }

  Future<Uint8List> raw(
    String method,
    String path, {
    Object? body,
    int? version,
    Map<String, Object?>? query,
    Duration timeout = const Duration(seconds: 60),
  }) {
    final request = http.Request(method, url(path, query))..headers.addAll(headers(version));
    if (body != null) {
      request.headers['Content-Type'] = 'application/json';
      request.body = jsonEncode(body);
    }
    return _finish(request, timeout);
  }

  Future<dynamic> upload(String path, {required Map<String, (String, Uint8List)> files, Map<String, String> fields = const {}}) async {
    final request = http.MultipartRequest('POST', url(path))
      ..headers.addAll(headers())
      ..fields.addAll(fields);
    for (final MapEntry(:key, value: (name, bytes)) in files.entries) {
      request.files.add(http.MultipartFile.fromBytes(key, bytes, filename: name));
    }
    final reply = await _finish(request, const Duration(minutes: 3));
    return reply.isEmpty ? null : jsonDecode(utf8.decode(reply));
  }

  Future<Uint8List> _finish(http.BaseRequest request, [Duration timeout = const Duration(seconds: 60)]) async {
    final http.Response response;
    try {
      response = await http.Response.fromStream(await _http.send(request).timeout(timeout)).timeout(timeout);
    } on TimeoutException {
      throw const ApiError(0, 'offline', 'The server took too long to answer. Check your connection and try again.');
    } on HandshakeException {
      throw const ApiError(0, 'certificate', "The server's security certificate is not trusted. Ask your administrator to check it.");
    } on SocketException {
      throw const ApiError(0, 'offline', 'Cannot reach the server. Check your connection and the server address.');
    } on http.ClientException {
      throw const ApiError(0, 'offline', 'Cannot reach the server. Check your connection and the server address.');
    }
    if (response.statusCode < 400) {
      if (request.headers.containsKey('Authorization')) onSeat?.call(null);
      return response.bodyBytes;
    }
    final error = _error(response);
    if (error.code == 'seats_full' || error.code == 'licence_required') onSeat?.call(error.message);
    if (error.status == 401 && token != null) onSignedOut?.call();
    throw error;
  }

  static ApiError _error(http.Response response) {
    try {
      final body = jsonDecode(utf8.decode(response.bodyBytes)) as Json;
      return ApiError(
        response.statusCode,
        body['code'] as String? ?? 'error',
        body['title'] as String? ?? 'The server refused the request.',
        body['field'] as String?,
      );
    } catch (_) {
      return ApiError(response.statusCode, 'error', 'The server answered with an error (${response.statusCode}).');
    }
  }

  void close() => _http.close();
}
