import { useState } from 'react';
import { api, query, type Asset, type Job, type Lookups, type Page, type Plan } from './api';
import { Link, useLoad, type Go } from './App';
import { Choice, showDate } from './AssetsPage';
import { Failure, Headings, Pager, RecordForm, useFilter } from './parts';

const size = 50;
const kinds = ['Service', 'Inspection', 'Calibration', 'Certification'];
type On = { id: string; tag: string };
type Doing = { finish: Job } | { cancel: Job } | { start: Plan } | { repair: On } | { plan: Plan | undefined; on: On };

const today = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };
const every = (months?: number) => (months ? (months === 1 ? 'every month' : `every ${months} months`) : 'once');
const Late = ({ plan }: { plan: Plan }) => <>{showDate(plan.nextDue)}{plan.isOverdue && <strong className="bad"> overdue</strong>}</>;

/** Work on every asset, or the plans it comes from. */
export function MaintenancePage({ plans, lookups, canMaintain, go }: { plans: boolean; lookups: Lookups; canMaintain: boolean; go: Go }) {
  const [doing, setDoing] = useState<Doing>();
  const path = plans ? '/maintenance/plans' : '/maintenance';
  const { filter, set, typed, setTyped, page } = useFilter(path);
  const { search, kind, supplierId, sort, descending } = filter;
  const status = filter.status ?? 'Open';
  const url = query(plans ? '/api/maintenance/plans' : '/api/maintenance/jobs', {
    search, kind, supplierId, sort, descending, page, pageSize: size, ...(plans ? { overdue: filter.overdue, includeInactive: filter.stopped } : { status: status === 'All' ? '' : status }),
  });
  const { data, error, loading, reload } = useLoad(url, () => api<Page<Plan | Job>>(url));
  if (doing) return <Do what={doing} lookups={lookups} close={(saved) => { setDoing(undefined); if (saved) void reload(); }} />;
  const asset = (r: Plan | Job) => <><td><Link to={`/a/${r.assetId}`} go={go} className="tag">{r.assetTag}</Link></td><td>{r.assetName}</td></>;
  return (
    <>
      <nav aria-label="Maintenance"><Link to="/maintenance" go={go} current={!plans}>Work</Link><Link to="/maintenance/plans" go={go} current={plans}>Plans</Link></nav>
      <h1>{plans ? 'Maintenance plans' : 'Maintenance work'}</h1>
      {canMaintain && <p className="quiet">To plan maintenance or report a repair, open the asset.</p>}
      <div className="filters">
        <label className="wide">Search<input type="search" value={typed} placeholder="Asset, work, supplier or reference" onChange={(e) => setTyped(e.target.value)} /></label>
        <label>Kind<select value={kind ?? ''} onChange={(e) => set({ kind: e.target.value })}><option value="">Any</option>{(plans ? kinds : [...kinds, 'Repair']).map((k) => <option key={k}>{k}</option>)}</select></label>
        <Choice label="Supplier" value={supplierId} nodes={lookups.suppliers} onChange={(v) => set({ supplierId: v })} />
        {plans
          ? <><label className="check"><input type="checkbox" checked={filter.overdue === 'true'} onChange={(e) => set({ overdue: e.target.checked ? 'true' : '' })} />Only overdue</label>
            <label className="check"><input type="checkbox" checked={filter.stopped === 'true'} onChange={(e) => set({ stopped: e.target.checked ? 'true' : '' })} />Show stopped</label></>
          : <label>State<select value={status} onChange={(e) => set({ status: e.target.value })}><option>Open</option><option>Completed</option><option>Cancelled</option><option>All</option></select></label>}
      </div>
      <Failure error={error} retry={reload} />
      <p className="quiet" aria-live="polite">{data ? `${data.total} found` : loading && !error ? 'Loading…' : ''}</p>
      {data && data.total > 0 && (
        <div className="scroll"><table aria-busy={loading}>
          {plans ? (
            <>
              <thead><tr><Headings filter={filter} set={set} usual="due" columns={[['Tag', 'tag'], ['Asset', 'asset'], ['Plan', 'name'], ['Kind', ''], ['Next due', 'due'], ['Repeats', ''], ['Supplier', 'supplier']]} />{canMaintain && <th>Change</th>}</tr></thead>
              <tbody>{(data.items as Plan[]).map((p) => (
                <tr key={p.id}>{asset(p)}<td>{p.name}{!p.isActive && <span className="quiet"> (stopped)</span>}</td><td>{p.kind}</td><td><Late plan={p} /></td><td>{every(p.intervalMonths)}</td><td>{p.supplier}</td>
                  {canMaintain && <td><PlanButtons plan={p} act={setDoing} /></td>}</tr>))}</tbody>
            </>
          ) : (
            <>
              <thead><tr><Headings filter={filter} set={set} usual="opened" turned columns={[['Tag', 'tag'], ['Asset', 'asset'], ['Work', 'title'], ['Kind', ''], ['State', ''], ['Opened', 'opened'], ['Finished', 'completed'], ['Supplier', 'supplier'], ['Reference', ''], ['Cost', '']]} />{canMaintain && <th>Change</th>}</tr></thead>
              <tbody>{(data.items as Job[]).map((j) => (
                <tr key={j.id}>{asset(j)}<td title={j.notes}>{j.title}</td><td>{j.kind}</td><td>{state(j)}</td><td>{showDate(j.openedAt)}</td><td>{showDate(j.completedOn)}</td><td>{j.supplier}</td><td>{j.reference}</td><td>{cost(j)}</td>
                  {canMaintain && <td>{j.status === 'Open' && <JobButtons job={j} act={setDoing} />}</td>}</tr>))}</tbody>
            </>
          )}
        </table></div>
      )}
      {data?.total === 0 && <p>{plans ? 'No plans match.' : 'No work matches.'}</p>}
      {data && <Pager page={page} total={data.total} size={size} set={set} />}
    </>
  );
}

