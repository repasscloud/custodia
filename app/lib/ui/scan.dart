import 'package:flutter/material.dart' hide Page;
import 'package:flutter/services.dart';
import 'package:mobile_scanner/mobile_scanner.dart';

import '../data/models.dart';
import 'asset_detail.dart';
import 'common.dart';
import 'theme.dart';

bool get hasScanner => platform == TargetPlatform.android || platform == TargetPlatform.iOS;

/// Reads codes from the camera on phones, and from typing or a handheld scanner everywhere.
class ScanInput extends StatefulWidget {
  const ScanInput({super.key, required this.onCode, this.cameraHeight = 240});
  final Future<void> Function(String code) onCode;
  final double cameraHeight;
  @override
  State<ScanInput> createState() => _ScanInputState();
}

class _ScanInputState extends State<ScanInput> {
  final _text = TextEditingController(), _focus = FocusNode();
  bool _busy = false;
  String? _last;
  DateTime _lastAt = DateTime(2000);

  @override
  void dispose() {
    _text.dispose();
    _focus.dispose();
    super.dispose();
  }

  Future<void> _send(String code) async {
    if (code.trim().isEmpty || _busy) return;
    setState(() => _busy = true);
    try {
      await widget.onCode(code.trim());
    } finally {
      if (mounted) {
        setState(() => _busy = false);
        _text.clear();
        // Ready for the next scan straight away. On phones this would keep opening the keyboard.
        if (isDesktop) _focus.requestFocus();
      }
    }
  }

  void _seen(BarcodeCapture capture) {
    final code = capture.barcodes.map((b) => b.rawValue).nonNulls.firstOrNull;
    if (code == null || _busy) return;
    context.session.touched();
    // The camera reports the same label many times a second.
    final now = DateTime.now();
    if (code == _last && now.difference(_lastAt) < const Duration(seconds: 3)) {
      _lastAt = now;
      return;
    }
    _last = code;
    _lastAt = now;
    HapticFeedback.mediumImpact();
    _send(code);
  }

  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: [
      if (hasScanner) ...[
        ClipRRect(
          borderRadius: BorderRadius.circular(10),
          child: SizedBox(
            height: widget.cameraHeight,
            child: MobileScanner(
              onDetect: _seen,
              errorBuilder: (_, error) => ColoredBox(
                color: Palette.panel,
                child: Empty(
                  error.errorCode == MobileScannerErrorCode.permissionDenied
                      ? 'Allow Custodia to use the camera in your device settings, or type the code below.'
                      : 'The camera is not available. Type the code below.',
                ),
              ),
            ),
          ),
        ),
        const SizedBox(height: 12),
      ],
      TextField(
        controller: _text,
        focusNode: _focus,
        autofocus: isDesktop,
        autocorrect: false,
        enableSuggestions: false,
        textInputAction: TextInputAction.go,
        onSubmitted: _send,
        decoration: InputDecoration(
          labelText: 'Asset tag, serial number or label code',
          prefixIcon: const Icon(Icons.qr_code_scanner),
          suffixIcon: _busy
              ? const Padding(
                  padding: EdgeInsets.all(12),
                  child: SizedBox.square(dimension: 16, child: CircularProgressIndicator(strokeWidth: 2)),
                )
              : null,
        ),
      ),
    ],
  );
}

/// Chooses between assets that share a serial number.
Future<AssetRow?> chooseAsset(BuildContext context, List<AssetRow> assets) => showDialog<AssetRow>(
  context: context,
  builder: (context) => SimpleDialog(
    title: const Text('Which asset?'),
    children: [
      for (final a in assets)
        ListTile(
          contentPadding: const EdgeInsets.symmetric(horizontal: 24),
          title: Text('${a.tag}: ${a.name}'),
          subtitle: Text(a.location ?? a.category),
          onTap: () => Navigator.pop(context, a),
        ),
    ],
  ),
);

class ScanPage extends StatefulWidget {
  const ScanPage({super.key});
  @override
  State<ScanPage> createState() => _ScanPageState();
}

class _ScanPageState extends State<ScanPage> {
  final _recent = <AssetRow>[];
  String? _unknown;

  Future<void> _code(String code) async {
    setState(() => _unknown = null);
    await attempt(context, () async {
      final found = await context.session.assets.scan(code);
      if (!mounted) return;
      if (found.assets.isEmpty) return setState(() => _unknown = code);
      final asset = found.assets.length == 1 ? found.assets.single : await chooseAsset(context, found.assets);
      if (asset == null || !mounted) return;
      setState(
        () => _recent
          ..removeWhere((a) => a.id == asset.id)
          ..insert(0, asset),
      );
      await openAsset(context, asset.id);
    });
  }

  @override
  Widget build(BuildContext context) => Page(
    title: 'Scan',
    child: ListView(
      padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
      children: [
        ScanInput(onCode: _code, cameraHeight: 320),
        if (_unknown != null)
          Padding(
            padding: const EdgeInsets.only(top: 14),
            child: Text(
              'No asset matches "$_unknown". Check the label, or search under Assets.',
              style: const TextStyle(color: Palette.wait),
            ),
          ),
        const SizedBox(height: 14),
        if (_recent.isNotEmpty)
          Panel(
            title: 'Scanned just now',
            child: Column(
              children: [
                for (final a in _recent.take(20))
                  ListTile(
                    contentPadding: EdgeInsets.zero,
                    dense: true,
                    title: Row(
                      children: [
                        Flexible(child: TagLabel(a.tag)),
                        const SizedBox(width: 10),
                        Expanded(child: Text(a.name, overflow: TextOverflow.ellipsis)),
                      ],
                    ),
                    onTap: () => openAsset(context, a.id),
                  ),
              ],
            ),
          ),
      ],
    ),
  );
}
