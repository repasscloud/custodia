import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { ApiError, api, query, type Asset, type Page, type Person } from './api';
import { messageOf, outdated, useLoad } from './App';

/** Filters live in the address, so a search can be bookmarked, shared, and survives Back. */
export function useFilter(path: string) {
  const [filter, setFilter] = useState<Record<string, string>>(() => Object.fromEntries(new URLSearchParams(location.search)));
  const [typed, setTyped] = useState(filter.search ?? '');
  const set = (change: Record<string, string>) => setFilter((old) => Object.fromEntries(Object.entries({ ...old, page: '', ...change }).filter(([, v]) => v)));
  useEffect(() => { history.replaceState(null, '', query(path, filter)); }, [path, filter]);
  useEffect(() => {
    if (typed === (filter.search ?? '')) return;
    const wait = setTimeout(() => set({ search: typed.trim() }), 250);
    return () => clearTimeout(wait);
  }, [typed, filter.search]);
  return { filter, set, typed, setTyped, page: Number(filter.page) || 1 };
}

export function Pager({ page, total, size, set }: { page: number; total: number; size: number; set: (change: Record<string, string>) => void }) {
  const pages = Math.max(1, Math.ceil(total / size));
  // A change can empty the last page.
  useEffect(() => { if (page > pages) set({ page: String(pages) }); }, [page, pages]);
  return pages > 1 && (
    <div className="row">
      <button disabled={page <= 1} onClick={() => set({ page: String(page - 1) })}>Previous</button>
      <span>Page {page} of {pages}</span>
      <button disabled={page >= pages} onClick={() => set({ page: String(page + 1) })}>Next</button>
    </div>
  );
}

/** Column headings. Those with a key sort, and a second press turns the order round. */
export function Headings({ columns, filter, set, usual, turned = false }: {
  columns: readonly (readonly [title: string, key: string])[]; filter: Record<string, string>; set: (change: Record<string, string>) => void; usual: string; turned?: boolean;
}) {
  return columns.map(([title, key]) => {
    const on = key !== '' && (filter.sort ?? usual) === key, down = filter.descending ? filter.descending === 'true' : !filter.sort && turned;
    return <th key={title} aria-sort={on ? (down ? 'descending' : 'ascending') : undefined}>
      {key ? <button onClick={() => set({ sort: key, descending: on && !down ? 'true' : 'false' })}>{title}{on ? (down ? ' ▾' : ' ▴') : ''}</button> : title}
    </th>;
  });
}

export const Failure = ({ error, retry }: { error?: string; retry?: () => unknown }) =>
  error ? <p role="alert" className="bad">{error} {retry && <button type="button" onClick={() => void retry()}>Try again</button>}</p> : null;

/** Reads a form's text by name. Empty means null, so clearing a box clears the value. */
export type Read = (name: string) => string | null;

/** A form that stays open, with everything typed, until the server accepts it. */
export function RecordForm({ title, action, dismiss = 'Cancel', save, close, children, remove }: {
  title: string; action: string; dismiss?: string; save: (read: Read, exact: Read) => Promise<unknown>; close: (saved: boolean) => void; children: ReactNode; remove?: () => Promise<unknown>;
}) {
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [asking, setAsking] = useState(false);
  const conflict = useRef(false);
  async function attempt(work: () => Promise<unknown>) {
    setBusy(true);
    setError('');
    try {
      await work();
      close(true);
    } catch (e) {
      conflict.current ||= e instanceof ApiError && e.code === 'conflict';
      setError(e instanceof ApiError && e.code === 'conflict' ? 'Someone else changed this while you were editing. Copy anything you need, cancel, and open it again.' : e instanceof ApiError ? e.message : e instanceof Error && e.name === 'Error' ? e.message : messageOf(e));
      setBusy(false);
      setAsking(false);
    }
  }
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    const exact: Read = (name) => String(form.get(name) ?? '') || null; // for passwords, where a space counts
    void attempt(() => save((name) => exact(name)?.trim() || null, exact));
  }
  return (
    <form onSubmit={submit}>
      <h1>{title}</h1>
      <Failure error={error} />
      <div className="form">{children}</div>
      <div className="row">
        <button className="main" disabled={busy}>{action}</button>
        <button type="button" disabled={busy} onClick={() => { close(false); if (conflict.current) dispatchEvent(new Event(outdated)); }}>{dismiss}</button>
        {remove && (asking
          ? <><span>Delete it for good?</span><button type="button" disabled={busy} onClick={() => void attempt(remove)}>Yes, delete</button><button type="button" disabled={busy} onClick={() => setAsking(false)}>Keep it</button></>
          : <button type="button" disabled={busy} onClick={() => setAsking(true)}>Delete</button>)}
      </div>
    </form>
  );
}

type Finder<T> = { label: string; value?: T; onChange: (found?: T) => void };

/** Finds one record by typing, because there may be tens of thousands. */
function Picker<T extends { id: string }>({ label, value, onChange, path, also, hint, other, none, name, more }: Finder<T> & { path: string; also?: Record<string, string>; hint: string; other: string; none: string; name: (found: T) => string; more: (found: T) => string | undefined }) {
  const [typed, setTyped] = useState('');
  const [search, setSearch] = useState('');
  useEffect(() => { const wait = setTimeout(() => setSearch(typed.trim()), 250); return () => clearTimeout(wait); }, [typed]);
  const { data, error } = useLoad(search, async () => (search ? api<Page<T>>(query(path, { ...also, search, pageSize: 8 })) : undefined));
  if (value) return <div className="full picked">{label}: <strong>{name(value)}</strong> <button type="button" onClick={() => onChange(undefined)}>{other}</button></div>;
  return (
    <div className="full">
      <label>{label}<input type="search" value={typed} placeholder={hint} onChange={(e) => setTyped(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') e.preventDefault(); }} /></label>
      {error && <p className="bad">{error}</p>}
      {data && <div className="row">{data.items.map((found) => <button type="button" key={found.id} onClick={() => onChange(found)}>{name(found)}{more(found) && <span className="quiet"> {more(found)}</span>}</button>)}
        {data.total === 0 && <span className="quiet">{none}</span>}{data.total > data.items.length && <span className="quiet">and {data.total - data.items.length} more. Type more to narrow it.</span>}</div>}
    </div>
  );
}

/** `leavers` also finds people who are no longer active, who may still hold assets. */
export const PersonPicker = ({ leavers, ...props }: Finder<Person> & { leavers?: boolean }) =>
  <Picker {...props} path="/api/people" also={leavers ? { includeInactive: 'true' } : undefined} hint="Type a name, email or number" other="Choose someone else" none="No one matches." name={(p) => p.name} more={(p) => [p.email, !p.isActive && 'inactive'].filter(Boolean).join(', ')} />;
export const AssetPicker = (props: Finder<Asset>) =>
  <Picker {...props} path="/api/assets" hint="Scan or type a tag, name or serial number" other="Choose another asset" none="No assets match." name={(a) => a.tag} more={(a) => a.name} />;
