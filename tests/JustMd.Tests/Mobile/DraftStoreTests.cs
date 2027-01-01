using System;
using System.IO;
using System.Linq;
using JustMd.Mobile.Core;

namespace JustMd.Tests.Mobile
{
    public sealed class DraftStoreTests : IDisposable
    {
        private readonly TempDirectory _directory = new();
        private readonly DraftStore _store;

        public DraftStoreTests() => _store = new DraftStore(_directory.Combine("drafts"));

        public void Dispose() => _directory.Dispose();

        [Fact]
        public void Nothing_is_created_until_a_draft_is_saved()
        {
            Assert.Empty(_store.LoadAll());
            _store.Delete("a");
            Assert.False(Directory.Exists(_store.Directory));
        }

        [Fact]
        public void A_draft_comes_back_as_it_was_saved()
        {
            Assert.True(_store.Save(new Draft { Id = "a1", Key = "content://x/a.md", Markdown = "مرحبا\n\"q\" 😀", Rtl = true, BaseHash = "AB" }));

            Draft draft = Assert.Single(new DraftStore(_store.Directory).LoadAll());

            Assert.Equal(("a1", "content://x/a.md", "مرحبا\n\"q\" 😀", true, "AB"), (draft.Id, draft.Key, draft.Markdown, draft.Rtl, draft.BaseHash));
            Assert.Contains("مرحبا", File.ReadAllText(Path.Combine(_store.Directory, "a1.json")));
        }

        [Fact]
        public void Saving_again_replaces_and_deleting_removes()
        {
            _store.Save(new Draft { Id = "a", Markdown = "one" });
            _store.Save(new Draft { Id = "a", Markdown = "two" });
            _store.Save(new Draft { Id = "b", Markdown = string.Empty });
            Assert.Equal(new[] { string.Empty, "two" }, _store.LoadAll().Select(d => d.Markdown).Order());
            Assert.Null(_store.LoadAll()[0].Key);

            _store.Delete("a");
            _store.Delete("a");

            Assert.Equal("b", Assert.Single(_store.LoadAll()).Id);
            Assert.Single(Directory.GetFiles(_store.Directory));
        }

        [Theory]
        [InlineData("")]
        [InlineData("../a")]
        [InlineData(@"..\a")]
        [InlineData("a/b")]
        [InlineData("a.b")]
        [InlineData("C:a")]
        [InlineData("a\n")]
        [InlineData(null)]
        public void An_id_that_is_no_plain_name_is_refused(string? id)
        {
            string outside = _directory.WriteFile("a.json", "keep");
            Assert.False(_store.Save(new Draft { Id = id!, Markdown = "x" }));
            _store.Delete(id!);
            Assert.False(Directory.Exists(_store.Directory));
            Assert.True(File.Exists(outside));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{\"Id\":\"bad\",\"Mark")]
        [InlineData("null")]
        [InlineData("[]")]
        [InlineData("{\"Id\":\"bad\",\"Markdown\":null}")]
        [InlineData("{\"Id\":\"../bad\",\"Markdown\":\"x\"}")]
        public void A_damaged_file_is_skipped_and_removed(string content)
        {
            _store.Save(new Draft { Id = "good", Markdown = "x" });
            string bad = _directory.WriteFile(@"drafts/bad.json", content);
            string half = _directory.WriteFile(@"drafts/other.json.tmp", "{");

            Assert.Equal("good", Assert.Single(_store.LoadAll()).Id);

            Assert.False(File.Exists(bad));
            Assert.False(File.Exists(half));
        }

        [Fact]
        public void A_folder_that_cannot_be_used_is_reported_and_never_throws()
        {
            var store = new DraftStore(_directory.WriteFile("file", "in the way"));
            Assert.False(store.Save(new Draft { Id = "a", Markdown = "x" }));
            Assert.Empty(store.LoadAll());
            store.Delete("a");
        }

        [Fact]
        public void A_failed_save_keeps_the_old_draft()
        {
            _store.Save(new Draft { Id = "a", Markdown = "old" });
            Directory.CreateDirectory(Path.Combine(_store.Directory, "a.json.tmp")); // in the way of the temporary file
            Assert.False(_store.Save(new Draft { Id = "a", Markdown = "new" }));
            Assert.Equal("old", Assert.Single(_store.LoadAll()).Markdown);
        }
    }
}
