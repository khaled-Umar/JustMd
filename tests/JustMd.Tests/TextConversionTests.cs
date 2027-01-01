using System.Linq;
using JustMd.Core.Editing;

namespace JustMd.Tests
{
    public class TextConversionTests
    {
        // ---------- Markdown to text ----------

        [Theory]
        [InlineData("", "")]
        [InlineData("  \n\n", "")]
        [InlineData("# Title #\n\nText", "Title\n\nText")]
        [InlineData("Title\n=====\nText", "Title\n\nText")]
        [InlineData("#", "")]
        [InlineData("**b** *i* ***x*** ~~s~~ `c*d*` ==m== H~2~O", "b i x s c*d* m H2O")]
        [InlineData(@"\*a\* &amp; &copy;", "*a* & \u00A9")]
        [InlineData("a\nb  \nc\\\nd", "a\nb\nc\nd")]
        [InlineData("# مرحبا\n\n**نص** عربي", "مرحبا\n\nنص عربي")]
        [InlineData("a\n\n\n\nb", "a\n\nb")]
        [InlineData("a\n\n***\n\nb", "a\n\n----------\n\nb")]
        [InlineData("a * b _ c ** d", "a * b _ c ** d")]
        public void Text_loses_its_signs(string markdown, string expected) =>
            Assert.Equal(expected, MarkdownToText.Convert(markdown));

        [Theory]
        [InlineData("[text](https://e.com)", "text (https://e.com)")]
        [InlineData("[**t** x](https://e.com \"Title\")", "t x (https://e.com)")]
        [InlineData("[https://e.com](https://e.com)", "https://e.com")]
        [InlineData("<https://e.com>", "https://e.com")]
        [InlineData("see https://e.com now", "see https://e.com now")]
        [InlineData("www.e.com", "www.e.com")]
        [InlineData("<a@e.com>", "a@e.com")]
        [InlineData("[a@e.com](mailto:a@e.com)", "a@e.com")]
        [InlineData("[](https://e.com)", "https://e.com")]
        [InlineData("[t][r]\n\n[r]: https://e.com", "t (https://e.com)")]
        [InlineData("[موقع](https://e.com)", "موقع (https://e.com)")]
        [InlineData("![alt *x*](a.png)", "alt x")]
        [InlineData("![](a.png)", "")]
        [InlineData("[![alt](a.png)](https://e.com)", "alt (https://e.com)")]
        public void A_link_keeps_its_address_and_an_image_its_text(string markdown, string expected) =>
            Assert.Equal(expected, MarkdownToText.Convert(markdown));

        [Theory]
        [InlineData("* a\n* b", "- a\n- b")]
        [InlineData("- a\n\n- b", "- a\n\n- b")]
        [InlineData("- a\n  - b\n    - c\n- d", "- a\n  - b\n    - c\n- d")]
        [InlineData("1. a\n1. b", "1. a\n2. b")]
        [InlineData("9) a\n10) b\n    - c", "9) a\n10) b\n    - c")]
        [InlineData("a. x\nb. y", "a. x\nb. y")]
        [InlineData("- [ ] a\n- [x] b\n- [X] c", "- [ ] a\n- [x] b\n- [x] c")]
        [InlineData("- a\n  b", "- a\n  b")]
        [InlineData("- a\n\n  b\n\n- c", "- a\n\n  b\n\n- c")]
        [InlineData("-\n- b", "-\n- b")]
        [InlineData("text\n\n- a\n- b\n\ntext", "text\n\n- a\n- b\n\ntext")]
        [InlineData("- a\n\n  ```\n  x\n\n    y\n  ```", "- a\n\n  x\n\n    y")]
        [InlineData("1. واحد\n2. اثنان", "1. واحد\n2. اثنان")]
        public void Lists_keep_their_marks(string markdown, string expected) =>
            Assert.Equal(expected, MarkdownToText.Convert(markdown));

        [Theory]
        [InlineData("> a\n> b\n>\n> c", "a\nb\n\nc")]
        [InlineData("> a\n>> b", "a\n\nb")]
        [InlineData("> - a\n> - b", "- a\n- b")]
        [InlineData("> [!NOTE]\n> Text", "Note\n\nText")]
        [InlineData("```js\nlet a = **1**;\n\n  b\n```", "let a = **1**;\n\n  b")]
        [InlineData("~~~\n```\n~~~", "```")]
        [InlineData("    indented\n      more", "indented\n  more")]
        [InlineData("```\n```", "")]
        [InlineData("| a | **b** |\n|---|:-:|\n| 1 | [x](u) |\n| 2 | |", "a | b\n1 | x (u)\n2 |")]
        [InlineData("| اسم | قيمة |\n|---|---|\n| أ | ب |", "اسم | قيمة\nأ | ب")]
        [InlineData("a[^1]\n\n[^1]: Note", "a[1]\n\n[1] Note")]
        [InlineData("---\nx: 1\n---", "----------\n\nx: 1")] // front matter is already split off, so this is content
        public void Other_blocks_become_their_text(string markdown, string expected) =>
            Assert.Equal(expected, MarkdownToText.Convert(markdown));

