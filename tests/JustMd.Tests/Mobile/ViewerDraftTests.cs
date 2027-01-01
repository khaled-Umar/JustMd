using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using JustMd.Core.Settings;
using JustMd.Mobile.Core;

namespace JustMd.Tests.Mobile
{
    public class ViewerDraftTests
    {
        private const string A = "content://docs/document/primary%3ANotes%2Fa.md";
        private const string B = "content://docs/document/primary%3ANotes%2Fb.md";
        private const string New = "content://docs/document/primary%3ANotes%2Fnew.md";

        private static void Run(Func<ViewerHarness, Task> test) => MainThread.Run(async () =>
        {
            using var h = new ViewerHarness();
            h.Documents.Add(A, "Alpha\n");
            h.Documents.Add(B, "Beta\n");
            await test(h);
        });

        private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        private static Draft DraftOf(string? key, string markdown, string? baseText) => new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Key = key,
            Markdown = markdown,
            BaseHash = baseText == null ? null : Hash(baseText),
        };

        private static async Task EditWithDraft(ViewerHarness h, string? key = A)
        {
            await h.Ready();
            await h.Edit(key);
            await h.Type("Changed", report: false);
            await h.Controller.OnBackgroundAsync();
            Assert.Single(h.Drafts.LoadAll());
        }

        // ---------- capturing ----------

        [Fact]
        public void Going_to_the_background_stores_unsaved_text_and_the_settings() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(A);
            await h.Type("Changed", report: false);
            h.Page.Editors[h.Page.ActiveTabId].Rtl = true;
            await h.Edit(null);
            await h.Type("New text");
            await h.Edit(B);

            await h.Controller.OnBackgroundAsync();

