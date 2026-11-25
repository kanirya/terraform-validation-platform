using System.Text;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// A small, dependency-free recursive-descent parser for the subset of HashiCorp Configuration
/// Language (HCL) that the Studio generates and commonly imports: <c>resource</c>/other blocks,
/// attributes, strings, numbers, booleans, <c>null</c>, lists, objects, resource traversals
/// (e.g. <c>aws_vpc.main.id</c>), function calls (captured as raw expressions), heredocs, and
/// line/block comments.
///
/// The parser produces a structural AST (<see cref="HclBody"/>) and never interprets meaning; the
/// mapping to design nodes/edges lives in <c>TerraformImporter</c>. On a syntax error it throws
/// <see cref="HclParseException"/> carrying the 1-based line/column of the failure so callers can
/// abort the import with a located error (Requirement 8.5).
/// </summary>
public sealed class HclParser
{
    private readonly List<Token> _tokens;
    private int _pos;

    private HclParser(List<Token> tokens)
    {
        _tokens = tokens;
        _pos = 0;
    }

    /// <summary>
    /// Parses the supplied HCL text into a structural AST.
    /// </summary>
    /// <exception cref="HclParseException">Thrown when the input is syntactically invalid.</exception>
    public static HclBody Parse(string hcl)
    {
        var tokens = new Lexer(hcl ?? string.Empty).Tokenize();
        var parser = new HclParser(tokens);
        var body = parser.ParseBody(topLevel: true);
        parser.Expect(TokenKind.Eof);
        return body;
    }

    // --- Recursive-descent grammar ---

    private HclBody ParseBody(bool topLevel)
    {
        var items = new List<HclItem>();

        while (true)
        {
            var tok = Peek();
            if (tok.Kind == TokenKind.Eof)
            {
                if (topLevel)
                    break;

                throw Error(tok, "unexpected end of input; expected '}'");
            }

            if (tok.Kind == TokenKind.RBrace)
            {
                if (topLevel)
                    throw Error(tok, "unexpected '}' at top level");

                break;
            }

            items.Add(ParseItem());
        }

        return new HclBody(items);
    }

    private HclItem ParseItem()
    {
        var identTok = Peek();
        if (identTok.Kind != TokenKind.Identifier && identTok.Kind != TokenKind.String)
            throw Error(identTok, $"expected an identifier to begin an attribute or block but found '{identTok.Text}'");

        var name = identTok.Text;
        Advance();

        var next = Peek();

        // attribute:  name = expr
        if (next.Kind == TokenKind.Equals)
        {
            Advance();
            var value = ParseExpression();
            return new HclAttribute(name, value, identTok.Line, identTok.Column);
        }

        // block:  name label* { body }
        var labels = new List<string>();
        while (Peek().Kind is TokenKind.String or TokenKind.Identifier)
        {
            labels.Add(Peek().Text);
            Advance();
        }

        Expect(TokenKind.LBrace);
        var body = ParseBody(topLevel: false);
        Expect(TokenKind.RBrace);
        return new HclBlock(name, labels, body, identTok.Line, identTok.Column);
    }

    private HclExpr ParseExpression()
    {
        var tok = Peek();

        switch (tok.Kind)
        {
            case TokenKind.String:
                Advance();
                return new HclStringExpr(tok.Text);

            case TokenKind.Heredoc:
                Advance();
                return new HclStringExpr(tok.Text);

            case TokenKind.Number:
                Advance();
                return new HclNumberExpr(tok.Text);

            case TokenKind.LBracket:
                return ParseList();

            case TokenKind.LBrace:
                return ParseObject();

            case TokenKind.Identifier:
                return ParseIdentifierExpression();

            default:
                throw Error(tok, $"unexpected token '{tok.Text}' while parsing a value");
        }
    }

    private HclExpr ParseIdentifierExpression()
    {
        var first = Peek();
        Advance();

        switch (first.Text)
        {
            case "true":
                return new HclBoolExpr(true);
            case "false":
                return new HclBoolExpr(false);
            case "null":
                return new HclNullExpr();
        }

        // Function call: capture the whole call (including balanced parens) as a raw expression.
        if (Peek().Kind == TokenKind.LParen)
        {
            var raw = new StringBuilder(first.Text);
            raw.Append(CaptureBalanced(TokenKind.LParen, TokenKind.RParen));
            return new HclRawExpr(raw.ToString());
        }

        // Traversal: ident ('.' (ident | number | '*'))*  with optional index brackets.
        var parts = new List<string> { first.Text };
        var rawText = new StringBuilder(first.Text);

        while (true)
        {
            if (Peek().Kind == TokenKind.Dot)
            {
                Advance();
                rawText.Append('.');
                var seg = Peek();
                if (seg.Kind is TokenKind.Identifier or TokenKind.Number or TokenKind.Star)
                {
                    parts.Add(seg.Text);
                    rawText.Append(seg.Text);
                    Advance();
                    continue;
                }

                throw Error(seg, $"expected a name after '.' but found '{seg.Text}'");
            }

            if (Peek().Kind == TokenKind.LBracket)
            {
                // Index expression, e.g. aws_subnet.web[0]; keep it in the raw text only.
                rawText.Append(CaptureBalanced(TokenKind.LBracket, TokenKind.RBracket));
                continue;
            }

            break;
        }

        return new HclTraversalExpr(parts, rawText.ToString());
    }

