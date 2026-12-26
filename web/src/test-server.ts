import { cleanup } from '@testing-library/react';
import { afterEach, beforeEach, vi } from 'vitest';
import { setToken } from './api';

export type Reply = { status?: number; body?: unknown };
export type Call = { method: string; path: string; query: URLSearchParams; headers: Record<string, string>; body: any };

/** What the page asked, and what a pretend server answers. Reset before every test. */
export const server = { calls: [] as Call[], replies: {} as Record<string, (call: Call) => Reply>, permissions: [] as string[] };
export const last = (path: string) => server.calls.findLast((c) => c.path === path)!;
export const change = () => server.calls.findLast((c) => c.method !== 'GET' && !c.path.startsWith('/api/session'))!;

export const asset = (version = 1) => ({ id: 'a1', version, tag: 'IT-0001', name: 'Laptop', categoryId: 'c1', category: 'Computers', statusId: 's1', status: 'Available', statusKind: 'Available', condition: 'Good', custodianId: 'p1', isArchived: false });
export const user = () => ({ displayName: 'Sam Lee', role: 'Asset Manager', permissions: server.permissions });

beforeEach(() => {
  server.calls = [];
  server.permissions = ['assets.read', 'assets.write', 'reports.run'];
  server.replies = {
    'POST /api/auth/sign-in': () => ({ body: { token: 'secret', user: user() } }),
    'GET /api/auth/me': () => ({ body: user() }),
    'GET /api/categories': () => ({ body: [{ id: 'c1', name: 'Computers', isActive: true }] }),
    'GET /api/statuses': () => ({ body: [{ id: 's1', name: 'Available', kind: 'Available', isActive: true }] }),
    'GET /api/custom-fields': () => ({ body: [{ id: 'f1', name: 'RAM', type: 'Integer', categoryId: 'c1', options: [], isRequired: false, isActive: true }] }),
    'GET /api/assets': () => ({ body: { items: [asset()], total: 120 } }),
    'GET /api/loans': () => ({ body: { items: [], total: 0 } }),
    'GET /api/maintenance/plans': () => ({ body: { items: [], total: 0 } }),
    'GET /api/maintenance/jobs': () => ({ body: { items: [], total: 0 } }),
    'GET /api/assets/a1': () => ({ body: { summary: asset(), fields: [{ fieldId: 'f1', name: 'RAM', type: 'Integer', value: '16' }] } }),
  };
  vi.stubGlobal('scrollTo', () => {});
  // The pretend browser cannot turn a file into a picture.
  URL.createObjectURL = () => 'blob:pretend';
  URL.revokeObjectURL = () => {};
  vi.stubGlobal('fetch', async (path: string, init: RequestInit) => {
    const url = new URL(path, 'https://example.com');
    const call = { method: init.method!, path: url.pathname, query: url.searchParams, headers: init.headers as Record<string, string>, body: init.body instanceof FormData ? init.body : init.body ? JSON.parse(init.body as string) : undefined };
    server.calls.push(call);
    const { status = 200, body = [] } = server.replies[`${call.method} ${call.path}`]?.(call) ?? {};
    return new Response(JSON.stringify(body), { status });
  });
  history.replaceState(null, '', '/');
  setToken('secret');
});
afterEach(cleanup);
