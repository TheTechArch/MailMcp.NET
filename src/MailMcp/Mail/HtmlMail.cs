using System.Globalization;
using System.Net;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace MailMcp.Mail;

/// <summary>
/// HTML that the assistant wrote for an email. Only what can be shown faithfully in the question about sending is
/// kept: no code, no forms, nothing that hides text by its style, and nothing loaded from the internet except
/// pictures over https, which the question names. Everything else is removed and counted.
/// </summary>
internal static class HtmlMail
{
    public const int MaxLength = 200_000;
    private const int MaxDepth = 60;

    /// <summary>Taken out with everything inside them.</summary>
    private static readonly HashSet<string> Dropped =
    [
        "script", "style", "noscript", "template", "iframe", "frame", "frameset", "object", "embed", "applet", "form", "input",
        "button", "select", "textarea", "option", "optgroup", "datalist", "output", "svg", "math", "canvas", "audio", "video",
        "source", "track", "link", "meta", "base", "title", "head", "dialog", "slot", "portal", "param", "map", "area",
    ];

    private static readonly HashSet<string> Kept =
    [
        "a", "b", "strong", "i", "em", "u", "s", "strike", "del", "ins", "sub", "sup", "small", "big", "mark", "span", "font",
        "div", "p", "br", "hr", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "dl", "dt", "dd", "blockquote", "pre",
        "code", "center", "table", "thead", "tbody", "tfoot", "tr", "td", "th", "caption", "img",
    ];

    private static readonly HashSet<string> Blocks =
    [
        "div", "p", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "dl", "dt", "dd", "blockquote", "pre", "center",
        "table", "tr", "caption", "hr",
    ];

    /// <summary>Attributes with simple values: sizes, colors, alignment and font names.</summary>
    private static readonly HashSet<string> Plain =
    [
        "align", "valign", "width", "height", "bgcolor", "color", "face", "size", "border", "cellpadding", "cellspacing",
        "colspan", "rowspan", "start", "type",
    ];

    /// <summary>Style properties that change the look. Those that can hide, move or overlay text are not here.</summary>
    private static readonly HashSet<string> Styles =
    [
        "color", "background-color", "font-family", "font-size", "font-weight", "font-style", "text-align", "text-decoration",
        "text-transform", "line-height", "letter-spacing", "word-spacing", "vertical-align", "white-space", "width", "max-width",
        "min-width", "height", "padding", "padding-top", "padding-right", "padding-bottom", "padding-left", "margin", "margin-top",
        "margin-right", "margin-bottom", "margin-left", "border", "border-top", "border-right", "border-bottom", "border-left",
        "border-color", "border-style", "border-width", "border-radius", "border-collapse", "border-spacing", "list-style-type",
    ];

    /// <summary>Removes what is not allowed.</summary>
    /// <param name="removed">How many elements, attributes and style rules were taken out.</param>
    /// <returns>The contents of the body, as stored in the draft.</returns>
    public static string Clean(string html, out int removed)
    {
        using var document = new HtmlParser().ParseDocument(html.ReplaceLineEndings("\n"));
        removed = 0;
        if (document.Body is not { } body)
        {
            return "";
        }

        CleanChildren(body, 0, ref removed);
        return body.InnerHtml;
    }

    /// <summary>Whether this is exactly what <see cref="Clean"/> makes, as it must be when read back from a draft.</summary>
    public static bool IsClean(string html) => Clean(html, out var removed) == html && removed == 0;

    /// <summary>The whole HTML part. The character set is given in the part's header as well.</summary>
    public static string Document(string body) =>
        $"<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"></head><body>{body}</body></html>\n";

    /// <summary>The contents of the body of an HTML part we made. Null for anything else.</summary>
    public static string? FromDocument(string part)
    {
        var text = part.ReplaceLineEndings("\n");
        const string Start = "<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"></head><body>";
        const string End = "</body></html>";
        var trimmed = text.TrimEnd('\n');
        return trimmed.StartsWith(Start, StringComparison.Ordinal) && trimmed.EndsWith(End, StringComparison.Ordinal) && trimmed.Length >= Start.Length + End.Length
            ? trimmed[Start.Length..^End.Length] : null;
    }