    private HclExpr ParseList()
    {
        Expect(TokenKind.LBracket);
        var items = new List<HclExpr>();

        while (Peek().Kind != TokenKind.RBracket)
        {
            if (Peek().Kind == TokenKind.Eof)
                throw Error(Peek(), "unterminated list; expected ']'");

            items.Add(ParseExpression());

            if (Peek().Kind == TokenKind.Comma)
            {
                Advance();
                continue;
            }

            if (Peek().Kind != TokenKind.RBracket)
                throw Error(Peek(), $"expected ',' or ']' in list but found '{Peek().Text}'");
        }

        Expect(TokenKind.RBracket);
        return new HclListExpr(items);
    }

    private HclExpr ParseObject()
    {
        Expect(TokenKind.LBrace);
        var entries = new List<HclObjectEntry>();

        while (Peek().Kind != TokenKind.RBrace)
        {
            var keyTok = Peek();
            if (keyTok.Kind == TokenKind.Eof)
                throw Error(keyTok, "unterminated object; expected '}'");

            if (keyTok.Kind != TokenKind.Identifier && keyTok.Kind != TokenKind.String)
                throw Error(keyTok, $"expected an object key but found '{keyTok.Text}'");

            var key = keyTok.Text;
            Advance();

            // HCL object entries separate key and value with '=' (generated) or ':' (JSON-ish).
            if (Peek().Kind is TokenKind.Equals or TokenKind.Colon)
                Advance();
            else
                throw Error(Peek(), $"expected '=' after object key '{key}' but found '{Peek().Text}'");

            var value = ParseExpression();
            entries.Add(new HclObjectEntry(key, value));

            // Entries may be separated by commas or just newlines (already handled by the lexer).
            if (Peek().Kind == TokenKind.Comma)
                Advance();
        }

        Expect(TokenKind.RBrace);
        return new HclObjectExpr(entries);
    }

    /// <summary>
    /// Consumes a balanced <paramref name="open"/>/<paramref name="close"/> group and returns its
    /// approximate raw text (used for function calls and index expressions we do not interpret).
    /// </summary>
    private string CaptureBalanced(TokenKind open, TokenKind close)
    {
        var sb = new StringBuilder();
        Expect(open);
        sb.Append(open == TokenKind.LParen ? '(' : '[');

        var depth = 1;
        while (depth > 0)
        {
            var tok = Peek();
            if (tok.Kind == TokenKind.Eof)
                throw Error(tok, "unterminated expression");

            if (tok.Kind == open)
                depth++;
            else if (tok.Kind == close)
                depth--;

            if (depth == 0)
            {
                Advance();
                sb.Append(close == TokenKind.RParen ? ')' : ']');
                break;
            }

            sb.Append(tok.Kind == TokenKind.String ? $"\"{tok.Text}\"" : tok.Text);
            Advance();
        }

        return sb.ToString();
    }

    // --- Token cursor helpers ---

    private Token Peek() => _tokens[_pos];

    private void Advance()
    {
        if (_pos < _tokens.Count - 1)
            _pos++;
    }

    private void Expect(TokenKind kind)
    {
        var tok = Peek();
        if (tok.Kind != kind)
            throw Error(tok, $"expected {Describe(kind)} but found '{tok.Text}'");

        if (kind != TokenKind.Eof)
            Advance();
    }

    private static string Describe(TokenKind kind) => kind switch
    {
        TokenKind.LBrace => "'{'",
        TokenKind.RBrace => "'}'",
        TokenKind.LBracket => "'['",
        TokenKind.RBracket => "']'",
        TokenKind.Equals => "'='",
        TokenKind.Eof => "end of input",
        _ => kind.ToString()
    };

    private static HclParseException Error(Token tok, string message)
        => new(message, tok.Line, tok.Column);

    // --- Lexer ---

