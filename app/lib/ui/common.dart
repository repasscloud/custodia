import 'dart:async';

import 'package:file_selector/file_selector.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart' hide Page;
import 'package:flutter/services.dart';

import '../data/api.dart';
import '../data/models.dart';
import '../data/session.dart';
import 'theme.dart';

class SessionScope extends InheritedNotifier<Session> {
  const SessionScope({super.key, required Session session, required super.child}) : super(notifier: session);
  static Session of(BuildContext context) => context.dependOnInheritedWidgetOfExactType<SessionScope>()!.notifier!;
  static Session read(BuildContext context) => context.getInheritedWidgetOfExactType<SessionScope>()!.notifier!;
}

extension SessionX on BuildContext {
  Session get session => SessionScope.read(this);
}

void say(BuildContext context, String message) => ScaffoldMessenger.of(context)
  ..hideCurrentSnackBar()
  ..showSnackBar(SnackBar(content: Text(message)));

/// Asks for one of a few choices.
Future<T?> pickOne<T>(BuildContext context, String title, List<(T, String)> choices) => showDialog<T>(
  context: context,
  builder: (dialog) => SimpleDialog(
    title: Text(title),
    children: [for (final (value, name) in choices) SimpleDialogOption(onPressed: () => Navigator.pop(dialog, value), child: Text(name))],
  ),
);

/// Runs an action, then says what happened. Returns false if it failed.
Future<bool> attempt(BuildContext context, Future<void> Function() action, {String? done}) async {
  try {
    await action();
    if (done != null && context.mounted) say(context, done);
    return true;
  } on ApiError catch (e) {
    if (context.mounted) say(context, e.message);
    return false;
  }
}

/// Loads once and shows progress, an error with a way forward, or the result.
class Loader<T> extends StatefulWidget {
  const Loader({super.key, required this.load, required this.builder});
  final Future<T> Function() load;
  final Widget Function(BuildContext context, T value, Future<void> Function() reload) builder;

  @override
  State<Loader<T>> createState() => _LoaderState<T>();
}

class _LoaderState<T> extends State<Loader<T>> {
  T? _value;
  ApiError? _error;
  bool _loaded = false;
  int _run = 0;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final run = ++_run;
    try {
      final value = await widget.load();
      if (mounted && run == _run) {
        setState(() {
          _value = value;
          _error = null;
          _loaded = true;
        });
      }
    } on ApiError catch (e) {
      if (!mounted || run != _run) return;
      if (_loaded) say(context, e.message); // keep what is already on screen
      setState(() => _error = e);
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_loaded) return widget.builder(context, _value as T, _load);
    if (_error == null) {
      return const Center(
        child: Padding(padding: EdgeInsets.all(32), child: CircularProgressIndicator()),
      );
    }
    return Center(
      child: Padding(
        padding: const EdgeInsets.all(24),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(_error!.message, textAlign: TextAlign.center),
            const SizedBox(height: 12),
            OutlinedButton(
              onPressed: () {
                setState(() => _error = null);
                _load();
              },
              child: const Text('Try again'),
            ),
          ],
        ),
      ),
    );
  }
}

class Panel extends StatelessWidget {
  const Panel({super.key, this.title, this.action, required this.child, this.padding = const EdgeInsets.all(16)});
  final String? title;
  final Widget? action;
  final Widget child;
  final EdgeInsets padding;

  @override
  Widget build(BuildContext context) => Card(
    child: Padding(
      padding: padding,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        mainAxisSize: MainAxisSize.min,
        children: [
          if (title != null) ...[
            Row(
              children: [
                Expanded(child: Text(title!, style: Theme.of(context).textTheme.titleMedium)),
                ?action,
              ],
            ),
            const SizedBox(height: 12),
          ],
          child,
        ],
      ),
    ),
  );
}

/// Page heading and actions above scrolling content.
class Page extends StatelessWidget {
  const Page({super.key, required this.title, this.actions = const [], required this.child});
  final String title;
  final List<Widget> actions;
  final Widget child;

  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: [
      Padding(
        padding: const EdgeInsets.fromLTRB(20, 18, 20, 12),
        child: Wrap(
          spacing: 10,
          runSpacing: 10,
          alignment: WrapAlignment.spaceBetween,
          crossAxisAlignment: WrapCrossAlignment.center,
          children: [
            Text(title, style: Theme.of(context).textTheme.headlineSmall),
            Wrap(spacing: 8, runSpacing: 8, children: actions),
          ],
        ),
      ),
      Expanded(child: child),
    ],
  );
}

