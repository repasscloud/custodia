import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { setToken, startSingleSignOn } from './api';
import { App } from './App';

type Reply = { status?: number; body?: unknown };
type Call = { method: string; path: string; query: URLSearchParams; headers: Record<string, string>; body: any };
let calls: Call[];
let replies: Record<string, (call: Call) => Reply>;
let permissions: string[];

const asset = (version = 1) => ({ id: 'a1', version, tag: 'IT-0001', name: 'Laptop', categoryId: 'c1', category: 'Computers', statusId: 's1', status: 'Available', statusKind: 'Available', condition: 'Good', custodianId: 'p1', isArchived: false });
const user = () => ({ displayName: 'Sam Lee', role: 'Asset Manager', permissions });

beforeEach(() => {
  calls = [];
  permissions = ['assets.read', 'assets.write', 'reports.run'];
  replies = {
    'POST /api/auth/sign-in': () => ({ body: { token: 'secret', user: user() } }),
    'GET /api/auth/me': () => ({ body: user() }),
    'GET /api/categories': () => ({ body: [{ id: 'c1', name: 'Computers', isActive: true }] }),
    'GET /api/statuses': () => ({ body: [{ id: 's1', name: 'Available', kind: 'Available', isActive: true }] }),
    'GET /api/custom-fields': () => ({ body: [{ id: 'f1', name: 'RAM', type: 'Integer', categoryId: 'c1', options: [], isRequired: false, isActive: true }] }),
    'GET /api/assets': () => ({ body: { items: [asset()], total: 120 } }),
    'GET /api/assets/a1': () => ({ body: { summary: asset(), fields: [{ fieldId: 'f1', name: 'RAM', type: 'Integer', value: '16' }] } }),
  };
  vi.stubGlobal('scrollTo', () => {});
  vi.stubGlobal('fetch', async (path: string, init: RequestInit) => {
    const url = new URL(path, 'https://example.com');
    const call = { method: init.method!, path: url.pathname, query: url.searchParams, headers: init.headers as Record<string, string>, body: init.body ? JSON.parse(init.body as string) : undefined };
    calls.push(call);
    const { status = 200, body = [] } = replies[`${call.method} ${call.path}`]?.(call) ?? {};
    return new Response(JSON.stringify(body), { status });
  });
  history.replaceState(null, '', '/');
  setToken('secret');
});
afterEach(cleanup);
const last = (path: string) => calls.findLast((c) => c.path === path)!;

test('signing in keeps the token for this tab only and sends the API version', async () => {
  setToken(null);
  render(<App />);
  await userEvent.type(screen.getByLabelText('User name'), 'sam');
  await userEvent.type(screen.getByLabelText('Password'), 'a long password{Enter}');
  await screen.findByText('120 found');
  expect(last('/api/assets').headers).toMatchObject({ Authorization: 'Bearer secret', 'X-API-Version': '2026-12' });
  expect(localStorage.length).toBe(0);
  await userEvent.click(screen.getByText('Sign out'));
  await screen.findByLabelText('Password');
  expect(sessionStorage.length).toBe(0);
});

test('a wrong password shows the reason', async () => {
  setToken(null);
  replies['POST /api/auth/sign-in'] = () => ({ status: 401, body: { code: 'sign_in_failed', title: 'The user name or password is wrong.' } });
  render(<App />);
  await userEvent.type(screen.getByLabelText('User name'), 'sam');
  await userEvent.type(screen.getByLabelText('Password'), 'x{Enter}');
  expect((await screen.findByRole('alert')).textContent).toBe('The user name or password is wrong.');
});

test('typing searches once after a pause, goes back to page one and updates the address', async () => {
  history.replaceState(null, '', '/?page=2');
  render(<App />);
  await screen.findByText('Page 2 of 3');
  calls = [];
  await userEvent.type(screen.getByLabelText('Search'), 'dell');
  await waitFor(() => expect(location.search).toBe('?search=dell'));
  await waitFor(() => expect(calls.length).toBeGreaterThan(0));
  expect(calls.map((c) => [c.query.get('search'), c.query.get('page')])).toEqual([['dell', '1']]);
});

test('a label address opens the asset, and saving sends its version and every value', async () => {
  history.replaceState(null, '', '/a/a1');
  replies['PUT /api/assets/a1'] = () => ({ body: {} });
  render(<App />);
  await userEvent.click(await screen.findByText('Edit'));
  const name = screen.getByLabelText('Name');
  await userEvent.clear(name);
  await userEvent.type(name, 'New name');
  await userEvent.click(screen.getByText('Save changes'));
  await screen.findByText('Details');
  const put = calls.find((c) => c.method === 'PUT')!;
  expect(put.headers['If-Match']).toBe('"1"');
  expect(put.body).toMatchObject({ tag: 'IT-0001', name: 'New name', categoryId: 'c1', custodianId: 'p1', fields: { f1: '16' } });
});

