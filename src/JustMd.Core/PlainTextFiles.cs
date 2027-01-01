using System;
using System.IO;

namespace JustMd.Core
{
    /// <summary>Knows which documents are plain text, by file name. Every other name is Markdown.</summary>
    public static class PlainTextFiles
    {
        private const string Extension = ".txt";
        private const string MarkdownExtension = ".md";

        public static bool IsPlainTextName(string? name)
        {
            string? extension = Path.GetExtension(name);
            return string.Equals(extension, Extension, StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".text", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The name to suggest when a document is saved as the other kind: its extension replaced. An ending
        /// that is not a document extension is part of the name ("Plan v1.2") and stays.
        /// </summary>
        public static string SuggestName(string name, bool isPlain)
        {
            string stem = IsPlainTextName(name) || MarkdownFiles.IsMarkdownPath(name) ? Path.ChangeExtension(name, null) : name;
            return stem + (isPlain ? Extension : MarkdownExtension);
        }
    }
}
