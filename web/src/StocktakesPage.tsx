import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { api, query, type Asset, type CountResult, type Lookups, type Page, type Stocktake, type StocktakeItem } from './api';
import { Link, messageOf, useLoad, type Go } from './App';
import { Choice, conditions, showDate } from './AssetsPage';
import { Failure, Pager, RecordForm, useFilter } from './parts';

const size = 100;
const states: Record<string, string> = { InProgress: 'Counting', Review: 'Waiting for approval' };
const state = (s: Stocktake) => states[s.status] ?? s.status;
const scope = (s: Stocktake) => [s.location, s.department, s.category].filter(Boolean).join(', ') || 'Everything';

export function StocktakesPage({ lookups, go }: { lookups: Lookups; go: Go }) {
  const [starting, setStarting] = useState(false);
  const { filter, set } = useFilter('/stocktakes');
  const closed = filter.finished === 'true';
  const { data, error, reload } = useLoad(String(closed), () => api<Stocktake[]>(query('/api/stocktakes', { closed: String(closed) })));
  if (starting) return <Start lookups={lookups} go={go} close={() => setStarting(false)} />;
  return (
    <>
      <div className="row"><h1>Stocktakes</h1><button className="main" onClick={() => setStarting(true)}>Start stocktake</button></div>
      <div className="filters"><label>Show<select value={closed ? 'finished' : 'open'} onChange={(e) => set({ finished: e.target.value === 'finished' ? 'true' : '' })}><option value="open">Running</option><option value="finished">Finished</option></select></label></div>
      <Failure error={error} retry={reload} />
      {data?.length === 0 && <p>{closed ? 'No finished stocktakes.' : 'No stocktake is running. Start one to check what is really there.'}</p>}
      {data && data.length > 0 && (
        <div className="scroll"><table>
          <thead><tr><th>Stocktake</th><th>Counts</th><th>State</th><th>Seen</th><th>Started</th><th>By</th></tr></thead>
          <tbody>{data.map((s) => (
            <tr key={s.id}><td><Link to={`/stocktakes/${s.id}`} go={go}>{s.name}</Link></td><td>{scope(s)}</td><td>{state(s)}</td><td>{s.progress.verified} of {s.progress.expected}</td><td>{showDate(s.createdAt)}</td><td>{s.createdBy}</td></tr>))}</tbody>
        </table></div>
      )}
      {data?.length === 200 && <p className="quiet">Only the latest 200 are shown.</p>}
    </>
  );
}

function Start({ lookups, go, close }: { lookups: Lookups; go: Go; close: () => void }) {
  const [where, setWhere] = useState({ locationId: '', departmentId: '', categoryId: '' });
  let started: Stocktake;
  const choice = (label: string, key: keyof typeof where, nodes: Lookups['locations']) => <Choice label={label} nodes={nodes} all="All" value={where[key]} onChange={(v) => setWhere({ ...where, [key]: v })} />;
  return (
    <RecordForm title="Start stocktake" action="Start stocktake" close={(saved) => (saved ? go(`/stocktakes/${started.id}`) : close())} save={async (read) => {
      started = await api<Stocktake>('/api/stocktakes', { method: 'POST', body: { name: read('name'), locationId: where.locationId || null, departmentId: where.departmentId || null, categoryId: where.categoryId || null } });
    }}>
      <label className="full">Name<input name="name" placeholder="Head office, January" required autoFocus /></label>
      {choice('Location', 'locationId', lookups.locations)}{choice('Department', 'departmentId', lookups.departments)}{choice('Category', 'categoryId', lookups.categories)}
      <p className="full quiet">The list of assets to count is fixed when it starts.</p>
    </RecordForm>
  );
}

const shows = [['discrepancies', 'To look at'], ['Pending', 'Not seen yet'], ['Verified', 'Verified'], ['', 'Everything']] as const;
const steps = {
  review: ['Send for review', 'Counting stops, and someone with permission approves the changes.'],
  reopen: ['Keep counting', 'It goes back to counting.'],
  cancel: ['Cancel stocktake', 'The counts are kept for reference, but no asset is changed.'],
} as const;