test('a conflicting change keeps what was typed', async () => {
  history.replaceState(null, '', '/a/a1');
  replies['PUT /api/assets/a1'] = () => ({ status: 409, body: { code: 'conflict', title: 'Changed.' } });
  render(<App />);
  await userEvent.click(await screen.findByText('Edit'));
  await userEvent.type(screen.getByLabelText('Model'), 'Mark 2');
  await userEvent.click(screen.getByText('Save changes'));
  expect((await screen.findByRole('alert')).textContent).toContain('Someone else changed this asset');
  expect((screen.getByLabelText('Model') as HTMLInputElement).value).toBe('Mark 2');
});

test('read-only users are not offered changes or reports they cannot run', async () => {
  permissions = ['assets.read'];
  history.replaceState(null, '', '/a/a1');
  render(<App />);
  await screen.findByText('Details');
  expect(screen.queryByText('Edit')).toBeNull();
  expect(within(screen.getByRole('navigation')).queryByText('Reports')).toBeNull();
});

test('a full server keeps the user signed in and says why', async () => {
  replies['GET /api/assets'] = () => ({ status: 409, body: { code: 'seats_full', title: 'All 3 seats are in use.' } });
  render(<App />);
  expect((await screen.findByRole('status')).textContent).toBe('All 3 seats are in use.');
  expect(sessionStorage.length).toBe(1);
});

test('an ended session returns to sign-in', async () => {
  replies['GET /api/assets'] = () => ({ status: 401, body: { code: 'unauthorized', title: 'Sign in.' } });
  render(<App />);
  expect((await screen.findByRole('alert')).textContent).toBe('Your session has ended. Sign in again.');
  expect(sessionStorage.length).toBe(0);
});

test('a report runs with its parameters', async () => {
  history.replaceState(null, '', '/reports/warranty');
  replies['GET /api/reports'] = () => ({ body: [{ slug: 'warranty', name: 'Warranty expiring', parameters: [{ name: 'until', label: 'Until', type: 'date', default: '2027-01-01', required: true }] }] });
  replies['POST /api/reports/warranty/run'] = () => ({ body: { columns: [{ label: 'Tag', type: 'text' }], rows: [['IT-0001']], truncated: false } });
  render(<App />);
  await userEvent.click(await screen.findByText('Run report'));
  await screen.findByText('IT-0001');
  expect(last('/api/reports/warranty/run').body).toEqual({ format: 'json', parameters: { until: '2027-01-01' } });
});

test('an asset with a photo shows its thumbnail in the list, fetched with the sign-in', async () => {
  replies['GET /api/assets'] = () => ({ body: { items: [{ ...asset(), photoId: 'p9' }, { ...asset(), id: 'a2', tag: 'IT-0002' }], total: 2 } });
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:made', revokeObjectURL: () => {} }));
  const { container } = render(<App />);
  await waitFor(() => expect(container.querySelectorAll('td.photo img').length).toBe(1));
  expect(last('/api/attachments/p9/thumbnail').headers.Authorization).toBe('Bearer secret');
});

test('single sign-on returns to the page it started from and keeps its secret out of the address', async () => {
  setToken(null);
  history.replaceState(null, '', '/a/a1');
  let left = '';
  await startSingleSignOn((to) => { left = to; });
  const { verifier } = JSON.parse(sessionStorage.getItem('custodia-sign-in')!);
  expect(left).toMatch(/^\/sign-in\/start\?return=web&challenge=[0-9a-f]{64}$/);
  expect(left).not.toContain(verifier);

  history.replaceState(null, '', `/#sign-in=${'A'.repeat(64)}`);
  replies['POST /api/auth/sso/finish'] = () => ({ body: { token: 'from-sso', user: user() } });
  render(<App />);
  await screen.findByRole('heading', { name: /Laptop/ });
  expect(location.pathname + location.hash).toBe('/a/a1');
  expect(calls.filter((c) => c.path === '/api/auth/sso/finish')).toHaveLength(1);
  expect(last('/api/auth/sso/finish').body).toMatchObject({ code: 'A'.repeat(64), verifier });
  expect(last('/api/auth/me').headers.Authorization).toBe('Bearer from-sso');
});

test('the single sign-on button shows only when offered, and a refusal is explained', async () => {
  setToken(null);
  replies['GET /api/auth/options'] = () => ({ body: { singleSignOn: 'Microsoft' } });
  replies['POST /api/auth/sso/finish'] = () => ({ status: 401, body: { code: 'sign_in_failed', title: 'You are not in a group that may use Custodia.' } });
  sessionStorage.setItem('custodia-sign-in', JSON.stringify({ verifier: 'v', path: '/' }));
  history.replaceState(null, '', `/#sign-in=${'B'.repeat(64)}`);
  render(<App />);
  expect((await screen.findByRole('alert')).textContent).toContain('not in a group');
  await screen.findByRole('button', { name: 'Sign in with Microsoft' });
});
