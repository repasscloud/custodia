import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:math';

import 'package:crypto/crypto.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;
import 'package:path_provider/path_provider.dart';

import 'api.dart';
import 'assets.dart';
import 'browser_sign_in.dart';
import 'local.dart';
import 'models.dart';

/// Small encrypted store: the Keychain, Android Keystore or Windows credential protection.
abstract interface class Vault {
  Future<String?> read(String key);
  Future<void> write(String key, String? value);
}

class DeviceVault implements Vault {
  // The login keychain works without a paid Apple signing identity.
  static const _storage = FlutterSecureStorage(mOptions: MacOsOptions(usesDataProtectionKeychain: false));
  @override
  Future<String?> read(String key) => _storage.read(key: key);
  @override
  Future<void> write(String key, String? value) => value == null ? _storage.delete(key: key) : _storage.write(key: key, value: value);
}

/// Lists that nearly every screen needs, loaded once and refreshed after they are edited.
class Lookups {
  List<Node> locations = [], departments = [], categories = [], suppliers = [];
  List<Status> statuses = [];
  List<CustomField> fields = [];

  Future<void> load(ApiClient api) async {
    final all = await Future.wait([
      for (final route in const ['locations', 'departments', 'categories', 'suppliers', 'statuses', 'custom-fields'])
        api.get('/api/$route'),
    ]);
    locations = listOf(all[0], Node.new);
    departments = listOf(all[1], Node.new);
    categories = listOf(all[2], Node.new);
    suppliers = listOf(all[3], Node.new);
    statuses = listOf(all[4], Status.new);
    fields = listOf(all[5], CustomField.new);
  }

  /// "Adelaide > Head Office > Level 1", because many buildings have a "Level 1".
  static String path(List<Node> nodes, String? id) {
    final byId = {for (final n in nodes) n.id: n};
    final names = <String>[];
    for (var node = byId[id]; node != null && names.length < 20; node = byId[node.parentId]) {
      names.insert(0, node.name);
    }
    return names.join(' > ');
  }

  /// Fields for a category, including those set on the categories above it.
  List<CustomField> fieldsFor(String? categoryId) {
    final byId = {for (final n in categories) n.id: n};
    final chain = <String>{};
    for (var node = byId[categoryId]; node != null && chain.add(node.id);) {
      node = byId[node.parentId];
    }
    return [
      for (final f in fields)
        if (f.isActive && (f.categoryId == null || chain.contains(f.categoryId))) f,
    ];
  }
}

enum Stage { starting, connect, signIn, ready }

class Session extends ChangeNotifier {
  Session(
    this._vault, {
    http.Client Function()? newClient,
    this.beat = const Duration(seconds: 60),
    Future<Directory> Function()? localFolder,
    BrowserSignIn? browser,
  }) : browser = browser ?? BrowserSignIn.forThisDevice(),
       _newClient = newClient ?? http.Client.new,
       _localFolder = localFolder ?? getApplicationSupportDirectory;

  final Vault _vault;
  final BrowserSignIn browser;
  final http.Client Function() _newClient;
  final Duration beat;
  final Future<Directory> Function() _localFolder;

  Stage stage = Stage.starting;
  ApiClient? _api;
  CurrentUser? user;
  final lookups = Lookups();

  /// Set while every seat is taken. The user stays signed in and keeps their work on screen.
  String? seatProblem;
  String? notice;
  Timer? _timer;
  bool _active = false;

  /// The register kept on this computer, or null when connected to a server.
  LocalServer? local;
  bool get isLocal => local != null;

  ApiClient get api => _api!;
  AssetRepository get assets => RemoteAssets(api);
  Uri? get server => _api?.server;
  bool can(String permission) => user?.permissions.contains(permission) ?? false;

  /// Called on every tap, click and key press. An untouched app gives its seat back after a while.
  void touched() => _active = true;

