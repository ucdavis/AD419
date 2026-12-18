import {
  formatCurrency,
  formatFte,
} from '@/components/autoAssociations/autoAssociationsTabs.ts';
import { LoadState } from '@/components/autoAssociations/reportTables.tsx';
import { SectionPanel } from '@/components/SectionPanel.tsx';
import type { CsvColumn } from '@/lib/csv.ts';
import {
  type ClampedValue,
  type DeansOfficePool,
  type NetCredit,
  type FinalReport,
  type FinalReportColumn,
  type FinalReportProject,
  type FinalReportSheet,
  type FinalReportSheetColumn,
  type FinalReportSheetRow,
  finalReportQueryOptions,
} from '@/queries/finalReports.ts';
import { apiErrorMessage } from '@/queries/orgr.ts';
import {
  findWorkflowStage,
  WORKFLOW_SNAPSHOT_KEY,
  updateWorkflowStageStatus,
} from '@/queries.ts';
import { DataTable } from '@/shared/dataTable.tsx';
import {
  ExportDataButton,
  type ExportDataButtonProps,
} from '@/shared/exportDataButton.tsx';
import type { WorkflowSnapshot } from '@/types.ts';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@tanstack/react-table';
import { createContext, useContext, useState } from 'react';

export type FinalReportsTabId =
  | 'initial'
  | 'credits'
  | 'proration'
  | 'below-zero'
  | 'final'
  | 'reeport'
  | 'nrs';

export const FINAL_REPORTS_TABS: {
  id: FinalReportsTabId;
  label: string;
  note: string;
}[] = [
  {
    id: 'initial',
    label: 'Initial by SFN',
    note: 'Each project’s associated dollars by fund SFN and FTE by job SFN, from AD419 Next and the under-$100 split. Nothing is prorated or rounded yet.',
  },
  {
    id: 'credits',
    label: 'Credits',
    note: 'Within each OrgR and SFN, a project below 0 is set to 0 and the total of those credits is taken off the OrgR’s other projects in that SFN, in proportion to their amounts. Where an OrgR’s credits are more than its expenses in an SFN, all its projects in that SFN are set to 0.',
  },
  {
    id: 'proration',
    label: 'Dean’s office proration',
    note: 'Dean’s office (ADNO and ACL1 to ACL5) dollars and FTE left unassociated, spread over the projects that have an amount in the same SFN after credits, in proportion to that amount.',
  },
  {
    id: 'below-zero',
    label: 'Below 0',
    note: 'Final values below 0 after rounding. The report shows them as 0.',
  },
  {
    id: 'final',
    label: 'Final reports',
    note: 'Initial after credits, plus the dean’s office share, plus the Field Station and CE Specialist uploads. Dollars are rounded to whole dollars and FTE to one decimal. Anything below 0 is reported as 0 and listed on the Below 0 tab.',
  },
  {
    id: 'reeport',
    label: 'REEport',
    note: 'The 204 projects from Final reports in last year’s REEport layout. The export leaves out the blank sub-columns.',
  },
  {
    id: 'nrs',
    label: 'NRS',
    note: 'The other projects from Final reports in last year’s NRS_UCD layout. Smith-Lever (SL) has no source here and is added by hand. The export leaves out the n/a columns.',
  },
];

// True while the report is being fetched again: the page may be about to
// change, so its exports wait for the fresh report.
const RefreshingContext = createContext(false);

function ReportExportButton<T>(props: ExportDataButtonProps<T>) {
  const refreshing = useContext(RefreshingContext);
  return <ExportDataButton {...props} disabled={refreshing} />;
}

const wholeDollars = new Intl.NumberFormat('en-US', {
  currency: 'USD',
  maximumFractionDigits: 0,
  minimumFractionDigits: 0,
  style: 'currency',
});

type Precision = 'exact' | 'rounded';

function formatAmount(
  kind: FinalReportColumn['kind'],
  value: number,
  precision: Precision
) {
  if (kind === 'Fte') {
    return precision === 'rounded' ? value.toFixed(1) : formatFte(value);
  }
  return precision === 'rounded'
    ? wholeDollars.format(value)
    : formatCurrency(value);
}

