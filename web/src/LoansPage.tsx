import { useState } from 'react';
import { api, query, type Asset, type Loan, type Lookups, type Page, type Person } from './api';
import { Link, useLoad, type Go } from './App';
import { Choice, conditions, showDate } from './AssetsPage';
import { AssetPicker, Failure, Headings, Pager, PersonPicker, RecordForm, useFilter } from './parts';

const size = 50;
const shows = [['open', 'Open'], ['onloan', 'On loan'], ['overdue', 'Overdue'], ['duesoon', 'Due in 7 days'], ['reserved', 'Reserved'], ['returned', 'Returned'], ['all', 'All']] as const;
type Doing = { lend: Asset | undefined } | { giveBack: Loan } | { handOver: Loan } | { move: Loan } | { cancel: Loan } | { confirm: Loan };
type Act = (what: Doing) => void;

const states: Record<string, string> = { OnLoan: 'On loan' };
const State = ({ loan }: { loan: Loan }) => (loan.isOverdue ? <strong className="bad">Overdue</strong> : <>{states[loan.status] ?? loan.status}</>);

export function LoansPage({ lookups, canAssign, go }: { lookups: Lookups; canAssign: boolean; go: Go }) {
  const [doing, setDoing] = useState<Doing>();
  const { filter, set, typed, setTyped, page } = useFilter('/loans');
  const { search, sort, descending } = filter;
  const url = query('/api/loans', { show: filter.show ?? 'open', search, sort, descending, page, pageSize: size });
  const { data, error, loading, reload } = useLoad(url, () => api<Page<Loan>>(url));
  if (doing) return <Do what={doing} lookups={lookups} close={(saved) => { setDoing(undefined); if (saved) void reload(); }} />;
  return (
    <>
      <div className="row"><h1>Loans</h1>{canAssign && <button className="main" onClick={() => setDoing({ lend: undefined })}>Lend or reserve</button>}</div>
      <div className="filters">
        <label className="wide">Search<input type="search" value={typed} placeholder="Tag, asset, person, email or ID" onChange={(e) => setTyped(e.target.value)} /></label>
        <label>Show<select value={filter.show ?? 'open'} onChange={(e) => set({ show: e.target.value })}>{shows.map(([value, name]) => <option key={value} value={value}>{name}</option>)}</select></label>
      </div>
      <Failure error={error} retry={reload} />
      <p className="quiet" aria-live="polite">{data ? `${data.total} found` : loading && !error ? 'Loading…' : ''}</p>
      {data && data.total > 0 && (
        <div className="scroll"><table aria-busy={loading}>
          <thead><tr><Headings filter={filter} set={set} usual="due" columns={[['Tag', 'tag'], ['Asset', 'name'], ['Person', 'person'], ['From', 'from'], ['Due back', 'due'], ['State', ''], ['Returned', ''], ['Note', '']]} />{canAssign && <th>Change</th>}</tr></thead>
          <tbody>{data.items.map((l) => (
            <tr key={l.id}><td><Link to={`/a/${l.assetId}`} go={go} className="tag">{l.assetTag}</Link></td><td>{l.assetName}</td><td>{l.person}</td><td>{showDate(l.from)}</td><td>{showDate(l.due)}</td>
              <td><State loan={l} /></td><td>{showDate(l.returnedAt)}</td><td title={l.note}>{l.note}</td>{canAssign && <td><Buttons loan={l} act={setDoing} /></td>}</tr>))}</tbody>
        </table></div>
      )}
      {data?.total === 0 && <p>No loans match. Clear the search, or show all.</p>}
      {data && <Pager page={page} total={data.total} size={size} set={set} />}
    </>
  );
}

function Buttons({ loan, act }: { loan: Loan; act: Act }) {
  const button = (name: string, what: Doing) => <button aria-label={`${name}: ${loan.assetTag}, ${loan.person}`} onClick={() => act(what)}>{name}</button>;
  if (loan.status === 'OnLoan') return <>{button('Return', { giveBack: loan })} {button('Change date', { move: loan })} {!loan.confirmedAt && button('Confirm receipt', { confirm: loan })}</>;
  if (loan.status === 'Reserved') return <>{button('Hand over', { handOver: loan })} {button('Change date', { move: loan })} {button('Cancel', { cancel: loan })}</>;
  return null;
}

