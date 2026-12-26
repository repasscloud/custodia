import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { App } from './App';
import { asset, change, server } from './test-server';

const photo = { id: 'p1', version: 3, kind: 'Photo', fileName: 'front.jpg', hasThumbnail: true, addedBy: 'Sam Lee', createdAt: '2026-12-01T00:00:00Z' };
const second = { ...photo, id: 'p2', version: 5, fileName: 'back.jpg', caption: 'The back' };
const input = () => screen.findByLabelText<HTMLInputElement>('Add a photo or PDF');
const jpeg = (name = 'new.jpg') => new File(['x'], name, { type: 'image/jpeg' });

beforeEach(() => {
  server.permissions = ['assets.read', 'assets.write', 'attachments.write'];
  server.replies['GET /api/assets/a1'] = () => ({ body: { summary: { ...asset(), photoId: 'p1' }, fields: [] } });
  server.replies['GET /api/assets/a1/attachments'] = () => ({ body: [photo, second] });
  history.replaceState(null, '', '/a/a1');
  render(<App />);
});

test('a photo is uploaded with its type and caption', async () => {
  await userEvent.upload(await input(), jpeg());
  await userEvent.selectOptions(screen.getByLabelText('Type'), 'Damage');
  await userEvent.type(screen.getByLabelText('Caption'), 'Cracked corner');
  await userEvent.click(screen.getByText('Upload'));
  await input();
  const { path, body } = change();
  expect(path).toBe('/api/assets/a1/attachments');
  expect([body.get('file').name, body.get('kind'), body.get('caption')]).toEqual(['new.jpg', 'Damage', 'Cracked corner']);
  expect(body.get('uploadId')).toMatch(/^[0-9a-f]{32}$/);
});

test('after a failure the same upload is sent again, so it is never kept twice', async () => {
  let tries = 0;
  server.replies['POST /api/assets/a1/attachments'] = () => (++tries === 1 ? { status: 503, body: { title: 'The file storage did not answer.' } } : {});
  await userEvent.upload(await input(), jpeg());
  await userEvent.type(screen.getByLabelText('Caption'), 'Front');
  await userEvent.click(screen.getByText('Upload'));
  expect((await screen.findByRole('alert')).textContent).toContain('The file storage did not answer.');
  expect(screen.getByLabelText<HTMLInputElement>('Caption').value).toBe('Front');
  await userEvent.click(screen.getByText('Upload'));
  await input();
  const sent = server.calls.filter((c) => c.method === 'POST' && c.path.endsWith('/attachments')).map((c) => c.body.get('uploadId'));
  expect(sent).toHaveLength(2);
  expect(sent[0]).toBe(sent[1]);
});

test('a PDF is sent as a document, without asking what it shows', async () => {
  await userEvent.upload(await input(), new File(['x'], 'invoice.pdf', { type: 'application/pdf' }));
  expect(screen.queryByLabelText('Type')).toBeNull();
  await userEvent.click(screen.getByText('Upload'));
  await input();
  expect(change().body.get('kind')).toBe('Document');
});

test('a file over 20 MB is refused before it is sent', async () => {
  const big = jpeg('huge.jpg');
  Object.defineProperty(big, 'size', { value: 20 * 1024 * 1024 + 1 });
  await userEvent.upload(await input(), big);
  expect((await screen.findByRole('alert')).textContent).toContain('huge.jpg is larger than 20 MB.');
  expect(screen.queryByText('Upload')).toBeNull();
});

test('another photo is made the main one', async () => {
  expect(within(await screen.findByRole('button', { name: /front\.jpg/ })).getByText('Main')).toBeTruthy();
  await userEvent.click(screen.getByRole('button', { name: /front\.jpg/ }));
  expect(screen.queryByText('Make main photo')).toBeNull();
  await userEvent.click(screen.getByRole('button', { name: 'The back' }));
  const before = server.calls.length;
  await userEvent.click(screen.getByText('Make main photo'));
  await waitFor(() => expect(server.calls.slice(before).map((c) => `${c.method} ${c.path}`)).toEqual(expect.arrayContaining(['POST /api/attachments/p2/main', 'GET /api/assets/a1', 'GET /api/assets/a1/attachments'])));
  expect(change().headers['If-Match']).toBe('"5"');
});

test('a caption is changed, and a change by someone else is not overwritten', async () => {
  server.replies['PUT /api/attachments/p2'] = () => ({ status: 409, body: { code: 'conflict', title: 'Changed' } });
  await userEvent.click(await screen.findByRole('button', { name: 'The back' }));
  await userEvent.click(screen.getByText('Change'));
  await userEvent.clear(screen.getByLabelText('Caption'));
  await userEvent.click(screen.getByText('Save'));
  expect((await screen.findByRole('alert')).textContent).toContain('Someone else changed this');
  expect(change()).toMatchObject({ path: '/api/attachments/p2', headers: { 'If-Match': '"5"' }, body: { kind: 'Photo', caption: null } });
  // Cancelling reads it again, so the next try is made from what is there now.
  server.replies['GET /api/assets/a1/attachments'] = () => ({ body: [photo, { ...second, version: 6, caption: 'Their caption' }] });
  await userEvent.click(screen.getByText('Cancel'));
  await screen.findByRole('button', { name: 'Their caption' });
  await userEvent.click(screen.getByText('Change'));
  expect(screen.getByLabelText<HTMLInputElement>('Caption').value).toBe('Their caption');
  await userEvent.click(screen.getByText('Save'));
  await waitFor(() => expect(change().headers['If-Match']).toBe('"6"'));
});

test('deleting asks first', async () => {
  await userEvent.click(await screen.findByRole('button', { name: 'The back' }));
  await userEvent.click(screen.getByText('Delete'));
  expect(server.calls.some((c) => c.method === 'DELETE')).toBe(false);
  await userEvent.click(screen.getByText('Yes, delete'));
  await input();
  expect(change()).toMatchObject({ method: 'DELETE', path: '/api/attachments/p2', headers: { 'If-Match': '"5"' } });
});
