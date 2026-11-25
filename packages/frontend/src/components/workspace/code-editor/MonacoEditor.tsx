import React, { useRef, useCallback, useEffect, useState } from 'react';
import Editor, { OnMount, BeforeMount } from '@monaco-editor/react';
import type { editor as MonacoEditor_NS } from 'monaco-editor';
import styles from './MonacoEditor.module.css';
import {
  prepareLspEnvironment,
  startTerraformLanguageClient,
  type LspClientHandle,
  type LspStatus,
} from './lspClient';
import { diagnosticsStore } from './DiagnosticsStore';
import { createHclInlineCompletionsProvider } from './inlineCompletionProvider';
import { useEditorSettings } from './SettingsProvider';

interface MonacoEditorProps {
  value: string;
  language: string;
  onChange: (value: string) => void;
  onSave?: () => void;
  onCursorChange?: (line: number, col: number) => void;
  readOnly?: boolean;
  theme?: string;
  /**
   * Full WebSocket URL of the LSP bridge. When provided (or {@link workspaceId} is set),
   * the editor connects a `terraform-ls` language client for HCL intelligence.
   */
  lspEndpoint?: string;
  /** Workspace id used to derive the LSP endpoint when {@link lspEndpoint} is not given. */
  workspaceId?: string;
  /** Notified of language-server connection status transitions (Requirement 1.11). */
  onLspStatus?: (status: LspStatus) => void;
  /** Called once with the underlying editor instance when it mounts (e.g. to run actions). */
  onEditorMount?: (editor: MonacoEditor_NS.IStandaloneCodeEditor) => void;
  /**
   * Request the editor to move the cursor to (line, column) and reveal it — used by the Problems
   * panel and Content Search to navigate to a match (Requirements 2.3, 6.4). `nonce` is bumped by
   * the caller on every request so repeated navigations to the same position still fire.
   */
  revealPosition?: { line: number; column: number; nonce: number } | null;
}

