import 'dart:async';

import 'package:flutter/material.dart' hide Page;
import 'package:flutter/services.dart';

import '../data/api.dart';
import '../data/models.dart';
import 'common.dart';
import 'side_bar.dart';
import 'theme.dart';

/// The pages fetched so far. Only pages scrolled into view are requested, so a list of any size opens quickly.
class RowList<T> extends ChangeNotifier {
  RowList({required this.fetch, required this.idOf});
  static const pageSize = 100;

  /// Pages count from 1. Called again for every reload, so it can read the current filter.
  final Future<Paged<T>> Function(int page, int pageSize) fetch;
  final String Function(T) idOf;
  final _rows = <int, T>{};
  final _asked = <int>{};
  final selected = <String, T>{};
  int? total;
  ApiError? error;

  /// The row the keyboard is on, and the one shown in the side panel.
  int cursor = 0;
  String? openId;
  int panelRun = 0;
  int _run = 0;
  bool _gone = false;

  T? at(int index) {
    final row = _rows[index];
    if (row == null) unawaited(_fetch(index ~/ pageSize));
    return row;
  }

  /// Starts again from the top, for a new search or filter.
  Future<void> restart() {
    cursor = 0;
    return reload(panel: false);
  }

  /// Also refreshes the side panel, since a row's own buttons can change what it shows. Turn [panel] off
  /// if the panel made the change, or if only the search or filter did.
  Future<void> reload({bool panel = true}) {
    _run++;
    if (panel) panelRun++;
    _rows.clear();
    _asked.clear();
    error = null;
    selected.clear();
    return _fetch(0);
  }

  Future<void> _fetch(int page) async {
    if (!_asked.add(page)) return;
    final run = _run;
    try {
      final found = await fetch(page + 1, pageSize);
      if (run != _run || _gone) return;
      total = found.total;
      for (final (i, row) in found.items.indexed) {
        _rows[page * pageSize + i] = row;
      }
    } on ApiError catch (e) {
      if (run != _run || _gone) return;
      error = e;
      _asked.remove(page);
    }
    notifyListeners();
  }

  void open(String? id) {
    openId = id;
    notifyListeners();
  }

  void moveTo(int index) {
    cursor = index;
    notifyListeners();
  }

  void toggle(T row) {
    if (selected.remove(idOf(row)) == null) selected[idOf(row)] = row;
    notifyListeners();
  }

  void selectLoaded(bool all) {
    selected.clear();
    if (all) selected.addAll({for (final r in _rows.values) idOf(r): r});
    notifyListeners();
  }

  @override
  void dispose() {
    _gone = true;
    super.dispose();
  }
}

/// [sort] is the server's name for the order, or null if the column cannot be sorted. Spare width goes to the [grow] column.
typedef TableColumn<T> = ({String title, String? sort, double width, bool grow, Widget Function(T) cell});

Widget plainCell(String? text, {Color? color}) => Text(
  text ?? '',
  overflow: TextOverflow.ellipsis,
  maxLines: 1,
  style: color == null ? null : TextStyle(color: color),
);

Widget tagCell(String tag) => Align(alignment: Alignment.centerLeft, child: TagLabel(tag));

/// Two lines for a phone: a tag or other mark with the main text, then details below.
class CompactRow extends StatelessWidget {
  const CompactRow({super.key, this.leading, this.tag, required this.title, required this.details, this.trailing});
  final String? tag;
  final String title;
  final List<Widget> details;
  final Widget? leading, trailing;

  @override
  Widget build(BuildContext context) => Row(
    children: [
      if (leading != null) ...[leading!, const SizedBox(width: 12)],
      Expanded(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                if (tag != null) ...[Flexible(child: TagLabel(tag!)), const SizedBox(width: 10)],
                Expanded(child: Text(title, overflow: TextOverflow.ellipsis)),
              ],
            ),
            const SizedBox(height: 5),
            DefaultTextStyle.merge(
              style: const TextStyle(fontSize: 13.5),
              child: Row(
                children: [
                  for (final (i, d) in details.indexed) ...[
                    if (i > 0) const SizedBox(width: 14),
                    if (i == details.length - 1) Expanded(child: d) else Flexible(child: d),
                  ],
                ],
              ),
            ),
          ],
        ),
      ),
      ?trailing,
    ],
  );
}

