import { useCallback, useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { ApiError, api, finishSingleSignOn, heartbeat, isSignedIn, loadLookups, seat, setOnSignedOut, setToken, startSingleSignOn, takeSignInCode, touched, type Lookups, type User } from './api';
import { AssetPage } from './AssetPage';
import { AssetsPage } from './AssetsPage';
import { StocktakePage, StocktakesPage } from './StocktakesPage';
import { AccountPage, UsersPage } from './UsersPage';
import { FieldsPage } from './FieldsPage';
import { ImportPage } from './ImportPage';
import { ChecklistPage, ChecklistsPage, KitsPage } from './ChecklistsPage';
import { LoansPage } from './LoansPage';
import { MaintenancePage } from './MaintenancePage';
import { PeoplePage } from './PeoplePage';
import { PlacesPage, lists, type List } from './PlacesPage';
import { ReportsPage } from './ReportsPage';

export type Go = (path: string) => void;
export const messageOf = (e: unknown) => (e instanceof ApiError ? e.message : 'Something went wrong. Reload the page and try again.');

/** A link that keeps the page loaded, but still opens in a new tab when asked. */
export function Link({ to, go, children, className, current }: { to: string; go: Go; children: ReactNode; className?: string; current?: boolean }) {
  return (
    <a href={to} className={className} aria-current={current ? 'page' : undefined}
      onClick={(e) => { if (!e.metaKey && !e.ctrlKey && !e.shiftKey) { e.preventDefault(); go(to); } }}>{children}</a>
  );
}

/** Loads when the key changes, and ignores answers that arrive after a newer question. */
/** Sent when a record turned out to have been changed by someone else, so everything on screen is read again. */
export const outdated = 'custodia-outdated';

export function useLoad<T>(key: string, load: () => Promise<T>) {
  const [state, setState] = useState<{ data?: T; error?: string; key?: string; stale?: boolean }>({});
  const latest = useRef(load);
  latest.current = load;
  const run = useRef(0);
  const reload = useCallback(async () => {
    const mine = ++run.current;
    setState((old) => ({ ...old, stale: true }));
    try {
      const data = await latest.current();
      if (mine === run.current) setState({ data, key });
    } catch (e) {
      if (mine === run.current) setState((old) => ({ data: old.key === key ? old.data : undefined, error: messageOf(e), key, stale: true }));
    }
  }, [key]);
  useEffect(() => { void reload(); return () => { run.current++; }; }, [reload]);
  useEffect(() => { addEventListener(outdated, reload); return () => removeEventListener(outdated, reload); }, [reload]);
  // Stale: what is shown may be out of date, because it is being read again or that failed.
  return { ...state, reload, loading: state.key !== key, stale: state.key !== key || !!state.stale };
}

export function App() {
  const [code] = useState(takeSignInCode); // first, because it also puts the address back
  const [path, setPath] = useState(location.pathname);
  const [user, setUser] = useState<User>();
  const [lookups, setLookups] = useState<Lookups>();
  const [stage, setStage] = useState<'starting' | 'signedOut' | 'ready'>(code || isSignedIn() ? 'starting' : 'signedOut');
  const [notice, setNotice] = useState('');
  const [seatProblem, setSeatProblem] = useState(seat.problem);

  const [visit, setVisit] = useState(0); // a link to the same page with another filter starts it again
  const used = useRef(false);

  const go: Go = (to) => { history.pushState(null, '', to); setPath(new URL(to, location.href).pathname); setVisit((v) => v + 1); scrollTo?.(0, 0); };
  const enter = useCallback(async () => {
    try {
      setUser(await api<User>('/api/auth/me'));
      setLookups(await loadLookups());
      setNotice('');
      setStage('ready');
    } catch (e) {
      setNotice(messageOf(e));
      setStage('signedOut');
    }
  }, []);

  useEffect(() => {
    seat.onChange = () => setSeatProblem(seat.problem);
    setOnSignedOut(() => { setNotice('Your session has ended. Sign in again.'); setStage('signedOut'); });
    const moved = () => { setPath(location.pathname); setVisit((v) => v + 1); };
    addEventListener('popstate', moved);
    addEventListener('pointerdown', touched);
    addEventListener('keydown', touched);
    if (code && !used.current) {
      used.current = true; // it works once
      finishSingleSignOn(code).then(enter, (e) => { setNotice(messageOf(e)); setStage('signedOut'); });
    } else if (!code && isSignedIn()) void enter();
    return () => { removeEventListener('popstate', moved); removeEventListener('pointerdown', touched); removeEventListener('keydown', touched); };
  }, [enter, code]);
  useEffect(() => {
    if (stage !== 'ready') return;
    const timer = setInterval(() => void heartbeat(), 60_000);
    return () => clearInterval(timer);
  }, [stage]);

  useEffect(() => {
    if (stage !== 'ready') return;
    const read = () => void loadLookups().then(setLookups, () => {}); // the page that asked shows its own errors
    addEventListener(outdated, read);
    return () => removeEventListener(outdated, read);
  }, [stage]);

  if (stage === 'starting') return <p className="centre">Loading…</p>;
  if (stage === 'signedOut' || !user || !lookups) return <SignIn notice={notice} enter={enter} />;
  const can = (permission: string) => user.permissions.includes(permission);
  const asset = /^\/a\/([0-9a-f-]+)$/i.exec(path)?.[1];
  const places = /^\/places\/([a-z]+)$/.exec(path)?.[1];
  const list = places && places in lists ? (places as List) : undefined;
  const fields = path === '/places/fields';
  const users = path === '/users', account = path === '/account';
  const importing = path === '/import';
  const people = path === '/people', loans = path === '/loans';
  const checklists = /^\/checklists(?:\/([0-9a-f-]{36}|kits))?$/i.exec(path);
  const stocktakes = /^\/stocktakes(?:\/([0-9a-f-]{36}))?$/i.exec(path);
  const maintenance = /^\/maintenance(\/plans)?$/.exec(path);
  const report = /^\/reports(?:\/([a-z0-9-]+))?$/.exec(path);
  return (
    <>
      <header>
        <Link to="/" go={go} className="logo"><img src="/logo.svg" alt="Custodia" /></Link>
        <nav>
          <Link to="/" go={go} current={!report && !loans && !checklists && !stocktakes && !people && !list && !fields && !maintenance && !importing && !users && !account}>Assets</Link>
          {can('assets.read') && <Link to="/loans" go={go} current={loans}>Loans</Link>}
          {can('assets.assign') && <Link to="/checklists" go={go} current={!!checklists}>Checklists</Link>}
          {can('stocktake.run') && <Link to="/stocktakes" go={go} current={!!stocktakes}>Stocktakes</Link>}
          {can('assets.read') && <Link to="/maintenance" go={go} current={!!maintenance}>Maintenance</Link>}
          {can('structure.read') && <Link to="/people" go={go} current={people}>People</Link>}
          {can('structure.read') && <Link to="/places/locations" go={go} current={!!list || fields}>Places and lists</Link>}
          {can('assets.import') && <Link to="/import" go={go} current={importing}>Import</Link>}
          {can('reports.run') && <Link to="/reports" go={go} current={!!report}>Reports</Link>}
          {(can('users.manage') || can('system.manage')) && <Link to="/users" go={go} current={users}>Users</Link>}
        </nav>
        <Link to="/account" go={go} className="quiet" current={account}>{user.displayName}</Link>
        <button onClick={async () => { await api('/api/auth/sign-out', { method: 'POST' }).catch(() => {}); setToken(null); setNotice(''); setStage('signedOut'); go('/'); }}>Sign out</button>
      </header>
      {seatProblem && <p role="status" className="banner">{seatProblem}</p>}
      <main>
        {asset ? <AssetPage key={asset} id={asset} lookups={lookups} canEdit={can('assets.write')} canAttach={can('attachments.write')} canMaintain={can('maintenance.write')} canAssign={can('assets.assign')} go={go} />
          : loans ? <LoansPage key={visit} lookups={lookups} canAssign={can('assets.assign')} go={go} />
          : checklists?.[1] === 'kits' ? <KitsPage key={visit} lookups={lookups} can={can} go={go} />
          : checklists?.[1] ? <ChecklistPage key={`${path} ${visit}`} id={checklists[1]} lookups={lookups} can={can} go={go} />
          : checklists ? <ChecklistsPage key={visit} can={can} go={go} />
          : stocktakes?.[1] ? <StocktakePage key={`${path} ${visit}`} id={stocktakes[1]} lookups={lookups} canApprove={can('stocktake.approve')} go={go} />
          : stocktakes ? <StocktakesPage key={visit} lookups={lookups} go={go} />
          : report ? <ReportsPage slug={report[1]} go={go} />
          : maintenance ? <MaintenancePage key={`${path} ${visit}`} plans={!!maintenance[1]} lookups={lookups} canMaintain={can('maintenance.write')} go={go} />
          : users ? <UsersPage key={visit} me={user} lookups={lookups} changed={async () => setUser(await api<User>('/api/auth/me'))} />
          : account ? <AccountPage key={visit} me={user} />
          : importing ? <ImportPage key={visit} lookups={lookups} can={can} changed={async () => setLookups(await loadLookups())} />
          : people ? <PeoplePage key={visit} lookups={lookups} canEdit={can('structure.write')} go={go} />
          : fields ? <FieldsPage key={visit} lookups={lookups} canEdit={can('fields.write')} canAddSets={can('fields.write') && can('structure.write')} go={go} changed={async () => setLookups(await loadLookups())} />
          : list ? <PlacesPage key={`${list} ${visit}`} list={list} lookups={lookups} canEdit={can('structure.write')} go={go} changed={async () => setLookups(await loadLookups())} />
          : <AssetsPage key={visit} lookups={lookups} can={can} go={go} />}
      </main>
    </>
  );
}

function SignIn({ notice, enter }: { notice: string; enter: () => Promise<void> }) {
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [provider, setProvider] = useState<string | null>(null);
  // Optional: without an answer, people can still use a password.
  useEffect(() => { api<{ singleSignOn?: string }>('/api/auth/options').then((o) => setProvider(o.singleSignOn ?? null), () => {}); }, []);
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    setBusy(true);
    setError('');
    try {
      const reply = await api<{ token: string }>('/api/auth/sign-in', { method: 'POST', body: { userName: form.get('user'), password: form.get('password'), deviceName: 'Web browser' } });
      setToken(reply.token);
      await enter();
    } catch (e) { setError(messageOf(e)); }
    setBusy(false);
  }
  return (
    <form className="sign-in" onSubmit={submit}>
      <img className="logo" src="/logo.svg" alt="Custodia" />
      <h1>Sign in</h1>
      {provider && (
        <>
          <button type="button" className="main" onClick={() => { setError(''); startSingleSignOn().catch((e) => setError(messageOf(e))); }}>Sign in with {provider}</button>
          <p className="quiet">Or use a Custodia password</p>
        </>
      )}
      <label>User name<input name="user" autoComplete="username" autoCapitalize="none" required autoFocus /></label>
      <label>Password<input name="password" type="password" autoComplete="current-password" required /></label>
      {(error || notice) && <p role="alert" className="bad">{error || notice}</p>}
      <button className="main" disabled={busy}>Sign in</button>
    </form>
  );
}
