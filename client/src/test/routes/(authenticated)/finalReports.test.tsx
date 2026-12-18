import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { screen, waitFor, within } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import type { FinalReport } from '@/queries/finalReports.ts';
import { createWorkflowSnapshot, server } from '@/test/mswUtils.ts';
import { renderRoute } from '@/test/routerUtils.tsx';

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
  'manual-associations': 'Complete',
  'orgr-review': 'Complete',
  'post-association-review': 'Complete',
  'project-identification': 'Complete',
} as const;

const report: FinalReport = {
  clamped: [
    {
      accessionNumber: '1000002',
      kind: 'Expenses',
      projectNumber: 'CA-D-ABC-0002-CG',
      sfn: '221',
      value: -80,
    },
  ],
  columns: [
    { key: 'Expenses:201', kind: 'Expenses', label: 'Hatch Funds', sfn: '201' },
    {
      key: 'Expenses:220',
      kind: 'Expenses',
      label: 'State Appropriations',
      sfn: '220',
    },
    {
      key: 'Expenses:221',
      kind: 'Expenses',
      label: 'Self-Generated Funds',
      sfn: '221',
    },
    {
      key: 'Expenses:22F',
      kind: 'Expenses',
      label: 'Field Station',
      sfn: '22F',
    },
    { key: 'Fte:241', kind: 'Fte', label: 'Scientist', sfn: '241' },
  ],
  credits: [
    {
      accessionNumber: '1000001',
      is204: false,
      projectDirector: 'Smith, A',
      projectNumber: 'CA-D-ABC-0001-H',
      totalExpenses: -40,
      totalFte: 0,
      values: { 'Expenses:201': -40 },
    },
  ],
  final: [
    {
      accessionNumber: '1000001',
      is204: false,
      projectDirector: 'Smith, A',
      projectNumber: 'CA-D-ABC-0001-H',
      totalExpenses: 2857,
      totalFte: 0.7,
      values: {
        'Expenses:201': 1000,
        'Expenses:220': 357,
        'Expenses:22F': 1500,
        'Fte:241': 0.7,
      },
    },
    {
      accessionNumber: '1000002',
      is204: true,
      projectDirector: 'Jones, B',
      projectNumber: 'CA-D-ABC-0002-CG',
      totalExpenses: 143,
      totalFte: 0,
      values: { 'Expenses:220': 143 },
    },
  ],
  initial: [
    {
      accessionNumber: '1000001',
      is204: false,
      projectDirector: 'Smith, A',
      projectNumber: 'CA-D-ABC-0001-H',
      totalExpenses: 1300.25,
      totalFte: 0.6,
      values: { 'Expenses:201': 1000, 'Expenses:220': 300.25, 'Fte:241': 0.6 },
    },
  ],
  netCredits: [
    {
      kind: 'Expenses',
      label: 'Multi-State Research Funds',
      net: -70,
      orgR: 'AARE',
      projects: 2,
      sfn: '202',
    },
  ],
  pools: [
    {
      allocated: 80,
      basis: 420,
      kind: 'Expenses',
      label: 'State Appropriations',
      pool: 80,
      sfn: '220',
    },
    {
      allocated: 0,
      basis: 0,
      kind: 'Expenses',
      label: '',
      pool: 25,
      sfn: '209',
    },
  ],
  proration: [
    {
      accessionNumber: '1000001',
      is204: false,
      projectDirector: 'Smith, A',
      projectNumber: 'CA-D-ABC-0001-H',
      totalExpenses: 57.14,
      totalFte: 0,
      values: { 'Expenses:220': 57.142_857 },
    },
  ],
  pulledAt: '2026-12-17T22:14:00Z',
  unplaced: [],
};

function mockApi(latest: FinalReport | null) {
  let snapshot = createWorkflowSnapshot({
    ...completedUpstream,
    'final-reports': 'InProgress',
  });
  const updates: unknown[] = [];
  server.use(
    http.get('/api/user/me', () => HttpResponse.json(mockUser)),
    http.get('/api/workflow/snapshot', () => HttpResponse.json(snapshot)),
    http.get('/api/finalreports', () =>
      latest === null
        ? new HttpResponse(null, { status: 204 })
        : HttpResponse.json(latest)
    ),
    http.put('/api/workflow/stages/final-reports', async ({ request }) => {
      updates.push(await request.json());
      snapshot = createWorkflowSnapshot({
        ...completedUpstream,
        'final-reports': 'Complete',
      });
      return HttpResponse.json(snapshot);
    })
  );
  return updates;
}

