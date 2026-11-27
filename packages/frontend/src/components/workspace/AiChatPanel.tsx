import React, { useState, useRef, useEffect } from 'react';
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { sendAiChatMessage, getAiConversation, clearAiConversation, type AiMessage } from '../../api/client';
import styles from './AiChatPanel.module.css';
import ModelSelector from './ModelSelector';

interface AiChatPanelProps {
  workspaceId: string;
}

function escapeHtml(text: string): string {
  return text
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

// Chat text comes from users and from the AI model (which can be steered by text inside Terraform
// files), so everything is HTML-escaped first and only http(s) links are turned into anchors.
export function renderMarkdown(md: string): string {
  let html = escapeHtml(md);
  // Fenced code blocks (content is already escaped)
  html = html.replace(/```(\w*)\n([\s\S]*?)```/g, (_, lang, code) => {
    const cls = lang && /^[\w-]+$/.test(lang) ? ` class="language-${lang}"` : '';
    return `<pre><code${cls}>${code}</code></pre>`;
  });
  // Inline code
  html = html.replace(/`([^`]+)`/g, '<code class="inline-code">$1</code>');
  // Headings
  html = html.replace(/^### (.+)$/gm, '<h3>$1</h3>');
  html = html.replace(/^## (.+)$/gm, '<h2>$1</h2>');
  html = html.replace(/^# (.+)$/gm, '<h1>$1</h1>');
  // Bold
  html = html.replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>');
  // Italic
  html = html.replace(/\*(.+?)\*/g, '<em>$1</em>');
  // Links
  html = html.replace(/\[([^\]]+)\]\(([^)\s]+)\)/g, (match, text, url) =>
    /^https?:\/\//i.test(url) ? `<a href="${url}" target="_blank" rel="noopener noreferrer">${text}</a>` : match);
  // Unordered lists
  html = html.replace(/^- (.+)$/gm, '<li>$1</li>');
  html = html.replace(/(<li>.*<\/li>\n?)+/g, '<ul>$&</ul>');
  // Paragraphs
  html = html.replace(/\n\n/g, '</p><p>');
  html = `<p>${html}</p>`;
  html = html.replace(/<p><(h[1-3]|pre|ul)/g, '<$1');
  html = html.replace(/<\/(h[1-3]|pre|ul)><\/p>/g, '</$1>');
  return html;
}

const AiChatPanel: React.FC<AiChatPanelProps> = ({ workspaceId }) => {
  const [input, setInput] = useState('');
  const messagesEndRef = useRef<HTMLDivElement>(null);
  const queryClient = useQueryClient();

  const { data: messages = [] } = useQuery({
    queryKey: ['ai-conversation', workspaceId],
    queryFn: () => getAiConversation(workspaceId),
  });

  const sendMutation = useMutation({
    mutationFn: (message: string) => {
      const provider = localStorage.getItem(`ai_provider_${workspaceId}`) || undefined;
      return sendAiChatMessage(workspaceId, message, provider);
    },
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['ai-conversation', workspaceId] }),
  });

  const clearMutation = useMutation({
    mutationFn: () => clearAiConversation(workspaceId),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['ai-conversation', workspaceId] }),
  });

  useEffect(() => { messagesEndRef.current?.scrollIntoView({ behavior: 'smooth' }); }, [messages]);

  const handleSend = () => {
    const msg = input.trim();
    if (!msg || sendMutation.isPending) return;
    setInput('');
    sendMutation.mutate(msg);
  };

  const handleKeyDown = (e: React.KeyboardEvent) => {
    if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); handleSend(); }
  };

  return (
    <div className={styles.panel}>
      <div className={styles.header}>
        <ModelSelector workspaceId={workspaceId} />
        <button className={styles.clearBtn} onClick={() => clearMutation.mutate()} title="Clear conversation">🗑️</button>
      </div>

      <div className={styles.messages}>
        {messages.map((msg: AiMessage, i: number) => (
          <div key={i} className={`${styles.message} ${styles[msg.role]}`}>
            <div className={styles.messageRole}>{msg.role === 'user' ? 'You' : msg.provider || 'AI'}</div>
            {msg.role === 'assistant' ? (
              <div className={styles.messageContent} dangerouslySetInnerHTML={{ __html: renderMarkdown(msg.content) }} />
            ) : (
              <div className={styles.messageContent}>{msg.content}</div>
            )}
          </div>
        ))}
        {sendMutation.isPending && <div className={styles.thinking}>AI is thinking...</div>}
        {sendMutation.isError && (
          <div className={styles.error}>
            Error: {(sendMutation.error as Error).message}. Try switching to a different provider.
          </div>
        )}
        <div ref={messagesEndRef} />
      </div>

      <div className={styles.inputArea}>
        <textarea
          className={styles.input}
          value={input}
          onChange={e => setInput(e.target.value)}
          onKeyDown={handleKeyDown}
          placeholder="Ask about your infrastructure..."
          rows={2}
        />
        <button className={styles.sendBtn} onClick={handleSend} disabled={sendMutation.isPending || !input.trim()}>
          Send
        </button>
      </div>
    </div>
  );
};

export default AiChatPanel;
