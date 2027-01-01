using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using JustMd.Core;
using JustMd.Core.Editing;
using JustMd.Core.Messaging;
using JustMd.Core.Settings;
using JustMd.Core.Tabs;

namespace JustMd.Mobile.Core
{
    /// <summary>
    /// Edit mode: the counterpart of the Windows <c>MainForm.Editing.cs</c>. There is no file watcher; a
    /// document is looked at again when the app comes to the front and before it is overwritten.
    /// </summary>
    public sealed partial class ViewerController
    {
        /// <summary>The one exception to "a document only enters edit mode when the user asks".</summary>
        private const bool NewFileEntersEditMode = true;

        /// <summary>A document that has no file yet. Its lines end in LF, as text files on a phone do.</summary>
        private static DocumentText NewDocument(bool isPlain) => DocumentText.CreateEmpty("\n", isPlain);

        private const long MaxEditableBytes = 4L * 1024 * 1024;

        private readonly Dictionary<int, TaskCompletionSource<WebMessage?>> _contentRequests = new();

        /// <summary>Tab id to the revision last sent to the page. A tab missing here, or behind, has no current editor state.</summary>
        private readonly Dictionary<int, int> _pageRevisions = new();

        /// <summary>Tabs being written right now: a look at the document meanwhile could see half of it, so it must wait for the outcome.</summary>
        private readonly HashSet<int> _savesInFlight = new();
        private readonly HashSet<int> _changedDuringSave = new();

        /// <summary>Tabs whose "changed on disk" banner is shown with their next "edit".</summary>
        private readonly HashSet<int> _externalChangeNotShown = new();

        /// <summary>Tabs editing a document the app may not change: saving goes to a copy.</summary>
        private readonly HashSet<int> _readOnly = new();

        /// <summary>Documents that lost unsaved changes with the page and whose user has not been told yet.</summary>
        private readonly List<string> _changesLost = new();

        private int _nextRequestId;
        private int _pageRestarts;
        private bool _editFlowBusy;

        /// <summary>Work an edit flow started but did not wait for, so it cannot keep the next flow from starting.</summary>
        private Task _followUps = Task.CompletedTask;

        /// <summary>How long the page may take to hand over the editor's text. Shorter in tests.</summary>
        internal TimeSpan ContentTimeout { get; set; } = TimeSpan.FromSeconds(5);

        private enum UnsavedChanges
        {
            None,
            Saved,
            Discarded,
            Cancelled,
        }

        /// <summary>
        /// The system Back button or gesture. True when the controller took it (an overlay is open
        /// or the active tab is being edited: the page closes what is open, or else asks to leave edit
        /// mode); false when the platform should do what Back normally does.
        /// </summary>
        public bool OnBackPressed()
        {
            if (!_pageReady || !(_overlayOpen || _tabs.Active is { IsEditing: true }))
            {
                return false;
            }

            Post(new HostMessage { Type = "back" });
            return true;
        }

        /// <summary>
        /// The app is in front again. Looks whether the active tab's document changed meanwhile: a viewed
        /// document is shown again, an edited one gets the "changed on disk" treatment.
        /// </summary>
        public Task OnForegroundAsync()
        {
            if (!_pageReady || _tabs.Active is not { Path: not null } tab)
            {
                return Task.CompletedTask;
            }

            if (tab.IsEditing)
            {
                // A pending draft is compared with the document when it is shown.
                return _pendingDrafts.ContainsKey(tab.Id) ? Task.CompletedTask : OnEditingFileChangedAsync(tab);
            }

            // Without content there is no scroll position to keep, but maybe a remembered one to restore.
            return RenderTabAsync(tab, tab.CachedHtml == null ? RenderMode.Show : RenderMode.AutoReload);
        }

        // ---------- commands ----------

