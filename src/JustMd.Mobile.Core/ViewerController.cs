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
    /// The mobile app's shell logic: the counterpart of the Windows <c>MainForm.Tabs.cs</c> and
    /// <c>MainForm.WebView.cs</c>. It owns the tabs, the recent list, the session and the
    /// settings, answers the page's messages and decides what the page shows.
    /// <para>
    /// Every public member must be called on the main thread. Reading and rendering run off it; the
    /// returned tasks complete when the work the call started is finished, so tests can await them.
    /// </para>
    /// </summary>
    public sealed partial class ViewerController
    {
        // Awaits in this class keep the caller's context on purpose: everything after them touches
        // state, the page or the platform's UI, which belong to the main thread.
        private static readonly DocumentKeys Keys = DocumentKeys.FilePathsAndContentUris;

        private readonly SettingsStore _store;
        private readonly IDocumentSource _documents;
        private readonly IPageChannel _page;
        private readonly IPlatformUi _ui;
        private readonly DraftStore _drafts;
        private readonly AppSettings _settings;
        private readonly TabCollection _tabs = new(Keys);
        private readonly DocumentNames _names = new();
        private readonly MarkdownRenderer _renderer = new();

        /// <summary>The settings as last loaded or saved, to tell whether there is anything to write.</summary>
        private string _savedSettings;

        private bool _pageReady;

        /// <summary>The theme last applied; null before the first time.</summary>
        private bool? _appliedDark;

        /// <summary>Number of the last list sent as "recent", so an index from the page is only used on the list it was shown.</summary>
        private int _recentRevision;

        /// <summary>Which entries the last "recent" marked as open, in list order.</summary>
        private List<bool> _recentOpen = new();

        /// <summary>The page shows a sheet or the outline panel, which Back closes.</summary>
        private bool _overlayOpen;

        private enum RenderMode
        {
            /// <summary>The tab is being shown: restore its view, report errors.</summary>
            Show,

            /// <summary>The document may have changed while its tab is on screen: keep the scroll position, and the last content on error.</summary>
            AutoReload,
        }

        /// <summary>
        /// Loads the settings from <paramref name="store"/> and plans the tabs of the last session and of the
        /// stored drafts. Posts nothing: the page asks for its state with "ready".
        /// </summary>
        public ViewerController(SettingsStore store, IDocumentSource documents, IPageChannel page, IPlatformUi ui, DraftStore drafts)
        {
            _drafts = drafts ?? throw new ArgumentNullException(nameof(drafts));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _documents = documents ?? throw new ArgumentNullException(nameof(documents));
            _page = page ?? throw new ArgumentNullException(nameof(page));
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));

            bool firstRun = !File.Exists(store.FilePath);
            _settings = store.Load();
            _savedSettings = SettingsStore.Serialize(_settings, Keys);
            if (firstRun)
            {
                _settings.OutlineVisible = false; // no room for a side panel on a phone; differs from the saved text, so it gets written
            }

            RestoreSession();
        }

        /// <summary>The live settings. The platform reads them; only the controller changes them.</summary>
        public AppSettings Settings => _settings;

        /// <summary>The theme in effect: the setting, or the system's when the setting is "System".</summary>
        public bool IsDarkTheme =>
            _settings.Theme == ThemeMode.Dark || (_settings.Theme == ThemeMode.System && _ui.IsSystemDark);

        /// <summary>Handles one raw message from the page. Unknown and malformed messages are ignored.</summary>
        public Task HandleMessageAsync(string? json)
        {
            WebMessage? message = WebMessageParser.Parse(json);
            switch (message?.Type)
            {
                case WebMessageType.Ready:
                    return OnPageReadyAsync();

                case WebMessageType.Open:
                    return PickAndOpenAsync();

                case WebMessageType.Copy:
                    Post(new HostMessage { Type = "copied", Id = message.Id, Ok = _ui.SetClipboardText(message.Text ?? string.Empty) });
                    break;

                case WebMessageType.Link:
                    return HandleLinkAsync(message.Href);

                case WebMessageType.CycleTheme:
                    CycleTheme();
                    break;

                case WebMessageType.SetTheme:
                    SetTheme(message.Theme);
                    break;

                case WebMessageType.SetZoom:
                    _settings.Zoom = TextSizes.Snap(message.Zoom);
                    _ui.ScheduleSave();
                    PostZoom();
                    break;

                case WebMessageType.Overlay:
                    _overlayOpen = message.Open;
                    break;

                case WebMessageType.Outline:
                    _settings.OutlineVisible = message.Visible;
                    _ui.ScheduleSave();
                    break;

                case WebMessageType.OutlineWidth:
                    _settings.OutlineWidth = AppSettings.ClampOutlineWidth(message.Width);
                    _ui.ScheduleSave();
                    break;

                case WebMessageType.ActivateTab:
                    return ActivateTabAsync(_tabs.FindById(message.TabId));

                case WebMessageType.CloseTab:
                    return CloseTabAsync(_tabs.FindById(message.TabId));

                case WebMessageType.TabState:
                    if (_tabs.FindById(message.TabId) is DocumentTab reported && message.View != null)
                    {
                        reported.View = message.View;
                        SessionChanged();
                    }

                    break;

                case WebMessageType.OpenRecent:
                    return RecentAt(message) is string toOpen ? OpenRecentAsync(toOpen) : Task.CompletedTask;

                case WebMessageType.RemoveRecent:
                    if (RecentAt(message) is string toRemove)
                    {
                        RemoveRecent(toRemove);
                    }

                    break;

                case WebMessageType.ClearRecent:
                    ClearRecent();
                    break;

                case WebMessageType.NewFile:
                    return NewFileAsync(message.Plain ?? false);

                case WebMessageType.EnterEdit:
                    return _tabs.FindById(message.TabId) is DocumentTab toEdit ? RunEditFlow(() => EnterEditAsync(toEdit)) : Task.CompletedTask;

                case WebMessageType.ExitEdit:
                    return _tabs.FindById(message.TabId) is DocumentTab toExit ? RunEditFlow(() => ExitEditAsync(toExit)) : Task.CompletedTask;

                case WebMessageType.Save:
                    return _tabs.FindById(message.TabId) is DocumentTab { IsEditing: true } toSave
                        ? RunEditFlow(() => SaveAsync(toSave))
                        : Task.CompletedTask;

                case WebMessageType.SaveAs:
                    return _tabs.FindById(message.TabId) is DocumentTab { IsEditing: true } toSaveAs
                        ? RunEditFlow(() => SaveAsAsync(toSaveAs, message.Plain))
                        : Task.CompletedTask;

                case WebMessageType.EditorDirty:
                    // A late report from a page that is gone says nothing about a draft waiting to be shown.
                    if (_tabs.FindById(message.TabId) is DocumentTab changed && HasPageEditor(changed))
                    {
                        SetDirty(changed, message.Dirty);
                    }

                    break;

                case WebMessageType.EditorContent:
                    CompleteContentRequest(message);
                    break;

                case WebMessageType.ReloadFromDisk:
                    return _tabs.FindById(message.TabId) is DocumentTab toReload ? RunEditFlow(() => ReloadFromDiskAsync(toReload)) : Task.CompletedTask;

                // Everything else belongs to images, spelling or drag and drop, which mobile does not have.
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Opens documents that came from the picker or from another app, each in its own tab; the last one
        /// becomes active. A document that is already open is activated and, unless it is being edited, read again.
        /// </summary>
        public async Task OpenDocumentsAsync(IReadOnlyList<DocumentRef> documents)
        {
            if (documents == null)
            {
                return;
            }

            HashSet<string> referenced = ReferencedKeys();
            DocumentTab? last = null;
            bool recentChanged = false;
            for (int i = 0; i < documents.Count; i++)
            {
                DocumentRef? document = documents[i];
                if (document == null || !Keys.IsAcceptable(document.Key))
                {
                    continue;
                }

                if (i >= InstanceProtocol.MaxFiles)
                {
                    referenced.Add(Keys.Normalize(document.Key)!); // not opened, so its permission is given back below
                    continue;
                }

                DocumentTab? tab = _tabs.Open(document.Key, out bool alreadyOpen);
                if (tab == null)
                {
                    continue;
                }

                if (alreadyOpen && !tab.IsEditing)
                {
                    tab.RenderVersion++; // a read still under way is out of date
                    tab.CachedHtml = null;
                    tab.ErrorMessage = null;
                }

                _names.SetName(tab.Path!, document.Name);
                recentChanged |= RecentFileList.Add(_settings.RecentFiles, tab.Path, Keys);
                last = tab;
            }

            ReleaseUnreferenced(referenced);
            if (last == null)
            {
                return;
            }

            Task shown = ActivateTabAsync(last);
            if (recentChanged)
            {
                RecentChanged();
            }
            else
            {
                RefreshRecentOpen();
            }

            await Task.WhenAll(shown, LookUpNamesAsync());
        }

        /// <summary>
        /// The page went away (reload, crashed page process). Nothing is posted until it says "ready" again,
        /// and then it gets the full state back.
        /// </summary>
        public void OnPageLost()
        {
            _pageReady = false;
            _overlayOpen = false;
            ResetEditorsForNewPage();
        }

        /// <summary>The system switched between light and dark. Matters only while the setting is "System".</summary>
        public void OnSystemThemeChanged()
        {
            if (_settings.Theme == ThemeMode.System && _appliedDark != IsDarkTheme)
            {
                ApplyTheme();
            }
        }

        /// <summary>
        /// Writes the settings now, if they changed since the last save. Called by the platform after
        /// <see cref="IPlatformUi.ScheduleSave"/> and whenever the app goes to the background.
        /// Returns false if the file could not be written; the next call tries again.
        /// </summary>
        public bool SaveSettings()
        {
            // One process owns the file, so unlike the Windows window there is nothing to merge with.
            string current = SettingsStore.Serialize(_settings, Keys);
            if (string.Equals(current, _savedSettings, StringComparison.Ordinal))
            {
                return true;
            }

            if (!_store.Save(_settings))
            {
                return false;
            }

            _savedSettings = current;
            return true;
        }

        // ---------- page ----------

        private Task OnPageReadyAsync()
        {
            _pageReady = true;
            _overlayOpen = false;
            ResetEditorsForNewPage(); // also here: a page can reload without the platform noticing
            ApplyTheme();
            PostZoom();
            Post(new HostMessage { Type = "outline", Visible = _settings.OutlineVisible, Width = _settings.OutlineWidth });
            PostTabs();
            PostRecent(listChanged: true);
            Post(new HostMessage { Type = "selectionCopy", Visible = false }); // the system has its own selection toolbar
            return Task.WhenAll(ShowActiveTabAsync(), LookUpNamesAsync(), ReportLostChangesAsync());
        }

        private void Post(HostMessage message)
        {
            if (_pageReady)
            {
                _page.Post(message.ToJson());
            }
        }

        // ---------- theme and text size ----------

        private void CycleTheme() => SetTheme(_settings.Theme switch
        {
            ThemeMode.System => ThemeMode.Light,
            ThemeMode.Light => ThemeMode.Dark,
            _ => ThemeMode.System,
        });

        private void SetTheme(ThemeMode mode)
        {
            _settings.Theme = mode;
            _ui.ScheduleSave();
            ApplyTheme();
        }

        private void ApplyTheme()
        {
            bool dark = IsDarkTheme;
            _appliedDark = dark;
            _ui.ApplyTheme(dark);
            Post(new HostMessage
            {
                Type = "theme",
                Theme = dark ? "dark" : "light",
                Mode = _settings.Theme.ToString().ToLowerInvariant(),
            });
        }

        /// <summary>The stored value may come from an older or edited file, so it is not always one of the steps.</summary>
        private void PostZoom() => Post(new HostMessage { Type = "zoom", Zoom = TextSizes.Snap(_settings.Zoom) });

        // ---------- opening ----------

        /// <summary>Reopens the last session. Nothing is read or checked here: a document that is gone shows its error when it is rendered.</summary>
        private void RestoreSession()
        {
            (IReadOnlyList<StartupTab> tabs, int activeIndex) =
                StartupPlan.Build(_settings.Session, Array.Empty<string>(), _ => true, Keys);
            DocumentTab? active = null;
            for (int i = 0; i < tabs.Count; i++)
            {
                DocumentTab? tab = _tabs.Open(tabs[i].Path, out _);
                if (tab == null)
                {
                    continue;
                }

                if (tabs[i].ScrollTop is double scroll)
                {
                    tab.View = new TabViewState(scroll, 0, Array.Empty<string>());
                }

                if (i == activeIndex)
                {
                    active = tab;
                }
            }

            if (active != null)
            {
                _tabs.Activate(active);
            }

            RestoreDrafts();
            CaptureSession();
        }

        private async Task PickAndOpenAsync()
        {
            await OpenDocumentsAsync(await _ui.PickDocumentsAsync());
        }

        // ---------- names ----------

        /// <summary>
        /// Asks the platform for the names and locations that are not known yet, off the main thread (a cloud
        /// provider can be slow), then shows them.
        /// </summary>
        private async Task LookUpNamesAsync()
        {
            List<string> keys = _names.TakeUnknown(ReferencedKeys());
            if (keys.Count == 0)
            {
                return;
            }

            List<(string? Name, string? Location)> answers = await Task.Run(() =>
                keys.Select(key => (Ask(_documents.GetDisplayName, key), Ask(_documents.DescribeLocation, key))).ToList());

            bool? shownAsPlain = _tabs.Active is { IsEditing: false } shown ? IsPlain(shown) : null;
            HashSet<string> referenced = ReferencedKeys();
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < keys.Count; i++)
            {
                if (!referenced.Contains(keys[i]))
                {
                    _names.Forget(keys[i]);
                }
                else if (_names.Complete(keys[i], answers[i].Name, answers[i].Location))
                {
                    changed.Add(keys[i]);
                }
            }

            if (changed.Count == 0)
            {
                return;
            }

            PostTabs();
            PostRecent(listChanged: false);
            if (_tabs.Active is DocumentTab { ErrorMessage: not null, IsEditing: false, Path: string failedKey } failed && changed.Contains(failedKey))
            {
                PostError(failed); // the error page names the document too
            }
            else if (shownAsPlain != null && _tabs.Active is { IsEditing: false } active && IsPlain(active) != shownAsPlain)
            {
                await ShowActiveTabAsync(); // the name says it is the other kind of document
            }
        }

        private static string? Ask(Func<string, string?> question, string key)
        {
            try
            {
                return question(key);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return null;
            }
        }

        /// <summary>Where the document is, or else its name. Never the raw key: it means nothing to the user.</summary>
        private string LocationOrName(string key) => _names.LocationOf(key) ?? _names.NameOf(key);

        private string NameOf(DocumentTab tab) => tab.Path is string key ? _names.NameOf(key) : tab.DisplayName;

        /// <summary>
        /// Whether the tab's document is plain text. Its name says so, but an untitled document has the kind it
        /// was created with, and one being edited keeps its kind: a name that arrives late must not change the editor.
        /// </summary>
        private bool IsPlain(DocumentTab tab) =>
            tab.Document?.IsPlain
            ?? (_pendingDrafts.TryGetValue(tab.Id, out Draft? draft) ? draft.Plain : PlainTextFiles.IsPlainTextName(NameOf(tab)));

        private string? LocationOf(DocumentTab tab) => tab.Path is string key ? LocationOrName(key) : null;

        // ---------- recent files ----------

        /// <param name="listChanged">False when only names or open flags changed: an index the page sends for the previous message is then still right.</param>
        private void PostRecent(bool listChanged)
        {
            if (listChanged)
            {
                _recentRevision++;
            }

            _recentOpen = OpenRecentFlags();
            Post(new HostMessage
            {
                Type = "recent",
                Revision = _recentRevision,
                Recent = _settings.RecentFiles.Select((key, i) => new RecentInfo
                {
                    Name = _names.NameOf(key),
                    Path = RecentPath(key),
                    Open = _recentOpen[i],
                }).ToList(),
            });
        }

        private List<bool> OpenRecentFlags() => _settings.RecentFiles.Select(key => _tabs.Find(key) != null).ToList();

        /// <summary>Called when a document was opened or closed without changing the list: sends it again if an open flag is now wrong.</summary>
        private void RefreshRecentOpen()
        {
            if (!_recentOpen.SequenceEqual(OpenRecentFlags()))
            {
                PostRecent(listChanged: false);
            }
        }

        /// <summary>The page shows what comes before the last backslash as the folder, so a location needs one after it.</summary>
        private string RecentPath(string key) =>
            _names.LocationOf(key) is string location ? location + "\\" + _names.NameOf(key).Replace('\\', '/') : _names.NameOf(key);

        private void RecentChanged()
        {
            _ui.ScheduleSave();
            PostRecent(listChanged: true);
        }

        /// <summary>The entry a page message refers to, or null if the list has changed since the page was sent it.</summary>
        private string? RecentAt(WebMessage message) =>
            message.Revision == _recentRevision && message.Index < _settings.RecentFiles.Count
                ? _settings.RecentFiles[message.Index]
                : null;

        /// <summary>Unlike <see cref="OpenDocumentsAsync"/>, only switches to a document that is already open.</summary>
        private async Task OpenRecentAsync(string key)
        {
            if (_tabs.Find(key) == null)
            {
                bool readable = await Task.Run(() => Check(_documents.CanRead, key));
                bool listed = _settings.RecentFiles.Contains(key, StringComparer.OrdinalIgnoreCase);
                if (_tabs.Find(key) == null)
                {
                    if (!listed)
                    {
                        return; // removed while it was being checked, and its permission with it
                    }

                    if (readable)
                    {
                        await OpenDocumentsAsync(new[] { new DocumentRef(key, null) });
                    }
                    else if (await _ui.ConfirmAsync(
                                 "This file can no longer be opened. It may have been moved, renamed or deleted, " +
                                 "or the permission to read it was lost:\n\n" + _names.NameOf(key) +
                                 "\n\nRemove it from the recent files?",
                                 "Remove", "Keep"))
                    {
                        RemoveRecent(key);
                    }

                    return;
                }
            }

            Task shown = ActivateTabAsync(_tabs.Find(key));
            HashSet<string> referenced = ReferencedKeys();
            if (RecentFileList.Add(_settings.RecentFiles, key, Keys))
            {
                ReleaseUnreferenced(referenced);
                RecentChanged();
            }

            await shown;
        }

        private Task<bool> CanWriteAsync(string key) => Task.Run(() => Check(_documents.CanWrite, key));

        private static bool Check(Func<string, bool> question, string key)
        {
            try
            {
                return question(key);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private void RemoveRecent(string key)
        {
            HashSet<string> referenced = ReferencedKeys();
            if (RecentFileList.Remove(_settings.RecentFiles, key, Keys))
            {
                ReleaseUnreferenced(referenced);
                RecentChanged();
            }
        }

        private void ClearRecent()
        {
            HashSet<string> referenced = ReferencedKeys();
            _settings.RecentFiles.Clear();
            ReleaseUnreferenced(referenced);
            RecentChanged();
        }

        // ---------- permissions ----------

        /// <summary>Every document the app still refers to: open in a tab or in the recent list.</summary>
        private HashSet<string> ReferencedKeys()
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // as tabs and the recent list compare them
            keys.UnionWith(_tabs.Tabs.Select(t => t.Path).OfType<string>());
            keys.UnionWith(_settings.RecentFiles);
            return keys;
        }

        /// <summary>
        /// Gives up the permission for each key in <paramref name="before"/> that nothing refers to any more.
        /// Done at once, not in the background, so it cannot undo the permission of a document picked again right after.
        /// </summary>
        private void ReleaseUnreferenced(HashSet<string> before)
        {
            before.ExceptWith(ReferencedKeys());
            foreach (string key in before)
            {
                _names.Forget(key);
                try
                {
                    _documents.Release(key);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Nothing more to do: the app has already forgotten the document.
                }
            }
        }

        // ---------- switching ----------

        private Task ActivateTabAsync(DocumentTab? tab)
        {
            if (tab == null)
            {
                return Task.CompletedTask;
            }

            _tabs.Activate(tab);
            tab.Updated = false;
            PostTabs();
            SessionChanged();
            return ShowActiveTabAsync();
        }

        private Task ShowActiveTabAsync()
        {
            DocumentTab? tab = _tabs.Active;
            if (tab == null)
            {
                Post(new HostMessage { Type = "welcome" });
                return Task.CompletedTask;
            }

            if (!_pageReady)
            {
                return Task.CompletedTask; // "ready" will show it
            }

            if (tab.IsEditing)
            {
                if (_pendingDrafts.TryGetValue(tab.Id, out Draft? draft))
                {
                    return ShowDraftAsync(tab, draft);
                }

                PostEdit(tab);
                return Task.CompletedTask;
            }

            if (tab.CachedHtml == null || tab.CachedAsPlain != IsPlain(tab))
            {
                return RenderTabAsync(tab, RenderMode.Show);
            }

            PostRender(tab, preserveScroll: false);
            return Task.CompletedTask;
        }

        private Task CloseTabAsync(DocumentTab? tab)
        {
            if (tab == null)
            {
                return Task.CompletedTask;
            }

            return tab.IsEditing ? RunEditFlow(() => CloseEditingTabAsync(tab)) : RemoveTabAsync(tab);
        }

        private Task RemoveTabAsync(DocumentTab tab)
        {
            HashSet<string> referenced = ReferencedKeys();
            bool wasActive = ReferenceEquals(tab, _tabs.Active);
            ReleaseTab(tab);
            DocumentTab? next = _tabs.Close(tab);
            ReleaseUnreferenced(referenced);
            if (wasActive && next != null)
            {
                next.Updated = false;
            }

            PostTabs();
            RefreshRecentOpen();
            SessionChanged();
            return next == null || wasActive ? ShowActiveTabAsync() : Task.CompletedTask;
        }

        private void PostTabs()
        {
            Post(new HostMessage
            {
                Type = "tabs",
                Tabs = _tabs.Tabs.Select(t => new TabInfo
                {
                    Id = t.Id,
                    Name = NameOf(t),
                    Path = LocationOf(t) ?? string.Empty,
                    Updated = t.Updated,
                    Dirty = t.IsDirty,
                    Editing = t.IsEditing,
                    Untitled = t.IsUntitled,
                    Plain = IsPlain(t),
                }).ToList(),
                ActiveTabId = _tabs.Active?.Id ?? 0,
            });
        }

        // ---------- session ----------

        private void CaptureSession()
        {
            _settings.Session = SessionState.From(_tabs.Tabs, _tabs.Active);
        }

        /// <summary>Saved (debounced) on every change so the open tabs survive the app being killed.</summary>
        private void SessionChanged()
        {
            CaptureSession();
            _ui.ScheduleSave();
        }

        // ---------- rendering ----------

        /// <summary>
        /// Reads and renders a tab's document (an untitled tab's text) off the main thread and updates its
        /// cache. Never throws: failures end in the tab's error state, or are ignored for a silent refresh.
        /// </summary>
        private async Task RenderTabAsync(DocumentTab tab, RenderMode mode)
        {
            int version = ++tab.RenderVersion;
            string? key = tab.Path;
            bool isPlain = IsPlain(tab);
            string untitledText = tab.Document?.Body ?? string.Empty;
            (string? html, string? error, bool tooLarge) = await Task.Run(() => key != null ? ReadAndRender(key, isPlain) : Render(untitledText, isPlain));

            if (version != tab.RenderVersion || !_tabs.Tabs.Contains(tab))
            {
                return;
            }

            if (error != null && mode == RenderMode.AutoReload && tab.CachedHtml != null)
            {
                return;
            }

            bool changed = !string.Equals(tab.CachedHtml, html, StringComparison.Ordinal);
            tab.CachedHtml = html;
            tab.CachedAsPlain = isPlain;
            tab.ErrorMessage = error;
            tab.TooLargeToEdit = tooLarge;
            if (!ReferenceEquals(tab, _tabs.Active))
            {
                return;
            }

            if (error != null)
            {
                PostError(tab);
            }
            else if (mode == RenderMode.Show || changed)
            {
                PostRender(tab, preserveScroll: mode != RenderMode.Show);
            }
        }

        private void PostError(DocumentTab tab)
        {
            Post(new HostMessage
            {
                Type = "error",
                TabId = tab.Id,
                Message = tab.ErrorMessage,
                FileName = NameOf(tab),
                FilePath = LocationOf(tab),
            });
        }

        private void PostRender(DocumentTab tab, bool preserveScroll)
        {
            TabViewState? view = preserveScroll ? null : tab.View;
            Post(new HostMessage
            {
                Type = "render",
                TabId = tab.Id,
                Html = tab.CachedHtml,
                Plain = tab.CachedAsPlain,
                FileName = NameOf(tab),
                FilePath = LocationOf(tab),
                PreserveScroll = preserveScroll,
                RestoreView = view != null,
                TooLarge = tab.TooLargeToEdit,
                ScrollTop = view?.ScrollTop ?? 0,
                OutlineScrollTop = view?.OutlineScrollTop ?? 0,
                Collapsed = view?.CollapsedKeys,
            });
        }

        /// <summary>Exactly one of the HTML and the error is null.</summary>
        private (string? Html, string? Error, bool TooLarge) ReadAndRender(string key, bool isPlain)
        {
            ReadResult read = ReadDocument(key, TextFileReader.MaxFileBytes);
            if (read.Text == null)
            {
                return (null, read.Error, false);
            }

            string text = isPlain ? DocumentText.Parse(read.Text, read.Encoding!, isPlain).Body : read.Text;
            (string? html, string? error, _) = Render(text, isPlain);
            return (html, error, read.ByteCount > MaxEditableBytes);
        }

        private (string? Html, string? Error, bool TooLarge) Render(string text, bool isPlain)
        {
            try
            {
                return (isPlain ? PlainTextRenderer.RenderHtml(text) : _renderer.RenderHtml(text, null), null, false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return (null, "The document could not be displayed: " + ex.Message, false);
            }
        }

        private Task<ReadResult> ReadDocumentAsync(string key, long maxBytes) => Task.Run(() => ReadDocument(key, maxBytes));

        /// <summary>Reads a document for viewing or editing. Never throws: failures come back as a message for the user.</summary>
        private ReadResult ReadDocument(string key, long maxBytes)
        {
            try
            {
                byte[] bytes = _documents.ReadAllBytes(key, maxBytes);
                string text = TextFileReader.Decode(bytes, out Encoding encoding);
                return new ReadResult(text, encoding, bytes.Length, null, false);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                return ReadResult.Failed("The file was not found. It may have been moved, renamed or deleted.", isGone: true);
            }
            catch (UnauthorizedAccessException)
            {
                return ReadResult.Failed("Access to the file was denied.");
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException)
            {
                return ReadResult.Failed(ex.Message);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return ReadResult.Failed("The document could not be displayed: " + ex.Message);
            }
        }

        /// <summary>A document's text and encoding, or the error that kept it from being read.</summary>
        private sealed record ReadResult(string? Text, Encoding? Encoding, int ByteCount, string? Error, bool IsGone)
        {
            public static ReadResult Failed(string error, bool isGone = false) => new(null, null, 0, error, isGone);
        }

        // ---------- links ----------

        private Task HandleLinkAsync(string? href)
        {
            LinkTarget target = LinkClassifier.Classify(href, null);
            switch (target.Kind)
            {
                case LinkKind.None:
                    return Task.CompletedTask;

                case LinkKind.Anchor:
                    Post(new HostMessage { Type = "scrollTo", Fragment = target.Fragment ?? string.Empty });
                    return Task.CompletedTask;

                case LinkKind.External:
                    return ConfirmExternalLinkAsync(target.Uri!, target.Href);

                case LinkKind.LocalMarkdown:
                case LinkKind.LocalFile:
                case LinkKind.Blocked when IsLocalReference(target):
                    return _ui.AlertAsync("Links to other files are not supported on this device yet.");

                default:
                    return AlertBlockedAsync(target.Href, target.Scheme);
            }
        }

        private Task AlertBlockedAsync(string href, string? scheme)
        {
            string shown = href.Length > 300 ? href.Substring(0, 300) + "…" : href;
            return _ui.AlertAsync(
                (scheme != null
                    ? "This link was blocked. JustMd only opens web (http, https) and email (mailto) links, not \"" + scheme + ":\" links."
                    : "This link was blocked because it points to a location JustMd does not open.")
                + "\n\n" + shown);
        }

        /// <summary>
        /// Without a document path the classifier blocks every relative link, just like "//server/share".
        /// Tells the two apart, so an ordinary link to a neighbouring file is not reported as dangerous.
        /// </summary>
        private static bool IsLocalReference(LinkTarget target)
        {
            string href = target.Href.Trim();
            return target.Scheme == null
                && href.Length <= LinkClassifier.MaxHrefLength
                && !(href.Length >= 2 && href[0] is '/' or '\\' && href[1] is '/' or '\\');
        }

        private async Task ConfirmExternalLinkAsync(Uri uri, string href)
        {
            ExternalLinkInfo info;
            try
            {
                info = LinkClassifier.Describe(uri);
            }
            catch (UriFormatException)
            {
                // The host has characters no real address can have, so there is nothing to open.
                await AlertBlockedAsync(href, null);
                return;
            }

            ExternalLinkChoice choice = await _ui.ConfirmExternalLinkAsync(uri, info);
            if (choice == ExternalLinkChoice.Copy)
            {
                _ui.SetClipboardText(uri.AbsoluteUri);
            }
            else if (choice == ExternalLinkChoice.Open)
            {
                await OpenExternalAsync(uri.AbsoluteUri);
            }
        }

        /// <summary>Last gate before another app: re-validate the scheme allow-list, then open.</summary>
        private async Task OpenExternalAsync(string url)
        {
            if (!LinkClassifier.TryValidateExternal(url, out Uri? uri))
            {
                await _ui.AlertAsync("This link was refused because it is not a web (http, https) or email (mailto) link.");
            }
            else if (!_ui.OpenExternal(uri))
            {
                await _ui.AlertAsync("The link could not be opened. Is a default browser or mail app set up?");
            }
        }
    }
}
