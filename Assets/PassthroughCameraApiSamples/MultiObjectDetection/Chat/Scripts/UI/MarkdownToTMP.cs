using System.Collections.Generic;
using System.Text.RegularExpressions;

/// <summary>
/// Converts a (possibly partial / streaming) markdown string into
/// TextMeshPro rich-text. Unclosed delimiters are left as literal text,
/// so it is safe to call every frame while tokens are still arriving.
/// </summary>
public static class MarkdownToTMP
{
    // Inline code / fenced code get pulled out first so their contents
    // are never touched by the other formatting passes, then restored.
    private static readonly Regex FencedCode = new Regex(@"```[a-zA-Z0-9]*\n?([\s\S]*?)```", RegexOptions.Compiled);
    private static readonly Regex InlineCode = new Regex(@"`([^`\n]+?)`", RegexOptions.Compiled);

    private static readonly Regex Heading = new Regex(@"^(#{1,6})[ \t]+(.+)$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex Bold = new Regex(@"\*\*([^\*]+?)\*\*", RegexOptions.Compiled);
    private static readonly Regex BoldAlt = new Regex(@"__([^_]+?)__", RegexOptions.Compiled);
    private static readonly Regex Italic = new Regex(@"(?<!\*)\*(?!\*)([^\*\n]+?)\*(?!\*)", RegexOptions.Compiled);
    private static readonly Regex ItalicAlt = new Regex(@"(?<!_)_(?!_)([^_\n]+?)_(?!_)", RegexOptions.Compiled);
    private static readonly Regex Strike = new Regex(@"~~([^~]+?)~~", RegexOptions.Compiled);
    private static readonly Regex Link = new Regex(@"\[([^\]]+?)\]\(([^)]+?)\)", RegexOptions.Compiled);
    private static readonly Regex UnorderedList = new Regex(@"^[ \t]*[-*+][ \t]+(.+)$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex HorizontalRule = new Regex(@"^[ \t]*([-*_])( *\1){2,}[ \t]*$", RegexOptions.Compiled | RegexOptions.Multiline);

    // A markdown table row is a line containing at least one '|'. A separator
    // row is dashes/colons/pipes only (e.g. |---|:--:|).
    private static readonly Regex TableSeparator = new Regex(@"^[ \t]*\|?[ \t]*:?-{1,}:?[ \t]*(\|[ \t]*:?-{1,}:?[ \t]*)+\|?[ \t]*$", RegexOptions.Compiled);
    // Strips inline markers so column widths measure the rendered text, not the syntax.
    private static readonly Regex StripMarkers = new Regex(@"(\*\*|__|\*|_|~~|`)", RegexOptions.Compiled);

    // Heading level -> font size percentage.
    private static readonly string[] HeadingSizes = { "160%", "145%", "130%", "120%", "110%", "105%" };

    // Tune these to match your palette.
    private const string CodeColor = "#E6DB74";
    private const string LinkColor = "#4FA3FF";

    // Bullet for unordered lists. "•" is '•'; if your font atlas lacks it
    // and you see a missing-glyph box, change to "- " or "●" (●).
    private const string Bullet = "\u2022";

    // Monospace advance used to align table columns. Larger = safer for CJK
    // glyphs (which are naturally wide), smaller = tighter for Latin text.
    private const string TableMspace = "1.2em";

    // Private-use-area sentinels; will never appear in LLM markdown.
    private const string StashOpen = "\uE000";
    private const string StashClose = "\uE001";

    public static string Convert(string markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return markdown;

        var stash = new List<string>();

        // 1. Stash code so nothing else mangles it.
        markdown = FencedCode.Replace(markdown, m => Stash(stash,
            $"<mark=#00000030><color={CodeColor}>{Escape(m.Groups[1].Value)}</color></mark>"));
        markdown = InlineCode.Replace(markdown, m => Stash(stash,
            $"<mark=#00000020><color={CodeColor}>{Escape(m.Groups[1].Value)}</color></mark>"));

        // 2. Block-level.
        markdown = ConvertTables(markdown);
        markdown = HorizontalRule.Replace(markdown, "<size=1><color=#FFFFFF40>--------</color></size>");
        markdown = Heading.Replace(markdown, m =>
        {
            int level = Clamp(m.Groups[1].Value.Length, 1, 6);
            return $"<size={HeadingSizes[level - 1]}><b>{m.Groups[2].Value}</b></size>";
        });
        markdown = UnorderedList.Replace(markdown, "  " + Bullet + " $1");

        // 3. Inline emphasis. Bold before italic so **x** isn't eaten as italic.
        markdown = Bold.Replace(markdown, "<b>$1</b>");
        markdown = BoldAlt.Replace(markdown, "<b>$1</b>");
        markdown = Italic.Replace(markdown, "<i>$1</i>");
        markdown = ItalicAlt.Replace(markdown, "<i>$1</i>");
        markdown = Strike.Replace(markdown, "<s>$1</s>");

        // 4. Links -> underlined, colored, clickable via <link>.
        markdown = Link.Replace(markdown, m =>
            $"<link=\"{m.Groups[2].Value}\"><color={LinkColor}><u>{m.Groups[1].Value}</u></color></link>");

        // 5. Restore stashed code.
        for (int i = 0; i < stash.Count; i++)
            markdown = markdown.Replace(Placeholder(i), stash[i]);

        return markdown;
    }

    // Detects contiguous markdown table blocks (header, |---| separator, rows)
    // and renders them as monospace-aligned text. Non-table lines pass through.
    private static string ConvertTables(string markdown)
    {
        if (markdown.IndexOf('|') < 0) return markdown; // fast path: no tables

        string[] lines = markdown.Replace("\r\n", "\n").Split('\n');
        var outSb = new System.Text.StringBuilder(markdown.Length);
        int i = 0;

        while (i < lines.Length)
        {
            // A table needs a header row with '|' followed by a separator row.
            bool isTable = i + 1 < lines.Length &&
                           lines[i].IndexOf('|') >= 0 &&
                           TableSeparator.IsMatch(lines[i + 1]);

            if (!isTable)
            {
                outSb.Append(lines[i]);
                if (i < lines.Length - 1) outSb.Append('\n');
                i++;
                continue;
            }

            // Gather header + all following body rows containing '|'.
            var rows = new List<string[]> { SplitRow(lines[i]) };
            int j = i + 2;
            while (j < lines.Length && lines[j].IndexOf('|') >= 0 &&
                   !TableSeparator.IsMatch(lines[j]))
            {
                rows.Add(SplitRow(lines[j]));
                j++;
            }

            outSb.Append(RenderTable(rows));
            if (j < lines.Length) outSb.Append('\n');
            i = j;
        }

        return outSb.ToString();
    }

    // Splits "| a | b |" into ["a","b"], trimming outer pipes and cell padding.
    private static string[] SplitRow(string line)
    {
        string t = line.Trim();
        if (t.StartsWith("|")) t = t.Substring(1);
        if (t.EndsWith("|")) t = t.Substring(0, t.Length - 1);
        string[] cells = t.Split('|');
        for (int k = 0; k < cells.Length; k++) cells[k] = cells[k].Trim();
        return cells;
    }

    private static string RenderTable(List<string[]> rows)
    {
        // Column count = widest row.
        int cols = 0;
        foreach (var r in rows) if (r.Length > cols) cols = r.Length;

        // Column widths measured on marker-stripped text (so **x** counts as x).
        int[] width = new int[cols];
        foreach (var r in rows)
            for (int c = 0; c < r.Length; c++)
            {
                int w = StripMarkers.Replace(r[c], "").Length;
                if (w > width[c]) width[c] = w;
            }

        var sb = new System.Text.StringBuilder();
        sb.Append("<mspace=").Append(TableMspace).Append('>');
        for (int rIdx = 0; rIdx < rows.Count; rIdx++)
        {
            var r = rows[rIdx];
            for (int c = 0; c < cols; c++)
            {
                string cell = c < r.Length ? r[c] : "";
                int visualLen = StripMarkers.Replace(cell, "").Length;
                int pad = width[c] - visualLen;
                if (rIdx == 0) sb.Append("<b>").Append(cell).Append("</b>");
                else sb.Append(cell);
                if (c < cols - 1) sb.Append(' ', pad + 2); // gutter between cols
            }
            if (rIdx < rows.Count - 1) sb.Append('\n');
        }
        sb.Append("</mspace>");
        return sb.ToString();
    }

    private static string Stash(List<string> stash, string value)
    {
        stash.Add(value);
        return Placeholder(stash.Count - 1);
    }

    private static string Placeholder(int i) => StashOpen + i + StashClose;

    // Escape TMP tag characters inside code so raw '<' isn't parsed as a tag.
    // Whole span is wrapped in one <noparse> so the prefix walker can treat
    // its contents as literal visible glyphs.
    private static string Escape(string s) => "<noparse>" + s + "</noparse>";

    private static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);

    // Container tags that must be closed if still open at the cut point.
    private static readonly HashSet<string> Closable = new HashSet<string>
    {
        "b", "i", "s", "u", "color", "size", "mark", "link", "sub", "sup",
        "align", "font", "style", "indent", "noparse", "mspace"
    };

    /// <summary>Total number of visible glyphs in a rich-text string.</summary>
    public static int CountVisible(string richText)
    {
        if (string.IsNullOrEmpty(richText)) return 0;
        int count = 0, i = 0, n = richText.Length;
        bool inNoparse = false;
        while (i < n)
        {
            if (!inNoparse && richText[i] == '<')
            {
                int close = richText.IndexOf('>', i);
                if (close < 0) { count++; i++; continue; } // stray '<'
                string tag = richText.Substring(i + 1, close - i - 1);
                if (tag.StartsWith("noparse")) inNoparse = true;
                i = close + 1;
                continue;
            }
            if (inNoparse && richText[i] == '<' &&
                i + 10 <= n && richText.Substring(i, 10) == "</noparse>")
            {
                inNoparse = false;
                i += 10;
                continue;
            }
            count++;
            i++;
        }
        return count;
    }

    /// <summary>
    /// Returns a valid rich-text prefix containing the first <paramref name="visible"/>
    /// glyphs, with every still-open container tag closed so layout is correct
    /// and no tag is ever half-open.
    /// </summary>
    public static string BuildVisiblePrefix(string richText, int visible)
    {
        if (string.IsNullOrEmpty(richText) || visible <= 0) return "";

        var sb = new System.Text.StringBuilder(richText.Length);
        var open = new Stack<string>();
        int shown = 0, i = 0, n = richText.Length;

        while (i < n && shown < visible)
        {
            if (richText[i] == '<')
            {
                int close = richText.IndexOf('>', i);
                if (close < 0) { sb.Append(richText[i]); shown++; i++; continue; }

                string raw = richText.Substring(i + 1, close - i - 1);
                sb.Append(richText, i, close - i + 1);
                i = close + 1;

                if (raw.StartsWith("/"))
                {
                    string name = TagName(raw.Substring(1));
                    if (open.Count > 0 && open.Peek() == name) open.Pop();
                    if (name == "noparse")
                    {
                        // handled by pop above
                    }
                }
                else if (!raw.EndsWith("/")) // not self-closing
                {
                    string name = TagName(raw);
                    if (Closable.Contains(name))
                    {
                        open.Push(name);
                        if (name == "noparse")
                        {
                            // Copy noparse body verbatim as visible glyphs.
                            while (i < n && shown < visible)
                            {
                                if (richText[i] == '<' && i + 10 <= n &&
                                    richText.Substring(i, 10) == "</noparse>")
                                    break;
                                sb.Append(richText[i]);
                                shown++;
                                i++;
                            }
                        }
                    }
                }
                continue;
            }

            sb.Append(richText[i]);
            shown++;
            i++;
        }

        // Close whatever is still open, innermost first.
        while (open.Count > 0)
            sb.Append("</").Append(open.Pop()).Append('>');

        return sb.ToString();
    }

    // Tag name = chars up to first space, '=', or end.
    private static string TagName(string raw)
    {
        int end = raw.Length;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == ' ' || c == '=' || c == '\t') { end = i; break; }
        }
        return raw.Substring(0, end).ToLowerInvariant();
    }
}