        /// <summary>
        /// Runs a flow that may prompt or wait for the page. A second one started meanwhile is dropped. The
        /// task also covers what the flow left running, although the next flow need not wait for that.
        /// </summary>
        private async Task RunEditFlow(Func<Task> flow)
        {
            if (_editFlowBusy)
            {
                return;
            }

            _editFlowBusy = true;
            try
            {
                await flow();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Nothing was discarded: the edits are still in the editor.
                await _ui.AlertAsync("That did not work. Your changes are still in the editor.\n\n" + ex.Message);
            }
            finally
            {
                _editFlowBusy = false;
            }

            await _followUps;
        }

        private void FollowUp(Task work) => _followUps = _followUps.IsCompleted ? work : Task.WhenAll(_followUps, work);

        private Task NewFileAsync(bool isPlain)
        {
            DocumentTab tab = _tabs.NewUntitled();
            tab.Document = NewDocument(isPlain);
            if (NewFileEntersEditMode)
            {
                BeginEditing(tab, tab.Document, lastSavedText: null);
            }

            return ActivateTabAsync(tab);
        }

        // ---------- entering and leaving ----------

        private async Task EnterEditAsync(DocumentTab tab)
        {
            if (tab.IsEditing)
            {
                return;
            }

            if (tab.Path is string path)
            {
                bool writable = await CanWriteAsync(path);
                if (tab.IsEditing || !_tabs.Tabs.Contains(tab))
                {
                    return;
                }

                if (!writable && !await _ui.ConfirmAsync(
                        "JustMd can read " + NameOf(tab) + " but may not change it. You can still edit it and save your changes as a copy.\n\n" +
                        "To change the file itself, open it again with \"Open file…\".",
                        "Edit a copy", "Cancel"))
                {
                    return;
                }

                ReadResult read = await ReadDocumentAsync(path, MaxEditableBytes);
                if (tab.IsEditing || !_tabs.Tabs.Contains(tab))
                {
                    return;
                }

                if (read.Text == null || read.Encoding == null)
                {
                    await _ui.AlertAsync(NameOf(tab) + " cannot be edited.\n\n" + read.Error);
                    return;
                }

                MarkReadOnly(tab, !writable);
                BeginEditing(tab, DocumentText.Parse(read.Text, read.Encoding, IsPlain(tab)), read.Text);
            }
            else
            {
                BeginEditing(tab, tab.Document ?? NewDocument(isPlain: false), lastSavedText: null);
            }

            PostTabs();
            if (ReferenceEquals(tab, _tabs.Active))
            {
                FollowUp(ShowActiveTabAsync());
            }
        }

        private static void BeginEditing(DocumentTab tab, DocumentText document, string? lastSavedText)
        {
            tab.RenderVersion++; // a render still on its way must not replace the editor
            tab.IsEditing = true;
            SetEditorDocument(tab, document, lastSavedText);
        }

        private static void SetEditorDocument(DocumentTab tab, DocumentText document, string? lastSavedText)
        {
            tab.Document = document;
            tab.LastSavedText = lastSavedText;
            tab.EditRevision++;
            tab.IsDirty = false;
            tab.ExternalChangePending = false;
        }

        private void MarkReadOnly(DocumentTab tab, bool readOnly)
        {
            if (readOnly)
            {
                _readOnly.Add(tab.Id);
            }
            else
            {
                _readOnly.Remove(tab.Id);
            }
        }

        /// <param name="draft">Unsaved text the editor starts with, on top of the tab's saved document.</param>
        private void PostEdit(DocumentTab tab, Draft? draft = null)
        {
            if (tab.Document == null)
            {
                return;
            }

            _pageRevisions[tab.Id] = tab.EditRevision;
            Post(new HostMessage
            {
                Type = "edit",
                TabId = tab.Id,
                Revision = tab.EditRevision,
                Markdown = tab.Document.Body,
                Rtl = tab.Document.IsRtl,
                Draft = draft?.Markdown,
                DraftRtl = draft?.Rtl ?? false,
                FileName = NameOf(tab),
                FilePath = LocationOf(tab),
                Untitled = tab.IsUntitled,
                Plain = tab.Document.IsPlain,
                Spelling = false,
                NativeSpelling = true,
            });

            if (_externalChangeNotShown.Remove(tab.Id))
            {
                Post(new HostMessage { Type = "externalChange", TabId = tab.Id });
            }
        }

