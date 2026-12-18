import { ConfirmationDialog } from '@/shared/ConfirmationDialog.tsx';

// Shown before any write to the Associations app that would wipe manual
// associations made there. `count` is null when the dialog is closed.
export function DiscardManualAssociationsDialog({
  confirmLabel = 'Discard and write',
  count,
  note,
  onCancel,
  onConfirm,
}: {
  confirmLabel?: string;
  count: number | null;
  // What else confirming does, shown under the message.
  note?: string;
  onCancel: () => void;
  onConfirm: () => void;
}) {
  const hasManual = count !== null && count > 0;

  return (
    <ConfirmationDialog
      confirmClassName={hasManual ? 'btn-error' : 'btn-primary'}
      confirmLabel={confirmLabel}
      onCancel={onCancel}
      onConfirm={onConfirm}
      open={count !== null}
      title={hasManual ? 'Discard manual associations?' : 'Reset to auto-associations?'}
    >
      {hasManual ? (
        <p>
          This will permanently remove {count.toLocaleString()} manual{' '}
          {count === 1 ? 'association' : 'associations'} made in AD419 Next. This
          cannot be undone.
        </p>
      ) : (
        <p>This rewrites the Associations app from the current auto-associations.</p>
      )}
      {note ? <p className="mt-2">{note}</p> : null}
    </ConfirmationDialog>
  );
}
