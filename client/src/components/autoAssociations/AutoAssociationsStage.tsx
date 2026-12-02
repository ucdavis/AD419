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
import { useIsMutating, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

export const EMPTY_STATE_TEXT =
  'Auto-associations have not run yet. Reopen OrgR Review and mark it complete to run them.';

export function AutoAssociationsStage({ status }: { status: WorkflowStageStatus }) {
  const {
    data: build,
    error: buildError,
    isError: buildIsError,
    isLoading: buildLoading,
  } = useQuery(autoAssociationBuildQueryOptions());
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const [activeId, setActiveId] = useState<AutoAssociationsTabId>(AUTO_ASSOCIATIONS_TABS[0].id);
  const [confirmingRebuild, setConfirmingRebuild] = useState(false);
  const rebuildMutation = useRebuildAutoAssociations();
  // Read by key, not from rebuildMutation, so a rebuild started before this
  // stage was left and reopened still counts as running.
  const rebuilding = useIsMutating({ mutationKey: REBUILD_AUTO_ASSOCIATIONS_MUTATION_KEY }) > 0;
  const continueMutation = useMutation({
    mutationFn: () => updateWorkflowStageStatus('auto-associations', 'Complete'),
    onSuccess: (snapshot) => {
      queryClient.setQueryData(WORKFLOW_SNAPSHOT_KEY, snapshot);
      void navigate({
        params: { stageId: 'manual-associations' },
        to: '/workflow/$stageId',
      });
    },
  });

  if (buildLoading) {
    return <p role="status">Loading auto-associations...</p>;
  }

  const gateOpen = !buildIsError && buildExists(build);
  const isComplete = status === 'Complete';
  const activeTab = AUTO_ASSOCIATIONS_TABS.find((tab) => tab.id === activeId) ?? AUTO_ASSOCIATIONS_TABS[0];

  return (
    <div className="space-y-4">
      <p>
        The rules engine ran when OrgR Review was completed. Review what it
        associated and what it could not, then continue to manual
        associations. Rebuild after changing something upstream, such as a
        job code, to run the rules again.
      </p>

      {buildIsError ? (
        <div className="alert alert-error" role="alert">
          <span>{apiErrorMessage(buildError, 'Could not load the auto-association build.')}</span>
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
            <button
              className="btn btn-sm"
              disabled={rebuilding || continueMutation.isPending}
              onClick={() => setConfirmingRebuild(true)}
              type="button"
            >
              {rebuilding ? 'Rebuilding...' : 'Rebuild auto-associations'}
            </button>
          </div>

          {rebuildMutation.isError ? (
            <div className="alert alert-error" role="alert">
              <span>{apiErrorMessage(rebuildMutation.error, 'Could not rebuild auto-associations.')}</span>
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
        <span className={buildIsError ? 'text-warning' : gateOpen ? 'text-success' : 'text-warning'}>
          {buildIsError
            ? 'The auto-associations status could not be loaded.'
            : gateOpen
              ? isComplete
                ? 'Auto-associations completed.'
                : 'Auto-associations completed. Click Continue after review.'
              : 'Auto-associations must run before continuing.'}
        </span>
        {/* A rebuild stays pending until the reports have reloaded. The
            previous build would let the stage complete before then. */}
        {isComplete ? null : (
          <button
            className="btn btn-primary"
            disabled={!gateOpen || continueMutation.isPending || rebuilding}
            onClick={() => continueMutation.mutate()}
            type="button"
          >
            {continueMutation.isPending ? 'Continuing...' : 'Continue to Manual Associations'}
          </button>
        )}
      </div>
      {continueMutation.isError ? (
        <div className="alert alert-error" role="alert">
          <span>{apiErrorMessage(continueMutation.error, 'Could not update the workflow stage.')}</span>
        </div>
      ) : null}
    </div>
  );
}
