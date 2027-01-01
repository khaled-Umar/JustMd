using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using JustMd.Core.Settings;
using JustMd.Core.Tabs;
using JustMd.Mobile.Core;

namespace JustMd.Tests.Mobile
{
    public class ViewerControllerTests
    {
        private const string A = "content://docs/document/primary%3ANotes%2Fa%20one.md";
        private const string B = "content://docs/document/primary%3ANotes%2Fb.md";
        private const string C = "content://docs/document/primary%3ANotes%2Fc.md";

        private static string Key(int i) => "content://docs/document/" + i + ".md";

        /// <summary>Runs a test on a single main thread, over documents a, b and c.</summary>
        private static void Run(Func<ViewerHarness, Task> test) => MainThread.Run(async () =>
        {
            using var h = new ViewerHarness();
            h.Documents.Add(A, "# Alpha");
            h.Documents.Add(B, "# Beta");
            h.Documents.Add(C, "# Gamma");
            await test(h);
        });

        private static void SaveSession(ViewerHarness h, int active, params (string Key, double Scroll)[] tabs) =>
            h.Store.Save(new AppSettings
            {
                Session = new SessionState
                {
                    Tabs = tabs.Select(t => new SessionTab { Path = t.Key, ScrollTop = t.Scroll }).ToList(),
                    ActiveIndex = active,
                },
            });

        // ---------- ready ----------

        [Fact]
        public void Ready_posts_the_state_in_order_and_the_welcome_page() => Run(async h =>
        {
            _ = h.Controller;
            Assert.Empty(h.Page.Messages);

            await h.Ready();

            Assert.Equal(new[] { "theme", "zoom", "outline", "tabs", "recent", "selectionCopy", "welcome" }, h.Page.Types);
            Assert.False(FakePage.Flag(h.Page.Last("selectionCopy"), "visible"));
            Assert.Equal(new[] { false }, h.Ui.Themes);
        });

        [Fact]
        public void Nothing_is_posted_before_ready() => Run(async h =>
        {
            await h.Open(A);
            await h.Send("{\"type\":\"cycleTheme\"}");
            await h.Send("{\"type\":\"clearRecent\"}");
            await h.Link("#x");
            Assert.Empty(h.Page.Messages);

            await h.Ready();

            Assert.Equal(new[] { "theme", "zoom", "outline", "tabs", "recent", "selectionCopy", "render" }, h.Page.Types);
        });

        [Fact]
        public void A_first_run_hides_the_outline_and_remembers_it() => Run(async h =>
        {
            await h.Ready();
            Assert.False(FakePage.Flag(h.Page.Last("outline"), "visible"));

            Assert.True(h.Controller.SaveSettings());

            Assert.False(h.Store.Load().OutlineVisible);
        });

        [Fact]
        public void Existing_settings_keep_their_outline() => Run(async h =>
        {
            h.Store.Save(new AppSettings { OutlineVisible = true, OutlineWidth = 300 });
            await h.Ready();
            Assert.True(FakePage.Flag(h.Page.Last("outline"), "visible"));
            Assert.Equal(300, FakePage.Number(h.Page.Last("outline"), "width"));
        });

        // ---------- opening ----------

        [Fact]
        public void The_picker_opens_a_document_under_the_name_it_reports() => Run(async h =>
        {
            await h.Ready();
            h.Ui.Picked = new[] { new DocumentRef(A, "Alpha notes.md") };

            await h.Send("{\"type\":\"open\"}");

            Assert.Equal(new[] { "Alpha notes.md" }, h.Page.TabNames);
            Assert.Equal(new[] { "Alpha notes.md" }, h.Page.RecentNames);
            JsonElement render = h.Page.Last("render");
            Assert.Contains("Alpha</h1>", FakePage.Text(render, "html"));
            Assert.Equal(h.Page.TabId(0), FakePage.Number(render, "tabId"));
            Assert.Equal("Alpha notes.md", FakePage.Text(render, "fileName"));
            Assert.False(render.TryGetProperty("imageBase", out _));
            Assert.True(h.Ui.SavesScheduled > 0);
        });

        [Fact]
        public void A_cancelled_picker_changes_nothing() => Run(async h =>
        {
            await h.Ready();
            int before = h.Page.Messages.Count;
            await h.Send("{\"type\":\"open\"}");
            Assert.Equal(1, h.Ui.Picks);
            Assert.Equal(before, h.Page.Messages.Count);
            Assert.Equal(0, h.Ui.SavesScheduled);
        });