        private async Task ExitEditAsync(DocumentTab tab)
        {
            if (!tab.IsEditing)
            {
                return;
            }

            UnsavedChanges outcome = await ResolveUnsavedChangesAsync(tab);
            if (outcome == UnsavedChanges.Cancelled)
            {
                return;
            }

            if (outcome == UnsavedChanges.Discarded && tab.IsUntitled)
            {
                FollowUp(RemoveTabAsync(tab));
                return;
            }

            tab.IsEditing = false;
            tab.IsDirty = false;
            tab.ExternalChangePending = false;
            tab.CachedHtml = null;
            tab.LastSavedText = null;
            if (!tab.IsUntitled)
            {
                tab.Document = null; // an untitled tab has nothing else to show
            }

            ForgetEditor(tab);
            PostTabs();
            if (ReferenceEquals(tab, _tabs.Active))
            {
                FollowUp(ShowActiveTabAsync());
            }
        }

        private async Task CloseEditingTabAsync(DocumentTab tab)
        {
            if (await ResolveUnsavedChangesAsync(tab) != UnsavedChanges.Cancelled)
            {
                FollowUp(RemoveTabAsync(tab));
            }
        }

        /// <summary>Asks about unsaved changes, if there are any, and saves them if the user wants that.</summary>
        private async Task<UnsavedChanges> ResolveUnsavedChangesAsync(DocumentTab tab)
        {
            await RefreshDirtyAsync(tab);
            if (!tab.IsEditing || !_tabs.Tabs.Contains(tab))
            {
                return UnsavedChanges.Cancelled;
            }

            if (!tab.IsDirty)
            {
                return UnsavedChanges.None;
            }

            ThreeWayChoice choice = await _ui.ConfirmThreeWayAsync("Save changes to " + NameOf(tab) + "?", "Save", "Discard", "Cancel");
            if (!tab.IsEditing || !_tabs.Tabs.Contains(tab))
            {
                return UnsavedChanges.Cancelled;
            }

            return choice switch
            {
                ThreeWayChoice.Yes => await SaveAsync(tab) ? UnsavedChanges.Saved : UnsavedChanges.Cancelled,
                ThreeWayChoice.No => UnsavedChanges.Discarded,
                _ => UnsavedChanges.Cancelled,
            };
        }

        /// <summary>
        /// The page reports changes up to 250 ms late, so before anything is thrown away ask it for
        /// the text itself: a key pressed just before closing must still count. If the page cannot
        /// answer, the last report stands.
        /// </summary>
        private async Task RefreshDirtyAsync(DocumentTab tab)
        {
            if (tab.IsDirty || tab.Document == null || !HasPageEditor(tab))
            {
                return;
            }

            int revision = tab.EditRevision;
            WebMessage? content = await RequestContentAsync(tab, peek: true);
            if (content != null && tab.IsEditing && tab.Document != null && revision == tab.EditRevision
                && DiffersFromSaved(tab.Document, content))
            {
                SetDirty(tab, true);
            }
        }

        /// <summary>A document the page could not hand over counts as changed.</summary>
        private static bool DiffersFromSaved(DocumentText saved, WebMessage content) =>
            content.Error != null || saved.With(content.Markdown!, content.Rtl).Compose() != saved.Compose();

        /// <summary>True when the page holds the tab's current editor state.</summary>
        private bool HasPageEditor(DocumentTab tab) =>
            tab.IsEditing && _pageRevisions.TryGetValue(tab.Id, out int revision) && revision == tab.EditRevision;

        private void SetDirty(DocumentTab tab, bool dirty)
        {
            if (tab.IsDirty != dirty)
            {
                tab.IsDirty = dirty;
                PostTabs();
            }
        }

        /// <summary>Lets the page drop the editor state of a tab that is going away.</summary>
        private void ReleaseTab(DocumentTab tab)
        {
            if (tab.IsEditing)
            {
                tab.IsEditing = false;
                tab.IsDirty = false;
                ForgetEditor(tab);
            }
        }

