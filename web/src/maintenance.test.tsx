import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { App } from './App';
import { change, last, server } from './test-server';

const plan = { id: 'm1', version: 2, assetId: 'a1', assetTag: 'IT-0001', assetName: 'Laptop', kind: 'Service', name: 'Annual service', nextDue: '2026-01-05', isOverdue: true, intervalMonths: 12, supplierId: 's9', supplier: 'Fixers', isActive: true };
const job = { id: 'j1', version: 3, assetId: 'a1', assetTag: 'IT-0001', assetName: 'Laptop', kind: 'Repair', status: 'Open', title: 'Broken screen', openedAt: '2026-12-01T00:00:00Z' };
beforeEach(() => {
  server.permissions = ['assets.read', 'maintenance.write'];
  Object.assign(server.replies, {
    'GET /api/suppliers': () => ({ body: [{ id: 's9', version: 1, name: 'Fixers', isActive: true }] }),
    'GET /api/maintenance/plans': () => ({ body: { items: [plan], total: 1 } }),
    'GET /api/maintenance/jobs': () => ({ body: { items: [job], total: 1 } }),
  });
});

test('open work is listed newest first, and finishing sends the version and the details', async () => {
  history.replaceState(null, '', '/maintenance');
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Finish Broken screen'));
  expect(last('/api/maintenance/jobs').query.get('status')).toBe('Open');
  await userEvent.type(screen.getByLabelText('Cost'), '120.5');
  await userEvent.type(screen.getByLabelText('Currency'), 'AUD');
  await userEvent.selectOptions(screen.getByLabelText('Result'), 'Failed');
  await userEvent.click(screen.getByText('Finish work'));
  await screen.findByText('1 found');
  expect(change()).toMatchObject({ path: '/api/maintenance/jobs/j1/complete', body: { outcome: 'Failed', cost: 120.5, currency: 'AUD', reference: null } });
  expect(change().body.completedOn).toMatch(/^\d{4}-\d\d-\d\d$/);
  expect(change().headers['If-Match']).toBe('"3"');
});

test('sorting starts from the usual order and turns round', async () => {
  history.replaceState(null, '', '/maintenance');
  render(<App />);
  const opened = await screen.findByRole('button', { name: /Opened/ });
  expect(opened.closest('th')!.getAttribute('aria-sort')).toBe('descending');
  await userEvent.click(opened);
  await waitFor(() => expect(last('/api/maintenance/jobs').query.get('descending')).toBe('false'));
});

test('plans show what is overdue, and starting one uses its supplier', async () => {
  history.replaceState(null, '', '/maintenance/plans');
  render(<App />);
  await screen.findByText('overdue');
  await userEvent.click(screen.getByLabelText('Only overdue'));
  await waitFor(() => expect(last('/api/maintenance/plans').query.get('overdue')).toBe('true'));
  await userEvent.click(await screen.findByLabelText('Start Annual service'));
  await userEvent.click(screen.getByRole('button', { name: 'Start work' }));
  await screen.findByText('1 found');
  expect(change().body).toEqual({ assetId: 'a1', planId: 'm1', kind: null, title: null, supplierId: 's9', notes: null, outOfService: false });
});

test('a repair and a plan are added from the asset, which loads again because its status may change', async () => {
  history.replaceState(null, '', '/a/a1');
  render(<App />);
  await userEvent.click(await screen.findByText('Report a repair'));
  await userEvent.type(screen.getByLabelText('What is wrong'), 'No power');
  const before = server.calls.filter((c) => c.path === '/api/assets/a1').length;
  await userEvent.click(screen.getByText('Report the repair'));
  await screen.findByText('Plan maintenance');
  expect(change().body).toMatchObject({ assetId: 'a1', kind: 'Repair', title: 'No power', outOfService: true });
  await waitFor(() => expect(server.calls.filter((c) => c.path === '/api/assets/a1').length).toBe(before + 1));
  await userEvent.click(screen.getByText('Plan maintenance'));
  await userEvent.type(screen.getByLabelText('Name'), 'Test and tag');
  await userEvent.type(screen.getByLabelText('Next due'), '2027-03-01');
  await userEvent.type(screen.getByLabelText('Repeats every (months)'), '6');
  await userEvent.click(screen.getByText('Add plan'));
  await screen.findByText('Plan maintenance');
  expect(change()).toMatchObject({ path: '/api/assets/a1/maintenance-plans', body: { name: 'Test and tag', kind: 'Service', nextDue: '2027-03-01', intervalMonths: 6, supplierId: null, isActive: true } });
});

test('people without the permission see maintenance but cannot change it', async () => {
  server.permissions = ['assets.read'];
  history.replaceState(null, '', '/maintenance');
  render(<App />);
  await screen.findByText('Broken screen');
  expect(within(screen.getByRole('table')).queryByText('Finish')).toBeNull();
});
