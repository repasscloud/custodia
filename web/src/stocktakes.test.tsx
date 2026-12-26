import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { App } from './App';
import { asset, change, last, server } from './test-server';

const id = '00000000-0000-0000-0000-0000000000d1', at = `/api/stocktakes/${id}`;
const progress = { expected: 10, verified: 4, remaining: 6, locationDiscrepancies: 1, conditionChanges: 0, unexpected: 0, unknown: 0, percentComplete: 40 };
const item = { id: 't1', assetId: 'a1', tag: 'IT-0001', name: 'Laptop', isExpected: true, outcome: 'WrongLocation', expectedLocation: 'Store room', foundLocation: 'Lobby', countedBy: 'Sam', countedAt: '2026-12-26T00:00:00Z', resolution: 'None' };
let take: Record<string, unknown>;
const open = (path = `/stocktakes/${id}`) => { history.replaceState(null, '', path); render(<App />); };
const counts = () => server.calls.filter((c) => c.path === `${at}/counts`);
const box = () => screen.findByLabelText('Scan or type a tag or serial number');

beforeEach(() => {
  take = { id, version: 2, name: 'January', status: 'InProgress', location: 'Head office', createdAt: '2026-12-20T00:00:00Z', progress };
  server.permissions = ['assets.read', 'stocktake.run', 'stocktake.approve'];
  Object.assign(server.replies, {
    'GET /api/stocktakes': () => ({ body: [take] }),
    [`GET ${at}`]: () => ({ body: take }),
    [`GET ${at}/items`]: () => ({ body: { items: [item], total: 1 } }),
    'POST /api/stocktakes': () => ({ status: 201, body: take }),
    'GET /api/locations': () => ({ body: [{ id: 'g1', version: 1, name: 'Lobby', isActive: true }] }),
  });
});

test('a stocktake is started for one place and opens', async () => {
  open('/stocktakes');
  await screen.findByText('4 of 10');
  await userEvent.click(screen.getByText('Start stocktake'));
  await userEvent.type(screen.getByLabelText('Name'), 'January');
  await userEvent.selectOptions(screen.getByLabelText('Location'), 'Lobby');
  await userEvent.click(screen.getByRole('button', { name: 'Start stocktake' }));
  await waitFor(() => expect(location.pathname).toBe(`/stocktakes/${id}`));
  expect(change()).toMatchObject({ path: '/api/stocktakes', body: { name: 'January', locationId: 'g1', departmentId: null, categoryId: null } });
});

test('quick scans are all counted in order, each with the place it was scanned in', async () => {
  server.replies[`POST ${at}/counts`] = () => ({ body: { item: { ...item, tag: counts().at(-1)!.body.code }, countedBefore: false, choices: [] } });
  open();
  await userEvent.type(await box(), 'A-1{Enter}');
  await userEvent.selectOptions(screen.getByLabelText('Where you are standing'), 'Lobby');
  await userEvent.type(await box(), 'A-2{Enter}A-3{Enter}');
  await screen.findByText('A-3 belongs in Store room. Recorded here.');
  expect(counts().map((c) => [c.body.code, c.body.locationId])).toEqual([['A-1', null], ['A-2', 'g1'], ['A-3', 'g1']]);
  expect((await box() as HTMLInputElement).value).toBe('');
});

test('a scan that fails says so, and the next one still counts', async () => {
  let tries = 0;
  server.replies[`POST ${at}/counts`] = () => (++tries === 1 ? { status: 503, body: { title: 'Try again.' } } : { body: { item: { ...item, outcome: 'Verified' }, countedBefore: true, choices: [] } });
  open();
  await userEvent.type(await box(), 'A-1{Enter}IT-0001{Enter}');
  await screen.findByText('IT-0001 is where it should be. It had been counted already.');
  expect(screen.getByText(/A-1 was not counted/)).toBeTruthy();
});

