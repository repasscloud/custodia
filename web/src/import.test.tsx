import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test, vi } from 'vitest';
import { App } from './App';
import { change, server } from './test-server';

const upload = { id: 'i1', fileName: 'assets.csv', rows: 2, columns: ['Tag', 'Item', 'Room'], sample: [['A1', 'Desk', 'Lab']], suggestedMapping: { Tag: 'tag', Item: 'name' }, targets: [{ target: 'tag', label: 'Asset tag', required: true }, { target: 'name', label: 'Name', required: false }, { target: 'location', label: 'Location', required: false }] };
const result = { created: 1, updated: 0, unchanged: 0, invalid: 1, errors: [{ row: 3, tag: 'A2', message: 'The date is wrong.' }], sample: [{ row: 2, tag: 'A1', name: 'Desk', action: 'Create' }], willCreate: ['Location: Lab'] };
const layout = { id: 'l1', version: 4, name: 'Suppliers', options: { mapping: { TAG: 'tag', Room: 'location', Item: 'field:gone', Colour: 'name' }, mode: 'Update', createMissing: true, dateFormat: 'dd/MM/yyyy', defaultCategoryId: 'gone', skipInvalidRows: false } };
const job = { id: 'i0', fileName: 'old.csv', createdBy: 'Sam', createdAt: '2026-12-01T00:00:00Z', status: 'Committed', created: 3, updated: 2, skipped: 0 };

beforeEach(() => {
  server.permissions = ['assets.read', 'assets.import', 'assets.archive', 'structure.write'];
  Object.assign(server.replies, {
    'GET /api/imports': () => ({ body: [job, { ...job, id: 'i9', fileName: 'never-finished.csv', status: 'Uploaded' }] }),
    'POST /api/imports': () => ({ body: upload }),
    'GET /api/import-presets': () => ({ body: [layout] }),
    'POST /api/imports/i1/preview': () => ({ body: result }),
    'POST /api/imports/i1/commit': () => ({ body: result }),
  });
  history.replaceState(null, '', '/import');
});
const choose = async () => userEvent.upload(await screen.findByLabelText('Spreadsheet'), new File(['Tag,Item\nA1,Desk'], 'assets.csv', { type: 'text/csv' }));

test('a file is matched, checked, and imported only once its problems are dealt with', async () => {
  render(<App />);
  await choose();
  await screen.findByText('assets.csv: 2 rows');
  const sent = server.calls.find((c) => c.path === '/api/imports' && c.method === 'POST')!;
  expect((sent.body.get('file') as File).name).toBe('assets.csv');
  expect(sent.headers['Content-Type']).toBeUndefined();
  await userEvent.selectOptions(screen.getByLabelText('Room goes into'), 'Location');
  await userEvent.click(screen.getByText('Check the file'));
  await screen.findByText(/The date is wrong/);
  const go = screen.getByRole<HTMLButtonElement>('button', { name: 'Import 1 assets' });
  expect(go.disabled).toBe(true);
  await userEvent.click(screen.getByLabelText('Leave these rows out and import the rest'));
  await userEvent.click(go);
  await screen.findByText('Import finished');
  expect(change()).toMatchObject({ path: '/api/imports/i1/commit', body: { mapping: { Tag: 'tag', Item: 'name', Room: 'location' }, mode: 'Upsert', createMissing: true, skipInvalidRows: true } });
});

test('one field is filled from one column', async () => {
  render(<App />);
  await choose();
  await userEvent.selectOptions(await screen.findByLabelText('Room goes into'), 'Name');
  expect(screen.getByLabelText<HTMLSelectElement>('Item goes into').value).toBe('');
});

test('a saved layout fills in what still exists, and saving under its name replaces it', async () => {
  render(<App />);
  await choose();
  await userEvent.selectOptions(await screen.findByLabelText('Saved layout'), 'Suppliers');
  await screen.findByText('Not in this file: Colour');
  await userEvent.click(screen.getByText('Save this layout'));
  await userEvent.click(await screen.findByText('Replace layout'));
  await screen.findByText('Check the file');
  expect(change()).toMatchObject({ method: 'PUT', path: '/api/import-presets/l1', body: { name: 'Suppliers', options: { mapping: { Tag: 'tag', Room: 'location' }, mode: 'Update', dateFormat: 'dd/MM/yyyy', defaultCategoryId: null } } });
  expect(change().headers['If-Match']).toBe('"4"');
});

test('undo says what will happen before anything changes', async () => {
  server.replies['POST /api/imports/i0/undo'] = () => ({ body: { restored: 2, archived: 2, skipped: 1, problems: [{ tag: 'A9', message: 'Changed since.' }] } });
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Undo old.csv'));
  await screen.findByText(/cannot be put back: 1 \(A9\)/);
  expect(change().query.get('check')).toBe('true');
  expect(screen.queryByText('never-finished.csv')).toBeNull();
  await userEvent.click(screen.getByText('Undo import'));
  await screen.findByText(/Import undone: 2 put back/);
  expect(change().query.has('check')).toBe(false);
});

test('without the permission to add places, that option is neither shown nor sent', async () => {
  server.permissions = ['assets.read', 'assets.import'];
  render(<App />);
  await choose();
  await userEvent.click(await screen.findByText('Check the file'));
  await screen.findByText('What will happen');
  expect(change().body.createMissing).toBe(false);
  await waitFor(() => expect(screen.queryByLabelText('Undo old.csv')).toBeNull());
});

test('nothing can be changed while the file is checked, so what is imported is what was checked', async () => {
  let answer = () => {};
  const wait = new Promise<void>((ok) => { answer = ok; });
  render(<App />);
  await choose();
  await screen.findByText('assets.csv: 2 rows');
  const quick = globalThis.fetch;
  vi.stubGlobal('fetch', async (path: string, init: RequestInit) => { if (path.endsWith('/preview')) await wait; return quick(path, init); });
  await userEvent.click(screen.getByText('Check the file'));
  await userEvent.selectOptions(screen.getByLabelText('Dates are written as'), 'dd/MM/yyyy');
  await userEvent.selectOptions(screen.getByLabelText('Saved layout'), '');
  expect(screen.getByLabelText<HTMLSelectElement>('Dates are written as').value).toBe('yyyy-MM-dd');
  answer();
  await screen.findByText(/The date is wrong/);
});
