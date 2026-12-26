import { useState } from 'react';
import { api, query, type Asset, type Checklist, type ChecklistItem, type ChecklistSummary, type Kit, type Lookups, type Page, type Person } from './api';
import { Link, messageOf, useLoad, type Go } from './App';
import { Choice, conditions, showDate } from './AssetsPage';
import { AssetPicker, Failure, Headings, Pager, PersonPicker, RecordForm, useFilter } from './parts';

const size = 50;
type Can = (permission: string) => boolean;

const Tabs = ({ go, kits, can }: { go: Go; kits: boolean; can: Can }) => (
  <nav aria-label="Checklists"><Link to="/checklists" go={go} current={!kits}>Checklists</Link>{can('structure.read') && <Link to="/checklists/kits" go={go} current={kits}>Kits</Link>}</nav>
);
const State = ({ list }: { list: ChecklistSummary }) => (list.isOverdue ? <strong className="bad">Overdue</strong> : <>{list.status}</>);

export function ChecklistsPage({ can, go }: { can: Can; go: Go }) {
  const [starting, setStarting] = useState<'Onboarding' | 'Return'>();
  const { filter, set, typed, setTyped, page } = useFilter('/checklists');
  const { search, kind, sort, descending } = filter;
  const url = query('/api/checklists/search', { show: filter.show ?? 'open', kind, search, sort, descending, page, pageSize: size });
  const { data, error, loading, reload } = useLoad(url, () => api<Page<ChecklistSummary>>(url));
  if (starting) return <Start kind={starting} go={go} close={() => setStarting(undefined)} />;
  return (
    <>
      <Tabs go={go} kits={false} can={can} />
      <div className="row"><h1>Checklists</h1><button className="main" onClick={() => setStarting('Onboarding')}>Onboard someone</button><button onClick={() => setStarting('Return')}>Collect equipment</button></div>
      <div className="filters">
        <label className="wide">Search<input type="search" value={typed} placeholder="Person, email, ID or title" onChange={(e) => setTyped(e.target.value)} /></label>
        <label>Show<select value={filter.show ?? 'open'} onChange={(e) => set({ show: e.target.value })}><option value="open">Open</option><option value="overdue">Overdue</option><option value="finished">Finished</option><option value="all">All</option></select></label>
        <label>Type<select value={kind ?? ''} onChange={(e) => set({ kind: e.target.value })}><option value="">Any</option><option>Onboarding</option><option>Return</option></select></label>
      </div>
      <Failure error={error} retry={reload} />
      <p className="quiet" aria-live="polite">{data ? `${data.total} found` : loading && !error ? 'Loading…' : ''}</p>
      {data && data.total > 0 && (
        <div className="scroll"><table aria-busy={loading}>
          <thead><tr><Headings filter={filter} set={set} usual="due" columns={[['Checklist', 'title'], ['Person', 'person'], ['Type', ''], ['Done', ''], ['Due', 'due'], ['State', ''], ['Started', 'started']]} /></tr></thead>
          <tbody>{data.items.map((c) => (
            <tr key={c.id}><td><Link to={`/checklists/${c.id}`} go={go}>{c.title}</Link></td><td>{c.person}</td><td>{c.kind}</td><td>{c.done} of {c.total}</td><td>{showDate(c.due)}</td><td><State list={c} /></td><td>{showDate(c.createdAt)}</td></tr>))}</tbody>
        </table></div>
      )}
      {data?.total === 0 && <p>No checklists match. Clear the search, or show all.</p>}
      {data && <Pager page={page} total={data.total} size={size} set={set} />}
    </>
  );
}

function Start({ kind, go, close }: { kind: 'Onboarding' | 'Return'; go: Go; close: () => void }) {
  const returning = kind === 'Return';
  const [person, setPerson] = useState<Person>();
  const { data: kits, error, reload } = useLoad(kind, async () => (returning ? [] : api<Kit[]>('/api/kits')));
  if (error) return <><h1>Onboard someone</h1><Failure error={error} retry={reload} /><button onClick={close}>Back</button></>;
  if (!kits) return <p>Loading…</p>;
  if (!returning && kits.length === 0) return <><h1>Onboard someone</h1><p>Add a kit first, under Kits. It lists what a new starter receives.</p><button onClick={close}>Back</button></>;
  let started: Checklist;
  return (
    <RecordForm title={returning ? 'Collect equipment' : 'Onboard someone'} action="Start checklist" close={(saved) => (saved ? go(`/checklists/${started.id}`) : close())} save={async (read) => {
      if (!person) throw new Error('Choose a person.');
      started = await api<Checklist>('/api/checklists', { method: 'POST', body: { kind, personId: person.id, kitId: read('kitId'), due: read('due') } });
    }}>
      {returning && <p className="full">The list is everything this person holds.</p>}
      <PersonPicker label="Person" leavers={returning} value={person} onChange={setPerson} />
      {!returning && <label>Kit<select name="kitId" required>{kits.map((k) => <option key={k.id} value={k.id}>{k.name}</option>)}</select></label>}
      <label>Due<input type="date" name="due" /></label>
    </RecordForm>
  );
}

