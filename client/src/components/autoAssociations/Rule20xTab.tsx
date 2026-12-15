import { amountColumn, fteColumn, LoadState, ReportSection, unassociatedColumns, unassociatedCsv } from './reportTables.tsx';
import { formatCurrency, formatFte, type PiRuleSfn } from './autoAssociationsTabs.ts';
import type { CsvColumn } from '@/lib/csv.ts';
import {
  type Rule20xPi,
  rule20xReportQueryOptions,
  type Rule20xSfn,
  type UnassociatedExpense,
} from '@/queries/autoAssociations.ts';
import { useQuery } from '@tanstack/react-query';
import type { ColumnDef } from '@tanstack/react-table';

// Only 201 and 202 leftovers are pro-rated; 205 keeps the plain layout.
const PRORATED_SFNS: ReadonlySet<PiRuleSfn> = new Set(['201', '202']);

const projectCountColumn: ColumnDef<Rule20xPi> = {
  accessorKey: 'projectCount',
  header: 'Projects',
  meta: { cellClassName: 'text-right', headerClassName: 'text-right' },
};

const piColumns: ColumnDef<Rule20xPi>[] = [
  { accessorKey: 'employeeId', header: 'Employee ID' },
  { accessorKey: 'employeeName', header: 'PI' },
  projectCountColumn,
  amountColumn<Rule20xPi>('Expenses', 'expenses'),
  fteColumn<Rule20xPi>('FTE', 'fte'),
];

const piCsv: CsvColumn<Rule20xPi>[] = [
  { header: 'Employee ID', key: 'employeeId' },
  { header: 'PI', key: 'employeeName' },
  { header: 'Projects', key: 'projectCount' },
  { format: 'currency', header: 'Expenses', key: 'expenses' },
  { header: 'FTE', key: 'fte' },
];

const proratedPiColumns: ColumnDef<Rule20xPi>[] = [
  { accessorKey: 'employeeId', header: 'Employee ID' },
  { accessorKey: 'employeeName', header: 'PI' },
  projectCountColumn,
  amountColumn<Rule20xPi>('By PI', 'expenses'),
  amountColumn<Rule20xPi>('Pro-rated', 'proratedExpenses'),
  amountColumn<Rule20xPi>('Total', 'totalExpenses'),
  fteColumn<Rule20xPi>('FTE', 'fte'),
  fteColumn<Rule20xPi>('Pro-rated FTE', 'proratedFte'),
  fteColumn<Rule20xPi>('Total FTE', 'totalFte'),
];

const proratedPiCsv: CsvColumn<Rule20xPi>[] = [
  { header: 'Employee ID', key: 'employeeId' },
  { header: 'PI', key: 'employeeName' },
  { header: 'Projects', key: 'projectCount' },
  { format: 'currency', header: 'By PI', key: 'expenses' },
  { format: 'currency', header: 'Pro-rated', key: 'proratedExpenses' },
  { format: 'currency', header: 'Total', key: 'totalExpenses' },
  { header: 'FTE', key: 'fte' },
  { header: 'Pro-rated FTE', key: 'proratedFte' },
  { header: 'Total FTE', key: 'totalFte' },
];

function hasNoMatch(expense: UnassociatedExpense): boolean {
  return expense.proratedProjectCount === 0;
}

const proratedLeftoverColumns: ColumnDef<UnassociatedExpense>[] = [
  ...unassociatedColumns,
  {
    accessorKey: 'proratedProjectCount',
    cell: ({ row }) => {
      const count = row.original.proratedProjectCount ?? 0;
      if (count === 0) {
        return <span className="badge badge-warning whitespace-nowrap">No match</span>;
      }
      return count === 1 ? '1 project' : `${count} projects`;
    },
    header: 'Pro-rated',
  },
];

const proratedLeftoverCsv: CsvColumn<UnassociatedExpense>[] = [
  ...unassociatedCsv,
  { header: 'Pro-rated projects', key: 'proratedProjectCount' },
];

function SfnSummary({ prorated, report }: { prorated: boolean; report: Rule20xSfn }) {
  const expenses = prorated
    ? [
        { label: 'By PI', value: formatCurrency(report.expenses) },
        { label: 'Pro-rated', value: formatCurrency(report.proratedExpenses) },
        { label: 'Total', value: formatCurrency(report.totalExpenses) },
      ]
    : [{ label: 'Expenses', value: formatCurrency(report.expenses) }];
  const figures = [
    ...expenses,
    prorated
      ? { label: 'Total FTE', value: formatFte(report.totalFte) }
      : { label: 'FTE', value: formatFte(report.fte) },
    { label: 'Projects', value: report.projectCount.toLocaleString() },
  ];
  return (
    <div className="space-y-2">
      <h3 className="text-lg font-semibold">
        {report.sfn}
        {report.label ? ` ${report.label}` : ''}
      </h3>
      <dl className="flex flex-wrap gap-x-10 gap-y-3">
        {figures.map(({ label, value }) => (
          <div key={label}>
            <dt className="text-sm text-base-content/70">{label}</dt>
            <dd className="text-xl font-semibold tabular-nums">{value}</dd>
          </div>
        ))}
      </dl>
    </div>
  );
}

// One tab per SFN. 201, 202 and 205 share a report, so the three tabs read the
// same cached query and each shows its own slice.
export function Rule20xTab({ sfn }: { sfn: PiRuleSfn }) {
  const { data, error, isError, isLoading } = useQuery(rule20xReportQueryOptions());
  if (isLoading || isError || !data) {
    return <LoadState error={error} isError={isError} isLoading={isLoading} label={`the ${sfn} report`} />;
  }
  const prorated = PRORATED_SFNS.has(sfn);
  const report = data.sfns.find((candidate) => candidate.sfn === sfn);
  const unassociated = data.unassociated.filter((expense) => expense.expenseSfn === sfn);
  return (
    <div className="space-y-6">
      {report ? (
        <section className="space-y-6">
          <SfnSummary prorated={prorated} report={report} />
          <ReportSection
            columns={prorated ? proratedPiColumns : piColumns}
            csv={prorated ? proratedPiCsv : piCsv}
            data={report.pis}
            filename={`auto-associations-${sfn}-by-pi.csv`}
            title="By PI"
          />
        </section>
      ) : null}
      {prorated ? (
        <ReportSection
          columns={proratedLeftoverColumns}
          csv={proratedLeftoverCsv}
          data={unassociated}
          filename={`auto-associations-${sfn}-unassociated.csv`}
          rowClassName={(expense) => (hasNoMatch(expense) ? 'bg-warning/20' : undefined)}
          title="Not associated by PI"
        />
      ) : (
        <ReportSection
          columns={unassociatedColumns}
          csv={unassociatedCsv}
          data={unassociated}
          filename={`auto-associations-${sfn}-unassociated.csv`}
          title="Not associated"
        />
      )}
    </div>
  );
}