    /// <summary>Plain text for those who do not show HTML, or for the question about sending.</summary>
    /// <param name="question">Shows the address of every link and picture, and all text, however it is styled.</param>
    public static string ToText(string html, bool question)
    {
        using var document = new HtmlParser().ParseDocument(html);
        var output = new StringBuilder();
        if (document.Body is { } body)
        {
            Write(body, output, question, 0);
        }

        var lines = output.ToString().Split('\n').Select(l => l.TrimEnd()).ToList();
        var tidy = new StringBuilder();
        var blank = 0;
        foreach (var line in lines)
        {
            blank = line.Length == 0 ? blank + 1 : 0;
            if (blank <= 1)
            {
                tidy.Append(line).Append('\n');
            }
        }

        return tidy.ToString().Trim('\n');
    }

    /// <summary>Addresses of the pictures, which the recipient's mail program may load from the internet.</summary>
    public static IReadOnlyList<string> Images(string html)
    {
        using var document = new HtmlParser().ParseDocument(html);
        return [.. document.QuerySelectorAll("img").Select(i => i.GetAttribute("src")).OfType<string>()];
    }

    /// <summary>Links whose text looks like an address that is not where they lead.</summary>
    public static int MisleadingLinks(string html)
    {
        using var document = new HtmlParser().ParseDocument(html);
        return document.QuerySelectorAll("a[href]").Count(a =>
        {
            var text = a.TextContent.Trim().TrimEnd('/').ToLowerInvariant();
            var target = a.GetAttribute("href")!.ToLowerInvariant();
            var looksLikeAddress = text.Length > 3 && !text.Any(char.IsWhiteSpace) && (text.Contains('.') || text.Contains('@'));
            return looksLikeAddress && !target.Contains(text.Replace("https://", "").Replace("http://", "").Replace("mailto:", ""), StringComparison.Ordinal);
        });
    }

    public static string Escape(string text) => WebUtility.HtmlEncode(text).Replace("\n", "<br>\n", StringComparison.Ordinal);

    private static void CleanChildren(INode parent, int depth, ref int removed)
    {
        foreach (var node in parent.ChildNodes.ToList())
        {
            if (node is IComment or IProcessingInstruction or IDocumentType)
            {
                node.RemoveFromParent();
                removed++;
                continue;
            }

            if (node is not IElement element)
            {
                continue;
            }

            var name = element.LocalName;
            if (Dropped.Contains(name) || depth >= MaxDepth || element.NamespaceUri != "http://www.w3.org/1999/xhtml")
            {
                element.RemoveFromParent();
                removed++;
                continue;
            }

            CleanChildren(element, depth + 1, ref removed);
            if (!Kept.Contains(name))
            {
                // Its text stays, without what it did.
                foreach (var child in element.ChildNodes.ToList())
                {
                    parent.InsertBefore(child, element);
                }

                element.RemoveFromParent();
                removed++;
                continue;
            }

            foreach (var attribute in element.Attributes.ToList())
            {
                var value = Allowed(name, attribute.Name, attribute.Value, ref removed);
                if (value is null)
                {
                    element.RemoveAttribute(attribute.Name);
                    removed++;
                }
                else if (value != attribute.Value)
                {
                    element.SetAttribute(attribute.Name, value);
                }
            }

            // A picture or link without a usable address is only its text.
            if (name == "img" && !element.HasAttribute("src"))
            {
                element.RemoveFromParent();
                removed++;
            }
        }
    }

