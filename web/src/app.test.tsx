import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { setToken, startSingleSignOn } from './api';
import { App } from './App';
import { asset, last, server, user } from './test-server';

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
  server.replies['POST /api/auth/sign-in'] = () => ({ status: 401, body: { code: 'sign_in_failed', title: 'The user name or password is wrong.' } });
  render(<App />);
  await userEvent.type(screen.getByLabelText('User name'), 'sam');
  await userEvent.type(screen.getByLabelText('Password'), 'x{Enter}');
  expect((await screen.findByRole('alert')).textContent).toBe('The user name or password is wrong.');
});

test('typing searches once after a pause, goes back to page one and updates the address', async () => {
  history.replaceState(null, '', '/?page=2');
  render(<App />);
  await screen.findByText('Page 2 of 3');
  server.calls = [];
  await userEvent.type(screen.getByLabelText('Search'), 'dell');
  await waitFor(() => expect(location.search).toBe('?search=dell'));
  await waitFor(() => expect(server.calls.length).toBeGreaterThan(0));
  expect(server.calls.map((c) => [c.query.get('search'), c.query.get('page')])).toEqual([['dell', '1']]);
});

test('a label address opens the asset, and saving sends its version and every value', async () => {
  history.replaceState(null, '', '/a/a1');
  server.replies['PUT /api/assets/a1'] = () => ({ body: {} });
  render(<App />);
  await userEvent.click(await screen.findByText('Edit'));
  const name = screen.getByLabelText('Name');
  await userEvent.clear(name);
  await userEvent.type(name, 'New name');
  await userEvent.click(screen.getByText('Save changes'));
  await screen.findByText('Details');
  const put = server.calls.find((c) => c.method === 'PUT')!;
  expect(put.headers['If-Match']).toBe('"1"');
  expect(put.body).toMatchObject({ tag: 'IT-0001', name: 'New name', categoryId: 'c1', custodianId: 'p1', fields: { f1: '16' } });
});

test('a conflicting change keeps what was typed', async () => {
  history.replaceState(null, '', '/a/a1');
  server.replies['PUT /api/assets/a1'] = () => ({ status: 409, body: { code: 'conflict', title: 'Changed.' } });
  render(<App />);
  await userEvent.click(await screen.findByText('Edit'));
  await userEvent.type(screen.getByLabelText('Model'), 'Mark 2');
  await userEvent.click(screen.getByText('Save changes'));
  expect((await screen.findByRole('alert')).textContent).toContain('Someone else changed this asset');
  expect((screen.getByLabelText('Model') as HTMLInputElement).value).toBe('Mark 2');
  const reads = () => server.calls.filter((c) => c.method === 'GET' && c.path === '/api/assets/a1').length, before = reads();
  await userEvent.click(screen.getByText('Cancel'));
  await waitFor(() => expect(reads()).toBe(before + 1));
});

test('read-only users are not offered changes or reports they cannot run', async () => {
  server.permissions = ['assets.read'];
  history.replaceState(null, '', '/a/a1');
  render(<App />);
  await screen.findByText('Details');
  expect(screen.queryByText('Edit')).toBeNull();
  expect(within(screen.getByRole('navigation')).queryByText('Reports')).toBeNull();
});

test('a full server keeps the user signed in and says why', async () => {
  server.replies['GET /api/assets'] = () => ({ status: 409, body: { code: 'seats_full', title: 'All 3 seats are in use.' } });
  render(<App />);
  expect((await screen.findByRole('status')).textContent).toBe('All 3 seats are in use.');
  expect(sessionStorage.length).toBe(1);
});

test('an ended session returns to sign-in', async () => {
  server.replies['GET /api/assets'] = () => ({ status: 401, body: { code: 'unauthorized', title: 'Sign in.' } });
  render(<App />);
  expect((await screen.findByRole('alert')).textContent).toBe('Your session has ended. Sign in again.');
  expect(sessionStorage.length).toBe(0);
});

test('a report runs with its parameters', async () => {
  history.replaceState(null, '', '/reports/warranty');
  server.replies['GET /api/reports'] = () => ({ body: [{ slug: 'warranty', name: 'Warranty expiring', parameters: [{ name: 'until', label: 'Until', type: 'date', default: '2027-01-01', required: true }] }] });
  server.replies['POST /api/reports/warranty/run'] = () => ({ body: { columns: [{ label: 'Tag', type: 'text' }], rows: [['IT-0001']], truncated: false } });
  render(<App />);
  await userEvent.click(await screen.findByText('Run report'));
  await screen.findByText('IT-0001');
  expect(last('/api/reports/warranty/run').body).toEqual({ format: 'json', parameters: { until: '2027-01-01' } });
});

test('an asset with a photo shows its thumbnail in the list, fetched with the sign-in', async () => {
  server.replies['GET /api/assets'] = () => ({ body: { items: [{ ...asset(), photoId: 'p9' }, { ...asset(), id: 'a2', tag: 'IT-0002' }], total: 2 } });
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
  server.replies['POST /api/auth/sso/finish'] = () => ({ body: { token: 'from-sso', user: user() } });
  render(<App />);
  await screen.findByRole('heading', { name: /Laptop/ });
  expect(location.pathname + location.hash).toBe('/a/a1');
  expect(server.calls.filter((c) => c.path === '/api/auth/sso/finish')).toHaveLength(1);
  expect(last('/api/auth/sso/finish').body).toMatchObject({ code: 'A'.repeat(64), verifier });
  expect(last('/api/auth/me').headers.Authorization).toBe('Bearer from-sso');
});

test('the single sign-on button shows only when offered, and a refusal is explained', async () => {
  setToken(null);
  server.replies['GET /api/auth/options'] = () => ({ body: { singleSignOn: 'Microsoft' } });
  server.replies['POST /api/auth/sso/finish'] = () => ({ status: 401, body: { code: 'sign_in_failed', title: 'You are not in a group that may use Custodia.' } });
  sessionStorage.setItem('custodia-sign-in', JSON.stringify({ verifier: 'v', path: '/' }));
  history.replaceState(null, '', `/#sign-in=${'B'.repeat(64)}`);
  render(<App />);
  expect((await screen.findByRole('alert')).textContent).toContain('not in a group');
  await screen.findByRole('button', { name: 'Sign in with Microsoft' });
});

test('the logo is the one in assets/branding, and leads back to the assets', async () => {
  const files = import.meta.glob<string>(['../public/*.svg', '../../assets/branding/*.svg'], { query: '?raw', import: 'default', eager: true });
  expect(files['../public/logo.svg']).toContain('<svg');
  expect(files['../public/logo.svg']).toBe(files['../../assets/branding/custodia-logo-dark.svg']);
  expect(files['../public/icon.svg']).toBe(files['../../assets/branding/custodia-mark.svg']);
  render(<App />);
  expect((await screen.findByRole('link', { name: 'Custodia' })).getAttribute('href')).toBe('/');
});