const numberMeta = {
  cellClassName: 'text-right tabular-nums',
  headerClassName: 'text-right',
};

// The columns any of these rows has a value in, so each tab shows only its
// own SFNs.
function columnsWithValues(
  columns: FinalReportColumn[],
  rows: FinalReportProject[]
) {
  return columns.filter((column) =>
    rows.some((row) => (row.values[column.key] ?? 0) !== 0)
  );
}

type FlatRow = Record<string, string | number | null>;

function ProjectSfnTable({
  columns,
  filename,
  precision,
  rows,
  title,
}: {
  columns: FinalReportColumn[];
  filename: string;
  precision: Precision;
  rows: FinalReportProject[];
  title: string;
}) {
  const shown = columnsWithValues(columns, rows);
  const tableColumns: ColumnDef<FinalReportProject>[] = [
    { accessorKey: 'accessionNumber', header: 'Accession' },
    {
      accessorFn: (row) => row.projectNumber ?? '',
      header: 'NIFA project',
      id: 'projectNumber',
    },
    {
      accessorFn: (row) => row.projectDirector ?? '',
      header: 'PI',
      id: 'projectDirector',
    },
    ...shown.map(
      (column): ColumnDef<FinalReportProject> => ({
        accessorFn: (row) => row.values[column.key] ?? 0,
        cell: ({ getValue }) =>
          formatAmount(column.kind, getValue<number>(), precision),
        header: () => (
          <span title={column.label || undefined}>
            {column.kind === 'Fte' ? `FTE ${column.sfn}` : column.sfn}
          </span>
        ),
        id: column.key,
        meta: numberMeta,
      })
    ),
    {
      accessorKey: 'totalExpenses',
      cell: ({ getValue }) =>
        formatAmount('Expenses', getValue<number>(), precision),
      header: 'Total $',
      meta: numberMeta,
    },
    {
      accessorKey: 'totalFte',
      cell: ({ getValue }) =>
        formatAmount('Fte', getValue<number>(), precision),
      header: 'Total FTE',
      meta: numberMeta,
    },
  ];

  const flat: FlatRow[] = rows.map((row) => ({
    accessionNumber: row.accessionNumber,
    projectDirector: row.projectDirector,
    projectNumber: row.projectNumber,
    totalExpenses: row.totalExpenses,
    totalFte: row.totalFte,
    ...Object.fromEntries(
      shown.map((column) => [column.key, row.values[column.key] ?? 0])
    ),
  }));
  const csv: CsvColumn<FlatRow>[] = [
    { header: 'Accession', key: 'accessionNumber' },
    { header: 'NIFA project', key: 'projectNumber' },
    { header: 'PI', key: 'projectDirector' },
    ...shown.map((column) => ({
      header: column.kind === 'Fte' ? `FTE ${column.sfn}` : column.sfn,
      key: column.key,
    })),
    { header: 'Total $', key: 'totalExpenses' },
    { header: 'Total FTE', key: 'totalFte' },
  ];

  return (
    <section className="space-y-2">
      <h3 className="text-lg font-semibold">{title}</h3>
      <DataTable
        columns={tableColumns}
        data={rows}
        initialState={{ pagination: { pageSize: 25 } }}
        tableActions={
          <ReportExportButton
            columns={csv}
            data={flat}
            filename={filename}
            label="Export"
          />
        }
      />
    </section>
  );
}

const netCreditColumns: ColumnDef<NetCredit>[] = [
  { accessorKey: 'orgR', header: 'OrgR' },
  {
    accessorFn: (row) => (row.kind === 'Fte' ? `FTE ${row.sfn}` : row.sfn),
    header: 'SFN',
    id: 'sfn',
  },
  { accessorKey: 'label', header: 'Label' },
  {
    accessorKey: 'net',
    cell: ({ getValue, row }) =>
      formatAmount(row.original.kind, getValue<number>(), 'exact'),
    header: 'Net credit left out',
    meta: numberMeta,
  },
  { accessorKey: 'projects', header: 'Projects set to 0', meta: numberMeta },
];