describe('Final Reports stage', () => {
  it('shows the initial amounts by SFN first', async () => {
    mockApi(report);
    const { cleanup } = renderRoute({ initialPath: '/workflow/final-reports' });

    try {
      expect(
        await screen.findByRole('tab', {
          name: 'Initial by SFN',
          selected: true,
        })
      ).toBeInTheDocument();
      expect(screen.getAllByRole('tab').map((tab) => tab.textContent)).toEqual([
        'Initial by SFN',
        'Credits (1)',
        'Dean’s office proration',
        'Below 0 (1)',
        'Final reports',
      ]);
      const row = screen.getByRole('row', { name: /CA-D-ABC-0001-H/ });
      expect(row).toHaveTextContent('$1,000.00');
      expect(row).toHaveTextContent('$300.25');
      expect(row).toHaveTextContent('0.600');
      // Only the SFNs this tab has values in get a column.
      expect(
        screen.queryByRole('columnheader', { name: '22F' })
      ).not.toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('shows the dean’s office pools and flags one no project could take', async () => {
    mockApi(report);
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/final-reports' });

    try {
      await user.click(
        await screen.findByRole('tab', { name: 'Dean’s office proration' })
      );
      expect(screen.getByRole('alert')).toHaveTextContent(
        'One dean’s office pool has no project with an amount in the same SFN, so it is not in the final report: 209 $25.00.'
      );
      const share = screen.getAllByRole('row', { name: /CA-D-ABC-0001-H/ })[0];
      expect(share).toHaveTextContent('$57.14');
    } finally {
      cleanup();
    }
  });

  it('shows the rounded final amounts with an export of that table', async () => {
    mockApi(report);
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/final-reports' });

    try {
      await user.click(
        await screen.findByRole('tab', { name: 'Final reports' })
      );
      // The export is the table on the page; there is no workbook download.
      expect(
        screen.queryByRole('button', { name: /Download/ })
      ).not.toBeInTheDocument();
      expect(
        screen.getByRole('button', { name: 'Export' })
      ).toBeInTheDocument();
      // The values below 0 have their own tab.
      expect(screen.queryByText(/below 0 and reported as 0/)).toBeNull();
      const finalRow = screen
        .getAllByRole('row', { name: /CA-D-ABC-0001-H/ })
        .at(-1)!;
      expect(within(finalRow).getByText('$1,500')).toBeInTheDocument();
      expect(within(finalRow).getAllByText('0.7')).not.toHaveLength(0);
    } finally {
      cleanup();
    }
  });

  it('shows the credit changes and warns about an OrgR with net credits', async () => {
    mockApi(report);
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/final-reports' });

    try {
      await user.click(await screen.findByRole('tab', { name: 'Credits (1)' }));
      expect(screen.getByRole('alert')).toHaveTextContent(
        'One OrgR has more credits than expenses in an SFN.'
      );
      const orgRRow = screen.getByRole('row', { name: /AARE/ });
      expect(orgRRow).toHaveTextContent('202');
      expect(orgRRow).toHaveTextContent('-$70.00');
      expect(
        screen.getByRole('row', { name: /CA-D-ABC-0001-H/ })
      ).toHaveTextContent('-$40.00');
    } finally {
      cleanup();
    }
  });

  it('lists the values below 0 on their own tab', async () => {
    mockApi(report);
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/final-reports' });

    try {
      await user.click(await screen.findByRole('tab', { name: 'Below 0 (1)' }));
      expect(screen.getByRole('alert')).toHaveTextContent(
        'One value is below 0 and reported as 0. Review them before submitting.'
      );
      const row = screen.getByRole('row', { name: /CA-D-ABC-0002-CG/ });
      expect(row).toHaveTextContent('221');
      expect(row).toHaveTextContent('-$80');
    } finally {
      cleanup();
    }
  });

  it('says nothing has been pulled yet and cannot complete', async () => {
    mockApi(null);
    const { cleanup } = renderRoute({ initialPath: '/workflow/final-reports' });

    try {
      expect(
        await screen.findByText(
          'Nothing has been pulled from AD419 Next yet. Completing Manual Associations pulls it.'
        )
      ).toBeInTheDocument();
      expect(
        screen.getByRole('button', { name: 'Complete Workflow' })
      ).toBeDisabled();
    } finally {
      cleanup();
    }
  });

  it('completes the workflow', async () => {
    const updates = mockApi(report);
    const user = userEvent.setup();
    const { cleanup } = renderRoute({ initialPath: '/workflow/final-reports' });

    try {
      await user.click(
        await screen.findByRole('button', { name: 'Complete Workflow' })
      );
      await waitFor(() => expect(updates).toHaveLength(1));
      await waitFor(() =>
        expect(
          screen.queryByRole('button', { name: 'Complete Workflow' })
        ).not.toBeInTheDocument()
      );
    } finally {
      cleanup();
    }
  });
});