export function StocktakePage({ id, lookups, canApprove, go }: { id: string; lookups: Lookups; canApprove: boolean; go: Go }) {
  const [doing, setDoing] = useState<keyof typeof steps | 'approve' | { remove: StocktakeItem }>();
  const [show, setShow] = useState('discrepancies');
  const [page, setPage] = useState(1);
  const [result, setResult] = useState('');
  const [sending, setSending] = useState(false);
  const path = `/api/stocktakes/${id}`;
  const { data: s, error, reload } = useLoad(id, () => api<Stocktake>(path));
  const url = query(`${path}/items`, { show, page, pageSize: size });
  const items = useLoad(url, () => api<Page<StocktakeItem>>(url));
  const refresh = () => Promise.all([reload(), items.reload()]);
  const back = <p><Link to="/stocktakes" go={go}>All stocktakes</Link></p>;
  if (!s) return <>{back}{error ? <Failure error={error} retry={reload} /> : <p>Loading…</p>}</>;
  const close = (saved: boolean) => { setDoing(undefined); if (saved) void refresh(); };
  const p = s.progress, counting = s.status === 'InProgress';
  let form: ReactNode;
  if (doing === 'approve') form = (
    <RecordForm title={`Approve ${s.name}`} action="Approve and update assets" close={close} save={async (read) => {
      const done = await api<{ locationsUpdated: number; conditionsUpdated: number; markedMissing: number; changedSinceCount: number }>(`${path}/complete`, {
        method: 'POST', version: s.version, body: { updateLocations: read('locations') === 'on', updateConditions: read('conditions') === 'on', markMissing: read('missing') === 'on' },
      });
      setResult(`Approved. Moved: ${done.locationsUpdated}. Condition changed: ${done.conditionsUpdated}. Marked as missing: ${done.markedMissing}.${done.changedSinceCount ? ` Left alone because they changed after the count: ${done.changedSinceCount}.` : ''}`);
    }}>
      <label className="check full"><input type="checkbox" name="locations" defaultChecked />Move assets to where they were found ({p.locationDiscrepancies} on the list, {p.unexpected} not on it)</label>
      <label className="check full"><input type="checkbox" name="conditions" defaultChecked />Save the conditions recorded ({p.conditionChanges} changed)</label>
      <label className="check full"><input type="checkbox" name="missing" defaultChecked />Mark assets not seen as missing ({p.remaining})</label>
    </RecordForm>
  );
  else if (typeof doing === 'object') form = (
    <RecordForm title={`Remove the count of ${doing.remove.tag ?? doing.remove.code}?`} action="Remove the count" close={close} save={() => api(`${path}/items/${doing.remove.id}/count`, { method: 'DELETE' })}>
      <p className="full">{doing.remove.isExpected ? 'It goes back to not seen yet.' : 'It is taken off this stocktake.'}</p>
    </RecordForm>
  );
  else if (doing) form = (
    <RecordForm title={`${steps[doing][0]}: ${s.name}`} action={steps[doing][0]} dismiss="Go back" close={close} save={() => api(`${path}/${doing}`, { method: 'POST', version: s.version })}>
      <p className="full">{doing === 'review' && p.remaining > 0 ? `${p.remaining} not seen yet. ` : ''}{steps[doing][1]}</p>
    </RecordForm>
  );
  // Hidden and not removed, so the place, condition and results of a count are still there afterwards.
  return (
    <>{form}<div hidden={!!form}>
      {back}
      <h1>{s.name}</h1>
      <p className="quiet">{scope(s)}, {state(s).toLowerCase()}</p>
      {result && <p role="status">{result}</p>}
      <Failure error={error} retry={reload} />
      <p><progress max={100} value={p.percentComplete} aria-label="Counted" /> {p.percentComplete}%</p>
      <p>{[`Expected ${p.expected}`, `seen ${p.verified}`, `not seen ${p.remaining}`, p.locationDiscrepancies && `in another place ${p.locationDiscrepancies}`, p.conditionChanges && `condition changed ${p.conditionChanges}`, p.unexpected && `not on the list ${p.unexpected}`, p.unknown && `unknown labels ${p.unknown}`].filter(Boolean).join(', ')}.</p>
      {counting && <Count path={path} lookups={lookups} counted={refresh} busy={setSending} />}
      <div className="row">
        {counting && <button disabled={sending} title={sending ? 'Wait for the scans above, or settle those that were not counted' : undefined} onClick={() => setDoing('review')}>Send for review</button>}
        {s.status === 'Review' && <>{canApprove && <button className="main" onClick={() => setDoing('approve')}>Approve</button>}<button onClick={() => setDoing('reopen')}>Keep counting</button></>}
        {(counting || s.status === 'Review') && <button onClick={() => setDoing('cancel')}>Cancel stocktake</button>}
      </div>
      <div className="filters"><label>Show<select value={show} onChange={(e) => { setShow(e.target.value); setPage(1); }}>{shows.map(([value, name]) => <option key={name} value={value}>{name}</option>)}</select></label></div>
      <Failure error={items.error} retry={items.reload} />
      {items.data?.total === 0 && <p>Nothing here.</p>}
      {items.data && items.data.total > 0 && (
        <div className="scroll"><table aria-busy={items.loading}>
          <thead><tr><th>Tag or code</th><th>Asset</th><th>Result</th><th>Counted by</th>{counting && <th>Change</th>}</tr></thead>
          <tbody>{items.data.items.map((i) => (
            <tr key={i.id}><td>{i.assetId ? <Link to={`/a/${i.assetId}`} go={go} className="tag">{i.tag ?? 'Asset'}</Link> : i.code}</td><td>{i.name}</td><td>{found(i)}{resolutions[i.resolution] && <span className="quiet"> {resolutions[i.resolution]}</span>}</td><td>{i.countedBy}</td>
              {counting && <td>{i.countedAt && <button aria-label={`Remove the count of ${i.tag ?? i.code}`} onClick={() => setDoing({ remove: i })}>Remove count</button>}</td>}</tr>))}</tbody>
        </table></div>
      )}
      {items.data && <Pager page={page} total={items.data.total} size={size} set={(to) => setPage(Number(to.page) || 1)} />}
    </div></>
  );
}

