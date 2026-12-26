import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { App } from './App';
import { change, server } from './test-server';

const field = { id: 'f1', version: 4, name: 'Grade', type: 'Select', categoryId: 'c1', options: ['A', 'B'], isRequired: true, isUnique: false, isSearchable: false, isFilterable: true, isActive: true, sortOrder: 7 };
const open = () => { history.replaceState(null, '', '/places/fields'); render(<App />); };

beforeEach(() => {
  server.permissions = ['assets.read', 'structure.read', 'structure.write', 'fields.write'];
  server.replies['GET /api/custom-fields'] = () => ({ body: [field] });
  server.replies['GET /api/categories'] = () => ({ body: [{ id: 'c1', version: 1, name: 'Laptop', isActive: true }] });
});

test('a list field is added with its choices and category', async () => {
  open();
  await userEvent.click(await screen.findByText('Add field'));
  expect(screen.queryByLabelText('Choices, one on each line')).toBeNull();
  await userEvent.type(screen.getByLabelText('Name'), 'Size');
  await userEvent.selectOptions(screen.getByLabelText('Type'), 'One choice from a list');
  await userEvent.selectOptions(screen.getByLabelText('Only for'), 'Laptop');
  await userEvent.type(screen.getByLabelText('Choices, one on each line'), 'Small{Enter}{Enter} Large ');
  await userEvent.click(screen.getByRole('button', { name: 'Add field' }));
  await screen.findByText('Must be filled in');
  expect(change()).toMatchObject({ method: 'POST', path: '/api/custom-fields', body: { name: 'Size', type: 'Select', categoryId: 'c1', options: ['Small', 'Large'], isRequired: false, isUnique: false, isActive: true } });
});

test('editing keeps the type, category and the settings that are not shown', async () => {
  open();
  await userEvent.click(await screen.findByLabelText('Edit Grade'));
  expect(screen.queryByLabelText('Type')).toBeNull();
  await userEvent.click(screen.getByLabelText('In use'));
  await userEvent.click(screen.getByText('Save changes'));
  await screen.findByText('Must be filled in');
  expect(change()).toMatchObject({ method: 'PUT', path: '/api/custom-fields/f1', headers: { 'If-Match': '"4"' }, body: { name: 'Grade', type: 'Select', categoryId: 'c1', options: ['A', 'B'], isRequired: true, isActive: false, isSearchable: false, isFilterable: true, sortOrder: 7 } });
});

test('a refusal keeps the form, and after a conflict the field is read again', async () => {
  server.replies['PUT /api/custom-fields/f1'] = () => ({ status: 422, body: { code: 'invalid', title: 'A field that already has values cannot be made unique.' } });
  open();
  await userEvent.click(await screen.findByLabelText('Edit Grade'));
  await userEvent.click(screen.getByLabelText('No two assets may have the same value'));
  await userEvent.click(screen.getByText('Save changes'));
  expect((await screen.findByRole('alert')).textContent).toContain('cannot be made unique');
  server.replies['PUT /api/custom-fields/f1'] = () => ({ status: 409, body: { code: 'conflict', title: 'Changed.' } });
  await userEvent.click(screen.getByText('Save changes'));
  await waitFor(() => expect(screen.getByRole('alert').textContent).toContain('Someone else changed this'));
  server.replies['GET /api/custom-fields'] = () => ({ body: [{ ...field, version: 5, name: 'Quality' }] });
  await userEvent.click(screen.getByText('Cancel'));
  await screen.findByLabelText('Edit Quality');
});

test('a ready-made set lists what it adds before adding it', async () => {
  server.replies['GET /api/field-sets'] = () => ({ body: [{ id: 'office', name: 'Office', description: 'Computers', categories: [{ name: 'Laptop', isNew: false, fields: [{ name: 'RAM', isNew: true }, { name: 'Grade', isNew: false }] }, { name: 'Phone', isNew: true, fields: [] }] }] });
  server.replies['POST /api/field-sets/office'] = () => ({ body: { categories: 1, fields: 1 } });
  open();
  await userEvent.click(await screen.findByText('Add ready-made fields'));
  await userEvent.selectOptions(await screen.findByLabelText('Kind of organisation'), 'Office: Computers');
  expect(screen.getByText('Laptop: RAM')).toBeTruthy();
  expect(screen.getByText('Phone (new category)')).toBeTruthy();
  await userEvent.click(screen.getByText('Add these'));
  await screen.findByText('Added. Categories: 1. Fields: 1.');
});

test('someone who may not change fields can only look', async () => {
  server.permissions = ['assets.read', 'structure.read', 'structure.write'];
  open();
  await screen.findByText('Grade');
  for (const text of ['Add field', 'Add ready-made fields', 'Edit']) expect(screen.queryByText(text)).toBeNull();
});