const netCreditCsv: CsvColumn<NetCredit>[] = [
  { header: 'OrgR', key: 'orgR' },
  { header: 'Kind', key: 'kind' },
  { header: 'SFN', key: 'sfn' },
  { header: 'Label', key: 'label' },
  { header: 'Net credit left out', key: 'net' },
  { header: 'Projects set to 0', key: 'projects' },
];

// Associated is what projects carry in the SFN after credits, the basis the
// dean's office amount is spread over; Pro-rated is how much of it was
// spread, 0 when no project has an amount in the SFN.
const poolColumns: ColumnDef<DeansOfficePool>[] = [
  {
    accessorFn: (row) => (row.kind === 'Fte' ? 'FTE' : 'Dollars'),
    header: 'Kind',
    id: 'kind',
  },
  { accessorKey: 'sfn', header: 'SFN' },
  { accessorKey: 'label', header: 'Label' },
  {
    accessorKey: 'basis',
    cell: ({ getValue, row }) =>
      formatAmount(row.original.kind, getValue<number>(), 'exact'),
    header: 'Associated',
    meta: numberMeta,
  },
  {
    accessorKey: 'allocated',
    cell: ({ getValue, row }) =>
      formatAmount(row.original.kind, getValue<number>(), 'exact'),
    header: 'Pro-rated',
    meta: numberMeta,
  },
];

const poolCsv: CsvColumn<DeansOfficePool>[] = [
  { header: 'Kind', key: 'kind' },
  { header: 'SFN', key: 'sfn' },
  { header: 'Label', key: 'label' },
  { header: 'Associated', key: 'basis' },
  { header: 'Pro-rated', key: 'allocated' },
];

const clampedColumns: ColumnDef<ClampedValue>[] = [
  { accessorKey: 'accessionNumber', header: 'Accession' },
  {
    accessorFn: (row) => row.projectNumber ?? '',
    header: 'NIFA project',
    id: 'projectNumber',
  },
  {
    accessorFn: (row) => (row.kind === 'Fte' ? `FTE ${row.sfn}` : row.sfn),
    header: 'SFN',
    id: 'sfn',
  },
  {
    accessorKey: 'value',
    cell: ({ getValue, row }) =>
      formatAmount(row.original.kind, getValue<number>(), 'rounded'),
    header: 'Value before 0',
    meta: numberMeta,
  },
];

const clampedCsv: CsvColumn<ClampedValue>[] = [
  { header: 'Accession', key: 'accessionNumber' },
  { header: 'NIFA project', key: 'projectNumber' },
  { header: 'Kind', key: 'kind' },
  { header: 'SFN', key: 'sfn' },
  { header: 'Value', key: 'value' },
];

function InitialTab({ report }: { report: FinalReport }) {
  return (
    <ProjectSfnTable
      columns={report.columns}
      filename="final-reports-initial-by-sfn.csv"
      precision="exact"
      rows={report.initial}
      title="Associated amounts by project and SFN"
    />
  );
}

function CreditsTab({ report }: { report: FinalReport }) {
  return (
    <div className="space-y-6">
      {report.netCredits.length > 0 ? (
        <section className="space-y-2">
          <div className="alert alert-warning" role="alert">
            <span>
              {report.netCredits.length === 1
                ? 'One OrgR has'
                : `${report.netCredits.length} OrgRs have`}{' '}
              more credits than expenses in an SFN. Every project from{' '}
              {report.netCredits.length === 1 ? 'it' : 'them'} in that SFN is
              reported as 0 and the net credit is left out of the report.
            </span>
          </div>
          <DataTable
            columns={netCreditColumns}
            data={report.netCredits}
            globalFilter="none"
            tableActions={
              <ReportExportButton
                columns={netCreditCsv}
                data={report.netCredits}
                filename="final-reports-net-credits.csv"
                label="Export"
              />
            }
          />
        </section>
      ) : null}
      {report.credits.length === 0 ? (
        <p>No project has a credit to net.</p>
      ) : (
        <ProjectSfnTable
          columns={report.columns}
          filename="final-reports-credits.csv"
          precision="exact"
          rows={report.credits}
          title="Change from netting credits, by project and SFN"
        />
      )}
    </div>
  );
}

