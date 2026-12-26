import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { App } from './App';
import { change, server } from './test-server';

const open = async (permissions: string[]) => {
  server.permissions = permissions;
  server.replies['GET /api/assets/a1/attachments'] = () => ({ body: [{ id: 'p1', version: 1, kind: 'Photo', fileName: 'front.jpg', hasThumbnail: true, createdAt: '2026-12-01T00:00:00Z' }] });
  history.replaceState(null, '', '/a/a1');
  render(<App />);
  await userEvent.click(await screen.findByRole('button', { name: 'front.jpg' }));
};

test('someone who may only read can look and save a copy', async () => {
  await open(['assets.read']);
  expect(screen.getByText('Save a copy')).toBeTruthy();
  for (const text of ['Make main photo', 'Change', 'Delete']) expect(screen.queryByText(text)).toBeNull();
  expect(screen.queryByLabelText('Add a photo or PDF')).toBeNull();
});

test('someone who may add photos but not change assets cannot delete one', async () => {
  await open(['assets.read', 'attachments.write']);
  expect(screen.getByText('Change')).toBeTruthy();
  expect(screen.queryByText('Delete')).toBeNull();
});

test('someone who may change assets but not add photos can still delete one', async () => {
  await open(['assets.read', 'assets.write']);
  expect(screen.queryByText('Change')).toBeNull();
  await userEvent.click(screen.getByText('Delete'));
  await userEvent.click(screen.getByText('Yes, delete'));
  await screen.findByRole('button', { name: 'front.jpg' });
  expect(change()).toMatchObject({ method: 'DELETE', path: '/api/attachments/p1' });
});
