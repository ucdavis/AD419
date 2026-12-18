import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { screen, waitFor, within } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import { createWorkflowSnapshot, server } from '@/test/mswUtils.ts';
import { renderRoute } from '@/test/routerUtils.tsx';
import type { WorkflowStageStatus } from '@/types.ts';

const mockUser = {
  email: 'shannon@example.edu',
  id: 'user-1',
  name: 'Shannon Taylor',
  roles: ['User'],
};

const completedUpstream = {
  'auto-associations': 'Complete',
  'data-classification': 'Complete',
  'data-import': 'Complete',
  'expense-review': 'Complete',
  'orgr-review': 'Complete',
  'project-identification': 'Complete',
} as const;

const lastWrite = {
  associationFteTotal: 1.5,
  associationRows: 11,
  associationTotal: 900,
  byName: 'Shannon Taylor',
  completedAt: '2026-11-20T18:30:00Z',
  expenseFteTotal: 3.25,
  expenseRows: 9,
  expenseTotal: 1500,
  kind: 'Confirm',
  manualAssociationsDiscarded: 0,
  projectRows: 7,
  projXOrgRRows: 8,
};

interface MockOptions {
  // The PUT that completes the stage answers 409 with this text.
  continueError?: string;
  // The PUT that completes the stage waits for this.
  continueGate?: Promise<void>;
  // null: this run has no recorded write to the Associations app.
  lastWrite?: typeof lastWrite | null;
  manualAssociationCount?: number;
  resetError?: string;
  // The server finds this many manual associations when the flag is missing.
  serverRequiresConfirmation?: number;
  stageStatus?: WorkflowStageStatus;
}

function mockApi(options: MockOptions = {}) {
  const stageStatus = options.stageStatus ?? 'InProgress';
  let snapshot = createWorkflowSnapshot({
    ...completedUpstream,
    'manual-associations': stageStatus,
    ...(stageStatus === 'Complete' ? { 'post-association-review': 'InProgress' as const } : {}),
  });
  let manualAssociationCount = options.manualAssociationCount ?? 0;
  const resetBodies: Array<{ discardManualAssociations: boolean }> = [];
  server.use(
    http.get('/api/user/me', () => HttpResponse.json(mockUser)),
    http.get('/api/workflow/snapshot', () => HttpResponse.json(snapshot)),
    http.get('/api/associationsapp/status', () =>
      HttpResponse.json({
        lastWrite: options.lastWrite === undefined ? lastWrite : options.lastWrite,
        manualAssociationCount,
      })
    ),
    // Step 9, reached by continuing, shows the pull.
    http.get('/api/associationsapp/pull', () => new HttpResponse(null, { status: 204 })),
    http.post('/api/associationsapp/reset', async ({ request }) => {
      const body = (await request.json()) as { discardManualAssociations: boolean };
      resetBodies.push(body);
      if (options.serverRequiresConfirmation && !body.discardManualAssociations) {
        return HttpResponse.json(
          { code: 'ManualAssociationsConfirmationRequired', manualAssociationCount: options.serverRequiresConfirmation },
          { status: 409 }
        );
      }
      if (options.resetError) {
        return HttpResponse.text(options.resetError, { status: 409 });
      }
      manualAssociationCount = 0;
      snapshot = createWorkflowSnapshot({
        ...completedUpstream,
        'auto-associations': 'InProgress',
      });
      return HttpResponse.json(snapshot);
    }),
    http.get('/api/autoassociations/build', () => HttpResponse.json({ data: null })),
    http.put('/api/workflow/stages/manual-associations', async () => {
      await options.continueGate;
      if (options.continueError) {
        return HttpResponse.text(options.continueError, { status: 409 });
      }
      snapshot = createWorkflowSnapshot({
        ...completedUpstream,
        'manual-associations': 'Complete',
        'post-association-review': 'InProgress',
      });
      return HttpResponse.json(snapshot);
    })
  );
  return { resetBodies };
}

