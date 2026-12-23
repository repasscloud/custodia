import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import '../data/models.dart';
import 'asset_detail.dart';
import 'common.dart';
import 'scan.dart';
import 'table.dart';
import 'theme.dart';

const conditions = [('New', 'New'), ('Good', 'Good'), ('Fair', 'Fair'), ('Poor', 'Poor'), ('Broken', 'Broken')];

Future<bool> returnLoan(BuildContext context, Loan loan) => askAndSave(
  context,
  title: 'Return ${loan.assetTag}',
  action: 'Return',
  asks: [
    Ask.choice('locationId', 'Location', nodeChoices(context.session.lookups.locations)),
    const Ask.choice('condition', 'Condition', conditions),
    const Ask.text('note', 'Note'),
  ],
  save: (v) => context.session.api.post('/api/loans/${loan.id}/return', v, loan.version),
);

Future<bool> _handOver(BuildContext context, Loan loan) =>
    attempt(context, () => context.session.api.post('/api/loans/${loan.id}/lend', null, loan.version), done: 'Lent to ${loan.person}');

class _LoanState extends StatelessWidget {
  const _LoanState(this.loan);
  final Loan loan;
  @override
  Widget build(BuildContext context) => plainCell(
    loan.isOverdue ? 'Overdue' : words(loan.status),
    color: loan.isOverdue
        ? Palette.bad
        : loan.status == 'Reserved'
        ? Palette.wait
        : null,
  );
}

class LoansPage extends StatefulWidget {
  const LoansPage({super.key});
  @override
  State<LoansPage> createState() => _LoansPageState();
}

class _LoansPageState extends State<LoansPage> {
  static const _shows = [
    ('open', 'Open'),
    ('onloan', 'On loan'),
    ('overdue', 'Overdue'),
    ('duesoon', 'Due in 7 days'),
    ('reserved', 'Reserved'),
    ('returned', 'Returned'),
    ('all', 'All'),
  ];
  String _show = 'open', _text = '', _sort = 'due';
  bool _descending = false;
  final _search = TextEditingController();
  late final RowList<Loan> _list = RowList(
    fetch: (page, size) async => Paged.of(
      await context.session.api.get('/api/loans', {
        'show': _show,
        'search': _text,
        'sort': _sort,
        'descending': _descending,
        'page': page,
        'pageSize': size,
      }),
      Loan.new,
    ),
    idOf: (l) => l.id,
  )..reload();

  @override
  void dispose() {
    _list.dispose();
    _search.dispose();
    super.dispose();
  }

  void _change(VoidCallback change) {
    setState(change);
    _list.restart();
  }

  Future<void> _then(Future<bool> done) async {
    if (await done && mounted) await _list.reload();
  }

  /// Enter, or a scanner. A code for an asset that is on loan opens that loan. Anything else is an ordinary search.
  Future<void> _submitted(String text) async {
    if (text.isEmpty) return _change(() => _text = '');
    final api = context.session.api;
    try {
      final found = await context.session.assets.scan(text);
      if (!mounted) return;
      if (found.assets.length == 1) {
        final asset = found.assets.single;
        final loans = Paged.of(await api.get('/api/loans', {'show': 'onloan', 'assetId': asset.id}), Loan.new);
        if (!mounted) return;
        if (loans.items.length == 1) {
          _search.clear();
          _change(() => _text = '');
          return await openRow(context, _list, loans.items.single.id, loanDetail);
        }
        say(context, '${asset.tag} is not on loan.');
        _search.text = asset.tag;
        return _change(() => _text = asset.tag);
      }
    } on ApiError catch (e) {
      if (mounted) say(context, e.message);
    }
    if (mounted) _change(() => _text = text);
  }

  Widget? _next(Loan loan) => !context.session.can('assets.assign')
      ? null
      : switch (loan.status) {
          'OnLoan' => RowButton('Return', () => _then(returnLoan(context, loan))),
          'Reserved' => RowButton('Hand over', () => _then(_handOver(context, loan))),
          _ => null,
        };

  @override
  Widget build(BuildContext context) => TablePage<Loan>(
    title: 'Loans',
    list: _list,
    columns: [
      (title: 'Tag', sort: 'tag', width: 118, grow: false, cell: (l) => tagCell(l.assetTag)),
      (title: 'Asset', sort: 'name', width: 180, grow: true, cell: (l) => plainCell(l.assetName)),
      (title: 'Person', sort: 'person', width: 170, grow: false, cell: (l) => plainCell(l.person)),
      (title: 'From', sort: 'from', width: 106, grow: false, cell: (l) => plainCell(showDate(l.from))),
      (
        title: 'Due back',
        sort: 'due',
        width: 106,
        grow: false,
        cell: (l) => plainCell(showDate(l.due), color: l.isOverdue ? Palette.bad : null),
      ),
      (title: 'Status', sort: null, width: 100, grow: false, cell: _LoanState.new),
      (title: '', sort: null, width: 112, grow: false, cell: (l) => _next(l) ?? const SizedBox.shrink()),
    ],
    compact: (l) => CompactRow(
      tag: l.assetTag,
      title: l.assetName,
      details: [
        _LoanState(l),
        Text('${l.person}, due ${showDate(l.due)}', overflow: TextOverflow.ellipsis),
      ],
      trailing: _next(l),
    ),
    nameOf: (l) => l.assetTag,
    detail: loanDetail,
    search: _search,
    searchHint: 'Scan or type a tag, asset, person, email or ID',
    searchFirst: true,
    onSearch: (text) => _change(() => _text = text),
    onSubmit: _submitted,
    empty: 'No loans match. Clear the search, or choose All.',
    sort: _sort,
    descending: _descending,
    onSort: (sort, descending) => _change(() {
      _sort = sort;
      _descending = descending;
    }),
    filters: oneOf(_shows, _show, (v) => _change(() => _show = v)),
    actions: [
      if (context.session.can('assets.assign'))
        FilledButton(onPressed: () => _then(_reserve(context)), child: const Text('Lend or reserve')),
    ],
  );