type Doing = { tick: ChecklistItem } | { skip: ChecklistItem } | 'cancel';

export function ChecklistPage({ id, lookups, can, go }: { id: string; lookups: Lookups; can: Can; go: Go }) {
  const [doing, setDoing] = useState<Doing>();
  const [problem, setProblem] = useState('');
  const [busy, setBusy] = useState(false);
  const { data: list, error, reload } = useLoad(id, () => api<Checklist>(`/api/checklists/${id}`));
  if (!list) return <><Tabs go={go} kits={false} can={can} />{error ? <Failure error={error} retry={reload} /> : <p>Loading…</p>}</>;
  const path = `/api/checklists/${id}`, isOpen = list.status === 'Open';
  const post = (step: string, body?: object) => api(`${path}/${step}`, { method: 'POST', body });
  async function run(step: string, body?: object) {
    setBusy(true);
    setProblem('');
    try { await post(step, body); } catch (e) { setProblem(messageOf(e)); }
    // Also after a refusal: someone else may have ticked it first.
    await reload();
    setBusy(false);
  }
  const close = (saved: boolean) => { setDoing(undefined); if (saved) { setProblem(''); void reload(); } };
  if (doing === 'cancel') return <RecordForm title={`Cancel ${list.title}?`} action="Cancel the checklist" dismiss="Go back" close={close} save={() => post('cancel')}><p className="full">Items already handed over or returned stay as they are.</p></RecordForm>;
  if (doing && 'skip' in doing) return <RecordForm title={`Skip ${doing.skip.description}`} action="Skip" close={close} save={(read) => post(`items/${doing.skip.id}/skip`, { reason: read('reason') })}><label className="full">Reason<input name="reason" required autoFocus /></label></RecordForm>;
  if (doing) return <Tick list={list} item={doing.tick} lookups={lookups} close={close} post={post} />;
  return (
    <>
      <Tabs go={go} kits={false} can={can} />
      <h1>{list.title}</h1>
      <p className="quiet">{[list.person, list.due && `due ${showDate(list.due)}`, list.status, `${list.done} of ${list.total} done`].filter(Boolean).join(', ')}</p>
      <Failure error={problem || error} />
      <ul className="list">{list.items.map((i) => {
        const closed = i.isDone || !!i.skipReason;
        // Things that are not tracked as assets, such as a building pass, are simply ticked.
        const plain = list.kind === 'Onboarding' && !i.categoryId;
        return (
          <li key={i.id}>
            <span aria-hidden="true">{i.skipReason ? '– ' : i.isDone ? '✓ ' : '○ '}</span>{i.description}{i.assetId && i.assetTag && <> <Link to={`/a/${i.assetId}`} go={go} className="tag">{i.assetTag}</Link></>}
            {closed && <span className="quiet"> {i.skipReason ? `Skipped: ${i.skipReason}` : `Done${i.doneBy ? ` by ${i.doneBy}` : ''}`}</span>}
            {isOpen && !closed && <>{' '}
              <button disabled={busy} aria-label={`${list.kind === 'Return' ? 'Return' : plain ? 'Done' : 'Hand over'}: ${i.description}${i.assetTag ? ` ${i.assetTag}` : ''}`} onClick={() => (plain ? void run(`items/${i.id}/complete`, {}) : setDoing({ tick: i }))}>{list.kind === 'Return' ? 'Return' : plain ? 'Done' : 'Hand over'}</button>{' '}
              <button disabled={busy} aria-label={`Skip: ${i.description}${i.assetTag ? ` ${i.assetTag}` : ''}`} onClick={() => setDoing({ skip: i })}>Skip</button></>}
          </li>);
      })}</ul>
      {isOpen && (
        <div className="row">
          <button disabled={busy || list.done < list.total} title={list.done < list.total ? 'Every item must be done or skipped first' : undefined} onClick={() => void run('complete')}>Finish</button>
          {list.kind === 'Return' && <button disabled={busy} onClick={() => void run('refresh')}>Check for newer items</button>}
          <button disabled={busy} onClick={() => setDoing('cancel')}>Cancel checklist</button>
        </div>
      )}
    </>
  );
}