function ProrationTab({ report }: { report: FinalReport }) {
  const unallocated = report.pools.filter((pool) => pool.basis === 0);
  return (
    <div className="space-y-6">
      {report.pools.length === 0 ? (
        <p>No dean’s office dollars or FTE were left unassociated.</p>
      ) : null}
      {unallocated.length > 0 ? (
        <div className="alert alert-warning" role="alert">
          <span>
            {unallocated.length === 1
              ? 'One dean’s office pool has'
              : `${unallocated.length} dean’s office pools have`}{' '}
            no project with an amount in the same SFN, so it is not in the final
            report:{' '}
            {unallocated
              .map(
                (pool) =>
                  `${pool.kind === 'Fte' ? 'FTE ' : ''}${pool.sfn} ${formatAmount(pool.kind, pool.pool, 'exact')}`
              )
              .join(', ')}
            .
          </span>
        </div>
      ) : null}
      {report.pools.length > 0 ? (
        <section className="space-y-2">
          <h3 className="text-lg font-semibold">Dean’s office pools by SFN</h3>
          <DataTable
            columns={poolColumns}
            data={report.pools}
            globalFilter="none"
            tableActions={
              <ReportExportButton
                columns={poolCsv}
                data={report.pools}
                filename="final-reports-deans-office-pools.csv"
                label="Export"
              />
            }
          />
        </section>
      ) : null}
      {report.proration.length > 0 ? (
        <ProjectSfnTable
          columns={report.columns}
          filename="final-reports-deans-office-proration.csv"
          precision="exact"
          rows={report.proration}
          title="Each project’s share"
        />
      ) : null}
    </div>
  );
}

function BelowZeroTab({ report }: { report: FinalReport }) {
  if (report.clamped.length === 0) {
    return <p>No final value is below 0.</p>;
  }
  return (
    <section className="space-y-2">
      <div className="alert alert-warning" role="alert">
        <span>
          {report.clamped.length === 1
            ? 'One value is'
            : `${report.clamped.length} values are`}{' '}
          below 0 and reported as 0. Review them before submitting.
        </span>
      </div>
      <DataTable
        columns={clampedColumns}
        data={report.clamped}
        initialState={{ pagination: { pageSize: 25 } }}
        tableActions={
          <ReportExportButton
            columns={clampedCsv}
            data={report.clamped}
            filename="final-reports-negative-values.csv"
            label="Export"
          />
        }
      />
    </section>
  );
}

// Upload values for accessions not on the cycle's project list. They are
// left out of Final reports and the NIFA sheets until the upload or the
// project list is fixed.
function OffListWarning({ report }: { report: FinalReport }) {
  const offList = report.notOnProjectList;
  if (offList.length === 0) {
    return null;
  }
  return (
    <div className="alert alert-warning" role="alert">
      <span>
        {offList.length === 1
          ? 'One upload value is for a project that is not on this cycle’s project list, so it is'
          : `${offList.length} upload values are for projects that are not on this cycle’s project list, so they are`}{' '}
        left out:{' '}
        {offList
          .map(
            (item) =>
              `${item.accessionNumber} ${item.upload} ${item.kind === 'Fte' ? 'FTE ' : ''}${item.sfn} ${formatAmount(item.kind, item.value, 'rounded')}`
          )
          .join(', ')}
        . Fix the upload or the project list.
      </span>
    </div>
  );
}

function FinalTab({ report }: { report: FinalReport }) {
  return (
    <div className="space-y-4">
      <OffListWarning report={report} />
      <ProjectSfnTable
        columns={report.columns}
        filename="final-reports-final.csv"
        precision="rounded"
        rows={report.final}
        title="Final amounts by project and SFN"
      />
    </div>
  );
}

