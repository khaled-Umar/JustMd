using System;
using System.Collections.Generic;

namespace JustMd.Mobile.Core
{
    /// <summary>
    /// What to call each document on screen. A key says nothing readable, so names and locations come from
    /// the platform, are asked for once and kept in memory. Used on the main thread only.
    /// </summary>
    internal sealed class DocumentNames
    {
        private const string Unnamed = "Document";

        private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The document's name, or the best guess from its key while the name is not known.</summary>
        public string NameOf(string key) =>
            _entries.TryGetValue(key, out Entry? entry) && entry.Name != null ? entry.Name : FallbackName(key);

        /// <summary>The document's readable location, or null when there is none (yet).</summary>
        public string? LocationOf(string key) =>
            _entries.TryGetValue(key, out Entry? entry) ? entry.Location : null;

        /// <summary>Records the name that came with a document; a blank one changes nothing.</summary>
        public void SetName(string key, string? name)
        {
            if (Clean(name) is string known)
            {
                EntryFor(key).Name = known;
            }
        }

        /// <summary>
        /// Picks the keys the platform has to be asked about and marks them as being asked, until
        /// <see cref="Complete"/>. A document whose name could not be found is asked about again.
        /// </summary>
        public List<string> TakeUnknown(IEnumerable<string> keys)
        {
            var unknown = new List<string>();
            foreach (string key in keys)
            {
                bool known = _entries.TryGetValue(key, out Entry? entry) && entry.Asked && entry.Name != null;
                if (!known && _pending.Add(key))
                {
                    unknown.Add(key);
                }
            }

            return unknown;
        }

        /// <summary>Stores the platform's answer. Returns true if the document is now shown differently.</summary>
        public bool Complete(string key, string? name, string? location)
        {
            _pending.Remove(key);
            string shownName = NameOf(key);
            string? shownLocation = LocationOf(key);
            Entry entry = EntryFor(key);
            entry.Name ??= Clean(name);
            entry.Location = Clean(location) ?? entry.Location;
            entry.Asked = true;
            return NameOf(key) != shownName || entry.Location != shownLocation;
        }

        /// <summary>Drops the answer for a document the app no longer refers to.</summary>
        public void Forget(string key)
        {
            _pending.Remove(key);
            _entries.Remove(key);
        }

        /// <summary>The text after the last separator of the key: "a b.md" for "content://x/document/primary%3Anotes%2Fa%20b.md".</summary>
        internal static string FallbackName(string key)
        {
            bool isUri = key.StartsWith("content://", StringComparison.Ordinal);
            string text = (isUri ? Uri.UnescapeDataString(key) : key).TrimEnd('/', '\\', ':');
            int separator = isUri ? text.LastIndexOfAny(new[] { '/', ':' }) : text.LastIndexOfAny(new[] { '/', '\\' });
            return Clean(text.Substring(separator + 1)) ?? Unnamed;
        }

        private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        private Entry EntryFor(string key)
        {
            if (!_entries.TryGetValue(key, out Entry? entry))
            {
                entry = new Entry();
                _entries.Add(key, entry);
            }

            return entry;
        }

        private sealed class Entry
        {
            public string? Name { get; set; }

            public string? Location { get; set; }

            /// <summary>The platform has answered, so a missing location is final.</summary>
            public bool Asked { get; set; }
        }
    }
}
