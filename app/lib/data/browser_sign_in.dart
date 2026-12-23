import 'dart:async';
import 'dart:io';

import 'package:flutter/services.dart';
import 'package:url_launcher/url_launcher.dart';

import 'api.dart';

/// Opens the sign-in provider in a browser and waits for the one-time code to come back.
abstract interface class BrowserSignIn {
  /// [start] gives the address to open, once it is known where the browser should return to. Null means it was cancelled.
  Future<String?> run(Uri Function(String returnTo) start);
  void cancel();

  factory BrowserSignIn.forThisDevice() => Platform.isIOS || Platform.isAndroid ? _Phone() : ComputerSignIn();
}

String? _codeIn(Uri? address) {
  final code = address?.queryParameters['code'];
  return code != null && RegExp(r'^[0-9A-F]{64}$').hasMatch(code) ? code : null;
}

const _failed = ApiError(0, 'browser', 'The browser could not be opened.');

/// Computers: the browser returns to a small web server that only this computer can reach, and only during the sign-in.
class ComputerSignIn implements BrowserSignIn {
  ComputerSignIn([this._open]);
  final Future<bool> Function(Uri)? _open;
  Completer<String?>? _waiting;

  @override
  void cancel() {
    if (_waiting?.isCompleted == false) _waiting!.complete(null);
  }

  @override
  Future<String?> run(Uri Function(String returnTo) start) async {
    cancel();
    final waiting = _waiting = Completer<String?>();
    final HttpServer server;
    try {
      server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    } on SocketException {
      throw _failed;
    }
    server.listen((request) async {
      final code = request.uri.path == '/sign-in' ? _codeIn(request.uri) : null;
      final reply = request.response
        ..statusCode = code == null ? 404 : 200
        ..headers.contentType = ContentType.html
        ..headers.set('Content-Security-Policy', "default-src 'none'")
        ..headers.set('Cache-Control', 'no-store');
      if (code != null) {
        reply.write('<!doctype html><html lang="en"><title>Custodia</title><p>You can close this tab and go back to Custodia.</p></html>');
      }
      await reply.close();
      if (code != null && !waiting.isCompleted) waiting.complete(code);
    });
    try {
      final open = _open ?? (address) => launchUrl(address, mode: LaunchMode.externalApplication);
      if (!await open(start('${server.port}'))) throw _failed;
      return await waiting.future.timeout(const Duration(minutes: 10), onTimeout: () => null);
    } on PlatformException {
      throw _failed;
    } finally {
      await server.close();
    }
  }
}

/// Phones: a browser sheet over the app, which returns through the app's own address. See SignInBrowser.swift and SignInActivity.kt.
class _Phone implements BrowserSignIn {
  static const _native = MethodChannel('custodia/sign-in');

  @override
  void cancel() => unawaited(_native.invokeMethod('cancel'));

  @override
  Future<String?> run(Uri Function(String returnTo) start) async {
    try {
      final back = await _native.invokeMethod<String>('open', '${start('app')}');
      return back == null ? null : _codeIn(Uri.tryParse(back));
    } on PlatformException {
      throw _failed;
    }
  }
}
