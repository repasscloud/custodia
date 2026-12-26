import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { App } from './App';
import { server } from './test-server';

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
  for (const text of ['Make main photo', 'Change or delete']) expect(screen.queryByText(text)).toBeNull();
  expect(screen.queryByLabelText('Add a photo or PDF')).toBeNull();
});

test('someone who may add photos but not change assets cannot delete one', async () => {
  await open(['assets.read', 'attachments.write']);
  await userEvent.click(screen.getByText('Change or delete'));
  expect(screen.queryByText('Delete')).toBeNull();
});
