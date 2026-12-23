import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import '../data/models.dart';
import '../data/session.dart';
import 'common.dart';
import 'photos.dart';
import 'theme.dart';

/// Adds an asset, or edits the given one. Returns its ID once saved.
Future<String?> editAsset(BuildContext context, [AssetFull? asset]) => showDialog<String>(
  context: context,
  barrierDismissible: false,
  builder: (_) => AssetForm(asset: asset),
);

class AssetForm extends StatefulWidget {
  const AssetForm({super.key, this.asset});
  final AssetFull? asset;
  @override
  State<AssetForm> createState() => _AssetFormState();
}

class _AssetFormState extends State<AssetForm> {
  final _form = GlobalKey<FormState>();
  late final Lookups _lookups = context.session.lookups;
  late final Json _v;
  late final Map<String, String?> _fields;
  ApiError? _error;
  bool _saving = false, _changed = false;
  PickedFile? _photo;

  static const _conditions = ['New', 'Good', 'Fair', 'Poor', 'Broken'];

  @override
  void initState() {
    super.initState();
    final a = widget.asset, row = a?.row;
    _v = {
      'tag': row?.tag,
      'name': row?.name,
      'categoryId': row?.categoryId,
      'condition': row?.condition ?? 'Good',
      'manufacturer': row?.manufacturer,
      'model': row?.model,
      'statusId': row?.statusId ?? _lookups.statuses.where((s) => s.isActive && s.kind == 'Available').firstOrNull?.id,
      'serialNumber': row?.serialNumber,
      'description': a?.description,
      'notes': a?.notes,
      'locationId': row?.locationId,
      'departmentId': row?.departmentId,
      'custodianId': row?.custodianId,
      'parentId': a?.parentId,
      'purchaseDate': a?.purchaseDate,
      'purchasePrice': a?.purchasePrice,
      'currency': a?.currency,
      'supplierId': a?.supplierId,
      'warrantyExpiry': row?.warrantyExpiry,
    };
    _fields = {for (final f in a?.fields ?? const <FieldValue>[]) f.fieldId: f.value};
  }

  void _set(String key, Object? value) => setState(() {
    _v[key] = value;
    _changed = true;
  });

  Future<void> _save() async {
    if (_saving || !_form.currentState!.validate()) return;
    setState(() {
      _saving = true;
      _error = null;
    });
    final allowed = {for (final f in _lookups.fieldsFor(_v['categoryId'])) f.id};
    final input = {
      ..._v,
      'fields': {
        for (final e in _fields.entries)
          if (allowed.contains(e.key)) e.key: e.value,
      },
    };
    final assets = context.session.assets, a = widget.asset;
    try {
      final id = a == null ? await assets.create(input) : a.row.id;
      if (a != null) await assets.update(id, a.row.version, input);
      // The asset exists now, so a failed photo must never send the form again.
      if (_photo case final photo?) await _send(id, photo);
      if (mounted) Navigator.pop(context, id);
    } on ApiError catch (e) {
      if (!mounted) return;
      setState(() {
        _error = e.isConflict
            ? ApiError(
                e.status,
                e.code,
                'Someone else changed this asset while you were editing. Copy anything you need, close this, and open the asset again.',
              )
            : e;
        _saving = false;
      });
    }
  }

  Future<void> _send(String id, PickedFile photo) async {
    final session = context.session;
    while (true) {
      try {
        return await uploadPhoto(session, id, photo);
      } on ApiError catch (e) {
        if (!mounted) return;
        final again = await confirm(context, 'The asset was added, but not its photo', e.message, 'Try the photo again', no: 'Skip photo');
        if (!again) return;
      }
    }
  }

  Future<void> _pick() async {
    final photo = await pickPhoto(context);
    if (photo != null && mounted) {
      setState(() {
        _photo = photo;
        _changed = true;
      });
    }
  }