  Future<void> start() async {
    try {
      final server = await _vault.read('server');
      if (server == null) return _go(Stage.connect);
      if (server == _localMark) return await openLocal();
      _use(parseServer(server), await _vault.read('token'));
      if (api.token == null) return _go(Stage.signIn);
      user = CurrentUser(await api.get('/api/auth/me'));
      await _enter();
    } on ApiError catch (e) {
      // Being offline at startup must not throw away a valid sign-in.
      notice = e.status == 401 ? 'Sign in again to continue.' : e.message;
      _go(_api == null ? Stage.connect : Stage.signIn);
    } catch (_) {
      notice = 'The saved sign-in could not be read.';
      _go(Stage.connect);
    }
  }

  static const _localMark = 'this-computer';

  Future<String> _localPath() async => '${(await (await _localFolder()).create(recursive: true)).path}${Platform.pathSeparator}custodia.db';

  /// The standalone register to move to the server: a backup, or without one the register kept on this computer. Null if there is none.
  /// The caller closes it.
  Future<LocalServer?> registerToMove([Uint8List? backup]) async {
    try {
      final path = await _localPath();
      if (backup != null) return LocalServer.openBackup('$path.move', backup);
      return File(path).existsSync() ? LocalServer.open(path) : null;
    } on FileSystemException {
      throw const ApiError(0, 'file', 'The register could not be opened. Check that the disk is not full.');
    }
  }

  /// Opens the single-user register on this computer, creating it the first time. Nothing is sent anywhere.
  Future<void> openLocal() async {
    final LocalServer register;
    try {
      register = LocalServer.open(await _localPath());
    } on FileSystemException {
      throw const ApiError(0, 'file', 'The folder for the register could not be opened. Check that the disk is not full.');
    }
    _api?.close();
    local = register;
    _api = ApiClient(Uri.parse('http://localhost'), client: register);
    user = CurrentUser(await api.get('/api/auth/me'));
    await lookups.load(api);
    await _vault.write('server', _localMark);
    await _vault.write('token', null);
    notice = null;
    _go(Stage.ready);
  }

  /// Puts a backup in place of the current register. Returns where the replaced register was kept.
  Future<String> restoreLocal(Uint8List backup) async {
    final kept = local!.restore(backup);
    await refreshLookups();
    return kept;
  }

  Future<void> connect(String address) async {
    final server = parseServer(address);
    final probe = ApiClient(server, client: _newClient());
    try {
      final about = await probe.get('/api/system/capabilities') as Json;
      if (!(about['supportedApiVersions'] as List? ?? const []).contains(apiVersion)) {
        throw const ApiError(
          0,
          'version',
          'This app and that server are different versions. Ask your administrator which app version to install.',
        );
      }
      if ((about['minimumClientBuild'] as int? ?? 0) > clientBuild) {
        throw const ApiError(0, 'version', 'That server needs a newer version of this app.');
      }
    } on ApiError catch (e) {
      throw e.code == 'error' ? const ApiError(0, 'address', 'There is no Custodia server at that address.') : e;
    } on Object catch (e) {
      if (e is TypeError || e is FormatException) throw const ApiError(0, 'address', 'There is no Custodia server at that address.');
      rethrow;
    } finally {
      probe.close();
    }
    await _vault.write('server', '$server');
    await _vault.write('token', null);
    _use(server, null);
    notice = null;
    _go(Stage.signIn);
  }

  Future<void> signIn(String userName, String password) async {
    final reply = await api.post('/api/auth/sign-in', {'userName': userName, 'password': password, 'deviceName': _deviceName}) as Json;
    await _accept(reply);
  }

  Future<void> _accept(Json reply) async {
    api.token = reply['token'];
    user = CurrentUser(reply['user']);
    await _vault.write('token', api.token);
    await _enter();
  }

  /// The provider's name when this server offers single sign-on. A server that cannot say does not offer it.
  Future<String?> singleSignOn() async {
    try {
      return (await api.get('/api/auth/options') as Json)['singleSignOn'];
    } on Object {
      return null;
    }
  }