class Empty extends StatelessWidget {
  const Empty(this.message, {super.key});
  final String message;
  @override
  Widget build(BuildContext context) => Center(
    child: Padding(
      padding: const EdgeInsets.all(32),
      child: Text(
        message,
        textAlign: TextAlign.center,
        style: const TextStyle(color: Palette.quiet),
      ),
    ),
  );
}

/// "12 Mar 2026" from an ISO date or time. Times are shown in the device's zone.
String showDate(String? iso, {bool time = false}) {
  if (iso == null) return '';
  const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  final parsed = DateTime.tryParse(iso);
  if (parsed == null) return iso;
  final d = iso.length > 10 ? parsed.toLocal() : parsed;
  final date = '${d.day} ${months[d.month - 1]} ${d.year}';
  return time ? '$date, ${'${d.hour}'.padLeft(2, '0')}:${'${d.minute}'.padLeft(2, '0')}' : date;
}

String isoDate(DateTime d) => '${d.year.toString().padLeft(4, '0')}-${'${d.month}'.padLeft(2, '0')}-${'${d.day}'.padLeft(2, '0')}';

/// "OutOfService" to "Out of service".
String words(String code) {
  final spaced = code.replaceAllMapped(RegExp('(?<=[a-z])([A-Z])'), (m) => ' ${m[1]!.toLowerCase()}').replaceAll('_', ' ');
  return spaced.isEmpty ? spaced : spaced[0].toUpperCase() + spaced.substring(1);
}

/// Opens a picker. It takes the focus first: when a dialog closes, Flutter gives the focus back to whatever had it, and
/// a text field would scroll the form to itself and open the keyboard again.
class PickerTap extends StatefulWidget {
  const PickerTap({super.key, required this.onTap, required this.child});
  final VoidCallback onTap;
  final Widget child;
  @override
  State<PickerTap> createState() => _PickerTapState();
}

class _PickerTapState extends State<PickerTap> {
  final _focus = FocusNode();

  @override
  void dispose() {
    _focus.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => InkWell(
    focusNode: _focus,
    onTap: () {
      _focus.requestFocus();
      widget.onTap();
    },
    child: widget.child,
  );
}

class DateField extends StatelessWidget {
  const DateField({super.key, required this.label, required this.value, required this.onChanged, this.required = false});
  final String label;
  final String? value;
  final ValueChanged<String?> onChanged;
  final bool required;

  @override
  Widget build(BuildContext context) => FormField<String>(
    validator: (_) => required && value == null ? '$label is required' : null,
    builder: (state) => PickerTap(
      onTap: () async {
        final picked = await showDatePicker(
          context: context,
          initialDate: DateTime.tryParse(value ?? '') ?? DateTime.now(),
          firstDate: DateTime(1950),
          lastDate: DateTime(2100),
        );
        if (picked != null) onChanged(isoDate(picked));
      },
      child: InputDecorator(
        isEmpty: value == null,
        decoration: InputDecoration(
          labelText: label,
          errorText: state.errorText,
          suffixIcon: value == null || required
              ? const Icon(Icons.calendar_today, size: 18)
              : IconButton(tooltip: 'Clear', icon: const Icon(Icons.close, size: 18), onPressed: () => onChanged(null)),
        ),
        child: Text(showDate(value)),
      ),
    ),
  );
}

/// A searchable choice from a list already on the device. Null means none.
class ChoiceField extends StatelessWidget {
  const ChoiceField({
    super.key,
    required this.label,
    required this.value,
    required this.choices,
    required this.onChanged,
    this.required = false,
  });
  final String label;
  final String? value;
  final List<(String, String)> choices;
  final ValueChanged<String?> onChanged;
  final bool required;

