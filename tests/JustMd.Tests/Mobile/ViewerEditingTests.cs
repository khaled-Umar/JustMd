using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using JustMd.Mobile.Core;

namespace JustMd.Tests.Mobile
{
    public class ViewerEditingTests
    {
        private const string A = "content://docs/document/primary%3ANotes%2Fa.md";
        private const string B = "content://docs/document/primary%3ANotes%2Fb.md";
        private const string New = "content://docs/document/primary%3ANotes%2Fnew.md";

        private static void Run(Func<ViewerHarness, Task> test) => MainThread.Run(async () =>
        {
            using var h = new ViewerHarness();
            h.Documents.Add(A, "Alpha\n");
            h.Documents.Add(B, "Beta\n");
            await h.Ready();
            await test(h);
        });

        private static void AssertEditing(ViewerHarness h, int index, bool editing, bool dirty = false)
        {
            Assert.Equal(editing, FakePage.Flag(h.Page.Tab(index), "editing"));
            Assert.Equal(dirty, FakePage.Flag(h.Page.Tab(index), "dirty"));
        }

        // ---------- entering and leaving ----------

        [Fact]
        public void Entering_edit_mode_hands_the_document_to_the_editor() => Run(async h =>
        {
            h.Documents.Add(A, "---\nx: 1\n---\n\nAlpha\n");
            h.Documents.Locations[A] = "Documents/Notes";
            await h.Edit(A);

            JsonElement edit = h.Page.Last("edit");
            Assert.Equal("Alpha", FakePage.Text(edit, "markdown"));
            Assert.Equal("a.md", FakePage.Text(edit, "fileName"));
            Assert.Equal("Documents/Notes", FakePage.Text(edit, "filePath"));
            Assert.True(FakePage.Flag(edit, "nativeSpelling"));
            Assert.True(FakePage.Number(edit, "revision") > 0);
            foreach (string absent in new[] { "spelling", "untitled", "imageBase", "draft", "draftRtl" })
            {
                Assert.False(edit.TryGetProperty(absent, out _), absent);
            }

            AssertEditing(h, 0, editing: true);
            Assert.DoesNotContain(h.Page.Messages, m => m.GetRawText().Contains("content://"));
        });

        [Fact]
        public void Leaving_without_changes_shows_the_document_again() => Run(async h =>
        {
            await h.Edit(A);
            await h.Active("exitEdit");

            Assert.Empty(h.Ui.ThreeWayQuestions);
            Assert.Equal(new[] { true }, h.Page.Peeks);
            Assert.Equal(new[] { "exitEdit", "tabs", "render" }, h.Page.Types.TakeLast(3));
            AssertEditing(h, 0, editing: false);
        });

        [Fact]
        public void A_document_that_cannot_be_read_for_editing_stays_in_view_mode() => Run(async h =>
        {
            await h.Open(A);
            h.Documents.Add(A, new byte[(4 * 1024 * 1024) + 1]);
            await h.Active("enterEdit");
            Assert.Equal(new[] { "a.md cannot be edited.\n\nThe file is larger than 4 MB." }, h.Ui.Alerts);
            Assert.Equal(0, h.Page.Count("edit"));
        });

        [Fact]
        public void A_document_over_the_editing_limit_is_shown_as_too_large() => Run(async h =>
        {
            h.Documents.Add(A, new string('x', (4 * 1024 * 1024) + 1));
            await h.Open(A);
            Assert.True(FakePage.Flag(h.Page.Last("render"), "tooLarge"));
            await h.Open(B);
            Assert.False(FakePage.Flag(h.Page.Last("render"), "tooLarge"));
        });

