import { useState } from 'react';
import {
  AUTO_ASSOCIATIONS_TABS,
  type AutoAssociationsTabId,
  buildExists,
} from './autoAssociationsTabs.ts';
import { ExcludedProjectsTab } from './ExcludedProjectsTab.tsx';
import { FteOverOneTab } from './FteOverOneTab.tsx';
import { PiFteAdjustmentsTab } from './PiFteAdjustmentsTab.tsx';
import { PreAssociationTotalsTab } from './PreAssociationTotalsTab.tsx';
import { Rule20xTab } from './Rule20xTab.tsx';
import { Rule204Tab } from './Rule204Tab.tsx';
import { Rule220Tab } from './Rule220Tab.tsx';
import { W106TravelTab } from './W106TravelTab.tsx';
import { AssociationsAppWriteSummary } from '@/components/associationsApp/AssociationsAppWriteSummary.tsx';
import { DiscardManualAssociationsDialog } from '@/components/associationsApp/DiscardManualAssociationsDialog.tsx';
import {
  ASSOCIATIONS_APP_STATUS_KEY,
  associationsAppStatusQueryOptions,
  confirmationRequiredCount,
} from '@/queries/associationsApp.ts';
import {
  autoAssociationBuildQueryOptions,
  REBUILD_AUTO_ASSOCIATIONS_MUTATION_KEY,
  useRebuildAutoAssociations,
} from '@/queries/autoAssociations.ts';
import { apiErrorMessage } from '@/queries/orgr.ts';
import { WORKFLOW_SNAPSHOT_KEY, updateWorkflowStageStatus } from '@/queries.ts';
import { ConfirmationDialog } from '@/shared/ConfirmationDialog.tsx';
import type { WorkflowStageStatus } from '@/types.ts';
import { useNavigate } from '@tanstack/react-router';
import {
  useIsMutating,
  useMutation,
  useQuery,
  useQueryClient,
} from '@tanstack/react-query';

export const EMPTY_STATE_TEXT =
  'Auto-associations have not run yet. Reopen OrgR Review and mark it complete to run them.';

