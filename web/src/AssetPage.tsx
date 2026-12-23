import { useEffect, useState, type FormEvent } from 'react';
import { ApiError, api, fieldsFor, file, pathOf, type AssetDetail, type Attachment, type Field, type History, type Lookups } from './api';
import { Link, messageOf, useLoad, type Go } from './App';
import { Choice, Mark, showDate } from './AssetsPage';

type Props = { id: string; lookups: Lookups; canEdit: boolean; go: Go };

export function AssetPage({ id, lookups, canEdit, go }: Props) {
  const [editing, setEditing] = useState(false);
  const { data, error, reload } = useLoad(id, () => api<AssetDetail>(`/api/assets/${id}`));
  const back = <p><Link to="/" go={go}>All assets</Link></p>;
  if (!data) return <>{back}{error ? <p role="alert" className="bad">{error} <button onClick={() => void reload()}>Try again</button></p> : <p>Loading…</p>}</>;
  const a = data.summary;
  if (editing) return <Editor asset={data} lookups={lookups} close={(saved) => { setEditing(false); if (saved) void reload(); }} />;
  const facts: [string, string | undefined][] = [
    ['Held by', a.custodian], ['Location', pathOf(lookups.locations, a.locationId) || a.location], ['Department', a.department], ['Category', a.category], ['Condition', a.condition],
    ['Serial number', a.serialNumber], ['Manufacturer', a.manufacturer], ['Model', a.model],
    ...data.fields.map((f): [string, string] => [f.name, f.type === 'Checkbox' ? (f.value === 'true' ? 'Yes' : 'No') : f.type === 'Date' ? showDate(f.value) : f.value]),
    ['Supplier', data.supplier], ['Purchased', showDate(data.purchaseDate)], ['Price', data.purchasePrice == null ? undefined : `${data.purchasePrice.toFixed(2)} ${data.currency}`],
    ['Warranty ends', showDate(a.warrantyExpiry)], ['Description', data.description], ['Notes', data.notes],
  ];
  return (
    <>
      {back}
      <div className="row"><span className="tag large">{a.tag}</span><Mark kind={a.statusKind} name={a.status} />{a.isArchived && <span>Archived</span>}
        {canEdit && !a.isArchived && <button className="main" onClick={() => setEditing(true)}>Edit</button>}</div>
      <h1>{a.name}</h1>
      <div className="columns">
        <section><h2>Details</h2><dl>{facts.filter(([, v]) => v).map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{v}</dd></div>)}</dl></section>
        <div><Photos id={a.id} /><Recent id={a.id} version={a.version} /></div>
      </div>
    </>
  );
}

function Photos({ id }: { id: string }) {
  const { data, error } = useLoad(id, () => api<Attachment[]>(`/api/assets/${id}/attachments`));
  return (
    <section><h2>Photos and documents</h2>
      {error && <p className="bad">{error}</p>}
      {data?.length === 0 && <p className="quiet">None yet. Add them from the phone or desktop app.</p>}
      <div className="photos">{data?.map((a) => <Thumb key={a.id} item={a} />)}</div>
    </section>
  );
}

/** Pictures need the sign-in header, so they are fetched here and not by the browser's image loader. */
function Thumb({ item }: { item: Attachment }) {
  const [url, setUrl] = useState('');
  const [error, setError] = useState('');
  useEffect(() => {
    if (!item.hasThumbnail) return;
    let made = '', gone = false;
    file(`/api/attachments/${item.id}/thumbnail`).then((b) => { if (!gone) setUrl((made = URL.createObjectURL(b))); }, () => {});
    return () => { gone = true; if (made) URL.revokeObjectURL(made); };
  }, [item.id, item.hasThumbnail]);
  const name = item.caption || item.fileName;
  return (
    <button className="thumb" title={error || `Save ${name}`} onClick={() => file(`/api/attachments/${item.id}/content`).then((b) => save(b, item.fileName), (e) => setError(messageOf(e)))}>
      {url ? <img src={url} alt={name} /> : name}
      {error && <span className="bad">{error}</span>}
    </button>
  );
}

export function save(blob: Blob, name: string) {
  const link = document.createElement('a');
  link.href = URL.createObjectURL(blob);
  link.download = name;
  link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 10_000);
}

function Recent({ id, version }: { id: string; version: number }) {
  const { data } = useLoad(`${id} ${version}`, () => api<History[]>(`/api/assets/${id}/history`));
  return (
    <section><h2>History</h2>
      <ul>{data?.slice(0, 10).map((h, i) => <li key={i}>{h.action[0]?.toUpperCase() + h.action.slice(1).replaceAll('_', ' ')}<br /><span className="quiet">{h.actor}, {new Date(h.at).toLocaleString()}</span></li>)}</ul>
    </section>
  );
}

