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
    public class ViewerPlainTextTests
    {
        private const string Text = "content://docs/document/primary%3ANotes%2Ft.txt";
        private const string Md = "content://docs/document/primary%3ANotes%2Fa.md";
        private const string NewText = "content://docs/document/primary%3ANotes%2Fnew.txt";
        private const string NewMd = "content://docs/document/primary%3ANotes%2Fnew.md";
        private const string Opaque = "content://docs/document/msf%3A42";

        private static void Run(Func<ViewerHarness, Task> test) => MainThread.Run(async () =>
        {
            using var h = new ViewerHarness();
            h.Documents.Add(Text, "# a\n\n**b** <i>\n");
            h.Documents.Add(Md, "# Title\n\n- **one**\n- two\n");
            await test(h);
        });

        private static Task SaveAs(ViewerHarness h, string format) =>
            h.Send($"{{\"type\":\"saveAs\",\"tabId\":{h.Page.ActiveTabId},\"format\":\"{format}\"}}");

        private static bool IsPlain(JsonElement message) => FakePage.Flag(message, "plain");

        // ---------- showing ----------

        [Fact]
        public void A_text_file_is_shown_as_written() => Run(async h =>
        {
            await h.Ready();
            await h.Open(Text);

            JsonElement render = h.Page.Last("render");
            Assert.True(IsPlain(render));
            Assert.Equal(
                "<div class=\"plain-text\"><p dir=\"auto\"># a</p><p dir=\"auto\"><br></p><p dir=\"auto\">**b** &lt;i&gt;</p></div>",
                FakePage.Text(render, "html"));
            Assert.True(IsPlain(h.Page.Tab(0)));

            await h.Open(Md);
            Assert.False(h.Page.Last("render").TryGetProperty("plain", out _));
            Assert.False(h.Page.Tab(1).TryGetProperty("plain", out _));
        });

        [Theory]
        [InlineData("notes.txt", true)]
        [InlineData("notes.md", false)]
        public void A_late_name_shows_the_document_in_its_kind(string name, bool isPlain) => Run(async h =>
        {
            h.Documents.Add(Opaque, "# x\n");
            h.Documents.Names[Opaque] = name;
            await h.Ready();
            await h.Open(Opaque);

            Assert.Equal(isPlain, IsPlain(h.Page.Last("render")));
            Assert.Equal(isPlain, IsPlain(h.Page.Tab(0)));
            Assert.Equal(isPlain, FakePage.Text(h.Page.Last("render"), "html").Contains("# x"));
            Assert.Equal(isPlain ? 2 : 1, h.Documents.Reads(Opaque));
        });

        [Fact]
        public void A_late_name_reaches_a_tab_in_the_background_when_it_is_shown() => Run(async h =>
        {
            h.Documents.Add(Opaque, "# x\n");
            h.Documents.Names[Opaque] = "notes.txt";
            h.Documents.NameGate = new ManualResetEventSlim();
            await h.Ready();
            Task first = h.Open(Opaque);
            while (h.Page.Count("render") == 0)
            {
                await Task.Delay(1);
            }

            Task second = h.Open(Md);
            h.Documents.NameGate.Set();
            await Task.WhenAll(first, second);
            await h.Tab("activateTab", 0);

            Assert.True(IsPlain(h.Page.Last("render")));
        });

        [Fact]
        public void A_late_name_does_not_change_an_open_editor() => Run(async h =>
        {
            h.Documents.Add(Opaque, "# x\n");
            h.Documents.Names[Opaque] = "notes.txt";
            h.Documents.NameGate = new ManualResetEventSlim();
            await h.Ready();
            Task open = h.Open(Opaque);
            await h.Active("enterEdit");
            h.Documents.NameGate.Set();
            await open;

            Assert.Equal(new[] { "notes.txt" }, h.Page.TabNames);
            Assert.False(IsPlain(h.Page.Tab(0)));
            Assert.Equal(1, h.Page.Count("edit"));

            await h.Active("exitEdit");
            Assert.True(IsPlain(h.Page.Last("render")));
        });

        // ---------- editing ----------

        [Fact]
        public void A_text_file_is_saved_exactly_as_typed() => Run(async h =>
        {
            byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("\r\n---\r\nx\r\n---\r\n\r\n")).ToArray();
            h.Documents.Add(Text, bytes);
            await h.Ready();
            await h.Edit(Text);

            JsonElement edit = h.Page.Last("edit");
            Assert.True(IsPlain(edit));
            Assert.Equal("\n---\nx\n---\n", FakePage.Text(edit, "markdown"));
            Assert.False(edit.TryGetProperty("rtl", out _));
            Assert.True(IsPlain(h.Page.Tab(0)));
            await h.Active("save");
            Assert.Equal(Encoding.UTF8.GetString(bytes), h.Documents.TextOf(Text));

            await h.Type("\n  # a  \n\nb\n\n");
            await h.Active("save");

            Assert.Equal("\uFEFF\r\n  # a  \r\n\r\nb\r\n\r\n\r\n", h.Documents.TextOf(Text));
            Assert.False(FakePage.Flag(h.Page.Tab(0), "dirty"));
            Assert.Equal(1, h.Page.Count("edit"));
            await h.Active("exitEdit");
            Assert.Empty(h.Ui.ThreeWayQuestions);
            Assert.True(IsPlain(h.Page.Last("render")));
        });

        [Fact]
        public void A_blank_line_typed_at_the_end_counts_as_a_change() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(Text);
            await h.Type("# a\n\n**b** <i>\n", report: false);
            await h.Active("exitEdit");
            Assert.Single(h.Ui.ThreeWayQuestions);
        });

        [Fact]
        public void Text_reloaded_from_disk_stays_text() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(Text);
            h.Documents.Add(Text, "\n\n# new\n\n");
            await h.Controller.OnForegroundAsync();
            Assert.True(IsPlain(h.Page.Last("edit")));
            Assert.Equal("\n\n# new\n", FakePage.Text(h.Page.Last("edit"), "markdown"));

            h.Documents.Add(Text, "\n**x**\n");
            await h.Active("reloadFromDisk");
            Assert.Equal("\n**x**", FakePage.Text(h.Page.Last("edit"), "markdown"));
        });

        [Fact]
        public void A_new_text_file_is_a_text_document_from_the_start() => Run(async h =>
        {
            await h.Ready();
            await h.Send("{\"type\":\"newFile\",\"format\":\"txt\"}");
            Assert.True(IsPlain(h.Page.Last("edit")));
            Assert.True(FakePage.Flag(h.Page.Last("edit"), "untitled"));
            Assert.True(IsPlain(h.Page.Tab(0)));

            await h.Active("exitEdit");
            Assert.True(IsPlain(h.Page.Last("render")));
            await h.Active("enterEdit");
            await h.Type("a\n\n");
            h.Ui.SaveTarget = new DocumentRef(NewText, "Notes.txt");
            await h.Active("save");

            Assert.Equal(new[] { "Untitled 1.txt" }, h.Ui.SuggestedNames);
            Assert.Equal(new[] { true }, h.Ui.PlainTargets);
            Assert.Equal((NewText, "a\n\n\n"), Assert.Single(h.Documents.Writes));
            Assert.Equal(2, h.Page.Count("edit"));
        });

        [Theory]
        [InlineData("")]
        [InlineData(",\"format\":\"md\"")]
        [InlineData(",\"format\":\"doc\"")]
        public void Any_other_new_file_is_markdown(string format) => Run(async h =>
        {
            await h.Ready();
            await h.Send("{\"type\":\"newFile\"" + format + "}");
            Assert.False(h.Page.Last("edit").TryGetProperty("plain", out _));
            await h.Active("save");
            Assert.Equal(new[] { "Untitled 1.md" }, h.Ui.SuggestedNames);
            Assert.Equal(new[] { false }, h.Ui.PlainTargets);
        });

        // ---------- save as ----------

        [Fact]
        public void Markdown_saved_as_text_loses_its_signs_and_gets_a_new_editor() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(Md);
            int revision = FakePage.Number(h.Page.Last("edit"), "revision");
            await h.Type("# Changed\n\n- **one**\n- two");
            h.Ui.SaveTarget = new DocumentRef(NewText, "a.txt");

            await SaveAs(h, "txt");

            Assert.Equal(new[] { "a.txt" }, h.Ui.SuggestedNames);
            Assert.Equal(new[] { true }, h.Ui.PlainTargets);
            Assert.Equal((NewText, "Changed\n\n- one\n- two\n"), Assert.Single(h.Documents.Writes));
            Assert.Equal("# Title\n\n- **one**\n- two\n", h.Documents.TextOf(Md));

            int edited = Array.LastIndexOf(h.Page.Types, "edit");
            Assert.Equal(new[] { "tabs", "edit", "saved" }, h.Page.Types.Skip(edited - 1).Take(3));
            JsonElement edit = h.Page.Last("edit");
            Assert.True(IsPlain(edit));
            Assert.Equal("Changed\n\n- one\n- two", FakePage.Text(edit, "markdown"));
            Assert.Equal("a.txt", FakePage.Text(edit, "fileName"));
            Assert.False(edit.TryGetProperty("draft", out _));
            Assert.True(FakePage.Number(edit, "revision") > revision);
            Assert.Equal(FakePage.Number(edit, "revision"), FakePage.Number(h.Page.Last("saved"), "revision"));
            Assert.True(IsPlain(h.Page.Tab(0)));
            Assert.False(FakePage.Flag(h.Page.Tab(0), "dirty"));
            Assert.Empty(h.Drafts.LoadAll());

            await h.Type("**x**");
            await h.Active("save"); // in place, and not seen as changed on disk
            Assert.Equal("**x**\n", h.Documents.TextOf(NewText));
            Assert.Empty(h.Ui.ThreeWayQuestions);
        });

        [Fact]
        public void Text_saved_as_markdown_keeps_its_lines_apart() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(Text);
            await h.Type("# T\na\nb");
            h.Ui.SaveTarget = new DocumentRef(NewMd, "t.md");

            await SaveAs(h, "md");

            Assert.Equal(new[] { "t.md" }, h.Ui.SuggestedNames);
            Assert.Equal(new[] { false }, h.Ui.PlainTargets);
            Assert.Equal((NewMd, "# T  \na  \nb\n"), Assert.Single(h.Documents.Writes));
            int edited = Array.LastIndexOf(h.Page.Types, "edit");
            Assert.Equal(new[] { "tabs", "edit", "saved" }, h.Page.Types.Skip(edited - 1).Take(3));
            Assert.False(IsPlain(h.Page.Last("edit")));
            Assert.Equal("# T  \na  \nb", FakePage.Text(h.Page.Last("edit"), "markdown"));
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Without_a_new_file_the_editor_stays_as_it_was(bool cancelled) => Run(async h =>
        {
            await h.Ready();
            await h.Edit(Md);
            await h.Type("**mine**");
            if (!cancelled)
            {
                h.Ui.SaveTarget = new DocumentRef(NewText, "a.txt");
                h.Documents.WriteError = new IOException("Full.");
            }

            await SaveAs(h, "txt");

            Assert.Equal(1, h.Page.Count("edit"));
            Assert.Equal(0, h.Page.Count("saved"));
            Assert.Equal("**mine**", h.Page.Editors[h.Page.ActiveTabId].Markdown);
            Assert.Equal(new[] { "a.md" }, h.Page.TabNames);
            Assert.False(IsPlain(h.Page.Tab(0)));
            Assert.True(FakePage.Flag(h.Page.Tab(0), "dirty"));
            Assert.Equal(cancelled ? 0 : 1, h.Drafts.LoadAll().Count(d => d is { Markdown: "**mine**", Plain: false }));

            h.Documents.WriteError = null;
            await h.Active("save");
            Assert.Equal("**mine**\n", h.Documents.TextOf(Md));
        });

        [Theory]
        [InlineData("txt", false)]
        [InlineData("md", true)]
        public void The_same_kind_keeps_the_editor(string format, bool isMarkdown) => Run(async h =>
        {
            await h.Ready();
            await h.Edit(isMarkdown ? Md : Text);
            await h.Type("**x**");
            h.Ui.SaveTarget = new DocumentRef(isMarkdown ? NewMd : NewText, null);
            await SaveAs(h, format);
            Assert.Equal(1, h.Page.Count("edit"));
            Assert.Equal(1, h.Page.Count("saved"));
            Assert.Equal(new[] { false }, h.Page.Peeks);
            Assert.Equal("**x**\n", Assert.Single(h.Documents.Writes).Text);
        });

        [Theory]
        [InlineData("txt", "x\n")] // the chosen kind is what gets written
        [InlineData("md", "**x**\n")]
        public void Afterwards_the_kind_follows_the_name_of_the_file(string format, string written) => Run(async h =>
        {
            await h.Ready();
            await h.Edit(Md);
            await h.Type("**x**");
            h.Ui.SaveTarget = new DocumentRef(Opaque, format == "txt" ? "a.md" : "a.txt");

            await SaveAs(h, format);

            Assert.Equal(written, h.Documents.TextOf(Opaque));
            Assert.Equal(format == "md", IsPlain(h.Page.Tab(0)));
            Assert.Equal(format == "md", IsPlain(h.Page.Last("edit")));
            Assert.Equal(written.TrimEnd('\n'), FakePage.Text(h.Page.Last("edit"), "markdown"));
            await h.Active("exitEdit");
            Assert.Empty(h.Ui.ThreeWayQuestions);
        });

        [Fact]
        public void What_was_typed_during_the_write_is_in_the_new_editor_unsaved() => Run(async h =>
        {
            await h.Ready();
            await h.Edit(Md);
            await h.Type("**one**");
            h.Ui.SaveTarget = new DocumentRef(NewText, "a.txt");
            FakeEditor editor = h.Page.Editors[h.Page.ActiveTabId];
            h.Documents.AfterWrite = _ => editor.Markdown = "**one** *two*";

            await SaveAs(h, "txt");

            Assert.Equal("one\n", h.Documents.TextOf(NewText));
            JsonElement edit = h.Page.Last("edit");
            Assert.Equal(("one", "one two"), (FakePage.Text(edit, "markdown"), FakePage.Text(edit, "draft")));
            Assert.Equal(0, h.Page.Count("saved"));
            Assert.True(FakePage.Flag(h.Page.Tab(0), "dirty"));
            Draft draft = Assert.Single(h.Drafts.LoadAll());
            Assert.Equal((NewText, "one two", true), (draft.Key, draft.Markdown, draft.Plain));
        });

        // ---------- drafts ----------

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_restored_draft_opens_in_the_editor_of_its_kind(bool untitled) => Run(async h =>
        {
            await h.Ready();
            await (untitled ? h.Send("{\"type\":\"newFile\",\"format\":\"txt\"}") : h.Edit(Text));
            await h.Type("\n**x**\n");
            await h.Controller.OnBackgroundAsync();
            Assert.True(Assert.Single(h.Drafts.LoadAll()).Plain);

            h.Restart();
            await h.Ready();

            Assert.True(IsPlain(h.Page.Messages.First(m => FakePage.Text(m, "type") == "tabs").GetProperty("tabs")[0]));
            JsonElement edit = h.Page.Last("edit");
            Assert.True(IsPlain(edit));
            Assert.Equal("\n**x**\n", FakePage.Text(edit, "draft"));
            Assert.Equal(untitled ? string.Empty : "# a\n\n**b** <i>", FakePage.Text(edit, "markdown"));
            h.Ui.SaveTarget = new DocumentRef(NewText, "new.txt");
            await h.Active("save");
            Assert.Equal("\n**x**\n\n", Assert.Single(h.Documents.Writes).Text);
        });
    }
}
