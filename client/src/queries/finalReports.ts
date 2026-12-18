import { fetchJson } from '../lib/api.ts';
import { queryOptions } from '@tanstack/react-query';

export type AmountKind = 'Expenses' | 'Fte';

// One SFN column of the project tables. key is the property in each row's
// values, such as "Expenses:201" or "Fte:241".
export interface FinalReportColumn {
  key: string;
  kind: AmountKind;
  label: string;
  sfn: string;
}

export interface FinalReportProject {
  accessionNumber: string;
  is204: boolean;
  projectDirector: string | null;
  projectNumber: string | null;
  totalExpenses: number;
  totalFte: number;
  values: Record<string, number>;
}

// The dean's office amount under one SFN and how much of it was spread.
// basis is the sum of the absolute project amounts under the SFN; 0 means no
// project could take the pool.
export interface DeansOfficePool {
  allocated: number;
  basis: number;
  kind: AmountKind;
  label: string;
  pool: number;
  sfn: string;
}

// A final value below 0 after rounding, reported as 0.
export interface ClampedValue {
  accessionNumber: string;
  kind: AmountKind;
  projectNumber: string | null;
  sfn: string;
  value: number;
}

// A final value the workbook has no column for on the project's sheet.
export interface UnplacedValue {
  accessionNumber: string;
  is204: boolean;
  kind: AmountKind;
  projectNumber: string | null;
  sfn: string;
  value: number;
}

export interface FinalReport {
  clamped: ClampedValue[];
  columns: FinalReportColumn[];
  final: FinalReportProject[];
  initial: FinalReportProject[];
  pools: DeansOfficePool[];
  proration: FinalReportProject[];
  pulledAt: string;
  unplaced: UnplacedValue[];
}

export const FINAL_REPORT_KEY = ['final-reports'] as const;

// null until this cycle's pull from the Associations app.
export const finalReportQueryOptions = () =>
  queryOptions({
    queryFn: async ({ signal }) =>
      (await fetchJson<FinalReport | undefined>(
        '/api/finalreports',
        {},
        signal
      )) ?? null,
    queryKey: FINAL_REPORT_KEY,
  });

export type FinalReportAudience = 'Internal' | 'Anr';

export const finalReportWorkbookUrl = (audience: FinalReportAudience) =>
  `/api/finalreports/workbook?audience=${audience}`;
