import React, { useState } from 'react';
import { useNavigate, useLocation } from 'react-router-dom';
import { login as apiLogin } from '../api/client';
import { fetchApi } from '../api/http';
import { getSsoStatus, ssoLoginUrl } from '../api/sso';
import { useAuth } from '../contexts/AuthContext';
import { useOrg } from '../contexts/OrgContext';
import Logo from '../components/common/Logo';
import styles from './LoginPage.module.css';

const API_BASE = (import.meta as any).env?.VITE_API_BASE_URL ?? 'http://localhost:5000';

type TwoFactorMethod = 'totp' | 'sms' | 'recovery';

const LoginPage: React.FC = () => {
  const navigate = useNavigate();
  const location = useLocation();
  const { login: authLogin } = useAuth();
  const { setOrganizations, setSelectedOrg } = useOrg();
  const [mode, setMode] = useState<'login' | 'create-org' | 'forgot' | 'reset'>('login');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [fullName, setFullName] = useState('');
  const [orgName, setOrgName] = useState('');
  const [orgSlug, setOrgSlug] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [resetToken, setResetToken] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');

  // SSO state
  const [showSso, setShowSso] = useState(false);
  const [ssoOrg, setSsoOrg] = useState('');
  const [ssoChecking, setSsoChecking] = useState(false);

  const handleSsoLogin = async (e: React.FormEvent) => {
    e.preventDefault();
    const slug = ssoOrg.trim().toLowerCase();
    if (!slug) { setError('Enter your organization identifier to continue.'); return; }
    setError(null);
    setSsoChecking(true);
    try {
      // Confirm an SSO provider is configured AND enabled for this org before redirecting
      // (Req 18.2, 19.2). Avoids bouncing the user to a dead-end when SSO is not set up.
      const status = await getSsoStatus(slug);
      if (!status.enabled) {
        setError('Single sign-on is not enabled for that organization. Check the identifier or sign in with email and password.');
        setSsoChecking(false);
        return;
      }
      // Initiates the SAML/OIDC login flow for the organization's configured provider.
      window.location.href = ssoLoginUrl(slug);
    } catch {
      setError('Could not verify single sign-on for that organization. Please try again.');
      setSsoChecking(false);
    }
  };

  // 2FA state
  const [showTwoFactor, setShowTwoFactor] = useState(false);
  const [twoFactorSessionToken, setTwoFactorSessionToken] = useState('');
  const [twoFactorMethods, setTwoFactorMethods] = useState<TwoFactorMethod[]>([]);
  const [selectedMethod, setSelectedMethod] = useState<TwoFactorMethod>('totp');
  const [twoFactorCode, setTwoFactorCode] = useState('');
  const [smsSent, setSmsSent] = useState(false);

  const handleForgotPassword = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null); setSuccess(null); setLoading(true);
    try {
      const res = await fetch(`${API_BASE}/api/v1/auth/forgot-password`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email }),
      });
      const data = await res.json();
      setSuccess(data.message ?? 'If an account exists, a reset link has been sent.');
      // In dev mode, auto-fill the token for testing
      if (data.resetToken) setResetToken(data.resetToken);
    } catch { setError('Failed to send reset request'); }
    setLoading(false);
  };

  const handleResetPassword = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null); setSuccess(null);
    if (newPassword !== confirmPassword) { setError('Passwords do not match'); return; }
    if (newPassword.length < 8) { setError('Password must be at least 8 characters'); return; }
    setLoading(true);
    try {
      const res = await fetch(`${API_BASE}/api/v1/auth/reset-password`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ token: resetToken, newPassword }),
      });
      const data = await res.json();
      if (!res.ok) { setError(data.error ?? 'Reset failed'); setLoading(false); return; }
      setSuccess(data.message ?? 'Password reset! You can now sign in.');
      setTimeout(() => { setMode('login'); setSuccess(null); setResetToken(''); setNewPassword(''); setConfirmPassword(''); }, 2000);
    } catch { setError('Failed to reset password'); }
    setLoading(false);
  };

  const completeLogin = (result: any) => {
    const orgs = result.organizations ?? [];
    const firstOrg = orgs[0];
    const slug = firstOrg?.slug ?? 'local';
    const authUser = { ...result.user, orgRole: firstOrg?.role ?? 'viewer' };
    authLogin(authUser, orgs);
    setOrganizations(orgs);
    setSelectedOrg(firstOrg?.id ?? '');
    sessionStorage.setItem('selected_org_slug', slug);
    const from = (location.state as any)?.from?.pathname || `/app/${slug}/workspaces`;
    navigate(from, { replace: true });
  };

  const handleLogin = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null); setLoading(true);
    try {
      const result = await apiLogin(email, password) as any;
      if (result.requiresTwoFactor) {
        setTwoFactorSessionToken(result.twoFactorSessionToken);
        setTwoFactorMethods(result.methods ?? ['totp']);
        setSelectedMethod(result.methods?.[0] ?? 'totp');
        setTwoFactorCode('');
        setSmsSent(false);
        setShowTwoFactor(true);
        setError(null);
      } else {
        completeLogin(result);
      }
    } catch (err: any) {
      setError(err?.message?.includes('401') ? 'Invalid email or password' : err?.message ?? 'Login failed');
    }
    setLoading(false);
  };

  const handleVerify2FA = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null); setLoading(true);
    try {
      const res = await fetch(`${API_BASE}/api/v1/auth/verify-2fa`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          sessionToken: twoFactorSessionToken,
          code: twoFactorCode,
          method: selectedMethod,
        }),
      });
      const data = await res.json();
      if (!res.ok) {
        setError(data.error ?? 'Verification failed');
        setLoading(false);
        return;
      }
      completeLogin(data);
    } catch (err: any) {
      setError(err?.message ?? 'Verification failed');
    }
    setLoading(false);
  };

  const handleSendSms = async () => {
    setError(null); setLoading(true);
    try {
      const res = await fetch(`${API_BASE}/api/v1/auth/send-2fa-sms`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ sessionToken: twoFactorSessionToken }),
      });
      if (!res.ok) {
        const data = await res.json();
        setError(data.error ?? 'Failed to send SMS code');
      } else {
        setSmsSent(true);
      }
    } catch {
      setError('Failed to send SMS code');
    }
    setLoading(false);
  };

  const handleBack2FA = () => {
    setShowTwoFactor(false);
    setTwoFactorCode('');
    setTwoFactorSessionToken('');
    setTwoFactorMethods([]);
    setSmsSent(false);
    setError(null);
  };

  const handleCreateOrg = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null); setLoading(true);
    try {
      // fetchApi sends credentials, so the session cookie set by the API is stored and the new
      // admin stays signed in (a plain fetch dropped the cookie and the next request bounced to /login).
      const data = await fetchApi<any>('/api/v1/auth/organizations', {
        method: 'POST',
        body: JSON.stringify({ orgName, slug: orgSlug, email, password, fullName }),
      });
      const org = data.organization;
      const orgs = [{ id: org.id, name: org.name, slug: org.slug, role: 'admin' }];
      const authUser = { ...data.user, orgRole: 'admin' };
      authLogin(authUser, orgs);
      setOrganizations(orgs);
      setSelectedOrg(org.id);
      sessionStorage.setItem('selected_org_slug', org.slug);
      const from = (location.state as any)?.from?.pathname || `/app/${org.slug}/workspaces`;
      navigate(from, { replace: true });
    } catch (err: any) {
      setError(String(err?.message ?? 'Failed to create organization').replace(/^API \d+: /, ''));
    }
    setLoading(false);
  };

  return (
    <div className={styles.page}>
      {/* Left branding panel */}
      <div className={styles.brandPanel}>
        <div className={styles.brandLogo}><Logo animate="draw" size={72} decorative /></div>
        <h1 className={styles.brandTitle}>
          Infrastructure<br />
          <span className={styles.brandAccent}>Automation Platform</span>
        </h1>
        <p className={styles.brandDesc}>
          Plan, validate, and deploy Terraform infrastructure with confidence.
          Built-in policy enforcement, team collaboration, and full audit trail.
        </p>
        <div className={styles.features}>
          <div className={styles.feature}>
            <div className={styles.featureIcon}>🛡</div>
            <div className={styles.featureText}>
              <span className={styles.featureTitle}>Policy as Code</span>
              <span className={styles.featureDesc}>Enforce governance rules before any infrastructure changes</span>
            </div>
          </div>
          <div className={styles.feature}>
            <div className={styles.featureIcon}>👥</div>
            <div className={styles.featureText}>
              <span className={styles.featureTitle}>Team Collaboration</span>
              <span className={styles.featureDesc}>Role-based access control with team-level workspace permissions</span>
            </div>
          </div>
          <div className={styles.feature}>
            <div className={styles.featureIcon}>🔄</div>
            <div className={styles.featureText}>
              <span className={styles.featureTitle}>VCS Integration</span>
              <span className={styles.featureDesc}>Connect GitHub or Azure DevOps repos for automated workflows</span>
            </div>
          </div>
          <div className={styles.feature}>
            <div className={styles.featureIcon}>📊</div>
            <div className={styles.featureText}>
              <span className={styles.featureTitle}>Cost Estimation</span>
              <span className={styles.featureDesc}>See infrastructure costs before you deploy</span>
            </div>
          </div>
        </div>
      </div>

      {/* Right form panel */}
      <div className={styles.formPanel}>
        {showTwoFactor ? (
          <>
            <div className={styles.formHeader}>
              <h2 className={styles.formTitle}>Two-factor authentication</h2>
              <p className={styles.formSubtitle}>Enter the verification code to continue</p>
            </div>

            <div className={styles.modeToggle}>
              {twoFactorMethods.includes('totp') && (
                <button
                  className={`${styles.modeBtn} ${selectedMethod === 'totp' ? styles.modeBtnActive : ''}`}
                  onClick={() => { setSelectedMethod('totp'); setTwoFactorCode(''); setError(null); }}
                >
                  Authenticator
                </button>
              )}
              {twoFactorMethods.includes('sms') && (
                <button
                  className={`${styles.modeBtn} ${selectedMethod === 'sms' ? styles.modeBtnActive : ''}`}
                  onClick={() => { setSelectedMethod('sms'); setTwoFactorCode(''); setError(null); }}
                >
                  SMS
                </button>
              )}
              <button
                className={`${styles.modeBtn} ${selectedMethod === 'recovery' ? styles.modeBtnActive : ''}`}
                onClick={() => { setSelectedMethod('recovery'); setTwoFactorCode(''); setError(null); }}
              >
                Recovery
              </button>
            </div>

            <form onSubmit={handleVerify2FA} className={styles.form}>
              {selectedMethod === 'sms' && !smsSent && (
                <button type="button" className={styles.submitBtn} onClick={handleSendSms} disabled={loading}>
                  {loading ? 'Sending...' : 'Send Code'}
                </button>
              )}
              {selectedMethod === 'sms' && smsSent && (
                <p className={styles.forgotDesc}>A code has been sent to your phone number.</p>
              )}
              <div className={styles.field}>
                <label>
                  {selectedMethod === 'recovery' ? 'Recovery code' : 'Verification code'}
                </label>
                <input
                  type="text"
                  value={twoFactorCode}
                  onChange={e => setTwoFactorCode(e.target.value)}
                  placeholder={selectedMethod === 'recovery' ? 'Enter recovery code' : '000000'}
                  required
                  autoFocus
                  autoComplete="one-time-code"
                  maxLength={selectedMethod === 'recovery' ? 32 : 6}
                  inputMode={selectedMethod === 'recovery' ? 'text' : 'numeric'}
                  pattern={selectedMethod === 'recovery' ? undefined : '[0-9]{6}'}
                />
              </div>
              {error && <div className={styles.error}>{error}</div>}
              <button type="submit" className={styles.submitBtn} disabled={loading || !twoFactorCode}>
                {loading ? 'Verifying...' : 'Verify →'}
              </button>
              <button type="button" className={styles.forgotLink} onClick={handleBack2FA}>
                ← Back to Sign In
              </button>
            </form>
          </>
        ) : (
          <>
            <div className={styles.formHeader}>
              <h2 className={styles.formTitle}>{mode === 'login' ? 'Welcome back' : mode === 'forgot' ? 'Reset password' : mode === 'reset' ? 'New password' : 'Get started'}</h2>
              <p className={styles.formSubtitle}>{mode === 'login' ? 'Sign in to your organization' : mode === 'forgot' ? 'We\'ll help you get back in' : mode === 'reset' ? 'Choose a strong password' : 'Create a new organization'}</p>
            </div>

            <div className={styles.modeToggle}>
              <button className={`${styles.modeBtn} ${mode === 'login' ? styles.modeBtnActive : ''}`} onClick={() => { setMode('login'); setError(null); }}>
                Sign In
              </button>
              <button className={`${styles.modeBtn} ${mode === 'create-org' ? styles.modeBtnActive : ''}`} onClick={() => { setMode('create-org'); setError(null); }}>
                New Organization
              </button>
            </div>

            {mode === 'login' ? (
              <form onSubmit={handleLogin} className={styles.form}>
                <div className={styles.field}>
                  <label>Email address</label>
                  <input type="email" value={email} onChange={e => setEmail(e.target.value)} placeholder="you@company.com" required autoFocus />
                </div>
                <div className={styles.field}>
                  <label>Password</label>
                  <input type="password" value={password} onChange={e => setPassword(e.target.value)} placeholder="Enter your password" required />
                </div>
                {error && <div className={styles.error}>{error}</div>}
                {success && <div className={styles.success}>{success}</div>}
                <button type="submit" className={styles.submitBtn} disabled={loading}>
                  {loading ? 'Signing in...' : 'Sign In →'}
                </button>
                <button type="button" className={styles.forgotLink} onClick={() => { setMode('forgot'); setError(null); setSuccess(null); }}>
                  Forgot your password?
                </button>

                <div className={styles.divider}><span className={styles.dividerText}>or</span></div>

                {showSso ? (
                  <>
                    <div className={styles.field}>
                      <label>Organization</label>
                      <input
                        type="text"
                        value={ssoOrg}
                        onChange={e => setSsoOrg(e.target.value.toLowerCase().replace(/[^a-z0-9-]/g, ''))}
                        placeholder="your-org-slug"
                        autoFocus
                      />
                    </div>
                    <button type="button" className={styles.submitBtn} onClick={handleSsoLogin} disabled={!ssoOrg.trim() || ssoChecking}>
                      {ssoChecking ? 'Checking…' : 'Continue with SSO →'}
                    </button>
                    <button type="button" className={styles.forgotLink} onClick={() => { setShowSso(false); setError(null); }}>
                      ← Use email and password
                    </button>
                  </>
                ) : (
                  <button type="button" className={styles.submitBtn} style={{ background: 'rgba(255,255,255,0.06)' }} onClick={() => { setShowSso(true); setError(null); }}>
                    Sign in with SSO
                  </button>
                )}
              </form>
            ) : mode === 'forgot' ? (
              <form onSubmit={handleForgotPassword} className={styles.form}>
                <p className={styles.forgotDesc}>Enter your email address and we'll send you instructions to reset your password.</p>
                <div className={styles.field}>
                  <label>Email address</label>
                  <input type="email" value={email} onChange={e => setEmail(e.target.value)} placeholder="you@company.com" required autoFocus />
                </div>
                {error && <div className={styles.error}>{error}</div>}
                {success && <div className={styles.success}>{success}</div>}
                <button type="submit" className={styles.submitBtn} disabled={loading}>
                  {loading ? 'Sending...' : 'Send Reset Link →'}
                </button>
                {success && resetToken && (
                  <button type="button" className={styles.submitBtn} style={{ marginTop: 8, background: 'var(--color-success)' }} onClick={() => { setMode('reset'); setError(null); setSuccess(null); }}>
                    Enter Reset Code →
                  </button>
                )}
                <button type="button" className={styles.forgotLink} onClick={() => { setMode('login'); setError(null); setSuccess(null); }}>
                  ← Back to Sign In
                </button>
              </form>
            ) : mode === 'reset' ? (
              <form onSubmit={handleResetPassword} className={styles.form}>
                <p className={styles.forgotDesc}>Enter your reset code and choose a new password.</p>
                <div className={styles.field}>
                  <label>Reset code</label>
                  <input type="text" value={resetToken} onChange={e => setResetToken(e.target.value)} placeholder="Paste your reset token" required autoFocus />
                </div>
                <div className={styles.field}>
                  <label>New password</label>
                  <input type="password" value={newPassword} onChange={e => setNewPassword(e.target.value)} placeholder="Min 8 chars, uppercase + lowercase + digit" required minLength={8} />
                </div>
                <div className={styles.field}>
                  <label>Confirm password</label>
                  <input type="password" value={confirmPassword} onChange={e => setConfirmPassword(e.target.value)} placeholder="Re-enter new password" required minLength={8} />
                </div>
                {error && <div className={styles.error}>{error}</div>}
                {success && <div className={styles.success}>{success}</div>}
                <button type="submit" className={styles.submitBtn} disabled={loading}>
                  {loading ? 'Resetting...' : 'Reset Password →'}
                </button>
                <button type="button" className={styles.forgotLink} onClick={() => { setMode('login'); setError(null); setSuccess(null); }}>
                  ← Back to Sign In
                </button>
              </form>
            ) : (
              <form onSubmit={handleCreateOrg} className={styles.form}>
                <div className={styles.fieldRow}>
                  <div className={styles.field}>
                    <label>Organization name</label>
                    <input type="text" value={orgName} onChange={e => setOrgName(e.target.value)} placeholder="Acme Corp" required autoFocus />
                  </div>
                  <div className={styles.field}>
                    <label>URL slug</label>
                    <input type="text" value={orgSlug} onChange={e => setOrgSlug(e.target.value.toLowerCase().replace(/[^a-z0-9-]/g, ''))} placeholder="acme-corp" required />
                  </div>
                </div>
                <div className={styles.divider}><span className={styles.dividerText}>Admin account</span></div>
                <div className={styles.field}>
                  <label>Full name</label>
                  <input type="text" value={fullName} onChange={e => setFullName(e.target.value)} placeholder="Jane Doe" required />
                </div>
                <div className={styles.field}>
                  <label>Email address</label>
                  <input type="email" value={email} onChange={e => setEmail(e.target.value)} placeholder="admin@company.com" required />
                </div>
                <div className={styles.field}>
                  <label>Password</label>
                  <input type="password" value={password} onChange={e => setPassword(e.target.value)} placeholder="Min 8 characters" required minLength={8} />
                </div>
                {error && <div className={styles.error}>{error}</div>}
                <button type="submit" className={styles.submitBtn} disabled={loading}>
                  {loading ? 'Creating...' : 'Create Organization →'}
                </button>
              </form>
            )}
          </>
        )}

        <div className={styles.footer}>
          Terraform Validation Platform
        </div>
      </div>
    </div>
  );
};

export default LoginPage;