function Tick({ list, item, lookups, close, post }: { list: Checklist; item: ChecklistItem; lookups: Lookups; close: (saved: boolean) => void; post: (step: string, body?: object) => Promise<unknown> }) {
  const [location, setLocation] = useState('');
  const [asset, setAsset] = useState<Asset>();
  const step = `items/${item.id}/complete`;
  if (list.kind === 'Return') return (
    <RecordForm title={`Return ${item.assetTag ?? item.description}`} action="Return" close={close} save={(read) => post(step, { locationId: location || null, condition: read('condition') })}>
      <Choice label="Put it in" nodes={lookups.locations} all="Leave as it is" value={location} onChange={setLocation} />
      <label>Condition<select name="condition"><option value="">Leave as it is</option>{conditions.map((c) => <option key={c}>{c}</option>)}</select></label>
    </RecordForm>
  );
  return (
    <RecordForm title={`${item.description} for ${list.person}`} action="Hand over" close={close} save={() => {
      if (!asset) throw new Error('Choose the asset that was handed over.');
      return post(step, { assetId: asset.id });
    }}>
      <AssetPicker label="Asset" value={asset} onChange={setAsset} />
    </RecordForm>
  );
}

export function KitsPage({ lookups, can, go }: { lookups: Lookups; can: Can; go: Go }) {
  const [editing, setEditing] = useState<Kit | 'new'>();
  const { data, error, reload } = useLoad('kits', () => api<Kit[]>('/api/kits'));
  if (editing) return <EditKit kit={editing === 'new' ? undefined : editing} lookups={lookups} close={(saved) => { setEditing(undefined); if (saved) void reload(); }} />;
  return (
    <>
      <Tabs go={go} kits can={can} />
      <div className="row"><h1>Kits</h1>{can('structure.write') && <button className="main" onClick={() => setEditing('new')}>Add kit</button>}</div>
      <Failure error={error} retry={reload} />
      {data?.length === 0 && <p>A kit lists what a new starter receives. Add one to onboard people.</p>}
      {data && data.length > 0 && <ul className="list">{data.map((k) => (
        <li key={k.id}>{can('structure.write') ? <button onClick={() => setEditing(k)}>{k.name}</button> : k.name} <span className="quiet">{k.items.map((i) => i.description).join(', ')}</span></li>))}</ul>}
    </>
  );
}

type Line = { key: number; description: string; categoryId?: string };
let nextKey = 0;
const line = (description = '', categoryId?: string): Line => ({ key: ++nextKey, description, categoryId });

function EditKit({ kit, lookups, close }: { kit?: Kit; lookups: Lookups; close: (saved: boolean) => void }) {
  const [lines, setLines] = useState<Line[]>(() => (kit ? kit.items.map((i) => line(i.description, i.categoryId)) : [line()]));
  const change = (key: number, to: Partial<Line>) => setLines((all) => all.map((l) => (l.key === key ? { ...l, ...to } : l)));
  return (
    <RecordForm title={kit ? `Edit ${kit.name}` : 'Add kit'} action={kit ? 'Save changes' : 'Add kit'} close={close}
      save={(read) => api(kit ? `/api/kits/${kit.id}` : '/api/kits', {
        method: kit ? 'PUT' : 'POST', version: kit?.version,
        body: { name: read('name'), items: lines.filter((l) => l.description.trim()).map((l) => ({ description: l.description.trim(), categoryId: l.categoryId ?? null })) },
      })}
      remove={kit && (() => api(`/api/kits/${kit.id}`, { method: 'DELETE', version: kit.version }))}>
      <label className="full">Name<input name="name" defaultValue={kit?.name} required autoFocus /></label>
      <p className="full quiet">Choose a category for things that are tracked as assets. Someone then picks the asset that was handed over. Leave it out for things like a building pass.</p>
      {lines.map((l, i) => (
        <fieldset key={l.key} className="plain full kit-item">
          <label>Item {i + 1}<input value={l.description} onChange={(e) => change(l.key, { description: e.target.value })} /></label>
          <Choice label={`Category of item ${i + 1}`} nodes={lookups.categories} all="Not an asset" value={l.categoryId} onChange={(v) => change(l.key, { categoryId: v || undefined })} />
          <button type="button" aria-label={`Remove item ${i + 1}`} onClick={() => setLines((all) => all.filter((x) => x.key !== l.key))}>Remove</button>
        </fieldset>))}
      <div className="full"><button type="button" onClick={() => setLines((all) => [...all, line()])}>Add an item</button></div>
    </RecordForm>
  );
}
