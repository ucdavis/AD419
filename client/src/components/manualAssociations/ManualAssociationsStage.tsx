import { useState } from 'react';
import { AssociationsAppWriteSummary } from '@/components/associationsApp/AssociationsAppWriteSummary.tsx';
import { DiscardManualAssociationsDialog } from '@/components/associationsApp/DiscardManualAssociationsDialog.tsx';
import { SectionPanel } from '@/components/SectionPanel.tsx';
import {
  ASSOCIATIONS_APP_STATUS_KEY,
  associationsAppStatusQueryOptions,
  FINAL_PULL_KEY,
  confirmationRequiredCount,
  resetAssociationsApp,
} from '@/queries/associationsApp.ts';
import { apiErrorMessage } from '@/queries/orgr.ts';
import {
  findWorkflowStage,
  WORKFLOW_SNAPSHOT_KEY,
  updateWorkflowStageStatus,
} from '@/queries.ts';
import type { WorkflowSnapshot } from '@/types.ts';
import { useNavigate } from '@tanstack/react-router';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

const MANUAL_ASSOCIATIONS_URL = 'https://ad419-next.caes.ucdavis.edu/';

// Manual associations are made in AD419 Next, against the data the
// Auto-Associations stage wrote there. This stage links to it and can discard
// that work and go back to Auto-Associations.
export function ManualAssociationsStage({ snapshot }: { snapshot: WorkflowSnapshot }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const stage = findWorkflowStage(snapshot, 'manual-associations');
  const nextStage = snapshot.stages.find(
    (candidate) => candidate.number === (stage?.number ?? 0) + 1
  );
  const isComplete = stage?.status === 'Complete';
  const { data: associationsApp, error: statusError } = useQuery(associationsAppStatusQueryOptions());
  // Count shown in the reset dialog; null while it is closed.
  const [resetCount, setResetCount] = useState<number | null>(null);

  const continueMutation = useMutation({
    // Completing the stage also pulls the finished associations back.
    mutationFn: () => updateWorkflowStageStatus('manual-associations', 'Complete'),
    onSuccess: (updatedSnapshot) => {
      queryClient.setQueryData(WORKFLOW_SNAPSHOT_KEY, updatedSnapshot);
      void queryClient.invalidateQueries({ queryKey: FINAL_PULL_KEY });
      void navigate({
        params: { stageId: updatedSnapshot.currentStageId },
        to: '/workflow/$stageId',
      });
    },
  });

  // The request only says discarding is intended when the dialog showed a
  // count to discard. If the server then finds manual associations the page
  // did not know about, it refuses with the count and the dialog asks again.
  const resetMutation = useMutation({
    mutationFn: (discardManualAssociations: boolean) =>
      resetAssociationsApp(discardManualAssociations),
    onError: (resetError) => {
      const count = confirmationRequiredCount(resetError);
      if (count !== null) {
        setResetCount(count);
      }
    },
    onSuccess: (updatedSnapshot) => {
      queryClient.setQueryData(WORKFLOW_SNAPSHOT_KEY, updatedSnapshot);
      void queryClient.invalidateQueries({ queryKey: ASSOCIATIONS_APP_STATUS_KEY });
      void navigate({
        params: { stageId: 'auto-associations' },
        to: '/workflow/$stageId',
      });
    },
  });

  const manualAssociationCount = associationsApp?.manualAssociationCount ?? 0;
  const error = resetMutation.isError
    ? resetMutation.error
    : continueMutation.isError
      ? continueMutation.error
      : statusError;
  const errorFallback = resetMutation.isError
    ? 'Could not reset the Associations app.'
    : continueMutation.isError
      ? 'Could not update the workflow stage.'
      : 'Could not read the Associations app status.';

  return (
    <SectionPanel
      actions={
        isComplete ? null : (
          <button
            className="btn btn-primary"
            disabled={continueMutation.isPending || resetMutation.isPending}
            onClick={() => continueMutation.mutate()}
            type="button"
          >
            {continueMutation.isPending
              ? 'Pulling associations...'
              : nextStage
                ? `Continue to ${nextStage.title}`
                : 'Complete Workflow'}
          </button>
        )
      }
      title="Manual Associations"
    >
      <div className="space-y-4">
        <p>
          <a
            className="link link-primary font-semibold"
            href={MANUAL_ASSOCIATIONS_URL}
            rel="noreferrer"
            target="_blank"
          >
            Open AD419 Next
          </a>
        </p>

        {isComplete ? null : (
          <p className="text-sm">
            Continuing copies the finished associations from AD419 Next into this app for the final
            report. It takes about a minute.
          </p>
        )}

        {associationsApp?.lastWrite ? (
          <AssociationsAppWriteSummary write={associationsApp.lastWrite} />
        ) : null}

        {associationsApp && !isComplete ? (
          <div className="flex flex-wrap items-center justify-between gap-3 border-t pt-4">
            <p className="text-sm">
              {associationsApp.lastWrite === null
                ? 'No write to the Associations app is on record for this cycle. A reset replaces whatever it holds now.'
                : manualAssociationCount > 0
                  ? `${manualAssociationCount.toLocaleString()} manual ${
                      manualAssociationCount === 1 ? 'association has' : 'associations have'
                    } been made in AD419 Next since the last write.`
                  : 'No manual associations have been made in AD419 Next since the last write.'}
            </p>
            <button
              className="btn btn-outline btn-error btn-sm"
              disabled={resetMutation.isPending || continueMutation.isPending}
              onClick={() => setResetCount(manualAssociationCount)}
              type="button"
            >
              {resetMutation.isPending ? 'Resetting...' : 'Reset to auto-associations'}
            </button>
          </div>
        ) : null}

        {error && confirmationRequiredCount(error) === null ? (
          <div className="alert alert-error" role="alert">
            <span>{apiErrorMessage(error, errorFallback)}</span>
          </div>
        ) : null}
      </div>

      <DiscardManualAssociationsDialog
        confirmLabel={resetCount !== null && resetCount > 0 ? 'Discard and reset' : 'Reset'}
        count={resetCount}
        note="It also reopens the Auto-Associations step, which must be confirmed again before manual associations can continue."
        onCancel={() => setResetCount(null)}
        onConfirm={() => {
          const discard = resetCount !== null && resetCount > 0;
          setResetCount(null);
          resetMutation.mutate(discard);
        }}
      />
    </SectionPanel>
  );
}