/// What a row opens: beside the list on a wide window, or on its own page.
typedef DetailBuilder = Widget Function(BuildContext context, String id, Future<void> Function() onChanged, VoidCallback onClose);

/// Opens a detail view on its own page. Returns true if anything was changed.
Future<bool> openDetail(BuildContext context, String id, DetailBuilder detail) async {
  var changed = false;
  await Navigator.push(
    context,
    MaterialPageRoute<void>(
      builder: (context) {
        final page = detail(context, id, () async => changed = true, () => Navigator.pop(context)), strip = sideStrip(context);
        // On an iPhone Duo, DetailFrame puts its buttons in the strip. The keyboard is only ever for a dialog above this page,
        // so they stay where they are.
        if (strip != null) {
          return Scaffold(
            resizeToAvoidBottomInset: false,
            body: SafeArea(left: !strip.left, right: strip.left, child: page),
          );
        }
        return Scaffold(
          body: SafeArea(
            child: Center(
              child: ConstrainedBox(constraints: const BoxConstraints(maxWidth: 760), child: page),
            ),
          ),
        );
      },
    ),
  );
  return changed;
}

const _panelAt = 1240.0;

/// Shows a row beside the list if there is room, otherwise on its own page.
Future<void> openRow<T>(BuildContext context, RowList<T> list, String id, DetailBuilder detail) async {
  if (MediaQuery.sizeOf(context).width >= _panelAt) return list.open(id);
  if (await openDetail(context, id, detail) && context.mounted) await list.reload();
}

/// The heading and buttons of a row's details. On an iPhone Duo the buttons are in the strip, in easy reach: at most Edit,
/// Actions and Close.
class DetailFrame extends StatelessWidget {
  const DetailFrame({
    super.key,
    required this.heading,
    required this.onClose,
    required this.children,
    this.action,
    this.onEdit,
    this.actions = const [],
  });
  final Widget heading;
  final Widget? action;
  final VoidCallback onClose;
  final VoidCallback? onEdit;

  /// Listed under Actions on an iPhone Duo. Elsewhere, show them with [ActionButtons] among the [children].
  final List<RecordAction> actions;
  final List<Widget> children;

  @override
  Widget build(BuildContext context) {
    final strip = sideStrip(context);
    final page = Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 14, 8, 6),
          child: Row(
            children: [
              Expanded(
                child: Align(alignment: Alignment.centerLeft, child: heading),
              ),
              ?action,
              if (strip == null) ...[
                if (onEdit != null)
                  TextButton.icon(onPressed: onEdit, icon: const Icon(Icons.edit_outlined, size: 18), label: const Text('Edit')),
                IconButton(tooltip: 'Close', onPressed: onClose, icon: const Icon(Icons.close)),
              ],
            ],
          ),
        ),
        Expanded(
          child: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 24), children: children),
        ),
      ],
    );
    if (strip == null) return page;
    final buttons = SizedBox(
      width: strip.width,
      child: Material(
        color: Colors.transparent,
        child: Column(
          mainAxisAlignment: MainAxisAlignment.end,
          children: [
            if (onEdit != null) SideButton(Icons.edit_outlined, 'Edit', onEdit!),
            if (actions.isNotEmpty) SideButton(Icons.bolt_outlined, 'Actions', () => popOutActions(context, actions, left: strip.left)),
            SideButton(Icons.close, 'Close', onClose),
          ],
        ),
      ),
    );
    final beside = Expanded(
      child: MediaQuery.removePadding(
        context: context,
        removeLeft: strip.left,
        removeRight: !strip.left,
        child: Center(
          child: ConstrainedBox(constraints: const BoxConstraints(maxWidth: 760), child: page),
        ),
      ),
    );
    return Row(children: strip.left ? [buttons, beside] : [beside, buttons]);
  }
}

