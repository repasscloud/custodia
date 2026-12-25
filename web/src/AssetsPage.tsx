import { useEffect, useState } from 'react';
import { api, file, pathOf, query, type Asset, type Lookups, type Node, type Page } from './api';
import { Link, useLoad, type Go } from './App';
import { BulkForm, bulkLimit } from './BulkForm';
import { Failure, Pager, useFilter } from './parts';

const size = 50;
const columns = [['Tag', 'tag'], ['Name', 'name'], ['Status', 'status'], ['Location', 'location'], ['Held by', 'custodian'], ['Category', 'category'], ['Serial number', ''], ['Warranty ends', 'warranty']] as const;

export const showDate = (iso?: string | null) => (iso ? new Date(iso.length > 10 ? iso : `${iso}T00:00:00`).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' }) : '');

export function Choice({ label, value, nodes, onChange, all = 'Any', required, exclude }: { label: string; value?: string; nodes: Node[]; onChange: (v: string) => void; all?: string; required?: boolean; exclude?: Set<string | undefined> }) {
  const choices = nodes.filter((n) => (n.isActive || n.id === value) && !exclude?.has(n.id)).map((n) => [n.id, pathOf(nodes, n.id)] as const).sort((a, b) => a[1].localeCompare(b[1]));
  return (
    <label>{label}
      <select value={value ?? ''} required={required} onChange={(e) => onChange(e.target.value)}>
        <option value="">{all}</option>
        {choices.map(([id, name]) => <option key={id} value={id}>{name}</option>)}
      </select>
    </label>
  );
}

export function AssetsPage({ lookups, can, go }: { lookups: Lookups; can: (permission: string) => boolean; go: Go }) {
  const { filter, set, typed, setTyped, page } = useFilter('/');
  const { search, statusId, categoryId, locationId, departmentId, custodianId, archived, sort, descending } = filter;
  const url = query('/api/assets', { search, statusId, categoryId, locationId, departmentId, custodianId, archived, sort, descending, page, pageSize: size });
  const { data, error, loading, stale, reload } = useLoad(url, () => api<Page<Asset>>(url));
  // Kept while paging, and dropped with a new search so nothing out of sight is changed by mistake.
  const [chosen, setChosen] = useState<ReadonlyMap<string, Asset>>(new Map());
  const [changing, setChanging] = useState(false);
  const question = JSON.stringify([search, statusId, categoryId, locationId, departmentId, custodianId, archived]);
  useEffect(() => setChosen(new Map()), [question]);
  const choose = (assets: Asset[], on: boolean) => setChosen((old) => {
    const next = new Map(old);
    for (const a of assets) if (on) next.set(a.id, a); else next.delete(a.id);
    return next;
  });
  // Stale rows cannot be chosen: they may belong to the last search, or have old versions that the server would refuse.
  const canChange = can('assets.write'), items = data?.items ?? [];
  if (changing) return <BulkForm chosen={[...chosen.values()]} lookups={lookups} can={can} close={(saved) => { setChanging(false); if (saved) { setChosen(new Map()); void reload(); } }} />;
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
      {custodianId && <p>Only assets held by {data?.items[0]?.custodian ?? 'one person'}. <button onClick={() => set({ custodianId: '' })}>Show everyone's</button></p>}
      <Failure error={error} retry={reload} />
      <p className="quiet" aria-live="polite">{data ? `${data.total} found` : loading && !error ? 'Loading…' : ''}</p>
      {chosen.size > 0 && (
        <div className="row chosen" role="group" aria-label="Chosen assets">
          <span>{chosen.size} chosen</span>
          <button className="main" disabled={chosen.size > bulkLimit} onClick={() => setChanging(true)}>Change them</button>
          <button onClick={() => setChosen(new Map())}>Choose none</button>
          {chosen.size > bulkLimit && <span className="bad">At most {bulkLimit} can be changed at once.</span>}
        </div>
      )}
      {data && data.total > 0 && (
        <div className="scroll">
          <table aria-busy={loading}>
            <thead><tr>{canChange && <th><input type="checkbox" aria-label="Choose all on this page" disabled={stale} checked={items.length > 0 && items.every((a) => chosen.has(a.id))} onChange={(e) => choose(items, e.target.checked)} /></th>}<th>Photo</th>{columns.map(([title, key]) => {
              const on = key !== '' && (sort ?? 'tag') === key, down = descending === 'true';
              return <th key={title} aria-sort={on ? (down ? 'descending' : 'ascending') : undefined}>
                {key ? <button onClick={() => set({ sort: key, descending: on && !down ? 'true' : '' })}>{title}{on ? (down ? ' ▾' : ' ▴') : ''}</button> : title}
              </th>;
            })}</tr></thead>
            <tbody>{data.items.map((a) => (
              <tr key={a.id}>
                {canChange && <td><input type="checkbox" aria-label={`Choose ${a.tag}`} disabled={stale} checked={chosen.has(a.id)} onChange={(e) => choose([a], e.target.checked)} /></td>}
                <td className="photo">{a.photoId && <Picture id={a.photoId} alt="" />}</td>
                <td><Link to={`/a/${a.id}`} go={go} className="tag">{a.tag}</Link></td>
                <td>{a.name}</td><td><Mark kind={a.statusKind} name={a.status} /></td><td>{a.location}</td><td>{a.custodian}</td><td>{a.category}</td><td>{a.serialNumber}</td><td>{showDate(a.warrantyExpiry)}</td>
              </tr>))}</tbody>
          </table>
        </div>
      )}
      {data?.total === 0 && <p>No assets match. Clear a filter to see more.</p>}
      {data && <Pager page={page} total={data.total} size={size} set={set} />}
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
