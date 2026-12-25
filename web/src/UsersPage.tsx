import { useState } from 'react';
import { api, type Account, type Licence, type Lookups, type Role, type Seat, type User } from './api';
import { messageOf, useLoad } from './App';
import { Choice, showDate } from './AssetsPage';
import { Failure, RecordForm } from './parts';

const names: Record<string, string> = {
  'assets.read': 'See assets', 'assets.write': 'Add and edit assets', 'assets.assign': 'Hand out, move and return assets', 'assets.archive': 'Archive assets', 'assets.import': 'Import assets',
  'attachments.write': 'Add photos and documents', 'structure.read': 'See people, places and categories', 'structure.write': 'Change people, places and categories', 'fields.write': 'Change custom fields',
  'maintenance.write': 'Record maintenance', 'stocktake.run': 'Count in stocktakes', 'stocktake.approve': 'Approve stocktakes', 'reports.run': 'Run reports', 'reports.manage': 'Add and change reports',
  'audit.read': 'See the history of changes', 'users.manage': 'Manage users and roles', 'system.manage': 'Change server settings',
};
const shortest = 12;
type Doing = { user?: Account } | { password: Account } | { role?: Role; copy?: boolean };

/** Who may sign in, what they may do, and who holds a seat now. */
export function UsersPage({ me, lookups, changed }: { me: User; lookups: Lookups; changed: () => Promise<void> }) {
  const [doing, setDoing] = useState<Doing>();
  const [said, setSaid] = useState('');
  const manage = me.permissions.includes('users.manage');
  const { data, error, reload } = useLoad('users', async () => (manage ? Promise.all([api<Account[]>('/api/users'), api<Role[]>('/api/roles')]) : undefined));
  const [users, roles] = data ?? [[], []];
  // The server refuses a role that can do more than your own, so it is not offered.
  const mine = (r?: Role) => !!r && r.permissions.every((p) => me.permissions.includes(p));
  const close = (saved: boolean, message = '') => { setDoing(undefined); setSaid(saved ? message : ''); if (saved) void Promise.all([reload(), changed()]); };

  if (doing && 'password' in doing) {
    const user = doing.password;
    return (
      <RecordForm title={`New password for ${user.displayName}`} action="Set password" close={(saved) => close(saved, `Password set. ${user.displayName} is signed out everywhere.`)}
        save={(_, exact) => api(`/api/users/${user.id}/reset-password`, { method: 'POST', body: { newPassword: exact('password') } })}>
        <label>New password ({shortest} characters or more)<input name="password" type="password" autoComplete="new-password" minLength={shortest} required autoFocus /></label>
      </RecordForm>
    );
  }
  if (doing && 'user' in doing) return <UserForm user={doing.user} me={me} roles={roles.filter((r) => mine(r) || r.id === doing.user?.roleId)} lookups={lookups} close={close} />;
  if (doing) return <RoleForm role={'role' in doing ? doing.role : undefined} copy={'copy' in doing && doing.copy} me={me} close={close} />;
  // Roles cover every department, so someone limited to one cannot change them.
  const canChangeRoles = !me.departmentScopeId;
  return (
    <>
      <h1>Users and seats</h1>
      <Failure error={error} retry={reload} />
      <p role="status">{said}</p>
      {me.permissions.includes('system.manage') ? <Seats /> : !manage && <p>Your role does not include managing users.</p>}
      {manage && data && (
        <>
          <section><h2>Users</h2>
            <div className="row"><button className="main" onClick={() => setDoing({ user: undefined })}>Add user</button></div>
            <div className="scroll"><table>
              <thead><tr><th>Name</th><th>User name</th><th>Role</th><th>Department</th><th>State</th><th>Change</th></tr></thead>
              <tbody>{users.map((u) => (
                <tr key={u.id}><td>{u.displayName}</td><td>{u.userName}</td><td>{u.roleName}</td><td>{lookups.departments.find((d) => d.id === u.departmentScopeId)?.name ?? 'All'}</td>
                  <td>{[u.isActive ? 'Can sign in' : 'Cannot sign in', u.isLocked && 'locked after failed attempts', u.singleSignOn && 'single sign-on'].filter(Boolean).join(', ')}</td>
                  <td>{mine(roles.find((r) => r.id === u.roleId)) && <><button aria-label={`Edit ${u.displayName}`} onClick={() => setDoing({ user: u })}>Edit</button>{!u.singleSignOn && <>{' '}<button aria-label={`Reset password for ${u.displayName}`} onClick={() => setDoing({ password: u })}>Reset password</button></>}</>}</td></tr>))}</tbody>
            </table></div>
          </section>
          <section><h2>Roles</h2>
            {canChangeRoles && <div className="row"><button onClick={() => setDoing({ role: undefined })}>Add role</button></div>}
            <ul>{roles.map((r) => (
              <li key={r.id}>{r.name} {canChangeRoles && mine(r) && (r.isBuiltIn
                ? <button aria-label={`Copy ${r.name}`} onClick={() => setDoing({ role: r, copy: true })}>Copy</button>
                : <button aria-label={`Edit ${r.name}`} onClick={() => setDoing({ role: r })}>Edit</button>)}
                <br /><span className="quiet">{Object.keys(names).every((p) => r.permissions.includes(p)) ? 'Everything' : r.permissions.map((p) => names[p] ?? p).join(', ')}</span></li>))}</ul>
          </section>
        </>
      )}
    </>
  );
}