  Widget _photoInput() => Padding(
    padding: const EdgeInsets.only(bottom: 22),
    child: Wrap(
      spacing: 12,
      runSpacing: 8,
      crossAxisAlignment: WrapCrossAlignment.center,
      children: [
        if (_photo case final photo?)
          ClipRRect(
            borderRadius: BorderRadius.circular(5),
            child: Image.memory(
              photo.bytes,
              width: 72,
              height: 72,
              cacheWidth: 216,
              fit: BoxFit.cover,
              semanticLabel: 'Chosen photo',
              errorBuilder: (_, _, _) => const SizedBox.square(dimension: 72, child: Icon(Icons.broken_image_outlined)),
            ),
          ),
        OutlinedButton.icon(
          onPressed: _saving ? null : _pick,
          icon: const Icon(Icons.add_a_photo_outlined, size: 18),
          label: Text(_photo == null ? 'Add photo' : 'Change photo'),
        ),
        if (_photo != null) TextButton(onPressed: _saving ? null : () => setState(() => _photo = null), child: const Text('Remove')),
      ],
    ),
  );

  String? _problem(String key) =>
      _error?.field?.replaceAll(' ', '').toLowerCase().replaceFirst('assettag', 'tag') == key.toLowerCase() ? _error!.message : null;

  Widget _text(String key, String label, {bool required = false, int lines = 1, bool number = false, String? hint}) => TextFormField(
    initialValue: _v[key]?.toString(),
    maxLines: lines,
    autofocus: key == 'tag' && widget.asset == null,
    decoration: InputDecoration(labelText: label, errorText: _problem(key), hintText: hint),
    onChanged: (t) {
      _changed = true;
      _v[key] = t.trim().isEmpty
          ? null
          : number
          ? num.tryParse(t.trim())
          : t.trim();
    },
    validator: (t) => required && (t ?? '').trim().isEmpty
        ? '$label is required'
        : number && (t ?? '').trim().isNotEmpty && num.tryParse(t!.trim()) == null
        ? 'Enter a number'
        : null,
  );

  Widget _choice(String key, String label, List<(String, String)> choices, {bool required = false}) =>
      ChoiceField(label: label, value: _v[key], choices: choices, required: required, onChanged: (v) => _set(key, v));

  Widget _field(CustomField f) {
    final label = f.name, value = _fields[f.id];
    void set(String? v) => setState(() {
      _fields[f.id] = v;
      _changed = true;
    });
    return switch (f.type) {
      'Select' => ChoiceField(
        label: label,
        value: value,
        required: f.isRequired,
        choices: [for (final o in f.options) (o, o)],
        onChanged: set,
      ),
      'Checkbox' => ChoiceField(
        label: label,
        value: value,
        required: f.isRequired,
        choices: const [('true', 'Yes'), ('false', 'No')],
        onChanged: set,
      ),
      'Date' => DateField(label: label, value: value, required: f.isRequired, onChanged: set),
      'MultiSelect' => InputDecorator(
        decoration: InputDecoration(labelText: label),
        child: Wrap(
          spacing: 6,
          runSpacing: 6,
          children: [
            for (final o in f.options)
              FilterChip(
                label: Text(o),
                selected: (value ?? '').split('; ').contains(o),
                onSelected: (on) {
                  final chosen = {...(value ?? '').split('; ').where((s) => s.isNotEmpty)};
                  on ? chosen.add(o) : chosen.remove(o);
                  set(chosen.isEmpty ? null : f.options.where(chosen.contains).join('; '));
                },
              ),
          ],
        ),
      ),
      _ => TextFormField(
        initialValue: value,
        onChanged: (t) {
          _changed = true;
          _fields[f.id] = t.trim().isEmpty ? null : t.trim();
        },
        decoration: InputDecoration(
          labelText: label,
          hintText: f.type == 'DateTime' ? '2026-12-31T09:00:00+10:30' : null,
          errorText: _error?.field == 'Fields.${f.id}' ? _error!.message : null,
        ),
        validator: (t) => f.isRequired && (t ?? '').trim().isEmpty ? '$label is required' : null,
      ),
    };
  }

  Future<void> _close() async {
    if (!_changed || await confirm(context, 'Discard your changes?', 'What you typed has not been saved.', 'Discard')) {
      if (mounted) Navigator.pop(context);
    }
  }