describe('Manual Associations stage', () => {
  it('links to AD419 Next and shows the last write', async () => {
    mockApi();
    const { cleanup } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      const link = await screen.findByRole('link', { name: 'Open AD419 Next' });
      expect(link).toHaveAttribute('href', 'https://ad419-next.caes.ucdavis.edu/');

      const summary = await screen.findByText(/Last written to the Associations app/);
      expect(summary.textContent).toContain('9 expenses');
      expect(summary.textContent).toContain('11 associations');
    } finally {
      cleanup();
    }
  });

  it('reset always asks first, even with no manual associations', async () => {
    const { resetBodies } = mockApi({ manualAssociationCount: 0 });
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      await screen.findByText(/Last written to the Associations app/);
      await user.click(screen.getByRole('button', { name: 'Reset to auto-associations' }));

      expect(
        await screen.findByText(/reopens the Auto-Associations step/)
      ).toBeInTheDocument();
      expect(resetBodies).toHaveLength(0);

      // Nothing to discard was shown, so the request does not claim consent
      // to discard: the server refuses if it finds any.
      await user.click(screen.getByRole('button', { name: 'Reset' }));
      await waitFor(() => expect(resetBodies).toEqual([{ discardManualAssociations: false }]));
    } finally {
      cleanup();
    }
  });

  it('reset dialog shows how many manual associations will be lost', async () => {
    const { resetBodies } = mockApi({ manualAssociationCount: 7 });
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      expect(await screen.findByText(/7 manual associations have been made/)).toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: 'Reset to auto-associations' }));

      expect(await screen.findByText(/permanently remove 7 manual associations/)).toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: 'Cancel' }));
      expect(resetBodies).toHaveLength(0);

      await user.click(screen.getByRole('button', { name: 'Reset to auto-associations' }));
      await user.click(screen.getByRole('button', { name: 'Discard and reset' }));

      await waitFor(() => expect(resetBodies).toEqual([{ discardManualAssociations: true }]));
      // The reset reopens Auto-Associations, where the stage can be confirmed again.
      await waitFor(() =>
        expect(router.state.location.pathname).toBe('/workflow/auto-associations')
      );
      expect(
        await screen.findByRole('button', { name: 'Confirm and write to Associations app' })
      ).toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('shows the server message when reset fails', async () => {
    mockApi({ resetError: 'Row count mismatch for Associations: expected 10, found 9.' });
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      await screen.findByText(/Last written to the Associations app/);
      await user.click(screen.getByRole('button', { name: 'Reset to auto-associations' }));
      await user.click(await screen.findByRole('button', { name: 'Reset' }));

      const alert = await screen.findByRole('alert');
      expect(
        within(alert).getByText('Row count mismatch for Associations: expected 10, found 9.')
      ).toBeInTheDocument();
      expect(router.state.location.pathname).toBe('/workflow/manual-associations');
    } finally {
      cleanup();
    }
  });

  it('hides reset and continue once the stage is complete', async () => {
    mockApi({ stageStatus: 'Complete' });
    const { cleanup } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      await screen.findByRole('link', { name: 'Open AD419 Next' });
      expect(screen.queryByRole('button', { name: 'Reset to auto-associations' })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Continue to/ })).not.toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('continue still completes the stage', async () => {
    mockApi();
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      await user.click(
        await screen.findByRole('button', { name: 'Continue to Post-Association Review' })
      );
      await waitFor(() =>
        expect(router.state.location.pathname).toBe('/workflow/post-association-review')
      );
    } finally {
      cleanup();
    }
  });
  it('says that continuing pulls the finished associations, and shows it while pulling', async () => {
    let release: (() => void) | undefined;
    const continueGate = new Promise<void>((resolve) => {
      release = resolve;
    });
    mockApi({ continueGate });
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      expect(
        await screen.findByText(
          'Continuing copies the finished associations from AD419 Next into this app for the final report. It takes about a minute.'
        )
      ).toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: 'Continue to Post-Association Review' }));

      expect(await screen.findByRole('button', { name: 'Pulling associations...' })).toBeDisabled();
    } finally {
      release?.();
      cleanup();
    }
  });

  it('shows why the pull failed and stays on the step', async () => {
    mockApi({
      continueError: '3 expenses that should be associated have no association. By OrgR: ABCD 3 ($12.00).',
    });
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      await user.click(
        await screen.findByRole('button', { name: 'Continue to Post-Association Review' })
      );

      expect(await screen.findByRole('alert')).toHaveTextContent(
        '3 expenses that should be associated have no association. By OrgR: ABCD 3 ($12.00).'
      );
      expect(router.state.location.pathname).toBe('/workflow/manual-associations');
    } finally {
      cleanup();
    }
  });

  it('asks again with the server count when manual associations appeared since the page loaded', async () => {
    const { resetBodies } = mockApi({ manualAssociationCount: 0, serverRequiresConfirmation: 3 });
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      await screen.findByText(/Last written to the Associations app/);
      await user.click(screen.getByRole('button', { name: 'Reset to auto-associations' }));
      await user.click(await screen.findByRole('button', { name: 'Reset' }));

      expect(await screen.findByText(/permanently remove 3 manual associations/)).toBeInTheDocument();
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Discard and reset' }));
      await waitFor(() =>
        expect(resetBodies.map((body) => body.discardManualAssociations)).toEqual([false, true])
      );
    } finally {
      cleanup();
    }
  });

  it('does not claim there are no manual associations when no write is on record', async () => {
    mockApi({ lastWrite: null, manualAssociationCount: 0 });
    const { cleanup } = renderRoute({ initialPath: '/workflow/manual-associations' });

    try {
      expect(await screen.findByRole('button', { name: 'Reset to auto-associations' })).toBeInTheDocument();
      expect(screen.queryByText(/No manual associations have been made/)).not.toBeInTheDocument();
      expect(
        screen.getByText(/No write to the Associations app is on record for this cycle/)
      ).toBeInTheDocument();
    } finally {
      cleanup();
    }
  });
});
