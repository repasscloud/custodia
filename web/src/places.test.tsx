import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { App } from './App';
import { inOrder } from './PlacesPage';
import { change, last, server } from './test-server';

const person = { id: 'p1', version: 4, name: 'Ana Ortiz', email: 'ana@example.com', externalId: '77', departmentId: 'd1', isActive: true, fromDirectory: false };
beforeEach(() => {
  server.permissions = ['assets.read', 'structure.read', 'structure.write'];
  Object.assign(server.replies, {
    'GET /api/people': () => ({ body: { items: [person], total: 60 } }),
    'GET /api/departments': () => ({ body: [{ id: 'd1', version: 1, name: 'Sales', isActive: true }, { id: 'd2', version: 1, name: 'Finance', isActive: true }] }),
    'GET /api/locations': () => ({ body: [
      { id: 'l3', version: 1, name: 'Level 1', parentId: 'l2', isActive: true, kind: 'Floor' },
      { id: 'l1', version: 2, name: 'Adelaide', isActive: true, kind: 'Site' },
      { id: 'l2', version: 5, name: 'Head office', parentId: 'l1', isActive: true, kind: 'Building' },
      { id: 'l4', version: 1, name: 'Sydney', isActive: false, kind: 'Site' },
    ] }),
  });
});

test('people are searched and paged on the server', async () => {
  history.replaceState(null, '', '/people');
  render(<App />);
  await screen.findByText('60 found');
  await userEvent.click(screen.getByText('Next'));
  await waitFor(() => expect(last('/api/people').query.get('page')).toBe('2'));
  await userEvent.type(screen.getByLabelText('Search'), 'ana');
  await waitFor(() => expect(location.search).toBe('?search=ana'));
  expect(last('/api/people').query.get('page')).toBe('1');
});

test('editing a person sends every value and the version', async () => {
  history.replaceState(null, '', '/people');
  server.replies['PUT /api/people/p1'] = () => ({ body: {} });
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Edit Ana Ortiz'));
  await userEvent.clear(screen.getByLabelText('Email'));
  await userEvent.selectOptions(screen.getByLabelText('Department'), 'Finance');
  await userEvent.click(screen.getByLabelText('Can hold assets'));
  await userEvent.click(screen.getByText('Save changes'));
  await screen.findByText('60 found');
  expect(change().headers['If-Match']).toBe('"4"');
  expect(change().body).toEqual({ name: 'Ana Ortiz', email: null, externalId: '77', departmentId: 'd2', isActive: false });
});

test('a refused person keeps what was typed and says why', async () => {
  history.replaceState(null, '', '/people');
  server.replies['POST /api/people'] = () => ({ status: 422, body: { code: 'invalid', title: 'Email is not valid.', field: 'Email' } });
  render(<App />);
  await userEvent.click(await screen.findByText('Add person'));
  await userEvent.type(screen.getByLabelText('Name'), 'Kim');
  await userEvent.type(screen.getByLabelText('Email'), 'kim');
  await userEvent.click(screen.getByRole('button', { name: 'Add person' }));
  expect((await screen.findByRole('alert')).textContent).toContain('Email is not valid.');
  expect((screen.getByLabelText('Name') as HTMLInputElement).value).toBe('Kim');
});

test("a person's assets can be opened, and the filter taken off", async () => {
  history.replaceState(null, '', '/people');
  render(<App />);
  await userEvent.click(await screen.findByText('Assets held'));
  await screen.findByText(/Only assets held by/);
  expect(last('/api/assets').query.get('custodianId')).toBe('p1');
  await userEvent.click(screen.getByText("Show everyone's"));
  await waitFor(() => expect(last('/api/assets').query.get('custodianId')).toBeNull());
});