// A sheet column's CSV header: its header, with the code added when another
// column shares the header (REEport has several Total columns).
function sheetCsvHeader(
  column: FinalReportSheetColumn,
  columns: FinalReportSheetColumn[]
) {
  const shared =
    columns.filter((other) => other.header === column.header).length > 1;
  return shared ? `${column.header} ${column.code}` : column.header;
}

function SheetTable({
  filename,
  sheet,
}: {
  filename: string;
  sheet: FinalReportSheet;
}) {
  const valueColumns = sheet.columns.map(
    (column, index): ColumnDef<FinalReportSheetRow> => ({
      accessorFn: (row) => row.values[index],
      cell: ({ getValue }) => {
        const value = getValue<number | null>();
        return value === null
          ? ''
          : formatAmount(column.isFte ? 'Fte' : 'Expenses', value, 'rounded');
      },
      header: () => (
        <span className="flex flex-col items-end">
          <span>{column.header}</span>
          <span className="text-xs font-normal opacity-70">{column.code}</span>
        </span>
      ),
      id: `column-${index}`,
      meta: numberMeta,
    })
  );
  const tableColumns: ColumnDef<FinalReportSheetRow>[] = [
    {
      accessorFn: (row) => row.projectNumber ?? '',
      header: 'Project #',
      id: 'projectNumber',
    },
    { accessorKey: 'accessionNumber', header: 'Accession #' },
    ...(sheet.hasPi
      ? [
          {
            accessorFn: (row: FinalReportSheetRow) => row.projectDirector ?? '',
            header: 'PI',
            id: 'projectDirector',
          },
        ]
      : []),
    ...valueColumns,
  ];

  // The export leaves out the columns that are always empty.
  const exported = sheet.columns
    .map((column, index) => ({ column, index }))
    .filter(({ column }) => !column.isEmpty);
  const flat: FlatRow[] = sheet.rows.map((row) => ({
    accessionNumber: row.accessionNumber,
    projectDirector: row.projectDirector,
    projectNumber: row.projectNumber,
    ...Object.fromEntries(
      exported.map(({ index }) => [`column-${index}`, row.values[index]])
    ),
  }));
  const csv: CsvColumn<FlatRow>[] = [
    { header: 'Project #', key: 'projectNumber' },
    { header: 'Accession #', key: 'accessionNumber' },
    ...(sheet.hasPi ? [{ header: 'PI', key: 'projectDirector' }] : []),
    ...exported.map(({ column, index }) => ({
      header: sheetCsvHeader(
        column,
        exported.map((item) => item.column)
      ),
      key: `column-${index}`,
    })),
  ];

  return (
    <DataTable
      columns={tableColumns}
      data={sheet.rows}
      initialState={{ pagination: { pageSize: 25 } }}
      tableActions={
        <ReportExportButton
          columns={csv}
          data={flat}
          filename={filename}
          label="Export"
        />
      }
    />
  );
}

function SheetTab({
  filename,
  is204,
  report,
  sheet,
}: {
  filename: string;
  is204: boolean;
  report: FinalReport;
  sheet: FinalReportSheet;
}) {
  const unplaced = report.unplaced.filter((item) => item.is204 === is204);
  return (
    <div className="space-y-4">
      <OffListWarning report={report} />
      {unplaced.length > 0 ? (
        <div className="alert alert-warning" role="alert">
          <span>
            {unplaced.length === 1
              ? 'One final value has no column on this sheet, so it is'
              : `${unplaced.length} final values have no column on this sheet, so they are`}{' '}
            left out:{' '}
            {unplaced
              .map(
                (item) =>
                  `${item.projectNumber ?? item.accessionNumber} ${item.kind === 'Fte' ? 'FTE ' : ''}${item.sfn} ${formatAmount(item.kind, item.value, 'rounded')}`
              )
              .join(', ')}
            .
          </span>
        </div>
      ) : null}
      {sheet.rows.length === 0 ? (
        <p>No project is on this sheet.</p>
      ) : (
        <SheetTable filename={filename} sheet={sheet} />
      )}
    </div>
  );
}

