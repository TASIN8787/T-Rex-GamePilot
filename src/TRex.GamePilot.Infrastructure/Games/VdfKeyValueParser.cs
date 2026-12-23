using System.Text;
using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Infrastructure.Games;

public sealed class VdfObject
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, VdfObject> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? GetString(string key) => Values.TryGetValue(key, out var val) ? val : null;

    public VdfObject? GetChild(string key) => Children.TryGetValue(key, out var child) ? child : null;
}

/// <summary>
/// Hardened, bounded Valve Data Format (VDF / ACF) parser for Steam libraryfolders.vdf and appmanifest_*.acf.
/// Tolerates malformed inputs cleanly without unbounded recursion or regex catastrophic backtracking.
/// </summary>
public static class VdfKeyValueParser
{
    private const int MaxDepth = 16;
    private const int MaxTokens = 100_000;

    public static OperationResult<VdfObject> Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return OperationResult.Failure<VdfObject>("VDF_EMPTY", "VDF manifest content is empty.");
        }

        var tokenResult = Tokenize(content);
        if (tokenResult.IsFailure)
        {
            return OperationResult.Failure<VdfObject>(tokenResult.Error!);
        }

        var tokens = tokenResult.Value!;
        var index = 0;
        var root = new VdfObject();

        var parseResult = ParseBlock(tokens, ref index, root, depth: 0, expectClosingBrace: false);
        if (parseResult.IsFailure)
        {
            return OperationResult.Failure<VdfObject>(parseResult.Error!);
        }

        if (root.Values.Count == 0 && root.Children.Count == 0)
        {
            return OperationResult.Failure<VdfObject>("VDF_NO_ENTRIES", "VDF manifest contained no valid key-value entries.");
        }

        return OperationResult.Success(root);
    }

    private enum TokenKind { String, OpenBrace, CloseBrace }

    private readonly record struct Token(TokenKind Kind, string Text);

    private static OperationResult<List<Token>> Tokenize(string content)
    {
        var tokens = new List<Token>();
        var i = 0;
        var length = content.Length;

        while (i < length)
        {
            var ch = content[i];

            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (ch == '/' && i + 1 < length && content[i + 1] == '/')
            {
                i += 2;
                while (i < length && content[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (ch == '{')
            {
                tokens.Add(new Token(TokenKind.OpenBrace, "{"));
                i++;
            }
            else if (ch == '}')
            {
                tokens.Add(new Token(TokenKind.CloseBrace, "}"));
                i++;
            }
            else if (ch == '"')
            {
                i++;
                var sb = new StringBuilder();
                var closed = false;
                while (i < length)
                {
                    var c = content[i++];
                    if (c == '\\' && i < length)
                    {
                        var next = content[i++];
                        sb.Append(next switch
                        {
                            '\\' => '\\',
                            '"' => '"',
                            'n' => '\n',
                            't' => '\t',
                            _ => next,
                        });
                    }
                    else if (c == '"')
                    {
                        closed = true;
                        break;
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                if (!closed)
                {
                    return OperationResult.Failure<List<Token>>("VDF_UNTERMINATED_STRING", "Malformed VDF: unterminated quoted string.");
                }

                tokens.Add(new Token(TokenKind.String, sb.ToString()));
            }
            else
            {
                // Unquoted token (rare legacy VDF keys)
                var start = i;
                while (i < length && !char.IsWhiteSpace(content[i]) && content[i] is not '{' and not '}' and not '"')
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.String, content[start..i]));
            }

            if (tokens.Count > MaxTokens)
            {
                return OperationResult.Failure<List<Token>>("VDF_TOO_LARGE", "VDF manifest exceeds maximum supported token limit.");
            }
        }

        return OperationResult.Success(tokens);
    }

    private static OperationResult<bool> ParseBlock(
        List<Token> tokens,
        ref int index,
        VdfObject target,
        int depth,
        bool expectClosingBrace)
    {
        if (depth > MaxDepth)
        {
            return OperationResult.Failure<bool>("VDF_DEPTH_EXCEEDED", "VDF manifest exceeded maximum nesting depth.");
        }

        while (index < tokens.Count)
        {
            var current = tokens[index];
            if (current.Kind == TokenKind.CloseBrace)
            {
                if (!expectClosingBrace)
                {
                    return OperationResult.Failure<bool>("VDF_UNEXPECTED_BRACE", "Malformed VDF: unexpected closing brace.");
                }

                index++;
                return OperationResult.Success(true);
            }

            if (current.Kind != TokenKind.String)
            {
                return OperationResult.Failure<bool>("VDF_EXPECTED_KEY", "Malformed VDF: expected key name.");
            }

            var key = current.Text;
            index++;

            if (index >= tokens.Count)
            {
                return OperationResult.Failure<bool>("VDF_MISSING_VALUE", $"Malformed VDF: missing value for key '{key}'.");
            }

            var valueToken = tokens[index];
            if (valueToken.Kind == TokenKind.String)
            {
                target.Values[key] = valueToken.Text;
                index++;
            }
            else if (valueToken.Kind == TokenKind.OpenBrace)
            {
                index++;
                var child = new VdfObject();
                var childResult = ParseBlock(tokens, ref index, child, depth + 1, expectClosingBrace: true);
                if (childResult.IsFailure)
                {
                    return childResult;
                }

                target.Children[key] = child;
            }
            else
            {
                return OperationResult.Failure<bool>("VDF_UNEXPECTED_TOKEN", $"Malformed VDF: unexpected token after key '{key}'.");
            }
        }

        if (expectClosingBrace)
        {
            return OperationResult.Failure<bool>("VDF_UNCLOSED_BLOCK", "Malformed VDF: missing closing brace.");
        }

        return OperationResult.Success(true);
    }
}