const state = (j: Job) => (j.status === 'Completed' ? (j.outcome === 'Failed' ? 'Failed' : 'Passed') : j.status);
const cost = (j: Job) => (j.cost == null ? '' : `${j.cost.toFixed(2)} ${j.currency ?? ''}`);
type Act = (what: Doing) => void;
const JobButtons = ({ job, act }: { job: Job; act: Act }) => (
  <><button aria-label={`Finish ${job.title}`} onClick={() => act({ finish: job })}>Finish</button>{' '}<button aria-label={`Cancel ${job.title}`} onClick={() => act({ cancel: job })}>Cancel work</button></>
);
const PlanButtons = ({ plan, act }: { plan: Plan; act: Act }) => (
  <>{plan.isActive && <><button aria-label={`Start ${plan.name}`} onClick={() => act({ start: plan })}>Start work</button>{' '}</>}
    <button aria-label={`Edit ${plan.name}`} onClick={() => act({ plan, on: { id: plan.assetId, tag: plan.assetTag } })}>Edit</button></>
);

/** What is planned and recorded for one asset. */
export function AssetMaintenance({ asset, lookups, canMaintain, changed }: { asset: Asset; lookups: Lookups; canMaintain: boolean; changed: () => Promise<void> }) {
  const [doing, setDoing] = useState<Doing>();
  const plans = useLoad(`plans ${asset.id}`, () => api<Page<Plan>>(query('/api/maintenance/plans', { assetId: asset.id, pageSize: 200 })));
  const jobs = useLoad(`jobs ${asset.id}`, () => api<Page<Job>>(query('/api/maintenance/jobs', { assetId: asset.id, pageSize: 20 })));
  const on = { id: asset.id, tag: asset.tag };
  // Work can also change the asset's status, so that is loaded again too.
  const close = (saved: boolean) => { setDoing(undefined); if (saved) void Promise.all([plans.reload(), jobs.reload(), changed()]); };
  if (doing) return <section><Do what={doing} lookups={lookups} close={close} /></section>;
  return (
    <section><h2>Maintenance</h2>
      <Failure error={plans.error ?? jobs.error} retry={() => Promise.all([plans.reload(), jobs.reload()])} />
      {canMaintain && <div className="row"><button onClick={() => setDoing({ plan: undefined, on })}>Plan maintenance</button><button onClick={() => setDoing({ repair: on })}>Report a repair</button></div>}
      {plans.data?.total === 0 && jobs.data?.total === 0 && <p className="quiet">Nothing planned or recorded.</p>}
      <ul>
        {plans.data?.items.map((p) => <li key={p.id}>{p.name}, {every(p.intervalMonths)}<br /><span className="quiet">Next due </span><Late plan={p} /> {canMaintain && <PlanButtons plan={p} act={setDoing} />}</li>)}
        {jobs.data?.items.map((j) => <li key={j.id}>{j.title}<br /><span className="quiet">{[state(j), showDate(j.completedOn ?? j.openedAt), j.supplier, j.reference, cost(j)].filter(Boolean).join(', ')}</span> {canMaintain && j.status === 'Open' && <JobButtons job={j} act={setDoing} />}</li>)}
      </ul>
      {jobs.data && jobs.data.total > jobs.data.items.length && <p className="quiet">Only the latest {jobs.data.items.length} are shown.</p>}
    </section>
  );
}

