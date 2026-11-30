import type { AssociationsAppWrite } from '@/queries/associationsApp.ts';

const count = (value: number, singular: string, plural: string) =>
  `${value.toLocaleString()} ${value === 1 ? singular : plural}`;

// One line on the latest successful write to the Associations app.
export function AssociationsAppWriteSummary({ write }: { write: AssociationsAppWrite }) {
  const when = write.completedAt ? new Date(write.completedAt).toLocaleString() : null;

  return (
    <p className="text-sm text-base-content/70">
      Last written to the Associations app
      {when ? ` ${when}` : ''}
      {write.byName ? ` by ${write.byName}` : ''}: {count(write.projectRows, 'project', 'projects')},{' '}
      {count(write.expenseRows, 'expense', 'expenses')},{' '}
      {count(write.associationRows, 'association', 'associations')}.
    </p>
  );
}
