import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { screen, waitFor } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import { createWorkflowSnapshot, server } from '@/test/mswUtils.ts';
import { renderRoute } from '@/test/routerUtils.tsx';

const mockUser = {
  email: 'shannon@example.edu',
  id: 'user-1',
  name: 'Shannon Taylor',
  roles: ['User'],
};

const completedUpstream = {
  'auto-associations': 'InProgress',
  'data-classification': 'Complete',
  'data-import': 'Complete',
  'expense-review': 'Complete',
  'orgr-review': 'Complete',
  'project-identification': 'Complete',
} as const;

const envelope = <T,>(data: T) => ({
  cycleEnd: '2025-09-30',
  cycleStart: '2024-10-01',
  data,
  fiscalYear: 'FY25',
});

const build = {
  associationRows: 11,
  buildId: 1,
  builtAt: '2026-07-07T12:00:00Z',
  cycleEnd: '2025-09-30',
  cycleStart: '2024-10-01',
  excludedProjects: 2,
  misclassified204Rows: 1,
  summaryRows: 9,
};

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

// A promise the test resolves by hand, to hold a request open.
function deferred() {
  let resolve!: () => void;
  const promise = new Promise<void>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

interface MockOptions {
  completeFails?: boolean;
  // Text of a 409 from the write to the Associations app.
  completeWriteError?: string;
  failingReport?: boolean;
  hasBuild: boolean;
  // Holds the PUT open until the test resolves it.
  holdComplete?: Promise<void>;
  lastWrite?: typeof lastWrite | null;
  manualAssociationCount?: number;
  // The server asks for confirmation with this count when the flag is missing.
  serverRequiresConfirmation?: number;
}

function mockApi(options: MockOptions) {
  let snapshot = createWorkflowSnapshot(completedUpstream);
  const completeBodies: Array<{ discardManualAssociations?: boolean; status: string }> = [];
  server.use(
    http.get('/api/associationsapp/status', () =>
      HttpResponse.json({
        lastWrite: options.lastWrite ?? null,
        manualAssociationCount: options.manualAssociationCount ?? 0,
      })
    ),
    http.get('/api/user/me', () => HttpResponse.json(mockUser)),
    http.get('/api/workflow/snapshot', () =>
      HttpResponse.json(snapshot)
    ),
    http.get('/api/autoassociations/build', () =>
      HttpResponse.json(envelope(options.hasBuild ? build : null))
    ),
    http.get('/api/autoassociations/rule-204', () =>
      HttpResponse.json(
        envelope({
          misclassified: [
            {
              employeeId: null,
              employeeName: null,
              expenseId: 8,
              expenses: 40,
              expenseSfn: '204',
              financialDepartment: 'D1',
              fte: 0,
              fund: 'F204',
              orgR: 'AAAA',
              project: 'AE-M',
              reason: 'Misclassified204',
              source: 'AE',
            },
          ],
          projects: [
            {
              accessionNumber: '1000001',
              aeProjects: 'AE-A',
              expenses: 500,
              fte: 0,
              nifaProjectNumber: 'CA-D-ABC-1001-CG',
              projectDirector: 'PI One',
              title: 'Shared grant A',
            },
          ],
          unassociated: [
            {
              employeeId: null,
              employeeName: null,
              expenseId: 7,
              expenses: 80,
              expenseSfn: '204',
              financialDepartment: 'D1',
              fte: 0,
              fund: 'F204',
              orgR: 'AAAA',
              project: 'AE-S',
              reason: 'ProjectExcluded',
              source: 'AE',
            },
            {
              employeeId: null,
              employeeName: null,
              expenseId: 8,
              expenses: 40,
              expenseSfn: '204',
              financialDepartment: 'D1',
              fte: 0,
              fund: 'F204',
              orgR: 'AAAA',
              project: 'AE-M',
              reason: 'Misclassified204',
              source: 'AE',
            },
          ],
        })
      )
    ),
    http.get('/api/autoassociations/rule-20x', () =>
      HttpResponse.json(
        envelope({
          sfns: [
            {
              expenses: 660,
              fte: 0.66,
              label: 'Hatch',
              pis: [{ employeeId: 'E1', employeeName: 'PI One', expenses: 600, fte: 0.6, projectCount: 2 }],
              projectCount: 3,
              sfn: '201',
            },
            {
              expenses: 220,
              fte: 0.22,
              label: 'Multi-State',
              pis: [{ employeeId: 'E2', employeeName: 'PI Two', expenses: 220, fte: 0.2, projectCount: 1 }],
              projectCount: 1,
              sfn: '202',
            },
            { expenses: 0, fte: 0, label: null, pis: [], projectCount: 0, sfn: '205' },
          ],
          unassociated: [
            {
              employeeId: 'E8',
              employeeName: 'Hatch Leftover',
              expenseId: 81,
              expenses: 81,
              expenseSfn: '201',
              financialDepartment: 'D1',
              fte: 0,
              fund: 'F201',
              orgR: 'AAAA',
              project: null,
              reason: 'NoProject',
              source: 'UCPath',
            },
            {
              employeeId: 'E9',
              employeeName: 'Multi-State Leftover',
              expenseId: 82,
              expenses: 82,
              expenseSfn: '202',
              financialDepartment: 'D1',
              fte: 0,
              fund: 'F202',
              orgR: 'AAAA',
              project: null,
              reason: 'NoProject',
              source: 'UCPath',
            },
          ],
        })
      )
    ),
    http.get('/api/autoassociations/rule-220', () =>
      options.failingReport
        ? HttpResponse.text('boom', { status: 500 })
        : HttpResponse.json(
            envelope({
              projects: [
                {
                  accessionNumber: '1000003',
                  aeProjects: null,
                  expenses: 135,
                  fte: 0.125,
                  nifaProjectNumber: 'CA-D-ABC-1003-H',
                  projectDirector: 'PI One',
                  title: 'Hatch one',
                },
              ],
              unassociated: [],
            })
          )
    ),
    http.get('/api/autoassociations/excluded-projects', () =>
      HttpResponse.json(
        envelope([
          {
            accessionNumber: '1000010',
            aeProjects: 'AE-S',
            nifaProjectNumber: 'CA-D-ABC-1010-CG',
            projectDirector: 'PI Seven',
            title: 'Small grant',
            total: 80,
          },
        ])
      )
    ),
    http.get('/api/autoassociations/fte-over-one', () =>
      HttpResponse.json(
        envelope([{ employeeId: 'E1', employeeName: 'PI One', fte: 1.3, rowCount: 3 }])
      )
    ),
    http.get('/api/autoassociations/pi-fte-adjustments', () =>
      HttpResponse.json(
        envelope([
          {
            employeeId: 'E2',
            employeeName: 'PI Two',
            expenses: 140,
            fte: 0.14,
            fteSfn: '241',
            jobCode: '3300',
            rowCount: 2,
            titleFteSfn: '242',
            titleName: 'Specialist',
          },
        ])
      )
    ),
    http.get('/api/autoassociations/pre-association-totals', () =>
      HttpResponse.json(
        envelope([
          {
            expenses: 1457,
            expenseSfn: '204',
            financialDepartment: 'D1',
            financialDepartmentName: 'Dept One',
            fte: 0,
            orgR: 'AAAA',
            sfnLabel: 'Grants',
          },
        ])
      )
    ),
    http.get('/api/ExpenseReview/unmatched-job-codes', () =>
      HttpResponse.json({
        cycleEnd: '2025-09-30',
        cycleStart: '2024-10-01',
        fiscalYear: 'FY25',
        rows: [
          {
            amount: 12.5,
            employeeCount: 1,
            fte: 0.05,
            jobCode: '9999',
            reason: 'noTitle',
            rowCount: 1,
            staffTypeCode: null,
            titleName: null,
          },
        ],
      })
    ),
    http.put('/api/workflow/stages/auto-associations', async ({ request }) => {
      const body = (await request.json()) as { discardManualAssociations?: boolean; status: string };
      completeBodies.push(body);
      if (options.holdComplete) {
        await options.holdComplete;
      }
      if (options.completeFails) {
        return HttpResponse.text('The workflow stage cannot be updated in its current state.', { status: 400 });
      }
      if (options.completeWriteError) {
        return HttpResponse.text(options.completeWriteError, { status: 409 });
      }
      if (options.serverRequiresConfirmation && !body.discardManualAssociations) {
        return HttpResponse.json(
          { code: 'ManualAssociationsConfirmationRequired', manualAssociationCount: options.serverRequiresConfirmation },
          { status: 409 }
        );
      }
      snapshot = createWorkflowSnapshot({
        ...completedUpstream,
        'auto-associations': 'Complete',
        'manual-associations': 'InProgress',
      });
      return HttpResponse.json(snapshot);
    })
  );
  return { completeBodies };
}

describe('Auto-Associations stage', () => {
  it('shows the empty state and a disabled Continue when there is no build', async () => {
    mockApi({ hasBuild: false });
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      expect(
        await screen.findByText(
          'Auto-associations have not run yet. Reopen OrgR Review and mark it complete to run them.'
        )
      ).toBeInTheDocument();
      expect(
        screen.getByRole('button', { name: /Confirm and write to Associations app/ })
      ).toBeDisabled();
      expect(screen.queryByRole('tab')).not.toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('renders the report tabs from a build and continues to Manual Associations after the write', async () => {
    mockApi({ hasBuild: true });
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      expect(await screen.findByRole('tab', { name: '201' })).toHaveAttribute('aria-selected', 'true');
      expect(screen.queryByText(/expense groups/)).not.toBeInTheDocument();
      expect(screen.getAllByRole('tab').slice(0, 5).map((tab) => tab.textContent)).toEqual([
        '201',
        '202',
        '204',
        '205',
        '220',
      ]);

      await user.click(screen.getByRole('tab', { name: '204' }));
      expect(await screen.findByText('Shared grant A')).toBeInTheDocument();
      expect(screen.getByText('AE-S')).toBeInTheDocument();
      expect(screen.getByText('ProjectExcluded')).toBeInTheDocument();

      // One leftover list: a misclassified row shows there with its reason
      // instead of in a section of its own.
      expect(screen.getByRole('heading', { name: 'Not associated' })).toBeInTheDocument();
      expect(screen.queryByRole('heading', { name: /Misclassified/ })).not.toBeInTheDocument();
      expect(screen.getAllByText('AE-M')).toHaveLength(1);
      expect(screen.getByText('Misclassified204')).toBeInTheDocument();

      await user.click(screen.getByRole('tab', { name: /Under \$100/ }));
      expect(await screen.findByText('Small grant')).toBeInTheDocument();

      const continueButton = screen.getByRole('button', { name: /Confirm and write to Associations app/ });
      expect(continueButton).toBeEnabled();
      await user.click(continueButton);
      await waitFor(() =>
        expect(router.state.location.pathname).toBe('/workflow/manual-associations')
      );
    } finally {
      cleanup();
    }
  });

  it('shows the server message when completing fails', async () => {
    mockApi({ completeFails: true, hasBuild: true });
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByRole('tab', { name: /204/ });
      await user.click(screen.getByRole('button', { name: /Confirm and write to Associations app/ }));
      const alerts = await screen.findAllByRole('alert');
      expect(
        alerts.some((el) => el.textContent?.includes('The workflow stage cannot be updated in its current state.'))
      ).toBe(true);
    } finally {
      cleanup();
    }
  });

  it('loads each report tab', async () => {
    mockApi({ hasBuild: true });
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByRole('tab', { name: /204/ });

      // 201 is the first tab; it shows only its own PIs and leftovers.
      expect(await screen.findByText('PI One')).toBeInTheDocument();
      expect(
        (await screen.findAllByRole('heading')).some((el) => el.textContent?.includes('$660.00'))
      ).toBe(true);
      expect(screen.getByText('Hatch Leftover')).toBeInTheDocument();
      expect(screen.queryByText('PI Two')).not.toBeInTheDocument();
      expect(screen.queryByText('Multi-State Leftover')).not.toBeInTheDocument();

      await user.click(screen.getByRole('tab', { name: '202' }));
      expect(await screen.findByText('PI Two')).toBeInTheDocument();
      expect(screen.getByText('Multi-State Leftover')).toBeInTheDocument();
      expect(screen.queryByText('PI One')).not.toBeInTheDocument();
      expect(screen.queryByText('Hatch Leftover')).not.toBeInTheDocument();

      await user.click(screen.getByRole('tab', { name: '205' }));
      expect(
        (await screen.findAllByRole('heading')).some((el) => el.textContent?.startsWith('205'))
      ).toBe(true);
      expect(screen.queryByText('PI Two')).not.toBeInTheDocument();

      await user.click(screen.getByRole('tab', { name: '220' }));
      expect(await screen.findByText('Hatch one')).toBeInTheDocument();

      await user.click(screen.getByRole('tab', { name: 'FTE over 1.0' }));
      expect(await screen.findByText('1.300')).toBeInTheDocument();

      await user.click(screen.getByRole('tab', { name: 'PI FTE to 241' }));
      expect(await screen.findByText('Specialist')).toBeInTheDocument();
      // The list covers every fund and PIs with no eligible project, so the note
      // must only promise proration for the adjusted 13U02 payroll.
      expect(screen.getByRole('note')).toHaveTextContent(
        "Rule 220 prorates the adjusted State Appropriations (13U02) payroll across the PI's eligible projects."
      );
      expect(screen.getByText('3300')).toBeInTheDocument();
      expect(screen.getByText('242')).toBeInTheDocument();
      expect(screen.getByText('$140.00')).toBeInTheDocument();

      await user.click(screen.getByRole('tab', { name: 'Pre-association totals' }));
      expect(await screen.findByText('Dept One')).toBeInTheDocument();

      await user.click(screen.getByRole('tab', { name: 'Unmatched job codes' }));
      expect(await screen.findByText('9999')).toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('shows an empty PI FTE table when nobody moved', async () => {
    mockApi({ hasBuild: true });
    server.use(
      http.get('/api/autoassociations/pi-fte-adjustments', () => HttpResponse.json(envelope([])))
    );
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await user.click(await screen.findByRole('tab', { name: 'PI FTE to 241' }));
      expect(await screen.findByRole('heading', { name: 'PI payroll moved to line 241' })).toBeInTheDocument();
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('starts each SFN tab on its first page', async () => {
    mockApi({ hasBuild: true });
    // 201 fills more than one page of PIs; 202 has a single PI.
    const hatchPis = Array.from({ length: 26 }, (_, index) => ({
      employeeId: `H${String(index + 1).padStart(2, '0')}`,
      employeeName: `Hatch PI ${String(index + 1).padStart(2, '0')}`,
      expenses: 10,
      fte: 0.01,
      projectCount: 1,
    }));
    server.use(
      http.get('/api/autoassociations/rule-20x', () =>
        HttpResponse.json(
          envelope({
            sfns: [
              { expenses: 260, fte: 0.26, label: 'Hatch', pis: hatchPis, projectCount: 26, sfn: '201' },
              {
                expenses: 220,
                fte: 0.22,
                label: 'Multi-State',
                pis: [{ employeeId: 'E2', employeeName: 'PI Two', expenses: 220, fte: 0.2, projectCount: 1 }],
                projectCount: 1,
                sfn: '202',
              },
            ],
            unassociated: [],
          })
        )
      )
    );
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      expect(await screen.findByText('Hatch PI 01')).toBeInTheDocument();
      await user.click(screen.getAllByRole('button', { name: 'Next' })[0]);
      expect(await screen.findByText('Hatch PI 26')).toBeInTheDocument();
      expect(screen.queryByText('Hatch PI 01')).not.toBeInTheDocument();

      // The 202 tab must not inherit page 2 from the 201 tab.
      await user.click(screen.getByRole('tab', { name: '202' }));
      expect(await screen.findByText('PI Two')).toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('shows a report error inside the tab', async () => {
    mockApi({ failingReport: true, hasBuild: true });
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByRole('tab', { name: /204/ });
      await user.click(screen.getByRole('tab', { name: '220' }));
      const alerts = await screen.findAllByRole('alert');
      expect(alerts.some((el) => el.textContent?.includes('boom'))).toBe(true);
    } finally {
      cleanup();
    }
  });
  it('shows progress and disables the button while the write runs', async () => {
    const hold = deferred();
    mockApi({ hasBuild: true, holdComplete: hold.promise });
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByRole('tab', { name: /204/ });
      await user.click(screen.getByRole('button', { name: 'Confirm and write to Associations app' }));

      const pending = await screen.findByRole('button', { name: 'Writing to Associations app...' });
      expect(pending).toBeDisabled();

      hold.resolve();
      await waitFor(() =>
        expect(router.state.location.pathname).toBe('/workflow/manual-associations')
      );
    } finally {
      hold.resolve();
      cleanup();
    }
  });

  it('shows the server message when the write fails and stays on the stage', async () => {
    mockApi({
      completeWriteError: 'Row count mismatch for Associations: expected 10, found 9.',
      hasBuild: true,
    });
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByRole('tab', { name: /204/ });
      await user.click(screen.getByRole('button', { name: 'Confirm and write to Associations app' }));

      const alerts = await screen.findAllByRole('alert');
      expect(
        alerts.some((el) => el.textContent?.includes('Row count mismatch for Associations: expected 10, found 9.'))
      ).toBe(true);
      expect(router.state.location.pathname).toBe('/workflow/auto-associations');
      expect(screen.getByRole('button', { name: 'Confirm and write to Associations app' })).toBeEnabled();
    } finally {
      cleanup();
    }
  });

  it('asks before discarding manual associations', async () => {
    const { completeBodies } = mockApi({ hasBuild: true, lastWrite, manualAssociationCount: 12 });
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByRole('tab', { name: /204/ });
      await screen.findByText(/Last written to the Associations app/);
      await user.click(screen.getByRole('button', { name: 'Confirm and write to Associations app' }));

      expect(await screen.findByText(/permanently remove 12 manual associations/)).toBeInTheDocument();
      expect(completeBodies).toHaveLength(0);

      await user.click(screen.getByRole('button', { name: 'Discard and write' }));
      await waitFor(() =>
        expect(router.state.location.pathname).toBe('/workflow/manual-associations')
      );
      expect(completeBodies).toEqual([{ discardManualAssociations: true, status: 'Complete' }]);
    } finally {
      cleanup();
    }
  });

  it('sends nothing when the discard dialog is cancelled', async () => {
    const { completeBodies } = mockApi({ hasBuild: true, lastWrite, manualAssociationCount: 12 });
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByRole('tab', { name: /204/ });
      await screen.findByText(/Last written to the Associations app/);
      await user.click(screen.getByRole('button', { name: 'Confirm and write to Associations app' }));
      await screen.findByText(/permanently remove 12 manual associations/);
      await user.click(screen.getByRole('button', { name: 'Cancel' }));

      expect(completeBodies).toHaveLength(0);
    } finally {
      cleanup();
    }
  });

  it('does not ask when there are no manual associations', async () => {
    const { completeBodies } = mockApi({ hasBuild: true, manualAssociationCount: 0 });
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByRole('tab', { name: /204/ });
      await user.click(screen.getByRole('button', { name: 'Confirm and write to Associations app' }));

      await waitFor(() =>
        expect(router.state.location.pathname).toBe('/workflow/manual-associations')
      );
      expect(completeBodies).toEqual([{ discardManualAssociations: false, status: 'Complete' }]);
    } finally {
      cleanup();
    }
  });

  it('asks with the count the server returns when it changed since it was read', async () => {
    const { completeBodies } = mockApi({ hasBuild: true, manualAssociationCount: 0, serverRequiresConfirmation: 3 });
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByRole('tab', { name: /204/ });
      await user.click(screen.getByRole('button', { name: 'Confirm and write to Associations app' }));

      expect(await screen.findByText(/permanently remove 3 manual associations/)).toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: 'Discard and write' }));
      await waitFor(() =>
        expect(router.state.location.pathname).toBe('/workflow/manual-associations')
      );
      expect(completeBodies.map((body) => body.discardManualAssociations)).toEqual([false, true]);
    } finally {
      cleanup();
    }
  });

  it('shows the last write', async () => {
    mockApi({ hasBuild: true, lastWrite });
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      const summary = await screen.findByText(/Last written to the Associations app/);
      expect(summary.textContent).toContain('9 expenses');
      expect(summary.textContent).toContain('11 associations');
      expect(summary.textContent).toContain('7 projects');
      expect(summary.textContent).toContain('Shannon Taylor');
    } finally {
      cleanup();
    }
  });
});
