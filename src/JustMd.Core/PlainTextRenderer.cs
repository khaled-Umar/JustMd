using System;
using System.Text;

namespace JustMd.Core
{
    /// <summary>Shows plain text as HTML: one paragraph per line, so each line gets its own direction.</summary>
    public static class PlainTextRenderer
    {
        /// <param name="text">LF-only, without the file's final line break.</param>
        public static string RenderHtml(string text)
        {
            var html = new StringBuilder("<div class=\"plain-text\">", text.Length + 64);
            foreach (string line in text.Split('\n'))
            {
                html.Append("<p dir=\"auto\">").Append(line.Length == 0 ? "<br>" : Escape(line)).Append("</p>");
            }

            return html.Append("</div>").ToString();
        }

        // Not WebUtility.HtmlEncode: that also rewrites characters that are safe as they are.
        private static string Escape(string line) =>
            line.Replace("&", "&amp;", StringComparison.Ordinal)
                .Replace("<", "&lt;", StringComparison.Ordinal)
                .Replace(">", "&gt;", StringComparison.Ordinal)
                .Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
