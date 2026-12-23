import { useEffect, useState } from 'react';
import { api, file, pathOf, query, type Asset, type Lookups, type Node, type Page } from './api';
import { Link, useLoad, type Go } from './App';

const size = 50;
const columns = [['Tag', 'tag'], ['Name', 'name'], ['Status', 'status'], ['Location', 'location'], ['Held by', 'custodian'], ['Category', 'category'], ['Serial number', ''], ['Warranty ends', 'warranty']] as const;

export const showDate = (iso?: string | null) => (iso ? new Date(iso.length > 10 ? iso : `${iso}T00:00:00`).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' }) : '');

export function Choice({ label, value, nodes, onChange, all = 'Any', required }: { label: string; value?: string; nodes: Node[]; onChange: (v: string) => void; all?: string; required?: boolean }) {
  const choices = nodes.filter((n) => n.isActive || n.id === value).map((n) => [n.id, pathOf(nodes, n.id)] as const).sort((a, b) => a[1].localeCompare(b[1]));
  return (
    <label>{label}
      <select value={value ?? ''} required={required} onChange={(e) => onChange(e.target.value)}>
        <option value="">{all}</option>
        {choices.map(([id, name]) => <option key={id} value={id}>{name}</option>)}
      </select>
    </label>
  );
}

/** Filters live in the address, so a search can be bookmarked, shared, and survives Back. */
export function AssetsPage({ lookups, go }: { lookups: Lookups; go: Go }) {
  const [filter, setFilter] = useState<Record<string, string>>(() => Object.fromEntries(new URLSearchParams(location.search)));
  const [typed, setTyped] = useState(filter.search ?? '');
  const set = (change: Record<string, string>) => setFilter((old) => Object.fromEntries(Object.entries({ ...old, page: '', ...change }).filter(([, v]) => v)));
  useEffect(() => { history.replaceState(null, '', query('/', filter)); }, [filter]);
  useEffect(() => {
    if (typed === (filter.search ?? '')) return;
    const wait = setTimeout(() => set({ search: typed.trim() }), 250);
    return () => clearTimeout(wait);
  }, [typed, filter.search]);

  const page = Number(filter.page) || 1;
  const { search, statusId, categoryId, locationId, departmentId, archived, sort, descending } = filter;
  const url = query('/api/assets', { search, statusId, categoryId, locationId, departmentId, archived, sort, descending, page, pageSize: size });
  const { data, error, loading, reload } = useLoad(url, () => api<Page<Asset>>(url));
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / size));
  return (
    <>
      <h1>Assets</h1>
      <div className="filters">
        <label className="wide">Search<input type="search" value={typed} placeholder="Tag, name, serial number, person or place" onChange={(e) => setTyped(e.target.value)} /></label>
        <label>Status
          <select value={statusId ?? ''} onChange={(e) => set({ statusId: e.target.value })}>
            <option value="">Any</option>
            {lookups.statuses.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        </label>
        <Choice label="Category" value={categoryId} nodes={lookups.categories} onChange={(v) => set({ categoryId: v })} />
        <Choice label="Location" value={locationId} nodes={lookups.locations} onChange={(v) => set({ locationId: v })} />
        <Choice label="Department" value={departmentId} nodes={lookups.departments} onChange={(v) => set({ departmentId: v })} />
        <label className="check"><input type="checkbox" checked={archived === 'true'} onChange={(e) => set({ archived: e.target.checked ? 'true' : '' })} />Archived</label>
      </div>
      {error && <p role="alert" className="bad">{error} <button onClick={() => void reload()}>Try again</button></p>}
      <p className="quiet" aria-live="polite">{data ? `${data.total} found` : loading && !error ? 'Loading…' : ''}</p>
      {data && data.total > 0 && (
        <div className="scroll">
          <table aria-busy={loading}>
            <thead><tr><th>Photo</th>{columns.map(([title, key]) => {
              const on = key !== '' && (sort ?? 'tag') === key, down = descending === 'true';
              return <th key={title} aria-sort={on ? (down ? 'descending' : 'ascending') : undefined}>
                {key ? <button onClick={() => set({ sort: key, descending: on && !down ? 'true' : '' })}>{title}{on ? (down ? ' ▾' : ' ▴') : ''}</button> : title}
              </th>;
            })}</tr></thead>
            <tbody>{data.items.map((a) => (
              <tr key={a.id}>
                <td className="photo">{a.photoId && <Picture id={a.photoId} alt="" />}</td>
                <td><Link to={`/a/${a.id}`} go={go} className="tag">{a.tag}</Link></td>
                <td>{a.name}</td><td><Mark kind={a.statusKind} name={a.status} /></td><td>{a.location}</td><td>{a.custodian}</td><td>{a.category}</td><td>{a.serialNumber}</td><td>{showDate(a.warrantyExpiry)}</td>
              </tr>))}</tbody>
          </table>
        </div>
      )}
      {data?.total === 0 && <p>No assets match. Clear a filter to see more.</p>}
      {pages > 1 && (
        <div className="row">
          <button disabled={page <= 1} onClick={() => set({ page: String(page - 1) })}>Previous</button>
          <span>Page {page} of {pages}</span>
          <button disabled={page >= pages} onClick={() => set({ page: String(page + 1) })}>Next</button>
        </div>
      )}
    </>
  );
}

/** Pictures need the sign-in header, so they are fetched here and not by the browser's image loader. */
export function Picture({ id, alt }: { id: string; alt: string }) {
  const [url, setUrl] = useState('');
  useEffect(() => {
    let made = '', gone = false;
    file(`/api/attachments/${id}/thumbnail`).then((b) => { if (!gone) setUrl((made = URL.createObjectURL(b))); }, () => {});
    return () => { gone = true; if (made) URL.revokeObjectURL(made); };
  }, [id]);
  return url ? <img src={url} alt={alt} /> : <>{alt}</>;
}

export const Mark = ({ kind, name }: { kind: string; name: string }) => <span className={`mark ${kind}`}>{name}</span>;