  @override
  Widget build(BuildContext context) {
    final current = choices.where((c) => c.$1 == value).firstOrNull?.$2;
    return FormField<String>(
      validator: (_) => required && value == null ? 'Choose a ${label.toLowerCase()}' : null,
      builder: (state) => PickerTap(
        onTap: () async {
          final picked = await showDialog<(String?,)>(
            context: context,
            builder: (_) => _ChoiceDialog(label: label, choices: choices, allowNone: !required),
          );
          if (picked != null) onChanged(picked.$1);
        },
        child: InputDecorator(
          isEmpty: current == null,
          decoration: InputDecoration(labelText: label, errorText: state.errorText, suffixIcon: const Icon(Icons.expand_more, size: 20)),
          child: Text(current ?? '', overflow: TextOverflow.ellipsis),
        ),
      ),
    );
  }
}

class _ChoiceDialog extends StatefulWidget {
  const _ChoiceDialog({required this.label, required this.choices, required this.allowNone});
  final String label;
  final List<(String, String)> choices;
  final bool allowNone;
  @override
  State<_ChoiceDialog> createState() => _ChoiceDialogState();
}

class _ChoiceDialogState extends State<_ChoiceDialog> {
  String _search = '';
  @override
  Widget build(BuildContext context) {
    final found = [
      for (final c in widget.choices)
        if (c.$2.toLowerCase().contains(_search.toLowerCase())) c,
    ];
    return AlertDialog(
      title: Text(widget.label),
      content: SizedBox(
        width: 420,
        height: 420,
        child: Column(
          children: [
            TextField(
              autofocus: isDesktop, // on a phone the keyboard would cover the list
              decoration: const InputDecoration(hintText: 'Search', prefixIcon: Icon(Icons.search)),
              onChanged: (v) => setState(() => _search = v),
              onSubmitted: (_) => found.length == 1 ? Navigator.pop(context, (found.single.$1,)) : null,
            ),
            const SizedBox(height: 8),
            Expanded(
              child: found.isEmpty
                  ? const Empty('Nothing matches.')
                  : ListView.builder(
                      itemCount: found.length,
                      itemBuilder: (_, i) =>
                          ListTile(dense: true, title: Text(found[i].$2), onTap: () => Navigator.pop(context, (found[i].$1,))),
                    ),
            ),
          ],
        ),
      ),
      actions: [
        if (widget.allowNone) TextButton(onPressed: () => Navigator.pop(context, (null,)), child: const Text('None')),
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
      ],
    );
  }
}

List<(String, String)> nodeChoices(List<Node> nodes) => [
  for (final n in nodes)
    if (n.isActive) (n.id, Lookups.path(nodes, n.id)),
]..sort((a, b) => a.$2.toLowerCase().compareTo(b.$2.toLowerCase()));

/// People are searched on the server, because there may be tens of thousands.
/// [leavers] also finds people who are no longer active, who may still hold assets.
Future<Person?> pickPerson(BuildContext context, {bool leavers = false}) =>
    showDialog<Person>(context: context, builder: (_) => _PersonDialog(leavers));

class _PersonDialog extends StatefulWidget {
  const _PersonDialog(this.leavers);
  final bool leavers;
  @override
  State<_PersonDialog> createState() => _PersonDialogState();
}

class _PersonDialogState extends State<_PersonDialog> {
  List<Person> _found = [];
  Timer? _wait;
  int _run = 0;

  @override
  void initState() {
    super.initState();
    _search('');
  }

  Future<void> _search(String text) async {
    final run = ++_run;
    await attempt(context, () async {
      final page = Paged.of(
        await context.session.api.get('/api/people', {'search': text, 'includeInactive': widget.leavers, 'pageSize': 50}),
        Person.new,
      );
      if (mounted && run == _run) setState(() => _found = page.items);
    });
  }

