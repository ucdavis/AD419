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
  'auto-associations': 'Complete',
  'data-classification': 'Complete',
  'data-import': 'Complete',
  'expense-review': 'Complete',
  'manual-associations': 'Complete',
  'orgr-review': 'Complete',
  'project-identification': 'Complete',
} as const;

const pull = {
  associationFteTotal: 1100.1234,
  associationRows: 5102,
  associationTotal: 98_765_432.1,
  byName: 'Shannon Taylor',
  expenseFteTotal: 1234.5678,
  expenseRows: 40_449,
  expenseTotal: 123_456_789.12,
  fiscalYear: 2026,
  pulledAt: '2026-12-17T22:14:00Z',
  under100AssociationRows: 61,
  under100ProjectCount: 12,
  under100Total: 612.34,
  writeCompletedAt: '2026-12-16T23:02:00Z',
};

// toLocaleString can put a narrow no-break space before AM or PM; Testing
// Library collapses whitespace in the page but not in the expected text.
const local = (value: string) => new Date(value).toLocaleString().replaceAll(/\s+/g, ' ');

function mockApi(latest: typeof pull | null) {
  let snapshot = createWorkflowSnapshot({ ...completedUpstream, 'post-association-review': 'InProgress' });
  server.use(
    http.get('/api/user/me', () => HttpResponse.json(mockUser)),
    http.get('/api/workflow/snapshot', () => HttpResponse.json(snapshot)),
    http.get('/api/associationsapp/pull', () =>
      latest === null ? new HttpResponse(null, { status: 204 }) : HttpResponse.json(latest)
    ),
    // Final Reports reads its report once the stage continues there.
    http.get('/api/finalreports', () => new HttpResponse(null, { status: 204 })),
    http.put('/api/workflow/stages/post-association-review', () => {
      snapshot = createWorkflowSnapshot({
        ...completedUpstream,
        'final-reports': 'InProgress',
        'post-association-review': 'Complete',
      });
      return HttpResponse.json(snapshot);
    })
  );
}

describe('Post-Association Review stage', () => {
  it('shows what was pulled from AD419 Next', async () => {
    mockApi(pull);
    const { cleanup } = renderRoute({ initialPath: '/workflow/post-association-review' });

    try {
      expect(await screen.findByText('Pulled from AD419 Next')).toBeInTheDocument();
      // The title shows before the pull has loaded.
      expect(
        await screen.findByText(`${local(pull.pulledAt)} by Shannon Taylor, fiscal year 2026`)
      ).toBeInTheDocument();
      const expenses = screen.getByRole('row', { name: /Expenses/ });
      expect(expenses).toHaveTextContent('40,449');
      expect(expenses).toHaveTextContent('$123,456,789.12');
      expect(expenses).toHaveTextContent('1234.568');
      const associations = screen.getByRole('row', { name: /^Associations/ });
      expect(associations).toHaveTextContent('5,102');
      expect(associations).toHaveTextContent('$98,765,432.10');
      expect(screen.getByRole('row', { name: /Under \$100/ })).toHaveTextContent(
        '12 projects, 61 associations, $612.34'
      );
      expect(
        screen.getByText(
          `Matches the write of ${local(pull.writeCompletedAt)}. Every expense is associated except what the dean’s office left unassociated, which Final Reports prorates.`
        )
      ).toBeInTheDocument();
    } finally {
      cleanup();
    }
  });

  it('says nothing has been pulled yet', async () => {
    mockApi(null);
    const { cleanup } = renderRoute({ initialPath: '/workflow/post-association-review' });

    try {
      expect(
        await screen.findByText(
          'Nothing has been pulled from AD419 Next yet. Completing Manual Associations pulls it.'
        )
      ).toBeInTheDocument();
      // The final report is built from the pull, so there is nothing to
      // continue with.
      expect(screen.getByRole('button', { name: 'Continue to Final Reports' })).toBeDisabled();
    } finally {
      cleanup();
    }
  });

  it('continues to Final Reports', async () => {
    mockApi(pull);
    const user = userEvent.setup();
    const { cleanup, router } = renderRoute({ initialPath: '/workflow/post-association-review' });

    try {
      await user.click(await screen.findByRole('button', { name: 'Continue to Final Reports' }));
      await waitFor(() => expect(router.state.location.pathname).toBe('/workflow/final-reports'));
    } finally {
      cleanup();
    }
  });
});
