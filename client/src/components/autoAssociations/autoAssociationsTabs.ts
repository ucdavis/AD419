import type { AutoAssociationBuild } from '@/queries/autoAssociations.ts';

export type AutoAssociationsTabId =
  | 'rule-201'
  | 'rule-202'
  | 'rule-204'
  | 'rule-205'
  | 'rule-220'
  | 'w106'
  | 'excluded'
  | 'fte'
  | 'pi-fte'
  | 'totals';

export interface AutoAssociationsTab {
  id: AutoAssociationsTabId;
  label: string;
  note: string;
}

// The SFNs that share the follow-the-PI rule and one report endpoint.
export type PiRuleSfn = '201' | '202' | '205';

// SFN tabs come first, in numeric order.
export const AUTO_ASSOCIATIONS_TABS: AutoAssociationsTab[] = [
  {
    id: 'rule-201',
    label: '201',
    note: 'Expenses on Hatch funds follow the PI and are prorated equally across the PI’s 201 projects. What is left is pro-rated by dollars across the 201 projects with PI expenses on the same fund and financial department, or on the same fund when the department has none; rows with no match are highlighted.',
  },
  {
    id: 'rule-202',
    label: '202',
    note: 'Expenses on Multi-State funds follow the PI and are prorated equally across the PI’s 202 projects. What is left is pro-rated by dollars across the 202 projects with PI expenses on the same fund and financial department, or on the same fund when the department has none. GLABAE0726 expenses in 9ABAE02 on funds 21015 and 21016 go to CA-D-BAE-2958-RR. W106 travel is set aside on its own tab. Rows with no match are highlighted.',
  },
  {
    id: 'rule-204',
    label: '204',
    note: 'Expenses on a 204 AE project go to that project, whatever financial department they sit in (except departments starting with 100). The remainder shows 204 expenses no rule could place, including misclassified rows.',
  },
  {
    id: 'rule-205',
    label: '205',
    note: 'Expenses on Animal Health funds follow the PI and are prorated equally across the PI’s 205 projects.',
  },
  {
    id: 'rule-220',
    label: '220',
    note: 'State Appropriations (13U02) payroll with FTE line 241 is prorated across all of the PI’s projects. Other 13U02 spending is listed below for manual association.',
  },
  {
    id: 'w106',
    label: 'W106 Travel',
    note: 'Multi-State travel on funds 21013 to 21016 with no AE project (0000000000), from AE only. Payroll on those funds stays in the report. The travel is reported to NIFA by email, outside the report: no rule associates it, the final report leaves it out, and Pre-association totals do not count it.',
  },
  {
    id: 'excluded',
    label: 'Under $100',
    note: '204 projects whose direct expenses total under $100 get no auto-associations this cycle. Final reports add them back.',
  },
  {
    id: 'fte',
    label: 'FTE over 1.1',
    note: 'Employees whose included payroll FTE adds up to more than 1.1. Open an employee’s transactions to review the payroll behind their FTE.',
  },
  {
    id: 'pi-fte',
    label: 'PI FTE to 241',
    note: "PIs whose title puts their payroll on FTE line 242 (Professional Support). It is reported on 241 (Scientist) instead. Rule 220 prorates the adjusted State Appropriations (13U02) payroll across the PI's eligible projects. Review only.",
  },
  {
    id: 'totals',
    label: 'Pre-association totals',
    note: 'Included expenses and FTE by OrgR, financial department, fund SFN and job SFN before any association, leaving out W106 travel. Use it to spot anything far off.',
  },
];

export function buildExists(build: AutoAssociationBuild | null | undefined): boolean {
  return build !== null && build !== undefined;
}

const currency = new Intl.NumberFormat('en-US', { currency: 'USD', style: 'currency' });

export function formatCurrency(value: number): string {
  return currency.format(value);
}

export function formatFte(value: number): string {
  return value.toFixed(3);
}
