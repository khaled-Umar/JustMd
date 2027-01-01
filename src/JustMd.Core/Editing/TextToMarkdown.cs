using System;
using System.Text;
using Markdig;
using Markdig.Syntax;

namespace JustMd.Core.Editing
{
    /// <summary>Makes Markdown out of plain text, for "Save as".</summary>
    public static class TextToMarkdown
    {
        private const string HardBreak = "  ";

        private static readonly MarkdownPipeline Pipeline = MarkdownRenderer.BuildPipeline();

        /// <summary>
        /// Keeps the text as it is, except that a line directly followed by another one gets a hard line
        /// break, so the two do not run together. Fenced code is left alone.
        /// </summary>
        /// <param name="text">LF-only.</param>
        public static string Convert(string text)
        {
            string[] lines = text.Split('\n');
            bool[] isCode = FindFencedCode(text, lines.Length);
            var result = new StringBuilder(text.Length + lines.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                result.Append(lines[i]);
                if (i == lines.Length - 1)
                {
                    break;
                }

                if (!isCode[i] && !string.IsNullOrWhiteSpace(lines[i]) && !string.IsNullOrWhiteSpace(lines[i + 1])
                    && !lines[i].EndsWith(HardBreak, StringComparison.Ordinal))
                {
                    result.Append(HardBreak);
                }

                result.Append('\n');
            }

            return result.ToString();
        }

        /// <summary>Uses the same parser as rendering, so a fence counts exactly when it is shown as one. The fences themselves are included.</summary>
        private static bool[] FindFencedCode(string text, int lineCount)
        {
            var isCode = new bool[lineCount];
            MarkdownDocument document;
            try
            {
                document = Markdown.Parse(text, Pipeline);
            }
            catch (ArgumentException)
            {
                return isCode; // nested too deeply for the parser, so it cannot be shown either
            }

            foreach (FencedCodeBlock block in document.Descendants<FencedCodeBlock>())
            {
                // The opening fence, the content, and the closing fence unless the block runs to the end without one.
                int count = 1 + block.Lines.Count + (block.ClosingFencedCharCount > 0 ? 1 : 0);
                Array.Fill(isCode, true, block.Line, Math.Min(count, lineCount - block.Line));
            }

            return isCode;
        }
    }
}
