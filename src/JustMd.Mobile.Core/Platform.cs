using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JustMd.Core;

namespace JustMd.Mobile.Core
{
    /// <summary>A document the user picked or another app handed over: an opaque key and the name to show for it.</summary>
    public sealed class DocumentRef
    {
        public DocumentRef(string key, string? name)
        {
            Key = key;
            Name = name;
        }

        /// <summary>A <c>content://</c> URI, or a file path. Never shown as a path the user could type.</summary>
        public string Key { get; }

        /// <summary>The file name the provider reports, or null if it reports none.</summary>
        public string? Name { get; }
    }

    /// <summary>
    /// Reads documents by key. Unlike the other platform interfaces, every member may be called from any
    /// thread: reading can be slow (a cloud provider), so the controller calls it off the main thread.
    /// </summary>
    public interface IDocumentSource
    {
        /// <summary>
        /// Reads the whole document. Throws <see cref="System.IO.FileNotFoundException"/> when it is gone,
        /// <see cref="UnauthorizedAccessException"/> when the app may no longer read it,
        /// <see cref="System.IO.InvalidDataException"/> when it is larger than <paramref name="maxBytes"/>
        /// (checked while reading, never trusting a reported size), and <see cref="System.IO.IOException"/>
        /// for any other failure.
        /// </summary>
        byte[] ReadAllBytes(string key, long maxBytes);

        /// <summary>The name the provider reports for the document, or null when it cannot be asked.</summary>
        string? GetDisplayName(string key);

        /// <summary>A short, readable location for tooltips and the recent list ("Documents/notes"), or null.</summary>
        string? DescribeLocation(string key);

        /// <summary>True when the document still exists and the app still holds permission to read it. Reads no content.</summary>
        bool CanRead(string key);

        /// <summary>The app no longer refers to this key (no tab, not in the recent list): give up any kept permission, read and write.</summary>
        void Release(string key);

        /// <summary>
        /// Replaces the whole content of an existing document. There is no atomic swap on a content URI, so
        /// the caller keeps a draft until this has returned. Throws <see cref="System.IO.FileNotFoundException"/>
        /// when the document is gone, <see cref="UnauthorizedAccessException"/> when the app may not change
        /// it, and <see cref="System.IO.IOException"/> for any other failure.
        /// </summary>
        void WriteAllBytes(string key, byte[] bytes);

        /// <summary>
        /// True when the app holds permission to change the document and its provider says it can be
        /// changed. Writes nothing and never throws; a document that cannot be asked counts as not writable.
        /// </summary>
        bool CanWrite(string key);
    }

    /// <summary>Sends messages to the page. Called on the main thread only.</summary>
    public interface IPageChannel
    {
        /// <summary>
        /// Delivers one <c>HostMessage</c>, already serialised. Must not throw; a message is dropped when the
        /// app page is not the loaded page.
        /// </summary>
        void Post(string json);
    }

    public enum ExternalLinkChoice
    {
        Cancel,
        Open,
        Copy,
    }

    /// <summary>The answer to a question with two actions and a way out.</summary>
    public enum ThreeWayChoice
    {
        /// <summary>The cancel button, Back, or a tap outside the dialog.</summary>
        Cancel,
        Yes,
        No,
    }

    /// <summary>Everything the controller needs from the platform's own UI. Called on the main thread only.</summary>
    public interface IPlatformUi
    {
        /// <summary>
        /// Shows the system document picker. Returns the chosen documents with a lasting permission already
        /// taken (read and write where the provider gives both, else read), or an empty list when the user cancelled.
        /// </summary>
        Task<IReadOnlyList<DocumentRef>> PickDocumentsAsync();

        /// <summary>
        /// Shows the system "save as" screen with <paramref name="suggestedName"/> filled in. Returns the
        /// document the user created or chose to replace, with a lasting read and write permission already
        /// taken and the name the provider gave it, or null when the user cancelled. The document exists
        /// (possibly empty) when this returns.
        /// </summary>
        /// <param name="isPlain">Whether to create a plain-text document instead of a Markdown one.</param>
        Task<DocumentRef?> PickSaveTargetAsync(string suggestedName, bool isPlain);

        /// <summary>
        /// Asks a question with three buttons. <see cref="ThreeWayChoice.Cancel"/> also when the dialog is
        /// dismissed any other way.
        /// </summary>
        Task<ThreeWayChoice> ConfirmThreeWayAsync(string message, string yesLabel, string noLabel, string cancelLabel);

        /// <summary>
        /// Asks before leaving the app for a web or mail link. The dialog is native, outside the page, so a
        /// document cannot imitate it. It shows the host from <paramref name="info"/> and every warning in it.
        /// </summary>
        Task<ExternalLinkChoice> ConfirmExternalLinkAsync(Uri uri, ExternalLinkInfo info);

        /// <summary>Opens an already validated http, https or mailto link in another app. False when nothing can open it.</summary>
        bool OpenExternal(Uri uri);

        /// <summary>Puts plain text on the clipboard. False when that failed.</summary>
        bool SetClipboardText(string text);

        /// <summary>Shows a message with a single OK button.</summary>
        Task AlertAsync(string message);

        /// <summary>Asks a yes/no question. True when the user accepted.</summary>
        Task<bool> ConfirmAsync(string message, string acceptLabel, string cancelLabel);

        /// <summary>Whether the system is in dark mode right now.</summary>
        bool IsSystemDark { get; }

        /// <summary>
        /// The effective theme changed (or is known for the first time): colour the areas outside the page
        /// (status bar, navigation bar, cutout) and their icons to match.
        /// </summary>
        void ApplyTheme(bool dark);

        /// <summary>
        /// Settings changed: call <c>ViewerController.SaveSettings</c> soon. Calls arrive in bursts, so the
        /// platform coalesces them into one save.
        /// </summary>
        void ScheduleSave();
    }
}
