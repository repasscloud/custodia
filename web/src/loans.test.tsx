import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { App } from './App';
import { asset, change, last, server } from './test-server';

const loan = { id: 'l1', version: 4, status: 'OnLoan', isOverdue: true, assetId: 'a1', assetTag: 'IT-0001', assetName: 'Laptop', personId: 'p1', person: 'Ana Silva', from: '2026-12-01', due: '2026-12-10' };
const reserved = { ...loan, id: 'l2', version: 7, status: 'Reserved', isOverdue: false, person: 'Ben Okoro', from: '2027-01-05', due: '2027-01-09' };
const open = (path = '/loans') => { history.replaceState(null, '', path); render(<App />); };

beforeEach(() => {
  server.permissions = ['assets.read', 'assets.assign'];
  Object.assign(server.replies, {
    'GET /api/loans': () => ({ body: { items: [loan, reserved], total: 2 } }),
    'GET /api/people': () => ({ body: { items: [{ id: 'p2', version: 1, name: 'Cho Lin', isActive: true }], total: 1 } }),
    'GET /api/locations': () => ({ body: [{ id: 'g1', version: 1, name: 'Store room', isActive: true }] }),
    'GET /api/assets': () => ({ body: { items: [{ ...asset(), custodianId: undefined }], total: 1 } }),
  });
});

test('open loans are listed by due date, and the choice is kept in the address', async () => {
  open();
  await screen.findByText('2 found');
  expect(Object.fromEntries(last('/api/loans').query)).toMatchObject({ show: 'open', page: '1' });
  expect(within(screen.getByText('Ana Silva').closest('tr')!).getByText('Overdue')).toBeTruthy();
  expect(screen.getByRole('columnheader', { name: /Due back/ }).getAttribute('aria-sort')).toBe('ascending');
  await userEvent.selectOptions(screen.getByLabelText('Show'), 'Returned');
  await waitFor(() => expect(last('/api/loans').query.get('show')).toBe('returned'));
  expect(location.search).toContain('show=returned');
});

test('returning sends the place, condition and version', async () => {
  open();
  await userEvent.click(await screen.findByLabelText('Return: IT-0001, Ana Silva'));
  await userEvent.selectOptions(screen.getByLabelText('Put it in'), 'Store room');
  await userEvent.selectOptions(screen.getByLabelText('Condition'), 'Fair');
  await userEvent.click(screen.getByRole('button', { name: 'Return' }));
  await screen.findByText('2 found');
  expect(change()).toMatchObject({ path: '/api/loans/l1/return', headers: { 'If-Match': '"4"' }, body: { locationId: 'g1', condition: 'Fair', note: null } });
});

test('an asset and a person are found by typing, then it is lent now', async () => {
  open();
  await userEvent.click(await screen.findByText('Lend or reserve'));
  await userEvent.click(screen.getByRole('button', { name: 'Lend' }));
  await userEvent.type(screen.getByLabelText('Due back'), '2099-01-31');
  await userEvent.click(screen.getByRole('button', { name: 'Lend' }));
  expect((await screen.findByRole('alert')).textContent).toContain('Choose an asset.');
  await userEvent.type(screen.getByLabelText('Asset'), 'IT-0001');
  await userEvent.click(await screen.findByRole('button', { name: /IT-0001/ }));
  await userEvent.type(screen.getByLabelText('Person'), 'cho');
  await userEvent.click(await screen.findByRole('button', { name: 'Cho Lin' }));
  await userEvent.click(screen.getByRole('button', { name: 'Lend' }));
  await screen.findByText('2 found');
  expect(change()).toMatchObject({ path: '/api/loans', body: { assetId: 'a1', personId: 'p2', lendNow: true, from: null, due: '2099-01-31', note: null } });
});

test('an asset somebody holds is reserved from its own page, and a clash is explained', async () => {
  server.replies['GET /api/assets/a1'] = () => ({ body: { summary: { ...asset(), custodian: 'Ana Silva' }, fields: [] } });
  server.replies['POST /api/loans'] = () => ({ status: 422, body: { code: 'invalid', title: 'It is already reserved for those dates.' } });
  open('/a/a1');
  await userEvent.click(await screen.findByText('Lend or reserve'));
  expect(screen.getByText(/Ana Silva holds it now/)).toBeTruthy();
  await userEvent.type(screen.getByLabelText('Person'), 'cho');
  await userEvent.click(await screen.findByRole('button', { name: 'Cho Lin' }));
  await userEvent.type(screen.getByLabelText('Due back'), '2099-01-31');
  await userEvent.click(screen.getByRole('button', { name: 'Reserve' }));
  expect((await screen.findByRole('alert')).textContent).toContain('It is already reserved for those dates.');
  // Without a start date the server uses its own today.
  expect(change().body).toMatchObject({ assetId: 'a1', lendNow: false, from: null });
});

test('a reservation is handed over, moved or cancelled, each after a question', async () => {
  open();
  for (const [button, action, path] of [['Hand over', 'Hand over', 'lend'], ['Cancel', 'Cancel the reservation', 'cancel']] as const) {
    await userEvent.click(await screen.findByLabelText(`${button}: IT-0001, Ben Okoro`));
    expect(server.calls.some((c) => c.path === `/api/loans/l2/${path}`)).toBe(false);
    await userEvent.click(screen.getByRole('button', { name: action }));
    await screen.findByText('2 found');
    expect(change()).toMatchObject({ path: `/api/loans/l2/${path}`, headers: { 'If-Match': '"7"' } });
  }
  await userEvent.click(screen.getByLabelText('Change date: IT-0001, Ben Okoro'));
  await userEvent.clear(screen.getByLabelText('Due back'));
  await userEvent.type(screen.getByLabelText('Due back'), '2027-01-20');
  await userEvent.click(screen.getByRole('button', { name: 'Change date' }));
  await screen.findByText('2 found');
  expect(change()).toMatchObject({ path: '/api/loans/l2/extend', body: { due: '2027-01-20' } });
});

test('someone who may only read sees loans without any buttons', async () => {
  server.permissions = ['assets.read'];
  open();
  await screen.findByText('2 found');
  expect(screen.queryByText('Lend or reserve')).toBeNull();
  expect(screen.queryByText('Return')).toBeNull();
  expect(screen.queryByRole('columnheader', { name: 'Change' })).toBeNull();
});
