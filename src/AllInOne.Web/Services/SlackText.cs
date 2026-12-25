using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

// Message markup is dynamic, so sequence numbers are generated as content is parsed.
#pragma warning disable ASP0006

namespace AllInOne.Web.Services;

/// <summary>
/// Safe Slack-flavoured markdown renderer (no raw HTML): *bold*, _italic_, ~strike~, `code`,
/// ```code blocks```, &gt; quotes, lists, links and @mentions.
/// </summary>
public static partial class SlackText
{
    /// <summary>Returns the Apple/Slack-style 64px PNG URL for an emoji sequence.</summary>
    public static string EmojiImgUrl(string emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return "";
        var parts = new List<string>(4);
        foreach (var rune in emoji.EnumerateRunes())
        {
            parts.Add(rune.Value.ToString("x"));
        }
        return $"https://cdn.jsdelivr.net/npm/emoji-datasource-apple@15.1.2/img/apple/64/{string.Join("-", parts)}.png";
    }

    public static bool IsEmojiRune(Rune r)
    {
        var v = r.Value;
        return (v >= 0x1F300 && v <= 0x1FAFF)
            || (v >= 0x2600 && v <= 0x27BF)
            || (v >= 0x2300 && v <= 0x23FF)
            || v == 0x2B50 || v == 0x2B55 || v == 0x203C || v == 0x2049
            || v == 0x2139 || (v >= 0x2194 && v <= 0x21AA)
            || (v >= 0x25AA && v <= 0x25FE) || v == 0x2934 || v == 0x2935;
    }

    public static string Slug(string name)
    {
        var builder = new StringBuilder();
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(ch);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "channel" : slug;
    }

    public static string Initials(string? name)
    {
        var parts = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return "U";
        }

