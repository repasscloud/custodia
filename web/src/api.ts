export const apiVersion = '2026-12';
const tokenKey = 'custodia-token';

export class ApiError extends Error {
  constructor(readonly status: number, readonly code: string, message: string, readonly field?: string) {
    super(message);
  }
}

// Kept for this browser tab only: closing the tab signs out, and other tabs and later visitors cannot use it.
let token = sessionStorage.getItem(tokenKey);
let active = false;
export const seat: { problem: string | null; onChange: () => void } = { problem: null, onChange: () => {} };
export let onSignedOut = () => {};
export const setOnSignedOut = (f: () => void) => { onSignedOut = f; };
export const isSignedIn = () => token !== null;
export const touched = () => { active = true; };

export function setToken(value: string | null) {
  token = value;
  if (value) sessionStorage.setItem(tokenKey, value); else sessionStorage.removeItem(tokenKey);
}

const attemptKey = 'custodia-sign-in';
export const hex = (bytes: Uint8Array) => Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');

/** Leaves for the sign-in provider. The secret stays in this tab, so a copied link is no use to anyone else. */
export async function startSingleSignOn(leave = (to: string) => location.assign(to)) {
  if (!crypto.subtle) throw new ApiError(0, 'insecure', 'Single sign-on needs a secure (https) address.');
  const verifier = hex(crypto.getRandomValues(new Uint8Array(32)));
  const challenge = hex(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))));
  sessionStorage.setItem(attemptKey, JSON.stringify({ verifier, path: location.pathname }));
  leave(`/sign-in/start?return=web&challenge=${challenge}`);
}

/** The code the provider's visit came back with, taken out of the address so it is not kept in history. */
export function takeSignInCode(): string | null {
  const code = /^#sign-in=([0-9A-F]{64})$/.exec(location.hash)?.[1] ?? null;
  if (code) {
    const { path } = JSON.parse(sessionStorage.getItem(attemptKey) ?? '{}') as { path?: string };
    history.replaceState(null, '', path?.startsWith('/') && !path.startsWith('//') ? path : '/');
  }
  return code;
}

export async function finishSingleSignOn(code: string) {
  const { verifier } = JSON.parse(sessionStorage.getItem(attemptKey) ?? '{}') as { verifier?: string };
  sessionStorage.removeItem(attemptKey);
  if (!verifier) throw new ApiError(0, 'sign_in_failed', 'This sign-in was started somewhere else. Start again.');
  setToken((await api<{ token: string }>('/api/auth/sso/finish', { method: 'POST', body: { code, verifier, deviceName: 'Web browser' } })).token);
}

function setSeat(problem: string | null) {
  if (seat.problem === problem) return;
  seat.problem = problem;
  seat.onChange();
}

type Options = { method?: string; body?: unknown; version?: number };

async function send(path: string, { method = 'GET', body, version }: Options = {}): Promise<Response> {
  const headers: Record<string, string> = { 'X-API-Version': apiVersion };
  if (token) headers.Authorization = `Bearer ${token}`;
  if (version !== undefined) headers['If-Match'] = `"${version}"`;
  const upload = body instanceof FormData; // the browser labels these itself
  if (body !== undefined && !upload) headers['Content-Type'] = 'application/json';
  let reply: Response;
  try {
    reply = await fetch(path, { method, headers, body: body === undefined ? undefined : upload ? body : JSON.stringify(body) });
  } catch {
    throw new ApiError(0, 'offline', 'Cannot reach the server. Check your connection and try again.');
  }
  if (reply.ok) {
    // The heartbeat succeeds without a seat, so it says nothing about having one.
    if (token && !path.endsWith('/heartbeat')) setSeat(null);
    return reply;
  }
  const problem = (await reply.json().catch(() => ({}))) as { title?: string; code?: string; field?: string };
  const error = new ApiError(reply.status, problem.code ?? 'error', problem.title ?? `The server answered with an error (${reply.status}).`, problem.field);
  if (error.code === 'seats_full' || error.code === 'licence_required') setSeat(error.message);
  if (error.status === 401 && token) { setToken(null); onSignedOut(); }
  throw error;
}