function UserForm({ user, me, roles, lookups, close }: { user?: Account; me: User; roles: Role[]; lookups: Lookups; close: (saved: boolean, message?: string) => void }) {
  const [department, setDepartment] = useState((user ? user.departmentScopeId : me.departmentScopeId) ?? '');
  return (
    <RecordForm title={user ? `Edit ${user.displayName}` : 'Add user'} action={user ? 'Save changes' : 'Add user'} close={close} save={(read, exact) => {
      // With single sign-on, the role and department come from the provider's groups.
      const access = user?.singleSignOn ? { roleId: user.roleId, departmentScopeId: user.departmentScopeId } : { roleId: read('roleId'), departmentScopeId: department || null };
      return user
        ? api(`/api/users/${user.id}`, { method: 'PUT', version: user.version, body: { displayName: read('displayName'), ...access, isActive: read('isActive') === 'on' } })
        : api('/api/users', { method: 'POST', body: { userName: read('userName'), displayName: read('displayName'), password: exact('password'), ...access } });
    }}>
      {!user && <label>User name<input name="userName" autoComplete="off" autoCapitalize="none" required autoFocus /></label>}
      <label>Display name<input name="displayName" defaultValue={user?.displayName} required /></label>
      {!user && <label>First password ({shortest} characters or more)<input name="password" type="password" autoComplete="new-password" minLength={shortest} required /></label>}
      {user?.singleSignOn ? <p className="full quiet">The role and department come from single sign-on groups, in the desktop app's server settings.</p> : (
        <>
          <label>Role<select name="roleId" defaultValue={user?.roleId ?? ''} required><option value="">Choose</option>{roles.map((r) => <option key={r.id} value={r.id}>{r.name}</option>)}</select></label>
          <Choice label="Only this department" all="All departments" nodes={lookups.departments} value={department} onChange={setDepartment} />
        </>
      )}
      {user && <label className="check"><input type="checkbox" name="isActive" defaultChecked={user.isActive} />Can sign in</label>}
    </RecordForm>
  );
}