export function AutoAssociationsStage({
  status,
}: {
  status: WorkflowStageStatus;
}) {
  const {
    data: build,
    error: buildError,
    isError: buildIsError,
    isLoading: buildLoading,
  } = useQuery(autoAssociationBuildQueryOptions());
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const [activeId, setActiveId] = useState<AutoAssociationsTabId>(
    AUTO_ASSOCIATIONS_TABS[0].id
  );
  const [confirmingRebuild, setConfirmingRebuild] = useState(false);
  const rebuildMutation = useRebuildAutoAssociations();
  // Read by key, not from rebuildMutation, so a rebuild started before this
  // stage was left and reopened still counts as running.
  const rebuilding =
    useIsMutating({ mutationKey: REBUILD_AUTO_ASSOCIATIONS_MUTATION_KEY }) > 0;
  const { data: associationsApp } = useQuery(
    associationsAppStatusQueryOptions()
  );
  // Count shown in the discard dialog; null while it is closed.
  const [discardCount, setDiscardCount] = useState<number | null>(null);
  // Confirming the stage also writes the cycle's data to the Associations
  // app. The stage only completes if that write succeeds.
  const continueMutation = useMutation({
    mutationFn: (discardManualAssociations: boolean) =>
      updateWorkflowStageStatus('auto-associations', 'Complete', {
        discardManualAssociations,
      }),
    onError: (error) => {
      // Manual associations appeared after the count was read: ask now.
      const count = confirmationRequiredCount(error);
      if (count !== null) {
        setDiscardCount(count);
      }
    },
    onSuccess: (snapshot) => {
      queryClient.setQueryData(WORKFLOW_SNAPSHOT_KEY, snapshot);
      void queryClient.invalidateQueries({
        queryKey: ASSOCIATIONS_APP_STATUS_KEY,
      });
      void navigate({
        params: { stageId: 'manual-associations' },
        to: '/workflow/$stageId',
      });
    },
  });
  const confirm = () => {
    const manualAssociationCount = associationsApp?.manualAssociationCount ?? 0;
    if (manualAssociationCount > 0) {
      setDiscardCount(manualAssociationCount);
      return;
    }
    continueMutation.mutate(false);
  };
  const writeError =
    continueMutation.isError &&
    confirmationRequiredCount(continueMutation.error) === null
      ? continueMutation.error
      : null;

  if (buildLoading) {
    return <p role="status">Loading auto-associations...</p>;
  }

  const gateOpen = !buildIsError && buildExists(build);
  const isComplete = status === 'Complete';
  const activeTab =
    AUTO_ASSOCIATIONS_TABS.find((tab) => tab.id === activeId) ??
    AUTO_ASSOCIATIONS_TABS[0];

  return (
    <div className="space-y-4">
      <p>
        The rules engine ran when OrgR Review was completed. Review what it
        associated and what it could not. Confirming writes the projects,
        expenses and auto-associations to the Associations app (AD419 Next) so
        manual associations can start. Rebuild after changing something
        upstream, such as a job code, to run the rules again.
      </p>

      {buildIsError ? (
        <div className="alert alert-error" role="alert">
          <span>
            {apiErrorMessage(
              buildError,
              'Could not load the auto-association build.'
            )}
          </span>
        </div>
      ) : null}

      {!buildIsError && !gateOpen ? (
        <p className="text-warning" role="status">
          {EMPTY_STATE_TEXT}
        </p>
      ) : null}

      {gateOpen && build ? (
        <>
          <div className="flex flex-wrap items-center justify-between gap-2">
            <span className="text-sm text-base-content/70">
              Built {new Date(build.builtAt).toLocaleString()}
            </span>
            {/* The Associations app was written from this build, so it
                stays as it is once the stage is complete. */}
            {isComplete ? null : (
              <button
                className="btn btn-sm"
                disabled={rebuilding || continueMutation.isPending}
                onClick={() => setConfirmingRebuild(true)}
                type="button"
              >
                {rebuilding ? 'Rebuilding...' : 'Rebuild auto-associations'}
              </button>
            )}
          </div>

          {rebuildMutation.isError ? (
            <div className="alert alert-error" role="alert">
              <span>
                {apiErrorMessage(
                  rebuildMutation.error,
                  'Could not rebuild auto-associations.'
                )}
              </span>
            </div>
          ) : null}

          <ConfirmationDialog
            confirmLabel="Rebuild"
            onCancel={() => setConfirmingRebuild(false)}
            onConfirm={() => {
              setConfirmingRebuild(false);
              rebuildMutation.mutate();
            }}
            open={confirmingRebuild}
            title="Rebuild auto-associations?"
          >
            This replaces the current auto-associations with a fresh run.
          </ConfirmationDialog>

          <div className="tabs tabs-bordered" role="tablist">
            {AUTO_ASSOCIATIONS_TABS.map((tab) => (
              <button
                aria-selected={activeId === tab.id}
                className={`tab ${activeId === tab.id ? 'tab-active' : ''}`}
                key={tab.id}
                onClick={() => setActiveId(tab.id)}
                role="tab"
                type="button"
              >
                {tab.label}
              </button>
            ))}
          </div>

          <div className="alert alert-info" role="note">
            <span>{activeTab.note}</span>
          </div>

          {/* The key gives each SFN tab its own table state (page, sort, search). */}
          {activeId === 'rule-201' ? (
            <Rule20xTab key="201" sfn="201" />
          ) : activeId === 'rule-202' ? (
            <Rule20xTab key="202" sfn="202" />
          ) : activeId === 'rule-204' ? (
            <Rule204Tab />
          ) : activeId === 'rule-205' ? (
            <Rule20xTab key="205" sfn="205" />
          ) : activeId === 'rule-220' ? (
            <Rule220Tab />
          ) : activeId === 'w106' ? (
            <W106TravelTab />
          ) : activeId === 'excluded' ? (
            <ExcludedProjectsTab />
          ) : activeId === 'fte' ? (
            <FteOverOneTab buildId={build.buildId} key={build.buildId} />
          ) : activeId === 'pi-fte' ? (
            <PiFteAdjustmentsTab />
          ) : (
            <PreAssociationTotalsTab />
          )}
        </>
      ) : null}

      <div className="flex items-center justify-between border-t pt-4">
        <span
          className={
            buildIsError
              ? 'text-warning'
              : gateOpen
                ? 'text-success'
                : 'text-warning'
          }
        >
          {buildIsError
            ? 'The auto-associations status could not be loaded.'
            : gateOpen
              ? isComplete
                ? 'Auto-associations completed.'
                : 'Auto-associations completed. Confirm after review.'
              : 'Auto-associations must run before continuing.'}
        </span>
        {/* A rebuild stays pending until the reports have reloaded. The
            previous build would let the stage complete before then. */}
        {isComplete ? null : (
          <button
            className="btn btn-primary"
            disabled={!gateOpen || continueMutation.isPending || rebuilding}
            onClick={confirm}
            type="button"
          >
            {continueMutation.isPending
              ? 'Writing to Associations app...'
              : 'Confirm and write to Associations app'}
          </button>
        )}
      </div>
      {associationsApp?.lastWrite ? (
        <AssociationsAppWriteSummary write={associationsApp.lastWrite} />
      ) : null}
      {writeError ? (
        <div className="alert alert-error" role="alert">
          <span>
            {apiErrorMessage(
              writeError,
              'Could not write to the Associations app.'
            )}
          </span>
        </div>
      ) : null}
      <DiscardManualAssociationsDialog
        count={discardCount}
        onCancel={() => setDiscardCount(null)}
        onConfirm={() => {
          setDiscardCount(null);
          continueMutation.mutate(true);
        }}
      />
    </div>
  );
}