        [Fact]
        public void Several_documents_open_in_tabs_and_the_last_one_is_shown() => Run(async h =>
        {
            await h.Ready();
            await h.Open(A, B, C);
            Assert.Equal(h.Page.TabId(2), h.Page.ActiveTabId);
            Assert.Equal(new[] { C, B, A }, h.Controller.Settings.RecentFiles);
            Assert.Equal(new[] { A, B, C }, h.Controller.Settings.Session.Tabs.Select(t => t.Path));
            Assert.Equal(1, h.Page.Count("render"));
            Assert.Equal(0, h.Documents.Reads(A)); // read when it is shown
        });

        [Fact]
        public void Unusable_references_are_skipped() => Run(async h =>
        {
            await h.Ready();
            await h.Controller.OpenDocumentsAsync(null!);
            await h.Controller.OpenDocumentsAsync(new DocumentRef[]
            {
                null!, new(null!, "x"), new("", null), new("relative.md", null), new("content://", null),
                new("https://example.com/a.md", null), new(A, null),
            });
            Assert.Equal(new[] { "a one.md" }, h.Page.TabNames);
        });

        [Fact]
        public void Documents_over_the_limit_are_not_opened_and_their_permission_is_given_back() => Run(async h =>
        {
            string[] keys = Enumerable.Range(0, InstanceProtocol.MaxFiles + 2).Select(Key).ToArray();
            await h.Ready();
            await h.Open(keys);
            Assert.Equal(InstanceProtocol.MaxFiles, h.Page.TabNames.Length);
            Assert.Equal(keys.Skip(InstanceProtocol.MaxFiles).Order(), h.Documents.Released.Order());
        });

        [Fact]
        public void Opening_an_open_document_again_reads_it_again() => Run(async h =>
        {
            await h.Ready();
            await h.Open(A, B);
            await h.Open(A);
            h.Documents.Add(A, "# Changed");

            await h.Open(A);

            Assert.Equal(2, h.Page.TabNames.Length);
            Assert.Equal(h.Page.TabId(0), h.Page.ActiveTabId);
            Assert.Contains("Changed</h1>", FakePage.Text(h.Page.Last("render"), "html"));
            Assert.Equal(2, h.Documents.Reads(A));
        });

        [Fact]
        public void A_read_from_before_a_reopen_is_dropped() => Run(async h =>
        {
            using var gate = new ManualResetEventSlim();
            await h.Ready();
            h.Documents.AddBlocked(A, "# Old", gate);
            Task first = h.Open(A);
            while (h.Documents.Reads(A) == 0)
            {
                await Task.Delay(1);
            }

            h.Documents.Add(A, "# New");
            await h.Open(A, B); // A is in the background now
            gate.Set();
            await first;
            await h.Tab("activateTab", 0);

            Assert.Contains("New</h1>", FakePage.Text(h.Page.Last("render"), "html"));
            Assert.DoesNotContain(h.Page.Messages, m => FakePage.Text(m, "html").Contains("Old"));
        });

        // ---------- names ----------

        [Fact]
        public void Names_and_locations_arrive_after_the_state() => Run(async h =>
        {
            SaveSession(h, 0, (A, 0));
            h.Documents.Names[A] = "Real name.md";
            h.Documents.Locations[A] = "Documents/Notes";
            h.Documents.NameGate = new ManualResetEventSlim();

            Task ready = h.Ready();
            Assert.Equal(new[] { "a one.md" }, h.Page.TabNames); // from the key
            h.Documents.NameGate.Set();
            await ready;

            Assert.Equal(new[] { "Real name.md" }, h.Page.TabNames);
            Assert.Equal("Documents/Notes", FakePage.Text(h.Page.Last("tabs").GetProperty("tabs")[0], "path"));
        });

        [Fact]
        public void A_recent_entry_puts_its_location_where_the_page_looks_for_the_folder() => Run(async h =>
        {
            h.Documents.Locations[A] = "Documents/Notes";
            await h.Ready();
            await h.Controller.OpenDocumentsAsync(new[] { new DocumentRef(A, "a.md") });
            Assert.Equal(@"Documents/Notes\a.md", FakePage.Text(h.Page.Last("recent").GetProperty("recent")[0], "path"));
        });