function RoleForm({ role, copy, me, close }: { role?: Role; copy?: boolean; me: User; close: (saved: boolean) => void }) {
  const old = copy ? undefined : role;
  return (
    <RecordForm title={old ? `Edit ${old.name}` : 'Add role'} action={old ? 'Save changes' : 'Add role'} close={close}
      remove={old && (() => api(`/api/roles/${old.id}`, { method: 'DELETE', version: old.version }))}
      save={(read) => api(old ? `/api/roles/${old.id}` : '/api/roles', {
        method: old ? 'PUT' : 'POST', version: old?.version,
        // A newer server may have rights that this page does not know. They are kept.
        body: { name: read('name'), permissions: [...Object.keys(names).filter((p) => read(p) === 'on'), ...(role?.permissions ?? []).filter((p) => !(p in names))] },
      })}>
      <label className="full">Name<input name="name" defaultValue={copy ? `${role!.name} (copy)` : role?.name} maxLength={100} required autoFocus /></label>
      {Object.entries(names).filter(([p]) => me.permissions.includes(p)).map(([p, name]) => <label key={p} className="check"><input type="checkbox" name={p} defaultChecked={role?.permissions.includes(p)} />{name}</label>)}
    </RecordForm>
  );
}

function Seats() {
  const { data, error, reload } = useLoad('seats', () => Promise.all([api<Licence>('/api/licence'), api<Seat[]>('/api/seats')]));
  const [asking, setAsking] = useState<string>();
  const [problem, setProblem] = useState('');
  const release = async (id: string) => {
    setProblem('');
    try { await api(`/api/seats/${id}`, { method: 'DELETE' }); } catch (e) { setProblem(messageOf(e)); }
    setAsking(undefined);
    await reload();
  };
  if (!data) return <Failure error={error} retry={reload} />;
  const [licence, seats] = data;
  return (
    <section><h2>Seats in use: {seats.length}{licence.maxConcurrentUsers != null && ` of ${licence.maxConcurrentUsers}`}</h2>
      <Failure error={problem || error} />
      {licence.isValid
        ? <p className="quiet">Licensed to {licence.organisation}{licence.expiresAt && ` until ${showDate(licence.expiresAt)}`}.{licence.isDemoBuild && ' This is a demonstration server.'}</p>
        : <p className="bad">{licence.problem}</p>}
      <ul>{seats.map((s) => (
        <li key={s.userId}>{s.displayName} <span className="quiet">last active {new Date(s.lastActivityAt).toLocaleString()}</span>{' '}
          {asking === s.userId
            ? <><span>They stay signed in, and take a seat again on their next action if one is free.</span> <button onClick={() => void release(s.userId)}>Yes, release</button> <button onClick={() => setAsking(undefined)}>Keep it</button></>
            : <button aria-label={`Release ${s.displayName}'s seat`} onClick={() => setAsking(s.userId)}>Release seat</button>}
        </li>))}</ul>
      <button onClick={() => void reload()}>Refresh</button>
    </section>
  );
}

/** Your own sign-in. */
export function AccountPage({ me }: { me: User }) {
  const [changing, setChanging] = useState(false);
  const [said, setSaid] = useState('');
  if (changing) return (
    <RecordForm title="Change your password" action="Change password" close={(saved) => { setChanging(false); setSaid(saved ? 'Password changed. Your other devices are signed out.' : ''); }} save={async (_, exact) => {
      if (exact('new') !== exact('again')) throw new Error('The two new passwords are different.');
      await api('/api/auth/change-password', { method: 'POST', body: { currentPassword: exact('current'), newPassword: exact('new') } });
    }}>
      <label className="full">Current password<input name="current" type="password" autoComplete="current-password" required autoFocus /></label>
      <label>New password ({shortest} characters or more)<input name="new" type="password" autoComplete="new-password" minLength={shortest} required /></label>
      <label>New password again<input name="again" type="password" autoComplete="new-password" required /></label>
    </RecordForm>
  );
  return (
    <>
      <h1>{me.displayName}</h1>
      <p>Role: {me.role}</p>
      <p role="status">{said}</p>
      {me.singleSignOn ? <p className="quiet">You sign in through single sign-on, so your password is changed there.</p> : <button onClick={() => setChanging(true)}>Change password</button>}
    </>
  );
}