  @override
  void dispose() {
    _wait?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Choose a person'),
    content: SizedBox(
      width: 420,
      height: 420,
      child: Column(
        children: [
          TextField(
            autofocus: true,
            decoration: const InputDecoration(hintText: 'Name, email or ID', prefixIcon: Icon(Icons.search)),
            onChanged: (v) {
              _wait?.cancel();
              _wait = Timer(const Duration(milliseconds: 250), () => _search(v));
            },
          ),
          const SizedBox(height: 8),
          Expanded(
            child: _found.isEmpty
                ? const Empty('No one matches.')
                : ListView(
                    children: [
                      for (final p in _found)
                        ListTile(
                          dense: true,
                          title: Text(p.name),
                          subtitle: Text([p.email ?? p.externalId, if (!p.isActive) 'inactive'].nonNulls.join(', ')),
                          onTap: () => Navigator.pop(context, p),
                        ),
                    ],
                  ),
          ),
        ],
      ),
    ),
    actions: [TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel'))],
  );
}

Future<bool> confirm(BuildContext context, String title, String detail, String action, {String no = 'Cancel'}) async =>
    await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: Text(title),
        scrollable: true,
        content: SizedBox(width: 400, child: Text(detail)),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: Text(no)),
          FilledButton(onPressed: () => Navigator.pop(context, true), child: Text(action)),
        ],
      ),
    ) ??
    false;

/// One input in a [FormDialog]. Keys are the server's field names, so its errors land beside the right input.
class Ask {
  const Ask.text(this.key, this.label, {this.initial, this.required = false, this.lines = 1, this.secret = false, this.when})
    : kind = 'text',
      choices = const [];
  const Ask.number(this.key, this.label, {this.initial, this.required = false, this.when})
    : kind = 'number',
      choices = const [],
      lines = 1,
      secret = false;
  const Ask.date(this.key, this.label, {this.initial, this.required = false, this.when})
    : kind = 'date',
      choices = const [],
      lines = 1,
      secret = false;
  const Ask.choice(this.key, this.label, this.choices, {this.initial, this.required = false, this.when})
    : kind = 'choice',
      lines = 1,
      secret = false;
  const Ask.yes(this.key, this.label, {this.initial = false, this.when})
    : kind = 'yes',
      choices = const [],
      required = false,
      lines = 1,
      secret = false;
  final String key, label, kind;
  final Object? initial;
  final bool required, secret;
  final int lines;
  final List<(String, String)> choices;

  /// Shows this only for some answers above it. While hidden it is not saved. Several may share a key, and each keeps its own text.
  final bool Function(Json above)? when;
}

/// Asks, then saves. It stays open with the typed values if the server refuses. Returns true once saved.
Future<bool> askAndSave(
  BuildContext context, {
  required String title,
  required List<Ask> asks,
  required String action,
  required Future<void> Function(Json values) save,
}) async =>
    await showDialog<bool>(
      context: context,
      barrierDismissible: false,
      builder: (_) => FormDialog(title: title, asks: asks, action: action, save: save),
    ) ??
    false;

class FormDialog extends StatefulWidget {
  const FormDialog({super.key, required this.title, required this.asks, required this.action, required this.save});
  final String title, action;
  final List<Ask> asks;
  final Future<void> Function(Json values) save;
  @override
  State<FormDialog> createState() => _FormDialogState();
}

class _FormDialogState extends State<FormDialog> {
  final _form = GlobalKey<FormState>();
  late final _values = {for (final a in widget.asks) a: a.initial};
  ApiError? _error;
  bool _saving = false;

  /// The questions that apply now, and their answers.
  (List<Ask>, Json) get _shown {
    final (asks, answers) = (<Ask>[], <String, dynamic>{});
    for (final a in widget.asks) {
      if (a.when?.call(answers) ?? true) {
        asks.add(a);
        answers[a.key] = _values[a];
      }
    }
    return (asks, answers);
  }

  Future<void> _save() async {
    if (_saving || !_form.currentState!.validate()) return;
    setState(() {
      _saving = true;
      _error = null;
    });
    try {
      await widget.save(_shown.$2);
      if (mounted) Navigator.pop(context, true);
    } on ApiError catch (e) {
      if (mounted) {
        setState(() {
          _saving = false;
          _error = e;
        });
      }
    }
  }

  String? _errorFor(Ask ask) =>
      _error?.field != null && _error!.field!.replaceAll(' ', '').toLowerCase() == ask.key.toLowerCase() ? _error!.message : null;

