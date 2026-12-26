import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { App } from './App';
import { asset, change, last, server } from './test-server';

const id = '00000000-0000-0000-0000-0000000000c1';
const row = { id, version: 1, kind: 'Onboarding', status: 'Open', personId: 'p2', person: 'Cho Lin', title: 'Onboarding: Cho Lin', due: '2026-12-01', isOverdue: true, done: 0, total: 2, createdAt: '2026-11-20T00:00:00Z' };
const items = [
  { id: 'i1', position: 0, description: 'Laptop', categoryId: 'c1', isDone: false },
  { id: 'i2', position: 1, description: 'Building pass', isDone: false },
];
const kit = { id: 'k1', version: 5, name: 'New starter', items: [{ description: 'Laptop', categoryId: 'c1' }, { description: 'Building pass' }] };
let list: Record<string, unknown>;
const open = (path = '/checklists') => { history.replaceState(null, '', path); render(<App />); };

beforeEach(() => {
  list = { ...row, items };
  server.permissions = ['assets.read', 'assets.assign', 'structure.read', 'structure.write'];
  Object.assign(server.replies, {
    'GET /api/checklists/search': () => ({ body: { items: [row], total: 1 } }),
    [`GET /api/checklists/${id}`]: () => ({ body: list }),
    'POST /api/checklists': () => ({ status: 201, body: list }),
    'GET /api/kits': () => ({ body: [kit] }),
    'GET /api/people': () => ({ body: { items: [{ id: 'p2', version: 1, name: 'Cho Lin', isActive: true }], total: 1 } }),
    'GET /api/categories': () => ({ body: [{ id: 'c1', version: 1, name: 'Laptop', isActive: true }] }),
    'GET /api/assets': () => ({ body: { items: [asset()], total: 1 } }),
  });
});

test('checklists are filtered, and a title opens one', async () => {
  open();
  await screen.findByText('1 found');
  expect(Object.fromEntries(last('/api/checklists/search').query)).toMatchObject({ show: 'open', page: '1' });
  expect(within(screen.getByText('Cho Lin').closest('tr')!).getByText('Overdue')).toBeTruthy();
  await userEvent.selectOptions(screen.getByLabelText('Type'), 'Return');
  await waitFor(() => expect(last('/api/checklists/search').query.get('kind')).toBe('Return'));
  await userEvent.click(await screen.findByText('Onboarding: Cho Lin'));
  await screen.findByText('Building pass', { exact: false });
  expect(location.pathname).toBe(`/checklists/${id}`);
});

test('onboarding starts from a kit and opens the new checklist', async () => {
  open();
  await userEvent.click(await screen.findByText('Onboard someone'));
  await userEvent.type(await screen.findByLabelText('Person'), 'cho');
  await userEvent.click(await screen.findByRole('button', { name: 'Cho Lin' }));
  await userEvent.click(screen.getByText('Start checklist'));
  await waitFor(() => expect(location.pathname).toBe(`/checklists/${id}`));
  expect(change()).toMatchObject({ path: '/api/checklists', body: { kind: 'Onboarding', personId: 'p2', kitId: 'k1', due: null } });
});

test('a tracked item asks which asset, and any other is simply ticked', async () => {
  open(`/checklists/${id}`);
  await userEvent.click(await screen.findByLabelText('Hand over: Laptop'));
  await userEvent.click(screen.getByRole('button', { name: 'Hand over' }));
  expect((await screen.findByRole('alert')).textContent).toContain('Choose the asset');
  await userEvent.type(screen.getByLabelText('Asset'), 'IT-0001');
  await userEvent.click(await screen.findByRole('button', { name: /IT-0001/ }));
  await userEvent.click(screen.getByRole('button', { name: 'Hand over' }));
  await userEvent.click(await screen.findByLabelText('Done: Building pass'));
  await waitFor(() => expect(change().path).toBe(`/api/checklists/${id}/items/i2/complete`));
  expect(server.calls.find((c) => c.path === `/api/checklists/${id}/items/i1/complete`)!.body).toEqual({ assetId: 'a1' });
});