function registerHCL(monaco: Parameters<BeforeMount>[0]) {
  if (monaco.languages.getLanguages().some((l) => l.id === 'hcl')) return;

  monaco.languages.register({ id: 'hcl', extensions: ['.tf', '.tfvars', '.hcl'] });

  monaco.languages.setMonarchTokensProvider('hcl', {
    keywords: [
      'resource', 'data', 'variable', 'output', 'locals', 'module', 'terraform',
      'provider', 'provisioner', 'connection', 'lifecycle', 'for_each', 'count',
      'depends_on', 'dynamic', 'content', 'source', 'version', 'required_providers',
      'backend', 'moved', 'import', 'check', 'removed', 'required_version',
    ],
    typeKeywords: ['string', 'number', 'bool', 'list', 'map', 'set', 'object', 'tuple', 'any', 'optional'],
    builtinFunctions: [
      'abs', 'ceil', 'floor', 'log', 'max', 'min', 'pow', 'signum', 'parseint',
      'chomp', 'format', 'formatlist', 'indent', 'join', 'lower', 'upper',
      'regex', 'regexall', 'replace', 'split', 'substr', 'title', 'trim',
      'trimprefix', 'trimsuffix', 'trimspace', 'startswith', 'endswith', 'strrev',
      'can', 'try', 'nonsensitive', 'sensitive', 'type', 'plantimestamp',
      'tobool', 'tomap', 'tonumber', 'toset', 'tostring', 'tolist',
      'concat', 'contains', 'distinct', 'element', 'flatten', 'index', 'keys',
      'length', 'lookup', 'merge', 'one', 'range', 'reverse', 'setintersection',
      'setproduct', 'setsubtract', 'setunion', 'slice', 'sort', 'sum', 'values',
      'zipmap', 'coalesce', 'coalescelist', 'compact', 'chunklist', 'matchkeys',
      'file', 'fileexists', 'fileset', 'filebase64', 'templatefile', 'filebase64sha256',
      'filebase64sha512', 'filemd5', 'filesha1', 'filesha256', 'filesha512',
      'jsonencode', 'jsondecode', 'yamlencode', 'yamldecode', 'textdecodebase64',
      'textencodebase64', 'base64encode', 'base64decode', 'csvdecode', 'urlencode',
      'base64gzip', 'base64sha256', 'base64sha512',
      'cidrhost', 'cidrnetmask', 'cidrsubnet', 'cidrsubnets',
      'md5', 'sha1', 'sha256', 'sha512', 'uuid', 'uuidv5', 'bcrypt',
      'timestamp', 'timeadd', 'timecmp', 'formatdate', 'plantimestamp',
      'abspath', 'dirname', 'pathexpand', 'basename',
    ],
    awsResources: [
      'aws_instance', 'aws_vpc', 'aws_subnet', 'aws_security_group', 'aws_s3_bucket',
      'aws_iam_role', 'aws_iam_policy', 'aws_lambda_function', 'aws_dynamodb_table',
      'aws_rds_cluster', 'aws_ecs_cluster', 'aws_ecs_service', 'aws_ecs_task_definition',
      'aws_lb', 'aws_lb_target_group', 'aws_lb_listener', 'aws_route53_zone',
      'aws_route53_record', 'aws_cloudfront_distribution', 'aws_sqs_queue',
      'aws_sns_topic', 'aws_kms_key', 'aws_secretsmanager_secret',
      'aws_cloudwatch_log_group', 'aws_ecr_repository', 'aws_elastic_beanstalk_environment',
    ],
    metaArguments: [
      'depends_on', 'count', 'for_each', 'provider', 'lifecycle',
      'create_before_destroy', 'prevent_destroy', 'ignore_changes', 'replace_triggered_by',
      'precondition', 'postcondition',
    ],
    operators: ['=', '!=', '==', '>', '<', '>=', '<=', '&&', '||', '!', '?', ':', '...', '=>'],
    symbols: /[=><!~?:&|+\-*\/\^%]+/,

    tokenizer: {
      root: [
        [/#.*$/, 'comment'],
        [/\/\/.*$/, 'comment'],
        [/\/\*/, 'comment', '@comment'],
        [/"/, 'string', '@string'],
        [/<<-?\s*(\w+)/, 'string', '@heredoc'],
        [/\b(true|false|null)\b/, 'constant.language'],
        [/\b\d+(\.\d+)?([eE][+-]?\d+)?\b/, 'number'],
        [/\b(var|local|module|data|each|self|path|terraform)\s*\./, 'variable.predefined'],
        [/\b[a-z_]\w*(?=\s*\()/, {
          cases: {
            '@builtinFunctions': 'support.function',
            '@default': 'identifier',
          },
        }],
        [/[a-zA-Z_]\w*/, {
          cases: {
            '@keywords': 'keyword',
            '@typeKeywords': 'type',
            '@metaArguments': 'keyword.control',
            '@default': 'identifier',
          },
        }],
        [/[{}()\[\]]/, '@brackets'],
        [/@symbols/, {
          cases: {
            '@operators': 'operator',
            '@default': '',
          },
        }],
      ],
      comment: [
        [/[^/*]+/, 'comment'],
        [/\*\//, 'comment', '@pop'],
        [/[/*]/, 'comment'],
      ],
      string: [
        [/\$\{/, 'delimiter.bracket', '@interpolation'],
        [/%\{/, 'delimiter.bracket', '@directive'],
        [/[^"$%\\]+/, 'string'],
        [/\\./, 'string.escape'],
        [/"/, 'string', '@pop'],
      ],
      interpolation: [
        [/\}/, 'delimiter.bracket', '@pop'],
        { include: 'root' },
      ],
      directive: [
        [/\}/, 'delimiter.bracket', '@pop'],
        { include: 'root' },
      ],
      heredoc: [
        [/^\s*(\w+)\s*$/, { token: 'string', next: '@pop', nextEmbedded: '@pop' }],
        [/\$\{/, 'delimiter.bracket', '@interpolation'],
        [/./, 'string'],
      ],
    },
  });

  monaco.languages.setLanguageConfiguration('hcl', {
    comments: { lineComment: '#', blockComment: ['/*', '*/'] },
    brackets: [['{', '}'], ['[', ']'], ['(', ')']],
    autoClosingPairs: [
      { open: '{', close: '}' },
      { open: '[', close: ']' },
      { open: '(', close: ')' },
      { open: '"', close: '"', notIn: ['string'] },
    ],
    surroundingPairs: [
      { open: '{', close: '}' },
      { open: '[', close: ']' },
      { open: '(', close: ')' },
      { open: '"', close: '"' },
    ],
    indentationRules: {
      increaseIndentPattern: /^\s*(resource|data|variable|output|locals|module|provider|terraform|dynamic|lifecycle|provisioner|connection|backend|moved|check)\b.*\{[^}]*$|\{[^}]*$/,
      decreaseIndentPattern: /^\s*\}/,
    },
    folding: {
      markers: {
        start: /^\s*(resource|data|variable|output|locals|module|provider|terraform|dynamic|lifecycle)\b.*\{/,
        end: /^\s*\}/,
      },
    },
    onEnterRules: [
      {
        beforeText: /\{\s*$/,
        afterText: /^\s*\}/,
        action: { indentAction: 2 as any },
      },
      {
        beforeText: /\[\s*$/,
        afterText: /^\s*\]/,
        action: { indentAction: 2 as any },
      },
    ],
    wordPattern: /(-?\d*\.\d\w*)|([^\`\~\!\@\#\%\^\&\*\(\)\-\=\+\[\{\]\}\\\|\;\:\'\"\,\.\<\>\/\?\s]+)/g,
  });

  // NOTE: Static HCL completion providers were removed intentionally. Completion, hover,
  // go-to-definition, document symbols, and formatting are now delegated to `terraform-ls`
  // through the language client (see lspClient.ts / Requirement 1.10). The Monarch tokenizer
  // and `terraform-dark` theme below are retained for syntax coloring.

  // Register a custom dark theme for Terraform
  monaco.editor.defineTheme('terraform-dark', {
    base: 'vs-dark',
    inherit: true,
    rules: [
      { token: 'keyword', foreground: 'C586C0' },
      { token: 'keyword.control', foreground: 'C586C0', fontStyle: 'italic' },
      { token: 'type', foreground: '4EC9B0' },
      { token: 'support.function', foreground: 'DCDCAA' },
      { token: 'string', foreground: 'CE9178' },
      { token: 'string.escape', foreground: 'D7BA7D' },
      { token: 'number', foreground: 'B5CEA8' },
      { token: 'comment', foreground: '6A9955', fontStyle: 'italic' },
      { token: 'operator', foreground: 'D4D4D4' },
      { token: 'delimiter.bracket', foreground: '569CD6' },
      { token: 'variable.predefined', foreground: '9CDCFE' },
      { token: 'constant.language', foreground: '569CD6' },
    ],
    colors: {
      'editor.background': '#1e1e1e',
      'editor.foreground': '#d4d4d4',
      'editor.lineHighlightBackground': '#2a2d2e',
      'editorCursor.foreground': '#aeafad',
      'editor.selectionBackground': '#264f78',
      'editor.inactiveSelectionBackground': '#3a3d41',
      'editorIndentGuide.background': '#404040',
      'editorIndentGuide.activeBackground': '#707070',
    },
  });
}

const MonacoEditorComponent: React.FC<MonacoEditorProps> = ({
  value,
  language,
  onChange,
  onSave,
  onCursorChange,
  readOnly = false,
  theme,
  lspEndpoint,
  workspaceId,
  onLspStatus,
  onEditorMount,
  revealPosition,
}) => {
  // User editor settings (theme, font size, tab size) applied to the active editor (Req 11.2,
  // 11.4). Resolves to documented defaults when no SettingsProvider is mounted, so standalone use
  // matches the prior hardcoded configuration. An explicit `theme` prop still takes precedence.
  const { monacoOptions } = useEditorSettings();
  const editorTheme = theme ?? monacoOptions.theme;
  const editorRef = useRef<MonacoEditor_NS.IStandaloneCodeEditor | null>(null);
  const onSaveRef = useRef(onSave);
  const onLspStatusRef = useRef(onLspStatus);
  // Latest requested reveal position, applied on mount so navigations that arrive before the
  // editor exists (e.g. opening the very first file from Problems/Search) still land.
  const revealPositionRef = useRef(revealPosition);
  const workspaceIdRef = useRef(workspaceId);
  const inlineProviderRef = useRef<{ dispose: () => void } | null>(null);

  // Keep the workspace id ref current so the inline-completions provider (registered once on
  // mount) always targets the active workspace when calling the backend.
  useEffect(() => {
    workspaceIdRef.current = workspaceId;
  }, [workspaceId]);

  // Dispose the inline-completions provider registration on unmount.
  useEffect(() => {
    return () => {
      inlineProviderRef.current?.dispose();
      inlineProviderRef.current = null;
    };
  }, []);

  // Keep the save callback ref up to date (fixes stale closure)
  useEffect(() => {
    onSaveRef.current = onSave;
  }, [onSave]);

  useEffect(() => {
    onLspStatusRef.current = onLspStatus;
  }, [onLspStatus]);

  useEffect(() => {
    revealPositionRef.current = revealPosition;
  }, [revealPosition]);

  // Move the cursor + reveal the requested position whenever a new navigation request arrives.
  // Runs after @monaco-editor/react has applied the (possibly changed) `value`, so the target
  // line exists in the model. Keyed on `nonce` so repeat navigations to the same spot re-fire.
  useEffect(() => {
    const pos = revealPosition;
    const editor = editorRef.current;
    if (!pos || !editor) return;
    const position = { lineNumber: pos.line, column: pos.column };
    editor.setPosition(position);
    editor.revealLineInCenter(pos.line);
    editor.focus();
  }, [revealPosition?.nonce]);

  const lspEnabled = Boolean(lspEndpoint || workspaceId);

  // When LSP is enabled we must share a single monaco instance between the language client
  // and @monaco-editor/react. `prepareLspEnvironment` initializes the vscode services and
  // repoints the editor loader; we gate the Editor render until it settles so the language
  // client attaches to the same models. If preparation fails, we still render the editor
  // (without LSP) and report unavailable.
  const [editorReady, setEditorReady] = useState(!lspEnabled);

  useEffect(() => {
    if (!lspEnabled) {
      setEditorReady(true);
      return;
    }
    let cancelled = false;
    prepareLspEnvironment()
      .then((ok) => {
        if (cancelled) return;
        if (!ok) onLspStatusRef.current?.('language-server-unavailable');
      })
      .catch(() => {
        if (!cancelled) onLspStatusRef.current?.('language-server-unavailable');
      })
      .finally(() => {
        if (!cancelled) setEditorReady(true);
      });
    return () => {
      cancelled = true;
    };
  }, [lspEnabled]);

  // Manage the language-client lifecycle. Recreated when the endpoint/workspace changes and
  // disposed on unmount (or when LSP is disabled).
  useEffect(() => {
    if (!lspEnabled) return;

    let handle: LspClientHandle | null = null;
    let cancelled = false;

    startTerraformLanguageClient({
      lspEndpoint,
      workspaceId,
      documentSelector: ['hcl'],
      onStatus: (status) => onLspStatusRef.current?.(status),
    })
      .then((h) => {
        if (cancelled) {
          h.dispose();
        } else {
          handle = h;
        }
      })
      .catch(() => {
        onLspStatusRef.current?.('language-server-unavailable');
      });

    return () => {
      cancelled = true;
      handle?.dispose();
    };
  }, [lspEnabled, lspEndpoint, workspaceId]);

  const handleBeforeMount: BeforeMount = useCallback((monaco) => {
    registerHCL(monaco);
  }, []);

  const handleMount: OnMount = useCallback((editor, monaco) => {
    editorRef.current = editor;

    // Mirror LSP diagnostics (applied as Monaco markers by the language client) into the
    // app-level DiagnosticsStore so the Problems panel can subscribe. Idempotent per instance.
    diagnosticsStore.attachMonaco(monaco);

    // Register the AI-backed ghost-text inline completions provider for HCL (task 18.3). The
    // provider debounces, calls `/code/complete`, and returns `{ items: [] }` on failure/empty so
    // the document is never altered (Requirements 5.4–5.7). The editor's `inlineSuggest` option is
    // already enabled below. Guarded so it registers at most once per editor instance.
    if (!inlineProviderRef.current) {
      inlineProviderRef.current = monaco.languages.registerInlineCompletionsProvider(
        'hcl',
        createHclInlineCompletionsProvider({ getWorkspaceId: () => workspaceIdRef.current })
      );
    }

    // Ctrl+S / Cmd+S — uses ref to avoid stale closure
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, () => {
      onSaveRef.current?.();
    });

    // Ctrl+Shift+F — Format document
    editor.addCommand(
      monaco.KeyMod.CtrlCmd | monaco.KeyMod.Shift | monaco.KeyCode.KeyF,
      () => {
        editor.getAction('editor.action.formatDocument')?.run();
      }
    );

    // Ctrl+D — Add selection to next find match
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyD, () => {
      editor.getAction('editor.action.addSelectionToNextFindMatch')?.run();
    });

    // Ctrl+/ — Toggle line comment
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Slash, () => {
      editor.getAction('editor.action.commentLine')?.run();
    });

    // Cursor position tracking
    editor.onDidChangeCursorPosition((e) => {
      onCursorChange?.(e.position.lineNumber, e.position.column);
    });

    // Expose the instance so the IDE can run editor actions (e.g. format-document).
    onEditorMount?.(editor);

    // Apply any navigation requested before the editor mounted (first-open from Problems/Search).
    const pending = revealPositionRef.current;
    if (pending) {
      editor.setPosition({ lineNumber: pending.line, column: pending.column });
      editor.revealLineInCenter(pending.line);
    }

    editor.focus();
  }, [onCursorChange, onEditorMount]);

  const handleChange = useCallback((val: string | undefined) => {
    onChange(val ?? '');
  }, [onChange]);

  const monacoLanguage = language === 'hcl' || language === 'terraform' ? 'hcl' : language;

  if (!editorReady) {
    return (
      <div className={styles.editorContainer}>
        <div className={styles.editorLoading}>Loading editor…</div>
      </div>
    );
  }

  return (
    <div className={styles.editorContainer}>
      <Editor
        height="100%"
        width="100%"
        language={monacoLanguage}
        value={value}
        theme={editorTheme}
        onChange={handleChange}
        beforeMount={handleBeforeMount}
        onMount={handleMount}
        options={{
          readOnly,
          minimap: { enabled: true, scale: 1 },
          wordWrap: 'on',
          fontSize: monacoOptions.fontSize,
          fontFamily: "'JetBrains Mono', 'Fira Code', 'Cascadia Code', Consolas, monospace",
          fontLigatures: true,
          lineNumbers: 'on',
          renderWhitespace: 'selection',
          bracketPairColorization: { enabled: true, independentColorPoolPerBracketType: true },
          guides: { bracketPairs: true, indentation: true, highlightActiveIndentation: true },
          autoClosingBrackets: 'always',
          autoClosingQuotes: 'always',
          autoIndent: 'full',
          formatOnPaste: true,
          formatOnType: true,
          scrollBeyondLastLine: false,
          smoothScrolling: true,
          cursorBlinking: 'smooth',
          cursorSmoothCaretAnimation: 'on',
          padding: { top: 8, bottom: 8 },
          suggest: {
            showWords: true,
            showSnippets: true,
            showKeywords: true,
            showFunctions: true,
            insertMode: 'replace',
            preview: true,
          },
          quickSuggestions: { other: true, comments: false, strings: true },
          tabSize: monacoOptions.tabSize,
          // Honor the user's configured tab size rather than guessing from file content (Req 11.2).
          detectIndentation: false,
          folding: true,
          foldingStrategy: 'indentation',
          showFoldingControls: 'mouseover',
          matchBrackets: 'always',
          renderLineHighlight: 'all',
          occurrencesHighlight: 'singleFile',
          selectionHighlight: true,
          links: true,
          colorDecorators: true,
          mouseWheelZoom: true,
          stickyScroll: { enabled: true },
          inlineSuggest: { enabled: true },
          parameterHints: { enabled: true },
        }}
      />
    </div>
  );
};

export default MonacoEditorComponent;