test('places show inside each other, and even a loop shows every record', () => {
  const node = (id: string, parentId?: string) => ({ id, version: 1, name: id, parentId, isActive: true });
  expect(inOrder([node('b', 'a'), node('c', 'b'), node('a')]).map((r) => `${r.depth}${r.node.id}`)).toEqual(['0a', '1b', '2c']);
  expect(inOrder([node('x', 'y'), node('y', 'x'), node('z', 'gone')]).map((r) => r.node.id).sort()).toEqual(['x', 'y', 'z']);
});

test('a place cannot be put inside itself, and the lists reload after a change', async () => {
  history.replaceState(null, '', '/places/locations');
  server.replies['PUT /api/locations/l2'] = () => ({ body: {} });
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Edit Head office'));
  const inside = screen.getByLabelText('Inside');
  expect(within(inside).getAllByRole('option').map((o) => o.textContent)).toEqual(['Nothing, it is at the top', 'Adelaide']);
  await userEvent.selectOptions(inside, '');
  const before = server.calls.filter((c) => c.path === '/api/locations').length;
  await userEvent.click(screen.getByText('Save changes'));
  await screen.findByRole('heading', { name: 'Locations' });
  expect(change().body).toEqual({ name: 'Head office', parentId: null, kind: 'Building', isActive: true });
  expect(change().headers['If-Match']).toBe('"5"');
  expect(server.calls.filter((c) => c.path === '/api/locations').length).toBe(before + 1);
});

test('a saved change is not lost when the list cannot be refreshed', async () => {
  history.replaceState(null, '', '/places/locations');
  server.replies['POST /api/locations'] = () => ({ body: {} });
  render(<App />);
  await userEvent.click(await screen.findByText('Add location'));
  await userEvent.type(screen.getByLabelText('Name'), 'Perth');
  const answer = server.replies['GET /api/locations']!;
  server.replies['GET /api/locations'] = () => ({ status: 503, body: { title: 'Busy.' } });
  await userEvent.click(screen.getByRole('button', { name: 'Add location' }));
  expect((await screen.findByRole('alert')).textContent).toContain('Your change is saved');
  server.replies['GET /api/locations'] = answer;
  await userEvent.click(screen.getByText('Try again'));
  await waitFor(() => expect(screen.queryByRole('alert')).toBeNull());
  expect(server.calls.filter((c) => c.method === 'POST' && c.path === '/api/locations')).toHaveLength(1);
});

test('deleting asks first, and a place in use stays with the reason', async () => {
  history.replaceState(null, '', '/places/locations');
  server.replies['DELETE /api/locations/l1'] = () => ({ status: 409, body: { code: 'in_use', title: 'This record is still in use.' } });
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Edit Adelaide'));
  await userEvent.click(screen.getByText('Delete'));
  expect(server.calls.some((c) => c.method === 'DELETE')).toBe(false);
  await userEvent.click(screen.getByText('Yes, delete'));
  expect((await screen.findByRole('alert')).textContent).toContain('still in use');
  expect(change().headers['If-Match']).toBe('"2"');
});

test('people who may only look are not offered changes', async () => {
  server.permissions = ['assets.read', 'structure.read'];
  history.replaceState(null, '', '/places/locations');
  render(<App />);
  await screen.findByText('Adelaide');
  expect(screen.queryByText('Add location')).toBeNull();
  expect(screen.queryByText('Edit')).toBeNull();
  await userEvent.click(screen.getByText('People'));
  await screen.findByText('Ana Ortiz');
  expect(screen.queryByText('Add person')).toBeNull();
});

test('when a change empties the last page, the one before it is shown', async () => {
  server.permissions = ['assets.read', 'structure.read', 'structure.write'];
  server.replies['GET /api/people'] = (c) => ({ body: { items: c.query.get('page') === '2' ? [] : [{ id: 'p1', version: 1, name: 'Ana Ortiz', isActive: true }], total: 50 } });
  history.replaceState(null, '', '/people?page=2');
  render(<App />);
  await screen.findByText('Ana Ortiz');
  expect(last('/api/people').query.get('page')).toBe('1');
});