/// The same actions as ordinary buttons. Leave it out on an iPhone Duo, where [DetailFrame] lists them under Actions.
class ActionButtons extends StatelessWidget {
  const ActionButtons(this.actions, {super.key});
  final List<RecordAction> actions;

  @override
  Widget build(BuildContext context) => Wrap(
    spacing: 8,
    runSpacing: 8,
    children: [
      for (final a in actions)
        a.main ? FilledButton(onPressed: a.run, child: Text(a.name)) : OutlinedButton(onPressed: a.run, child: Text(a.name)),
    ],
  );
}

/// A label and its value, or nothing if there is no value.
class Fact extends StatelessWidget {
  const Fact(this.label, this.value, {super.key});
  final String label;
  final String? value;

  @override
  Widget build(BuildContext context) => value == null || value!.isEmpty
      ? const SizedBox.shrink()
      : Padding(
          padding: const EdgeInsets.symmetric(vertical: 4),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              SizedBox(
                width: 128,
                child: Text(label, style: const TextStyle(color: Palette.quiet)),
              ),
              Expanded(child: SelectableText(value!)),
            ],
          ),
        );
}

/// A page of several lists, one per tab. Give each [TablePage] inside no title.
class TabbedPage extends StatelessWidget {
  const TabbedPage({super.key, required this.title, required this.tabs});
  final String title;
  final List<(String, Widget)> tabs;

  @override
  Widget build(BuildContext context) => DefaultTabController(
    length: tabs.length,
    child: Page(
      title: title,
      child: Column(
        children: [
          TabBar(
            isScrollable: true,
            tabAlignment: TabAlignment.start,
            tabs: [for (final (name, _) in tabs) Tab(text: name)],
          ),
          Expanded(child: TabBarView(children: [for (final (_, view) in tabs) view])),
        ],
      ),
    ),
  );
}

/// A page that is one list: heading, search, filters, rows and a side panel.
class TablePage<T> extends StatefulWidget {
  const TablePage({
    super.key,
    this.title,
    required this.list,
    required this.columns,
    required this.compact,
    required this.nameOf,
    required this.detail,
    required this.search,
    required this.searchHint,
    required this.onSearch,
    required this.empty,
    this.onSubmit,
    this.actions = const [],
    this.filters = const [],
    this.sort,
    this.descending = false,
    this.onSort,
    this.selectable = false,
    this.leading,
    this.bar,
    this.onAdd,
    this.searchFirst = false,
  });

  /// Null inside a [TabbedPage], which has its own heading.
  final String? title;
  final String searchHint, empty;
  final RowList<T> list;
  final List<TableColumn<T>> columns;
  final Widget Function(T) compact;

  /// Read out by screen readers for the row's tick box.
  final String Function(T) nameOf;
  final DetailBuilder detail;
  final TextEditingController search;

  /// Called after a short pause in typing.
  final ValueChanged<String> onSearch;

  /// Called at once when Enter is pressed, which is also how a handheld scanner ends a code.
  final ValueChanged<String>? onSubmit;
  final List<Widget> actions, filters;
  final String? sort;
  final bool descending;
  final void Function(String sort, bool descending)? onSort;
  final bool selectable;
  final Widget? leading, bar;
  final VoidCallback? onAdd;

  /// Puts the keyboard in the search box when the page opens, ready for a scanner.
  final bool searchFirst;

  @override
  State<TablePage<T>> createState() => _TablePageState<T>();
}

class _TablePageState<T> extends State<TablePage<T>> {
  static const _rowHeight = 38.0;
  final _searchFocus = FocusNode(), _gridFocus = FocusNode();
  final _scroll = ScrollController(), _across = ScrollController();
  Timer? _wait;

  RowList<T> get _list => widget.list;

  @override
  void dispose() {
    _wait?.cancel();
    for (final c in <ChangeNotifier>[_searchFocus, _gridFocus, _scroll, _across]) {
      c.dispose();
    }
    super.dispose();
  }

