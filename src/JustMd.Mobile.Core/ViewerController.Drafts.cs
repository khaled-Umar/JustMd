using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using JustMd.Core.Editing;
using JustMd.Core.Messaging;
using JustMd.Core.Tabs;

namespace JustMd.Mobile.Core
{
    /// <summary>
    /// Drafts: unsaved editor text lives only in the page, and Android ends apps and page processes without
    /// warning, so it is also kept in the app's storage. Draft files are written and deleted on the main
    /// thread on purpose: a write can then never land after the delete that was meant to follow it.
    /// </summary>
    public sealed partial class ViewerController
    {
        /// <summary>Tab id to the draft last stored for it.</summary>
        private readonly Dictionary<int, Draft> _storedDrafts = new();

        /// <summary>
        /// Tab id to the draft the page has yet to be given. Until then this, not the page, holds the
        /// tab's unsaved text, and <see cref="DocumentTab.Document"/> may still be null.
        /// </summary>
        private readonly Dictionary<int, Draft> _pendingDrafts = new();

        /// <summary>Tabs whose user has been told that the document behind the draft could not be read.</summary>
        private readonly HashSet<int> _unreadableTold = new();

        /// <summary>
        /// The app is no longer in front (the activity stopped). Android may kill it from here on without
        /// another word, so unsaved editor text is written to drafts and the settings are saved. The task
        /// completes when both are done; the platform does not wait for it.
        /// </summary>
        public async Task OnBackgroundAsync()
        {
            try
            {
                SaveSettings(); // first: the page may take its time, and the app may not live that long
                await Task.WhenAll(_tabs.Tabs.Where(HasPageEditor).Select(CaptureDraftAsync).ToList());
                SaveSettings();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The user is not looking, and the drafts stored so far are intact.
            }
        }

        /// <summary>Opens the tabs of the stored drafts. Their documents are read when the tabs are shown.</summary>
        private void RestoreDrafts()
        {
            foreach (Draft draft in _drafts.LoadAll())
            {
                DocumentTab? tab = Keys.IsAcceptable(Keys.Normalize(draft.Key)) ? _tabs.Open(draft.Key!, out _) : null;
                if (tab == null || tab.IsEditing)
                {
                    tab = _tabs.NewUntitled(); // no document, or a second draft of the same one: never drop the text
                }

                tab.IsEditing = true;
                tab.IsDirty = true;
                _storedDrafts[tab.Id] = draft;
                _pendingDrafts[tab.Id] = draft;
                if (_tabs.Active == null)
                {
                    _tabs.Activate(tab);
                }
            }
        }

        /// <summary>Asks the page for a tab's text and brings its draft up to date. Without an answer an older draft stays as it is.</summary>
        private async Task CaptureDraftAsync(DocumentTab tab)
        {
            int revision = tab.EditRevision;
            WebMessage? content = await RequestContentAsync(tab, peek: true);
            if (content == null || !HasPageEditor(tab) || tab.Document == null || revision != tab.EditRevision)
            {
                return;
            }

            if (DiffersFromSaved(tab.Document, content))
            {
                SetDirty(tab, true);
            }

            if (content.Error != null)
            {
                return;
            }

            if (tab.IsDirty)
            {
                StoreDraft(tab, content.Markdown!, content.Rtl);
            }
            else if (!_savesInFlight.Contains(tab.Id)) // until a write is verified, its draft may be the only good copy
            {
                DeleteDraft(tab);
            }
        }

        private void StoreDraft(DocumentTab tab, string markdown, bool rtl)
        {
            var draft = new Draft
            {
                Id = _storedDrafts.TryGetValue(tab.Id, out Draft? stored) ? stored.Id : Guid.NewGuid().ToString("N"),
                Key = tab.Path,
                Markdown = markdown,
                Rtl = rtl,
                Plain = IsPlain(tab),
                BaseHash = tab.IsUntitled || tab.LastSavedText == null ? null : HashOf(tab.LastSavedText),
            };
            _storedDrafts[tab.Id] = draft; // even if the write fails: it can still help a restarted page
            _drafts.Save(draft);
        }

        private void DeleteDraft(DocumentTab tab)
        {
            _pendingDrafts.Remove(tab.Id);
            _unreadableTold.Remove(tab.Id);
            if (_storedDrafts.Remove(tab.Id, out Draft? draft))
            {
                _drafts.Delete(draft.Id);
            }
        }

        private static string HashOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        /// <summary>Gives the page a tab's draft together with the saved state it belongs to.</summary>
        private async Task ShowDraftAsync(DocumentTab tab, Draft draft)
        {
            bool readable = await LoadDraftBaseAsync(tab, draft);
            if (!_pageReady || !tab.IsEditing || !ReferenceEquals(tab, _tabs.Active))
            {
                return; // still pending, for the next time the tab is shown
            }

            if (!_pendingDrafts.TryGetValue(tab.Id, out Draft? current))
            {
                PostEdit(tab); // saved or shown meanwhile; the page ignores an "edit" it already has
                return;
            }

            if (!ReferenceEquals(current, draft))
            {
                return; // the page restarted meanwhile, and its "ready" shows the newer draft
            }

            _pendingDrafts.Remove(tab.Id);
            PostEdit(tab, draft);
            if (!readable && _unreadableTold.Add(tab.Id))
            {
                await _ui.AlertAsync(NameOf(tab) + " could not be read, so your unsaved changes are shown without it. " +
                                     "Use \"Save as\" to keep them.");
            }
        }

        /// <summary>
        /// Reads the document a pending draft belongs to and makes it the tab's saved state. Returns false if
        /// it could not be read and the saved state had to be made up.
        /// </summary>
        private async Task<bool> LoadDraftBaseAsync(DocumentTab tab, Draft draft)
        {
            if (tab.Path is not string path)
            {
                SetDraftBase(tab, NewDocument(draft.Plain), null);
                return true;
            }

            ReadResult read = await ReadDocumentAsync(path, MaxEditableBytes);
            bool writable = await CanWriteAsync(path);
            if (!IsStillEditing(tab, path) || !_pendingDrafts.TryGetValue(tab.Id, out Draft? current) || !ReferenceEquals(current, draft))
            {
                return true;
            }

            MarkReadOnly(tab, !writable);
            if (read.Text == null || read.Encoding == null)
            {
                if (tab.LastSavedText != null)
                {
                    return true; // only the page restarted: what was read before is still the saved state
                }

                SetDraftBase(tab, NewDocument(draft.Plain), null);
                return false;
            }

            SetDraftBase(tab, DocumentText.Parse(read.Text, read.Encoding, draft.Plain), read.Text);
            if (HashOf(read.Text) != draft.BaseHash)
            {
                tab.ExternalChangePending = true;
                _externalChangeNotShown.Add(tab.Id);
            }

            return true;
        }

        private void SetDraftBase(DocumentTab tab, DocumentText document, string? lastSavedText)
        {
            SetEditorDocument(tab, document, lastSavedText);
            _externalChangeNotShown.Remove(tab.Id);
            tab.IsDirty = true;
        }
    }
}