        [Fact]
        public void New_names_do_not_make_a_tap_on_the_recent_list_stale() => Run(async h =>
        {
            h.Store.Save(new AppSettings { RecentFiles = new List<string> { A } });
            h.Documents.Names[A] = "Real name.md";
            await h.Ready();
            Assert.Equal(2, h.Page.Count("recent"));
            int first = FakePage.Number(h.Page.Messages.First(m => FakePage.Text(m, "type") == "recent"), "revision");

            await h.Recent("openRecent", 0, first);

            Assert.Equal(new[] { "Real name.md" }, h.Page.TabNames);
        });

        [Fact]
        public void The_page_never_sees_a_raw_uri() => Run(async h =>
        {
            await h.Ready();
            await h.Open(A, "content://docs/gone");
            await h.Tab("activateTab", 0);
            Assert.DoesNotContain(h.Page.Messages, m => m.GetRawText().Contains("content://"));
        });

        [Theory]
        [InlineData("content://x/document/primary%3ADocs%2Fa%20b.md", "a b.md")]
        [InlineData("content://x/document/msf%3A42", "42")]
        [InlineData("content://x/%D9%85%D9%84%D9%81.md", "ملف.md")]
        [InlineData("content://x/tree/", "tree")]
        [InlineData("/data/inbox/100%25.md", "100%25.md")]
        [InlineData(@"C:\docs\a.md", "a.md")]
        [InlineData("content://x/%20", "Document")]
        public void Fallback_names_come_from_the_key(string key, string expected) =>
            Assert.Equal(expected, DocumentNames.FallbackName(key));

        // ---------- rendering ----------

        public static TheoryData<Exception, string> ReadErrors => new()
        {
            { new FileNotFoundException("x"), "The file was not found. It may have been moved, renamed or deleted." },
            { new DirectoryNotFoundException("x"), "The file was not found. It may have been moved, renamed or deleted." },
            { new UnauthorizedAccessException("x"), "Access to the file was denied." },
            { new InvalidDataException("The file is larger than 50 MB."), "The file is larger than 50 MB." },
            { new IOException("The provider stopped."), "The provider stopped." },
            { new InvalidOperationException("Odd."), "The document could not be displayed: Odd." },
        };

        [Theory]
        [MemberData(nameof(ReadErrors), DisableDiscoveryEnumeration = true)]
        public void A_failed_read_shows_its_message(Exception error, string expected) => Run(async h =>
        {
            h.Documents.Fail(A, error);
            h.Documents.Locations[A] = "Documents/Notes";
            await h.Ready();

            await h.Open(A);

            JsonElement shown = h.Page.Last("error");
            Assert.Equal(expected, FakePage.Text(shown, "message"));
            Assert.Equal("a one.md", FakePage.Text(shown, "fileName"));
            Assert.Equal("Documents/Notes", FakePage.Text(shown, "filePath"));
            Assert.Equal(h.Page.TabId(0), FakePage.Number(shown, "tabId"));
            Assert.Equal(0, h.Page.Count("render"));
        });

        [Fact]
        public void An_error_is_tried_again_when_the_tab_is_shown_again() => Run(async h =>
        {
            h.Documents.Fail(A, new IOException("Offline."));
            await h.Ready();
            await h.Open(A, B);
            await h.Tab("activateTab", 0);
            h.Documents.Add(A, "# Back");
            await h.Tab("activateTab", 0);
            Assert.Contains("Back</h1>", FakePage.Text(h.Page.Last("render"), "html"));
        });

        [Fact]
        public void Arabic_text_and_names_survive() => Run(async h =>
        {
            const string Text = "مرحبا بالعالم";
            h.Documents.Add(A, Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("# " + Text)).ToArray());
            await h.Ready();
            await h.Controller.OpenDocumentsAsync(new[] { new DocumentRef(A, "ملاحظات.md") });
            Assert.Contains(Text, FakePage.Text(h.Page.Last("render"), "html"));
            Assert.Equal(new[] { "ملاحظات.md" }, h.Page.TabNames);
        });

        [Fact]
        public void Switching_back_uses_the_cache_and_restores_the_view() => Run(async h =>
        {
            await h.Ready();
            await h.Open(A);
            await h.Send($"{{\"type\":\"tabState\",\"tabId\":{h.Page.TabId(0)},\"scrollTop\":120,\"outlineScrollTop\":7,\"collapsed\":[\"k\"]}}");
            await h.Open(B);

            await h.Tab("activateTab", 0);

            JsonElement render = h.Page.Last("render");
            Assert.Contains("Alpha</h1>", FakePage.Text(render, "html"));
            Assert.True(FakePage.Flag(render, "restoreView"));
            Assert.Equal(120, render.GetProperty("scrollTop").GetDouble());
            Assert.Equal(7, render.GetProperty("outlineScrollTop").GetDouble());
            Assert.Equal("k", render.GetProperty("collapsed")[0].GetString());
            Assert.Equal(1, h.Documents.Reads(A));
            Assert.Equal(120, h.Controller.Settings.Session.Tabs[0].ScrollTop);
        });

