using System.Globalization;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using MimeKit;
using MimeKit.Utils;

namespace MailMcp.Content;

/// <param name="Cut">The message is longer than the processing limit, so the text is not complete.</param>
public sealed record ExtractedText(string Text, bool Cut, bool QuotedRemoved, int HiddenRemoved, int InvisibleRemoved, bool UnknownCharset)
{
    public static readonly ExtractedText Empty = new("", false, false, 0, 0, false);
}

/// <summary>
/// Turns a text part into plain text. Removing hidden text lowers the chance that a sender can talk to the assistant
/// without the user seeing it. It is not complete: text hidden by a style sheet is kept (residual risk 6).
/// </summary>
public static class TextExtractor
{
    private const int MaxDepth = 200;

    private static readonly HashSet<string> Skipped =
        ["script", "style", "head", "template", "noscript", "svg", "object", "iframe", "select", "textarea", "title"];

    private static readonly HashSet<string> Blocks =
        ["address", "article", "blockquote", "center", "dd", "div", "dl", "dt", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "li", "ol", "p", "pre", "section", "table", "tr", "ul"];

    private static readonly HashSet<string> Spaced = ["p", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "table", "ul", "ol"];

    static TextExtractor() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static ExtractedText Extract(Stream raw, string? transferEncoding, string? charset, bool html, bool cut, bool includeQuoted)
    {
        raw.Position = 0;
        MimeUtils.TryParse(transferEncoding ?? "", out ContentEncoding encoding);
        using var decoded = new MemoryStream();
        new MimeContent(raw, encoding).DecodeTo(decoded);

        var (characters, unknownCharset) = EncodingFor(charset);
        var text = characters.GetString(decoded.GetBuffer(), 0, (int)decoded.Length);
        if (cut)
        {
            // The last character may be incomplete.
            text = text.TrimEnd('�');
        }

        var hidden = 0;
        if (html)
        {
            text = FromHtml(text, ref hidden);
        }

        text = Tidy(RemoveInvisible(text, out var invisible));
        var quotedRemoved = false;
        if (!includeQuoted)
        {
            (text, quotedRemoved) = RemoveQuoted(text);
        }

        return new ExtractedText(text, cut, quotedRemoved, hidden, invisible, unknownCharset);
    }

    /// <summary>Also finds the style of Outlook, which repeats the headers instead of marking each line.</summary>
    public static bool HasQuoted(string text) => text.Split('\n').Any(l => l.StartsWith('>') || QuotedHeaders.Any(l.StartsWith));

    private static readonly string[] QuotedHeaders = ["From: ", "Fra: ", "Von: ", "De : ", "De: ", "Från: "];

