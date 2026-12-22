using System.Globalization;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Formula;

internal enum TokenKind
{
    Number,
    String,
    Identifier,
    CellRef,
    Colon,
    Bang,
    Comma,
    LParen,
    RParen,
    Plus,
    Minus,
    Star,
    Slash,
    Caret,
    Amp,
    Eq,
    Neq,
    Lt,
    Lte,
    Gt,
    Gte,
    Eof
}

internal readonly record struct Token(TokenKind Kind, string Text, double NumberValue = 0);

internal static class FormulaLexer
{
    public static List<Token> Tokenize(string input)
    {
        var tokens = new List<Token>();
        var i = 0;
        var len = input.Length;

        while (i < len)
        {
            var ch = input[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (char.IsAsciiDigit(ch) || (ch == '.' && i + 1 < len && char.IsAsciiDigit(input[i + 1])))
            {
                var start = i;
                var hasDot = ch == '.';
                i++;
                while (i < len && (char.IsAsciiDigit(input[i]) || (!hasDot && input[i] == '.')))
                {
                    if (input[i] == '.') hasDot = true;
                    i++;
                }

                // Optional scientific notation exponent (e.g. 1e5, 1.5E-3)
                if (i < len && (input[i] is 'e' or 'E'))
                {
                    var expPos = i + 1;
                    if (expPos < len && (input[expPos] is '+' or '-')) expPos++;
                    if (expPos < len && char.IsAsciiDigit(input[expPos]))
                    {
                        i = expPos + 1;
                        while (i < len && char.IsAsciiDigit(input[i])) i++;
                    }
                }

                var slice = input[start..i];
                if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                    throw new FormatException($"Invalid number literal '{slice}'.");
                tokens.Add(new Token(TokenKind.Number, slice, num));
                continue;
            }

            if (ch == '"')
            {
                i++;
                var chars = new List<char>();
                var closed = false;
                while (i < len)
                {
                    if (input[i] == '"')
                    {
                        if (i + 1 < len && input[i + 1] == '"')
                        {
                            chars.Add('"');
                            i += 2;
                        }
                        else
                        {
                            closed = true;
                            i++;
                            break;
                        }
                    }
                    else
                    {
                        chars.Add(input[i++]);
                    }
                }

                if (!closed)
                    throw new FormatException("Unterminated string literal.");

                tokens.Add(new Token(TokenKind.String, new string(chars.ToArray())));
                continue;
            }

            if (ch == '\'')
            {
                i++;
                var start = i;
                while (i < len && input[i] != '\'') i++;
                if (i >= len) throw new FormatException("Unterminated sheet name.");
                var sheetName = input[start..i];
                i++; // closing '
                tokens.Add(new Token(TokenKind.Identifier, sheetName));
                continue;
            }

            if (char.IsAsciiLetter(ch) || ch == '_' || ch == '$')
            {
                var start = i;
                i++;
                while (i < len && (char.IsAsciiLetterOrDigit(input[i]) || input[i] == '_' || input[i] == '$'))
                    i++;

                var word = input[start..i];
                var cleanRef = word.Replace("$", string.Empty, StringComparison.Ordinal);
                var nextNonSpace = i;
                while (nextNonSpace < len && char.IsWhiteSpace(input[nextNonSpace]))
                    nextNonSpace++;

                var isCall = nextNonSpace < len && input[nextNonSpace] == '(';
                if (!isCall && CellAddress.TryParse(cleanRef, out _))
                    tokens.Add(new Token(TokenKind.CellRef, cleanRef.ToUpperInvariant()));
                else if (word.Contains('$', StringComparison.Ordinal))
                    throw new FormatException($"Invalid cell reference '{word}'.");
                else
                    tokens.Add(new Token(TokenKind.Identifier, word.ToUpperInvariant()));
                continue;
            }

            switch (ch)
            {
                case '+': tokens.Add(new Token(TokenKind.Plus, "+")); i++; break;
                case '-': tokens.Add(new Token(TokenKind.Minus, "-")); i++; break;
                case '*': tokens.Add(new Token(TokenKind.Star, "*")); i++; break;
                case '/': tokens.Add(new Token(TokenKind.Slash, "/")); i++; break;
                case '^': tokens.Add(new Token(TokenKind.Caret, "^")); i++; break;
                case '&': tokens.Add(new Token(TokenKind.Amp, "&")); i++; break;
                case ':': tokens.Add(new Token(TokenKind.Colon, ":")); i++; break;
                case '!': tokens.Add(new Token(TokenKind.Bang, "!")); i++; break;
                case ',': tokens.Add(new Token(TokenKind.Comma, ",")); i++; break;
                case '(': tokens.Add(new Token(TokenKind.LParen, "(")); i++; break;
                case ')': tokens.Add(new Token(TokenKind.RParen, ")")); i++; break;
                case '=': tokens.Add(new Token(TokenKind.Eq, "=")); i++; break;
                case '<':
                    if (i + 1 < len && input[i + 1] == '=') { tokens.Add(new Token(TokenKind.Lte, "<=")); i += 2; }
                    else if (i + 1 < len && input[i + 1] == '>') { tokens.Add(new Token(TokenKind.Neq, "<>")); i += 2; }
                    else { tokens.Add(new Token(TokenKind.Lt, "<")); i++; }
                    break;
                case '>':
                    if (i + 1 < len && input[i + 1] == '=') { tokens.Add(new Token(TokenKind.Gte, ">=")); i += 2; }
                    else { tokens.Add(new Token(TokenKind.Gt, ">")); i++; }
                    break;
                default:
                    throw new FormatException($"Unexpected character '{ch}'.");
            }
        }

        tokens.Add(new Token(TokenKind.Eof, string.Empty));
        return tokens;
    }
}

public abstract record FormulaExpr;
public sealed record NumberExpr(double Value) : FormulaExpr;
public sealed record StringExpr(string Value) : FormulaExpr;
public sealed record BoolExpr(bool Value) : FormulaExpr;
public sealed record CellRefExpr(CellAddress Address) : FormulaExpr;
public sealed record RangeExpr(CellRange Range) : FormulaExpr;
public sealed record SheetCellRefExpr(string SheetName, CellAddress Address) : FormulaExpr;
public sealed record SheetRangeExpr(string SheetName, CellRange Range) : FormulaExpr;
public sealed record UnaryExpr(string Operator, FormulaExpr Operand) : FormulaExpr;
public sealed record BinaryExpr(string Operator, FormulaExpr Left, FormulaExpr Right) : FormulaExpr;
public sealed record CallExpr(string FunctionName, IReadOnlyList<FormulaExpr> Arguments) : FormulaExpr;

/// <summary>
/// Recursive-descent parser for Excel-style formulas (with standard precedence).
/// </summary>
public sealed class FormulaParser
{
    private readonly List<Token> _tokens;
    private int _pos;