        // ---------- closing and session ----------

        [Fact]
        public void Closing_tabs_shows_the_neighbour_and_then_the_welcome_page() => Run(async h =>
        {
            await h.Ready();
            await h.Open(A, B);
            await h.Tab("closeTab", 1);
            Assert.Contains("Alpha</h1>", FakePage.Text(h.Page.Last("render"), "html"));

            await h.Tab("closeTab", 0);

            Assert.Equal("welcome", h.Page.Types.Last());
            Assert.Empty(h.Page.TabNames);
            Assert.Empty(h.Controller.Settings.Session.Tabs);
        });

        [Fact]
        public void Closing_a_background_tab_leaves_the_shown_document_alone() => Run(async h =>
        {
            await h.Ready();
            await h.Open(A, B);
            int renders = h.Page.Count("render");
            await h.Tab("closeTab", 0);
            Assert.Equal(renders, h.Page.Count("render"));
            Assert.Equal(new[] { "tabs", "recent" }, h.Page.Types.TakeLast(2));
        });

        [Fact]
        public void The_last_session_comes_back_with_its_scroll_position() => Run(async h =>
        {
            SaveSession(h, 1, (A, 0), (B, 340), ("content://docs/gone", 0));

            await h.Ready();

            Assert.Equal(new[] { "a one.md", "b.md", "gone" }, h.Page.TabNames);
            Assert.Equal(h.Page.TabId(1), h.Page.ActiveTabId);
            JsonElement render = h.Page.Last("render");
            Assert.Contains("Beta</h1>", FakePage.Text(render, "html"));
            Assert.Equal(340, render.GetProperty("scrollTop").GetDouble());
            Assert.Empty(h.Controller.Settings.RecentFiles); // the user did not open those now

            await h.Tab("activateTab", 2);
            Assert.Equal("error", h.Page.Types.Last());
        });

        [Fact]
        public void An_opened_session_survives_a_restart() => Run(async h =>
        {
            await h.Open(A, B);
            Assert.True(h.Controller.SaveSettings());
            var page = new FakePage();
            var restarted = new ViewerController(h.Store, h.Documents, page, new FakeUi(), h.Drafts);
            await restarted.HandleMessageAsync("{\"type\":\"ready\"}");
            Assert.Equal(new[] { "a one.md", "b.md" }, page.TabNames);
            Assert.Equal(new[] { "b.md", "a one.md" }, page.RecentNames);
        });

        // ---------- recent files ----------

        [Fact]
        public void Opening_a_recent_document_opens_or_activates_it() => Run(async h =>
        {
            h.Store.Save(new AppSettings { RecentFiles = new List<string> { A, B } });
            await h.Ready();

            await h.Recent("openRecent", 1);
            Assert.Contains("Beta</h1>", FakePage.Text(h.Page.Last("render"), "html"));
            Assert.Equal(new[] { B, A }, h.Controller.Settings.RecentFiles);

            await h.Recent("openRecent", 1);
            await h.Recent("openRecent", 1); // B again: already open, so only activated
            Assert.Equal(1, h.Documents.Reads(B));
            Assert.Equal(h.Page.TabId(0), h.Page.ActiveTabId);
            Assert.Equal(new[] { B, A }, h.Controller.Settings.RecentFiles);
            Assert.Empty(h.Ui.Questions);
        });

        [Theory]
        [InlineData("openRecent")]
        [InlineData("removeRecent")]
        public void An_index_into_an_older_or_shorter_list_is_ignored(string type) => Run(async h =>
        {
            h.Store.Save(new AppSettings { RecentFiles = new List<string> { A, B } });
            await h.Ready();
            await h.Recent(type, 0, h.Page.RecentRevision + 1);
            await h.Recent(type, 2);
            int old = h.Page.RecentRevision;
            await h.Open(C);
            await h.Recent(type, 0, old);

            Assert.Equal(new[] { C, A, B }, h.Controller.Settings.RecentFiles);
            Assert.Single(h.Page.TabNames);
        });