        private void ForgetEditor(DocumentTab tab)
        {
            _pageRevisions.Remove(tab.Id);
            _externalChangeNotShown.Remove(tab.Id);
            _readOnly.Remove(tab.Id);
            DeleteDraft(tab);
            Post(new HostMessage { Type = "exitEdit", TabId = tab.Id });
        }

        // ---------- saving ----------

        private async Task<bool> SaveAsync(DocumentTab tab)
        {
            if (!tab.IsEditing)
            {
                return false;
            }

            if (tab.Path is not string path)
            {
                return await SaveAsAsync(tab);
            }

            await EnsureDocumentAsync(tab);
            if (!IsStillEditing(tab, path))
            {
                return false;
            }

            if (_readOnly.Contains(tab.Id))
            {
                // Opening the document again with "Open file…" may have brought the permission meanwhile.
                bool writable = await CanWriteAsync(path);
                if (!IsStillEditing(tab, path))
                {
                    return false;
                }

                if (!writable)
                {
                    return await SaveAsAsync(tab);
                }

                _readOnly.Remove(tab.Id);
            }

            bool changedOnDisk = await ChangedOnDiskAsync(tab, path);
            if (!IsStillEditing(tab, path))
            {
                return false;
            }

            if (changedOnDisk)
            {
                ThreeWayChoice choice = await _ui.ConfirmThreeWayAsync(
                    NameOf(tab) + " changed on disk after you started editing.\n\nOverwrite the newer file on disk?",
                    "Overwrite", "Save as…", "Cancel");
                if (choice == ThreeWayChoice.No)
                {
                    return await SaveAsAsync(tab);
                }

                if (choice != ThreeWayChoice.Yes || !IsStillEditing(tab, path))
                {
                    return false;
                }
            }

            return await WriteFromEditorAsync(tab, path);
        }

        /// <summary>A tab restored with a draft has no saved state until it is shown, and saving needs one.</summary>
        private async Task EnsureDocumentAsync(DocumentTab tab)
        {
            if (tab.Document == null && _pendingDrafts.TryGetValue(tab.Id, out Draft? draft))
            {
                await LoadDraftBaseAsync(tab, draft);
            }
        }

        /// <summary>
        /// Looks at the document itself. The text went through the same decoder as LastSavedText, and a
        /// save only happens if its text survives that decoder, so an unchanged document compares equal.
        /// One that is gone has nothing newer to lose; one that cannot be read may be newer: ask.
        /// </summary>
        private async Task<bool> ChangedOnDiskAsync(DocumentTab tab, string path)
        {
            if (tab.ExternalChangePending)
            {
                return true;
            }

            ReadResult read = await ReadDocumentAsync(path, TextFileReader.MaxFileBytes);
            return read.Text == null ? !read.IsGone : !string.Equals(read.Text, tab.LastSavedText, StringComparison.Ordinal);
        }

        /// <param name="asPlain">The kind the user chose for the new file; null keeps the document's own.</param>
        private async Task<bool> SaveAsAsync(DocumentTab tab, bool? asPlain = null)
        {
            if (!tab.IsEditing)
            {
                return false;
            }

            string? path = tab.Path;
            bool isPlain = asPlain ?? IsPlain(tab);
            DocumentRef? picked = await _ui.PickSaveTargetAsync(
                tab.IsUntitled || isPlain != IsPlain(tab) ? PlainTextFiles.SuggestName(NameOf(tab), isPlain) : NameOf(tab),
                isPlain);
            if (picked == null)
            {
                return false;
            }

            if (Keys.Normalize(picked.Key) is not string target)
            {
                await _ui.AlertAsync("That file name is not valid. Your changes are still in the editor.");
                return false;
            }

            try
            {
                if (!Keys.IsAcceptable(target))
                {
                    await _ui.AlertAsync("That file name is not valid. Your changes are still in the editor.");
                    return false;
                }

                _names.SetName(target, picked.Name);
                await EnsureDocumentAsync(tab);

                // Taking over a document closes the tab showing it, which must not silently cost its edits.
                DocumentTab? other = _tabs.Find(target);
                if (other != null && !ReferenceEquals(other, tab))
                {
                    await RefreshDirtyAsync(other);
                    if (other.IsDirty && !await _ui.ConfirmAsync(
                            NameOf(other) + " is open in another tab with unsaved changes. Saving here closes that tab and discards them.\n\nContinue?",
                            "Continue", "Cancel"))
                    {
                        return false;
                    }
                }

                return IsStillEditing(tab, path) && await WriteFromEditorAsync(tab, target, isPlain);
            }
            finally
            {
                // The picker already took a permission for the target; without a save nothing needs it.
                ReleaseUnreferenced(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { target });
            }
        }