  Widget _input(Ask a) => switch (a.kind) {
    'yes' => SwitchListTile(
      contentPadding: EdgeInsets.zero,
      title: Text(a.label),
      value: _values[a] == true,
      onChanged: (v) => setState(() => _values[a] = v),
    ),
    'date' => DateField(
      label: a.label,
      value: _values[a] as String?,
      required: a.required,
      onChanged: (v) => setState(() => _values[a] = v),
    ),
    'choice' => ChoiceField(
      label: a.label,
      value: _values[a] as String?,
      choices: a.choices,
      required: a.required,
      onChanged: (v) => setState(() => _values[a] = v),
    ),
    _ => TextFormField(
      initialValue: _values[a]?.toString(), // not a.initial: a hidden question may come back
      obscureText: a.secret,
      maxLines: a.lines,
      autofocus: a == widget.asks.first,
      decoration: InputDecoration(labelText: a.label, errorText: _errorFor(a)),
      keyboardType: a.kind == 'number' ? const TextInputType.numberWithOptions(decimal: true) : null,
      onChanged: (v) => _values[a] = v.trim().isEmpty
          ? null
          : a.kind == 'number'
          ? num.tryParse(v.trim())
          : a.secret
          ? v
          : v.trim(),
      onFieldSubmitted: a.lines == 1 ? (_) => _save() : null,
      validator: (v) => a.required && (v ?? '').trim().isEmpty
          ? '${a.label} is required'
          : a.kind == 'number' && (v ?? '').trim().isNotEmpty && num.tryParse(v!.trim()) == null
          ? 'Enter a number'
          : null,
    ),
  };

  @override
  Widget build(BuildContext context) {
    final asks = _shown.$1;
    final shownAbove = _error != null && !asks.any((a) => (a.kind == 'text' || a.kind == 'number') && _errorFor(a) != null);
    return AlertDialog(
      title: Text(widget.title),
      content: SizedBox(
        width: 440,
        child: Form(
          key: _form,
          child: SingleChildScrollView(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                if (shownAbove)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 12),
                    child: Text(_error!.message, style: const TextStyle(color: Palette.bad)),
                  ),
                for (final a in asks) Padding(key: ObjectKey(a), padding: const EdgeInsets.symmetric(vertical: 7), child: _input(a)),
              ],
            ),
          ),
        ),
      ),
      actions: [
        TextButton(onPressed: _saving ? null : () => Navigator.pop(context, false), child: const Text('Cancel')),
        FilledButton(onPressed: _saving ? null : _save, child: Text(widget.action)),
      ],
    );
  }
}

/// Saves a file where the user chooses. Phones have no such dialog, so callers offer this on computers only.
Future<void> saveFile(BuildContext context, String name, Uint8List bytes) async {
  final place = await getSaveLocation(suggestedName: name);
  if (place == null) return;
  try {
    await XFile.fromData(bytes, name: name).saveTo(place.path);
    if (context.mounted) say(context, 'Saved $name');
  } on Exception {
    if (context.mounted) say(context, 'The file could not be saved there. Choose another folder.');
  }
}

TargetPlatform get platform => defaultTargetPlatform;
bool get isDesktop => const {TargetPlatform.macOS, TargetPlatform.windows, TargetPlatform.linux}.contains(platform);

/// Command on a Mac, Control elsewhere.
SingleActivator shortcut(LogicalKeyboardKey key) =>
    platform == TargetPlatform.macOS ? SingleActivator(key, meta: true) : SingleActivator(key, control: true);

/// A number with its name, coloured when it needs attention.
class Figure extends StatelessWidget {
  const Figure(this.label, this.value, [this.alert, Key? key]) : super(key: key);
  final String label;
  final int value;
  final Color? alert;
  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.start,
    children: [
      Text(
        '$value',
        style: Theme.of(context).textTheme.headlineMedium?.copyWith(fontWeight: FontWeight.w600, color: value > 0 ? alert : null),
      ),
      Text(label, style: const TextStyle(color: Palette.quiet)),
    ],
  );
}

class ProgressBar extends StatelessWidget {
  const ProgressBar(this.value, this.color, {super.key});
  final num value;
  final Color color;
  @override
  Widget build(BuildContext context) => ClipRRect(
    borderRadius: BorderRadius.circular(3),
    child: LinearProgressIndicator(value: value.clamp(0, 1).toDouble(), minHeight: 8, color: color, backgroundColor: Palette.raised),
  );
}