        [Theory]
        [InlineData("a <b>b</b> <span title=\"x > y\">c</span>", "a b c")]
        [InlineData("a<br>b<br/>c<BR />\nd", "a\nb\nc\nd")]
        [InlineData("<div align=\"center\">\n  <p>One<br>Two &amp; 3</p>\n</div>", "One\nTwo & 3")]
        [InlineData("<!-- hidden -->\n\na <!-- x --> b", "a  b")]
        [InlineData("<script>\nlet a = 1 < 2;\n</script>", "")]
        [InlineData("<style>p { }</style>", "")]
        [InlineData("<details>\n<summary>More</summary>\n\n**Body**\n\n</details>", "More\n\nBody")]
        [InlineData("<div>\n1 < 2 <unclosed\n</div", "1 < 2 <unclosed\n</div")]
        [InlineData("| a |\n|---|\n| x<br>y |", "a\nx y")]
        public void Html_tags_go_and_their_text_stays(string markdown, string expected) =>
            Assert.Equal(expected, MarkdownToText.Convert(markdown));

        [Fact]
        public void Odd_input_never_throws()
        {
            string[] odd =
            {
                "\0", "[", "](", "![[", "<", "<!", "<!--", "|", "|-|", "\n|\n", "- - - -", "1.", "[^1]", "[^1]:", ":::", "::: x\na\n:::",
                "Term\n:   Definition", "*[HTML]: Hyper\n\nHTML", "^^^\na\n^^^ c", "+---+\n| a |\n+---+", "\ud83d", ":smile:", "^^ foot", "&#0;",
                new string('>', 2000) + "a", new string('*', 3000) + "a" + new string('*', 3000), new string('[', 2000),
                string.Concat(Enumerable.Range(0, 300).Select(i => new string(' ', i * 2) + "- a\n")),
            };
            foreach (string text in odd)
            {
                Assert.NotNull(MarkdownToText.Convert(text));
                Assert.NotNull(TextToMarkdown.Convert(text));
            }
        }

        [Theory]
        [InlineData("Term\n:   Meaning", "Term", "Meaning")]
        [InlineData("*[HTML]: Hyper\n\nHTML x", "HTML x", "")]
        [InlineData("::: box\ninside\n:::", "inside", "")]
        [InlineData("+---+---+\n| a | b |\n+---+---+", "a | b", "")]
        public void Less_common_blocks_keep_their_text(string markdown, string first, string second)
        {
            string text = MarkdownToText.Convert(markdown);
            Assert.Contains(first, text);
            Assert.Contains(second, text);
        }

        // ---------- text to Markdown ----------

        [Theory]
        [InlineData("", "")]
        [InlineData("a", "a")]
        [InlineData("a\nb\nc", "a  \nb  \nc")]
        [InlineData("a\n\nb\n", "a\n\nb\n")]
        [InlineData("a\n \t\nb", "a\n \t\nb")]
        [InlineData("a  \nb \nc", "a  \nb   \nc")]
        [InlineData("# T\n- x\n- y", "# T  \n- x  \n- y")]
        [InlineData("\n\na\n\n\n", "\n\na\n\n\n")]
        [InlineData("مرحبا\nبكم", "مرحبا  \nبكم")]
        [InlineData("a\nb\n\n```js\nx\ny\n```\nc\nd", "a  \nb\n\n```js\nx\ny\n```\nc  \nd")]
        [InlineData("~~~\nx\n```\ny\n~~~\nc\nd", "~~~\nx\n```\ny\n~~~\nc  \nd")]
        [InlineData("```\nx\ny", "```\nx\ny")]
        [InlineData("- a\n  ```\n  x\n\n  y\n  ```\n  b", "- a  \n  ```\n  x\n\n  y\n  ```\n  b")]
        [InlineData("a\n`b`\nc", "a  \n`b`  \nc")]
        public void Lines_get_hard_breaks_outside_fenced_code(string text, string expected) =>
            Assert.Equal(expected, TextToMarkdown.Convert(text));
    }
}
