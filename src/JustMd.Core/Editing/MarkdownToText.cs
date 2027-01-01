using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Markdig;
using Markdig.Extensions.Abbreviations;
using Markdig.Extensions.Alerts;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace JustMd.Core.Editing
{
    /// <summary>Makes plain text out of Markdown, for "Save as": the signs go, the structure stays readable.</summary>
    public static class MarkdownToText
    {
        private const string HorizontalRule = "----------";

        private static readonly MarkdownPipeline Pipeline = MarkdownRenderer.BuildPipeline();

        /// <param name="body">A document body as the editor has it, see <see cref="DocumentText.Body"/>.</param>
        /// <returns>LF-only text without a final line break. Markdown nested too deeply to be read comes back unchanged.</returns>
        public static string Convert(string body)
        {
            // Front matter is already split off. What looks like it here is content, and a blank line first keeps it that.
            string source = "\n" + DocumentText.ToLf(body);
            try
            {
                return string.Join('\n', new Converter(source).Children(Markdown.Parse(source, Pipeline), separate: true));
            }
            catch (Exception ex) when (ex is ArgumentException or InsufficientExecutionStackException)
            {
                return body;
            }
        }

        private sealed class Converter
        {
            private readonly string _source;

            public Converter(string source) => _source = source;

            // ---------- blocks ----------

            /// <param name="separate">Whether an empty line goes between the blocks.</param>
            public List<string> Children(ContainerBlock container, bool separate) =>
                Join(container.Select(Lines), separate);

            private static List<string> Join(IEnumerable<List<string>> blocks, bool separate)
            {
                var result = new List<string>();
                foreach (List<string> lines in blocks.Where(lines => lines.Count > 0))
                {
                    if (separate && result.Count > 0)
                    {
                        result.Add(string.Empty);
                    }

                    result.AddRange(lines);
                }

                return result;
            }

            /// <summary>The lines of one block; none for a block that shows nothing.</summary>
            private List<string> Lines(Block block)
            {
                RuntimeHelpers.EnsureSufficientExecutionStack();
                return block switch
                {
                    ThematicBreakBlock => new List<string> { HorizontalRule },
                    HtmlBlock html => TextLines(WithoutTags(html.Lines.ToString())).Where(line => line.Length > 0).ToList(),
                    LeafBlock { Inline: null } leaf => RawLines(leaf),
                    LeafBlock leaf => TextLines(InlineText(leaf.Inline!)),
                    LinkReferenceDefinitionGroup => new List<string>(),
                    ListBlock list => Join(list.Select((item, index) => ItemLines(list, (ListItemBlock)item, index)), list.IsLoose),
                    Table table => table.OfType<TableRow>().Select(RowText).ToList(),
                    AlertBlock alert => Join(new[] { new List<string> { AlertTitle(alert) }, Children(alert, separate: true) }, separate: true),
                    Footnote note => Indent(Children(note, separate: true), NoteMark(note) + " "),
                    ContainerBlock container => Children(container, separate: true),
                    _ => new List<string>(),
                };
            }

            private static List<string> RawLines(LeafBlock block) =>
                block.Lines.Count == 0 ? new List<string>() : block.Lines.ToString().Split('\n').ToList();

            /// <summary>The lines of running text. Blank ones at the ends would add to the empty line between blocks.</summary>
            private static List<string> TextLines(string text)
            {
                string trimmed = text.Trim(' ', '\t', '\n');
                return trimmed.Length == 0
                    ? new List<string>()
                    : trimmed.Split('\n').Select(line => line.Trim(' ', '\t')).ToList();
            }

            private List<string> ItemLines(ListBlock list, ListItemBlock item, int index)
            {
                string marker = !list.IsOrdered ? "-"
                    : list.BulletType == '1' ? Number(list, index) + list.OrderedDelimiter
                    : SourceOf(item).Split(' ', '\t', '\n')[0]; // letters and Roman numbers
                List<string> lines = Children(item, list.IsLoose);
                return lines.Count == 0 ? new List<string> { marker } : Indent(lines, marker + " ");
            }

            /// <summary>Counted like the list is shown: its source may number every item "1.".</summary>
            private static string Number(ListBlock list, int index)
            {
                _ = long.TryParse(list.OrderedStart ?? list.DefaultOrderedStart, NumberStyles.None, CultureInfo.InvariantCulture, out long start);
                return (start + index).ToString(CultureInfo.InvariantCulture);
            }

            /// <summary>Puts <paramref name="first"/> before the first line and lines the others up with it.</summary>
            private static List<string> Indent(List<string> lines, string first)
            {
                var indent = new string(' ', first.Length);
                return lines.Select((line, i) => i == 0 ? first + line : line.Length == 0 ? line : indent + line).ToList();
            }

            private string RowText(TableRow row) =>
                string.Join(" | ", row.OfType<TableCell>().Select(cell =>
                    string.Join(' ', Children(cell, separate: false).Where(line => line.Length > 0)))).TrimEnd();

            /// <summary>"Note" for "[!NOTE]": the word a reader sees above the alert.</summary>
            private static string AlertTitle(AlertBlock alert) =>
                CultureInfo.InvariantCulture.TextInfo.ToTitleCase(alert.Kind.ToString().ToLowerInvariant());

            private static string NoteMark(Footnote note) => "[" + note.Order.ToString(CultureInfo.InvariantCulture) + "]";

            // ---------- inlines ----------

            private string InlineText(ContainerInline container)
            {
                var text = new StringBuilder();
                Append(text, container);
                return text.ToString();
            }

            private void Append(StringBuilder text, ContainerInline container)
            {
                RuntimeHelpers.EnsureSufficientExecutionStack();
                foreach (Inline inline in container)
                {
                    switch (inline)
                    {
                        case LiteralInline literal:
                            text.Append(literal.Content.ToString());
                            break;
                        case CodeInline code:
                            text.Append(code.Content);
                            break;
                        case LineBreakInline when inline.PreviousSibling is HtmlInline previous && IsLineBreakTag(previous.Tag):
                            break; // the two are one line break, as when the document is shown
                        case LineBreakInline:
                            text.Append('\n');
                            break;
                        case HtmlInline html:
                            text.Append(WithoutTags(html.Tag));
                            break;
                        case HtmlEntityInline entity:
                            text.Append(entity.Transcoded.ToString());
                            break;
                        case AutolinkInline link:
                            text.Append(link.Url);
                            break;
                        case LinkInline link:
                            AppendLink(text, link);
                            break;
                        case TaskList task:
                            text.Append(task.Checked ? "[x]" : "[ ]");
                            break;
                        case FootnoteLink note:
                            text.Append(note.IsBackLink ? string.Empty : NoteMark(note.Footnote));
                            break;
                        case AbbreviationInline abbreviation:
                            text.Append(abbreviation.Abbreviation.Label);
                            break;
                        case DelimiterInline delimiter:
                            text.Append(delimiter.ToLiteral());
                            Append(text, delimiter);
                            break;
                        case ContainerInline nested:
                            Append(text, nested);
                            break;
                        default:
                            text.Append(SourceOf(inline));
                            break;
                    }
                }
            }

            private void AppendLink(StringBuilder text, LinkInline link)
            {
                string shown = InlineText(link);
                string address = link.GetDynamicUrl?.Invoke() ?? link.Url ?? string.Empty;
                text.Append(shown);
                if (link.IsImage || link.IsAutoLink || address.Length == 0 || address == shown || address == "mailto:" + shown)
                {
                    return;
                }

                text.Append(string.IsNullOrWhiteSpace(shown) ? address : " (" + address + ")");
            }

            private string SourceOf(MarkdownObject node)
            {
                int start = Math.Clamp(node.Span.Start, 0, _source.Length);
                int end = Math.Clamp(node.Span.End + 1, start, _source.Length);
                return _source.Substring(start, end - start);
            }

            // ---------- HTML ----------

            private static bool IsLineBreakTag(string tag) => TagName(tag, 0) == "br";

            /// <summary>Drops the tags and comments, and script and style with their content; <c>&lt;br&gt;</c> becomes a line break.</summary>
            private static string WithoutTags(string html)
            {
                var text = new StringBuilder();
                int position = 0;
                while (position < html.Length)
                {
                    int open = html.IndexOf('<', position);
                    if (open < 0)
                    {
                        open = html.Length;
                    }

                    text.Append(WebUtility.HtmlDecode(html.Substring(position, open - position)));
                    if (open == html.Length)
                    {
                        break;
                    }

                    position = TagEnd(html, open);
                    if (position == open + 1)
                    {
                        text.Append('<'); // not a tag
                        continue;
                    }

                    string name = TagName(html, open);
                    if (name == "br")
                    {
                        text.Append('\n');
                        if (position < html.Length && html[position] == '\n')
                        {
                            position++;
                        }
                    }
                    else if (name is "script" or "style")
                    {
                        int close = html.IndexOf("</" + name, position, StringComparison.OrdinalIgnoreCase);
                        position = close < 0 ? html.Length : close;
                    }
                }

                return text.ToString();
            }

            /// <summary>The position after the tag or comment that starts at <paramref name="open"/>, or after the "&lt;" alone if none does.</summary>
            private static int TagEnd(string html, int open)
            {
                if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
                {
                    int close = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                    return close < 0 ? html.Length : close + 3;
                }

                if (open + 1 == html.Length || !(char.IsAsciiLetter(html[open + 1]) || html[open + 1] is '/' or '!' or '?'))
                {
                    return open + 1;
                }

                char quote = '\0';
                for (int i = open + 1; i < html.Length; i++)
                {
                    char c = html[i];
                    if (quote != '\0')
                    {
                        quote = c == quote ? '\0' : quote;
                    }
                    else if (c == '>')
                    {
                        return i + 1;
                    }
                    else if (c is '"' or '\'')
                    {
                        quote = c;
                    }
                }

                // Never closed: a browser drops the rest, but text must not be lost over a missing ">".
                return open + 1;
            }

            /// <summary>The lower-case name of an opening tag; empty for anything else.</summary>
            private static string TagName(string html, int open)
            {
                int end = open + 1;
                while (end < html.Length && char.IsAsciiLetterOrDigit(html[end]))
                {
                    end++;
                }

                return html.Substring(open + 1, end - open - 1).ToLowerInvariant();
            }
        }
    }
}
