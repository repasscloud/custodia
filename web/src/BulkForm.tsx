import { useRef, useState } from 'react';
import { ApiError, api, type Asset, type Lookups, type Person } from './api';
import { Choice } from './AssetsPage';
import { PersonPicker, RecordForm } from './parts';

export const bulkLimit = 1000;

/** Calls close(true) when the choice should be dropped. Changes every chosen asset, or none. Whatever is left alone here stays as it is on each asset. */
export function BulkForm({ chosen, lookups, can, close }: { chosen: Asset[]; lookups: Lookups; can: (permission: string) => boolean; close: (done: boolean) => void }) {
  const [to, setTo] = useState<Record<string, string>>({});
  const stale = useRef(false);
  const [person, setPerson] = useState<Person>();
  const pick = (key: string) => ({ value: to[key], all: 'Leave as it is', onChange: (v: string) => setTo((old) => ({ ...old, [key]: v })) });
  const what = chosen.length === 1 ? '1 asset' : `${chosen.length} assets`;
  return (
    <RecordForm title={`Change ${what}`} action={`Change ${what}`} close={(saved) => close(saved || stale.current)} save={async (read) => {
      const change = { ...Object.fromEntries(Object.entries(to).filter(([, v]) => v)), ...(person && { custodianId: person.id }), ...(read('archived') && { archived: read('archived') === 'yes' }) };
      if (!Object.keys(change).length) throw new Error('Choose something to change.');
      await api('/api/assets/bulk', { method: 'POST', body: { assets: chosen.map(({ id, version }) => ({ id, version })), ...change, reason: read('reason') } }).catch((e: unknown) => {
        if (!(e instanceof ApiError && e.code === 'conflict')) throw e;
        stale.current = true; // the versions chosen are old, so trying again could never work
        throw new Error('Someone else changed one of these assets, so none were changed. Cancel, and choose them again.');
      });
    }}>
      <p className="full quiet">{chosen.slice(0, 12).map((a) => a.tag).join(', ')}{chosen.length > 12 && ` and ${chosen.length - 12} more`}. All of them change, or none do.</p>
      <label>Status
        <select value={to.statusId ?? ''} onChange={(e) => pick('statusId').onChange(e.target.value)}>
          <option value="">Leave as it is</option>
          {lookups.statuses.filter((s) => s.isActive).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
        </select>
      </label>
      <Choice label="Location" nodes={lookups.locations} {...pick('locationId')} />
      <Choice label="Department" nodes={lookups.departments} {...pick('departmentId')} />
      <Choice label="Category" nodes={lookups.categories} {...pick('categoryId')} />
      {can('assets.archive') && <label>Archive<select name="archived"><option value="">Leave as it is</option><option value="yes">Archive</option><option value="no">Bring back</option></select></label>}
      <label>Reason, for the history<input name="reason" maxLength={500} /></label>
      {can('assets.assign') && <PersonPicker label="Hand to" value={person} onChange={setPerson} />}
    </RecordForm>
  );
}