  void _typed(String text) {
    _wait?.cancel();
    _wait = Timer(const Duration(milliseconds: 250), () => widget.onSearch(text.trim()));
  }

  void _submitted(String text) {
    if (widget.onSubmit == null) return _gridFocus.requestFocus();
    _wait?.cancel();
    widget.onSubmit!(text.trim());
  }

  Future<void> _open(T row) => openRow(context, _list, _list.idOf(row), widget.detail);

  void _move(int by) {
    final total = _list.total ?? 0;
    if (total == 0) return;
    _list.moveTo((_list.cursor + by).clamp(0, total - 1));
    final top = _list.cursor * _rowHeight, view = _scroll.position;
    if (top < view.pixels) _scroll.jumpTo(top);
    if (top + _rowHeight > view.pixels + view.viewportDimension) {
      _scroll.jumpTo((top + _rowHeight - view.viewportDimension).clamp(0, double.infinity));
    }
  }

  KeyEventResult _key(FocusNode _, KeyEvent event) {
    if (event is KeyUpEvent) return KeyEventResult.ignored;
    final page = _scroll.hasClients ? _scroll.position.viewportDimension ~/ _rowHeight : 10;
    switch (event.logicalKey) {
      case LogicalKeyboardKey.arrowDown:
        _move(1);
      case LogicalKeyboardKey.arrowUp:
        _move(-1);
      case LogicalKeyboardKey.pageDown:
        _move(page);
      case LogicalKeyboardKey.pageUp:
        _move(-page);
      case LogicalKeyboardKey.home:
        _move(-(_list.total ?? 0));
      case LogicalKeyboardKey.end:
        _move(_list.total ?? 0);
      case LogicalKeyboardKey.space when widget.selectable:
        if (_list.at(_list.cursor) case final row?) _list.toggle(row);
      case LogicalKeyboardKey.enter:
        if (_list.at(_list.cursor) case final row?) _open(row);
      case LogicalKeyboardKey.escape when _list.openId != null:
        _list.open(null);
      default:
        return KeyEventResult.ignored;
    }
    return KeyEventResult.handled;
  }

  @override
  Widget build(BuildContext context) => CallbackShortcuts(
    bindings: {
      shortcut(LogicalKeyboardKey.keyF): _searchFocus.requestFocus,
      if (widget.onAdd != null) shortcut(LogicalKeyboardKey.keyN): widget.onAdd!,
      shortcut(LogicalKeyboardKey.keyR): _list.reload,
    },
    child: ListenableBuilder(
      listenable: _list,
      builder: (context, _) => Row(
        children: [
          if (widget.leading != null) ...[SizedBox(width: 226, child: widget.leading), const VerticalDivider()],
          Expanded(
            child: widget.title == null
                ? Padding(padding: const EdgeInsets.only(top: 14), child: _content(_actions()))
                : Page(title: widget.title!, actions: _actions(), child: _content(const [])),
          ),
          if (_list.openId != null && MediaQuery.sizeOf(context).width >= _panelAt) ...[
            const VerticalDivider(),
            SizedBox(
              width: 430,
              child: KeyedSubtree(
                key: ValueKey((_list.openId, _list.panelRun)),
                child: widget.detail(context, _list.openId!, () => _list.reload(panel: false), () => _list.open(null)),
              ),
            ),
          ],
        ],
      ),
    ),
  );

  List<Widget> _actions() => [
    if (_list.total != null)
      Padding(
        padding: const EdgeInsets.symmetric(vertical: 10),
        child: Text('${_list.total} found', style: const TextStyle(color: Palette.quiet)),
      ),
    ...widget.actions,
  ];

  /// [extra] goes after the filters when there is no heading to hold it.
  Widget _content(List<Widget> extra) => Column(
    children: [
      Container(alignment: Alignment.centerLeft, padding: const EdgeInsets.fromLTRB(20, 0, 20, 12), child: _filters(extra)),
      ?widget.bar,
      const Divider(),
      Expanded(child: _body()),
    ],
  );

