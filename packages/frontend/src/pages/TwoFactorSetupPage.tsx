import { useState, useEffect } from 'react';
import { fetchApi } from '../api/http';
import styles from './TwoFactorSetupPage.module.css';

interface TwoFactorStatus {
  enabled: boolean;
  totpConfigured: boolean;
  smsConfigured: boolean;
  recoveryCodesRemaining: number;
}

interface TotpSetupResponse {
  secret: string;
  qrUri: string;
}

type SetupStep = 'idle' | 'qr' | 'verify' | 'success';

export default function TwoFactorSetupPage() {
  const [status, setStatus] = useState<TwoFactorStatus | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');

  // TOTP setup flow
  const [setupStep, setSetupStep] = useState<SetupStep>('idle');
  const [totpData, setTotpData] = useState<TotpSetupResponse | null>(null);
  const [verifyCode, setVerifyCode] = useState('');
  const [verifying, setVerifying] = useState(false);

  // Recovery codes
  const [recoveryCodes, setRecoveryCodes] = useState<string[]>([]);
  const [showRecoveryCodes, setShowRecoveryCodes] = useState(false);
  const [regenerating, setRegenerating] = useState(false);

  // Confirmations
  const [confirmDisable, setConfirmDisable] = useState(false);
  const [confirmRegenerate, setConfirmRegenerate] = useState(false);
  const [disabling, setDisabling] = useState(false);

  useEffect(() => {
    loadStatus();
  }, []);

  const loadStatus = async () => {
    setLoading(true);
    setError('');
    try {
      const data = await fetchApi<TwoFactorStatus>('/api/v1/auth/2fa/status');
      setStatus(data);
    } catch (err: any) {
      setError(err.message || 'Failed to load 2FA status');
    } finally {
      setLoading(false);
    }
  };

  const startTotpSetup = async () => {
    setError('');
    try {
      const data = await fetchApi<TotpSetupResponse>('/api/v1/auth/2fa/totp/setup', {
        method: 'POST',
      });
      setTotpData(data);
      setSetupStep('qr');
    } catch (err: any) {
      setError(err.message || 'Failed to start TOTP setup');
    }
  };

  const verifyTotp = async () => {
    if (!verifyCode.trim()) return;
    setVerifying(true);
    setError('');
    try {
      const result = await fetchApi<{ success: boolean }>('/api/v1/auth/2fa/totp/verify', {
        method: 'POST',
        body: JSON.stringify({ code: verifyCode.trim() }),
      });
      if (result.success) {
        setSetupStep('success');
        // Regenerate recovery codes on first setup
        const codesResult = await fetchApi<{ codes: string[] }>('/api/v1/auth/2fa/recovery-codes/regenerate', {
          method: 'POST',
        });
        setRecoveryCodes(codesResult.codes);
        setShowRecoveryCodes(true);
        await loadStatus();
      } else {
        setError('Invalid verification code. Please try again.');
      }
    } catch (err: any) {
      setError(err.message || 'Verification failed');
    } finally {
      setVerifying(false);
    }
  };

  const disable2FA = async () => {
    setDisabling(true);
    setError('');
    try {
      await fetchApi<{ success: boolean }>('/api/v1/auth/2fa/disable', {
        method: 'POST',
      });
      setConfirmDisable(false);
      setSetupStep('idle');
      setTotpData(null);
      setRecoveryCodes([]);
      setShowRecoveryCodes(false);
      await loadStatus();
    } catch (err: any) {
      setError(err.message || 'Failed to disable 2FA');
    } finally {
      setDisabling(false);
    }
  };

  const regenerateRecoveryCodes = async () => {
    setRegenerating(true);
    setError('');
    try {
      const result = await fetchApi<{ codes: string[] }>('/api/v1/auth/2fa/recovery-codes/regenerate', {
        method: 'POST',
      });
      setRecoveryCodes(result.codes);
      setShowRecoveryCodes(true);
      setConfirmRegenerate(false);
      await loadStatus();
    } catch (err: any) {
      setError(err.message || 'Failed to regenerate recovery codes');
    } finally {
      setRegenerating(false);
    }
  };

  const copyRecoveryCodes = async () => {
    try {
      await navigator.clipboard.writeText(recoveryCodes.join('\n'));
    } catch {
      // Fallback for older browsers
      const textarea = document.createElement('textarea');
      textarea.value = recoveryCodes.join('\n');
      document.body.appendChild(textarea);
      textarea.select();
      document.execCommand('copy');
      document.body.removeChild(textarea);
    }
  };

  if (loading) {
    return (
      <div className={styles.container}>
        <h1 className={styles.title}>Two-Factor Authentication</h1>
        <p className={styles.loading}>Loading...</p>
      </div>
    );
  }

  return (
    <div className={styles.container}>
      <h1 className={styles.title}>Two-Factor Authentication</h1>

      {error && <div className={styles.errorBanner} role="alert">{error}</div>}

      {/* Status Section */}
      {status && (
        <div className={styles.section}>
          <h2 className={styles.sectionTitle}>Status</h2>
          <div className={styles.statusGrid}>
            <div className={styles.statusItem}>
              <span className={styles.statusLabel}>2FA</span>
              <span className={`${styles.statusValue} ${status.enabled ? styles.statusEnabled : styles.statusDisabled}`}>
                {status.enabled ? '✓ Enabled' : '✗ Disabled'}
              </span>
            </div>
            <div className={styles.statusItem}>
              <span className={styles.statusLabel}>Authenticator App (TOTP)</span>
              <span className={`${styles.statusValue} ${status.totpConfigured ? styles.statusEnabled : styles.statusDisabled}`}>
                {status.totpConfigured ? '✓ Configured' : '✗ Not configured'}
              </span>
            </div>
            <div className={styles.statusItem}>
              <span className={styles.statusLabel}>SMS</span>
              <span className={`${styles.statusValue} ${status.smsConfigured ? styles.statusEnabled : styles.statusDisabled}`}>
                {status.smsConfigured ? '✓ Configured' : '✗ Not configured'}
              </span>
            </div>
            <div className={styles.statusItem}>
              <span className={styles.statusLabel}>Recovery Codes</span>
              <span className={styles.statusValue}>
                {status.recoveryCodesRemaining} remaining
              </span>
            </div>
          </div>
        </div>
      )}

      {/* TOTP Setup Flow */}
      {setupStep === 'idle' && !status?.totpConfigured && (
        <div className={styles.section}>
          <h2 className={styles.sectionTitle}>Set Up Authenticator App</h2>
          <p className={styles.description}>
            Use an authenticator app like Google Authenticator, Authy, or 1Password to generate verification codes.
          </p>
          <button className={styles.primaryBtn} onClick={startTotpSetup}>
            Set Up Authenticator
          </button>
        </div>
      )}

      {setupStep === 'qr' && totpData && (
        <div className={styles.section}>
          <h2 className={styles.sectionTitle}>Scan QR Code</h2>
          <p className={styles.description}>
            Scan the QR code below with your authenticator app, or manually enter the secret key.
          </p>
          <div className={styles.qrContainer}>
            <img
              src={`https://api.qrserver.com/v1/create-qr-code/?size=200x200&data=${encodeURIComponent(totpData.qrUri)}`}
              alt="TOTP QR Code"
              className={styles.qrImage}
              width={200}
              height={200}
            />
          </div>
          <div className={styles.secretContainer}>
            <label className={styles.label}>Manual entry key:</label>
            <code className={styles.secretCode}>{totpData.secret}</code>
          </div>
          <button className={styles.primaryBtn} onClick={() => setSetupStep('verify')}>
            Continue
          </button>
        </div>
      )}

      {setupStep === 'verify' && (
        <div className={styles.section}>
          <h2 className={styles.sectionTitle}>Verify Code</h2>
          <p className={styles.description}>
            Enter the 6-digit code from your authenticator app to verify the setup.
          </p>
          <div className={styles.verifyForm}>
            <input
              type="text"
              className={styles.codeInput}
              value={verifyCode}
              onChange={e => setVerifyCode(e.target.value.replace(/[^0-9]/g, '').slice(0, 6))}
              placeholder="000000"
              maxLength={6}
              autoComplete="one-time-code"
              inputMode="numeric"
              aria-label="Verification code"
            />
            <button
              className={styles.primaryBtn}
              onClick={verifyTotp}
              disabled={verifyCode.length !== 6 || verifying}
            >
              {verifying ? 'Verifying...' : 'Verify'}
            </button>
          </div>
          <button className={styles.linkBtn} onClick={() => setSetupStep('qr')}>
            ← Back to QR code
          </button>
        </div>
      )}

      {setupStep === 'success' && (
        <div className={styles.section}>
          <div className={styles.successBanner} role="status">
            ✓ Two-factor authentication has been enabled successfully.
          </div>
        </div>
      )}

      {/* Recovery Codes */}
      {showRecoveryCodes && recoveryCodes.length > 0 && (
        <div className={styles.section}>
          <h2 className={styles.sectionTitle}>Recovery Codes</h2>
          <div className={styles.warningBanner} role="alert">
            ⚠ Save these recovery codes in a safe place. Each code can only be used once. If you lose access to your authenticator app, you can use these codes to sign in.
          </div>
          <div className={styles.codesGrid} aria-label="Recovery codes">
            {recoveryCodes.map((code, i) => (
              <code key={i} className={styles.codeItem}>{code}</code>
            ))}
          </div>
          <button className={styles.secondaryBtn} onClick={copyRecoveryCodes}>
            Copy All Codes
          </button>
        </div>
      )}

      {/* Actions for already-configured 2FA */}
      {status?.enabled && (
        <div className={styles.section}>
          <h2 className={styles.sectionTitle}>Manage</h2>
          <div className={styles.actions}>
            {/* Regenerate Recovery Codes */}
            {!confirmRegenerate ? (
              <button
                className={styles.secondaryBtn}
                onClick={() => setConfirmRegenerate(true)}
              >
                Regenerate Recovery Codes
              </button>
            ) : (
              <div className={styles.confirmBox}>
                <p className={styles.confirmText}>
                  This will invalidate all existing recovery codes. Are you sure?
                </p>
                <div className={styles.confirmActions}>
                  <button
                    className={styles.dangerBtn}
                    onClick={regenerateRecoveryCodes}
                    disabled={regenerating}
                  >
                    {regenerating ? 'Regenerating...' : 'Yes, Regenerate'}
                  </button>
                  <button
                    className={styles.secondaryBtn}
                    onClick={() => setConfirmRegenerate(false)}
                  >
                    Cancel
                  </button>
                </div>
              </div>
            )}

            {/* Disable 2FA */}
            {!confirmDisable ? (
              <button
                className={styles.dangerBtn}
                onClick={() => setConfirmDisable(true)}
              >
                Disable Two-Factor Authentication
              </button>
            ) : (
              <div className={styles.confirmBox}>
                <p className={styles.confirmText}>
                  Disabling 2FA will make your account less secure. Are you sure?
                </p>
                <div className={styles.confirmActions}>
                  <button
                    className={styles.dangerBtn}
                    onClick={disable2FA}
                    disabled={disabling}
                  >
                    {disabling ? 'Disabling...' : 'Yes, Disable 2FA'}
                  </button>
                  <button
                    className={styles.secondaryBtn}
                    onClick={() => setConfirmDisable(false)}
                  >
                    Cancel
                  </button>
                </div>
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
}
