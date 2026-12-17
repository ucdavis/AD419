import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { screen, waitFor, within } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import { createWorkflowSnapshot, deferred, server } from '@/test/mswUtils.ts';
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

interface MockOptions {
  // Auto-Associations is already complete (the write is done).
  complete?: boolean;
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
  let snapshot = createWorkflowSnapshot(
    options.complete
      ? { ...completedUpstream, 'auto-associations': 'Complete', 'manual-associations': 'InProgress' }
      : completedUpstream
  );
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
              proratedProjectCount: null,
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
              account: null,
              employeeId: null,
              employeeName: null,
              expenseId: 7,
              expenses: 80,
              expenseSfn: '204',
              financialDepartment: 'D1',
              fte: 0,
              fteSfn: null,
              fund: 'F204',
              orgR: 'AAAA',
              project: 'AE-S',
              proratedProjectCount: null,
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
              proratedProjectCount: null,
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
              pis: [
                {
                  employeeId: 'E1',
                  employeeName: 'PI One',
                  expenses: 600,
                  fte: 0.6,
                  projectCount: 2,
                  proratedExpenses: 81,
                  proratedFte: 0,
                  totalExpenses: 681,
                  totalFte: 0.6,
                },
              ],
              projectCount: 3,
              proratedExpenses: 81,
              proratedFte: 0,
              sfn: '201',
              totalExpenses: 741,
              totalFte: 0.66,
            },
            {
              expenses: 220,
              fte: 0.22,
              label: 'Multi-State',
              pis: [
                {
                  employeeId: 'E2',
                  employeeName: 'PI Two',
                  expenses: 220,
                  fte: 0.2,
                  projectCount: 1,
                  proratedExpenses: 0,
                  proratedFte: 0,
                  totalExpenses: 220,
                  totalFte: 0.2,
                },
              ],
              projectCount: 1,
              proratedExpenses: 0,
              proratedFte: 0,
              sfn: '202',
              totalExpenses: 220,
              totalFte: 0.22,
            },
            {
              expenses: 0,
              fte: 0,
              label: null,
              pis: [],
              projectCount: 0,
              proratedExpenses: 0,
              proratedFte: 0,
              sfn: '205',
              totalExpenses: 0,
              totalFte: 0,
            },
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
              proratedProjectCount: 2,
              reason: 'NoProject',
              source: 'UCPath',
            },
            {
              employeeId: null,
              employeeName: 'Hatch Orphan',
              expenseId: 83,
              expenses: 12,
              expenseSfn: '201',
              financialDepartment: 'D3',
              fte: 0,
              fund: 'F201',
              orgR: 'AAAA',
              project: 'AE-Q',
              proratedProjectCount: 0,
              reason: 'NoEmployee',
              source: 'AE',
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
              proratedProjectCount: 0,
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
              unassociated: [
                {
                  account: '500000',
                  employeeId: 'E7',
                  employeeName: 'State Leftover',
                  expenseId: 90,
                  expenses: 70,
                  expenseSfn: '220',
                  financialDepartment: 'D1',
                  fte: 0.07,
                  fteSfn: '243',
                  fund: '13U02',
                  orgR: 'AAAA',
                  project: null,
                  proratedProjectCount: null,
                  reason: 'NoFteLine',
                  source: 'UCPath',
                },
              ],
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
        envelope([{ employeeId: 'E1', employeeName: 'PI One', fte: 1.3 }])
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
            fteSfn: '241',
            orgR: 'AAAA',
            sfnLabel: 'Grants',
          },
        ])
      )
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

