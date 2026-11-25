import React from 'react';
import ReactMarkdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import { PrismLight as SyntaxHighlighter } from 'react-syntax-highlighter';
import hcl from 'react-syntax-highlighter/dist/esm/languages/prism/hcl';
import json from 'react-syntax-highlighter/dist/esm/languages/prism/json';
import yaml from 'react-syntax-highlighter/dist/esm/languages/prism/yaml';
import bash from 'react-syntax-highlighter/dist/esm/languages/prism/bash';
import { oneDark } from 'react-syntax-highlighter/dist/esm/styles/prism';
import './MarkdownMessage.css';

// Register only the languages the platform cares about (Requirement 12.2).
SyntaxHighlighter.registerLanguage('hcl', hcl);
SyntaxHighlighter.registerLanguage('terraform', hcl);
SyntaxHighlighter.registerLanguage('tf', hcl);
SyntaxHighlighter.registerLanguage('json', json);
SyntaxHighlighter.registerLanguage('yaml', yaml);
SyntaxHighlighter.registerLanguage('yml', yaml);
SyntaxHighlighter.registerLanguage('bash', bash);
SyntaxHighlighter.registerLanguage('sh', bash);
SyntaxHighlighter.registerLanguage('shell', bash);

const codeStyle = {
  margin: '6px 0',
  borderRadius: '6px',
  fontSize: '11.5px',
  padding: '10px 12px',
  background: '#0d0d0d',
} as const;

export interface MarkdownMessageProps {
  content: string;
}

/**
 * Renders AI chat responses as full markdown with GitHub-flavored extensions
 * (tables, strikethrough) and syntax-highlighted fenced code blocks.
 *
 * Validates Requirements 12.1 (markdown), 12.2 (fenced code highlighting),
 * 12.3 (inline code styling).
 */
const MarkdownMessage: React.FC<MarkdownMessageProps> = ({ content }) => {
  return (
    <div className="markdownBody">
      <ReactMarkdown
        remarkPlugins={[remarkGfm]}
        components={{
          code({ className, children, ...rest }) {
            const match = /language-([\w-]+)/.exec(className || '');
            const text = String(children).replace(/\n$/, '');

            // Fenced block with an explicit language -> syntax highlight.
            if (match) {
              return (
                <SyntaxHighlighter
                  language={match[1].toLowerCase()}
                  style={oneDark}
                  PreTag="div"
                  customStyle={codeStyle}
                  wrapLongLines
                >
                  {text}
                </SyntaxHighlighter>
              );
            }

            // Fenced block without a language -> plain highlighted block.
            if (text.includes('\n')) {
              return (
                <SyntaxHighlighter
                  language="text"
                  style={oneDark}
                  PreTag="div"
                  customStyle={codeStyle}
                  wrapLongLines
                >
                  {text}
                </SyntaxHighlighter>
              );
            }

            // Inline code (Requirement 12.3).
            return (
              <code className="inlineCode" {...rest}>
                {children}
              </code>
            );
          },
          a({ href, children, ...rest }) {
            return (
              <a href={href} target="_blank" rel="noopener noreferrer" {...rest}>
                {children}
              </a>
            );
          },
          table({ children, ...rest }) {
            return (
              <div className="tableWrap">
                <table {...rest}>{children}</table>
              </div>
            );
          },
        }}
      >
        {content}
      </ReactMarkdown>
    </div>
  );
};

export default MarkdownMessage;
