using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JustMd.Core.Settings;
using JustMd.Core.Tabs;

namespace JustMd.Tests
{
    /// <summary>Content URIs as document keys, everywhere a <see cref="DocumentKeys"/> policy is accepted.</summary>
    public class DocumentKeysTests
    {
        private const string UriA = "content://com.android.providers.downloads.documents/document/raw%3A%2Fstorage%2FA.md";
        private const string UriB = "content://com.android.externalstorage.documents/tree/primary%3ADocs/document/primary%3ADocs%2Fb.md";
        private const string UriC = "content://com.example.files/c.md?x=1&y=2#z";
        private const string FileA = @"C:\docs\a.md";

        private static readonly DocumentKeys Both = DocumentKeys.FilePathsAndContentUris;

        private static string Numbered(int i) => "content://com.example.files/" + i;

        private static SettingsStore Store(TempDirectory temp, DocumentKeys? keys) =>
            new(temp.Combine("settings.json"), keys);

        private static AppSettings Settings(params string[] keys) => new()
        {
            RecentFiles = keys.ToList(),
            Session = new SessionState { Tabs = keys.Select(k => new SessionTab { Path = k, ScrollTop = 12 }).ToList(), ActiveIndex = 0 },
        };

        // Policy

        [Theory]
        [InlineData(UriA)]
        [InlineData(UriB)]
        [InlineData(UriC)]
        [InlineData("content://media/external/file/42")]
        [InlineData("content://0@com.example.files/a.md")]
        [InlineData("content://com.example.my_files.Provider/../a//b.md/")]
        [InlineData("content://com.example.files/%D9%85%D9%84%D9%81/\u0645\u0644\u0641.md")]
        public void Content_uris_are_kept_unchanged_only_when_allowed(string uri)
        {
            Assert.True(Both.IsContentUri(uri));
            Assert.True(Both.IsAcceptable(uri));
            Assert.Equal(uri, Both.Normalize(uri));
            Assert.Equal(uri, Both.Normalize("  " + uri + "\r\n"));

            Assert.False(DocumentKeys.FilePaths.IsContentUri(uri));
            Assert.False(DocumentKeys.FilePaths.IsAcceptable(uri));
            Assert.Equal(DocumentPaths.Normalize(uri), DocumentKeys.FilePaths.Normalize(uri));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("content:")]
        [InlineData("content://")]
        [InlineData("content:///a.md")]
        [InlineData("content:/com.example.files/a.md")]
        [InlineData("CONTENT://com.example.files/a.md")]
        [InlineData("content://com.example.files/a b.md")]
        [InlineData("content://com.example.files/a\u00A0b.md")]
        [InlineData("content://com.example.files/a\0.md")]
        [InlineData("content://com.example.files/a\n.md")]
        [InlineData(" content://com.example.files/a.md")]
        [InlineData("https://example.com/a.md")]
        [InlineData("file:///C:/docs/a.md")]
        public void Anything_else_is_not_a_content_uri(string? key)
        {
            Assert.False(Both.IsContentUri(key));
            Assert.False(Both.IsAcceptable(key));
            Assert.False(DocumentKeys.FilePaths.IsContentUri(key));
        }