export function FinalReportsStage({
  snapshot,
}: {
  snapshot: WorkflowSnapshot;
}) {
  const queryClient = useQueryClient();
  const stage = findWorkflowStage(snapshot, 'final-reports');
  const [activeId, setActiveId] = useState<FinalReportsTabId>('initial');
  const {
    data: report,
    error,
    isError,
    isFetching,
    isLoading,
  } = useQuery(finalReportQueryOptions());
  // A refresh in progress or one that failed leaves an older report in the
  // cache; nothing is completed or exported from it.
  const refreshing = isFetching && !isLoading;

  const completeMutation = useMutation({
    mutationFn: () => updateWorkflowStageStatus('final-reports', 'Complete'),
    onSuccess: (updatedSnapshot) => {
      queryClient.setQueryData(WORKFLOW_SNAPSHOT_KEY, updatedSnapshot);
    },
  });

  const activeTab =
    FINAL_REPORTS_TABS.find((tab) => tab.id === activeId) ??
    FINAL_REPORTS_TABS[0];

  return (
    <SectionPanel
      actions={
        stage?.status === 'Complete' ? null : (
          <button
            className="btn btn-primary"
            // The server refuses too: the report needs this cycle's pull.
            disabled={
              completeMutation.isPending || !report || isFetching || isError
            }
            onClick={() => completeMutation.mutate()}
            type="button"
          >
            {completeMutation.isPending ? 'Completing...' : 'Complete Workflow'}
          </button>
        )
      }
      title="Final Reports"
    >
      <div className="space-y-4">
        {isLoading || isError ? (
          <LoadState
            error={error}
            isError={isError}
            isLoading={isLoading}
            label="the final reports"
          />
        ) : report === null ? (
          <p>
            Nothing has been pulled from AD419 Next yet. Completing Manual
            Associations pulls it.
          </p>
        ) : report ? (
          <RefreshingContext value={refreshing}>
            <p className="text-sm text-base-content/70">
              From the pull of {new Date(report.pulledAt).toLocaleString()}
              {refreshing ? '. Refreshing...' : ''}
            </p>
            <div className="tabs tabs-bordered" role="tablist">
              {FINAL_REPORTS_TABS.map((tab) => (
                <button
                  aria-selected={activeId === tab.id}
                  className={`tab ${activeId === tab.id ? 'tab-active' : ''}`}
                  key={tab.id}
                  onClick={() => setActiveId(tab.id)}
                  role="tab"
                  type="button"
                >
                  {tab.id === 'below-zero' && report.clamped.length > 0
                    ? `${tab.label} (${report.clamped.length})`
                    : tab.id === 'credits' && report.netCredits.length > 0
                      ? `${tab.label} (${report.netCredits.length})`
                      : tab.label}
                </button>
              ))}
            </div>
            <p className="text-sm">{activeTab.note}</p>
            {activeId === 'initial' ? (
              <InitialTab report={report} />
            ) : activeId === 'credits' ? (
              <CreditsTab report={report} />
            ) : activeId === 'proration' ? (
              <ProrationTab report={report} />
            ) : activeId === 'final' ? (
              <FinalTab report={report} />
            ) : activeId === 'reeport' ? (
              <SheetTab
                filename="final-reports-reeport.csv"
                is204
                key="reeport"
                report={report}
                sheet={report.reeport}
              />
            ) : activeId === 'nrs' ? (
              <SheetTab
                filename="final-reports-nrs.csv"
                is204={false}
                key="nrs"
                report={report}
                sheet={report.nrs}
              />
            ) : (
              <BelowZeroTab report={report} />
            )}
          </RefreshingContext>
        ) : null}

        {completeMutation.isError ? (
          <div className="alert alert-error" role="alert">
            <span>
              {apiErrorMessage(
                completeMutation.error,
                'Could not update the workflow stage.'
              )}
            </span>
          </div>
        ) : null}
      </div>
    </SectionPanel>
  );
}