    /// <returns>The value to keep, or null to remove the attribute.</returns>
    private static string? Allowed(string element, string name, string value, ref int removed)
    {
        if (value.Length > 2000 || value.Any(c => char.IsControl(c)))
        {
            return null;
        }

        return name switch
        {
            "href" when element == "a" => IsLink(value) ? value : null,
            "src" when element == "img" => value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && IsAddress(value) ? value : null,
            "alt" when element == "img" => value.Length <= 300 ? value : null,
            "style" => Style(value, ref removed),
            _ when Plain.Contains(name) => value.Length <= 100 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '#' or '%' or '.' or ',' or '-' or ' ' or '\'' or '"') ? value : null,
            _ => null,
        };
    }

    private static bool IsLink(string value) =>
        (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) && IsAddress(value);

    /// <summary>Printable, without spaces, and a real address of its kind.</summary>
    private static bool IsAddress(string value) =>
        value.All(c => c > ' ' && c != 127) && !value.Any(c => c is '<' or '>' or '"' or '\\')
        && (value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && uri.UserInfo.Length == 0);

    /// <returns>The rules that may stay, or null when none may.</returns>
    private static string? Style(string value, ref int removed)
    {
        var kept = new List<string>();
        foreach (var rule in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = rule.IndexOf(':', StringComparison.Ordinal);
            var property = colon > 0 ? rule[..colon].Trim().ToLowerInvariant() : "";
            var setting = colon > 0 ? rule[(colon + 1)..].Trim() : "";
            var lower = setting.ToLowerInvariant();
            if (!Styles.Contains(property) || setting.Length is 0 or > 200
                || !setting.All(c => char.IsAsciiLetterOrDigit(c) || c is '#' or '%' or '.' or ',' or '-' or ' ' or '\'' or '"' or '(' or ')' or '!')
                || lower.Contains("url(", StringComparison.Ordinal) || lower.Contains("expression", StringComparison.Ordinal)
                || lower.Contains("var(", StringComparison.Ordinal) || lower.Contains("attr(", StringComparison.Ordinal)
                || (property is "font-size" or "line-height" or "height" && TooSmall(lower)))
            {
                removed++;
                continue;
            }

            kept.Add($"{property}: {setting}");
        }

        return kept.Count == 0 ? null : string.Join("; ", kept);
    }

    /// <summary>Text this small cannot be read, so it would be hidden.</summary>
    private static bool TooSmall(string value)
    {
        var number = new string([.. value.TakeWhile(c => char.IsAsciiDigit(c) || c == '.')]);
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
        {
            return false;
        }

        var unit = value[number.Length..].Trim();
        return unit switch
        {
            "px" or "pt" or "" => size < 6,
            "em" or "rem" => size < 0.5,
            "%" => size < 50,
            _ => size == 0,
        };
    }

    private static void Write(INode node, StringBuilder output, bool question, int depth)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is IText text)
            {
                var data = string.Join(' ', text.Data.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (data.Length > 0)
                {
                    if (char.IsWhiteSpace(text.Data[0]) && output.Length > 0 && output[^1] is not (' ' or '\n'))
                    {
                        output.Append(' ');
                    }

                    output.Append(data);
                    if (char.IsWhiteSpace(text.Data[^1]))
                    {
                        output.Append(' ');
                    }
                }
                else if (text.Data.Length > 0 && output.Length > 0 && output[^1] is not (' ' or '\n'))
                {
                    output.Append(' ');
                }

                continue;
            }

            if (child is not IElement element || depth > MaxDepth)
            {
                continue;
            }

            var name = element.LocalName;
            switch (name)
            {
                case "br":
                    output.Append('\n');
                    continue;
                case "hr":
                    Line(output);
                    output.Append("----\n");
                    continue;
                case "img":
                    var alt = element.GetAttribute("alt") is { Length: > 0 } a ? a : null;
                    output.Append(question ? $"[picture: {element.GetAttribute("src")}{(alt is null ? "" : $", described as \"{alt}\"")}]" : alt is null ? "" : $"[{alt}]");
                    continue;
            }

            if (Blocks.Contains(name))
            {
                Line(output);
                if (name is "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "blockquote" or "table" or "ul" or "ol" && output.Length > 0)
                {
                    output.Append('\n');
                }
            }
            else if (name is "td" or "th" && output.Length > 0 && output[^1] is not ('\n' or ' '))
            {
                output.Append(' ');
            }

            if (name == "li")
            {
                output.Append("- ");
            }

            Write(element, output, question, depth + 1);
            if (name == "a" && element.GetAttribute("href") is { } href)
            {
                var shown = href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? href[7..] : href;
                if (question)
                {
                    output.Append($" [link: {href}]");
                }
                else if (!element.TextContent.Trim().Equals(shown, StringComparison.OrdinalIgnoreCase))
                {
                    output.Append($" <{shown}>");
                }
            }

            if (Blocks.Contains(name))
            {
                Line(output);
                if (name is "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "blockquote" or "table" or "ul" or "ol")
                {
                    output.Append('\n');
                }
            }
        }
    }

    private static void Line(StringBuilder output)
    {
        while (output.Length > 0 && output[^1] == ' ')
        {
            output.Length--;
        }

        if (output.Length > 0 && output[^1] != '\n')
        {
            output.Append('\n');
        }
    }
}
