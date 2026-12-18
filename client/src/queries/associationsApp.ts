import { fetchJson, HttpError } from '../lib/api.ts';
import type { WorkflowSnapshot } from '@/types.ts';
import { queryOptions } from '@tanstack/react-query';

// One successful write of the cycle's data to the Associations app (AD419
// Next) database on CAES-DONBOT, with the counts verified there.
export interface AssociationsAppWrite {
  associationFteTotal: number;
  associationRows: number;
  associationTotal: number;
  byName: string | null;
  completedAt: string | null;
  expenseFteTotal: number;
  expenseRows: number;
  expenseTotal: number;
  kind: 'Confirm' | 'Reset';
  manualAssociationsDiscarded: number;
  projectRows: number;
  projXOrgRRows: number;
}

export interface AssociationsAppStatus {
  lastWrite: AssociationsAppWrite | null;
  // Manual associations a rewrite would discard.
  manualAssociationCount: number;
}

export const ASSOCIATIONS_APP_STATUS_KEY = ['associations-app', 'status'] as const;

export const associationsAppStatusQueryOptions = () =>
  queryOptions({
    queryFn: ({ signal }) =>
      fetchJson<AssociationsAppStatus>('/api/associationsapp/status', {}, signal),
    queryKey: ASSOCIATIONS_APP_STATUS_KEY,
  });

// The copy pulled from the Associations app when Manual Associations was
// completed, for the final report.
export interface FinalPull {
  associationFteTotal: number;
  associationRows: number;
  associationTotal: number;
  byName: string | null;
  expenseFteTotal: number;
  expenseRows: number;
  expenseTotal: number;
  fiscalYear: number;
  pulledAt: string;
  under100AssociationRows: number;
  under100ProjectCount: number;
  under100Total: number;
  // When the write the expenses were checked against finished.
  writeCompletedAt: string | null;
}

export const FINAL_PULL_KEY = ['associations-app', 'pull'] as const;

// null until the first pull.
export const finalPullQueryOptions = () =>
  queryOptions({
    queryFn: async ({ signal }) =>
      (await fetchJson<FinalPull | undefined>('/api/associationsapp/pull', {}, signal)) ?? null,
    queryKey: FINAL_PULL_KEY,
  });

// Rewrites the Associations app and reopens Auto-Associations. Returns the
// workflow with that stage in progress.
export function resetAssociationsApp(discardManualAssociations: boolean) {
  return fetchJson<WorkflowSnapshot>('/api/associationsapp/reset', {
    body: JSON.stringify({ discardManualAssociations }),
    method: 'POST',
  });
}

// The server refuses a write that would discard manual associations unless
// the request says so. Returns the count it reported, or null for any other
// error.
export function confirmationRequiredCount(error: unknown): number | null {
  if (!(error instanceof HttpError) || error.status !== 409) {
    return null;
  }

  const body = error.body;
  if (typeof body !== 'object' || body === null) {
    return null;
  }

  const { code, manualAssociationCount } = body as {
    code?: unknown;
    manualAssociationCount?: unknown;
  };
  return code === 'ManualAssociationsConfirmationRequired' &&
    typeof manualAssociationCount === 'number'
    ? manualAssociationCount
    : null;
}
