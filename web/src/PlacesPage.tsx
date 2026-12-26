import { useState } from 'react';
import { api, type Lookups, type Node } from './api';
import { Link, messageOf, type Go } from './App';
import { Choice } from './AssetsPage';
import { Failure, RecordForm } from './parts';

export const lists = {
  locations: { title: 'Locations', one: 'location' },
  departments: { title: 'Departments', one: 'department' },
  categories: { title: 'Categories', one: 'category' },
  suppliers: { title: 'Suppliers', one: 'supplier' },
} as const;
export type List = keyof typeof lists;
const kinds = ['Site', 'Building', 'Floor', 'Room', 'Storage', 'Transit', 'Other'];

export const ListTabs = ({ current, go }: { current: List | 'fields'; go: Go }) => (
  <nav aria-label="Lists">{(Object.keys(lists) as List[]).map((l) => <Link key={l} to={`/places/${l}`} go={go} current={l === current}>{lists[l].title}</Link>)}
    <Link to="/places/fields" go={go} current={current === 'fields'}>Custom fields</Link></nav>
);

/** Every record under its parent, with its depth. A record whose parent is missing, or in a loop, still shows. */
export function inOrder(nodes: Node[]): { node: Node; depth: number }[] {
  const found: { node: Node; depth: number }[] = [], seen = new Set<string>(), ids = new Set(nodes.map((n) => n.id));
  const sorted = [...nodes].sort((a, b) => a.name.localeCompare(b.name));
  const add = (node: Node, depth: number) => {
    if (seen.has(node.id)) return;
    seen.add(node.id);
    found.push({ node, depth });
    for (const child of sorted) if (child.parentId === node.id) add(child, depth + 1);
  };
  for (const n of sorted) if (!n.parentId || !ids.has(n.parentId)) add(n, 0);
  for (const n of sorted) add(n, 0);
  return found;
}

export function PlacesPage({ list, lookups, canEdit, go, changed }: { list: List; lookups: Lookups; canEdit: boolean; go: Go; changed: () => Promise<void> }) {
  const [editing, setEditing] = useState<Partial<Node>>();
  const [stale, setStale] = useState('');
  // The change is already saved, so a failure here must not look like one that needs saving again.
  const refresh = () => changed().then(() => setStale(''), (e) => setStale(`Your change is saved, but the list could not be refreshed. ${messageOf(e)}`));
  const { title, one } = lists[list], nodes = lookups[list];
  if (editing) return <Editor list={list} node={editing} nodes={nodes} close={async (saved) => { if (saved) await refresh(); setEditing(undefined); }} />;
  return (
    <>
      <ListTabs current={list} go={go} />
      <div className="row"><h1>{title}</h1>{canEdit && <button className="main" onClick={() => setEditing({})}>Add {one}</button>}</div>
      <Failure error={stale} retry={refresh} />
      {nodes.length === 0 && <p>None yet.</p>}
      {nodes.length > 0 && (
        <div className="scroll"><table>
          <thead><tr><th>Name</th>{list === 'locations' && <th>Kind</th>}<th>Assets</th>{canEdit && <th>Change</th>}</tr></thead>
          <tbody>{inOrder(nodes).map(({ node: n, depth }) => (
            <tr key={n.id}>
              <td style={{ paddingLeft: `${0.8 + depth * 1.4}rem` }}>{n.name}{!n.isActive && <span className="quiet"> (not in use)</span>}</td>
              {list === 'locations' && <td>{n.kind}</td>}
              <td>{list === 'suppliers' ? '' : <Link to={`/?${{ locations: 'locationId', departments: 'departmentId', categories: 'categoryId' }[list]}=${n.id}`} go={go}>Show assets</Link>}</td>
              {canEdit && (
                <td>
                  <button aria-label={`Edit ${n.name}`} onClick={() => setEditing(n)}>Edit</button>{' '}
                  {list !== 'suppliers' && <button aria-label={`Add inside ${n.name}`} onClick={() => setEditing({ parentId: n.id })}>Add inside</button>}
                </td>
              )}
            </tr>))}</tbody>
        </table></div>
      )}
    </>
  );
}

function Editor({ list, node: n, nodes, close }: { list: List; node: Partial<Node>; nodes: Node[]; close: (saved: boolean) => void }) {
  const [parent, setParent] = useState(n.parentId ?? '');
  const { one } = lists[list], path = `/api/${list}`;
  // It cannot go inside itself or anything below it.
  const below = new Set([n.id]);
  for (const { node } of inOrder(nodes)) if (node.parentId && below.has(node.parentId)) below.add(node.id);
  return (
    <RecordForm title={n.id ? `Edit ${n.name}` : `Add ${one}`} action={n.id ? 'Save changes' : `Add ${one}`} close={close}
      remove={n.id ? () => api(`${path}/${n.id}`, { method: 'DELETE', version: n.version }) : undefined}
      save={(read) => api(n.id ? `${path}/${n.id}` : path, {
        method: n.id ? 'PUT' : 'POST', version: n.version,
        body: { name: read('name'), parentId: parent || null, kind: read('kind'), isActive: n.id ? read('isActive') === 'on' : true },
      })}>
      <label>Name<input name="name" defaultValue={n.name} required autoFocus /></label>
      {list !== 'suppliers' && <Choice label="Inside" value={parent} nodes={nodes} exclude={below} all="Nothing, it is at the top" onChange={setParent} />}
      {list === 'locations' && <label>Kind<select name="kind" defaultValue={n.kind ?? 'Other'}>{kinds.map((k) => <option key={k}>{k}</option>)}</select></label>}
      {n.id && <label className="check"><input type="checkbox" name="isActive" defaultChecked={n.isActive} />In use</label>}
    </RecordForm>
  );
}