test('a serial number that two assets share asks which one', async () => {
  server.replies[`POST ${at}/counts`] = () => ({ body: counts().at(-1)!.body.code ? { countedBefore: false, choices: [asset(), { ...asset(), id: 'a2', tag: 'IT-0002' }] } : { item: { ...item, tag: 'IT-0002', outcome: 'Verified' }, countedBefore: false, choices: [] } });
  open();
  await userEvent.type(await box(), 'SN1{Enter}');
  await userEvent.click(await screen.findByRole('button', { name: /IT-0002/ }));
  await screen.findByText('IT-0002 is where it should be.');
  expect(change().body).toEqual({ assetId: 'a2', locationId: null, condition: null });
});

test('a wrong count is taken back after a question', async () => {
  open();
  await box();
  await userEvent.selectOptions(screen.getByLabelText('Where you are standing'), 'Lobby');
  await userEvent.click(await screen.findByLabelText('Remove the count of IT-0001'));
  await userEvent.click(screen.getByText('Remove the count'));
  await screen.findByRole('button', { name: 'Send for review' });
  // Still standing in the same place, so the next scan is not recorded without one.
  expect(screen.getByLabelText<HTMLSelectElement>('Where you are standing').value).toBe('g1');
  expect(change()).toMatchObject({ method: 'DELETE', path: `${at}/items/t1/count` });
});

test('approving sends the choices and version, and says what changed', async () => {
  take = { ...take, status: 'Review' };
  server.replies[`POST ${at}/complete`] = () => ({ body: { locationsUpdated: 1, conditionsUpdated: 0, markedMissing: 0, changedSinceCount: 2 } });
  open();
  await userEvent.click(await screen.findByText('Approve'));
  await userEvent.click(screen.getByLabelText(/not seen as missing/));
  await userEvent.click(screen.getByText('Approve and update assets'));
  expect((await screen.findByText(/^Approved/)).textContent).toContain('changed after the count: 2');
  expect(change()).toMatchObject({ path: `${at}/complete`, headers: { 'If-Match': '"2"' }, body: { updateLocations: true, updateConditions: true, markMissing: false } });
});

test('someone who may only count cannot approve, and the list can be narrowed', async () => {
  server.permissions = ['assets.read', 'stocktake.run'];
  take = { ...take, status: 'Review' };
  open();
  await screen.findByText('Keep counting');
  expect(screen.queryByText('Approve')).toBeNull();
  expect(last(`${at}/items`).query.get('show')).toBe('discrepancies');
  await userEvent.selectOptions(screen.getByLabelText('Show'), 'Not seen yet');
  await waitFor(() => expect(last(`${at}/items`).query.get('show')).toBe('Pending'));
});

test('a failed scan and an open question stay however much is scanned after them, and hold up the review', async () => {
  const code = () => counts().at(-1)!.body.code as string | undefined;
  let down = true;
  server.replies[`POST ${at}/counts`] = () => (code() === 'BAD' && down ? { status: 503, body: { title: 'Try again later.' } }
    : { body: code() === 'TWICE' ? { countedBefore: false, choices: [asset(), { ...asset(), id: 'a2', tag: 'IT-0002' }] } : { item: { ...item, tag: code() ?? 'IT-0002', outcome: 'Verified' }, countedBefore: false, choices: [] } });
  open();
  await userEvent.type(await box(), `BAD{Enter}TWICE{Enter}${Array.from({ length: 12 }, (_, i) => `A-${i}{Enter}`).join('')}`);
  await screen.findByText('A-11 is where it should be.');
  expect(screen.queryByText('A-0 is where it should be.')).toBeNull();
  const review = () => screen.getByRole<HTMLButtonElement>('button', { name: 'Send for review' });
  expect(review().disabled).toBe(true);
  down = false;
  await userEvent.click(screen.getByLabelText('Try BAD again'));
  await screen.findByText('BAD is where it should be.');
  expect(review().disabled).toBe(true);
  await userEvent.click(screen.getByRole('button', { name: /IT-0002/ }));
  await screen.findByText('IT-0002 is where it should be.');
  await waitFor(() => expect(review().disabled).toBe(false));
});
