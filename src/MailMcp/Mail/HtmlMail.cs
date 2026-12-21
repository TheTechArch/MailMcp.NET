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

    /// <summary>
    /// Formatting whose meaning the text in the question can show. Struck-out, inserted, raised and lowered text, and
    /// text with kept spaces, are not here: their text stays, without the formatting.
    /// </summary>
    private static readonly HashSet<string> Kept =
    [
        "a", "b", "strong", "i", "em", "u", "small", "big", "mark", "span", "font", "div", "p", "br", "hr", "h1", "h2", "h3",
        "h4", "h5", "h6", "ul", "ol", "li", "dl", "dt", "dd", "blockquote", "code", "center", "table", "thead", "tbody", "tfoot",
        "tr", "td", "th", "caption", "img",
    ];

    private static readonly HashSet<string> Blocks =
    [
        "div", "p", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "dl", "dt", "dd", "blockquote", "center", "table",
        "tr", "caption", "hr",
    ];

    private static readonly HashSet<string> ColorNames =
    [
        "black", "white", "gray", "grey", "silver", "red", "maroon", "orange", "yellow", "olive", "green", "lime", "teal",
        "aqua", "blue", "navy", "purple", "fuchsia",
    ];

    private static readonly HashSet<string> Families =
    [
        "arial", "helvetica", "verdana", "tahoma", "trebuchet ms", "georgia", "times new roman", "times", "courier new",
        "courier", "calibri", "cambria", "segoe ui", "roboto", "open sans", "sans-serif", "serif", "monospace", "system-ui",
    ];

    /// <summary>
    /// Each style property and the values it may have. Free words are never allowed, because they would be sent without
    /// being shown. Nothing that hides, moves, overlays or rewrites text is here.
    /// </summary>
    private static readonly Dictionary<string, Func<string, bool>> Styles = new()
    {
        ["color"] = IsColor,
        ["background-color"] = IsColor,
        ["font-family"] = v => v.Split(',').All(f => Families.Contains(f.Trim().Trim('\'', '"').ToLowerInvariant())),
        ["font-size"] = v => v is "small" or "medium" or "large" or "x-large" or "xx-large" || IsLength(v, readable: true),
        ["font-weight"] = v => v is "normal" or "bold" or "bolder" or "lighter" or "100" or "200" or "300" or "400" or "500" or "600" or "700" or "800" or "900",
        ["font-style"] = v => v is "normal" or "italic",
        ["text-align"] = v => v is "left" or "right" or "center" or "justify",
        ["text-decoration"] = v => v is "none" or "underline",
        ["line-height"] = v => v == "normal" || IsNumber(v, 1, 3) || IsLength(v, readable: true),
        ["vertical-align"] = v => v is "top" or "middle" or "bottom" or "baseline",
        ["width"] = v => v == "auto" || IsLength(v),
        ["max-width"] = v => v == "none" || IsLength(v),
        ["min-width"] = v => IsLength(v),
        ["height"] = v => v == "auto" || IsLength(v),
        ["padding"] = v => Each(v, 4, s => IsLength(s)),
        ["padding-top"] = v => IsLength(v),
        ["padding-right"] = v => IsLength(v),
        ["padding-bottom"] = v => IsLength(v),
        ["padding-left"] = v => IsLength(v),
        ["margin"] = v => Each(v, 4, s => s == "auto" || IsLength(s)),
        ["margin-top"] = v => IsLength(v),
        ["margin-right"] = v => v == "auto" || IsLength(v),
        ["margin-bottom"] = v => IsLength(v),
        ["margin-left"] = v => v == "auto" || IsLength(v),
        ["border"] = IsBorder,
        ["border-top"] = IsBorder,
        ["border-right"] = IsBorder,
        ["border-bottom"] = IsBorder,
        ["border-left"] = IsBorder,
        ["border-color"] = v => Each(v, 4, IsColor),
        ["border-style"] = v => Each(v, 4, IsBorderStyle),
        ["border-width"] = v => Each(v, 4, s => IsLength(s, max: 20)),
        ["border-radius"] = v => Each(v, 4, s => IsLength(s, max: 50)),
        ["border-collapse"] = v => v is "collapse" or "separate",
        ["border-spacing"] = v => Each(v, 2, s => IsLength(s, max: 20)),
    };

    /// <summary>Removes what is not allowed.</summary>
    /// <param name="removed">How many elements, attributes and style rules were taken out.</param>
    /// <returns>The contents of the body, as stored in the draft.</returns>
    public static string Clean(string html, out int removed)
    {
        // In the document as it is sent, because where an element may stand depends on what is around it.
        using var document = Parse(html.ReplaceLineEndings("\n"));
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

    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string body) => new HtmlParser().ParseDocument(Document(body).TrimEnd('\n'));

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
        using var document = Parse(html);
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
        using var document = Parse(html);
        return [.. document.QuerySelectorAll("img").Select(i => i.GetAttribute("src")).OfType<string>()];
    }

    /// <summary>Links whose text looks like an address that is not where they lead.</summary>
    public static int MisleadingLinks(string html)
    {
        using var document = Parse(html);
        return document.QuerySelectorAll("a[href]").Count(a => IsMisleading(a.TextContent.Trim(), a.GetAttribute("href")!));
    }

    /// <summary>The host is compared without regard to case, the rest exactly, because a web server may tell them apart.</summary>
    internal static bool IsMisleading(string text, string target)
    {
        if (text.Length <= 3 || text.Any(char.IsWhiteSpace) || !(text.Contains('.') || text.Contains('@')))
        {
            return false;
        }

        var mail = target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? target[7..].Split('?')[0] : null;
        var shownMail = text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? text[7..] : text;
        if (shownMail.Contains('@') && !shownMail.Contains('/'))
        {
            return !string.Equals(shownMail, mail, StringComparison.OrdinalIgnoreCase);
        }

        var shown = text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text;
        if (mail is not null || !Uri.TryCreate(shown, UriKind.Absolute, out var looks) || !Uri.TryCreate(target, UriKind.Absolute, out var goes))
        {
            return true;
        }

        var path = looks.GetComponents(UriComponents.PathAndQuery | UriComponents.Fragment, UriFormat.UriEscaped);
        return !looks.IdnHost.Equals(goes.IdnHost, StringComparison.OrdinalIgnoreCase)
            || (text.Contains("://", StringComparison.Ordinal) && !looks.Scheme.Equals(goes.Scheme, StringComparison.OrdinalIgnoreCase))
            || (path is not ("/" or "") && path != goes.GetComponents(UriComponents.PathAndQuery | UriComponents.Fragment, UriFormat.UriEscaped));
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
                var value = Allowed(name, attribute.Name.ToLowerInvariant(), attribute.Value, ref removed);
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

        var table = element is "table" or "tr" or "td" or "th";
        var ok = name switch
        {
            "href" => element == "a" && IsLink(value),
            "src" => element == "img" && value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && IsAddress(value),

            // Shown in the question as the description of the picture.
            "alt" => element == "img" && value.Length <= 300,
            "style" => true,
            "align" => (table || element is "p" or "div" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "img" or "hr" or "caption")
                && value.ToLowerInvariant() is "left" or "right" or "center" or "justify",
            "valign" => table && value.ToLowerInvariant() is "top" or "middle" or "bottom" or "baseline",
            "width" or "height" => (table || element is "img" or "hr") && IsSize(value),
            "border" or "cellpadding" or "cellspacing" => element == "table" && value.Length <= 2 && value.All(char.IsAsciiDigit),
            "bgcolor" => table && IsColor(value),
            "color" => element == "font" && IsColor(value),
            "size" => element == "font" && value is "2" or "3" or "4" or "5" or "6" or "7",
            _ => false,
        };

        return !ok ? null : name == "style" ? Style(value, ref removed) : value;
    }

    private static bool IsSize(string value) =>
        value.Length is > 0 and <= 5 && (value.EndsWith('%') ? value[..^1] : value) is { Length: > 0 } digits && digits.All(char.IsAsciiDigit);

    /// <summary>A number in pixels, points, em, rem or percent, not negative and not huge, so that nothing is moved away.</summary>
    /// <param name="readable">For text: not so small that it cannot be read.</param>
    private static bool IsLength(string value, bool readable = false, double max = 800)
    {
        if (value == "0")
        {
            return !readable;
        }

        var number = new string([.. value.TakeWhile(c => char.IsAsciiDigit(c) || c == '.')]);
        if (number.Length is 0 or > 6 || !double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var size))
        {
            return false;
        }

        return value[number.Length..] switch
        {
            "px" or "pt" => size <= max && (!readable || size >= 8),
            "em" or "rem" => size <= max / 16 && (!readable || size >= 0.6),
            "%" => size <= 100 && (!readable || size >= 60),
            _ => false,
        };
    }

    private static bool IsNumber(string value, double min, double max) =>
        value.Length <= 5 && value.All(c => char.IsAsciiDigit(c) || c == '.')
        && double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max;

    private static bool IsColor(string value)
    {
        var v = value.Trim().ToLowerInvariant();
        if (v.StartsWith('#'))
        {
            return v.Length is 4 or 7 && v[1..].All(char.IsAsciiHexDigit);
        }

        if (v.StartsWith("rgb(", StringComparison.Ordinal) && v.EndsWith(')'))
        {
            var parts = v[4..^1].Split(',', StringSplitOptions.TrimEntries);
            return parts.Length == 3 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit) && int.Parse(p, CultureInfo.InvariantCulture) <= 255);
        }

        return ColorNames.Contains(v);
    }

    private static bool IsBorderStyle(string value) => value is "none" or "solid" or "dashed" or "dotted" or "double";

    /// <summary>Width, style and color, in any order.</summary>
    private static bool IsBorder(string value) => Each(value, 3, s => IsLength(s, max: 20) || IsBorderStyle(s) || IsColor(s));

    /// <summary>Up to this many values separated by spaces, each of them allowed.</summary>
    private static bool Each(string value, int most, Func<string, bool> allowed)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length is > 0 && parts.Length <= most && parts.All(allowed);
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
            if (setting.Length is 0 or > 200 || !Styles.TryGetValue(property, out var allowed)
                || setting.Contains("url(", StringComparison.OrdinalIgnoreCase) || !allowed(setting.ToLowerInvariant()))
            {
                removed++;
                continue;
            }

            kept.Add($"{property}: {setting}");
        }

        return kept.Count == 0 ? null : string.Join("; ", kept);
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
                // Numbered as the recipient sees it. A list cannot start at another number.
                output.Append(element.ParentElement?.LocalName == "ol"
                    ? (element.ParentElement.Children.Where(c => c.LocalName == "li").ToList().IndexOf(element) + 1).ToString(CultureInfo.InvariantCulture) + ". "
                    : "- ");
            }

            Write(element, output, question, depth + 1);
            if (name == "a" && element.GetAttribute("href") is { } href)
            {
                var shown = href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? href[7..] : href;
                if (question)
                {
                    output.Append($" [link: {href}]");
                }
                else if (!element.TextContent.Trim().Equals(shown, StringComparison.Ordinal))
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
