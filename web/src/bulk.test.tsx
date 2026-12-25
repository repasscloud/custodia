import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test, vi } from 'vitest';
import { App } from './App';
import { asset, change, server } from './test-server';

beforeEach(() => {
  server.permissions = ['assets.read', 'assets.write', 'assets.assign', 'assets.archive'];
  server.replies['GET /api/assets'] = (c) => ({ body: { items: c.query.get('page') === '2' ? [{ ...asset(7), id: 'a3', tag: 'IT-0003' }] : [asset(3), { ...asset(5), id: 'a2', tag: 'IT-0002' }], total: 60 } });
  server.replies['GET /api/people'] = () => ({ body: { items: [{ id: 'p1', version: 1, name: 'Ana Ortiz', isActive: true }], total: 1 } });
  server.replies['GET /api/locations'] = () => ({ body: [{ id: 'l1', version: 1, name: 'Adelaide', isActive: true }] });
});

test('assets chosen on two pages change together, with their versions and only what was picked', async () => {
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Choose all on this page'));
  await userEvent.click(screen.getByText('Next'));
  await userEvent.click(await screen.findByLabelText('Choose IT-0003'));
  await screen.findByText('3 chosen');
  await userEvent.click(screen.getByText('Change them'));
  await userEvent.selectOptions(screen.getByLabelText('Location'), 'Adelaide');
  await userEvent.type(screen.getByLabelText('Hand to'), 'ana');
  await userEvent.click(await screen.findByRole('button', { name: /Ana Ortiz/ }));
  await userEvent.type(screen.getByLabelText('Reason, for the history'), 'Office move');
  await userEvent.click(screen.getByRole('button', { name: 'Change 3 assets' }));
  await waitFor(() => expect(screen.queryByText('3 chosen')).toBeNull());
  expect(change()).toMatchObject({ path: '/api/assets/bulk', body: { assets: [{ id: 'a1', version: 3 }, { id: 'a2', version: 5 }, { id: 'a3', version: 7 }], locationId: 'l1', custodianId: 'p1', reason: 'Office move' } });
  expect(Object.keys(change().body).sort()).toEqual(['assets', 'custodianId', 'locationId', 'reason']);
});

test('nothing is sent until something is picked, and a refusal keeps the choice', async () => {
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Choose IT-0001'));
  await userEvent.click(screen.getByText('Change them'));
  await userEvent.click(screen.getByRole('button', { name: 'Change 1 asset' }));
  expect((await screen.findByRole('alert')).textContent).toContain('Choose something to change.');
  expect(server.calls.some((c) => c.path === '/api/assets/bulk')).toBe(false);
  server.replies['POST /api/assets/bulk'] = () => ({ status: 422, body: { code: 'invalid', title: 'It is on loan.' } });
  await userEvent.selectOptions(screen.getByLabelText('Archive'), 'Archive');
  await userEvent.click(screen.getByRole('button', { name: 'Change 1 asset' }));
  await waitFor(() => expect(screen.getByRole('alert').textContent).toContain('It is on loan.'));
  expect(change().body.archived).toBe(true);
  await userEvent.click(screen.getByText('Cancel'));
  await screen.findByText('1 chosen');
});

test('when someone else changed one, the old choice is dropped so that trying again can work', async () => {
  server.replies['POST /api/assets/bulk'] = () => ({ status: 409, body: { code: 'conflict', title: 'Changed.' } });
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Choose IT-0001'));
  await userEvent.click(screen.getByText('Change them'));
  await userEvent.selectOptions(screen.getByLabelText('Archive'), 'Archive');
  await userEvent.click(screen.getByRole('button', { name: 'Change 1 asset' }));
  expect((await screen.findByRole('alert')).textContent).toContain('none were changed');
  await userEvent.click(screen.getByText('Cancel'));
  await screen.findByText('60 found');
  expect(screen.queryByText('1 chosen')).toBeNull();
});

test('a new search forgets the choice', async () => {
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Choose IT-0001'));
  await userEvent.type(screen.getByLabelText('Search'), 'dell');
  await waitFor(() => expect(screen.queryByText('1 chosen')).toBeNull());
});

test('only what the person may do is offered', async () => {
  server.permissions = ['assets.read', 'assets.write'];
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Choose IT-0001'));
  await userEvent.click(screen.getByText('Change them'));
  expect(screen.queryByLabelText('Archive')).toBeNull();
  expect(screen.queryByLabelText('Hand to')).toBeNull();
});

test('people who may only look cannot choose assets', async () => {
  server.permissions = ['assets.read'];
  render(<App />);
  await screen.findByText('60 found');
  expect(screen.queryByLabelText('Choose IT-0001')).toBeNull();
});

test('rows of the last search cannot be chosen while a new search is loading', async () => {
  render(<App />);
  await screen.findByLabelText('Choose IT-0001');
  let answer = () => {};
  const wait = new Promise<void>((ok) => { answer = ok; });
  const quick = globalThis.fetch;
  vi.stubGlobal('fetch', async (path: string, init: RequestInit) => { if (path.includes('search=dell')) await wait; return quick(path, init); });
  await userEvent.type(screen.getByLabelText('Search'), 'dell');
  await waitFor(() => expect(screen.getByLabelText<HTMLInputElement>('Choose all on this page').disabled).toBe(true));
  expect(screen.getByLabelText<HTMLInputElement>('Choose IT-0001').disabled).toBe(true);
  answer();
  await waitFor(() => expect(screen.getByLabelText<HTMLInputElement>('Choose IT-0001').disabled).toBe(false));
});

test('after a change, rows cannot be chosen until their new versions have arrived, even if reading them fails first', async () => {
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Choose IT-0001'));
  await userEvent.click(screen.getByText('Change them'));
  await userEvent.selectOptions(screen.getByLabelText('Archive'), 'Archive');
  const list = server.replies['GET /api/assets']!;
  server.replies['GET /api/assets'] = () => ({ status: 500, body: { title: 'Busy.' } });
  await userEvent.click(screen.getByRole('button', { name: 'Change 1 asset' }));
  await screen.findByRole('alert');
  expect(screen.getByLabelText<HTMLInputElement>('Choose IT-0001').disabled).toBe(true);
  server.replies['GET /api/assets'] = list;
  await userEvent.click(screen.getByText('Try again'));
  await waitFor(() => expect(screen.getByLabelText<HTMLInputElement>('Choose IT-0001').disabled).toBe(false));
});