        /// <summary>
        /// Gets the text from the page and writes it to <paramref name="path"/>. On any failure the
        /// user is told, the tab keeps its document and the edits stay in the editor.
        /// </summary>
        /// <param name="saveAsPlain">For "Save as", the kind of document to write; null when saving in place.</param>
        private async Task<bool> WriteFromEditorAsync(DocumentTab tab, string path, bool? saveAsPlain = null)
        {
            string? pathBefore = tab.Path;
            int restarts = _pageRestarts;
            _pendingDrafts.TryGetValue(tab.Id, out Draft? pending); // the page has never seen this text, so it cannot be asked for it
            WebMessage? content = pending == null ? await RequestContentAsync(tab, peek: false) : null;
            if (content?.Error == WebMessage.ErrorTooLarge && tab.IsEditing)
            {
                await _ui.AlertAsync(NameOf(tab) + " is too large to save: the editor holds more than 8 million characters. " +
                                     "Remove some content and try again. Your changes are still in the editor.");
                return false;
            }

            string? markdown = pending?.Markdown ?? content?.Markdown;
            bool rtl = pending?.Rtl ?? content?.Rtl ?? false;
            if (markdown == null || !IsStillEditing(tab, pathBefore) || tab.Document == null)
            {
                await _ui.AlertAsync("The editor did not hand over the document, so " + NameOf(tab) +
                                     " was not saved. Your changes are still in the editor.");
                return false;
            }

            DocumentText edited = tab.Document.With(markdown, rtl);
            DocumentText document = edited;
            if (saveAsPlain is bool asPlain && asPlain != edited.IsPlain)
            {
                document = await Task.Run(() => edited.ConvertTo(asPlain));
                if (!IsStillEditing(tab, pathBefore))
                {
                    return false;
                }
            }

            // From here on the name the user gave the file decides, which need not fit the kind they chose.
            bool nameIsPlain = saveAsPlain == null ? edited.IsPlain : PlainTextFiles.IsPlainTextName(_names.NameOf(path));
            bool newEditor = document.IsPlain != edited.IsPlain || nameIsPlain != edited.IsPlain;
            WebMessage? typedMeanwhile = null;
            if (!document.SurvivesEncoding())
            {
                DocumentText utf8 = document.AsUtf8();
                if (!utf8.SurvivesEncoding())
                {
                    await _ui.AlertAsync(NameOf(tab) + " contains text that no encoding can store (a broken Unicode character), " +
                                         "so it was not saved. Your changes are still in the editor.");
                    return false;
                }

                if (!await ConfirmSaveAsUtf8Async(tab, document.Encoding) || !IsStillEditing(tab, pathBefore))
                {
                    return false;
                }

                document = utf8;
            }

            string? error;
            _savesInFlight.Add(tab.Id);
            try
            {
                // Writing is not atomic: if the app dies half-way, this draft is the only complete copy.
                StoreDraft(tab, markdown, rtl);
                error = await WriteAsync(tab, path, document);
                if (error == null && newEditor && HasPageEditor(tab))
                {
                    // Typing can go on during a write, and the editor about to be replaced holds it.
                    typedMeanwhile = await RequestContentAsync(tab, peek: true);
                }
            }
            finally
            {
                _savesInFlight.Remove(tab.Id);
            }

            bool changedDuringSave = _changedDuringSave.Remove(tab.Id);
            if (error != null)
            {
                await _ui.AlertAsync(error);
                return false;
            }

            if (!string.Equals(tab.Path, path, StringComparison.Ordinal))
            {
                ApplyNewPath(tab, path);
            }

            tab.Document = document;
            tab.LastSavedText = document.Compose();
            tab.CachedHtml = null;
            tab.ErrorMessage = null;
            tab.ExternalChangePending = false;
            _externalChangeNotShown.Remove(tab.Id);
            _readOnly.Remove(tab.Id);

            if (newEditor)
            {
                DocumentText? unsaved = typedMeanwhile?.Markdown is string typed && (typed != markdown || typedMeanwhile.Rtl != rtl)
                    ? edited.With(typed, typedMeanwhile.Rtl).ConvertTo(document.IsPlain).ReadAs(nameIsPlain)
                    : null;
                ReplaceEditor(tab, document.ReadAs(nameIsPlain), unsaved);
            }
            else
            {
                // A page that was given the draft while it was being written has no snapshot to match "saved"
                // with. The tab then stays unsaved, which costs a second save but never an edit.
                bool pageHasSnapshot = pending == null && restarts == _pageRestarts;
                if (pageHasSnapshot || !HasPageEditor(tab))
                {
                    tab.IsDirty = false;
                    DeleteDraft(tab);
                    Post(new HostMessage { Type = "saved", TabId = tab.Id, Revision = tab.EditRevision });
                }

                PostTabs();
            }

            if (changedDuringSave)
            {
                FollowUp(OnEditingFileChangedAsync(tab));
            }

            return true;
        }

