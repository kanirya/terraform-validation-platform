import React, { useState, useRef, useEffect } from 'react';
import { useQuery, useMutation } from '@tanstack/react-query';
import { aiChat, aiAgentExecute, aiAgentAutoFix, aiAgentAutoImport, aiAgentComplianceScan, aiAnalyzeInfrastructure, aiAgentLiveScan, aiAgentStateDrift, aiAgentSecurityAudit, aiAgentCostScan, type AiChatResponse, type AgentExecutionResult, type AiInfraAnalysis } from '../../api/client';
import ModelSelector from './ModelSelector';
import MarkdownMessage from './MarkdownMessage';
import { buildProviderErrorMessage } from './providerErrors';
import styles from './AgentPanel.module.css';

interface AgentPanelProps {
  workspaceId: string;
  workspaceName: string;
}

interface ChatMessage {
  id: string;
  role: 'user' | 'agent';
  content: string;
  timestamp: Date;
  suggestions?: any[];
  actions?: string[];
  executionResult?: AgentExecutionResult;
  analysis?: AiInfraAnalysis;
  isError?: boolean;
}

const AgentPanel: React.FC<AgentPanelProps> = ({ workspaceId, workspaceName }) => {
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [input, setInput] = useState('');
  const [loading, setLoading] = useState(false);
  const messagesEndRef = useRef<HTMLDivElement>(null);

  // Auto-scroll to bottom
  useEffect(() => { messagesEndRef.current?.scrollIntoView({ behavior: 'smooth' }); }, [messages]);

  // Add a welcome message on mount
  useEffect(() => {
    setMessages([{
      id: 'welcome',
      role: 'agent',
      content: `I'm your infrastructure agent for **${workspaceName}**. I can:\n\n- 🔍 Analyze infrastructure for security & cost issues\n- ☁️ Scan live AWS resources and compare with state\n- 🔄 Detect state drift (TF state vs actual AWS)\n- 🛡 Run security audits (IAM, S3, SGs)\n- 💰 Find cost optimizations\n- 🔧 Auto-fix terraform errors\n- 📥 Import existing AWS resources\n- ✅ Run compliance scans\n\nTry asking me something or use the quick actions below.`,
      timestamp: new Date(),
    }]);
  }, [workspaceName]);

  const addMessage = (msg: Omit<ChatMessage, 'id' | 'timestamp'>) => {
    setMessages(prev => [...prev, { ...msg, id: `msg-${Date.now()}-${Math.random()}`, timestamp: new Date() }]);
  };

  // Chat handler
  const handleSend = async () => {
    if (!input.trim() || loading) return;
    const userMsg = input.trim();
    setInput('');
    addMessage({ role: 'user', content: userMsg });
    setLoading(true);

    try {
      const response = await aiChat(userMsg, workspaceId, 'all');
      addMessage({
        role: 'agent',
        content: response.response,
        suggestions: response.suggestions ?? undefined,
        actions: response.actions ?? undefined,
      });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  // Quick action handlers
  const handleAnalyze = async () => {
    addMessage({ role: 'user', content: '🔍 Analyze infrastructure' });
    setLoading(true);
    try {
      const result = await aiAnalyzeInfrastructure(workspaceId);
      addMessage({ role: 'agent', content: `**Infrastructure Analysis** — Health: ${result.overallHealth}\n\n${result.architectureNotes ?? ''}`, analysis: result });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  const handleAutoFix = async () => {
    addMessage({ role: 'user', content: '🔧 Auto-fix latest error' });
    setLoading(true);
    try {
      const result = await aiAgentAutoFix(workspaceId);
      addMessage({ role: 'agent', content: `**Auto-Fix** — ${result.summary}`, executionResult: result });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  const handleAutoImport = async () => {
    addMessage({ role: 'user', content: '📥 Auto-import resources' });
    setLoading(true);
    try {
      const result = await aiAgentAutoImport(workspaceId);
      addMessage({ role: 'agent', content: `**Auto-Import** — ${result.summary}`, executionResult: result });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  const handleCompliance = async () => {
    addMessage({ role: 'user', content: '🛡 Run compliance scan' });
    setLoading(true);
    try {
      const result = await aiAgentComplianceScan(workspaceId);
      addMessage({ role: 'agent', content: `**Compliance Scan** — ${result.summary}`, executionResult: result });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  const handleCustomTask = async (taskType: string, instruction?: string) => {
    addMessage({ role: 'user', content: `🤖 Execute: ${taskType}${instruction ? ` — ${instruction}` : ''}` });
    setLoading(true);
    try {
      const result = await aiAgentExecute({ taskType, workspaceId, userInstruction: instruction, dryRun: false });
      addMessage({ role: 'agent', content: `**Agent Task** — ${result.summary}`, executionResult: result });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  const handleLiveScan = async () => {
    addMessage({ role: 'user', content: '☁️ Scan live AWS resources' });
    setLoading(true);
    try {
      const result = await aiAgentLiveScan(workspaceId);
      const orphanList = result.orphanedResources?.length
        ? `\n\n**Orphaned (${result.orphanedResources.length}):**\n` + result.orphanedResources.slice(0, 5).map((o: any) => `- ${o.resourceType}: ${o.name}`).join('\n')
        : '';
      addMessage({ role: 'agent', content: `**Live Scan** — ${result.summary}\n\nFound **${result.resources?.length ?? 0}** live resources.${orphanList}` });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  const handleStateDrift = async () => {
    addMessage({ role: 'user', content: '🔄 Compare state with live AWS' });
    setLoading(true);
    try {
      const result = await aiAgentStateDrift(workspaceId);
      addMessage({ role: 'agent', content: `**State Drift Analysis**\n\n| Metric | Count |\n|--------|-------|\n| In State | ${result.totalInState} |\n| Live in AWS | ${result.totalLive} |\n| ✅ Matched | ${result.matched} |\n| ⚠️ Drifted | ${result.drifted} |\n| ❌ Missing from AWS | ${result.missing} |\n| 👻 Orphaned in AWS | ${result.orphaned} |${result.driftedResources?.length ? '\n\n**Drifted:**\n' + result.driftedResources.map((d: any) => `- ${d.address}: ${d.drifts.map((p: any) => `${p.property} (${p.expected} → ${p.actual})`).join(', ')}`).join('\n') : ''}` });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  const handleSecurityAudit = async () => {
    addMessage({ role: 'user', content: '🛡 Run AWS security audit' });
    setLoading(true);
    try {
      const result = await aiAgentSecurityAudit(workspaceId);
      const findingsList = result.findings?.slice(0, 8).map((f: any) => `- **${f.severity.toUpperCase()}** [${f.category}] ${f.resource}: ${f.issue}`).join('\n') ?? '';
      addMessage({ role: 'agent', content: `**Security Audit** — Risk: **${result.overallRisk?.toUpperCase()}**\n\n🔴 Critical: ${result.summary?.critical ?? 0} | 🟠 High: ${result.summary?.high ?? 0} | 🟡 Medium: ${result.summary?.medium ?? 0} | 🟢 Low: ${result.summary?.low ?? 0} | ✅ Passed: ${result.summary?.passed ?? 0}\n\n${findingsList}` });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  const handleCostScan = async () => {
    addMessage({ role: 'user', content: '💰 Scan for cost optimizations' });
    setLoading(true);
    try {
      const result = await aiAgentCostScan(workspaceId);
      const findingsList = result.findings?.slice(0, 5).map((f: any) => `- **${f.resource}**: ${f.issue} → ${f.recommendation} (save ~$${(f.currentMonthlyCost - f.optimizedMonthlyCost).toFixed(0)}/mo)`).join('\n') ?? '';
      addMessage({ role: 'agent', content: `**Cost Scan**\n\nEstimated monthly: **$${result.estimatedMonthlyCost?.toFixed(0) ?? '?'}** | Potential savings: **$${result.potentialSavings?.toFixed(0) ?? '0'}**/mo\n\n${findingsList}` });
    } catch (err: any) {
      addMessage({ role: 'agent', content: buildProviderErrorMessage(err), isError: true });
    }
    setLoading(false);
  };

  return (
    <div className={styles.panel}>
      {/* Header with model selector */}
      <div className={styles.header}>
        <span className={styles.headerTitle}>🤖 Infrastructure Agent</span>
        <ModelSelector workspaceId={workspaceId} />
      </div>

      {/* Chat messages */}
      <div className={styles.messages}>
        {messages.map(msg => (
          <div key={msg.id} className={`${styles.message} ${styles[msg.role]}`}>
            <div className={styles.messageHeader}>
              <span className={styles.messageRole}>{msg.role === 'agent' ? '🤖 Agent' : '👤 You'}</span>
              <span className={styles.messageTime}>{msg.timestamp.toLocaleTimeString()}</span>
            </div>
            <div className={`${styles.messageContent} ${msg.isError ? styles.errorContent : ''}`}>
              {msg.role === 'agent'
                ? <MarkdownMessage content={msg.content} />
                : msg.content}
            </div>

            {/* Code suggestions */}
            {msg.suggestions && msg.suggestions.length > 0 && (
              <div className={styles.suggestions}>
                {msg.suggestions.map((s: any, i: number) => (
                  <div key={i} className={styles.suggestion}>
                    <div className={styles.suggestionHeader}>{s.file} — {s.description}</div>
                    {s.suggestedCode && <pre className={styles.code}>{s.suggestedCode}</pre>}
                    <div className={styles.suggestionReason}>{s.reason}</div>
                  </div>
                ))}
              </div>
            )}

            {/* Execution results */}
            {msg.executionResult && (
              <div className={styles.executionResult}>
                <div className={`${styles.resultStatus} ${styles[`status_${msg.executionResult.status}`]}`}>
                  {msg.executionResult.status.toUpperCase()}
                </div>
                {msg.executionResult.actionsPerformed.map((a: any, i: number) => (
                  <div key={i} className={styles.action}>
                    <span className={styles.actionType}>{a.type}</span>
                    <span className={styles.actionDesc}>{a.description}</span>
                    <span className={`${styles.actionStatus} ${styles[`as_${a.status}`]}`}>{a.status}</span>
                  </div>
                ))}
              </div>
            )}

            {/* Analysis results */}
            {msg.analysis && (
              <div className={styles.analysisResult}>
                {msg.analysis.securityFindings.length > 0 && (
                  <div className={styles.analysisSec}>
                    <strong>Security ({msg.analysis.securityFindings.length})</strong>
                    {msg.analysis.securityFindings.slice(0, 3).map((f: any, i: number) => (
                      <div key={i} className={styles.finding}><span className={styles[`sev_${f.severity}`]}>{f.severity}</span> {f.resource}: {f.issue}</div>
                    ))}
                  </div>
                )}
                {msg.analysis.costOptimizations.length > 0 && (
                  <div className={styles.analysisCost}>
                    <strong>Cost Optimizations ({msg.analysis.costOptimizations.length})</strong>
                    {msg.analysis.costOptimizations.slice(0, 3).map((c: any, i: number) => (
                      <div key={i} className={styles.finding}>{c.resource}: {c.suggestion}</div>
                    ))}
                  </div>
                )}
              </div>
            )}

            {/* CLI actions */}
            {msg.actions && msg.actions.length > 0 && (
              <div className={styles.cliActions}>
                {msg.actions.map((cmd: string, i: number) => (
                  <code key={i} className={styles.cliCmd}>{cmd}</code>
                ))}
              </div>
            )}
          </div>
        ))}
        {loading && (
          <div className={`${styles.message} ${styles.agent}`}>
            <div className={styles.messageContent}>
              <span className={styles.thinking}>Thinking...</span>
            </div>
          </div>
        )}
        <div ref={messagesEndRef} />
      </div>

      {/* Quick actions */}
      <div className={styles.quickActions}>
        <button onClick={handleAnalyze} disabled={loading} className={styles.quickBtn}>🔍 Analyze</button>
        <button onClick={handleLiveScan} disabled={loading} className={styles.quickBtn}>☁️ Live Scan</button>
        <button onClick={handleStateDrift} disabled={loading} className={styles.quickBtn}>🔄 State Drift</button>
        <button onClick={handleSecurityAudit} disabled={loading} className={styles.quickBtn}>🛡 Security</button>
        <button onClick={handleCostScan} disabled={loading} className={styles.quickBtn}>💰 Cost</button>
        <button onClick={handleAutoFix} disabled={loading} className={styles.quickBtn}>🔧 Auto-Fix</button>
        <button onClick={handleAutoImport} disabled={loading} className={styles.quickBtn}>📥 Import</button>
        <button onClick={handleCompliance} disabled={loading} className={styles.quickBtn}>✅ Compliance</button>
      </div>

      {/* Input */}
      <div className={styles.inputArea}>
        <input
          className={styles.input}
          value={input}
          onChange={e => setInput(e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); handleSend(); } }}
          placeholder="Ask about your infrastructure..."
          disabled={loading}
        />
        <button className={styles.sendBtn} onClick={handleSend} disabled={loading || !input.trim()}>
          {loading ? '...' : '→'}
        </button>
      </div>
    </div>
  );
};

export default AgentPanel;