    private static (Encoding, bool Unknown) EncodingFor(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset) || charset.Equals("us-ascii", StringComparison.OrdinalIgnoreCase))
        {
            return (Encoding.UTF8, false);
        }

        try
        {
            return (Encoding.GetEncoding(charset.Trim().Trim('"')), false);
        }
        catch (ArgumentException)
        {
            return (Encoding.UTF8, true);
        }
    }

    private static string FromHtml(string html, ref int hidden)
    {
        using var document = new HtmlParser().ParseDocument(html);
        var output = new StringBuilder();
        if (document.Body is { } body)
        {
            Walk(body, output, depth: 0, zeroSize: false, quote: 0, ref hidden);
        }

        return output.ToString();
    }

    private static void Walk(INode node, StringBuilder output, int depth, bool zeroSize, int quote, ref int hidden)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is IText text)
            {
                if (!zeroSize)
                {
                    AppendText(output, text.Data, quote);
                }
                else if (!string.IsNullOrWhiteSpace(text.Data))
                {
                    hidden++;
                }

                continue;
            }

            if (child is not IElement element || Skipped.Contains(element.LocalName))
            {
                continue;
            }

            var name = element.LocalName;
            var style = StyleOf(element);
            if (element.HasAttribute("hidden") || IsHidden(style) || depth >= MaxDepth)
            {
                if (!string.IsNullOrWhiteSpace(element.TextContent))
                {
                    hidden++;
                }

                continue;
            }

            if (name == "br")
            {
                output.Append('\n');
                continue;
            }

            // A newsletter may set size 0 on a cell and a normal size inside it, so the innermost value counts.
            var childZero = style.TryGetValue("font-size", out var size) ? IsZero(size) : zeroSize;
            var childQuote = name == "blockquote" || element.ClassList.Contains("gmail_quote") ? quote + 1 : quote;
            if (Blocks.Contains(name))
            {
                StartLine(output);
            }
            else if (name is "td" or "th" && output.Length > 0 && output[^1] is not ('\n' or ' '))
            {
                output.Append(' ');
            }

            if (name == "li")
            {
                AppendText(output, "- ", childQuote);
            }

            var start = output.Length;
            Walk(element, output, depth + 1, childZero, childQuote, ref hidden);
            if (name == "a" && !childZero)
            {
                AppendLink(output, start, element.GetAttribute("href"));
            }

            if (Blocks.Contains(name))
            {
                StartLine(output);
                if (Spaced.Contains(name))
                {
                    output.Append('\n');
                }
            }
        }
    }

    /// <summary>Shows the real address, because the visible text can claim another one.</summary>
    private static void AppendLink(StringBuilder output, int start, string? link)
    {
        if (link is { Length: > 0 and <= 500 }
            && (link.StartsWith("http", StringComparison.OrdinalIgnoreCase) || link.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            && output.ToString(start, output.Length - start).Trim() is { Length: > 0 } label
            && link.TrimEnd('/') != label.TrimEnd('/') && link != "mailto:" + label)
        {
            output.Append(" <").Append(link).Append('>');
        }
    }

    private static void AppendText(StringBuilder output, string data, int quote)
    {
        foreach (var c in data)
        {
            var atStart = output.Length == 0 || output[^1] == '\n';
            if (char.IsWhiteSpace(c))
            {
                if (!atStart && output[^1] != ' ')
                {
                    output.Append(' ');
                }

                continue;
            }

            if (atStart && quote > 0)
            {
                output.Append('>', Math.Min(quote, 10)).Append(' ');
            }

            output.Append(c);
        }
    }

    private static void StartLine(StringBuilder output)
    {
        if (output.Length > 0 && output[^1] != '\n')
        {
            output.Append('\n');
        }
    }

    private static Dictionary<string, string> StyleOf(IElement element)
    {
        var style = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var declaration in (element.GetAttribute("style") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (declaration.Split(':', 2) is [var name, var value])
            {
                style[name.Trim()] = value.Replace("!important", "", StringComparison.OrdinalIgnoreCase).Trim().ToLowerInvariant();
            }
        }

        return style;
    }

    private static bool IsHidden(Dictionary<string, string> style)
    {
        string Value(string name) => style.GetValueOrDefault(name, "");
        return Value("display") == "none"
            || Value("visibility") is "hidden" or "collapse"
            || IsZero(Value("opacity"))
            || (Value("overflow") == "hidden" && (IsZero(Value("max-height")) || IsZero(Value("height")) || IsZero(Value("max-width")) || IsZero(Value("width"))))
            || (Value("color") is { Length: > 0 } colour && (colour == Value("background-color") || colour == Value("background")));
    }

    private static bool IsZero(string value) =>
        double.TryParse(value.TrimEnd('%', 'p', 'x', 't', 'e', 'm', 'r', ' '), CultureInfo.InvariantCulture, out var size) && size < 0.05;

    /// <summary>Removes characters that show nothing but can carry text or reorder it.</summary>
    internal static string RemoveInvisible(string text, out int removed)
    {
        var output = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var invisible = rune.Value is 0x00AD or 0x034F or 0x061C or 0x200B or 0x200E or 0x200F or (>= 0x202A and <= 0x202E)
                or (>= 0x2060 and <= 0x206F) or 0xFEFF or (>= 0xE0000 and <= 0xE0FFF)
                || (Rune.IsControl(rune) && rune.Value is not ('\n' or '\r' or '\t'));
            if (!invisible)
            {
                output.Append(rune.ToString());
            }
        }

        removed = text.Length - output.Length;
        return output.ToString();
    }

    /// <summary>
    /// Shows characters that cannot be seen but can reorder or carry text, as in <c>[U+202E]</c>. For what the user is
    /// asked to approve: leaving them out would show another text than the one that is sent.
    /// </summary>
    internal static string ShowInvisible(string text, out int shown)
    {
        var output = new StringBuilder(text.Length);
        shown = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            // The two joiners only shape letters and emoji. The fillers are letters without a visible form.
            RemoveInvisible(rune.ToString(), out var removed);
            if (removed > 0 || rune.Value is 0x115F or 0x1160 or 0x3164 or 0xFFA0
                || Rune.GetUnicodeCategory(rune) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                || (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format && rune.Value is not (0x200C or 0x200D)))
            {
                output.Append(CultureInfo.InvariantCulture, $"[U+{rune.Value:X4}]");
                shown++;
            }
            else
            {
                output.Append(rune.ToString());
            }
        }

        return output.ToString();
    }

    private static string Tidy(string text)
    {
        var output = new StringBuilder(text.Length);
        var empty = 0;
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var trimmed = line.TrimEnd();
            empty = trimmed.Length == 0 ? empty + 1 : 0;
            if (empty <= 1)
            {
                output.Append(trimmed).Append('\n');
            }
        }

        return output.ToString().Trim();
    }

    /// <summary>Leaves out quoted earlier messages. A text that is only a quotation is kept.</summary>
    private static (string, bool) RemoveQuoted(string text)
    {
        var kept = new List<string>();
        var inQuote = false;
        var removed = false;
        foreach (var line in text.Split('\n'))
        {
            if (!line.StartsWith('>'))
            {
                inQuote = inQuote && line.Length == 0;
                kept.Add(line);
                continue;
            }

            if (!inQuote)
            {
                // "On 3 December, Kari wrote:" directly above the quotation belongs to it.
                var above = kept.FindLastIndex(l => l.Length > 0);
                if (above >= 0 && kept[above].Length < 200 && kept[above].EndsWith(':') && kept[above].Any(char.IsDigit))
                {
                    kept.RemoveRange(above, kept.Count - above);
                }
            }

            inQuote = removed = true;
        }

        var rest = Tidy(string.Join('\n', kept));
        return removed && rest.Length > 0 ? (rest, true) : (text, false);
    }
}