        /// <summary>
        /// Gives the tab an editor for the saved document, which is now of the other kind. The page starts it
        /// from "edit", so it only hears "saved" when nothing in it is unsaved.
        /// </summary>
        /// <param name="unsaved">What was typed while the document was being written, if anything.</param>
        private void ReplaceEditor(DocumentTab tab, DocumentText document, DocumentText? unsaved)
        {
            SetEditorDocument(tab, document, tab.LastSavedText);
            DeleteDraft(tab);
            Draft? draft = null;
            if (unsaved != null)
            {
                StoreDraft(tab, unsaved.Body, unsaved.IsRtl);
                draft = _storedDrafts[tab.Id];
                tab.IsDirty = true;
            }

            PostTabs();
            if (ReferenceEquals(tab, _tabs.Active))
            {
                PostEdit(tab, draft);
                if (draft == null)
                {
                    Post(new HostMessage { Type = "saved", TabId = tab.Id, Revision = tab.EditRevision });
                }
            }
            else if (draft != null)
            {
                _pendingDrafts[tab.Id] = draft; // for when the tab is shown
            }
        }

        /// <summary>Writes the document and reads it back. Returns null, or the message for the user if it was not saved.</summary>
        private async Task<string?> WriteAsync(DocumentTab tab, string path, DocumentText document)
        {
            bool complete;
            try
            {
                complete = await Task.Run(() =>
                {
                    byte[] bytes = document.ToBytes();
                    _documents.WriteAllBytes(path, bytes);
                    return IsStored(path, bytes);
                });
            }
            catch (UnauthorizedAccessException)
            {
                return NameOf(tab) + " was not saved: JustMd may not change this file. Your changes are still in the editor.";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MarkDamaged(tab, path);
                return NameOf(tab) + " was not saved. Your changes are still in the editor.\n\n" + ex.Message;
            }

            if (complete)
            {
                return null;
            }

            MarkDamaged(tab, path);
            return NameOf(tab) + " may not have been saved completely. Your changes are still in the editor. " +
                   "Try \"Save as\" to keep a copy.";
        }

        /// <summary>
        /// A failed write may have left half a document behind. The editor then holds the only good copy,
        /// even if nothing was changed in it, so it must not be left or replaced without asking.
        /// </summary>
        private void MarkDamaged(DocumentTab tab, string path)
        {
            if (string.Equals(tab.Path, path, StringComparison.Ordinal))
            {
                SetDirty(tab, true);
            }
        }