export async function api<T>(path: string, options?: Options): Promise<T> {
  const text = await (await send(path, options)).text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const file = async (path: string, options?: Options): Promise<Blob> => (await send(path, options)).blob();

export function query(path: string, values: Record<string, string | number | boolean | null | undefined>) {
  const used = Object.entries(values).filter(([, v]) => v !== '' && v !== null && v !== undefined);
  return used.length ? `${path}?${new URLSearchParams(used.map(([k, v]) => [k, String(v)]))}` : path;
}

export async function heartbeat() {
  const was = active;
  active = false;
  try {
    const reply = await api<{ hasSeat: boolean }>('/api/session/heartbeat', { method: 'POST', body: { active: was } });
    if (was && !reply.hasSeat) setSeat('All seats are in use. Your work is still here; try again shortly.');
  } catch {
    active ||= was; // counted again at the next beat
  }
}

export type Asset = {
  id: string; version: number; tag: string; name: string; categoryId: string; category: string; statusId: string; status: string; statusKind: string; condition: string;
  manufacturer?: string; model?: string; serialNumber?: string; locationId?: string; location?: string; departmentId?: string; department?: string;
  custodianId?: string; custodian?: string; warrantyExpiry?: string; isArchived: boolean; photoId?: string;
};
export type AssetDetail = {
  summary: Asset; description?: string; notes?: string; parentId?: string; purchaseDate?: string; purchasePrice?: number; currency?: string; supplierId?: string; supplier?: string;
  fields: { fieldId: string; name: string; type: string; value: string }[];
};
export type History = { at: string; actor: string; action: string };
export type Attachment = { id: string; version: number; kind: string; caption?: string; fileName: string; hasThumbnail: boolean; addedBy?: string; createdAt: string };
export type Plan = {
  id: string; version: number; assetId: string; assetTag: string; assetName: string; kind: string; name: string; nextDue: string; isOverdue: boolean; intervalMonths?: number;
  supplierId?: string; supplier?: string; isActive: boolean;
};
export type Job = {
  id: string; version: number; assetId: string; assetTag: string; assetName: string; planId?: string; kind: string; status: string; title: string; supplier?: string; notes?: string; openedAt: string;
  completedOn?: string; outcome?: string; cost?: number; currency?: string; reference?: string; validUntil?: string;
};
export type Loan = {
  id: string; version: number; status: string; isOverdue: boolean; assetId: string; assetTag: string; assetName: string; personId: string; person: string; from: string; due: string;
  note?: string; lentAt?: string; confirmedAt?: string; returnedAt?: string;
};
export type Kit = { id: string; version: number; name: string; items: { description: string; categoryId?: string }[] };
export type ChecklistSummary = {
  id: string; kind: string; status: string; personId: string; person: string; title: string; due?: string; isOverdue: boolean; done: number; total: number; createdAt: string;
};
export type ChecklistItem = { id: string; description: string; categoryId?: string; assetId?: string; assetTag?: string; isDone: boolean; skipReason?: string; doneBy?: string };
export type Checklist = { id: string; kind: string; status: string; person: string; title: string; due?: string; done: number; total: number; items: ChecklistItem[] };
export type Stocktake = {
  id: string; version: number; name: string; status: string; location?: string; department?: string; category?: string; createdBy?: string; createdAt: string;
  progress: { expected: number; verified: number; remaining: number; locationDiscrepancies: number; conditionChanges: number; unexpected: number; unknown: number; percentComplete: number };
};
export type StocktakeItem = {
  id: string; assetId?: string; tag?: string; name?: string; code?: string; isExpected: boolean; outcome: string; expectedLocation?: string; foundLocation?: string;
  expectedCondition?: string; foundCondition?: string; countedBy?: string; countedAt?: string; resolution: string;
};
export type CountResult = { item?: StocktakeItem; countedBefore: boolean; choices: Asset[] };
export type ImportOptions = {
  mapping: Record<string, string>; mode: string; createMissing: boolean; dateFormat: string; defaultCategoryId?: string | null; defaultStatusId?: string | null; skipInvalidRows: boolean;
};
export type ImportUpload = { id: string; fileName: string; rows: number; columns: string[]; sample: string[][]; suggestedMapping: Record<string, string>; targets: { target: string; label: string; required: boolean }[] };
export type ImportResult = {
  created: number; updated: number; unchanged: number; invalid: number; willCreate: string[];
  errors: { row: number; tag?: string; column?: string; message: string }[]; sample: { row: number; tag: string; name: string; action: string }[];
};
export type ImportJob = { id: string; fileName: string; createdBy: string; createdAt: string; committedAt?: string; status: string; created: number; updated: number; skipped: number };
export type ImportUndo = { restored: number; archived: number; skipped: number; problems: { tag?: string; message: string }[] };
export type Layout = { id: string; version: number; name: string; options: ImportOptions };
export type Page<T> = { items: T[]; total: number };
export type Node = { id: string; version: number; name: string; parentId?: string; isActive: boolean; kind?: string };
export type Person = { id: string; version: number; name: string; email?: string; externalId?: string; departmentId?: string; isActive: boolean; fromDirectory: boolean };
export type Status = { id: string; name: string; isActive: boolean; kind: string };
export type Field = {
  id: string; version: number; name: string; type: string; categoryId?: string; options: string[]; isRequired: boolean; isUnique: boolean; isSearchable: boolean; isFilterable: boolean; isActive: boolean; sortOrder: number;
};
export type FieldSet = { id: string; name: string; description: string; categories: { name: string; isNew: boolean; fields: { name: string; isNew: boolean }[] }[] };
export type Report = { slug: string; name: string; description?: string; parameters: { name: string; label: string; type: string; default?: string; required: boolean }[] };
export type ReportData = { columns: { label: string; type: string }[]; rows: (string | null)[][]; truncated: boolean };
export type User = { id: string; displayName: string; role: string; permissions: string[]; departmentScopeId?: string; singleSignOn?: boolean };
export type Account = { id: string; version: number; userName: string; displayName: string; roleId: string; roleName: string; departmentScopeId?: string; isActive: boolean; isLocked: boolean; singleSignOn: boolean };
export type Role = { id: string; version: number; name: string; isBuiltIn: boolean; permissions: string[] };
export type Licence = { isValid: boolean; problem?: string; organisation?: string; maxConcurrentUsers?: number; expiresAt?: string; isDemoBuild: boolean };
export type Seat = { userId: string; displayName: string; lastActivityAt: string };
export type Lookups = { locations: Node[]; departments: Node[]; categories: Node[]; suppliers: Node[]; statuses: Status[]; fields: Field[] };

export async function loadLookups(): Promise<Lookups> {
  const [locations, departments, categories, suppliers, statuses, fields] = await Promise.all([
    api<Node[]>('/api/locations'), api<Node[]>('/api/departments'), api<Node[]>('/api/categories'), api<Node[]>('/api/suppliers'), api<Status[]>('/api/statuses'), api<Field[]>('/api/custom-fields'),
  ]);
  return { locations, departments, categories, suppliers, statuses, fields };
}

/** "Adelaide > Head Office > Level 1", because many buildings have a "Level 1". */
export function pathOf(nodes: Node[], id?: string): string {
  const names: string[] = [];
  for (let node = nodes.find((n) => n.id === id); node && names.length < 20; node = nodes.find((n) => n.id === node!.parentId)) names.unshift(node.name);
  return names.join(' > ');
}

/** Fields for a category, including those set on the categories above it. */
export function fieldsFor({ categories, fields }: Lookups, categoryId?: string): Field[] {
  const chain = new Set<string>();
  for (let node = categories.find((n) => n.id === categoryId); node && !chain.has(node.id); node = categories.find((n) => n.id === node!.parentId)) chain.add(node.id);
  return fields.filter((f) => f.isActive && (!f.categoryId || chain.has(f.categoryId)));
}
