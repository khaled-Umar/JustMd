using System;
using System.Linq;

namespace JustMd.Core.Tabs
{
    /// <summary>
    /// Which strings can identify a document: file paths only, or also the opaque "content://" URIs
    /// Android uses. Passed to whatever stores or compares document keys.
    /// </summary>
    public sealed class DocumentKeys
    {
        public const int MaxContentUriLength = 8192;

        private const string ContentPrefix = "content://";

        private readonly bool _allowContentUris;

        private DocumentKeys(bool allowContentUris)
        {
            _allowContentUris = allowContentUris;
        }

        /// <summary>File paths only. The default everywhere.</summary>
        public static DocumentKeys FilePaths { get; } = new(allowContentUris: false);

        /// <summary>File paths, plus "content://" URIs kept exactly as received.</summary>
        public static DocumentKeys FilePathsAndContentUris { get; } = new(allowContentUris: true);

        /// <summary>
        /// The form a key is stored and compared in: a content URI is only trimmed, anything else
        /// goes through <see cref="DocumentPaths.Normalize"/>. Returns null for empty or invalid input.
        /// </summary>
        public string? Normalize(string? key)
        {
            string? trimmed = key?.Trim();
            return IsContentUri(trimmed) ? trimmed : DocumentPaths.Normalize(key);
        }

        /// <summary>True for a normalised key that may be remembered and reopened.</summary>
        public bool IsAcceptable(string? key) => IsContentUri(key) || InstanceProtocol.IsAcceptablePath(key);

        /// <summary>True for a well-formed "content://" URI, if this policy allows them.</summary>
        public bool IsContentUri(string? key) =>
            _allowContentUris
            && key != null
            && key.Length <= MaxContentUriLength
            && key.StartsWith(ContentPrefix, StringComparison.Ordinal)
            && !key.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
            && Uri.TryCreate(key, UriKind.Absolute, out Uri? uri)
            && uri.Authority.Length > 0;
    }
}