  /// Signs in with the organisation's own accounts, in the browser. Does nothing if the user gives up.
  Future<void> signInWithBrowser() async {
    final random = Random.secure();
    // Never goes through the browser, so a copied link or code is no use to anyone else.
    final verifier = [for (var i = 0; i < 32; i++) random.nextInt(256).toRadixString(16).padLeft(2, '0')].join();
    final challenge = '${sha256.convert(utf8.encode(verifier))}';
    final code = await browser.run(
      (returnTo) => server!.replace(path: '/sign-in/start', queryParameters: {'return': returnTo, 'challenge': challenge}),
    );
    if (code == null) return;
    await _accept(await api.post('/api/auth/sso/finish', {'code': code, 'verifier': verifier, 'deviceName': _deviceName}) as Json);
  }

  Future<void> signOut() async {
    if (isLocal) return changeServer(); // the register stays on this computer
    try {
      await api.post('/api/auth/sign-out');
    } on ApiError {
      // Offline: the server ends the session by itself later.
    }
    await _signedOut(null);
  }

  Future<void> changeServer() async {
    await _vault.write('server', null);
    if (isLocal) {
      _api?.close();
      _api = null;
      local = null;
      user = null;
    }
    _go(Stage.connect);
  }

  Future<void> refreshLookups() async {
    await lookups.load(api);
    notifyListeners();
  }

  Future<List<(String, AssetFilter)>> savedViews() async {
    final text = await _vault.read('views');
    return text == null ? [] : [for (final v in jsonDecode(text) as List) (v['name'] as String, AssetFilter.fromJson(v['filter'] as Json))];
  }

  Future<void> saveViews(List<(String, AssetFilter)> views) => _vault.write(
    'views',
    jsonEncode([
      for (final (name, filter) in views) {'name': name, 'filter': filter.toJson()},
    ]),
  );

  void _use(Uri server, String? token) {
    _api?.close();
    local = null;
    _api = ApiClient(server, client: _newClient(), token: token)
      ..onSignedOut = (() => unawaited(_signedOut('Your session has ended. Sign in again.')))
      ..onSeat = _seat;
  }

  void _seat(String? problem) {
    if (problem == seatProblem) return;
    seatProblem = problem;
    notifyListeners();
  }

  Future<void> _enter() async {
    try {
      if (can('structure.read')) await lookups.load(api);
    } on ApiError catch (e) {
      // With no free seat the user still gets in: administrators need this to release one.
      if (e.code != 'seats_full' && e.code != 'licence_required') rethrow;
    }
    notice = null;
    _timer?.cancel();
    _timer = Timer.periodic(beat, (_) => unawaited(_heartbeat()));
    _go(Stage.ready);
  }

  Future<void> _heartbeat() async {
    final active = _active;
    _active = false;
    try {
      final reply = await api.post('/api/session/heartbeat', {'active': active}) as Json;
      if (active && reply['hasSeat'] == false) _seat('All seats are in use. Your work is still here; try again shortly.');
    } on ApiError {
      _active |= active; // counted again at the next beat
    }
  }

  Future<void> _signedOut(String? why) async {
    if (stage != Stage.ready && _api?.token == null) return;
    _timer?.cancel();
    api.token = null;
    user = null;
    seatProblem = null;
    notice = why;
    await _vault.write('token', null);
    _go(Stage.signIn);
  }

  void _go(Stage next) {
    stage = next;
    notifyListeners();
  }

  // The kind of device only: a computer's own name can contain a person's name.
  static String get _deviceName => switch (Platform.operatingSystem) {
    'macos' => 'Mac',
    'windows' => 'Windows PC',
    'ios' => 'iPhone or iPad',
    'android' => 'Android device',
    _ => 'Computer',
  };

  @override
  void dispose() {
    _timer?.cancel();
    _api?.close();
    super.dispose();
  }
}
