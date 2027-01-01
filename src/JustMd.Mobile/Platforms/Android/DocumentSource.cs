using Android.Content;
using Android.Content.PM;
using Android.Database;
using Android.OS;
using Android.Provider;
using Android.Systems;
using JustMd.Mobile.Core;
using AUri = Android.Net.Uri;

namespace JustMd.Mobile;

/// <summary>Reads and writes documents through Android's <see cref="ContentResolver"/>, and plain files by path.</summary>
internal sealed class DocumentSource : IDocumentSource
{
    private const string ContentPrefix = "content://";
    private const string DeviceStorageAuthority = "com.android.externalstorage.documents";
    private const string DownloadsAuthority = "com.android.providers.downloads.documents";
    private const int MaxNameLength = 255;

    private static Context Context => Android.App.Application.Context;

    private static ContentResolver Resolver => Context.ContentResolver!;

    public byte[] ReadAllBytes(string key, long maxBytes)
    {
        try
        {
            using Stream stream = IsContent(key)
                ? Resolver.OpenInputStream(AUri.Parse(key)!) ?? throw new IOException("The document could not be opened.")
                : File.OpenRead(key);
            return ReadCapped(stream, maxBytes);
        }
        catch (Exception ex) when (ex is Java.IO.FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileNotFoundException("The document was not found.", ex);
        }
        catch (Java.Lang.SecurityException ex)
        {
            throw new UnauthorizedAccessException("The app may no longer read this document.", ex);
        }
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException or InvalidDataException))
        {
            // Providers are other apps' code and throw whatever they like.
            throw new IOException("The document could not be read.", ex);
        }
    }

    public string? GetDisplayName(string key)
    {
        if (!IsContent(key))
        {
            return CleanName(Path.GetFileName(key));
        }

        try
        {
            using ICursor? cursor = QueryName(key);
            return cursor != null && cursor.MoveToFirst() && !cursor.IsNull(0) ? CleanName(cursor.GetString(0)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string? DescribeLocation(string key)
    {
        try
        {
            if (!IsContent(key))
            {
                return Path.GetDirectoryName(key);
            }

            AUri uri = AUri.Parse(key)!;
            return uri.Authority == DeviceStorageAuthority ? DescribeStorageFolder(uri) : DescribeProvider(uri.Authority);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool CanRead(string key)
    {
        if (!IsContent(key))
        {
            return File.Exists(key);
        }

        try
        {
            // The query fails when the permission is gone and finds nothing when the document is.
            AUri uri = AUri.Parse(key)!;
            using ICursor? cursor = QueryName(key);
            if (cursor == null || !cursor.MoveToFirst())
            {
                return false;
            }

            if (uri.Authority == DownloadsAuthority)
            {
                // This provider still describes a deleted file, but cannot open it.
                using var file = Resolver.OpenFileDescriptor(uri, "r");
                return file != null;
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Release(string key)
    {
        if (!IsContent(key))
        {
            return;
        }

        foreach (ActivityFlags mode in new[] { ActivityFlags.GrantReadUriPermission, ActivityFlags.GrantWriteUriPermission })
        {
            try
            {
                Resolver.ReleasePersistableUriPermission(AUri.Parse(key)!, mode);
            }
            catch (Exception)
            {
                // There was no lasting permission to give up.
            }
        }
    }

    public void WriteAllBytes(string key, byte[] bytes)
    {
        try
        {
            if (IsContent(key))
            {
                WriteContent(AUri.Parse(key)!, bytes);
                return;
            }

            // Truncate, unlike Create, fails when the file is gone.
            using var file = new FileStream(key, FileMode.Truncate, FileAccess.Write);
            file.Write(bytes, 0, bytes.Length);
        }
        catch (Exception ex) when (ex is Java.IO.FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileNotFoundException("The document was not found.", ex);
        }
        catch (Java.Lang.SecurityException ex)
        {
            throw new UnauthorizedAccessException("The app may not change this document.", ex);
        }
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException))
        {
            throw new IOException("The document could not be written.", ex);
        }
    }

    public bool CanWrite(string key)
    {
        try
        {
            if (!IsContent(key))
            {
                return File.Exists(key) && !File.GetAttributes(key).HasFlag(FileAttributes.ReadOnly);
            }

            // This also counts a permission that ends with the app.
            AUri uri = AUri.Parse(key)!;
            return Context.CheckCallingOrSelfUriPermission(uri, ActivityFlags.GrantWriteUriPermission) == Permission.Granted
                && (ProviderAllowsWriting(uri) ?? !DocumentsContract.IsDocumentUri(Context, uri));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsContent(string key) => key.StartsWith(ContentPrefix, StringComparison.Ordinal);

    /// <summary>What the provider says about the document, or null when it does not say. The picker grants write permission even for documents that cannot be changed.</summary>
    private static bool? ProviderAllowsWriting(AUri uri)
    {
        try
        {
            using ICursor? cursor = Resolver.Query(uri, new[] { DocumentsContract.Document.ColumnFlags }, null, null, null);
            int column = cursor?.GetColumnIndex(DocumentsContract.Document.ColumnFlags) ?? -1;
            if (column < 0 || !cursor!.MoveToFirst() || cursor.IsNull(column))
            {
                return null;
            }

            return ((DocumentContractFlags)cursor.GetInt(column)).HasFlag(DocumentContractFlags.SupportsWrite);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void WriteContent(AUri uri, byte[] bytes)
    {
        using ParcelFileDescriptor file = OpenForWriting(uri);
        using var stream = new ParcelFileDescriptor.AutoCloseOutputStream(file);
        try
        {
            // Since Android 10 plain "w" keeps the old content, and a shorter text would leave its end behind.
            // The size is -1 for a pipe, which has nothing to cut off.
            if (file.StatSize > 0)
            {
                Os.Ftruncate(file.FileDescriptor, 0);
            }

            stream.Write(bytes);
            stream.Flush();
            if (file.StatSize >= 0)
            {
                Sync(file);
            }
        }
        finally
        {
            stream.Close();
        }
    }

    private static ParcelFileDescriptor OpenForWriting(AUri uri)
    {
        try
        {
            return Open("wt");
        }
        catch (Exception ex) when (ex is not Java.Lang.SecurityException)
        {
            return Open("w"); // not every provider knows the truncating mode
        }

        ParcelFileDescriptor Open(string mode) =>
            Resolver.OpenFileDescriptor(uri, mode) ?? throw new IOException("The document could not be opened.");
    }

    /// <summary>Waits until the content is stored. Closing a descriptor hides write errors; this reports them.</summary>
    private static void Sync(ParcelFileDescriptor file)
    {
        try
        {
            Os.Fsync(file.FileDescriptor);
        }
        catch (ErrnoException ex) when (ex.Errno == OsConstants.Einval)
        {
            // A file the provider only emulates, without support for this.
        }
    }

    private static ICursor? QueryName(string key) =>
        Resolver.Query(AUri.Parse(key)!, new[] { IOpenableColumns.DisplayName }, null, null, null);

    private static byte[] ReadCapped(Stream stream, long maxBytes)
    {
        using var result = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (result.Length + read > maxBytes)
            {
                throw new InvalidDataException($"The file is larger than {maxBytes / (1024 * 1024)} MB.");
            }

            result.Write(buffer, 0, read);
        }

        return result.ToArray();
    }

    /// <summary>A name from another app: drops path separators, control characters and direction overrides that disguise an extension.</summary>
    private static string? CleanName(string? name)
    {
        if (name == null)
        {
            return null;
        }

        string clean = string.Concat(name.Where(c =>
            c != '/' && c != '\\' && !char.IsControl(c) && c is not ((>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))).Trim();
        if (clean.Length > MaxNameLength)
        {
            clean = clean[..MaxNameLength];
        }

        return clean.Length == 0 ? null : clean;
    }

    /// <summary>Document ids of device storage look like "primary:Documents/notes/a.md" or "1A2B-3C4D:notes/a.md".</summary>
    private static string DescribeStorageFolder(AUri uri)
    {
        string id = DocumentsContract.GetDocumentId(uri)!;
        int colon = id.IndexOf(':', StringComparison.Ordinal);
        string volume = id[..Math.Max(colon, 0)];
        string path = id[(colon + 1)..];
        string folder = path[..Math.Max(path.LastIndexOf('/'), 0)];
        if (volume is "primary" or "home")
        {
            return folder.Length > 0 ? folder : "Device storage";
        }

        return folder.Length > 0 ? "SD card/" + folder : "SD card";
    }

    private static string? DescribeProvider(string? authority)
    {
        if (string.IsNullOrEmpty(authority))
        {
            return null;
        }

        // Null when Android hides that app from this one.
        string? label = Context.PackageManager is { } packages
            ? packages.ResolveContentProvider(authority, 0)?.LoadLabel(packages)
            : null;
        return string.IsNullOrWhiteSpace(label) ? authority : label;
    }
}