  Widget _filters(List<Widget> extra) {
    final search = TextField(
      controller: widget.search,
      focusNode: _searchFocus,
      autofocus: widget.searchFirst && isDesktop,
      onChanged: _typed,
      onSubmitted: _submitted,
      decoration: InputDecoration(hintText: widget.searchHint, prefixIcon: const Icon(Icons.search, size: 20)),
    );
    if (isWide(context)) {
      final buttons = [...widget.filters, ...extra];
      Widget wrap(List<Widget> children) =>
          Wrap(spacing: 8, runSpacing: 8, crossAxisAlignment: WrapCrossAlignment.center, children: children);
      if (isDesktop) return wrap([SizedBox(width: 340, child: search), ...buttons]);
      // With fingers, a button beside the search box is easily pressed by mistake.
      return Column(crossAxisAlignment: CrossAxisAlignment.start, spacing: 8, children: [search, if (buttons.isNotEmpty) wrap(buttons)]);
    }
    // One row that slides sideways, so the list keeps most of a phone's screen.
    return Column(
      children: [
        search,
        const SizedBox(height: 8),
        SingleChildScrollView(
          scrollDirection: Axis.horizontal,
          child: Row(spacing: 8, children: [...widget.filters, ...extra]),
        ),
      ],
    );
  }

  Widget _body() {
    if (_list.error != null) {
      return Center(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(_list.error!.message),
            const SizedBox(height: 12),
            OutlinedButton(onPressed: _list.reload, child: const Text('Try again')),
          ],
        ),
      );
    }
    final total = _list.total;
    if (total == null) return const Center(child: CircularProgressIndicator());
    if (total == 0) return Empty(widget.empty);
    return isWide(context) ? _grid(total) : _rows(total);
  }

  Widget _rows(int total) => RefreshIndicator(
    onRefresh: _list.reload,
    child: ListView.separated(
      itemCount: total,
      separatorBuilder: (_, _) => const Divider(),
      itemBuilder: (context, i) {
        final row = _list.at(i);
        if (row == null) return const SizedBox(height: 76);
        return ListTile(
          selected: _list.selected.containsKey(_list.idOf(row)),
          selectedTileColor: Palette.raised,
          onLongPress: widget.selectable ? () => _list.toggle(row) : null,
          onTap: () => _list.selected.isEmpty ? _open(row) : _list.toggle(row),
          title: widget.compact(row),
        );
      },
    ),
  );

  Widget _grid(int total) => LayoutBuilder(
    builder: (context, box) {
      final lead = widget.selectable ? 48.0 : 20.0;
      final needed = widget.columns.fold(lead, (sum, c) => sum + c.width), width = needed > box.maxWidth ? needed : box.maxWidth;
      double widthOf(TableColumn<T> c) => c.grow ? c.width + width - needed : c.width;
      return Scrollbar(
        controller: _across,
        child: SingleChildScrollView(
          controller: _across,
          scrollDirection: Axis.horizontal,
          child: SizedBox(
            width: width,
            child: Column(
              children: [
                Container(
                  height: 36,
                  color: Palette.panel,
                  child: Row(
                    children: [
                      SizedBox(
                        width: lead,
                        child: widget.selectable
                            ? Checkbox(
                                tristate: true,
                                value: _list.selected.isEmpty ? false : null,
                                onChanged: (_) => _list.selectLoaded(_list.selected.isEmpty),
                                semanticLabel: 'Select all loaded',
                              )
                            : null,
                      ),
                      for (final c in widget.columns) SizedBox(width: widthOf(c), child: _heading(c)),
                    ],
                  ),
                ),
                const Divider(),
                Expanded(
                  child: Focus(
                    focusNode: _gridFocus,
                    autofocus: !widget.searchFirst,
                    onKeyEvent: _key,
                    child: Scrollbar(
                      controller: _scroll,
                      notificationPredicate: (n) => n.depth == 0,
                      child: ListView.builder(
                        controller: _scroll,
                        itemExtent: _rowHeight,
                        itemCount: total,
                        itemBuilder: (context, i) {
                          final row = _list.at(i);
                          return row == null ? const SizedBox() : _line(i, row, lead, widthOf);
                        },
                      ),
                    ),
                  ),
                ),
              ],
            ),
          ),
        ),
      );
    },
  );

  Widget _line(int i, T row, double lead, double Function(TableColumn<T>) widthOf) {
    final id = _list.idOf(row), chosen = _list.selected.containsKey(id);
    return InkWell(
      canRequestFocus: false,
      onTap: () {
        _gridFocus.requestFocus();
        _list.moveTo(i);
        _open(row);
      },
      child: Container(
        decoration: BoxDecoration(
          color: id == _list.openId
              ? Palette.raised
              : chosen
              ? Palette.panel
              : null,
          border: Border(
            bottom: const BorderSide(color: Palette.panel),
            left: BorderSide(width: 3, color: i == _list.cursor ? Palette.label : Colors.transparent),
          ),
        ),
        child: Row(
          children: [
            SizedBox(
              width: lead - 3,
              child: widget.selectable
                  ? Checkbox(value: chosen, onChanged: (_) => _list.toggle(row), semanticLabel: 'Select ${widget.nameOf(row)}')
                  : null,
            ),
            for (final c in widget.columns)
              SizedBox(
                width: widthOf(c),
                child: Padding(padding: const EdgeInsets.only(right: 12), child: c.cell(row)),
              ),
          ],
        ),
      ),
    );
  }

  Widget _heading(TableColumn<T> c) {
    final active = c.sort != null && widget.sort == c.sort;
    final label = Row(
      children: [
        Flexible(
          child: Text(
            c.title,
            overflow: TextOverflow.ellipsis,
            style: TextStyle(color: active ? Palette.text : Palette.quiet, fontWeight: FontWeight.w600, fontSize: 13),
          ),
        ),
        if (active) Icon(widget.descending ? Icons.arrow_drop_down : Icons.arrow_drop_up, size: 18),
      ],
    );
    return c.sort == null
        ? label
        : InkWell(
            onTap: () => widget.onSort?.call(c.sort!, active && !widget.descending),
            child: SizedBox(height: 36, child: label),
          );
  }
}

