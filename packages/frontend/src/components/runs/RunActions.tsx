import React, { useState } from 'react';
import Button from '../common/Button';
import { cancelRun } from '../../api/client';
import styles from './RunActions.module.css';

interface RunActionsProps {
  runId: string;
  currentStage: string;
  onAction?: () => void;
}

const RunActions: React.FC<RunActionsProps> = ({ runId, currentStage, onAction }) => {
  const [loading, setLoading] = useState<string | null>(null);

  const needsConfirmation = currentStage === 'Needs Confirmation' || currentStage === 'Plan Finished';
  const isActive = currentStage === 'Planning' || currentStage === 'Applying';

  const handleAction = async (action: string) => {
    setLoading(action);
    try {
      if (action === 'cancel') {
        await cancelRun(runId);
      }
      // confirm & discard would call their respective API endpoints
      onAction?.();
    } catch {
      // error handling via toast in parent
    } finally {
      setLoading(null);
    }
  };

  if (!needsConfirmation && !isActive) return null;

  return (
    <div className={styles.actions}>
      {needsConfirmation && (
        <>
          <Button
            variant="primary"
            loading={loading === 'confirm'}
            disabled={loading !== null}
            onClick={() => handleAction('confirm')}
          >
            Confirm &amp; Apply
          </Button>
          <Button
            variant="danger"
            loading={loading === 'discard'}
            disabled={loading !== null}
            onClick={() => handleAction('discard')}
          >
            Discard Run
          </Button>
        </>
      )}
      {isActive && (
        <Button
          variant="danger"
          loading={loading === 'cancel'}
          disabled={loading !== null}
          onClick={() => handleAction('cancel')}
        >
          Cancel Run
        </Button>
      )}
    </div>
  );
};

export default RunActions;