/** An asset's loan now and its reservations. */
export function AssetLoans({ asset, lookups, canAssign, changed }: { asset: Asset; lookups: Lookups; canAssign: boolean; changed: () => Promise<void> }) {
  const [doing, setDoing] = useState<Doing>();
  const { data, error, reload } = useLoad(asset.id, () => api<Page<Loan>>(query('/api/loans', { assetId: asset.id, show: 'open', pageSize: 200 })));
  // Lending and returning also change who holds the asset, so that is loaded again too.
  if (doing) return <section><Do what={doing} lookups={lookups} close={(saved) => { setDoing(undefined); if (saved) void Promise.all([reload(), changed()]); }} /></section>;
  return (
    <section><h2>Loans</h2>
      <Failure error={error} retry={reload} />
      {canAssign && <div className="row"><button onClick={() => setDoing({ lend: asset })}>Lend or reserve</button></div>}
      {data?.total === 0 && <p className="quiet">Not on loan or reserved.</p>}
      <ul>{data?.items.map((l) => <li key={l.id}>{l.person}, <State loan={l} /><br /><span className="quiet">{showDate(l.from)} to {showDate(l.due)}{l.note && `, ${l.note}`}</span> {canAssign && <Buttons loan={l} act={setDoing} />}</li>)}</ul>
    </section>
  );
}

function Do({ what, lookups, close }: { what: Doing; lookups: Lookups; close: (saved: boolean) => void }) {
  const [location, setLocation] = useState('');
  if ('lend' in what) return <Lend on={what.lend} close={close} />;
  const post = (loan: Loan, step: string, body?: object) => api(`/api/loans/${loan.id}/${step}`, { method: 'POST', version: loan.version, body });
  if ('giveBack' in what) return (
    <RecordForm title={`Return ${what.giveBack.assetTag}`} action="Return" close={close} save={(read) => post(what.giveBack, 'return', { locationId: location || null, condition: read('condition'), note: read('note') })}>
      <Choice label="Put it in" nodes={lookups.locations} all="Leave as it is" value={location} onChange={setLocation} />
      <label>Condition<select name="condition"><option value="">Leave as it is</option>{conditions.map((c) => <option key={c}>{c}</option>)}</select></label>
      <label className="full">Note<input name="note" /></label>
    </RecordForm>
  );
  if ('move' in what) return (
    <RecordForm title={`Change the due date of ${what.move.assetTag}`} action="Change date" close={close} save={(read) => post(what.move, 'extend', { due: read('due') })}>
      <label>Due back<input type="date" name="due" defaultValue={what.move.due} min={what.move.from} required /></label>
    </RecordForm>
  );
  const [loan, title, action, step, detail] =
    'handOver' in what ? [what.handOver, 'Hand over', 'Hand over', 'lend', 'It is on loan from now.'] as const
    : 'confirm' in what ? [what.confirm, 'Confirm receipt of', 'Confirm receipt', 'confirm', 'This records that they have received it.'] as const
    : [what.cancel, 'Cancel the reservation of', 'Cancel the reservation', 'cancel', 'Others can reserve it for those dates again.'] as const;
  return (
    <RecordForm title={`${title} ${loan.assetTag}?`} action={action} dismiss="Go back" close={close} save={() => post(loan, step)}>
      <p className="full">{loan.assetName}, {loan.person}, {showDate(loan.from)} to {showDate(loan.due)}. {detail}</p>
    </RecordForm>
  );
}

/** The server checks the dates, because its day may differ from the browser's. */
function Lend({ on, close }: { on?: Asset; close: (saved: boolean) => void }) {
  const [asset, setAsset] = useState(on);
  const [person, setPerson] = useState<Person>();
  const [later, setLater] = useState(!!on?.custodianId);
  return (
    <RecordForm title={on ? `Lend or reserve ${on.tag}` : 'Lend or reserve'} action={later ? 'Reserve' : 'Lend'} close={close} save={async (read) => {
      if (!asset) throw new Error('Choose an asset.');
      if (!person) throw new Error('Choose a person.');
      await api('/api/loans', { method: 'POST', body: { assetId: asset.id, personId: person.id, lendNow: !later, from: later ? read('from') : null, due: read('due'), note: read('note') } });
    }}>
      {!on && <AssetPicker label="Asset" value={asset} onChange={(a) => { setAsset(a); if (a) setLater(!!a.custodianId); }} />}
      <PersonPicker label="Person" value={person} onChange={setPerson} />
      <label>When<select value={later ? 'later' : 'now'} onChange={(e) => setLater(e.target.value === 'later')}><option value="now">Hand it over now</option><option value="later">Reserve it</option></select></label>
      {later && <label>From<input type="date" name="from" title="Blank for today" /></label>}
      <label>Due back<input type="date" name="due" required /></label>
      <label className="full">Note<input name="note" /></label>
      {asset?.custodian && <p className="full quiet">{asset.custodian} holds it now, so it can only be reserved until it is returned.</p>}
    </RecordForm>
  );
}