            IReadOnlyList<Draft> drafts = h.Drafts.LoadAll();
            Assert.Equal(2, drafts.Count); // B has no changes
            Draft titled = drafts.Single(d => d.Key == A);
            Assert.Equal(("Changed", true, Hash("Alpha\n")), (titled.Markdown, titled.Rtl, titled.BaseHash));
            Draft untitled = drafts.Single(d => d.Key == null);
            Assert.Equal(("New text", null), (untitled.Markdown, untitled.BaseHash));
            Assert.All(h.Page.Peeks, Assert.True);
            Assert.Equal(2, h.Store.Load().Session.Tabs.Count);
        });

        [Fact]
        public void A_later_capture_replaces_the_draft_and_an_undone_change_removes_it() => Run(async h =>
        {
            await EditWithDraft(h);
            await h.Type("Changed again");
            await Task.WhenAll(h.Controller.OnBackgroundAsync(), h.Controller.OnBackgroundAsync());
            Assert.Equal("Changed again", Assert.Single(h.Drafts.LoadAll()).Markdown);

            await h.Type("Alpha");
            await h.ReportDirty(false);
            await h.Controller.OnBackgroundAsync();
            Assert.Empty(h.Drafts.LoadAll());
        });

        [Theory]
        [InlineData(PageAnswer.None)]
        [InlineData(PageAnswer.Failed)]
        [InlineData(PageAnswer.TooLarge)]
        public void Without_the_text_an_older_draft_stays(PageAnswer answer) => Run(async h =>
        {
            await EditWithDraft(h);
            h.Controller.ContentTimeout = TimeSpan.FromMilliseconds(answer == PageAnswer.None ? 20 : 5000);
            h.Page.Answer = answer;
            await h.Controller.OnBackgroundAsync();
            Assert.Equal("Changed", Assert.Single(h.Drafts.LoadAll()).Markdown);
        });

        [Fact]
        public void Without_a_page_only_the_settings_are_saved() => Run(async h =>
        {
            await h.Open(A);
            await h.Controller.OnBackgroundAsync();
            Assert.Single(h.Store.Load().Session.Tabs);
            Assert.Empty(h.Page.Messages);
        });

        [Fact]
        public void Capturing_works_while_a_question_is_open() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(A);
            await h.Type("Changed");
            h.Ui.DuringQuestion = h.Controller.OnBackgroundAsync;
            await h.Active("closeTab"); // cancelled
            Assert.Equal("Changed", Assert.Single(h.Drafts.LoadAll()).Markdown);
        });

        // ---------- deleting ----------

        [Fact]
        public void The_text_is_stored_before_the_document_is_written_and_dropped_after() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(A);
            await h.Type("Changed");
            var during = new List<Draft>();
            h.Documents.Writing = () => during.AddRange(h.Drafts.LoadAll());
            await h.Active("save");
            Draft draft = Assert.Single(during);
            Assert.Equal((A, "Changed", Hash("Alpha\n")), (draft.Key, draft.Markdown, draft.BaseHash));
            Assert.Empty(h.Drafts.LoadAll());
        });

        [Theory]
        [InlineData("exitEdit", ThreeWayChoice.No)]
        [InlineData("exitEdit", ThreeWayChoice.Yes)]
        [InlineData("closeTab", ThreeWayChoice.No)]
        [InlineData("closeTab", ThreeWayChoice.Yes)]
        [InlineData("reloadFromDisk", ThreeWayChoice.Cancel)]
        [InlineData("save", ThreeWayChoice.Cancel)]
        public void A_draft_goes_with_the_changes_it_holds(string command, ThreeWayChoice answer) => Run(async h =>
        {
            await EditWithDraft(h);
            h.Ui.Choices.Enqueue(answer);
            await h.Active(command);
            Assert.Empty(h.Drafts.LoadAll());
        });

        [Fact]
        public void A_draft_goes_when_disk_text_replaces_a_clean_editor() => Run(async h =>
        {
            await EditWithDraft(h);
            await h.Type("Alpha");
            await h.ReportDirty(false);
            h.Documents.Add(A, "Theirs\n");
            await h.Controller.OnForegroundAsync();
            Assert.Empty(h.Drafts.LoadAll());
        });

        [Fact]
        public void The_draft_of_a_tab_replaced_by_save_as_goes() => Run(async h =>
        {
            await EditWithDraft(h);
            await h.Edit(B);
            h.Ui.SaveTarget = new DocumentRef(A, "a.md");
            h.Ui.Accept = true;
            await h.Active("saveAs");
            Assert.Empty(h.Drafts.LoadAll());
            Assert.Equal("Beta\n", h.Documents.TextOf(A));
        });

        // ---------- restoring at start ----------

        [Fact]
        public void Unsaved_text_survives_the_app_being_killed() => Run(async h =>
        {
            await EditWithDraft(h);
            h.Restart();
            int reads = h.Documents.Reads(A);
            _ = h.Controller;
            Assert.Equal(reads, h.Documents.Reads(A));

            await h.Ready();

            JsonElement edit = h.Page.Last("edit");
            Assert.Equal("Alpha", FakePage.Text(edit, "markdown"));
            Assert.Equal("Changed", FakePage.Text(edit, "draft"));
            Assert.True(FakePage.Flag(h.Page.Tab(0), "editing"));
            Assert.True(FakePage.Flag(h.Page.Tab(0), "dirty"));
            Assert.Equal(0, h.Page.Count("externalChange"));
            Assert.Equal(0, h.Page.Count("render"));
            Assert.Empty(h.Ui.Alerts);
            Assert.Single(h.Drafts.LoadAll());

            await h.Active("save");
            Assert.Equal("Changed\n", h.Documents.TextOf(A));
            Assert.Empty(h.Ui.ThreeWayQuestions);
            Assert.Empty(h.Drafts.LoadAll());
        });

        [Fact]
        public void An_untitled_draft_comes_back_in_a_new_tab() => Run(async h =>
        {
            Draft draft = DraftOf(null, string.Empty, null);
            draft.Rtl = true;
            h.Drafts.Save(draft);
            await h.Ready();
            JsonElement edit = h.Page.Last("edit");
            Assert.True(FakePage.Flag(edit, "untitled"));
            Assert.Equal(string.Empty, edit.GetProperty("draft").GetString());
            Assert.True(FakePage.Flag(edit, "draftRtl"));
            Assert.Equal(new[] { "Untitled 1" }, h.Page.TabNames);
            Assert.True(FakePage.Flag(h.Page.Tab(0), "dirty"));
        });

        [Fact]
        public void A_draft_without_its_session_tab_gets_one_and_waits_until_it_is_shown() => Run(async h =>
        {
            h.Store.Save(new AppSettings
            {
                Session = new SessionState { Tabs = new List<SessionTab> { new() { Path = B } }, ActiveIndex = 0 },
            });
            h.Drafts.Save(DraftOf(A, "Changed", "Alpha\n"));
            await h.Ready();
            Assert.Equal(new[] { "b.md", "a.md" }, h.Page.TabNames);
            Assert.Equal(h.Page.TabId(0), h.Page.ActiveTabId);
            Assert.Equal(0, h.Page.Count("edit"));
            Assert.Equal(0, h.Documents.Reads(A));

            await h.Tab("activateTab", 1);
            Assert.Equal("Changed", FakePage.Text(h.Page.Last("edit"), "draft"));
            await h.Tab("activateTab", 0);
            await h.Tab("activateTab", 1);
            Assert.False(h.Page.Last("edit").TryGetProperty("draft", out _)); // the page has it already
            Assert.Equal("Changed", h.Page.Editors[h.Page.ActiveTabId].Markdown);
        });

        [Fact]
        public void Two_drafts_of_one_document_are_both_kept() => Run(async h =>
        {
            h.Drafts.Save(DraftOf(A, "One", "Alpha\n"));
            h.Drafts.Save(DraftOf(A, "Two", "Alpha\n"));
            await h.Ready();
            Assert.Equal(new[] { "a.md", "Untitled 1" }, h.Page.TabNames);
        });

        [Fact]
        public void A_document_that_changed_since_the_draft_gets_the_banner() => Run(async h =>
        {
            h.Drafts.Save(DraftOf(A, "Changed", "Older\n"));
            await h.Ready();
            Assert.True(Array.IndexOf(h.Page.Types, "externalChange") > Array.IndexOf(h.Page.Types, "edit"));
            await h.Active("save");
            Assert.Single(h.Ui.ThreeWayQuestions);
            Assert.Empty(h.Documents.Writes);
        });

        [Fact]
        public void A_draft_whose_document_is_gone_is_shown_and_saved_as_a_copy() => Run(async h =>
        {
            const string Gone = "content://docs/document/gone.md";
            h.Drafts.Save(DraftOf(Gone, "Changed", "Older\n"));
            await h.Ready();
            Assert.Equal(new[] { "gone.md could not be read, so your unsaved changes are shown without it. Use \"Save as\" to keep them." }, h.Ui.Alerts);
            JsonElement edit = h.Page.Last("edit");
            Assert.Equal(string.Empty, FakePage.Text(edit, "markdown"));
            Assert.Equal("Changed", FakePage.Text(edit, "draft"));
            Assert.Equal(0, h.Page.Count("externalChange"));

            h.LosePage();
            await h.Ready();
            Assert.Single(h.Ui.Alerts);
            Assert.Equal("Changed", h.Page.Editors[h.Page.ActiveTabId].Markdown);

            h.Ui.SaveTarget = new DocumentRef(New, "new.md");
            await h.Active("save");
            Assert.Equal("Changed\n", h.Documents.TextOf(New));
            Assert.Empty(h.Drafts.LoadAll());
            Assert.Equal(new[] { Gone }, h.Documents.Released);
        });

        [Theory]
        [InlineData(ThreeWayChoice.Yes)]
        [InlineData(ThreeWayChoice.No)]
        public void A_restored_tab_can_be_closed_without_ever_being_shown(ThreeWayChoice answer) => Run(async h =>
        {
            h.Store.Save(new AppSettings
            {
                Session = new SessionState { Tabs = new List<SessionTab> { new() { Path = B } }, ActiveIndex = 0 },
            });
            h.Drafts.Save(DraftOf(A, "Changed", "Alpha\n"));
            await h.Ready();
            h.Ui.Choices.Enqueue(answer);
            await h.Tab("closeTab", 1);
            Assert.Equal(answer == ThreeWayChoice.Yes ? "Changed\n" : "Alpha\n", h.Documents.TextOf(A));
            Assert.Single(h.Ui.ThreeWayQuestions);
            Assert.Empty(h.Page.Peeks); // the page never had this text
            Assert.Empty(h.Drafts.LoadAll());
            Assert.Equal(new[] { "b.md" }, h.Page.TabNames);
        });

        // ---------- page restarts ----------

        [Fact]
        public void A_restarted_page_gets_the_last_draft_back() => Run(async h =>
        {
            await EditWithDraft(h);
            h.LosePage();
            await h.Controller.OnBackgroundAsync(); // nobody to ask
            await h.Ready();
            Assert.Equal("Changed", FakePage.Text(h.Page.Last("edit"), "draft"));
            Assert.True(FakePage.Flag(h.Page.Tab(0), "dirty"));
            Assert.Empty(h.Ui.Alerts);

            await h.Type("More");
            await h.Active("save");
            Assert.Equal("More\n", h.Documents.TextOf(A));
        });

        [Fact]
        public void Changes_without_a_draft_are_reported_as_lost_once() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(A);
            await h.Type("Changed");
            h.LosePage();
            Assert.Empty(h.Ui.Alerts);

            await h.Ready();
            Assert.Equal(new[] { "The viewer component restarted and unsaved changes were lost.\n\na.md" }, h.Ui.Alerts);
            Assert.Equal("Alpha", h.Page.Editors[h.Page.ActiveTabId].Markdown);
            Assert.False(FakePage.Flag(h.Page.Tab(0), "dirty"));

            await h.Ready();
            Assert.Single(h.Ui.Alerts);
        });

        [Fact]
        public void A_page_lost_during_a_save_does_not_keep_the_request_waiting() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(A);
            await h.Type("Changed");
            h.Page.Answer = PageAnswer.None;
            Task save = h.Active("save");
            while (h.Page.Count("requestContent") == 0)
            {
                await Task.Delay(1);
            }

            h.LosePage();
            await save.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Empty(h.Documents.Writes);
        });

        [Fact]
        public void A_page_that_restarts_while_the_document_is_written_shows_the_saved_text() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(A);
            await h.Type("Changed");
            using var writing = new System.Threading.SemaphoreSlim(0);
            using var gate = new System.Threading.ManualResetEventSlim();
            h.Documents.Writing = () =>
            {
                writing.Release();
                gate.Wait();
            };
            Task save = h.Active("save");
            await writing.WaitAsync();
            h.LosePage();
            gate.Set();
            await save;
            await h.Ready();
            JsonElement edit = h.Page.Last("edit");
            Assert.Equal("Changed", FakePage.Text(edit, "markdown"));
            Assert.False(edit.TryGetProperty("draft", out _));
            Assert.Empty(h.Ui.Alerts);
            Assert.Empty(h.Drafts.LoadAll());
        });
    }
}
