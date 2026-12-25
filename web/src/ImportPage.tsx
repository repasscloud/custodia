import { useState } from 'react';
import { api, file, type ImportJob, type ImportOptions, type ImportResult, type ImportUndo, type ImportUpload, type Layout, type Lookups } from './api';
import { messageOf, useLoad } from './App';
import { Choice, showDate } from './AssetsPage';
import { Failure, RecordForm } from './parts';
import { save } from './AssetPage';

const steps = ['Upload', 'Match columns', 'Check', 'Done'];
type Can = (permission: string) => boolean;

/** Upload, match columns, check, import. Nothing in the register changes until the last step. */
export function ImportPage({ lookups, can, changed }: { lookups: Lookups; can: Can; changed: () => Promise<void> }) {
  const [step, setStep] = useState(0);
  const [upload, setUpload] = useState<ImportUpload>();
  const [options, setOptions] = useState<ImportOptions>();
  const [layouts, setLayouts] = useState<Layout[]>([]);
  const [layout, setLayout] = useState<Layout>();
  const [result, setResult] = useState<ImportResult>();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [saving, setSaving] = useState(false);
  const change = (part: Partial<ImportOptions>) => setOptions((old) => ({ ...old!, ...part }));

  async function run(work: () => Promise<void>) {
    setBusy(true);
    setError('');
    try { await work(); } catch (e) { setError(messageOf(e)); }
    setBusy(false);
  }
  const choose = (chosen: File) => run(async () => {
    const body = new FormData();
    body.append('file', chosen);
    const reply = await api<ImportUpload>('/api/imports', { method: 'POST', body });
    setLayouts(await api<Layout[]>('/api/import-presets'));
    setLayout(undefined);
    setUpload(reply);
    setOptions({ mapping: reply.suggestedMapping, mode: 'Upsert', dateFormat: 'yyyy-MM-dd', createMissing: can('structure.write'), skipInvalidRows: false });
    setStep(1);
  });
  const act = (what: 'preview' | 'commit') => run(async () => {
    setResult(await api<ImportResult>(`/api/imports/${upload!.id}/${what}`, { method: 'POST', body: options }));
    setStep(what === 'preview' ? 2 : 3);
    if (what === 'commit') await changed();
  });

  /** Fills in what this file and server still have. Leaving out problem rows is never remembered: it is decided for each file. */
  function apply(chosen?: Layout) {
    setLayout(chosen);
    if (!chosen) return;
    const known = new Set(upload!.targets.map((t) => t.target));
    const saved = new Map(Object.entries(chosen.options.mapping).map(([column, target]) => [column.toLowerCase(), target]));
    const { mode, dateFormat, createMissing, defaultCategoryId, defaultStatusId } = chosen.options;
    change({
      mapping: Object.fromEntries(upload!.columns.map((c) => [c, saved.get(c.toLowerCase()) ?? '']).filter(([, target]) => known.has(target!))),
      mode, dateFormat, createMissing: createMissing && can('structure.write'),
      defaultCategoryId: lookups.categories.some((c) => c.id === defaultCategoryId && c.isActive) ? defaultCategoryId : null,
      defaultStatusId: lookups.statuses.some((s) => s.id === defaultStatusId && s.isActive) ? defaultStatusId : null,
    });
  }
  const reloadLayouts = async (name?: string) => {
    const all = await api<Layout[]>('/api/import-presets');
    setLayouts(all);
    setLayout(all.find((l) => l.name.toLowerCase() === name?.toLowerCase()));
  };

  if (saving && options) return <SaveLayout layouts={layouts} layout={layout} options={options} close={(name) => { setSaving(false); if (name) void run(() => reloadLayouts(name)); }} />;
  return (
    <>
      <h1>Import assets</h1>
      <ol className="steps">{steps.map((name, i) => <li key={name} aria-current={i === step ? 'step' : undefined}>{i + 1}. {name}</li>)}</ol>
      <Failure error={error} />
      {step === 0 && (
        <>
          <section><h2>Choose a CSV or Excel file</h2>
            <p className="quiet">The first row must hold column names. Only the asset tag and name are needed to start. You will see every change before anything is saved.</p>
            <label>Spreadsheet<input type="file" accept=".csv,.xlsx" disabled={busy} onChange={(e) => { const chosen = e.target.files?.[0]; e.target.value = ''; if (chosen) void choose(chosen); }} /></label>
            {busy && <p role="status">Reading the file…</p>}
          </section>
          <Earlier canUndo={can('assets.archive')} />
        </>
      )}
      {/* Locked while the file is checked, so that what is imported later is what was checked. */}
      {step === 1 && upload && options && (
        <fieldset className="plain" disabled={busy}>
          <section><h2>{upload.fileName}: {upload.rows} rows</h2>
            <div className="filters">
              {layouts.length > 0 && <label>Saved layout<select value={layout?.id ?? ''} onChange={(e) => apply(layouts.find((l) => l.id === e.target.value))}><option value="">None</option>{layouts.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}</select></label>}
              <button disabled={busy || Object.keys(options.mapping).length === 0} onClick={() => setSaving(true)}>Save this layout</button>
              {layout && <DeleteLayout key={layout.id} layout={layout} busy={busy} remove={() => run(async () => { await api(`/api/import-presets/${layout.id}`, { method: 'DELETE' }); await reloadLayouts(); })} />}
            </div>
            <Absent layout={layout} columns={upload.columns} />
            <div className="scroll"><table>
              <thead><tr><th>Column</th><th>Examples</th><th>Goes into</th></tr></thead>
              <tbody>{upload.columns.map((column, i) => (
                <tr key={column}><td>{column}</td><td className="quiet">{upload.sample.map((r) => r[i]).filter(Boolean).slice(0, 3).join(', ')}</td>
                  <td><select aria-label={`${column} goes into`} value={options.mapping[column] ?? ''} onChange={(e) => {
                    // One field can only be filled from one column.
                    const rest = Object.entries(options.mapping).filter(([c, target]) => c !== column && target !== e.target.value);
                    change({ mapping: Object.fromEntries(e.target.value ? [...rest, [column, e.target.value]] : rest) });
                  }}><option value="">Leave out</option>{upload.targets.map((t) => <option key={t.target} value={t.target}>{t.label}{t.required && ' (required)'}</option>)}</select></td></tr>))}</tbody>
            </table></div>
          </section>
          <section><h2>Options</h2><div className="form">
            <label>When a tag already exists<select value={options.mode} onChange={(e) => change({ mode: e.target.value })}>
              <option value="Upsert">Update it, and add the rest</option><option value="Create">Report a problem, and only add new assets</option><option value="Update">Update it, and never add assets</option></select></label>
            <label>Dates are written as<select value={options.dateFormat} onChange={(e) => change({ dateFormat: e.target.value })}>
              <option value="yyyy-MM-dd">2026-12-31 (year first)</option><option value="dd/MM/yyyy">31/12/2026 (day first)</option><option value="MM/dd/yyyy">12/31/2026 (month first)</option></select></label>
            <Choice label="Category when a row has none" all="None" nodes={lookups.categories} value={options.defaultCategoryId ?? ''} onChange={(v) => change({ defaultCategoryId: v || null })} />
            <label>Status when a row has none<select value={options.defaultStatusId ?? ''} onChange={(e) => change({ defaultStatusId: e.target.value || null })}><option value="">Available</option>{lookups.statuses.filter((s) => s.isActive).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
            {can('structure.write') && <label className="check full"><input type="checkbox" checked={options.createMissing} onChange={(e) => change({ createMissing: e.target.checked })} />Add categories, locations, departments, suppliers and people that are missing</label>}
          </div></section>
          <div className="row"><button disabled={busy} onClick={() => setStep(0)}>Choose another file</button><button className="main" disabled={busy} onClick={() => void act('preview')}>Check the file</button></div>
        </fieldset>
      )}
      {step === 2 && result && options && (
        <>
          <section><h2>What will happen</h2><p>{result.created} added, {result.updated} updated, {result.unchanged} unchanged, <span className={result.invalid ? 'bad' : ''}>{result.invalid} with problems</span>.</p></section>
          {result.errors.length > 0 && (
            <section><h2>Problems to fix</h2>
              <ul>{result.errors.slice(0, 20).map((e, i) => <li key={i}>Row {e.row}{e.tag && ` (${e.tag})`}: {e.message}</li>)}</ul>
              {result.errors.length > 20 && <p className="quiet">and {result.errors.length - 20} more</p>}
              <button disabled={busy} onClick={() => void run(async () => save(await file(`/api/imports/${upload!.id}/errors.csv`, { method: 'POST', body: options }), 'import-problems.csv'))}>Save as CSV</button>
              <label className="check"><input type="checkbox" disabled={busy} checked={options.skipInvalidRows} onChange={(e) => change({ skipInvalidRows: e.target.checked })} />Leave these rows out and import the rest</label>
            </section>
          )}
          {result.willCreate.length > 0 && <section><h2>New list entries</h2><ul>{result.willCreate.slice(0, 40).map((name) => <li key={name}>{name}</li>)}</ul>{result.willCreate.length > 40 && <p className="quiet">and {result.willCreate.length - 40} more</p>}</section>}
          {result.sample.length > 0 && <section><h2>First rows</h2><ul>{result.sample.slice(0, 10).map((r) => <li key={r.row}><span className="tag">{r.tag}</span> {r.name} <span className="quiet">{r.action}</span></li>)}</ul></section>}
          <div className="row"><button disabled={busy} onClick={() => { change({ skipInvalidRows: false }); setStep(1); }}>Back to columns</button>
            <button className="main" disabled={busy || result.created + result.updated === 0 || (result.invalid > 0 && !options.skipInvalidRows)} onClick={() => void act('commit')}>Import {result.created + result.updated} assets</button></div>
        </>
      )}
      {step === 3 && result && <section><h2>Import finished</h2><p>{result.created} assets added, {result.updated} updated, {result.invalid} rows left out.</p><button className="main" onClick={() => { setUpload(undefined); setResult(undefined); setStep(0); }}>Import another file</button></section>}
    </>
  );
}

function Absent({ layout, columns }: { layout?: Layout; columns: string[] }) {
  const here = new Set(columns.map((c) => c.toLowerCase()));
  const absent = Object.keys(layout?.options.mapping ?? {}).filter((c) => !here.has(c.toLowerCase()));
  return absent.length > 0 && <p className="quiet">Not in this file: {absent.join(', ')}</p>;
}

function DeleteLayout({ layout, busy, remove }: { layout: Layout; busy: boolean; remove: () => Promise<void> }) {
  const [asking, setAsking] = useState(false);
  if (!asking) return <button disabled={busy} onClick={() => setAsking(true)}>Delete layout</button>;
  return <><span>Delete "{layout.name}" for everyone?</span><button disabled={busy} onClick={() => void remove()}>Yes, delete</button><button disabled={busy} onClick={() => setAsking(false)}>Keep it</button></>;
}

function SaveLayout({ layouts, layout, options, close }: { layouts: Layout[]; layout?: Layout; options: ImportOptions; close: (name?: string) => void }) {
  const [name, setName] = useState(layout?.name ?? '');
  const old = layouts.find((l) => l.name.toLowerCase() === name.trim().toLowerCase());
  return (
    <RecordForm title="Save this layout" action={old ? 'Replace layout' : 'Save layout'} close={(saved) => close(saved ? name.trim() : undefined)}
      save={() => api(old ? `/api/import-presets/${old.id}` : '/api/import-presets', { method: old ? 'PUT' : 'POST', version: old?.version, body: { name: name.trim(), options: { ...options, skipInvalidRows: false } } })}>
      <label>Name<input value={name} onChange={(e) => setName(e.target.value)} required autoFocus /></label>
      <p className="full quiet">{old ? `"${old.name}" is already saved, and will be replaced. ` : ''}Everyone who imports uses the same layouts.</p>
    </RecordForm>
  );
}

function Earlier({ canUndo }: { canUndo: boolean }) {
  const { data, error, reload } = useLoad('imports', () => api<ImportJob[]>('/api/imports'));
  const [asking, setAsking] = useState<{ job: ImportJob; plan: ImportUndo }>();
  const [problem, setProblem] = useState('');
  const [said, setSaid] = useState('');
  const [busy, setBusy] = useState(false);
  // The server is asked first, so the question says exactly what will happen.
  const undo = async (job: ImportJob, check: boolean) => {
    setBusy(true);
    setProblem('');
    setSaid('');
    try {
      const reply = await api<ImportUndo>(`/api/imports/${job.id}/undo${check ? '?check=true' : ''}`, { method: 'POST' });
      setAsking(check ? { job, plan: reply } : undefined);
      if (!check) { setSaid(`Import undone: ${reply.restored} put back, ${reply.archived} archived, ${reply.skipped} left as they are.`); await reload(); }
    } catch (e) { setAsking(undefined); setProblem(messageOf(e)); }
    setBusy(false);
  };
  const done = data?.filter((j) => j.status !== 'Uploaded').slice(0, 20);
  return (
    <section><h2>Earlier imports</h2>
      <Failure error={error} retry={reload} />
      <Failure error={problem} />
      <p role="status">{said}</p>
      {done?.length === 0 && <p className="quiet">None yet.</p>}
      <ul>{done?.map((j) => (
        <li key={j.id}>{j.fileName}<br /><span className="quiet">{j.created} added, {j.updated} updated, {j.skipped} skipped. {j.createdBy}, {showDate(j.committedAt ?? j.createdAt)}{j.status === 'Undone' && '. Undone'}</span>
          {canUndo && j.status === 'Committed' && asking?.job.id !== j.id && <> <button disabled={busy} aria-label={`Undo ${j.fileName}`} onClick={() => void undo(j, true)}>Undo</button></>}
          {asking?.job.id === j.id && (
            <div role="group" aria-label="Undo this import?">
              {asking.plan.restored > 0 && <p>Assets that get their earlier values back: {asking.plan.restored}.</p>}
              {asking.plan.archived > 0 && <p>Added assets that are archived: {asking.plan.archived}.</p>}
              {asking.plan.skipped > 0 && <p>Assets left as they are, because they have changed since or cannot be put back: {asking.plan.skipped} ({asking.plan.problems.slice(0, 5).map((p) => p.tag ?? 'one you cannot see').join(', ')}{asking.plan.skipped > 5 && ' and more'}).</p>}
              <p>Categories, locations and people that it added stay. An import can be undone only once.</p>
              <button disabled={busy} onClick={() => void undo(j, false)}>Undo import</button> <button disabled={busy} onClick={() => setAsking(undefined)}>Keep it</button>
            </div>
          )}
        </li>))}</ul>
    </section>
  );
}