    private enum TokenKind
    {
        Identifier, String, Heredoc, Number,
        LBrace, RBrace, LBracket, RBracket, LParen, RParen,
        Equals, Comma, Dot, Colon, Star, Eof
    }

    private readonly record struct Token(TokenKind Kind, string Text, int Line, int Column);

    private sealed class Lexer
    {
        private readonly string _src;
        private int _i;
        private int _line = 1;
        private int _col = 1;

        public Lexer(string src) => _src = src;

        public List<Token> Tokenize()
        {
            var tokens = new List<Token>();

            while (true)
            {
                SkipTrivia();
                if (_i >= _src.Length)
                {
                    tokens.Add(new Token(TokenKind.Eof, "<eof>", _line, _col));
                    return tokens;
                }

                var startLine = _line;
                var startCol = _col;
                var c = _src[_i];

                switch (c)
                {
                    case '{': Consume(); tokens.Add(new Token(TokenKind.LBrace, "{", startLine, startCol)); break;
                    case '}': Consume(); tokens.Add(new Token(TokenKind.RBrace, "}", startLine, startCol)); break;
                    case '[': Consume(); tokens.Add(new Token(TokenKind.LBracket, "[", startLine, startCol)); break;
                    case ']': Consume(); tokens.Add(new Token(TokenKind.RBracket, "]", startLine, startCol)); break;
                    case '(': Consume(); tokens.Add(new Token(TokenKind.LParen, "(", startLine, startCol)); break;
                    case ')': Consume(); tokens.Add(new Token(TokenKind.RParen, ")", startLine, startCol)); break;
                    case '=': Consume(); tokens.Add(new Token(TokenKind.Equals, "=", startLine, startCol)); break;
                    case ',': Consume(); tokens.Add(new Token(TokenKind.Comma, ",", startLine, startCol)); break;
                    case '.': Consume(); tokens.Add(new Token(TokenKind.Dot, ".", startLine, startCol)); break;
                    case ':': Consume(); tokens.Add(new Token(TokenKind.Colon, ":", startLine, startCol)); break;
                    case '*': Consume(); tokens.Add(new Token(TokenKind.Star, "*", startLine, startCol)); break;
                    case '"': tokens.Add(ReadString(startLine, startCol)); break;
                    case '<' when Peek(1) == '<': tokens.Add(ReadHeredoc(startLine, startCol)); break;
                    default:
                        if (c == '-' && char.IsDigit(Peek(1)) || char.IsDigit(c))
                            tokens.Add(ReadNumber(startLine, startCol));
                        else if (IsIdentStart(c))
                            tokens.Add(ReadIdentifier(startLine, startCol));
                        else
                            throw new HclParseException($"unexpected character '{c}'", startLine, startCol);
                        break;
                }
            }
        }

        private Token ReadString(int line, int col)
        {
            Consume(); // opening quote
            var sb = new StringBuilder();

            while (true)
            {
                if (_i >= _src.Length)
                    throw new HclParseException("unterminated string literal", line, col);

                var c = _src[_i];

                if (c == '\\')
                {
                    Consume();
                    if (_i >= _src.Length)
                        throw new HclParseException("unterminated string escape", line, col);

                    var esc = _src[_i];
                    sb.Append(esc switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '"' => '"',
                        '\\' => '\\',
                        _ => esc
                    });
                    Consume();
                    continue;
                }

                if (c == '"')
                {
                    Consume();
                    return new Token(TokenKind.String, sb.ToString(), line, col);
                }

                if (c == '\n')
                    throw new HclParseException("unterminated string literal", line, col);

                sb.Append(c);
                Consume();
            }
        }

        private Token ReadHeredoc(int line, int col)
        {
            Consume(); // first '<'
            Consume(); // second '<'

            if (_i < _src.Length && _src[_i] == '-')
                Consume(); // '<<-' indented heredoc

            var marker = new StringBuilder();
            while (_i < _src.Length && IsIdentPart(_src[_i]))
            {
                marker.Append(_src[_i]);
                Consume();
            }

            if (marker.Length == 0)
                throw new HclParseException("heredoc is missing a delimiter", line, col);

            // Skip to end of the opening line.
            while (_i < _src.Length && _src[_i] != '\n')
                Consume();
            if (_i < _src.Length)
                Consume(); // consume newline

            var delimiter = marker.ToString();
            var content = new StringBuilder();

            while (true)
            {
                if (_i >= _src.Length)
                    throw new HclParseException($"unterminated heredoc; expected closing '{delimiter}'", line, col);

                // Read one line.
                var lineStart = _i;
                var sbLine = new StringBuilder();
                while (_i < _src.Length && _src[_i] != '\n')
                {
                    sbLine.Append(_src[_i]);
                    Consume();
                }

                var raw = sbLine.ToString();
                if (raw.Trim() == delimiter)
                {
                    if (_i < _src.Length)
                        Consume(); // consume trailing newline
                    return new Token(TokenKind.Heredoc, content.ToString(), line, col);
                }

                content.Append(raw);
                if (_i < _src.Length)
                {
                    content.Append('\n');
                    Consume(); // newline
                }

                _ = lineStart;
            }
        }