function Do({ what, lookups, close }: { what: Doing; lookups: Lookups; close: (saved: boolean) => void }) {
  const [supplier, setSupplier] = useState(('start' in what ? what.start.supplierId : 'plan' in what ? what.plan?.supplierId : '') ?? '');
  const suppliers = <Choice label="Supplier" nodes={lookups.suppliers} all="None" value={supplier} onChange={setSupplier} />;
  const notes = <label className="full">Notes<textarea name="notes" rows={3} /></label>;
  if ('cancel' in what) return (
    <RecordForm title={`Cancel ${what.cancel.title}?`} action="Cancel this work" close={close} save={() => api(`/api/maintenance/jobs/${what.cancel.id}/cancel`, { method: 'POST', version: what.cancel.version })}>
      <p className="full">{what.cancel.assetTag} goes back into service if this work took it out.</p>
    </RecordForm>
  );
  if ('finish' in what) {
    const job = what.finish;
    return (
      <RecordForm title={`Finish ${job.title} on ${job.assetTag}`} action="Finish work" close={close} save={(read) => api(`/api/maintenance/jobs/${job.id}/complete`, {
        method: 'POST', version: job.version,
        body: { completedOn: read('completedOn'), outcome: read('outcome'), cost: read('cost') === null ? null : Number(read('cost')), currency: read('currency'), reference: read('reference'), validUntil: read('validUntil'), notes: read('notes') },
      })}>
        <label>Finished on<input type="date" name="completedOn" defaultValue={today()} required /></label>
        <label>Result<select name="outcome"><option value="Passed">Passed, or repaired</option><option value="Failed">Failed. It stays out of service</option></select></label>
        <label>Cost<input type="number" name="cost" step="any" min={0} /></label>
        <label>Currency<input name="currency" maxLength={3} placeholder="AUD" /></label>
        <label>Certificate or invoice number<input name="reference" /></label>
        <label>Valid until<input type="date" name="validUntil" title="Blank to use the plan" /></label>
        {notes}
      </RecordForm>
    );
  }
  if ('plan' in what) {
    const p = what.plan;
    return (
      <RecordForm title={p ? `Edit ${p.name}` : `Plan maintenance for ${what.on.tag}`} action={p ? 'Save changes' : 'Add plan'} close={close}
        save={(read) => api(p ? `/api/maintenance/plans/${p.id}` : `/api/assets/${what.on.id}/maintenance-plans`, {
          method: p ? 'PUT' : 'POST', version: p?.version,
          body: { kind: read('kind'), name: read('name'), nextDue: read('nextDue'), intervalMonths: read('intervalMonths') === null ? null : Number(read('intervalMonths')), supplierId: supplier || null, isActive: p ? read('isActive') === 'on' : true },
        })}>
        <label>Name<input name="name" defaultValue={p?.name} placeholder="Annual service" required autoFocus /></label>
        <label>Kind<select name="kind" defaultValue={p?.kind}>{kinds.map((k) => <option key={k}>{k}</option>)}</select></label>
        <label>Next due<input type="date" name="nextDue" defaultValue={p?.nextDue} required /></label>
        <label>Repeats every (months)<input type="number" name="intervalMonths" min={1} step={1} defaultValue={p?.intervalMonths} placeholder="Blank for once" /></label>
        {suppliers}
        {p && <label className="check"><input type="checkbox" name="isActive" defaultChecked={p.isActive} />In use</label>}
      </RecordForm>
    );
  }
  const plan = 'start' in what ? what.start : undefined;
  const on = 'repair' in what ? what.repair : { id: what.start.assetId, tag: what.start.assetTag };
  return (
    <RecordForm title={plan ? `Start ${plan.name} on ${on.tag}` : `Repair ${on.tag}`} action={plan ? 'Start work' : 'Report the repair'} close={close} save={(read) => api('/api/maintenance/jobs', {
      method: 'POST', body: { assetId: on.id, planId: plan?.id, kind: plan ? null : 'Repair', title: read('title'), supplierId: supplier || null, notes: read('notes'), outOfService: read('outOfService') === 'on' },
    })}>
      {!plan && <label>What is wrong<input name="title" required autoFocus /></label>}
      {suppliers}
      <label className="check"><input type="checkbox" name="outOfService" defaultChecked={!plan} />Take it out of service meanwhile</label>
      {notes}
    </RecordForm>
  );
}
