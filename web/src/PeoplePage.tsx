import { useState } from 'react';
import { api, pathOf, query, type Lookups, type Page, type Person } from './api';
import { Link, useLoad, type Go } from './App';
import { Choice } from './AssetsPage';
import { Failure, Pager, RecordForm, useFilter } from './parts';

const size = 50;

export function PeoplePage({ lookups, canEdit, go }: { lookups: Lookups; canEdit: boolean; go: Go }) {
  const { filter, set, typed, setTyped, page } = useFilter('/people');
  const [editing, setEditing] = useState<Person | 'new'>();
  const url = query('/api/people', { search: filter.search, includeInactive: filter.inactive, page, pageSize: size });
  const { data, error, loading, reload } = useLoad(url, () => api<Page<Person>>(url));
  if (editing) return <Editor person={editing === 'new' ? undefined : editing} lookups={lookups} close={(saved) => { setEditing(undefined); if (saved) void reload(); }} />;
  return (
    <>
      <div className="row"><h1>People</h1>{canEdit && <button className="main" onClick={() => setEditing('new')}>Add person</button>}</div>
      <p className="quiet">People hold assets. They do not need a login.</p>
      <div className="filters">
        <label className="wide">Search<input type="search" value={typed} placeholder="Name, email or number" onChange={(e) => setTyped(e.target.value)} /></label>
        <label className="check"><input type="checkbox" checked={filter.inactive === 'true'} onChange={(e) => set({ inactive: e.target.checked ? 'true' : '' })} />Show inactive</label>
      </div>
      <Failure error={error} retry={reload} />
      <p className="quiet" aria-live="polite">{data ? `${data.total} found` : loading && !error ? 'Loading…' : ''}</p>
      {data && data.total > 0 && (
        <div className="scroll"><table aria-busy={loading}>
          <thead><tr><th>Name</th><th>Email</th><th>Number</th><th>Department</th><th>Assets</th>{canEdit && <th>Change</th>}</tr></thead>
          <tbody>{data.items.map((p) => (
            <tr key={p.id}>
              <td>{p.name}{!p.isActive && <span className="quiet"> (inactive)</span>}</td><td>{p.email}</td><td>{p.externalId}</td><td>{pathOf(lookups.departments, p.departmentId)}</td>
              <td><Link to={`/?custodianId=${p.id}`} go={go}>Assets held</Link></td>
              {canEdit && <td><button aria-label={`Edit ${p.name}`} onClick={() => setEditing(p)}>Edit</button></td>}
            </tr>))}</tbody>
        </table></div>
      )}
      {data?.total === 0 && <p>No one matches.</p>}
      {data && <Pager page={page} total={data.total} size={size} set={set} />}
    </>
  );
}

function Editor({ person: p, lookups, close }: { person?: Person; lookups: Lookups; close: (saved: boolean) => void }) {
  const [department, setDepartment] = useState(p?.departmentId ?? '');
  return (
    <RecordForm title={p ? `Edit ${p.name}` : 'Add person'} action={p ? 'Save changes' : 'Add person'} close={close}
      save={(read) => api(p ? `/api/people/${p.id}` : '/api/people', {
        method: p ? 'PUT' : 'POST', version: p?.version,
        body: { name: read('name'), email: read('email'), externalId: read('externalId'), departmentId: department || null, isActive: p ? read('isActive') === 'on' : true },
      })}>
      {p?.fromDirectory && <p className="full">This person comes from Entra ID. The next import replaces changes made here.</p>}
      <label>Name<input name="name" defaultValue={p?.name} required autoFocus /></label>
      <label>Email<input name="email" defaultValue={p?.email} /></label>
      <label>Employee or student number<input name="externalId" defaultValue={p?.externalId} /></label>
      <Choice label="Department" value={department} nodes={lookups.departments} all="None" onChange={setDepartment} />
      {p && <label className="check"><input type="checkbox" name="isActive" defaultChecked={p.isActive} />Can hold assets</label>}
    </RecordForm>
  );
}