const resolutions: Record<string, string> = { Updated: 'Asset updated.', MarkedMissing: 'Marked as missing.', LeftAlone: 'Left as it was.', ChangedSince: 'Left alone, because it changed after the count.' };
function found(i: StocktakeItem) {
  const condition = i.assetId && i.foundCondition && i.foundCondition !== i.expectedCondition ? ` Condition ${i.expectedCondition} is now ${i.foundCondition}.` : '';
  switch (i.outcome) {
    case 'Verified': return condition ? condition.trim() : 'Seen.';
    case 'WrongLocation': return `Expected in ${i.expectedLocation ?? 'no set place'}, found in ${i.foundLocation ?? 'an unnamed place'}.${condition}`;
    case 'Unexpected': return `Not on the list. Found in ${i.foundLocation ?? 'an unnamed place'}.${condition}`;
    case 'Unknown': return 'No asset has this label.';
    default: return `Not seen. Expected in ${i.expectedLocation ?? 'no set place'}.`;
  }
}

/** `open` means nothing was recorded yet: it failed, or someone has to choose. */
type Entry = { key: number; text: string; bad?: boolean; open?: { choices: Asset[]; label: string; what: What; where: object } };
type What = { code: string } | { assetId: string };
/** Everything open stays, first, however much is scanned after it. Of the rest, only the latest 8. */
const tidy = (log: Entry[]) => { const sorted = [...log].sort((a, b) => b.key - a.key); return [...sorted.filter((e) => e.open), ...sorted.filter((e) => !e.open).slice(0, 8)]; };

