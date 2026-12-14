using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace T2D.Cli;

/// <summary>
/// Recovery helpers for shell→CLI argument mangling (ISS-013).
///
/// Windows PowerShell 5.1 (and PowerShell 7 in its legacy passing modes) strips
/// embedded double quotes from native arguments that contain spaces while it
/// builds the command line — measured: <c>{"name":"Untitled Map"}</c> reaches
/// the process as the raw line <c>"{name:Untitled Map}"</c>, so the quotes are
/// unrecoverable by slicing. Recovery therefore has two rungs: slice the raw
/// command line for shapes where the quotes do survive, and conservatively
/// repair the flat eaten-quote shape otherwise.
/// </summary>
internal static class PayloadRecovery
{
    /// <summary>
    /// Reassembles an inline payload that the shell split into several argv
    /// entries (quotes intact; the split points sit at the original spaces).
    /// </summary>
    public static string JoinSplitArgs(IReadOnlyList<string> pieces) => string.Join(" ", pieces);

    /// <summary>
    /// Slices the raw payload text out of <paramref name="rawCommandLine"/>:
    /// everything after the <c>&lt;verb&gt; &lt;commandId&gt;</c> tokens, with
    /// one enclosing quote pair (left by the shell around the whole value)
    /// removed. Returns null when the tokens cannot be located or nothing
    /// follows them.
    /// </summary>
    public static string? SliceFromCommandLine(string rawCommandLine, string verb, string commandId)
    {
        var searchStart = 0;
        while (true)
        {
            var verbStart = IndexOfToken(rawCommandLine, verb, searchStart);
            if (verbStart < 0)
            {
                return null;
            }

            var afterVerb = verbStart + verb.Length;
            var idStart = IndexOfToken(rawCommandLine, commandId, afterVerb);
            if (idStart >= 0 && IsOnlyWhitespaceBetween(rawCommandLine, afterVerb, idStart))
            {
                var remainder = rawCommandLine[(idStart + commandId.Length)..].Trim();
                if (remainder.Length == 0)
                {
                    return null;
                }

                // The shell wraps the entire value in one quote pair; the text
                // inside it is the payload the user wrote, outer quotes aside.
                if (remainder.Length >= 2 && remainder[0] == '"' && remainder[^1] == '"')
                {
                    remainder = remainder[1..^1].Trim();
                }

                return remainder.Length > 0 ? remainder : null;
            }

            // This verb occurrence is not the invocation site (e.g. inside the
            // executable path); keep scanning after it.
            searchStart = afterVerb;
        }
    }

    /// <summary>
    /// Parses a candidate payload as JSON. Besides the text as-is, tolerates
    /// the escaped-quote residue (<c>\"</c> or <c>""</c> for <c>"</c>) some
    /// shells leave behind when quoting is lost elsewhere — each variant is
    /// only used when it actually parses. Returns false with the first parse
    /// error when no form is valid JSON.
    /// </summary>
    public static bool TryParseJson(string candidate, out JsonElement parsed, out string? error)
    {
        if (TryParse(candidate, out parsed, out error))
        {
            return true;
        }

        if (candidate.Contains("\\\"", StringComparison.Ordinal)
            && TryParse(candidate.Replace("\\\"", "\""), out parsed, out _))
        {
            error = null;
            return true;
        }

        if (candidate.Contains("\"\"", StringComparison.Ordinal)
            && TryParse(candidate.Replace("\"\"", "\""), out parsed, out _))
        {
            error = null;
            return true;
        }

        parsed = default;
        return false;
    }

    /// <summary>
    /// Last-resort repair for the Windows PowerShell 5.1 quote-eating shape
    /// (measured, not assumed): PS 5.1 consumes embedded double quotes while
    /// building the native command line, so <c>{"name":"Untitled Map"}</c>
    /// reaches the process as <c>{name:Untitled Map}</c> — the quotes are gone
    /// even from the raw command line. Repairs only the conservative flat
    /// single-key shape (bare identifier key, simple scalar value); anything
    /// nested, multi-key, or structurally ambiguous stays invalid so a complex
    /// payload fails loudly instead of dispatching wrong data. Returns the
    /// repaired JSON text, or null when the shape is not repairable.
    /// </summary>
    public static string? RepairPowerShellEatenQuotes(string candidate)
    {
        var trimmed = candidate.Trim();
        var repaired = RepairFlatSingleKeyObject(trimmed);
        if (repaired is not null)
        {
            return repaired;
        }

        // Wrapper residue from a split payload: a stray quote lodged just
        // before the closing brace ({"name":"A B"} -> pieces -> {name:A B"}).
        if (trimmed.Length > 2 && trimmed[^1] == '}' && trimmed[^2] == '"')
        {
            repaired = RepairFlatSingleKeyObject(trimmed[..^2] + "}");
        }

        return repaired;
    }

    private static string? RepairFlatSingleKeyObject(string candidate)
    {
        var match = Regex.Match(
            candidate,
            @"^\{\s*(?<key>[A-Za-z_][A-Za-z0-9_-]*)\s*:\s*(?<value>[^,:\{\}\[\]""']*)\s*\}$",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        var value = match.Groups["value"].Value;
        if (value.Trim().Length == 0)
        {
            return null;
        }

        var repairedValue =
            value is "true" or "false" or "null"
            || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                ? value
                : $"\"{value}\"";

        return $"{{\"{match.Groups["key"].Value}\":{repairedValue}}}";
    }

    private static bool TryParse(string text, out JsonElement parsed, out string? error)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            parsed = document.RootElement.Clone();
            error = null;
            return true;
        }
        catch (JsonException exception)
        {
            parsed = default;
            error = exception.Message;
            return false;
        }
    }

    /// <summary>Index of <paramref name="token"/> as a whitespace-delimited token at/after <paramref name="start"/>; -1 when absent.</summary>
    private static int IndexOfToken(string text, string token, int start)
    {
        var from = start - 1;
        while ((from = text.IndexOf(token, from + 1, StringComparison.Ordinal)) >= 0)
        {
            var beforeOk = from == 0 || char.IsWhiteSpace(text[from - 1]);
            var end = from + token.Length;
            var afterOk = end >= text.Length || char.IsWhiteSpace(text[end]);
            if (beforeOk && afterOk)
            {
                return from;
            }
        }

        return -1;
    }

    private static bool IsOnlyWhitespaceBetween(string text, int start, int end)
    {
        for (var index = start; index < end; index++)
        {
            if (!char.IsWhiteSpace(text[index]))
            {
                return false;
            }
        }

        return true;
    }
}
