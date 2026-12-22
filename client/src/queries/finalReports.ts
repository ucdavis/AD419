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

// An OrgR whose credits under one SFN are more than its expenses. All its
// projects in that SFN are reported as 0 and net (below 0) is left out.
export interface NetCredit {
  kind: AmountKind;
  label: string;
  net: number;
  orgR: string;
  projects: number;
  sfn: string;
}

// The dean's office amount under one SFN and how much of it was spread.
// basis is the sum of the project amounts under the SFN after credits; 0
// means no project could take the pool.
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

// A final value the NIFA sheets have no column for on the project's sheet.
export interface UnplacedValue {
  accessionNumber: string;
  is204: boolean;
  kind: AmountKind;
  projectNumber: string | null;
  sfn: string;
  value: number;
}

// A Field Station or CE Specialist upload value for an accession that is not
// on the cycle's project list. It is left out of the final report.
export interface OffListUpload {
  accessionNumber: string;
  kind: AmountKind;
  sfn: string;
  upload: string;
  value: number;
}

// One column of a NIFA sheet. isEmpty marks an n/a or blank sub-column,
// which is always empty.
export interface FinalReportSheetColumn {
  code: string;
  header: string;
  isEmpty: boolean;
  isFte: boolean;
}

// One project on a NIFA sheet. values line up with the sheet's columns and
// are null for an empty column.
export interface FinalReportSheetRow {
  accessionNumber: string;
  projectDirector: string | null;
  projectNumber: string | null;
  values: (number | null)[];
}

// NRS_UCD in the FY2025 layout, or REEport with one column per SFN.
export interface FinalReportSheet {
  columns: FinalReportSheetColumn[];
  hasPi: boolean;
  rows: FinalReportSheetRow[];
}

export interface FinalReport {
  clamped: ClampedValue[];
  columns: FinalReportColumn[];
  credits: FinalReportProject[];
  final: FinalReportProject[];
  initial: FinalReportProject[];
  netCredits: NetCredit[];
  notOnProjectList: OffListUpload[];
  nrs: FinalReportSheet;
  pools: DeansOfficePool[];
  proration: FinalReportProject[];
  pulledAt: string;
  reeport: FinalReportSheet;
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