    private FormulaParser(List<Token> tokens) => _tokens = tokens;

    private Token Current => _tokens[_pos];

    public static FormulaExpr Parse(string formula)
    {
        var body = formula.StartsWith('=') ? formula[1..] : formula;
        var tokens = FormulaLexer.Tokenize(body);
        var parser = new FormulaParser(tokens);
        var expr = parser.ParseComparison();
        if (parser.Current.Kind != TokenKind.Eof)
            throw new FormatException($"Unexpected token '{parser.Current.Text}'.");
        return expr;
    }

    public static HashSet<CellAddress> CollectReferences(FormulaExpr expr)
    {
        var refs = new HashSet<CellAddress>();
        Visit(expr, refs);
        return refs;

        static void Visit(FormulaExpr node, HashSet<CellAddress> acc)
        {
            switch (node)
            {
                case CellRefExpr c:
                    acc.Add(c.Address);
                    break;
                case RangeExpr r:
                    // Cap dependency expansion so full-column Excel ranges (e.g. A1:A1048576) never OOM.
                    var count = 0;
                    foreach (var cell in r.Range.Expand())
                    {
                        acc.Add(cell);
                        if (++count >= 10000) break;
                    }
                    break;
                case UnaryExpr u:
                    Visit(u.Operand, acc);
                    break;
                case BinaryExpr b:
                    Visit(b.Left, acc);
                    Visit(b.Right, acc);
                    break;
                case CallExpr call:
                    foreach (var arg in call.Arguments)
                        Visit(arg, acc);
                    break;
            }
        }
    }

    private FormulaExpr ParseComparison()
    {
        var left = ParseConcat();
        while (Current.Kind is TokenKind.Eq or TokenKind.Neq or TokenKind.Lt or TokenKind.Lte or TokenKind.Gt or TokenKind.Gte)
        {
            var op = Advance().Text;
            var right = ParseConcat();
            left = new BinaryExpr(op, left, right);
        }
        return left;
    }

