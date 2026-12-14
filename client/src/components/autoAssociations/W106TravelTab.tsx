import { formatCurrency } from './autoAssociationsTabs.ts';
import { amountColumn, LoadState, ReportSection } from './reportTables.tsx';
import type { CsvColumn } from '@/lib/csv.ts';
import { type W106TravelTransaction, w106TravelQueryOptions } from '@/queries/autoAssociations.ts';
import { useQuery } from '@tanstack/react-query';
import type { ColumnDef } from '@tanstack/react-table';

const w106Columns: ColumnDef<W106TravelTransaction>[] = [
  { accessorKey: 'source', header: 'Source' },
  { accessorKey: 'date', header: 'Date' },
  { accessorKey: 'accountingPeriod', header: 'Period' },
  { accessorKey: 'fund', header: 'Fund' },
  { accessorKey: 'financialDepartment', header: 'Financial dept' },
  { accessorKey: 'account', header: 'Account' },
  { accessorKey: 'accountDescription', header: 'Account description' },
  { accessorKey: 'employeeName', header: 'Employee' },
  { accessorKey: 'description', header: 'Description' },
  amountColumn<W106TravelTransaction>('Amount', 'amount'),
];

const w106Csv: CsvColumn<W106TravelTransaction>[] = [
  { header: 'Source', key: 'source' },
  { header: 'Transaction ID', key: 'transactionId' },
  { format: 'date', header: 'Date', key: 'date' },
  { header: 'Period', key: 'accountingPeriod' },
  { header: 'Fund', key: 'fund' },
  { header: 'Financial dept', key: 'financialDepartment' },
  { header: 'Account', key: 'account' },
  { header: 'Account description', key: 'accountDescription' },
  { header: 'Activity', key: 'activity' },
  { header: 'Employee', key: 'employeeName' },
  { header: 'Description', key: 'description' },
  { format: 'currency', header: 'Amount', key: 'amount' },
];

export function W106TravelTab() {
  const { data, error, isError, isLoading } = useQuery(w106TravelQueryOptions());
  if (isLoading || isError || !data) {
    return <LoadState error={error} isError={isError} isLoading={isLoading} label="the W106 travel report" />;
  }
  return (
    <div className="space-y-6">
      <p className="font-semibold">
        W106 travel set aside: {formatCurrency(data.total)} across {data.transactions.length.toLocaleString()} transactions
      </p>
      <ReportSection
        columns={w106Columns}
        csv={w106Csv}
        data={data.transactions}
        filename="auto-associations-w106-travel.csv"
        title="W106 travel transactions"
      />
    </div>
  );
}
