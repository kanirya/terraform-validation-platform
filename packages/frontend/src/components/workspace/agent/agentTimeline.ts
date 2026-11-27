import type { AgentEvent } from '../../../api/agent';

export interface ToolMeta {
  icon: string;
  label: string;
  group: 'files' | 'workspace' | 'terraform' | 'aws';
}

export const TOOL_META: Record<string, ToolMeta> = {
  list_files: { icon: '📁', label: 'List files', group: 'files' },
  read_file: { icon: '📄', label: 'Read file', group: 'files' },
  search_files: { icon: '🔎', label: 'Search files', group: 'files' },
  write_file: { icon: '✏️', label: 'Write file', group: 'files' },
  edit_file: { icon: '✏️', label: 'Edit file', group: 'files' },
  delete_file: { icon: '🗑️', label: 'Delete file', group: 'files' },
  get_workspace_info: { icon: 'ℹ️', label: 'Workspace info', group: 'workspace' },
  get_recent_runs: { icon: '🏃', label: 'Recent runs', group: 'workspace' },
  get_watch_findings: { icon: '👁️', label: 'Watcher findings', group: 'workspace' },
  start_pipeline_run: { icon: '▶️', label: 'Start pipeline run', group: 'workspace' },
  get_terraform_state: { icon: '🗂️', label: 'Terraform state', group: 'terraform' },
  terraform_validate: { icon: '✅', label: 'terraform validate', group: 'terraform' },
  terraform_plan: { icon: '📋', label: 'terraform plan', group: 'terraform' },
  terraform_fmt: { icon: '🧹', label: 'terraform fmt', group: 'terraform' },
  terraform_apply: { icon: '🚀', label: 'terraform apply', group: 'terraform' },
  terraform_import: { icon: '📥', label: 'terraform import', group: 'terraform' },
  aws_list_resources: { icon: '☁️', label: 'List AWS resources', group: 'aws' },
  aws_compare_state: { icon: '🔄', label: 'State vs AWS', group: 'aws' },
  aws_security_audit: { icon: '🛡️', label: 'Security audit', group: 'aws' },
  aws_cost_scan: { icon: '💰', label: 'Cost scan', group: 'aws' },
  aws_describe: { icon: '🔬', label: 'Describe resource', group: 'aws' },
  aws_recent_changes: { icon: '🕵️', label: 'CloudTrail changes', group: 'aws' },
};

export function toolMeta(name?: string | null): ToolMeta {
  return (name && TOOL_META[name]) || { icon: '🔧', label: name || 'tool', group: 'workspace' };
}

/** A short description of a tool call's arguments, for example the file path. */
export function summarizeArgs(tool: string | null | undefined, argsJson: string | null | undefined): string {
  if (!argsJson) return '';
  let args: Record<string, unknown>;
  try {
    const parsed = JSON.parse(argsJson);
    if (!parsed || typeof parsed !== 'object') return '';
    args = parsed as Record<string, unknown>;
  } catch {
    return '';
  }
  const str = (k: string) => (typeof args[k] === 'string' ? (args[k] as string) : args[k] != null ? String(args[k]) : '');
  switch (tool) {
    case 'search_files':
      return `"${str('query')}"${str('file_extension') ? ` in *${str('file_extension')}` : ''}`;
    case 'terraform_import':
      return `${str('address')} ← ${str('id')}`;
    case 'aws_describe':
      return `${str('resource_type')} ${str('id')}`;
    case 'aws_recent_changes':
      return [str('resource_name'), str('hours') ? `${str('hours')}h` : ''].filter(Boolean).join(' · ');
    case 'get_terraform_state':
      return str('address');
    case 'get_recent_runs':
      return str('limit') ? `last ${str('limit')}` : '';
    default:
      return str('path');
  }
}

export type TimelineItem =
  | { kind: 'user'; key: string; event: AgentEvent }
  | { kind: 'assistant'; key: string; event: AgentEvent }
  | { kind: 'tool'; key: string; call: AgentEvent; result?: AgentEvent }
  | { kind: 'change'; key: string; event: AgentEvent; reverted: boolean }
  | { kind: 'approval'; key: string; request: AgentEvent; resolution?: AgentEvent; pending: boolean }
  | { kind: 'note'; key: string; event: AgentEvent };

/**
 * Turns the event stream into timeline items: a tool call and its result become one card, an
 * approval request and its decision become one card, and a revert marks its change as reverted.
 */
