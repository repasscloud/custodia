import { useState } from 'react';
import { api, pathOf, type Field, type FieldSet, type Lookups } from './api';
import { messageOf, useLoad, type Go } from './App';
import { Choice } from './AssetsPage';
import { Failure, RecordForm } from './parts';
import { ListTabs } from './PlacesPage';

const types: [string, string][] = [
  ['Text', 'Text'], ['Integer', 'Whole number'], ['Decimal', 'Number'], ['Currency', 'Amount and currency'], ['Date', 'Date'], ['DateTime', 'Date and time'],
  ['Checkbox', 'Yes or no'], ['Select', 'One choice from a list'], ['MultiSelect', 'Several choices from a list'], ['Url', 'Web address'], ['Reference', 'Record ID'],
];
const typeName = (type: string) => types.find(([t]) => t === type)?.[1] ?? type;
const hasOptions = (type: string) => type === 'Select' || type === 'MultiSelect';

export function FieldsPage({ lookups, canEdit, canAddSets, go, changed }: { lookups: Lookups; canEdit: boolean; canAddSets: boolean; go: Go; changed: () => Promise<void> }) {
  const [doing, setDoing] = useState<Field | 'new' | 'sets'>();
  const [stale, setStale] = useState('');
  const [said, setSaid] = useState('');
  // The change is already saved, so a failure here must not look like one that needs saving again.
  const refresh = () => changed().then(() => setStale(''), (e) => setStale(`Your change is saved, but the list could not be refreshed. ${messageOf(e)}`));
  const close = async (saved: boolean, message = '') => { if (saved) await refresh(); setSaid(message); setDoing(undefined); };
  if (doing === 'sets') return <Sets close={close} />;
  if (doing) return <Editor field={doing === 'new' ? undefined : doing} lookups={lookups} close={close} />;
  return (
    <>
      <ListTabs current="fields" go={go} />
      <div className="row"><h1>Custom fields</h1>{canEdit && <button className="main" onClick={() => setDoing('new')}>Add field</button>}{canAddSets && <button onClick={() => setDoing('sets')}>Add ready-made fields</button>}</div>
      <Failure error={stale} retry={refresh} />
      {said && <p role="status">{said}</p>}
      {lookups.fields.length === 0 ? <p>Custom fields record details that only your organisation needs, such as RAM or registration number.</p> : (
        <div className="scroll"><table>
          <thead><tr><th>Name</th><th>Type</th><th>For</th><th>Rules</th>{canEdit && <th>Change</th>}</tr></thead>
          <tbody>{lookups.fields.map((f) => (
            <tr key={f.id}><td>{f.name}{!f.isActive && <span className="quiet"> (not in use)</span>}</td><td title={f.options.join(', ')}>{typeName(f.type)}</td><td>{f.categoryId ? pathOf(lookups.categories, f.categoryId) : 'All categories'}</td>
              <td>{[f.isRequired && 'Must be filled in', f.isUnique && 'No two the same'].filter(Boolean).join(', ')}</td>{canEdit && <td><button aria-label={`Edit ${f.name}`} onClick={() => setDoing(f)}>Edit</button></td>}</tr>))}</tbody>
        </table></div>
      )}
    </>
  );
}

function Editor({ field: f, lookups, close }: { field?: Field; lookups: Lookups; close: (saved: boolean) => void }) {
  const [type, setType] = useState(f?.type ?? 'Text');
  const [category, setCategory] = useState(f?.categoryId ?? '');
  return (
    <RecordForm title={f ? `Edit ${f.name}` : 'Add custom field'} action={f ? 'Save changes' : 'Add field'} close={close} save={(read) => api(f ? `/api/custom-fields/${f.id}` : '/api/custom-fields', {
      method: f ? 'PUT' : 'POST', version: f?.version,
      body: {
        name: read('name'), type, categoryId: category || null, options: hasOptions(type) ? (read('options') ?? '').split('\n').map((o) => o.trim()).filter(Boolean) : [],
        isRequired: read('isRequired') === 'on', isUnique: read('isUnique') === 'on', isActive: f ? read('isActive') === 'on' : true,
        // Not shown here, so sent back as they were.
        ...(f && { isSearchable: f.isSearchable, isFilterable: f.isFilterable, sortOrder: f.sortOrder }),
      },
    })}>
      <label>Name<input name="name" defaultValue={f?.name} maxLength={100} required autoFocus /></label>
      {f ? <p className="full quiet">{typeName(f.type)}, {f.categoryId ? `for ${pathOf(lookups.categories, f.categoryId)}` : 'for all categories'}. These cannot be changed, because assets may already have values.</p> : <>
        <label>Type<select value={type} onChange={(e) => setType(e.target.value)}>{types.map(([t, name]) => <option key={t} value={t}>{name}</option>)}</select></label>
        <Choice label="Only for" nodes={lookups.categories} all="All categories" value={category} onChange={setCategory} />
      </>}
      {hasOptions(type) && <label className="full">Choices, one on each line<textarea name="options" rows={5} defaultValue={f?.options.join('\n')} required /></label>}
      <label className="check"><input type="checkbox" name="isRequired" defaultChecked={f?.isRequired} />Must be filled in</label>
      <label className="check"><input type="checkbox" name="isUnique" defaultChecked={f?.isUnique} />No two assets may have the same value</label>
      {f && <label className="check"><input type="checkbox" name="isActive" defaultChecked={f.isActive} />In use</label>}
    </RecordForm>
  );
}

/** The server's ready-made categories and fields. Everything that would be added is listed first. */
function Sets({ close }: { close: (saved: boolean, message?: string) => void }) {
  const [id, setId] = useState('');
  const { data, error, reload } = useLoad('sets', () => api<FieldSet[]>('/api/field-sets'));
  if (!data) return error ? <><Failure error={error} retry={reload} /><button onClick={() => close(false)}>Back</button></> : <p>Loading…</p>;
  const set = data.find((s) => s.id === id);
  const adds = set?.categories.map((c) => ({ ...c, fields: c.fields.filter((f) => f.isNew) })).filter((c) => c.isNew || c.fields.length > 0) ?? [];
  let message = '';
  return (
    <RecordForm title="Add ready-made fields" action="Add these" close={(saved) => close(saved, message)} save={async () => {
      if (adds.length === 0) throw new Error(set ? 'There is nothing to add.' : 'Choose a kind of organisation.');
      const done = await api<{ categories: number; fields: number }>(`/api/field-sets/${id}`, { method: 'POST' });
      message = `Added. Categories: ${done.categories}. Fields: ${done.fields}.`;
    }}>
      <label className="full">Kind of organisation<select value={id} onChange={(e) => setId(e.target.value)}><option value="">Choose one</option>{data.map((s) => <option key={s.id} value={s.id}>{s.name}: {s.description}</option>)}</select></label>
      {set && adds.length === 0 && <p className="full">Everything in it is already here.</p>}
      {adds.length > 0 && <div className="full"><p>This adds:</p><ul>{adds.map((c) => <li key={c.name}>{c.name}{c.isNew && ' (new category)'}{c.fields.length > 0 && `: ${c.fields.map((f) => f.name).join(', ')}`}</li>)}</ul><p className="quiet">Nothing that is already here is changed. Afterwards you can edit these, or stop using them.</p></div>}
    </RecordForm>
  );
}