        private Token ReadNumber(int line, int col)
        {
            var sb = new StringBuilder();
            if (_src[_i] == '-')
            {
                sb.Append('-');
                Consume();
            }

            while (_i < _src.Length)
            {
                var c = _src[_i];
                if (char.IsDigit(c) || c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-')
                {
                    sb.Append(c);
                    Consume();
                }
                else
                {
                    break;
                }
            }

            return new Token(TokenKind.Number, sb.ToString(), line, col);
        }

        private Token ReadIdentifier(int line, int col)
        {
            var sb = new StringBuilder();
            while (_i < _src.Length && IsIdentPart(_src[_i]))
            {
                sb.Append(_src[_i]);
                Consume();
            }

            return new Token(TokenKind.Identifier, sb.ToString(), line, col);
        }

        private void SkipTrivia()
        {
            while (_i < _src.Length)
            {
                var c = _src[_i];

                if (c is ' ' or '\t' or '\r' or '\n')
                {
                    Consume();
                    continue;
                }

                // Line comments: # ... and // ...
                if (c == '#' || (c == '/' && Peek(1) == '/'))
                {
                    while (_i < _src.Length && _src[_i] != '\n')
                        Consume();
                    continue;
                }

                // Block comment: /* ... */
                if (c == '/' && Peek(1) == '*')
                {
                    Consume();
                    Consume();
                    while (_i < _src.Length && !(_src[_i] == '*' && Peek(1) == '/'))
                        Consume();
                    if (_i < _src.Length)
                    {
                        Consume();
                        Consume();
                    }
                    continue;
                }

                break;
            }
        }

        private char Peek(int ahead)
            => _i + ahead < _src.Length ? _src[_i + ahead] : '\0';

        private void Consume()
        {
            if (_i >= _src.Length)
                return;

            if (_src[_i] == '\n')
            {
                _line++;
                _col = 1;
            }
            else
            {
                _col++;
            }

            _i++;
        }

        private static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';
        private static bool IsIdentPart(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '-';
    }
}

/// <summary>Thrown by <see cref="HclParser"/> when the input HCL is syntactically invalid.</summary>
public sealed class HclParseException : Exception
{
    public int Line { get; }
    public int Column { get; }

    public HclParseException(string message, int line, int column) : base(message)
    {
        Line = line;
        Column = column;
    }
}

// --- AST ---

/// <summary>The top-level body of an HCL document: an ordered list of attributes and blocks.</summary>
public sealed record HclBody(IReadOnlyList<HclItem> Items);

/// <summary>An attribute (<c>name = value</c>) or a block within a body.</summary>
public abstract record HclItem;

/// <summary>An attribute assignment, e.g. <c>cidr_block = "10.0.0.0/16"</c>.</summary>
public sealed record HclAttribute(string Name, HclExpr Value, int Line, int Column) : HclItem;

/// <summary>A block, e.g. <c>resource "aws_vpc" "main" { ... }</c> or a nested <c>ingress { ... }</c>.</summary>
public sealed record HclBlock(string Type, IReadOnlyList<string> Labels, HclBody Body, int Line, int Column) : HclItem;

/// <summary>An HCL expression (value).</summary>
public abstract record HclExpr;

public sealed record HclStringExpr(string Value) : HclExpr;
public sealed record HclNumberExpr(string Raw) : HclExpr;
public sealed record HclBoolExpr(bool Value) : HclExpr;
public sealed record HclNullExpr : HclExpr;
public sealed record HclListExpr(IReadOnlyList<HclExpr> Items) : HclExpr;
public sealed record HclObjectExpr(IReadOnlyList<HclObjectEntry> Entries) : HclExpr;
public sealed record HclObjectEntry(string Key, HclExpr Value);

/// <summary>
/// A traversal such as <c>aws_vpc.main.id</c> or <c>var.region</c>. <see cref="Parts"/> holds the
/// dotted segments; <see cref="Raw"/> is the reconstructed source text (including any index).
/// </summary>
public sealed record HclTraversalExpr(IReadOnlyList<string> Parts, string Raw) : HclExpr;

/// <summary>An expression captured verbatim (function calls, index expressions) we do not interpret.</summary>
public sealed record HclRawExpr(string Text) : HclExpr;