        [Fact]
        public void Removing_and_clearing_recent_documents() => Run(async h =>
        {
            h.Store.Save(new AppSettings { RecentFiles = new List<string> { A, B, C } });
            await h.Ready();
            await h.Recent("removeRecent", 1);
            Assert.Equal(new[] { "a one.md", "c.md" }, h.Page.RecentNames);
            Assert.Equal(new[] { B }, h.Documents.Released);

            await h.Send("{\"type\":\"clearRecent\"}");
            Assert.Empty(h.Page.RecentNames);
            Assert.Equal(new[] { A, B, C }, h.Documents.Released.Order());
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void An_unreadable_recent_document_can_be_removed_or_kept(bool remove) => Run(async h =>
        {
            const string Gone = "content://docs/document/gone.md";
            h.Store.Save(new AppSettings { RecentFiles = new List<string> { Gone, A } });
            h.Ui.Accept = remove;
            await h.Ready();

            await h.Recent("openRecent", 0);

            (string message, string accept, string cancel) = Assert.Single(h.Ui.Questions);
            Assert.Equal("This file can no longer be opened. It may have been moved, renamed or deleted, or the permission to read it was lost:" +
                         "\n\ngone.md\n\nRemove it from the recent files?", message);
            Assert.Equal(("Remove", "Keep"), (accept, cancel));
            Assert.Empty(h.Page.TabNames);
            Assert.Equal(remove ? new[] { A } : new[] { Gone, A }, h.Controller.Settings.RecentFiles);
            Assert.Equal(remove ? new[] { Gone } : Array.Empty<string>(), h.Documents.Released);
        });

        [Fact]
        public void Recent_documents_open_in_a_tab_are_marked() => Run(async h =>
        {
            h.Store.Save(new AppSettings { RecentFiles = new List<string> { A, B } });
            await h.Ready();
            Assert.Equal(new[] { false, false }, h.Page.RecentOpen);

            await h.Open(A); // already first in the list, so only the flag changes
            Assert.Equal(new[] { true, false }, h.Page.RecentOpen);

            await h.Open(B);
            Assert.Equal(new[] { "b.md", "a one.md" }, h.Page.RecentNames);
            Assert.Equal(new[] { true, true }, h.Page.RecentOpen);

            int revision = h.Page.RecentRevision;
            await h.Tab("closeTab", 0); // A
            Assert.Equal(new[] { true, false }, h.Page.RecentOpen);
            Assert.Equal(revision, h.Page.RecentRevision); // same list: a tap on the previous one still counts
        });

        [Fact]
        public void The_recent_list_is_sent_again_only_when_a_flag_changes() => Run(async h =>
        {
            await h.Ready();
            await h.Open(A, B);
            int sent = h.Page.Count("recent");

            await h.Tab("activateTab", 0);
            await h.Send($"{{\"type\":\"tabState\",\"tabId\":{h.Page.ActiveTabId},\"scrollTop\":5}}");
            await h.Edit(null);
            await h.Type("Text");
            await h.Open(B);
            Assert.Equal(sent, h.Page.Count("recent"));

            await h.Tab("closeTab", 0);
            Assert.Equal(sent + 1, h.Page.Count("recent"));
        });

        // ---------- permissions ----------

        [Fact]
        public void A_permission_is_released_once_neither_a_tab_nor_the_recent_list_needs_it() => Run(async h =>
        {
            await h.Ready();
            await h.Open(A, B);
            await h.Tab("closeTab", 0); // A is still a recent document
            await h.Recent("removeRecent", 0); // B is still open
            Assert.Empty(h.Documents.Released);

            await h.Recent("removeRecent", 0);
            Assert.Equal(new[] { A }, h.Documents.Released);

            await h.Tab("closeTab", 0);
            Assert.Equal(new[] { A, B }, h.Documents.Released);
        });

        [Fact]
        public void An_entry_pushed_out_of_the_recent_list_is_released() => Run(async h =>
        {
            string[] keys = Enumerable.Range(1, RecentFileList.MaxEntries).Select(Key).ToArray();
            h.Store.Save(new AppSettings { RecentFiles = keys.ToList() });
            await h.Ready();
            await h.Open(A);
            Assert.Equal(new[] { keys[^1] }, h.Documents.Released);
        });

        [Fact]
        public void An_open_document_pushed_out_of_the_recent_list_is_released_when_it_closes() => Run(async h =>
        {
            await h.Ready();
            await h.Open(Enumerable.Range(0, RecentFileList.MaxEntries + 1).Select(Key).ToArray());
            Assert.DoesNotContain(Key(0), h.Controller.Settings.RecentFiles);
            Assert.Empty(h.Documents.Released);
            await h.Tab("closeTab", 0);
            Assert.Equal(new[] { Key(0) }, h.Documents.Released);
        });

        // ---------- copy and links ----------

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Copy_answers_with_the_result(bool works) => Run(async h =>
        {
            h.Ui.ClipboardWorks = works;
            await h.Ready();
            await h.Send("{\"type\":\"copy\",\"id\":3,\"text\":\"a\\nb\"}");
            Assert.Equal(new[] { "a\nb" }, h.Ui.Clipboard);
            Assert.Equal(3, FakePage.Number(h.Page.Last("copied"), "id"));
            Assert.Equal(works, FakePage.Flag(h.Page.Last("copied"), "ok"));
        });

        [Fact]
        public void An_anchor_scrolls() => Run(async h =>
        {
            await h.Ready();
            await h.Link("#a%20b");
            Assert.Equal("a b", FakePage.Text(h.Page.Last("scrollTo"), "fragment"));
        });

        [Theory]
        [InlineData("other.md")]
        [InlineData("../docs/other.md#part")]
        [InlineData("/other.pdf")]
        [InlineData(@"C:\docs\a.md")]
        public void Links_to_files_are_not_supported_yet(string href) => Run(async h =>
        {
            await h.Ready();
            await h.Link(href);
            Assert.Equal(new[] { "Links to other files are not supported on this device yet." }, h.Ui.Alerts);
        });

        [Theory]
        [InlineData("javascript:alert(1)", "javascript")]
        [InlineData("file:///sdcard/a.md", "file")]
        [InlineData("content://docs/a.md", "content")]
        [InlineData("//server/share", null)]
        [InlineData(@"\\server\share", null)]
        public void Other_links_are_blocked(string href, string? scheme) => Run(async h =>
        {
            await h.Ready();
            await h.Link(href);
            Assert.Equal(
                (scheme != null
                    ? "This link was blocked. JustMd only opens web (http, https) and email (mailto) links, not \"" + scheme + ":\" links."
                    : "This link was blocked because it points to a location JustMd does not open.") + "\n\n" + href,
                Assert.Single(h.Ui.Alerts));
            Assert.Empty(h.Ui.LinksAsked);
        });

        [Theory]
        [InlineData("https://xn--a/")]
        [InlineData("http://xn--/")]
        [InlineData("https://\u0378\u200d.example/")]
        [InlineData("http://a..b/")]
        [InlineData("http://[::1%25x]/")]
        [InlineData("mailto:")]
        public void Odd_addresses_never_throw(string href) => Run(async h =>
        {
            await h.Ready();
            await h.Link(href);
            Assert.Equal(1, h.Ui.Alerts.Count + h.Ui.LinksAsked.Count);
        });

        [Fact]
        public void A_web_link_is_opened_copied_or_left_as_the_user_chooses() => Run(async h =>
        {
            const string Url = "https://user@example.com/x";
            await h.Ready();

            h.Ui.LinkChoice = ExternalLinkChoice.Cancel;
            await h.Link(Url);
            Assert.Empty(h.Ui.Opened);
            Assert.Empty(h.Ui.Clipboard);
            Assert.Equal("example.com", h.Ui.LinksAsked[0].Info.Parts.Host);
            Assert.Single(h.Ui.LinksAsked[0].Info.Warnings);

            h.Ui.LinkChoice = ExternalLinkChoice.Copy;
            await h.Link(Url);
            Assert.Equal(new[] { Url }, h.Ui.Clipboard);
            Assert.Empty(h.Ui.Opened);

            h.Ui.LinkChoice = ExternalLinkChoice.Open;
            await h.Link(Url);
            Assert.Equal(new Uri(Url), Assert.Single(h.Ui.Opened));
            Assert.Empty(h.Ui.Alerts);
        });

        [Fact]
        public void A_link_nothing_can_open_is_reported() => Run(async h =>
        {
            h.Ui.LinkChoice = ExternalLinkChoice.Open;
            h.Ui.OpenWorks = false;
            await h.Ready();
            await h.Link("mailto:a@example.com");
            Assert.Equal(new[] { "The link could not be opened. Is a default browser or mail app set up?" }, h.Ui.Alerts);
        });

        // ---------- theme and outline ----------

        [Fact]
        public void The_theme_cycles_like_on_windows() => Run(async h =>
        {
            h.Ui.SystemDark = true;
            await h.Ready();
            var seen = new List<string>();
            for (int i = 0; i < 4; i++)
            {
                JsonElement theme = h.Page.Last("theme");
                seen.Add(FakePage.Text(theme, "mode") + "/" + FakePage.Text(theme, "theme"));
                await h.Send("{\"type\":\"cycleTheme\"}");
            }

            Assert.Equal(new[] { "system/dark", "light/light", "dark/dark", "system/dark" }, seen);
            Assert.Equal(new[] { true, false, true, true, false }, h.Ui.Themes);
            Assert.Equal(4, h.Ui.SavesScheduled);
        });

        [Fact]
        public void A_system_theme_change_matters_only_in_system_mode_and_only_once() => Run(async h =>
        {
            await h.Ready();
            h.Controller.OnSystemThemeChanged();
            Assert.Single(h.Ui.Themes);

            h.Ui.SystemDark = true;
            h.Controller.OnSystemThemeChanged();
            h.Controller.OnSystemThemeChanged();
            Assert.Equal(new[] { false, true }, h.Ui.Themes);
            Assert.True(h.Controller.IsDarkTheme);
            Assert.Equal("dark", FakePage.Text(h.Page.Last("theme"), "theme"));

            await h.Send("{\"type\":\"cycleTheme\"}"); // Light
            h.Ui.SystemDark = false;
            h.Ui.SystemDark = true;
            h.Controller.OnSystemThemeChanged();
            Assert.False(h.Controller.IsDarkTheme);
            Assert.Equal(3, h.Ui.Themes.Count);
        });

        [Theory]
        [InlineData("system", ThemeMode.System, "dark")]
        [InlineData("light", ThemeMode.Light, "light")]
        [InlineData("dark", ThemeMode.Dark, "dark")]
        public void A_theme_can_be_chosen_by_name(string mode, ThemeMode expected, string shown) => Run(async h =>
        {
            h.Store.Save(new AppSettings { Theme = expected == ThemeMode.Light ? ThemeMode.Dark : ThemeMode.Light });
            h.Ui.SystemDark = true;
            await h.Ready();

            await h.Send($"{{\"type\":\"setTheme\",\"mode\":\"{mode}\"}}");

            JsonElement theme = h.Page.Last("theme");
            Assert.Equal((mode, shown), (FakePage.Text(theme, "mode"), FakePage.Text(theme, "theme")));
            Assert.Equal(2, h.Page.Count("theme"));
            Assert.Equal(shown == "dark", h.Ui.Themes.Last());
            Assert.Equal(1, h.Ui.SavesScheduled);
            Assert.True(h.Controller.SaveSettings());
            Assert.Equal(expected, h.Store.Load().Theme);
        });

        // ---------- text size ----------

        [Theory]
        [InlineData("0.01", 0.85)]
        [InlineData("0.85", 0.85)]
        [InlineData("0.95", 1)]
        [InlineData("1", 1)]
        [InlineData("1.1", 1.15)]
        [InlineData("1.3", 1.3)]
        [InlineData("1.45", 1.5)]
        [InlineData("1.75", 1.75)]
        [InlineData("40", 1.75)]
        public void A_text_size_is_snapped_kept_and_confirmed(string zoom, double expected) => Run(async h =>
        {
            await h.Ready();

            await h.Send($"{{\"type\":\"setZoom\",\"zoom\":{zoom}}}");

            Assert.Equal(expected, h.Page.Zoom);
            Assert.Equal(2, h.Page.Count("zoom"));
            Assert.Equal(1, h.Ui.SavesScheduled);
            Assert.True(h.Controller.SaveSettings());
            Assert.Equal(expected, h.Store.Load().Zoom);
        });

        [Fact]
        public void The_text_size_is_sent_to_every_new_page() => Run(async h =>
        {
            h.Store.Save(new AppSettings { Zoom = 1.25 }); // not a step
            await h.Ready();
            Assert.Equal(1.3, h.Page.Zoom);

            await h.Send("{\"type\":\"setZoom\",\"zoom\":1.5}");
            h.LosePage();
            h.Page.Messages.Clear();
            await h.Ready();
            Assert.Equal(1.5, h.Page.Zoom);

            h.Controller.SaveSettings();
            h.Restart();
            await h.Ready();
            Assert.Equal(1.5, h.Page.Zoom);
        });

        [Fact]
        public void Outline_changes_are_kept() => Run(async h =>
        {
            await h.Send("{\"type\":\"outline\",\"visible\":true}");
            await h.Send("{\"type\":\"outlineWidth\",\"width\":5000}");
            Assert.True(h.Controller.Settings.OutlineVisible);
            Assert.Equal(AppSettings.MaxOutlineWidth, h.Controller.Settings.OutlineWidth);
            Assert.Equal(2, h.Ui.SavesScheduled);
        });

        // ---------- page lost, ignored messages, saving ----------

        [Fact]
        public void A_lost_page_gets_everything_back_from_the_cache() => Run(async h =>
        {
            await h.Ready();
            await h.Open(A);
            h.Controller.OnPageLost();
            h.Page.Messages.Clear();
            await h.Send("{\"type\":\"cycleTheme\"}");
            await h.Send("{\"type\":\"copy\",\"id\":1,\"text\":\"x\"}");
            Assert.Empty(h.Page.Messages);

            await h.Ready();

            Assert.Equal(new[] { "theme", "zoom", "outline", "tabs", "recent", "selectionCopy", "render" }, h.Page.Types);
            Assert.Equal(1, h.Documents.Reads(A));
        });

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{\"type\":")]
        [InlineData("[]")]
        [InlineData("{\"type\":\"unknown\"}")]
        [InlineData("{\"type\":\"activateTab\",\"tabId\":99}")]
        [InlineData("{\"type\":\"closeTab\",\"tabId\":99}")]
        [InlineData("{\"type\":\"drop\"}")]
        [InlineData("{\"type\":\"setZoom\",\"zoom\":0}")]
        [InlineData("{\"type\":\"setTheme\",\"mode\":\"blue\"}")]
        [InlineData("{\"type\":\"overlay\"}")]
        [InlineData("{\"type\":\"enterEdit\",\"tabId\":99}")]
        [InlineData("{\"type\":\"exitEdit\",\"tabId\":1}")]
        [InlineData("{\"type\":\"save\",\"tabId\":1}")]
        [InlineData("{\"type\":\"saveAs\",\"tabId\":1}")]
        [InlineData("{\"type\":\"pickImage\",\"tabId\":1}")]
        [InlineData("{\"type\":\"pasteImage\",\"tabId\":1}")]
        [InlineData("{\"type\":\"reloadFromDisk\",\"tabId\":1}")]
        [InlineData("{\"type\":\"editorDirty\",\"tabId\":1,\"dirty\":true}")]
        [InlineData("{\"type\":\"editorContent\",\"tabId\":1,\"requestId\":1,\"rtl\":false,\"markdown\":\"x\"}")]
        [InlineData("{\"type\":\"spellCheck\",\"tabId\":1,\"requestId\":1,\"scan\":true,\"blocks\":[\"x\"]}")]
        [InlineData("{\"type\":\"spellAdd\",\"tabId\":1,\"language\":\"en\",\"word\":\"x\"}")]
        public void Malformed_unknown_and_inapplicable_messages_are_ignored(string? json) => Run(async h =>
        {
            await h.Ready();
            await h.Open(A);
            int messages = h.Page.Messages.Count;
            int saves = h.Ui.SavesScheduled;

            await h.Controller.HandleMessageAsync(json);

            Assert.Equal(messages, h.Page.Messages.Count);
            Assert.Equal(saves, h.Ui.SavesScheduled);
            Assert.Empty(h.Ui.Alerts);
        });

        [Fact]
        public void Settings_are_written_only_when_they_changed() => Run(async h =>
        {
            SaveSession(h, 0, (A, 10));
            string path = h.Store.FilePath;
            _ = h.Controller;
            File.Delete(path);
            Assert.True(h.Controller.SaveSettings());
            Assert.False(File.Exists(path)); // nothing changed, nothing written

            await h.Send("{\"type\":\"cycleTheme\"}");
            Assert.True(h.Controller.SaveSettings());
            Assert.Equal(ThemeMode.Light, h.Store.Load().Theme);
            Assert.Equal(A, Assert.Single(h.Store.Load().Session.Tabs).Path);

            File.Delete(path);
            Assert.True(h.Controller.SaveSettings());
            Assert.False(File.Exists(path));
        });

        [Fact]
        public void A_failed_save_is_reported_and_tried_again() => Run(async h =>
        {
            string path = h.Store.FilePath;
            await h.Send("{\"type\":\"cycleTheme\"}");
            Directory.CreateDirectory(path); // a folder in the way
            Assert.False(h.Controller.SaveSettings());
            Directory.Delete(path);
            Assert.True(h.Controller.SaveSettings());
            Assert.Equal(ThemeMode.Light, h.Store.Load().Theme);
        });
    }
}
