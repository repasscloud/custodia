import { useState } from 'react';
import { ApiError, api, file, hex, type Attachment } from './api';
import { messageOf, useLoad } from './App';
import { save } from './AssetPage';
import { Picture } from './AssetsPage';
import { Failure, RecordForm } from './parts';

const kinds = [['Photo', 'Photo'], ['SerialLabel', 'Serial label'], ['Damage', 'Damage'], ['Condition', 'Condition'], ['Document', 'Document']] as const;
const kindName = (kind: string) => kinds.find(([k]) => k === kind)?.[1] ?? kind;
const maxBytes = 20 * 1024 * 1024;
const nameOf = (a: Attachment) => a.caption || a.fileName;

type Props = { id: string; mainId?: string; canAdd: boolean; canDelete: boolean; changed: () => unknown };

/** An asset's photos and documents. One at a time is open, to look at or change. */
export function Photos({ id, mainId, canAdd, canDelete, changed }: Props) {
  const { data, error, reload } = useLoad(id, () => api<Attachment[]>(`/api/assets/${id}/attachments`));
  const [adding, setAdding] = useState<Chosen>();
  const [openId, setOpenId] = useState<string>();
  const [tooBig, setTooBig] = useState('');
  const open = data?.find((a) => a.id === openId);
  const done = async () => { await Promise.all([reload(), changed()]); };

  function choose(chosen: File) {
    setTooBig(chosen.size > maxBytes ? `${chosen.name} is larger than 20 MB.` : '');
    // Made once for each file and sent again with every try, so the server never keeps it twice.
    if (chosen.size <= maxBytes) { setOpenId(undefined); setAdding({ file: chosen, uploadId: hex(crypto.getRandomValues(new Uint8Array(16))) }); }
  }
  return (
    <section><h2>Photos and documents</h2>
      <Failure error={error} retry={reload} />
      <Failure error={tooBig} />
      {data?.length === 0 && !adding && <p className="quiet">None yet.</p>}
      <div className="photos">{data?.map((a) => (
        <button key={a.id} className="thumb" aria-expanded={a.id === openId} onClick={() => { setAdding(undefined); setOpenId(a.id === openId ? undefined : a.id); }}>
          {a.hasThumbnail ? <Picture id={a.id} alt={nameOf(a)} /> : nameOf(a)}
          {a.id === mainId && <span className="on-photo">Main</span>}
        </button>))}
      </div>
      {canAdd && !adding && (
        <label className="add-file">Add a photo or PDF
          {/* Naming JPEG makes an iPhone hand one over instead of HEIC, which the server refuses. */}
          <input type="file" accept="image/jpeg,image/png,image/webp,application/pdf" onChange={(e) => { const chosen = e.target.files?.[0]; e.target.value = ''; if (chosen) choose(chosen); }} />
        </label>)}
      {adding && <Add key={adding.uploadId} assetId={id} chosen={adding} close={(saved) => { setAdding(undefined); if (saved) void done(); }} />}
      {open && <Open key={open.id} item={open} isMain={open.id === mainId} canChange={canAdd} canDelete={canDelete} close={() => setOpenId(undefined)} done={done} />}
    </section>
  );
}

type Chosen = { file: File; uploadId: string };

function Add({ assetId, chosen, close }: { assetId: string; chosen: Chosen; close: (saved: boolean) => void }) {
  const isPdf = chosen.file.type === 'application/pdf' || /\.pdf$/i.test(chosen.file.name);
  return (
    <RecordForm title={`Add ${chosen.file.name}`} action="Upload" close={close} save={(read) => {
      const body = new FormData();
      body.set('file', chosen.file);
      body.set('uploadId', chosen.uploadId);
      body.set('kind', isPdf ? 'Document' : read('kind')!);
      const caption = read('caption');
      if (caption) body.set('caption', caption);
      return api(`/api/assets/${assetId}/attachments`, { method: 'POST', body });
    }}>
      {!isPdf && <Kind />}
      <Caption />
    </RecordForm>
  );
}

const Kind = ({ value = 'Photo' }: { value?: string }) => <label>Type<select name="kind" defaultValue={value}>{kinds.map(([k, name]) => <option key={k} value={k}>{name}</option>)}</select></label>;
const Caption = ({ value }: { value?: string }) => <label>Caption<input name="caption" defaultValue={value} maxLength={500} /></label>;

function Open({ item, isMain, canChange, canDelete, close, done }: { item: Attachment; isMain: boolean; canChange: boolean; canDelete: boolean; close: () => void; done: () => Promise<void> }) {
  const [editing, setEditing] = useState<'change' | 'delete'>();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  async function run(work: () => Promise<unknown>) {
    setBusy(true);
    setError('');
    try { await work(); } catch (e) {
      setError(messageOf(e));
      if (e instanceof ApiError && e.code === 'conflict') await done();
    }
    setBusy(false);
  }
  const path = `/api/attachments/${item.id}`;
  const closeForm = (saved: boolean) => { setEditing(undefined); if (saved) void done(); };
  if (editing === 'delete') return (
    <RecordForm title={`Delete ${nameOf(item)}?`} action="Yes, delete" close={closeForm} save={() => api(path, { method: 'DELETE', version: item.version })}>
      <p className="full">This cannot be undone.</p>
    </RecordForm>
  );
  if (editing) return (
    <RecordForm title={`Change ${nameOf(item)}`} action="Save" close={closeForm} save={(read) => api(path, { method: 'PUT', version: item.version, body: { kind: read('kind'), caption: read('caption') } })}>
      <Kind value={item.kind} />
      <Caption value={item.caption} />
    </RecordForm>
  );
  return (
    <div className="open-photo">
      {item.hasThumbnail && <Picture id={item.id} alt={nameOf(item)} full />}
      <p>{nameOf(item)}<br /><span className="quiet">{kindName(item.kind)}, added {new Date(item.createdAt).toLocaleString()}{item.addedBy && ` by ${item.addedBy}`}</span></p>
      <Failure error={error} />
      <div className="row">
        {canChange && item.hasThumbnail && !isMain && <button disabled={busy} onClick={() => void run(async () => { await api(`${path}/main`, { method: 'POST', version: item.version }); await done(); })}>Make main photo</button>}
        <button disabled={busy} onClick={() => void run(async () => save(await file(`${path}/content`), item.fileName))}>Save a copy</button>
        {canChange && <button disabled={busy} onClick={() => setEditing('change')}>Change</button>}
        {canDelete && <button disabled={busy} onClick={() => setEditing('delete')}>Delete</button>}
        <button onClick={close}>Close</button>
      </div>
    </div>
  );
}