// The label and value pairs shown under an SFN tab's heading.
function summaryFigures(heading: HTMLElement) {
  const terms = within(heading.parentElement!).getAllByRole('term');
  return terms.map((term) => [term.textContent, term.nextElementSibling?.textContent]);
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
      expect(screen.getByRole('heading', { name: '201 Hatch' })).toBeInTheDocument();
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
      const leftovers = within(
        screen.getByRole('heading', { name: 'Not associated' }).closest('section')!
      );
      expect(leftovers.getByRole('columnheader', { name: 'Fund SFN' })).toBeInTheDocument();
      expect(leftovers.getByRole('columnheader', { name: 'Job SFN' })).toBeInTheDocument();
      expect(leftovers.getByRole('columnheader', { name: 'Account' })).toBeInTheDocument();
      expect(leftovers.queryByRole('columnheader', { name: 'SFN' })).not.toBeInTheDocument();
      expect(leftovers.getByRole('cell', { name: '243' })).toBeInTheDocument();
      expect(leftovers.getByRole('cell', { name: '500000' })).toBeInTheDocument();

      await user.click(screen.getByRole('tab', { name: 'FTE over 1.1' }));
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
      expect(
        screen.getByRole('heading', {
          name: 'Included totals by OrgR, department, fund SFN and job SFN',
        })
      ).toBeInTheDocument();
      expect(screen.getByRole('columnheader', { name: 'Fund SFN' })).toBeInTheDocument();
      expect(screen.getByRole('columnheader', { name: 'Fund SFN label' })).toBeInTheDocument();
      expect(screen.getByRole('columnheader', { name: 'Job SFN' })).toBeInTheDocument();
      expect(screen.getByRole('cell', { name: '241' })).toBeInTheDocument();


      // Job codes are classified in Data Classification now; the report tab is gone.
      expect(screen.queryByRole('tab', { name: 'Unmatched job codes' })).not.toBeInTheDocument();
      expect(screen.getAllByRole('tab').at(-1)).toHaveTextContent('Pre-association totals');
    } finally {
      cleanup();
    }
  });

  it('shows blank cells for a row from a build without account', async () => {
    mockApi({ hasBuild: true });
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await user.click(await screen.findByRole('tab', { name: '204' }));
      expect(await screen.findByText('AE-S')).toBeInTheDocument();
      const leftovers = screen.getByRole('heading', { name: 'Not associated' }).closest('section')!;
      expect(within(leftovers).getByRole('columnheader', { name: 'Account' })).toBeInTheDocument();
      expect(leftovers).not.toHaveTextContent('null');
      expect(leftovers).not.toHaveTextContent('undefined');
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

  it('shows pro-rated amounts and flags leftovers with no match on the 201 tab', async () => {
    mockApi({ hasBuild: true });
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      const heading = await screen.findByRole('heading', { name: '201 Hatch' });
      expect(summaryFigures(heading)).toEqual([
        ['By PI', '$660.00'],
        ['Pro-rated', '$81.00'],
        ['Total', '$741.00'],
        ['Total FTE', '0.660'],
        ['Projects', '3'],
      ]);
      // Both tables have FTE and Pro-rated headers, so scope to each section.
      const byPi = within(screen.getByRole('heading', { name: 'By PI' }).closest('section')!);
      for (const name of ['By PI', 'Pro-rated', 'Total', 'FTE', 'Pro-rated FTE', 'Total FTE']) {
        expect(byPi.getByRole('columnheader', { name })).toBeInTheDocument();
      }
      expect(byPi.getByRole('cell', { name: '$681.00' })).toBeInTheDocument();

      const leftovers = within(screen.getByRole('heading', { name: 'Not associated by PI' }).closest('section')!);
      expect(leftovers.getByRole('columnheader', { name: 'Pro-rated' })).toBeInTheDocument();
      expect(leftovers.getByText('2 projects')).toBeInTheDocument();
      const orphan = leftovers.getByText('Hatch Orphan').closest('tr')!;
      expect(within(orphan).getByText('No match')).toBeInTheDocument();
      expect(orphan).toHaveClass('bg-warning/20');
      expect(leftovers.getByText('Hatch Leftover').closest('tr')).not.toHaveClass('bg-warning/20');

      // 205 is never pro-rated, so its tab keeps the plain layout.
      await user.click(screen.getByRole('tab', { name: '205' }));
      const heading205 = await screen.findByRole('heading', { name: '205' });
      expect(summaryFigures(heading205).map(([label]) => label)).toEqual(['Expenses', 'FTE', 'Projects']);
      expect(screen.getByRole('heading', { name: 'Not associated' })).toBeInTheDocument();
      expect(screen.queryByRole('columnheader', { name: 'Pro-rated' })).not.toBeInTheDocument();
      expect(screen.queryByText('No match')).not.toBeInTheDocument();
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
      proratedExpenses: 0,
      proratedFte: 0,
      totalExpenses: 10,
      totalFte: 0.01,
    }));
    server.use(
      http.get('/api/autoassociations/rule-20x', () =>
        HttpResponse.json(
          envelope({
            sfns: [
              {
                expenses: 260,
                fte: 0.26,
                label: 'Hatch',
                pis: hatchPis,
                projectCount: 26,
                proratedExpenses: 0,
                proratedFte: 0,
                sfn: '201',
                totalExpenses: 260,
                totalFte: 0.26,
              },
              {
                expenses: 220,
                fte: 0.22,
                label: 'Multi-State',
                pis: [
                  {
                    employeeId: 'E2',
                    employeeName: 'PI Two',
                    expenses: 220,
                    fte: 0.2,
                    projectCount: 1,
                    proratedExpenses: 0,
                    proratedFte: 0,
                    totalExpenses: 220,
                    totalFte: 0.2,
                  },
                ],
                projectCount: 1,
                proratedExpenses: 0,
                proratedFte: 0,
                sfn: '202',
                totalExpenses: 220,
                totalFte: 0.22,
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

  it('shows when the build ran and a rebuild button', async () => {
    mockApi({ hasBuild: true });
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      expect(
        await screen.findByRole('button', { name: 'Rebuild auto-associations' })
      ).toBeEnabled();
      expect(
        screen.getByText(`Built ${new Date(build.builtAt).toLocaleString()}`)
      ).toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('has no rebuild button once the stage is complete', async () => {
    mockApi({ complete: true, hasBuild: true });
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      expect(
        await screen.findByText(`Built ${new Date(build.builtAt).toLocaleString()}`)
      ).toBeInTheDocument();
      expect(
        screen.queryByRole('button', { name: 'Rebuild auto-associations' })
      ).not.toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('has no rebuild button before the first build', async () => {
    mockApi({ hasBuild: false });
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await screen.findByText(/Auto-associations have not run yet/);
      expect(
        screen.queryByRole('button', { name: 'Rebuild auto-associations' })
      ).not.toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('rebuilds after confirmation and reloads the reports', async () => {
    mockApi({ hasBuild: true });
    let buildRequests = 0;
    let reportRequests = 0;
    let rebuildRequests = 0;
    // Holds the rebuild request open until the test lets it finish.
    const rebuildRequest = deferred();
    const rebuilt = { ...build, buildId: 2, builtAt: '2026-11-17T22:05:00Z' };
    server.use(
      http.get('/api/autoassociations/build', () => {
        buildRequests += 1;
        return HttpResponse.json(envelope(rebuildRequests > 0 ? rebuilt : build));
      }),
      http.get('/api/autoassociations/rule-20x', () => {
        reportRequests += 1;
        return HttpResponse.json(envelope({ sfns: [], unassociated: [] }));
      }),
      http.post('/api/autoassociations/rebuild', async () => {
        rebuildRequests += 1;
        await rebuildRequest.promise;
        return HttpResponse.json(envelope(rebuilt));
      })
    );
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      const rebuild = await screen.findByRole('button', { name: 'Rebuild auto-associations' });
      await waitFor(() => expect(reportRequests).toBe(1));
      expect(buildRequests).toBe(1);

      // Cancel leaves everything as it was.
      await user.click(rebuild);
      expect(
        screen.getByText('This replaces the current auto-associations with a fresh run.')
      ).toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: 'Cancel' }));
      expect(rebuildRequests).toBe(0);

      await user.click(rebuild);
      await user.click(screen.getByRole('button', { name: 'Rebuild' }));

      const running = await screen.findByRole('button', { name: 'Rebuilding...' });
      expect(running).toBeDisabled();
      expect(rebuildRequests).toBe(1);
      // The previous build would let the stage complete before the new one is seen.
      const continueButton = screen.getByRole('button', { name: 'Confirm and write to Associations app' });
      expect(continueButton).toBeDisabled();

      rebuildRequest.resolve();

      await waitFor(() => {
        expect(buildRequests).toBe(2);
        expect(reportRequests).toBe(2);
      });
      expect(
        await screen.findByText(`Built ${new Date(rebuilt.builtAt).toLocaleString()}`)
      ).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Rebuild auto-associations' })).toBeEnabled();
      expect(continueButton).toBeEnabled();
      expect(rebuildRequests).toBe(1);
    } finally {
      rebuildRequest.resolve();
      cleanup();
    }
  });

  it('reads a report again when its first read was still running as the rebuild finished', async () => {
    mockApi({ hasBuild: true });
    let reportRequests = 0;
    // Holds the first report read open, as a slow read of the previous build.
    const firstReport = deferred();
    const rebuilt = { ...build, buildId: 2, builtAt: '2026-11-17T22:05:00Z' };
    server.use(
      http.get('/api/autoassociations/rule-20x', async () => {
        reportRequests += 1;
        if (reportRequests === 1) {
          await firstReport.promise;
        }
        return HttpResponse.json(envelope({ sfns: [], unassociated: [] }));
      }),
      http.post('/api/autoassociations/rebuild', () => HttpResponse.json(envelope(rebuilt)))
    );
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await user.click(await screen.findByRole('button', { name: 'Rebuild auto-associations' }));
      await waitFor(() => expect(reportRequests).toBe(1));
      await user.click(screen.getByRole('button', { name: 'Rebuild' }));

      // The read that started before the rebuild cannot stand in for the reload.
      await waitFor(() => expect(reportRequests).toBe(2));
    } finally {
      firstReport.resolve();
      cleanup();
    }
  });

  it('disables Rebuild while the stage is being completed', async () => {
    mockApi({ hasBuild: true });
    // Holds the completion request open until the test lets it finish.
    const completeRequest = deferred();
    server.use(
      http.put('/api/workflow/stages/auto-associations', async () => {
        await completeRequest.promise;
        return HttpResponse.text('The workflow stage cannot be updated in its current state.', { status: 400 });
      })
    );
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      const rebuild = await screen.findByRole('button', { name: 'Rebuild auto-associations' });
      await user.click(screen.getByRole('button', { name: 'Confirm and write to Associations app' }));

      await screen.findByRole('button', { name: 'Writing to Associations app...' });
      expect(rebuild).toBeDisabled();

      completeRequest.resolve();
      await waitFor(() => expect(rebuild).toBeEnabled());
    } finally {
      completeRequest.resolve();
      cleanup();
    }
  });

  it('shows the server message when a rebuild is rejected and keeps the reports', async () => {
    mockApi({ hasBuild: true });
    server.use(
      http.post('/api/autoassociations/rebuild', () =>
        HttpResponse.text(
          'Projects is empty; run the Data Import before building auto-associations.',
          { status: 409 }
        )
      )
    );
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/auto-associations' });

    try {
      await user.click(await screen.findByRole('button', { name: 'Rebuild auto-associations' }));
      await user.click(screen.getByRole('button', { name: 'Rebuild' }));

      const alerts = await screen.findAllByRole('alert');
      expect(
        alerts.some((el) =>
          el.textContent?.includes(
            'Projects is empty; run the Data Import before building auto-associations.'
          )
        )
      ).toBe(true);
      // The previous build and its reports are still there.
      expect(screen.getByRole('tab', { name: '201' })).toBeInTheDocument();
      expect(await screen.findByText('PI One')).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Rebuild auto-associations' })).toBeEnabled();
      expect(
        screen.getByText(`Built ${new Date(build.builtAt).toLocaleString()}`)
      ).toBeInTheDocument();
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
