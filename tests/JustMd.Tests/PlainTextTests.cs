using System;
using System.Text;
using JustMd.Core;
using JustMd.Core.Editing;

namespace JustMd.Tests
{
    public class PlainTextTests
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private static DocumentText Plain(string text) => DocumentText.Parse(text, Utf8NoBom, isPlain: true);

        // ---------- kinds ----------

        [Theory]
        [InlineData("a.txt", true)]
        [InlineData("A.TXT", true)]
        [InlineData("a.Text", true)]
        [InlineData("ملاحظات.txt", true)]
        [InlineData("a.md.txt", true)]
        [InlineData("a.txt.md", false)]
        [InlineData("a.md", false)]
        [InlineData("a.markdown", false)]
        [InlineData("a.log", false)]
        [InlineData("txt", false)]
        [InlineData("a.txt ", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void The_name_tells_the_kind(string? name, bool isPlain) =>
            Assert.Equal(isPlain, PlainTextFiles.IsPlainTextName(name));

        [Theory]
        [InlineData("Untitled 1", true, "Untitled 1.txt")]
        [InlineData("Untitled 1", false, "Untitled 1.md")]
        [InlineData("notes.md", true, "notes.txt")]
        [InlineData("notes.markdown", true, "notes.txt")]
        [InlineData("notes.TEXT", false, "notes.md")]
        [InlineData("a.b.txt", false, "a.b.md")]
        [InlineData("Plan v1.2 final", true, "Plan v1.2 final.txt")]
        public void The_suggested_name_has_the_extension_of_the_kind(string name, bool isPlain, string expected) =>
            Assert.Equal(expected, PlainTextFiles.SuggestName(name, isPlain));

        // ---------- document ----------

        [Theory]
        [InlineData("", "")]
        [InlineData("\n", "")]
        [InlineData("\n\n", "\n")]
        [InlineData("a", "a")]
        [InlineData("a\n", "a")]
        [InlineData("a\nb\n", "a\nb")]
        [InlineData("a\n\n\n", "a\n\n")]
        [InlineData("\n\n  a  \n \t\n", "\n\n  a  \n \t")]
        [InlineData("a\r\nb\r\n", "a\nb")]
        [InlineData("a\r\nb\nc\rd\r", "a\nb\nc\nd")]
        [InlineData("\r\n", "")]
        [InlineData("---\nx: 1\n---\n\na\n", "---\nx: 1\n---\n\na")]
        [InlineData("<div dir=\"rtl\">\n\nمرحبا\n\n</div>\n", "<div dir=\"rtl\">\n\nمرحبا\n\n</div>")]
        public void Nothing_is_split_off_and_the_file_comes_back_unchanged(string text, string body)
        {
            DocumentText document = Plain(text);

            Assert.True(document.IsPlain);
            Assert.Equal(body, document.Body);
            Assert.False(document.IsRtl);
            Assert.Equal(string.Empty, document.FrontMatter);
            Assert.Equal(text, document.Compose());
            Assert.Equal(text, document.With(body, false).Compose());
            Assert.Equal(text, document.AsUtf8().Compose());
            Assert.Same(document, document.ConvertTo(true));
        }

        [Theory]
        [InlineData("a\n", "\n\n b \n\n", "\n\n b \n\n\n")]
        [InlineData("a", "a\nb", "a\nb")]
        [InlineData("a\r\nb\r\n", "a\nx\nb", "a\r\nx\r\nb\r\n")]
        [InlineData("", "a", "a\n")]
        [InlineData("a", "", "")]
        public void Typed_text_is_never_trimmed(string text, string body, string expected)
        {
            DocumentText document = Plain(text).With(body, true);

            Assert.Equal(expected, document.Compose());
            Assert.True(document.IsPlain);
            Assert.False(document.IsRtl);
        }

        [Fact]
        public void A_bom_is_kept()
        {
            byte[] bytes = { 0xEF, 0xBB, 0xBF, (byte)'a' };
            string text = TextFileReader.Decode(bytes, out Encoding encoding);
            Assert.Equal(bytes, DocumentText.Parse(text, encoding, isPlain: true).ToBytes());
        }

        [Fact]
        public void A_new_text_document_ends_with_a_line_break()
        {
            DocumentText document = DocumentText.CreateEmpty("\n", isPlain: true);

            Assert.Equal("\n", document.Compose());
            Assert.Equal("a\nb\n", document.With("a\nb", false).Compose());
            Assert.Equal("a\r\nb\r\n", DocumentText.CreateEmpty(isPlain: true).With("a\nb", false).Compose());
        }

        [Fact]
        public void Converting_keeps_the_line_endings_and_drops_what_text_has_no_place_for()
        {
            DocumentText markdown = DocumentText.Parse(
                "---\r\nx: 1\r\n---\r\n\r\n<div dir=\"rtl\">\r\n\r\n# مرحبا\r\n\r\n**نص**\r\n\r\n</div>\r\n", new UTF8Encoding(true));

            DocumentText text = markdown.ConvertTo(true);

            Assert.True(text.IsPlain);
            Assert.Equal("مرحبا\r\n\r\nنص\r\n", text.Compose());
            Assert.Equal(3, text.Encoding.GetPreamble().Length);
        }

        [Fact]
        public void Converting_to_markdown_keeps_blank_lines_and_endings()
        {
            DocumentText markdown = Plain("\r\n# T\r\na\r\n\r\nb").ConvertTo(false);

            Assert.False(markdown.IsPlain);
            Assert.Equal("\r\n# T  \r\na\r\n\r\nb", markdown.Compose());
            Assert.Equal("# T  \na\n\nb", markdown.Body);
        }

        [Fact]
        public void Reading_as_the_other_kind_changes_no_character()
        {
            DocumentText document = DocumentText.Parse("\n**a**\n\n", Utf8NoBom).ReadAs(true);
            Assert.Equal("\n**a**\n", document.Body);
            Assert.Equal("\n**a**\n\n", document.Compose());
        }

        // ---------- rendering ----------

        [Theory]
        [InlineData("", "<p dir=\"auto\"><br></p>")]
        [InlineData("a\n\nb", "<p dir=\"auto\">a</p><p dir=\"auto\"><br></p><p dir=\"auto\">b</p>")]
        [InlineData("a\n", "<p dir=\"auto\">a</p><p dir=\"auto\"><br></p>")]
        [InlineData("# T  **b**", "<p dir=\"auto\"># T  **b**</p>")]
        [InlineData("<b>&amp; \"q\" 'é'", "<p dir=\"auto\">&lt;b&gt;&amp;amp; &quot;q&quot; 'é'</p>")]
        [InlineData(" مرحبا", "<p dir=\"auto\"> مرحبا</p>")]
        public void Text_is_shown_line_by_line(string text, string expected) =>
            Assert.Equal("<div class=\"plain-text\">" + expected + "</div>", PlainTextRenderer.RenderHtml(text));
    }
}