        /// <summary>
        /// False if the document does not hold exactly <paramref name="bytes"/>: some providers cut a write
        /// short, or leave the end of a longer old document in place, without reporting it.
        /// </summary>
        private bool IsStored(string path, byte[] bytes)
        {
            try
            {
                return _documents.ReadAllBytes(path, bytes.Length + 1L).AsSpan().SequenceEqual(bytes);
            }
            catch (InvalidDataException)
            {
                return false; // longer than what was written
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return true; // the write itself reported no problem, and there is nothing to hold against it
            }
        }

        private Task<bool> ConfirmSaveAsUtf8Async(DocumentTab tab, Encoding current) =>
            _ui.ConfirmAsync(
                "Save " + NameOf(tab) + " as UTF-8?\n\n" +
                "It uses the " + current.WebName + " encoding, which cannot store some of the characters in this document. " +
                "UTF-8 keeps every character, and the document stays UTF-8 from now on.\n\n" +
                "Cancel saves nothing. Your changes stay in the editor.",
                "Save as UTF-8", "Cancel");

        private void ApplyNewPath(DocumentTab tab, string path)
        {
            HashSet<string> referenced = ReferencedKeys();
            DocumentTab? activeBefore = _tabs.Active;
            if (!_tabs.SetPath(tab, path, out DocumentTab? displaced))
            {
                return;
            }

            if (displaced != null)
            {
                ReleaseTab(displaced);
            }

            Post(new HostMessage
            {
                Type = "documentRenamed",
                TabId = tab.Id,
                Revision = tab.EditRevision,
                FileName = NameOf(tab),
                FilePath = LocationOf(tab),
            });
            SessionChanged();
            bool recentChanged = RecentFileList.Add(_settings.RecentFiles, tab.Path, Keys);
            ReleaseUnreferenced(referenced);
            if (recentChanged)
            {
                RecentChanged();
            }
            else
            {
                RefreshRecentOpen();
            }

            FollowUp(LookUpNamesAsync());

            // The tab that went away may have been the one on screen.
            if (!ReferenceEquals(activeBefore, _tabs.Active))
            {
                FollowUp(ShowActiveTabAsync());
            }
        }

        /// <param name="peek">False only when the answer is about to be written: the page then remembers it as the text "saved" refers to.</param>
        private async Task<WebMessage?> RequestContentAsync(DocumentTab tab, bool peek)
        {
            if (!_pageReady)
            {
                return null;
            }

            int requestId = ++_nextRequestId;
            var request = new TaskCompletionSource<WebMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _contentRequests[requestId] = request;
            Post(new HostMessage { Type = "requestContent", TabId = tab.Id, RequestId = requestId, Peek = peek });

            Task finished = await Task.WhenAny(request.Task, Task.Delay(ContentTimeout));
            _contentRequests.Remove(requestId);
            WebMessage? content = finished == request.Task ? await request.Task : null;
            return content?.TabId == tab.Id ? content : null;
        }

        private void CompleteContentRequest(WebMessage message)
        {
            if (_contentRequests.TryGetValue(message.RequestId, out TaskCompletionSource<WebMessage?>? request))
            {
                request.TrySetResult(message);
            }
        }

        // ---------- documents changing on disk ----------

        private async Task OnEditingFileChangedAsync(DocumentTab tab)
        {
            if (_savesInFlight.Contains(tab.Id))
            {
                _changedDuringSave.Add(tab.Id); // looked at when the save has finished
                return;
            }

            if (tab.Path is not string path)
            {
                return;
            }

            string? savedText = tab.LastSavedText;
            ReadResult read = await ReadDocumentAsync(path, TextFileReader.MaxFileBytes);
            if (read.Text == null || read.Encoding == null || !IsUnsavedSince(tab, path, savedText))
            {
                return; // unreadable right now or deleted: nothing to compare yet
            }

            if (string.Equals(read.Text, tab.LastSavedText, StringComparison.Ordinal))
            {
                return;
            }

            await RefreshDirtyAsync(tab);
            if (!IsUnsavedSince(tab, path, savedText))
            {
                return;
            }

            if (!tab.IsDirty)
            {
                ApplyDiskText(tab, read.Text, read.Encoding);
            }
            else if (!tab.ExternalChangePending) // else the user has seen it, and maybe dismissed it
            {
                tab.ExternalChangePending = true;
                if (ReferenceEquals(tab, _tabs.Active))
                {
                    Post(new HostMessage { Type = "externalChange", TabId = tab.Id });
                }
                else
                {
                    _externalChangeNotShown.Add(tab.Id);
                    tab.Updated = true;
                    PostTabs();
                }
            }
        }

