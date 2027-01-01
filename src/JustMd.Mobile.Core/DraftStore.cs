using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JustMd.Mobile.Core
{
    /// <summary>Unsaved editor text kept in the app's private storage, so it survives Android killing the app.</summary>
    public sealed class Draft
    {
        /// <summary>Names the draft's file. Made up by the controller, one per editing tab.</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>The document being edited, or null for a tab that has no file yet.</summary>
        public string? Key { get; set; }

        /// <summary>The editor's text, as the page handed it over.</summary>
        public string Markdown { get; set; } = string.Empty;

        public bool Rtl { get; set; }

        /// <summary>The text is that of a plain-text document, not Markdown.</summary>
        public bool Plain { get; set; }

        /// <summary>A hash of the file's text when editing started or it was last saved, to notice that it changed since. Null without a file.</summary>
        public string? BaseHash { get; set; }
    }

    /// <summary>
    /// Stores drafts as one file each in a folder of the app's private storage. Every member may be called
    /// from any thread and none throws: a draft that cannot be written or read is reported, not fatal.
    /// </summary>
    public sealed class DraftStore
    {
        private const string Extension = ".json";
        private const string TempExtension = ".tmp";
        private const int MaxIdLength = 64;

        // The default encoder would write every Arabic letter as a six-character escape.
        private static readonly DraftJson Json = new(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        private readonly object _gate = new();

        /// <param name="directory">The folder for the draft files. Created when the first draft is saved.</param>
        public DraftStore(string directory)
        {
            Directory = directory ?? throw new ArgumentNullException(nameof(directory));
        }

        public string Directory { get; }

        /// <summary>Every readable draft, oldest first. A file that is damaged is skipped and removed.</summary>
        public IReadOnlyList<Draft> LoadAll()
        {
            var drafts = new List<Draft>();
            lock (_gate)
            {
                foreach (FileInfo file in ListFiles())
                {
                    if (file.Extension != Extension)
                    {
                        TryDelete(file.FullName); // left behind by a crash while a draft was being written
                        continue;
                    }

                    byte[] bytes;
                    try
                    {
                        bytes = File.ReadAllBytes(file.FullName);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        continue; // not known to be damaged, so it stays for the next start
                    }

                    if (Parse(bytes) is Draft draft && draft.Id + Extension == file.Name)
                    {
                        drafts.Add(draft);
                    }
                    else
                    {
                        TryDelete(file.FullName);
                    }
                }
            }

            return drafts;
        }

        /// <summary>Writes the draft so that a crash leaves either the old or the new file. False when it could not be written.</summary>
        public bool Save(Draft draft)
        {
            if (draft == null || !IsValidId(draft.Id))
            {
                return false;
            }

            string target = PathOf(draft.Id);
            string temp = target + TempExtension;
            lock (_gate)
            {
                try
                {
                    System.IO.Directory.CreateDirectory(Directory);
                    using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(stream, draft, Json.Draft);
                        stream.Flush(flushToDisk: true);
                    }

                    File.Move(temp, target, overwrite: true);
                    return true;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    TryDelete(temp);
                    return false;
                }
            }
        }

        public void Delete(string id)
        {
            if (IsValidId(id))
            {
                lock (_gate)
                {
                    TryDelete(PathOf(id));
                }
            }
        }

        private List<FileInfo> ListFiles()
        {
            try
            {
                var folder = new DirectoryInfo(Directory);
                return folder.Exists
                    ? folder.GetFiles().Where(f => f.Extension is Extension or TempExtension)
                        .OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).ToList()
                    : new List<FileInfo>();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return new List<FileInfo>();
            }
        }

        private static Draft? Parse(byte[] bytes)
        {
            try
            {
                return JsonSerializer.Deserialize(bytes, Json.Draft) is { Id: not null, Markdown: not null } draft ? draft : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return null;
            }
        }

        /// <summary>The id becomes a file name, so nothing that could point outside the folder is let through.</summary>
        private static bool IsValidId(string? id) =>
            id is { Length: > 0 and <= MaxIdLength } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

        private string PathOf(string id) => Path.Combine(Directory, id + Extension);

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Nothing more to do; the next start tries again.
            }
        }
    }

    [JsonSerializable(typeof(Draft))]
    internal sealed partial class DraftJson : JsonSerializerContext
    {
    }
}
