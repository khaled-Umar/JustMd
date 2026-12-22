using System.Collections.Generic;
using System.Linq;
using JustMd.Core.Settings;

namespace JustMd.Tests
{
    public class RecentFilesTests
    {
        private const string A = @"C:\docs\a.md";
        private const string B = @"C:\docs\b.md";
        private const string C = @"C:\docs\c.md";
        private const string D = @"C:\docs\d.md";

        private static List<string> Files(params string[] files) => new(files);

        private static List<string> Full() =>
            Enumerable.Range(1, RecentFileList.MaxEntries).Select(i => @"C:\docs\" + i + ".md").ToList();

        [Fact]
        public void Add_puts_the_newest_first()
        {
            var files = new List<string>();

            Assert.True(RecentFileList.Add(files, A));
            Assert.True(RecentFileList.Add(files, B));
            Assert.True(RecentFileList.Add(files, C));

            Assert.Equal(new[] { C, B, A }, files);
        }

        [Theory]
        [InlineData(@"C:\docs\a.md")]
        [InlineData(@"c:\DOCS\A.md")]
        [InlineData(@"C:\docs\sub\..\a.md")]
        [InlineData("\"C:\\docs\\a.md\"")]
        [InlineData("file:///C:/docs/a.md")]
        public void Add_moves_a_known_file_to_the_front(string path)
        {
            List<string> files = Files(C, B, A);

            Assert.True(RecentFileList.Add(files, path));

            Assert.Equal(new[] { A, C, B }, files, System.StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void Add_reports_no_change_for_the_file_already_first()
        {
            List<string> files = Files(A, B);

            Assert.False(RecentFileList.Add(files, @"c:\docs\A.MD"));

            Assert.Equal(new[] { A, B }, files);
        }

        [Fact]
        public void Add_drops_the_oldest_over_the_limit()
        {
            List<string> files = Full();

            Assert.True(RecentFileList.Add(files, A));

            Assert.Equal(15, RecentFileList.MaxEntries);
            Assert.Equal(Full().Take(14).Prepend(A), files);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("\"\"")]
        [InlineData(@"\\?\C:\docs\x.md")]
        [InlineData(@"\\.\pipe\x")]
        [InlineData(@"C:\docs\x.md:stream")]
        [InlineData("C:\\docs\\x\0.md")]
        public void Add_rejects_unacceptable_paths(string? path)
        {
            List<string> files = Files(A);

            Assert.False(RecentFileList.Add(files, path));

            Assert.Equal(new[] { A }, files);
        }

        [Fact]
        public void Remove_ignores_case_and_reports_whether_it_did_anything()
        {
            List<string> files = Files(A, B, C);

            Assert.True(RecentFileList.Remove(files, @"c:\docs\B.md"));
            Assert.False(RecentFileList.Remove(files, B));
            Assert.False(RecentFileList.Remove(files, null));

            Assert.Equal(new[] { A, C }, files);
        }

        [Fact]
        public void AreEqual_compares_order_but_not_case()
        {
            Assert.True(RecentFileList.AreEqual(Files(A, B), Files(A.ToUpperInvariant(), B)));
            Assert.True(RecentFileList.AreEqual(Files(), Files()));
            Assert.False(RecentFileList.AreEqual(Files(A, B), Files(B, A)));
            Assert.False(RecentFileList.AreEqual(Files(A, B), Files(A)));
        }

        [Fact]
        public void Normalize_keeps_the_first_of_each_valid_file()
        {
            List<string> files = Files(A, null!, "", @"\\.\nul", @"C:\docs\x\..\b.md", @"c:\docs\A.md", C);

            RecentFileList.Normalize(files);

            Assert.Equal(new[] { A, B, C }, files);
        }

        [Fact]
        public void Normalize_limits_the_length()
        {
            List<string> files = Full();
            files.Add(A);

            RecentFileList.Normalize(files);

            Assert.Equal(Full(), files);
        }

        public static TheoryData<string[], string[]> OwnChanges => new()
        {
            { new[] { A, B, C }, new[] { A, B, C } },
            { new[] { A, B, C }, new[] { D, A, B, C } },
            { new[] { A, B, C }, new[] { C, A, B } },
            { new[] { A, B, C }, new[] { B, A, C } },
            { new[] { A, B, C }, new[] { C, B, A } },
            { new[] { A, B, C }, new[] { A, C } },
            { new[] { A, B, C }, new[] { D, C, A } },
            { new[] { A, B, C }, System.Array.Empty<string>() },
            { new[] { A, B, C }, new[] { D } },
            { System.Array.Empty<string>(), new[] { A } },
        };

        [Theory]
        [MemberData(nameof(OwnChanges))]
        public void Merge_with_an_untouched_file_gives_the_own_list(string[] baseline, string[] current)
        {
            Assert.Equal(current, RecentFileList.Merge(Files(current), Files(baseline), Files(baseline)));
        }

        [Fact]
        public void Merge_with_an_untouched_full_file_gives_the_own_list()
        {
            List<string> current = Full();
            RecentFileList.Add(current, A);

            Assert.Equal(current, RecentFileList.Merge(current, Full(), Full()));
        }

        [Fact]
        public void Merge_keeps_what_the_other_window_opened()
        {
            Assert.Equal(new[] { C, D, A, B }, RecentFileList.Merge(Files(C, A, B), Files(A, B), Files(D, A, B)));
        }

        [Fact]
        public void Merge_applies_the_own_removal_and_keeps_the_other_windows_entry()
        {
            Assert.Equal(new[] { D, B }, RecentFileList.Merge(Files(B), Files(A, B), Files(D, A, B)));
            Assert.Equal(new[] { D }, RecentFileList.Merge(Files(), Files(A, B), Files(D, A, B)));
        }

        [Fact]
        public void Merge_does_not_bring_back_what_the_other_window_removed()
        {
            Assert.Equal(new[] { C, B }, RecentFileList.Merge(Files(C, A, B), Files(A, B), Files(B)));
        }

        [Fact]
        public void Merge_limits_the_length()
        {
            List<string> merged = RecentFileList.Merge(Files(A, B), Files(B), Full());

            Assert.Equal(Full().Take(14).Prepend(A), merged);
        }
    }
}
