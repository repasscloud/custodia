import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { App } from './App';
import { change, server, user } from './test-server';

const roles = [
  { id: 'r1', version: 1, name: 'Read-only User', isBuiltIn: true, permissions: ['assets.read'] },
  { id: 'r2', version: 6, name: 'Auditor', isBuiltIn: false, permissions: ['assets.read', 'something.new'] },
  { id: 'r3', version: 1, name: 'System Administrator', isBuiltIn: true, permissions: ['assets.read', 'users.manage', 'system.manage', 'fields.write'] },
];
const ana = { id: 'u1', version: 2, userName: 'ana', displayName: 'Ana Ortiz', roleId: 'r1', roleName: 'Read-only User', isActive: true, isLocked: false, singleSignOn: false };
beforeEach(() => {
  server.permissions = ['assets.read', 'users.manage', 'system.manage', 'something.new'];
  Object.assign(server.replies, {
    'GET /api/users': () => ({ body: [ana, { ...ana, id: 'u2', displayName: 'Boss', roleId: 'r3', roleName: 'System Administrator' }, { ...ana, id: 'u3', displayName: 'Cy', singleSignOn: true, departmentScopeId: 'd1' }] }),
    'GET /api/roles': () => ({ body: roles }),
    'GET /api/licence': () => ({ body: { isValid: true, organisation: 'Example', maxConcurrentUsers: 5, isDemoBuild: false } }),
    'GET /api/seats': () => ({ body: [{ userId: 'u1', displayName: 'Ana Ortiz', lastActivityAt: '2026-12-25T00:00:00Z' }] }),
  });
  history.replaceState(null, '', '/users');
});

test('a user is added with only the roles you could give, and the password exactly as typed', async () => {
  render(<App />);
  await userEvent.click(await screen.findByText('Add user'));
  const role = screen.getByLabelText<HTMLSelectElement>('Role');
  expect([...role.options].map((o) => o.text)).toEqual(['Choose', 'Read-only User', 'Auditor']);
  await userEvent.type(screen.getByLabelText('User name'), 'sam');
  await userEvent.type(screen.getByLabelText('Display name'), 'Sam');
  await userEvent.type(screen.getByLabelText(/First password/), ' test phrase 1 ');
  await userEvent.selectOptions(role, 'Auditor');
  await userEvent.click(screen.getByRole('button', { name: 'Add user' }));
  await screen.findByText('Users and seats');
  expect(change()).toMatchObject({ path: '/api/users', body: { userName: 'sam', displayName: 'Sam', password: ' test phrase 1 ', roleId: 'r2', departmentScopeId: null } });
});

test('users who can do more than you are shown but not changed', async () => {
  render(<App />);
  await screen.findByText('Boss');
  expect(screen.queryByLabelText('Edit Boss')).toBeNull();
  expect(screen.queryByLabelText('Reset password for Cy')).toBeNull();
});

test('a single sign-on user keeps the role and department that came from the provider', async () => {
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Edit Cy'));
  expect(screen.queryByLabelText('Role')).toBeNull();
  await userEvent.click(screen.getByLabelText('Can sign in'));
  await userEvent.click(screen.getByText('Save changes'));
  await screen.findByText('Users and seats');
  expect(change().body).toEqual({ displayName: 'Cy', roleId: 'r1', departmentScopeId: 'd1', isActive: false });
  expect(change().headers['If-Match']).toBe('"2"');
});

test('editing a role keeps rights this page does not know, and offers only your own', async () => {
  render(<App />);
  await userEvent.click(await screen.findByLabelText('Edit Auditor'));
  expect(screen.queryByLabelText('Change custom fields')).toBeNull();
  await userEvent.click(screen.getByLabelText('Manage users and roles'));
  await userEvent.click(screen.getByText('Save changes'));
  await screen.findByText('Users and seats');
  expect(change()).toMatchObject({ method: 'PUT', path: '/api/roles/r2', body: { name: 'Auditor', permissions: ['assets.read', 'users.manage', 'something.new'] } });
});

test('someone limited to one department cannot change roles', async () => {
  server.replies['GET /api/auth/me'] = () => ({ body: { ...user(), departmentScopeId: 'd1' } });
  render(<App />);
  await screen.findByText('Auditor');
  expect(screen.queryByText('Add role')).toBeNull();
  expect(screen.queryByLabelText('Edit Auditor')).toBeNull();
});

test('a seat is released only after a second press', async () => {
  render(<App />);
  await screen.findByText('Seats in use: 1 of 5');
  await userEvent.click(screen.getByLabelText("Release Ana Ortiz's seat"));
  expect(server.calls.some((c) => c.method === 'DELETE')).toBe(false);
  await userEvent.click(screen.getByText('Yes, release'));
  await waitFor(() => expect(change()).toMatchObject({ method: 'DELETE', path: '/api/seats/u1' }));
});

test('your own password needs the current one, and the new one twice', async () => {
  history.replaceState(null, '', '/account');
  render(<App />);
  await userEvent.click(await screen.findByText('Change password'));
  await userEvent.type(screen.getByLabelText('Current password'), 'old test phrase');
  await userEvent.type(screen.getByLabelText(/New password \(/), 'new test phrase');
  await userEvent.type(screen.getByLabelText('New password again'), 'different phrase');
  await userEvent.click(screen.getByRole('button', { name: 'Change password' }));
  expect((await screen.findByRole('alert')).textContent).toContain('are different');
  await userEvent.clear(screen.getByLabelText('New password again'));
  await userEvent.type(screen.getByLabelText('New password again'), 'new test phrase');
  await userEvent.click(screen.getByRole('button', { name: 'Change password' }));
  await screen.findByText(/Password changed/);
  expect(change()).toMatchObject({ path: '/api/auth/change-password', body: { currentPassword: 'old test phrase', newPassword: 'new test phrase' } });
});

test('people who manage neither users nor the server see no Users page link', async () => {
  server.permissions = ['assets.read'];
  history.replaceState(null, '', '/');
  render(<App />);
  await screen.findByText('Sam Lee');
  expect(screen.queryByRole('link', { name: 'Users' })).toBeNull();
});

test('signing out goes back to the start, so the next person does not land on this page', async () => {
  render(<App />);
  await screen.findByText('Boss');
  await userEvent.click(screen.getByText('Sign out'));
  await screen.findByText('Sign in', { selector: 'h1' });
  expect(location.pathname).toBe('/');
});

test('opening the page without the permission says so', async () => {
  server.permissions = ['assets.read'];
  render(<App />);
  await screen.findByText('Your role does not include managing users.');
});