        [Fact]
        public void A_read_only_document_is_edited_as_a_copy_only_after_asking() => Run(async h =>
        {
            h.Documents.ReadOnly[A] = true;
            await h.Edit(A);
            (string message, string accept, string cancel) = Assert.Single(h.Ui.Questions);
            Assert.Equal("JustMd can read a.md but may not change it. You can still edit it and save your changes as a copy.\n\n" +
                         "To change the file itself, open it again with \"Open file…\".", message);
            Assert.Equal(("Edit a copy", "Cancel"), (accept, cancel));
            Assert.Equal(0, h.Page.Count("edit"));

            h.Ui.Accept = true;
            await h.Active("enterEdit");
            await h.Type("Changed");
            h.Ui.SaveTarget = new DocumentRef(New, "copy.md");
            await h.Active("save");
            Assert.Equal(new[] { "a.md" }, h.Ui.SuggestedNames);
            Assert.Equal((New, "Changed\n"), Assert.Single(h.Documents.Writes));
            Assert.Equal(new[] { "copy.md" }, h.Page.TabNames);

            await h.Type("Again");
            await h.Active("save"); // the copy can be written, so no second "save as"
            Assert.Single(h.Ui.SuggestedNames);
            Assert.Equal("Again\n", h.Documents.TextOf(New));
        });

        [Fact]
        public void A_read_only_document_opened_again_with_permission_is_saved_in_place() => Run(async h =>
        {
            h.Documents.ReadOnly[A] = true;
            h.Ui.Accept = true;
            await h.Edit(A);
            await h.Type("Changed");
            h.Documents.ReadOnly.Clear();
            await h.Open(A);
            await h.Active("save");
            Assert.Empty(h.Ui.SuggestedNames);
            Assert.Equal("Changed\n", h.Documents.TextOf(A));
        });

        [Fact]
        public void Opening_a_document_that_is_being_edited_only_shows_its_editor() => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Changed");
            await h.Open(B);
            int reads = h.Documents.Reads(A);
            h.Documents.Add(A, "Other\n");

            await h.Open(A);