function CustomInput({ field, value }: { field: Field; value?: string }) {
  const name = `field:${field.id}`;
  if (field.type === 'Select' || field.type === 'Checkbox') {
    const options = field.type === 'Checkbox' ? [['true', 'Yes'], ['false', 'No']] : field.options.map((o) => [o, o]);
    return <label>{field.name}<select name={name} defaultValue={value ?? ''} required={field.isRequired}><option value="" />{options.map(([v, t]) => <option key={v} value={v}>{t}</option>)}</select></label>;
  }
  const hint = { MultiSelect: `Separate with ; from: ${field.options.join(', ')}`, Currency: '12.50 AUD', DateTime: '2026-12-31T09:00:00+10:30' }[field.type];
  return <label>{field.name}<input name={name} type={field.type === 'Date' ? 'date' : 'text'} defaultValue={value} placeholder={hint} title={hint} required={field.isRequired} /></label>;
}

function Editor({ asset, lookups, close }: { asset: AssetDetail; lookups: Lookups; close: (saved: boolean) => void }) {
  const a = asset.summary;
  const [chosen, setChosen] = useState<Record<string, string | undefined>>({ categoryId: a.categoryId, locationId: a.locationId, departmentId: a.departmentId, supplierId: asset.supplierId });
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const pick = (key: string) => ({ value: chosen[key], onChange: (v: string) => setChosen((old) => ({ ...old, [key]: v || undefined })) });
  const custom = fieldsFor(lookups, chosen.categoryId);

  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    const text = (key: string) => String(form.get(key) ?? '').trim() || null;
    setBusy(true);
    setError('');
    try {
      await api(`/api/assets/${a.id}`, {
        method: 'PUT', version: a.version,
        body: {
          ...Object.fromEntries(['tag', 'name', 'statusId', 'condition', 'manufacturer', 'model', 'serialNumber', 'description', 'notes', 'purchaseDate', 'currency', 'warrantyExpiry'].map((k) => [k, text(k)])),
          purchasePrice: text('purchasePrice') === null ? null : Number(text('purchasePrice')),
          ...chosen, custodianId: a.custodianId, parentId: asset.parentId,
          fields: Object.fromEntries(custom.map((f) => [f.id, text(`field:${f.id}`)])),
        },
      });
      close(true);
    } catch (e) {
      setError(e instanceof ApiError && e.code === 'conflict' ? 'Someone else changed this asset while you were editing. Copy anything you need, cancel, and open it again.' : messageOf(e));
      setBusy(false);
    }
  }
  const input = (name: string, label: string, value?: string | number, more?: object) => <label>{label}<input name={name} defaultValue={value ?? ''} {...more} /></label>;
  return (
    <form onSubmit={submit}>
      <h1>Edit {a.tag}</h1>
      {error && <p role="alert" className="bad">{error}</p>}
      <div className="form">
        {input('tag', 'Asset tag', a.tag, { required: true })}
        {input('name', 'Name', a.name, { required: true })}
        <Choice label="Category" nodes={lookups.categories} all="Choose" required {...pick('categoryId')} />
        <label>Status<select name="statusId" defaultValue={a.statusId}>{lookups.statuses.filter((s) => s.isActive || s.id === a.statusId).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
        <label>Condition<select name="condition" defaultValue={a.condition}>{['New', 'Good', 'Fair', 'Poor', 'Broken'].map((c) => <option key={c}>{c}</option>)}</select></label>
        <Choice label="Location" nodes={lookups.locations} all="None" {...pick('locationId')} />
        <Choice label="Department" nodes={lookups.departments} all="None" {...pick('departmentId')} />
        {input('serialNumber', 'Serial number', a.serialNumber)}
        {input('manufacturer', 'Manufacturer', a.manufacturer)}
        {input('model', 'Model', a.model)}
        {custom.map((f) => <CustomInput key={f.id} field={f} value={asset.fields.find((v) => v.fieldId === f.id)?.value} />)}
        <Choice label="Supplier" nodes={lookups.suppliers} all="None" {...pick('supplierId')} />
        {input('purchaseDate', 'Purchase date', asset.purchaseDate, { type: 'date' })}
        {input('purchasePrice', 'Purchase price', asset.purchasePrice, { type: 'number', step: 'any', min: 0 })}
        {input('currency', 'Currency', asset.currency, { maxLength: 3, placeholder: 'AUD' })}
        {input('warrantyExpiry', 'Warranty ends', a.warrantyExpiry, { type: 'date' })}
        <label className="full">Description<textarea name="description" rows={3} defaultValue={asset.description} /></label>
        <label className="full">Notes<textarea name="notes" rows={3} defaultValue={asset.notes} /></label>
      </div>
      <div className="row"><button className="main" disabled={busy}>Save changes</button><button type="button" onClick={() => close(false)}>Cancel</button></div>
    </form>
  );
}