/// A filter that shows its label, or the chosen value with a cross to clear it.
class PickFilter extends StatelessWidget {
  const PickFilter({super.key, required this.label, required this.choices, required this.value, required this.onChanged});
  final String label;
  final List<(String, String)> choices;
  final String? value;
  final ValueChanged<String?> onChanged;

  @override
  Widget build(BuildContext context) => InputChip(
    label: Text(choices.where((c) => c.$1 == value).firstOrNull?.$2 ?? label),
    selected: value != null,
    showCheckmark: false,
    onDeleted: value == null ? null : () => onChanged(null),
    onPressed: () => showDialog<void>(
      context: context,
      builder: (context) => SimpleDialog(
        title: Text(label),
        children: [
          if (choices.isEmpty) const Empty('None set up yet.'),
          for (final (id, name) in choices)
            SimpleDialogOption(
              onPressed: () {
                Navigator.pop(context);
                onChanged(id);
              },
              child: Text(name),
            ),
        ],
      ),
    ),
  );
}

/// Chips of which exactly one is chosen, such as open, overdue or all.
List<Widget> oneOf(List<(String, String)> choices, String value, ValueChanged<String> onChanged) => [
  for (final (id, label) in choices) ChoiceChip(label: Text(label), selected: id == value, onSelected: (_) => onChanged(id)),
];

/// A button small enough for a table row.
class RowButton extends StatelessWidget {
  const RowButton(this.label, this.onPressed, {super.key});
  final String label;
  final VoidCallback onPressed;

  @override
  Widget build(BuildContext context) => Align(
    alignment: Alignment.centerLeft,
    child: TextButton(
      style: TextButton.styleFrom(
        minimumSize: const Size(0, 30),
        padding: const EdgeInsets.symmetric(horizontal: 10),
        tapTargetSize: MaterialTapTargetSize.shrinkWrap,
        backgroundColor: Palette.raised,
      ),
      onPressed: onPressed,
      child: Text(label),
    ),
  );
}