            Assert.Equal(reads, h.Documents.Reads(A));
            Assert.Equal(h.Page.TabId(0), FakePage.Number(h.Page.Last("edit"), "tabId"));
            Assert.Equal("Changed", h.Page.Editors[h.Page.ActiveTabId].Markdown);
            AssertEditing(h, 0, editing: true, dirty: true);
        });

        // ---------- new file ----------

        [Fact]
        public void A_new_file_starts_in_the_editor_and_disappears_when_discarded() => Run(async h =>
        {
            await h.Edit(null);
            JsonElement tab = h.Page.Tab(0);
            Assert.Equal("Untitled 1", FakePage.Text(tab, "name"));
            Assert.Equal(string.Empty, FakePage.Text(tab, "path"));
            Assert.True(FakePage.Flag(tab, "untitled"));
            Assert.True(FakePage.Flag(h.Page.Last("edit"), "untitled"));
            Assert.False(h.Page.Last("edit").TryGetProperty("filePath", out _));

            await h.Type("Text", report: false); // the page's report comes too late
            h.Ui.Choices.Enqueue(ThreeWayChoice.No);
            await h.Active("exitEdit");

            Assert.Equal(("Save changes to Untitled 1?", "Save", "Discard", "Cancel"), Assert.Single(h.Ui.ThreeWayQuestions));
            Assert.Equal("welcome", h.Page.Types.Last());
            Assert.Empty(h.Page.TabNames);
            Assert.Empty(h.Drafts.LoadAll());
        });

        [Fact]
        public void An_empty_new_file_can_be_viewed_and_edited_again() => Run(async h =>
        {
            await h.Edit(null);
            await h.Active("exitEdit");
            Assert.Equal("render", h.Page.Types.Last());
            Assert.Equal("Untitled 1", FakePage.Text(h.Page.Last("render"), "fileName"));
            await h.Controller.OnForegroundAsync();
            await h.Active("enterEdit");
            Assert.Equal("edit", h.Page.Types.Last());
            await h.Send("{\"type\":\"newFile\"}");
            Assert.Equal(new[] { "Untitled 1", "Untitled 2" }, h.Page.TabNames);
            Assert.Empty(h.Controller.Settings.Session.Tabs);
        });

        // ---------- closing ----------

        [Theory]
        [InlineData(ThreeWayChoice.Yes)]
        [InlineData(ThreeWayChoice.No)]
        [InlineData(ThreeWayChoice.Cancel)]
        public void Closing_a_changed_tab_does_what_the_user_answers(ThreeWayChoice answer) => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Changed");
            h.Ui.Choices.Enqueue(answer);

            await h.Active("closeTab");

            Assert.Single(h.Ui.ThreeWayQuestions);
            Assert.Equal(answer == ThreeWayChoice.Yes ? "Changed\n" : "Alpha\n", h.Documents.TextOf(A));
            Assert.Equal(answer == ThreeWayChoice.Cancel ? 1 : 0, h.Page.TabNames.Length);
            Assert.Equal(answer == ThreeWayChoice.Cancel, h.Page.Editors.Count == 1);
            Assert.Empty(h.Drafts.LoadAll());
        });

        [Fact]
        public void A_failed_save_keeps_the_tab_that_was_being_closed() => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Changed");
            h.Documents.WriteError = new IOException("Full.");
            h.Ui.Choices.Enqueue(ThreeWayChoice.Yes);
            await h.Active("closeTab");
            AssertEditing(h, 0, editing: true, dirty: true);
        });

        [Fact]
        public void A_page_that_does_not_answer_leaves_the_last_report_standing() => Run(async h =>
        {
            h.Controller.ContentTimeout = TimeSpan.FromMilliseconds(20);
            await h.Edit(A);
            h.Page.Answer = PageAnswer.None;
            await h.Active("closeTab");
            Assert.Empty(h.Ui.ThreeWayQuestions);
            Assert.Empty(h.Page.TabNames);
        });

        [Fact]
        public void A_page_that_cannot_hand_over_the_text_counts_as_changed() => Run(async h =>
        {
            await h.Edit(A);
            h.Page.Answer = PageAnswer.Failed;
            await h.Active("closeTab");
            Assert.Single(h.Ui.ThreeWayQuestions);
            AssertEditing(h, 0, editing: true, dirty: true);
        });

        [Fact]
        public void A_second_flow_is_dropped_while_one_is_open() => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Changed");
            h.Ui.DuringQuestion = async () =>
            {
                await h.Active("save");
                await h.Active("exitEdit");
                await h.Active("closeTab");
            };

            await h.Active("exitEdit");

            Assert.Single(h.Ui.ThreeWayQuestions);
            Assert.Empty(h.Documents.Writes);
            h.Ui.DuringQuestion = null;
            await h.Active("save");
            Assert.Single(h.Documents.Writes);
        });

        // ---------- saving ----------

        [Fact]
        public void Saving_writes_the_text_and_keeps_what_the_editor_never_sees() => Run(async h =>
        {
            byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("---\r\nx: 1\r\n---\r\n\r\nAlpha\r\n")).ToArray();
            h.Documents.Add(A, bytes);
            await h.Edit(A);
            await h.Type("Changed");
            AssertEditing(h, 0, editing: true, dirty: true);

            await h.Active("save");

            Assert.Equal("\uFEFF---\r\nx: 1\r\n---\r\n\r\nChanged\r\n", h.Documents.TextOf(A));
            Assert.Equal(new[] { false }, h.Page.Peeks);
            Assert.Equal(FakePage.Number(h.Page.Last("edit"), "revision"), FakePage.Number(h.Page.Last("saved"), "revision"));
            AssertEditing(h, 0, editing: true);
            Assert.Empty(h.Ui.Alerts);
            Assert.Empty(h.Ui.ThreeWayQuestions);

            await h.Active("exitEdit");
            Assert.Contains("Changed", FakePage.Text(h.Page.Last("render"), "html"));
        });

        [Theory]
        [InlineData(ThreeWayChoice.Yes)]
        [InlineData(ThreeWayChoice.No)]
        [InlineData(ThreeWayChoice.Cancel)]
        public void Saving_over_a_document_that_changed_asks_first(ThreeWayChoice answer) => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Mine");
            h.Documents.Add(A, "Theirs\n");
            h.Ui.Choices.Enqueue(answer);
            h.Ui.SaveTarget = new DocumentRef(New, "new.md");

            await h.Active("save");

            Assert.Equal(("a.md changed on disk after you started editing.\n\nOverwrite the newer file on disk?", "Overwrite", "Save as…", "Cancel"),
                Assert.Single(h.Ui.ThreeWayQuestions));
            Assert.Equal(answer == ThreeWayChoice.Yes ? "Mine\n" : "Theirs\n", h.Documents.TextOf(A));
            Assert.Equal(answer == ThreeWayChoice.No ? "new.md" : "a.md", h.Page.TabNames[0]);
            AssertEditing(h, 0, editing: true, dirty: answer == ThreeWayChoice.Cancel);
        });

        [Fact]
        public void A_document_that_is_gone_has_nothing_newer_but_an_unreadable_one_may() => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Mine");
            h.Documents.Fail(A, new IOException("Offline."));
            await h.Active("save");
            Assert.Single(h.Ui.ThreeWayQuestions);
            Assert.Empty(h.Documents.Writes);

            h.Documents.Remove(A);
            await h.Active("save");
            Assert.Single(h.Ui.ThreeWayQuestions);
            Assert.Equal((A, "Mine\n"), Assert.Single(h.Documents.Writes));
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Text_the_encoding_cannot_store_is_saved_as_utf8_only_after_asking(bool accept) => Run(async h =>
        {
            byte[] legacy = { (byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n' };
            h.Documents.Add(A, legacy);
            await h.Edit(A);
            await h.Type("漢字");
            h.Ui.Accept = accept;

            await h.Active("save");

            (string message, string yes, string cancel) = Assert.Single(h.Ui.Questions);
            Assert.StartsWith("Save a.md as UTF-8?\n\nIt uses the ", message);
            Assert.Equal(("Save as UTF-8", "Cancel"), (yes, cancel));
            Assert.Equal(accept ? new[] { (A, "漢字\n") } : Array.Empty<(string, string)>(), h.Documents.Writes);
            AssertEditing(h, 0, editing: true, dirty: !accept);
        });

        public static TheoryData<Exception, string> WriteErrors => new()
        {
            { new IOException("Full."), "a.md was not saved. Your changes are still in the editor.\n\nFull." },
            { new FileNotFoundException("Gone."), "a.md was not saved. Your changes are still in the editor.\n\nGone." },
            { new UnauthorizedAccessException("x"), "a.md was not saved: JustMd may not change this file. Your changes are still in the editor." },
        };

        [Theory]
        [MemberData(nameof(WriteErrors), DisableDiscoveryEnumeration = true)]
        public void A_failed_write_is_reported_and_keeps_the_edits(Exception error, string expected) => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Changed");
            h.Documents.WriteError = error;
            await h.Active("save");
            Assert.Equal(new[] { expected }, h.Ui.Alerts);
            Assert.Equal(0, h.Page.Count("saved"));
            Assert.Empty(h.Ui.SuggestedNames);
            AssertEditing(h, 0, editing: true, dirty: true);
            Assert.Equal("Changed", Assert.Single(h.Drafts.LoadAll()).Markdown);
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_document_that_reads_back_differently_was_not_saved(bool longer) => Run(async h =>
        {
            await h.Edit(A); // not changed: the damage alone must keep the user from losing the text
            h.Documents.Garble = longer ? b => b.Concat(new byte[] { 65, 66, 67 }).ToArray() : b => b.Take(2).ToArray();
            await h.Active("save");
            Assert.Equal(new[] { "a.md may not have been saved completely. Your changes are still in the editor. Try \"Save as\" to keep a copy." }, h.Ui.Alerts);
            Assert.Equal(0, h.Page.Count("saved"));
            AssertEditing(h, 0, editing: true, dirty: true);
            Assert.Equal("Alpha", Assert.Single(h.Drafts.LoadAll()).Markdown);

            await h.Controller.OnForegroundAsync(); // must not take the damaged text over
            Assert.Equal("Alpha", h.Page.Editors[h.Page.ActiveTabId].Markdown);
        });

        [Fact]
        public void A_save_that_cannot_be_read_back_is_accepted() => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Changed");
            h.Documents.AfterWrite = key => h.Documents.Fail(key, new IOException("Offline."));
            await h.Active("save");
            Assert.Empty(h.Ui.Alerts);
            Assert.Equal(1, h.Page.Count("saved"));
        });

        [Theory]
        [InlineData(PageAnswer.TooLarge, "a.md is too large to save: the editor holds more than 8 million characters. " +
                                         "Remove some content and try again. Your changes are still in the editor.")]
        [InlineData(PageAnswer.Failed, "The editor did not hand over the document, so a.md was not saved. Your changes are still in the editor.")]
        [InlineData(PageAnswer.None, "The editor did not hand over the document, so a.md was not saved. Your changes are still in the editor.")]
        public void Without_the_text_nothing_is_written(PageAnswer answer, string expected) => Run(async h =>
        {
            h.Controller.ContentTimeout = TimeSpan.FromMilliseconds(answer == PageAnswer.None ? 20 : 5000);
            await h.Edit(A);
            await h.Type("Changed");
            h.Page.Answer = answer;
            await h.Active("save");
            Assert.Equal(new[] { expected }, h.Ui.Alerts);
            Assert.Empty(h.Documents.Writes);
            Assert.Empty(h.Drafts.LoadAll());
        });

        // ---------- save as ----------

        [Fact]
        public void The_first_save_of_a_new_file_names_it() => Run(async h =>
        {
            await h.Edit(null);
            await h.Type("Text");
            h.Ui.SaveTarget = new DocumentRef(New, "Notes.md");
            h.Documents.Locations[New] = "Documents";

            await h.Active("save");

            Assert.Equal(new[] { "Untitled 1.md" }, h.Ui.SuggestedNames);
            Assert.Equal((New, "Text\n"), Assert.Single(h.Documents.Writes));
            Assert.Equal("Notes.md", FakePage.Text(h.Page.Last("documentRenamed"), "fileName"));
            Assert.Equal("Documents", FakePage.Text(h.Page.Tab(0), "path"));
            Assert.False(FakePage.Flag(h.Page.Tab(0), "untitled"));
            Assert.Equal(new[] { New }, h.Controller.Settings.RecentFiles);
            Assert.Equal(New, Assert.Single(h.Controller.Settings.Session.Tabs).Path);
            Assert.Empty(h.Documents.Released);
            Assert.True(Array.LastIndexOf(h.Page.Types, "documentRenamed") < Array.LastIndexOf(h.Page.Types, "saved"));
        });

        [Fact]
        public void A_cancelled_save_as_changes_nothing() => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Changed");
            await h.Active("saveAs");
            Assert.Equal(new[] { "a.md" }, h.Ui.SuggestedNames);
            Assert.Empty(h.Documents.Writes);
            Assert.Empty(h.Documents.Released);
            AssertEditing(h, 0, editing: true, dirty: true);
        });

        [Fact]
        public void A_failed_save_as_keeps_the_old_document_and_gives_the_new_one_back() => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Changed");
            h.Ui.SaveTarget = new DocumentRef(New, "new.md");
            h.Documents.WriteError = new IOException("Full.");
            await h.Active("saveAs");
            Assert.Equal(new[] { "a.md" }, h.Page.TabNames);
            Assert.Equal(new[] { New }, h.Documents.Released);
            Assert.Equal(A, Assert.Single(h.Drafts.LoadAll()).Key);
            AssertEditing(h, 0, editing: true, dirty: true);
        });

        [Fact]
        public void An_unusable_target_is_refused() => Run(async h =>
        {
            await h.Edit(A);
            h.Ui.SaveTarget = new DocumentRef("content://", "x.md");
            await h.Active("saveAs");
            Assert.Equal(new[] { "That file name is not valid. Your changes are still in the editor." }, h.Ui.Alerts);
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void The_old_permission_goes_once_nothing_refers_to_the_old_document(bool stillRecent) => Run(async h =>
        {
            await h.Edit(A);
            if (!stillRecent)
            {
                await h.Recent("removeRecent", 0);
            }

            h.Ui.SaveTarget = new DocumentRef(New, "new.md");
            await h.Active("saveAs");
            Assert.Equal(stillRecent ? Array.Empty<string>() : new[] { A }, h.Documents.Released);
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Saving_over_a_document_open_in_another_tab_closes_that_tab(bool accept) => Run(async h =>
        {
            await h.Edit(B);
            await h.Type("Unsaved", report: false);
            await h.Edit(A);
            await h.Type("Mine");
            h.Ui.SaveTarget = new DocumentRef(B, "b.md");
            h.Ui.Accept = accept;

            await h.Active("saveAs");

            Assert.Equal(("b.md is open in another tab with unsaved changes. Saving here closes that tab and discards them.\n\nContinue?", "Continue", "Cancel"),
                Assert.Single(h.Ui.Questions));
            Assert.Equal(accept ? new[] { "b.md" } : new[] { "b.md", "a.md" }, h.Page.TabNames);
            Assert.Equal(accept ? "Mine\n" : "Beta\n", h.Documents.TextOf(B));
            Assert.Equal(accept ? new[] { true, false } : new[] { true }, h.Page.Peeks);
            Assert.Equal(accept ? 1 : 2, h.Page.Editors.Count);
            Assert.Empty(h.Documents.Released);
        });

        // ---------- back and foreground ----------

        [Fact]
        public void Back_goes_to_the_page_only_while_editing() => Run(async h =>
        {
            Assert.False(h.Controller.OnBackPressed());
            await h.Open(A);
            Assert.False(h.Controller.OnBackPressed());
            await h.Active("enterEdit");
            Assert.True(h.Controller.OnBackPressed());
            Assert.Equal("{\"type\":\"back\"}", h.Page.Messages.Last().GetRawText());
            h.LosePage();
            Assert.False(h.Controller.OnBackPressed());
        });

        [Fact]
        public void Back_goes_to_the_page_while_an_overlay_is_open() => Run(async h =>
        {
            await h.Open(A);
            await h.Send("{\"type\":\"overlay\",\"open\":true}");
            Assert.True(h.Controller.OnBackPressed());
            Assert.Equal("{\"type\":\"back\"}", h.Page.Messages.Last().GetRawText());

            await h.Send("{\"type\":\"overlay\",\"open\":false}");
            Assert.False(h.Controller.OnBackPressed());
            Assert.Equal(1, h.Page.Count("back"));

            await h.Active("enterEdit");
            Assert.True(h.Controller.OnBackPressed());
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)] // the page reloaded without the platform noticing
        public void A_new_page_has_no_overlay(bool lost) => Run(async h =>
        {
            await h.Open(A);
            await h.Send("{\"type\":\"overlay\",\"open\":true}");
            if (lost)
            {
                h.LosePage();
                Assert.False(h.Controller.OnBackPressed());
            }

            await h.Ready();

            Assert.False(h.Controller.OnBackPressed());
            Assert.Equal(0, h.Page.Count("back"));
        });

        [Fact]
        public void Saving_under_another_name_moves_the_open_mark() => Run(async h =>
        {
            await h.Edit(A);
            h.Ui.SaveTarget = new DocumentRef(New, "Notes.md");

            await h.Active("saveAs");

            Assert.Equal(new[] { New, A }, h.Controller.Settings.RecentFiles);
            Assert.Equal(new[] { true, false }, h.Page.RecentOpen);
        });

        [Fact]
        public void Coming_back_refreshes_a_viewed_document_only_if_it_changed() => Run(async h =>
        {
            await h.Open(A);
            await h.Controller.OnForegroundAsync();
            Assert.Equal(1, h.Page.Count("render"));

            h.Documents.Add(A, "New text");
            await h.Controller.OnForegroundAsync();
            Assert.Equal(2, h.Page.Count("render"));
            Assert.True(FakePage.Flag(h.Page.Last("render"), "preserveScroll"));
            Assert.Contains("New text", FakePage.Text(h.Page.Last("render"), "html"));

            h.Documents.Fail(A, new IOException("Offline."));
            await h.Controller.OnForegroundAsync();
            Assert.Equal(0, h.Page.Count("error"));
        });

        [Fact]
        public void Coming_back_before_the_page_is_ready_does_nothing() => MainThread.Run(async () =>
        {
            using var h = new ViewerHarness();
            h.Documents.Add(A, "x");
            await h.Open(A);
            await h.Controller.OnForegroundAsync();
            Assert.Equal(0, h.Documents.Reads(A));
        });

        [Fact]
        public void Coming_back_takes_a_changed_document_into_a_clean_editor() => Run(async h =>
        {
            await h.Edit(A);
            await h.Controller.OnForegroundAsync();
            Assert.Equal(1, h.Page.Count("edit"));

            h.Documents.Add(A, "Theirs\n");
            await h.Controller.OnForegroundAsync();
            Assert.Equal("Theirs", h.Page.Editors[h.Page.ActiveTabId].Markdown);
            Assert.Equal(0, h.Page.Count("externalChange"));
            Assert.All(h.Page.Peeks, Assert.True);
        });

        [Fact]
        public void Coming_back_warns_once_about_a_document_that_changed_under_unsaved_edits() => Run(async h =>
        {
            await h.Edit(A);
            await h.Type("Mine", report: false);
            h.Documents.Add(A, "Theirs\n");
            await h.Controller.OnForegroundAsync();
            await h.Controller.OnForegroundAsync();
            Assert.Equal(1, h.Page.Count("externalChange"));
            Assert.Equal("Mine", h.Page.Editors[h.Page.ActiveTabId].Markdown);

            h.Documents.Fail(A, new IOException("Offline."));
            await h.Active("reloadFromDisk");
            Assert.Equal(new[] { "a.md could not be reloaded. Your changes are still in the editor.\n\nOffline." }, h.Ui.Alerts);

            h.Documents.Add(A, "Theirs\n");
            await h.Active("reloadFromDisk");
            Assert.Equal("Theirs", h.Page.Editors[h.Page.ActiveTabId].Markdown);
            AssertEditing(h, 0, editing: true);
        });

        [Fact]
        public void A_document_read_before_a_save_never_replaces_the_saved_text() => Run(async h =>
        {
            using var gate = new ManualResetEventSlim();
            await h.Edit(A);
            await h.Type("Mine");
            int reads = h.Documents.Reads(A);
            h.Documents.AddBlocked(A, "Alpha\n", gate);
            Task foreground = h.Controller.OnForegroundAsync();
            while (h.Documents.Reads(A) == reads)
            {
                await Task.Delay(1);
            }

            h.Documents.Add(A, "Alpha\n");
            await h.Active("save");
            gate.Set();
            await foreground;

            Assert.Equal("Mine", h.Page.Editors[h.Page.ActiveTabId].Markdown);
            Assert.Equal(1, h.Page.Count("edit"));
            AssertEditing(h, 0, editing: true);
        });
    }
}