  Future<bool> _reserve(BuildContext context) async {
    final asset = await findAsset(context, 'Which asset?');
    if (asset == null || !context.mounted) return false;
    final person = await pickPerson(context);
    if (person == null || !context.mounted) return false;
    return askAndSave(
      context,
      title: '${asset.tag} for ${person.name}',
      action: 'Save',
      asks: [
        Ask.yes('lendNow', 'Hand it over now', initial: asset.custodianId == null),
        const Ask.date('from', 'From (for a reservation)'),
        const Ask.date('due', 'Due back', required: true),
        const Ask.text('note', 'Note'),
      ],
      save: (v) => context.session.api.post('/api/loans', {
        ...v,
        if (v['lendNow'] == true) 'from': null,
        'assetId': asset.id,
        'personId': person.id,
      }),
    );
  }
}

Widget loanDetail(BuildContext context, String id, Future<void> Function() onChanged, VoidCallback onClose) => Loader(
  load: () async => Loan(await context.session.api.get('/api/loans/$id')),
  builder: (context, loan, reload) {
    final session = context.session, api = session.api;
    Future<void> then(Future<bool> done) async {
      if (!await done) return;
      await reload();
      await onChanged();
    }

    final active = loan.status == 'Reserved' || loan.status == 'OnLoan';
    return DetailFrame(
      heading: TagLabel(loan.assetTag, large: true),
      onClose: onClose,
      children: [
        Text(loan.assetName, style: Theme.of(context).textTheme.headlineSmall),
        const SizedBox(height: 8),
        _LoanState(loan),
        const SizedBox(height: 14),
        Wrap(
          spacing: 8,
          runSpacing: 8,
          children: [
            if (session.can('assets.assign') && active) ...[
              if (loan.status == 'OnLoan') ...[
                FilledButton(autofocus: true, onPressed: () => then(returnLoan(context, loan)), child: const Text('Return')),
                if (loan.confirmedAt == null)
                  OutlinedButton(
                    onPressed: () => then(
                      attempt(context, () => api.post('/api/loans/${loan.id}/confirm', null, loan.version), done: 'Receipt recorded'),
                    ),
                    child: const Text('Confirm receipt'),
                  ),
              ] else
                FilledButton(onPressed: () => then(_handOver(context, loan)), child: const Text('Hand over')),
              OutlinedButton(
                onPressed: () => then(
                  askAndSave(
                    context,
                    title: 'Change the due date',
                    action: 'Change date',
                    asks: [Ask.date('due', 'Due back', initial: loan.due, required: true)],
                    save: (v) => api.post('/api/loans/${loan.id}/extend', v, loan.version),
                  ),
                ),
                child: const Text('Change date'),
              ),
              if (loan.status == 'Reserved')
                OutlinedButton(
                  onPressed: () => then(
                    attempt(context, () => api.post('/api/loans/${loan.id}/cancel', null, loan.version), done: 'Reservation cancelled'),
                  ),
                  child: const Text('Cancel reservation'),
                ),
            ],
            OutlinedButton(
              onPressed: () async {
                if (await openAsset(context, loan.assetId)) {
                  await reload();
                  await onChanged();
                }
              },
              child: const Text('Open asset'),
            ),
          ],
        ),
        const SizedBox(height: 16),
        Panel(
          child: Column(
            children: [
              Fact('Person', loan.person),
              Fact('From', showDate(loan.from)),
              Fact('Due back', showDate(loan.due)),
              Fact('Handed over', showDate(loan.lentAt, time: true)),
              Fact('Receipt confirmed', showDate(loan.confirmedAt, time: true)),
              Fact('Returned', showDate(loan.returnedAt, time: true)),
              Fact('Note', loan.note),
            ],
          ),
        ),
      ],
    );
  },
);

/// Finds one asset by scanning a label, or typing a tag or serial number.
Future<AssetRow?> findAsset(BuildContext context, String title) =>
    showDialog<AssetRow>(context: context, builder: (_) => _FindAsset(title));

class _FindAsset extends StatefulWidget {
  const _FindAsset(this.title);
  final String title;
  @override
  State<_FindAsset> createState() => _FindAssetState();
}

class _FindAssetState extends State<_FindAsset> {
  String? _problem;

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: Text(widget.title),
    content: SizedBox(
      width: 400,
      child: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            ScanInput(
              onCode: (code) => attempt(context, () async {
                final found = await context.session.assets.scan(code);
                if (!context.mounted) return;
                if (found.assets.isEmpty) return setState(() => _problem = 'No asset matches "$code".');
                final asset = found.assets.length == 1 ? found.assets.single : await chooseAsset(context, found.assets);
                if (asset != null && context.mounted) Navigator.pop(context, asset);
              }),
            ),
            if (_problem != null)
              Padding(
                padding: const EdgeInsets.only(top: 10),
                child: Text(_problem!, style: const TextStyle(color: Palette.wait)),
              ),
          ],
        ),
      ),
    ),
    actions: [TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel'))],
  );
}