        /// <summary>
        /// Whether what was read of a document can still be compared with the editor. After a save, even one
        /// still under way, it may be older than the editor's text and must not replace it.
        /// </summary>
        private bool IsUnsavedSince(DocumentTab tab, string path, string? savedText)
        {
            if (!IsStillEditing(tab, path))
            {
                return false;
            }

            if (_savesInFlight.Contains(tab.Id))
            {
                _changedDuringSave.Add(tab.Id);
                return false;
            }

            return ReferenceEquals(tab.LastSavedText, savedText);
        }

        private bool IsStillEditing(DocumentTab tab, string? path) =>
            tab.IsEditing && _tabs.Tabs.Contains(tab) && string.Equals(tab.Path, path, StringComparison.Ordinal);

        private async Task ReloadFromDiskAsync(DocumentTab tab)
        {
            if (!tab.IsEditing || tab.Path is not string path)
            {
                return;
            }

            ReadResult read = await ReadDocumentAsync(path, TextFileReader.MaxFileBytes);
            if (!IsStillEditing(tab, path))
            {
                return;
            }

            if (read.Text == null || read.Encoding == null)
            {
                await _ui.AlertAsync(NameOf(tab) + " could not be reloaded. Your changes are still in the editor.\n\n" + read.Error);
                return;
            }

            ApplyDiskText(tab, read.Text, read.Encoding);
        }

        /// <summary>Replaces the editor's document with the file's text under a new revision.</summary>
        private void ApplyDiskText(DocumentTab tab, string text, Encoding encoding)
        {
            SetEditorDocument(tab, DocumentText.Parse(text, encoding, IsPlain(tab)), text);
            _externalChangeNotShown.Remove(tab.Id);
            DeleteDraft(tab);
            if (ReferenceEquals(tab, _tabs.Active))
            {
                PostEdit(tab);
            }
            else
            {
                tab.Updated = true;
            }

            PostTabs();
        }

        // ---------- page restarts ----------

        /// <summary>
        /// A newly loaded page has no editor states: tabs rebuild from their document when shown, and
        /// pending requests will never be answered. Unsaved changes come back from the tab's draft, or
        /// are gone if it has none.
        /// </summary>
        private void ResetEditorsForNewPage()
        {
            _pageRestarts++;
            foreach (TaskCompletionSource<WebMessage?> request in _contentRequests.Values)
            {
                request.TrySetResult(null);
            }

            _pageRevisions.Clear();
            foreach (DocumentTab tab in _tabs.Tabs.Where(t => t.IsEditing))
            {
                if (tab.ExternalChangePending)
                {
                    _externalChangeNotShown.Add(tab.Id);
                }

                if (!tab.IsDirty)
                {
                    continue;
                }

                if (_storedDrafts.TryGetValue(tab.Id, out Draft? draft))
                {
                    _pendingDrafts[tab.Id] = draft;
                }
                else
                {
                    tab.IsDirty = false;
                    _changesLost.Add(NameOf(tab));
                }
            }
        }

        private Task ReportLostChangesAsync()
        {
            if (_changesLost.Count == 0)
            {
                return Task.CompletedTask;
            }

            string names = string.Join("\n", _changesLost);
            _changesLost.Clear();
            return _ui.AlertAsync("The viewer component restarted and unsaved changes were lost.\n\n" + names);
        }
    }
}