        [Fact]
        public void Content_uri_length_is_limited()
        {
            string longest = "content://com.example.files/".PadRight(DocumentKeys.MaxContentUriLength, 'a');

            Assert.Equal(8192, longest.Length);
            Assert.True(Both.IsContentUri(longest));
            Assert.False(Both.IsContentUri(longest + "a"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("  ")]
        [InlineData(FileA)]
        [InlineData(@"C:\docs\sub\..\a.md")]
        [InlineData("\"C:\\docs\\a.md\"")]
        [InlineData("file:///C:/docs/a%20b.md")]
        [InlineData(@"\\server\share\a.md")]
        [InlineData(@"\\?\C:\docs\a.md")]
        [InlineData(@"C:\docs\a.md:stream")]
        [InlineData("a.md")]
        public void File_paths_follow_the_same_rules_under_both_policies(string? path)
        {
            foreach (DocumentKeys keys in new[] { DocumentKeys.FilePaths, Both })
            {
                Assert.Equal(DocumentPaths.Normalize(path), keys.Normalize(path));
                Assert.Equal(InstanceProtocol.IsAcceptablePath(path), keys.IsAcceptable(path));
            }
        }

        // Tabs

        [Fact]
        public void Opening_a_content_uri_twice_returns_the_existing_tab()
        {
            var tabs = new TabCollection(Both);

            DocumentTab tab = tabs.Open(UriA, out bool first)!;
            DocumentTab again = tabs.Open(UriA, out bool second)!;
            DocumentTab otherCase = tabs.Open(UriA.Replace("A.md", "a.MD"), out bool third)!;

            Assert.Equal(new[] { false, true, true }, new[] { first, second, third });
            Assert.Same(tab, again);
            Assert.Same(tab, otherCase);
            Assert.Equal(UriA, tab.Path);
            Assert.Equal(1, tabs.Count);
            Assert.Same(tab, tabs.Find(" " + UriA));
            Assert.Null(tabs.Find(UriB));
        }

        [Fact]
        public void SetPath_accepts_a_content_uri_and_displaces_the_tab_showing_it()
        {
            var tabs = new TabCollection(Both);
            DocumentTab a = tabs.Open(UriA, out _)!;
            DocumentTab untitled = tabs.NewUntitled();

            Assert.True(tabs.SetPath(untitled, UriA, out DocumentTab? displaced));

            Assert.Same(a, displaced);
            Assert.Equal(UriA, untitled.Path);
            Assert.Same(untitled, tabs.Find(UriA));
        }

        [Fact]
        public void Default_tab_collection_treats_a_content_uri_as_a_path()
        {
            var tabs = new TabCollection();

            DocumentTab tab = tabs.Open(UriA, out _)!;

            Assert.Equal(DocumentPaths.Normalize(UriA), tab.Path);
            Assert.NotEqual(UriA, tab.Path);
        }

        [Fact]
        public void Name_replaces_the_file_name_until_the_path_changes()
        {
            var tabs = new TabCollection(Both);
            DocumentTab tab = tabs.Open(FileA, out _)!;
            Assert.Null(tab.Name);
            Assert.Equal("a.md", tab.DisplayName);

            tab.Name = "Notes.md";
            Assert.Equal("Notes.md", tab.DisplayName);
            Assert.Equal("a.md", tab.FileName);

            Assert.False(tabs.SetPath(tab, " ", out _));
            Assert.Equal("Notes.md", tab.DisplayName);

            Assert.True(tabs.SetPath(tab, @"C:\docs\b.md", out _));
            Assert.Null(tab.Name);
            Assert.Equal("b.md", tab.DisplayName);

            tab.Name = string.Empty;
            Assert.Equal("b.md", tab.DisplayName);
        }

        [Fact]
        public void Untitled_tab_ignores_the_name()
        {
            DocumentTab tab = new TabCollection().NewUntitled();

            tab.Name = "Notes.md";

            Assert.Equal("Untitled 1", tab.DisplayName);
        }

        // Recent files

        [Fact]
        public void Recent_files_add_and_remove_content_uris()
        {
            var files = new List<string>();

            Assert.True(RecentFileList.Add(files, UriA, Both));
            Assert.True(RecentFileList.Add(files, FileA, Both));
            Assert.True(RecentFileList.Add(files, UriB, Both));
            Assert.False(RecentFileList.Add(files, UriB.ToLowerInvariant(), Both));
            Assert.True(RecentFileList.Add(files, " " + UriA, Both));
            Assert.Equal(new[] { UriA, UriB, FileA }, files);

            Assert.True(RecentFileList.Remove(files, UriB, Both));
            Assert.False(RecentFileList.Remove(files, UriB, Both));
            Assert.Equal(new[] { UriA, FileA }, files);
        }

        [Fact]
        public void Recent_files_reject_content_uris_by_default()
        {
            var files = new List<string> { UriA, FileA };

            Assert.False(RecentFileList.Add(files, UriB));
            Assert.False(RecentFileList.Remove(files, UriA));
            RecentFileList.Normalize(files);

            Assert.Equal(new[] { FileA }, files);
        }

        [Fact]
        public void Recent_files_normalize_content_uris()
        {
            var files = new List<string> { UriA, "content:///x", FileA, UriA.ToLowerInvariant(), "content://a/b c", UriB };

            RecentFileList.Normalize(files, Both);

            Assert.Equal(new[] { UriA, FileA, UriB }, files);
        }

        [Fact]
        public void Recent_files_limit_content_uris()
        {
            var files = new List<string>();
            for (int i = 1; i <= 20; i++)
            {
                RecentFileList.Add(files, Numbered(i), Both);
            }

            Assert.Equal(Enumerable.Range(6, 15).Reverse().Select(Numbered), files);

            List<string> tooMany = Enumerable.Range(1, 20).Select(Numbered).ToList();
            RecentFileList.Normalize(tooMany, Both);
            Assert.Equal(Enumerable.Range(1, 15).Select(Numbered), tooMany);
        }

        [Fact]
        public void Recent_files_merge_content_uris()
        {
            var baseline = new List<string> { UriA, FileA };
            var current = new List<string> { UriB, FileA };
            var onDisk = new List<string> { UriC, UriA, FileA };

            Assert.Equal(new[] { UriB, UriC, FileA }, RecentFileList.Merge(current, baseline, onDisk));
        }

        // Start-up

        [Fact]
        public void Startup_restores_and_opens_content_uris()
        {
            SessionState session = Settings(UriA, UriB, UriA, FileA).Session;

            var (tabs, active) = StartupPlan.Build(session, new[] { UriC, UriA }, path => path != UriB, Both);

            Assert.Equal(new[] { UriA, FileA, UriC }, tabs.Select(t => t.Path));
            Assert.Equal(new double?[] { 12, 12, null }, tabs.Select(t => t.ScrollTop));
            Assert.Equal(0, active);
        }

        [Fact]
        public void Startup_skips_content_uris_by_default()
        {
            var (tabs, active) = StartupPlan.Build(Settings(UriA, FileA).Session, new[] { UriB }, _ => true);

            Assert.Equal(FileA, Assert.Single(tabs).Path);
            Assert.Equal(0, active);
        }

        // Settings

        [Fact]
        public void Content_uris_survive_save_and_load()
        {
            using var temp = new TempDirectory();

            Assert.True(Store(temp, Both).Save(Settings(UriA, FileA, UriC)));
            AppSettings loaded = Store(temp, Both).Load();

            Assert.Equal(new[] { UriA, FileA, UriC }, loaded.RecentFiles);
            Assert.Equal(new[] { UriA, FileA, UriC }, loaded.Session.Tabs.Select(t => t.Path));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Content_uris_survive_saving_changes(bool corrupt)
        {
            using var temp = new TempDirectory();
            SettingsStore store = Store(temp, Both);
            store.Save(Settings(UriA, UriB));
            AppSettings current = store.Load();
            AppSettings baseline = current.Clone();
            if (corrupt)
            {
                File.WriteAllText(store.FilePath, "{ broken");
            }

            RecentFileList.Add(current.RecentFiles, UriC, Both);
            current.Session.Tabs.Add(new SessionTab { Path = UriC });
            Assert.True(store.SaveChanges(current, baseline));

            AppSettings loaded = store.Load();
            Assert.Equal(new[] { UriC, UriA, UriB }, loaded.RecentFiles);
            Assert.Equal(new[] { UriA, UriB, UriC }, loaded.Session.Tabs.Select(t => t.Path));

            // A change to something else leaves them alone.
            baseline = loaded.Clone();
            loaded.Zoom = 2;
            Assert.True(store.SaveChanges(loaded, baseline));
            Assert.Equal(new[] { UriC, UriA, UriB }, store.Load().RecentFiles);
        }

        [Fact]
        public void Default_store_drops_content_uris_from_the_recent_files_only()
        {
            using var temp = new TempDirectory();
            Store(temp, Both).Save(Settings(UriA, FileA));

            AppSettings loaded = Store(temp, null).Load();
            Assert.Equal(new[] { FileA }, loaded.RecentFiles);
            Assert.Equal(new[] { UriA, FileA }, loaded.Session.Tabs.Select(t => t.Path)); // StartupPlan skips it

            Store(temp, null).Save(Settings(UriA, FileA));
            Assert.Equal(new[] { FileA }, Store(temp, Both).Load().RecentFiles);
        }
    }
}