  @override
  Widget build(BuildContext context) {
    final custom = _lookups.fieldsFor(_v['categoryId']);
    final wide = isWide(context);
    Widget section(String title, List<Widget> inputs, {bool full = false}) => Padding(
      padding: const EdgeInsets.only(bottom: 22),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(title, style: Theme.of(context).textTheme.titleMedium),
          const SizedBox(height: 10),
          LayoutBuilder(
            builder: (context, box) {
              final half = box.maxWidth > 520 && !full ? (box.maxWidth - 12) / 2 : box.maxWidth;
              return Wrap(
                spacing: 12,
                runSpacing: 14,
                children: [for (final i in inputs) SizedBox(width: half, child: i)],
              );
            },
          ),
        ],
      ),
    );
    final body = Form(
      key: _form,
      child: ListView(
        padding: const EdgeInsets.fromLTRB(24, 4, 24, 24),
        children: [
          if (_error != null)
            Padding(
              padding: const EdgeInsets.only(bottom: 14),
              child: Text(_error!.message, style: const TextStyle(color: Palette.bad)),
            ),
          if (widget.asset == null && context.session.can('attachments.write')) _photoInput(),
          section('Identity', [
            _text('tag', 'Asset tag', required: true),
            _text('name', 'Name', required: true),
            _choice('categoryId', 'Category', nodeChoices(_lookups.categories), required: true),
            _text('serialNumber', 'Serial number'),
            _text('manufacturer', 'Manufacturer'),
            _text('model', 'Model'),
          ]),
          if (custom.isNotEmpty)
            section('Details for this category', [for (final f in custom) KeyedSubtree(key: ValueKey(f.id), child: _field(f))]),
          section('Where it is', [
            _choice('statusId', 'Status', [
              for (final s in _lookups.statuses)
                if (s.isActive || s.id == _v['statusId']) (s.id, s.name),
            ], required: true),
            _choice('condition', 'Condition', [for (final c in _conditions) (c, c)], required: true),
            _choice('locationId', 'Location', nodeChoices(_lookups.locations)),
            _choice('departmentId', 'Department', nodeChoices(_lookups.departments)),
          ]),
          section('Purchase and warranty', [
            DateField(label: 'Purchase date', value: _v['purchaseDate'], onChanged: (v) => _set('purchaseDate', v)),
            _choice('supplierId', 'Supplier', nodeChoices(_lookups.suppliers)),
            _text('purchasePrice', 'Purchase price', number: true),
            _text('currency', 'Currency', hint: 'AUD'),
            DateField(label: 'Warranty ends', value: _v['warrantyExpiry'], onChanged: (v) => _set('warrantyExpiry', v)),
          ]),
          section('Notes', [_text('description', 'Description', lines: 3), _text('notes', 'Notes', lines: 3)], full: true),
        ],
      ),
    );
    final content = PopScope(
      canPop: false,
      onPopInvokedWithResult: (popped, _) {
        if (!popped) _close();
      },
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(24, 16, 16, 12),
            // The buttons move below the heading if a phone or large text leaves no room beside it.
            child: Wrap(
              alignment: WrapAlignment.spaceBetween,
              crossAxisAlignment: WrapCrossAlignment.center,
              runSpacing: 8,
              children: [
                Text(
                  widget.asset == null ? 'Add asset' : 'Edit ${widget.asset!.row.tag}',
                  overflow: TextOverflow.ellipsis,
                  style: Theme.of(context).textTheme.headlineSmall,
                ),
                Wrap(
                  spacing: 8,
                  runSpacing: 8,
                  children: [
                    TextButton(onPressed: _saving ? null : _close, child: const Text('Cancel')),
                    FilledButton(onPressed: _saving ? null : _save, child: Text(widget.asset == null ? 'Add asset' : 'Save changes')),
                  ],
                ),
              ],
            ),
          ),
          Expanded(child: body),
        ],
      ),
    );
    return wide
        ? Dialog(
            child: ConstrainedBox(constraints: const BoxConstraints(maxWidth: 780, maxHeight: 820), child: content),
          )
        : Dialog.fullscreen(child: SafeArea(child: content));
  }
}
