import { formatCurrency, formatFte } from '@/components/autoAssociations/autoAssociationsTabs.ts';
import { SectionPanel } from '@/components/SectionPanel.tsx';
import { finalPullQueryOptions } from '@/queries/associationsApp.ts';
import { apiErrorMessage } from '@/queries/orgr.ts';
import {
  findWorkflowStage,
  WORKFLOW_SNAPSHOT_KEY,
  updateWorkflowStageStatus,
} from '@/queries.ts';
import type { WorkflowSnapshot } from '@/types.ts';
import { useNavigate } from '@tanstack/react-router';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

const count = (value: number) => value.toLocaleString();

// What completing Manual Associations copied from AD419 Next: the expenses
// and every association, with those added for projects under $100. The pull
// already refused anything unassociated, so this only reports it.
export function PostAssociationReviewStage({ snapshot }: { snapshot: WorkflowSnapshot }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const stage = findWorkflowStage(snapshot, 'post-association-review');
  const nextStage = snapshot.stages.find(
    (candidate) => candidate.number === (stage?.number ?? 0) + 1
  );
  const { data: pull, error: pullError } = useQuery(finalPullQueryOptions());

  const continueMutation = useMutation({
    mutationFn: () => updateWorkflowStageStatus('post-association-review', 'Complete'),
    onSuccess: (updatedSnapshot) => {
      queryClient.setQueryData(WORKFLOW_SNAPSHOT_KEY, updatedSnapshot);
      void navigate({
        params: { stageId: updatedSnapshot.currentStageId },
        to: '/workflow/$stageId',
      });
    },
  });

  const error = continueMutation.isError ? continueMutation.error : pullError;
  const errorFallback = continueMutation.isError
    ? 'Could not update the workflow stage.'
    : 'Could not read what was pulled from AD419 Next.';

  return (
    <SectionPanel
      actions={
        stage?.status === 'Complete' ? null : (
          <button
            className="btn btn-primary"
            // The server refuses too: the final report needs this cycle's pull.
            disabled={continueMutation.isPending || !pull}
            onClick={() => continueMutation.mutate()}
            type="button"
          >
            {continueMutation.isPending
              ? 'Continuing...'
              : nextStage
                ? `Continue to ${nextStage.title}`
                : 'Complete Workflow'}
          </button>
        )
      }
      title="Pulled from AD419 Next"
    >
      <div className="space-y-4">
        {pull === null ? (
          <p>Nothing has been pulled from AD419 Next yet. Completing Manual Associations pulls it.</p>
        ) : pull ? (
          <>
            <p className="text-sm text-base-content/70">
              {new Date(pull.pulledAt).toLocaleString()}
              {pull.byName ? ` by ${pull.byName}` : ''}, fiscal year {pull.fiscalYear}
            </p>
            <table className="table table-sm w-auto">
              <tbody>
                <tr>
                  <th scope="row">Expenses</th>
                  <td className="text-right">{count(pull.expenseRows)}</td>
                  <td className="text-right">{formatCurrency(pull.expenseTotal)}</td>
                  <td className="text-right">FTE {formatFte(pull.expenseFteTotal)}</td>
                </tr>
                <tr>
                  <th scope="row">Associations</th>
                  <td className="text-right">{count(pull.associationRows)}</td>
                  <td className="text-right">{formatCurrency(pull.associationTotal)}</td>
                  <td className="text-right">FTE {formatFte(pull.associationFteTotal)}</td>
                </tr>
                <tr>
                  <th scope="row">Under $100</th>
                  <td colSpan={3}>
                    {count(pull.under100ProjectCount)} projects, {count(pull.under100AssociationRows)}{' '}
                    associations, {formatCurrency(pull.under100Total)}
                  </td>
                </tr>
              </tbody>
            </table>
            <p className="text-sm">
              {pull.writeCompletedAt
                ? `Matches the write of ${new Date(pull.writeCompletedAt).toLocaleString()}. `
                : ''}
              Every expense is associated except what the dean’s office left
              unassociated, which Final Reports prorates.
            </p>
          </>
        ) : null}

        {error ? (
          <div className="alert alert-error" role="alert">
            <span>{apiErrorMessage(error, errorFallback)}</span>
          </div>
        ) : null}
      </div>
    </SectionPanel>
  );
}
