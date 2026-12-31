using System;
using System.Collections.Generic;
using System.Linq;
using JustMd.Core.Tabs;

namespace JustMd.Core.Settings
{
    /// <summary>Operations on the list of recently opened files: newest first, no duplicates, at most <see cref="MaxEntries"/>.</summary>
    public static class RecentFileList
    {
        public const int MaxEntries = 15;

        /// <summary>Puts a file at the front. Returns false, changing nothing, if the path is not acceptable or already first.</summary>
        public static bool Add(List<string> files, string? path, DocumentKeys? keys = null)
        {
            if (Clean(path, keys) is not string file)
            {
                return false;
            }

            int index = IndexOf(files, file);
            if (index == 0)
            {
                return false;
            }

            if (index > 0)
            {
                files.RemoveAt(index);
            }

            files.Insert(0, file);
            Trim(files);
            return true;
        }

        /// <summary>Returns false if the file was not in the list.</summary>
        public static bool Remove(List<string> files, string? path, DocumentKeys? keys = null)
        {
            int index = Clean(path, keys) is string file ? IndexOf(files, file) : -1;
            if (index < 0)
            {
                return false;
            }

            files.RemoveAt(index);
            return true;
        }

        /// <summary>Drops empty, unacceptable and duplicate entries and anything over the limit (hand-edited files).</summary>
        public static void Normalize(List<string> files, DocumentKeys? keys = null)
        {
            var kept = new List<string>();
            foreach (string? entry in files)
            {
                if (Clean(entry, keys) is string file && IndexOf(kept, file) < 0)
                {
                    kept.Add(file);
                }
            }

            Trim(kept);
            files.Clear();
            files.AddRange(kept);
        }

        public static bool AreEqual(List<string> a, List<string> b) => a.SequenceEqual(b, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Applies what one window did to its list (<paramref name="baseline"/> to <paramref name="current"/>)
        /// to the list another window may have saved meanwhile (<paramref name="onDisk"/>).
        /// </summary>
        public static List<string> Merge(List<string> current, List<string> baseline, List<string> onDisk)
        {
            // What this window opened since the baseline sits at the front; the rest keeps baseline order.
            int mine = current.Count;
            int limit = baseline.Count;
            while (mine > 0)
            {
                int at = IndexOf(baseline, current[mine - 1]);
                if (at < 0 || at >= limit)
                {
                    break;
                }

                limit = at;
                mine--;
            }

            List<string> result = current.Take(mine).ToList();
            foreach (string path in onDisk)
            {
                // Keep theirs unless this window removed it.
                if (IndexOf(result, path) < 0 && (IndexOf(current, path) >= 0 || IndexOf(baseline, path) < 0))
                {
                    result.Add(path);
                }
            }

            Trim(result);
            return result;
        }

        private static string? Clean(string? path, DocumentKeys? keys)
        {
            keys ??= DocumentKeys.FilePaths;
            return keys.Normalize(path) is string file && keys.IsAcceptable(file) ? file : null;
        }

        private static int IndexOf(List<string> files, string path) =>
            files.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));

        private static void Trim(List<string> files)
        {
            if (files.Count > MaxEntries)
            {
                files.RemoveRange(MaxEntries, files.Count - MaxEntries);
            }
        }
    }
}