/** Counts one label after another. A scanner types faster than the server answers, so scans wait their turn and none is dropped. */
function Count({ path, lookups, counted, busy }: { path: string; lookups: Lookups; counted: () => Promise<unknown>; busy: (yes: boolean) => void }) {
  const [place, setPlace] = useState('');
  const [condition, setCondition] = useState('');
  const [log, setLog] = useState<Entry[]>([]);
  const queue = useRef<Promise<unknown>>(Promise.resolve());
  const next = useRef(0), waiting = useRef(0);
  const [sending, setSending] = useState(false);
  const unsettled = sending || log.some((e) => e.open);
  useEffect(() => busy(unsettled), [unsettled]);

  function send(what: What, where: object, label: string) {
    const key = ++next.current, body = { ...what, ...where };
    const put = (entry: Omit<Entry, 'key'>) => setLog((all) => tidy([{ key, ...entry }, ...all.filter((e) => e.key !== key)]));
    put({ text: `${label}…` });
    waiting.current++;
    setSending(true);
    queue.current = queue.current.then(async () => {
      try {
        const reply = await api<CountResult>(`${path}/counts`, { method: 'POST', body });
        if (reply.choices.length > 0) put({ text: `${label} matches more than one asset. Which one is it?`, open: { choices: reply.choices, label, what, where } });
        else if (reply.item) put(outcome(reply.item, reply.countedBefore));
      } catch (e) { put({ text: `${label} was not counted. ${messageOf(e)}`, bad: true, open: { choices: [], label, what, where } }); }
      // Once the scanner pauses, not after every label.
      if (--waiting.current === 0) { setSending(false); await counted(); }
    });
  }
  const drop = (key: number) => setLog((all) => all.filter((e) => e.key !== key));
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const box = e.currentTarget.elements.namedItem('code') as HTMLInputElement, code = box.value.trim();
    box.value = '';
    box.focus();
    if (code) send({ code }, { locationId: place || null, condition: condition || null }, code);
  }
  return (
    <section><h2>Count</h2>
      <form className="filters" onSubmit={submit}>
        <Choice label="Where you are standing" nodes={lookups.locations} all="Not set" value={place} onChange={setPlace} />
        <label>Condition<select value={condition} onChange={(e) => setCondition(e.target.value)}><option value="">Leave as it is</option>{conditions.map((c) => <option key={c}>{c}</option>)}</select></label>
        <label className="wide">Scan or type a tag or serial number<input name="code" autoFocus autoComplete="off" /></label>
        <button>Count</button>
      </form>
      <ul aria-live="polite">{log.map((entry) => (
        <li key={entry.key} className={entry.bad ? 'bad' : undefined}>{entry.text}{entry.open && <Settle entry={entry.open} send={(what, label) => { drop(entry.key); send(what, entry.open!.where, label); }} dismiss={() => drop(entry.key)} />}</li>))}</ul>
    </section>
  );
}

const Settle = ({ entry, send, dismiss }: { entry: NonNullable<Entry['open']>; send: (what: What, label: string) => void; dismiss: () => void }) => (
  <>{entry.choices.map((a) => <span key={a.id}> <button onClick={() => send({ assetId: a.id }, a.tag)}>{a.tag} {a.name}</button></span>)}
    {entry.choices.length === 0 && <> <button aria-label={`Try ${entry.label} again`} onClick={() => send(entry.what, entry.label)}>Try again</button></>} <button aria-label={`Leave out ${entry.label}`} onClick={dismiss}>Leave out</button></>
);

function outcome(item: StocktakeItem, again: boolean): Omit<Entry, 'key'> {
  const before = again ? ' It had been counted already.' : '';
  switch (item.outcome) {
    case 'Verified': return { text: `${item.tag} is where it should be.${before}` };
    case 'WrongLocation': return { text: `${item.tag} belongs in ${item.expectedLocation ?? 'no set place'}. Recorded here.${before}` };
    case 'Unexpected': return { text: `${item.tag} is not on the list for this stocktake. Recorded.${before}` };
    default: return { text: `No asset matches ${item.code}. Recorded as unknown.${before}`, bad: true };
  }
}