    private FormulaExpr ParseConcat()
    {
        var left = ParseAdditive();
        while (Current.Kind == TokenKind.Amp)
        {
            Advance();
            var right = ParseAdditive();
            left = new BinaryExpr("&", left, right);
        }
        return left;
    }

    private FormulaExpr ParseAdditive()
    {
        var left = ParseMultiplicative();
        while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var op = Advance().Text;
            var right = ParseMultiplicative();
            left = new BinaryExpr(op, left, right);
        }
        return left;
    }

    private FormulaExpr ParseMultiplicative()
    {
        var left = ParseUnary();
        while (Current.Kind is TokenKind.Star or TokenKind.Slash)
        {
            var op = Advance().Text;
            var right = ParseUnary();
            left = new BinaryExpr(op, left, right);
        }
        return left;
    }

    private FormulaExpr ParseUnary()
    {
        if (Current.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var op = Advance().Text;
            return new UnaryExpr(op, ParseUnary());
        }
        return ParsePower();
    }

    private FormulaExpr ParsePower()
    {
        var left = ParsePrimary();
        if (Current.Kind == TokenKind.Caret)
        {
            Advance();
            // Right-associative: 2^3^2 == 2^(3^2) == 512
            return new BinaryExpr("^", left, ParseUnary());
        }
        return left;
    }

    private FormulaExpr ParsePrimary()
    {
        var tok = Current;
        switch (tok.Kind)
        {
            case TokenKind.Number:
                Advance();
                return new NumberExpr(tok.NumberValue);

            case TokenKind.String:
                Advance();
                return new StringExpr(tok.Text);

            case TokenKind.CellRef:
                Advance();
                if (Current.Kind == TokenKind.Bang)
                    return ParseSheetRef(tok.Text);
                if (!CellAddress.TryParse(tok.Text, out var start))
                    throw new FormatException($"Invalid cell reference '{tok.Text}'.");
                if (Current.Kind == TokenKind.Colon)
                {
                    Advance();
                    if (Current.Kind != TokenKind.CellRef)
                        throw new FormatException("Expected cell reference after ':'.");
                    var endTok = Advance();
                    if (!CellAddress.TryParse(endTok.Text, out var end))
                        throw new FormatException($"Invalid cell reference '{endTok.Text}'.");
                    return new RangeExpr(new CellRange(start, end));
                }
                return new CellRefExpr(start);

            case TokenKind.Identifier:
                Advance();
                if (Current.Kind == TokenKind.Bang)
                    return ParseSheetRef(tok.Text);
                if (tok.Text == "TRUE") return new BoolExpr(true);
                if (tok.Text == "FALSE") return new BoolExpr(false);
                if (Current.Kind != TokenKind.LParen)
                    throw new FormatException($"Unknown identifier '{tok.Text}'.");
                Advance(); // '('
                var args = new List<FormulaExpr>();
                if (Current.Kind != TokenKind.RParen)
                {
                    args.Add(ParseComparison());
                    while (Current.Kind == TokenKind.Comma)
                    {
                        Advance();
                        args.Add(ParseComparison());
                    }
                }
                if (Current.Kind != TokenKind.RParen)
                    throw new FormatException($"Expected ')' closing '{tok.Text}'.");
                Advance(); // ')'
                return new CallExpr(tok.Text, args);

            case TokenKind.LParen:
                Advance();
                var inner = ParseComparison();
                if (Current.Kind != TokenKind.RParen)
                    throw new FormatException("Missing closing ')'.");
                Advance();
                return inner;

            default:
                throw new FormatException($"Unexpected token '{tok.Text}'.");
        }
    }

    private FormulaExpr ParseSheetRef(string sheetName)
    {
        Advance(); // '!'
        if (Current.Kind != TokenKind.CellRef)
            throw new FormatException($"Expected cell reference after '{sheetName}!'.");
        var startTok = Advance();
        if (!CellAddress.TryParse(startTok.Text, out var start))
            throw new FormatException($"Invalid cell reference '{startTok.Text}'.");
        if (Current.Kind == TokenKind.Colon)
        {
            Advance();
            if (Current.Kind != TokenKind.CellRef)
                throw new FormatException("Expected cell reference after ':'.");
            var endTok = Advance();
            if (!CellAddress.TryParse(endTok.Text, out var end))
                throw new FormatException($"Invalid cell reference '{endTok.Text}'.");
            return new SheetRangeExpr(sheetName, new CellRange(start, end));
        }
        return new SheetCellRefExpr(sheetName, start);
    }

    private Token Advance() => _tokens[_pos++];
}