export function buildTimeline(events: AgentEvent[], pendingApprovalId?: string | null): TimelineItem[] {
  const items: TimelineItem[] = [];
  const toolsByCall = new Map<string, Extract<TimelineItem, { kind: 'tool' }>>();
  const approvals = new Map<string, Extract<TimelineItem, { kind: 'approval' }>>();
  const changes = new Map<string, Extract<TimelineItem, { kind: 'change' }>>();

  for (const e of [...events].sort((a, b) => a.seq - b.seq)) {
    const key = `e${e.seq}`;
    switch (e.type) {
      case 'user':
        items.push({ kind: 'user', key, event: e });
        break;
      case 'assistant':
        items.push({ kind: 'assistant', key, event: e });
        break;
      case 'tool_call': {
        const item = { kind: 'tool' as const, key, call: e };
        items.push(item);
        if (e.toolCallId) toolsByCall.set(e.toolCallId, item);
        break;
      }
      case 'tool_result': {
        const call = e.toolCallId ? toolsByCall.get(e.toolCallId) : undefined;
        if (call) call.result = e;
        else items.push({ kind: 'tool', key, call: { ...e, type: 'tool_call' }, result: e });
        break;
      }
      case 'change': {
        const item = { kind: 'change' as const, key, event: e, reverted: false };
        items.push(item);
        if (e.changeId) changes.set(e.changeId, item);
        break;
      }
      case 'change_reverted': {
        const change = e.changeId ? changes.get(e.changeId) : undefined;
        if (change) change.reverted = true;
        items.push({ kind: 'note', key, event: e });
        break;
      }
      case 'approval_required': {
        const item = { kind: 'approval' as const, key, request: e, pending: !!pendingApprovalId && e.approvalId === pendingApprovalId };
        items.push(item);
        if (e.approvalId) approvals.set(e.approvalId, item);
        break;
      }
      case 'approval_resolved': {
        const approval = e.approvalId ? approvals.get(e.approvalId) : undefined;
        if (approval) {
          approval.resolution = e;
          approval.pending = false;
        } else items.push({ kind: 'note', key, event: e });
        break;
      }
      default:
        items.push({ kind: 'note', key, event: e });
    }
  }
  return items;
}

export function relativeTime(iso: string | null | undefined, now: number = Date.now()): string {
  if (!iso) return '';
  const seconds = Math.round((now - new Date(iso).getTime()) / 1000);
  if (seconds < 45) return 'just now';
  if (seconds < 3600) return `${Math.round(seconds / 60)} min ago`;
  if (seconds < 86400) return `${Math.round(seconds / 3600)} h ago`;
  return new Date(iso).toLocaleDateString();
}

export type DiffLineKind = 'add' | 'del' | 'hunk' | 'meta' | 'ctx';

export function diffLineKind(line: string): DiffLineKind {
  if (line.startsWith('+++') || line.startsWith('---')) return 'meta';
  if (line.startsWith('@@')) return 'hunk';
  if (line.startsWith('+')) return 'add';
  if (line.startsWith('-')) return 'del';
  return 'ctx';
}

export function diffStats(diff: string | null | undefined): { added: number; removed: number } {
  let added = 0;
  let removed = 0;
  for (const line of (diff ?? '').split('\n')) {
    const kind = diffLineKind(line);
    if (kind === 'add') added++;
    else if (kind === 'del') removed++;
  }
  return { added, removed };
}

/** Merges newly polled events into the list, keeping order and dropping duplicates. */
export function mergeEvents(current: AgentEvent[], incoming: AgentEvent[]): AgentEvent[] {
  if (incoming.length === 0) return current;
  const seen = new Set(current.map(e => e.seq));
  const added = incoming.filter(e => !seen.has(e.seq));
  if (added.length === 0) return current;
  return [...current, ...added].sort((a, b) => a.seq - b.seq);
}

export const STARTER_PROMPTS: { icon: string; label: string; prompt: string }[] = [
  { icon: '🔄', label: 'Explain drift', prompt: 'Compare the Terraform state with the live AWS account. Explain anything that drifted, who changed it (CloudTrail), and propose a fix.' },
  { icon: '🛡️', label: 'Fix security issues', prompt: 'Run a security audit of the live account and fix the issues that belong to this workspace in the Terraform code. Validate and plan afterwards.' },
  { icon: '✅', label: 'Validate & plan', prompt: 'Validate the configuration and run a plan. Fix any errors you find and summarise what the plan would change.' },
  { icon: '📥', label: 'Import unmanaged', prompt: 'Find live AWS resources that are not in this workspace\'s state and look like they belong to it. Write the resource blocks and import them, then plan until there are no changes.' },
  { icon: '💰', label: 'Cut costs', prompt: 'Run a cost scan and review the Terraform code for savings. Make the safe changes and explain the trade-offs of the rest.' },
  { icon: '🧭', label: 'Explain workspace', prompt: 'Give me an overview of this workspace: what it deploys, how the files are organised, the current state, and anything that looks risky.' },
];