        return parts.Length == 1
            ? parts[0][..1].ToUpperInvariant()
            : $"{parts[0][0]}{parts[^1][0]}".ToUpperInvariant();
    }

    private static readonly string[] Palette = ["#4a154b", "#1264a3", "#007a5a", "#e01e5a", "#2eb67d", "#ecb22e", "#36c5f0", "#9e5c00", "#5b3a8c", "#0b4c8c"];

    /// <summary>Stable Slack-like avatar colour for a person.</summary>
    public static string AvatarColor(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return Palette[0];
        }

        var hash = 0;
        foreach (var ch in key)
        {
            hash = unchecked(hash * 31 + ch);
        }

        return Palette[Math.Abs(hash % Palette.Length)];
    }

    public static string Plain(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "";
        }

        var text = body.Replace("```", "").Replace("**", "").Replace("~~", "");
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    public static RenderFragment Render(string? text, IReadOnlyCollection<string> names, string? myName = null) => builder =>
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var seq = 0;
        var sortedNames = names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().OrderByDescending(n => n.Length).ToList();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var rest = trimmed[3..];
                var code = new StringBuilder();
                if (rest.EndsWith("```", StringComparison.Ordinal) && rest.Length >= 3)
                {
                    code.Append(rest[..^3]);
                    i++;
                }
                else
                {
                    if (rest.Length > 0)
                    {
                        code.Append(rest);
                    }

                    i++;
                    var closed = false;
                    while (i < lines.Length)
                    {
                        var current = lines[i];
                        var end = current.IndexOf("```", StringComparison.Ordinal);
                        if (end >= 0)
                        {
                            if (code.Length > 0 || end > 0)
                            {
                                if (code.Length > 0) code.Append('\n');
                                code.Append(current[..end]);
                            }

                            closed = true;
                            i++;
                            break;
                        }

                        if (code.Length > 0 || rest.Length > 0) code.Append('\n');
                        code.Append(current);
                        rest = " ";
                        i++;
                    }

                    _ = closed;
                }

                builder.OpenElement(seq++, "pre");
                builder.AddAttribute(seq++, "class", "sk-pre");
                builder.AddContent(seq++, code.ToString().Trim('\n'));
                builder.CloseElement();
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                builder.OpenElement(seq++, "blockquote");
                builder.AddAttribute(seq++, "class", "sk-quote");
                var first = true;
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    if (!first) builder.AddMarkupContent(seq++, "<br>");
                    var content = lines[i].TrimStart()[1..];
                    if (content.StartsWith(' ')) content = content[1..];
                    Inline(builder, ref seq, content, sortedNames, myName);
                    first = false;
                    i++;
                }

                builder.CloseElement();
                continue;
            }

            if (IsBullet(trimmed) || OrderedItem().IsMatch(trimmed))
            {
                var ordered = !IsBullet(trimmed);
                builder.OpenElement(seq++, ordered ? "ol" : "ul");
                builder.AddAttribute(seq++, "class", "sk-list");
                while (i < lines.Length)
                {
                    var t = lines[i].TrimStart();
                    string? item = null;
                    if (!ordered && IsBullet(t)) item = t[2..];
                    else if (ordered && OrderedItem().Match(t) is { Success: true } m) item = t[m.Length..];
                    if (item is null) break;
                    builder.OpenElement(seq++, "li");
                    Inline(builder, ref seq, item, sortedNames, myName);
                    builder.CloseElement();
                    i++;
                }

                builder.CloseElement();
                continue;
            }

            builder.OpenElement(seq++, "div");
            builder.AddAttribute(seq++, "class", "sk-line");
            if (line.Length == 0)
            {
                builder.AddMarkupContent(seq++, "&nbsp;");
            }
            else
            {
                Inline(builder, ref seq, line, sortedNames, myName);
            }

            builder.CloseElement();
            i++;
        }
    };

    private static bool IsBullet(string t) => t.StartsWith("- ", StringComparison.Ordinal) || t.StartsWith("• ", StringComparison.Ordinal) || t.StartsWith("* ", StringComparison.Ordinal);

    [GeneratedRegex(@"^\d{1,3}[.)] ")]
    private static partial Regex OrderedItem();

    private static bool IsBoundary(string text, int index) => index < 0 || index >= text.Length || !char.IsLetterOrDigit(text[index]);

    private static void Inline(RenderTreeBuilder builder, ref int seq, string text, List<string> names, string? myName)
    {
        var plain = new StringBuilder();
        var i = 0;

        void Flush(RenderTreeBuilder b, ref int s)
        {
            if (plain.Length == 0) return;
            var str = plain.ToString();
            plain.Clear();
            var buf = new StringBuilder();
            var en = System.Globalization.StringInfo.GetTextElementEnumerator(str);
            while (en.MoveNext())
            {
                var elem = en.GetTextElement();
                if (Rune.DecodeFromUtf16(elem, out var first, out _) == System.Buffers.OperationStatus.Done && IsEmojiRune(first))
                {
                    if (buf.Length > 0) { b.AddContent(s++, buf.ToString()); buf.Clear(); }
                    b.OpenElement(s++, "img");
                    b.AddAttribute(s++, "class", "sk-em sk-em--inline");
                    b.AddAttribute(s++, "src", EmojiImgUrl(elem));
                    b.AddAttribute(s++, "alt", elem);
                    b.AddAttribute(s++, "loading", "lazy");
                    b.AddAttribute(s++, "draggable", "false");
                    b.AddAttribute(s++, "onerror", "this.replaceWith(document.createTextNode(this.alt))");
                    b.CloseElement();
                }
                else
                {
                    buf.Append(elem);
                }
            }
            if (buf.Length > 0) b.AddContent(s++, buf.ToString());
        }

        while (i < text.Length)
        {
            var ch = text[i];

            if (ch == '`')
            {
                var close = text.IndexOf('`', i + 1);
                if (close > i + 1)
                {
                    Flush(builder, ref seq);
                    builder.OpenElement(seq++, "code");
                    builder.AddAttribute(seq++, "class", "sk-code");
                    builder.AddContent(seq++, text[(i + 1)..close]);
                    builder.CloseElement();
                    i = close + 1;
                    continue;
                }
            }

            if ((ch == 'h' || ch == 'H') && IsBoundary(text, i - 1) &&
                (string.Compare(text, i, "https://", 0, 8, StringComparison.OrdinalIgnoreCase) == 0 ||
                 string.Compare(text, i, "http://", 0, 7, StringComparison.OrdinalIgnoreCase) == 0))
            {
                var end = i;
                while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '<' && text[end] != '>') end++;
                while (end > i && ".,!?;:)]'\"".Contains(text[end - 1])) end--;
                var url = text[i..end];
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
                {
                    Flush(builder, ref seq);
                    builder.OpenElement(seq++, "a");
                    builder.AddAttribute(seq++, "class", "sk-link");
                    builder.AddAttribute(seq++, "href", uri.AbsoluteUri);
                    builder.AddAttribute(seq++, "target", "_blank");
                    builder.AddAttribute(seq++, "rel", "noopener noreferrer");
                    builder.AddContent(seq++, url);
                    builder.CloseElement();
                    i = end;
                    continue;
                }
            }

            if (ch == '@' && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
            {
                string? match = null;
                foreach (var special in new[] { "here", "channel", "everyone" })
                {
                    if (string.Compare(text, i + 1, special, 0, special.Length, StringComparison.OrdinalIgnoreCase) == 0 && IsBoundary(text, i + 1 + special.Length))
                    {
                        match = text.Substring(i, special.Length + 1);
                        break;
                    }
                }

                if (match is null)
                {
                    foreach (var name in names)
                    {
                        if (i + 1 + name.Length <= text.Length &&
                            string.Compare(text, i + 1, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0 &&
                            IsBoundary(text, i + 1 + name.Length))
                        {
                            match = text.Substring(i, name.Length + 1);
                            break;
                        }
                    }
                }

                if (match is not null)
                {
                    Flush(builder, ref seq);
                    var me = myName is not null && (string.Equals(match[1..], myName, StringComparison.OrdinalIgnoreCase) || match[1..] is "here" or "channel" or "everyone");
                    builder.OpenElement(seq++, "span");
                    builder.AddAttribute(seq++, "class", me ? "sk-mention sk-mention--me" : "sk-mention");
                    builder.AddContent(seq++, match);
                    builder.CloseElement();
                    i += match.Length;
                    continue;
                }
            }

            if (ch is '*' or '_' or '~')
            {
                var doubled = i + 1 < text.Length && text[i + 1] == ch;
                var token = doubled ? new string(ch, 2) : ch.ToString();
                var opensAtBoundary = i == 0 || !char.IsLetterOrDigit(text[i - 1]);
                var start = i + token.Length;
                if (opensAtBoundary && start < text.Length && !char.IsWhiteSpace(text[start]))
                {
                    var close = text.IndexOf(token, start, StringComparison.Ordinal);
                    while (close > start && char.IsWhiteSpace(text[close - 1]))
                    {
                        close = text.IndexOf(token, close + token.Length, StringComparison.Ordinal);
                    }

                    if (close > start && IsBoundary(text, close + token.Length))
                    {
                        var tag = ch switch
                        {
                            '*' => "strong",
                            '~' => "s",
                            _ => doubled ? "u" : "em"
                        };
                        Flush(builder, ref seq);
                        builder.OpenElement(seq++, tag);
                        Inline(builder, ref seq, text[start..close], names, myName);
                        builder.CloseElement();
                        i = close + token.Length;
                        continue;
                    }
                }
            }

            plain.Append(ch);
            i++;
        }

        Flush(builder, ref seq);
    }
}