test('finishing waits for every item, and a refusal is shown', async () => {
  open(`/checklists/${id}`);
  const finish = () => screen.getByRole<HTMLButtonElement>('button', { name: 'Finish' });
  await screen.findByText('Finish');
  expect(finish().disabled).toBe(true);
  await userEvent.click(screen.getByLabelText('Skip: Laptop'));
  list = { ...row, kind: 'Return', done: 2, items: [{ ...items[0], skipReason: 'Has one' }, { ...items[1], isDone: true, doneBy: 'Sam' }] };
  await userEvent.type(screen.getByLabelText('Reason'), 'Has one');
  await userEvent.click(screen.getByRole('button', { name: 'Skip' }));
  expect(await screen.findByText('Skipped: Has one')).toBeTruthy();
  expect(change().body).toEqual({ reason: 'Has one' });
  expect(screen.getByText('Done by Sam')).toBeTruthy();
  server.replies[`POST /api/checklists/${id}/complete`] = () => ({ status: 422, body: { code: 'invalid', title: 'Refresh the list first.' } });
  await userEvent.click(finish());
  expect((await screen.findByRole('alert')).textContent).toContain('Refresh the list first.');
  await userEvent.click(screen.getByText('Check for newer items'));
  await waitFor(() => expect(change().path).toBe(`/api/checklists/${id}/refresh`));
});

test('editing a kit keeps each category, and sends the version', async () => {
  open('/checklists/kits');
  await userEvent.click(await screen.findByRole('button', { name: 'New starter' }));
  await userEvent.click(screen.getByLabelText('Remove item 2'));
  await userEvent.click(screen.getByText('Add an item'));
  await userEvent.type(screen.getByLabelText('Item 2'), 'Headset');
  await userEvent.click(screen.getByText('Save changes'));
  await waitFor(() => expect(change()).toMatchObject({ method: 'PUT', path: '/api/kits/k1', headers: { 'If-Match': '"5"' }, body: { name: 'New starter', items: [{ description: 'Laptop', categoryId: 'c1' }, { description: 'Headset', categoryId: null }] } }));
});

test('someone who cannot assign assets is not offered checklists', async () => {
  server.permissions = ['assets.read'];
  open('/');
  await screen.findByRole('link', { name: 'Loans' });
  expect(screen.queryByRole('link', { name: 'Checklists' })).toBeNull();
});

test('when the kits cannot be read, the reason is shown with a way back', async () => {
  server.replies['GET /api/kits'] = () => ({ status: 403, body: { code: 'forbidden', title: 'You do not have permission.' } });
  open();
  await userEvent.click(await screen.findByText('Onboard someone'));
  await screen.findByRole('alert');
  await userEvent.click(screen.getByText('Back'));
  await screen.findByText('1 found');
});

test('equipment can be collected from someone who has left, and only active people are onboarded', async () => {
  server.replies['GET /api/people'] = () => ({ body: { items: last('/api/people').query.get('includeInactive') ? [{ id: 'p9', version: 1, name: 'Lee Gone', isActive: false }] : [], total: 0 } });
  open();
  await userEvent.click(await screen.findByText('Collect equipment'));
  await userEvent.type(await screen.findByLabelText('Person'), 'lee');
  await userEvent.click(await screen.findByRole('button', { name: /Lee Gone.*inactive/s }));
  await userEvent.click(screen.getByText('Start checklist'));
  await waitFor(() => expect(change()).toMatchObject({ path: '/api/checklists', body: { kind: 'Return', personId: 'p9' } }));
  cleanup();
  open();
  await userEvent.click(await screen.findByText('Onboard someone'));
  await userEvent.type(await screen.findByLabelText('Person'), 'lee');
  await screen.findByText('No one matches.');
});
