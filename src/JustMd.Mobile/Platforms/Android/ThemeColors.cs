using AColor = Android.Graphics.Color;

namespace JustMd.Mobile;

/// <summary>Native colours that must match the light and dark themes in viewer.css.</summary>
internal sealed class ThemeColors
{
    private static readonly ThemeColors Light = new("#fbfcfd", "#ffffff", "#1f2328", "#59636e", "#2563eb", "#9a6700");
    private static readonly ThemeColors Dark = new("#10151c", "#0d1117", "#e6edf3", "#9198a1", "#60a5fa", "#d29922");

    private ThemeColors(string appBar, string background, string text, string muted, string accent, string warning)
    {
        AppBar = AColor.ParseColor(appBar);
        Background = AColor.ParseColor(background);
        Text = AColor.ParseColor(text);
        Muted = AColor.ParseColor(muted);
        Accent = AColor.ParseColor(accent);
        Warning = AColor.ParseColor(warning);
    }

    /// <summary><c>--appbar-bg</c></summary>
    public AColor AppBar { get; }

    /// <summary><c>--bg</c></summary>
    public AColor Background { get; }

    /// <summary><c>--fg</c></summary>
    public AColor Text { get; }

    /// <summary><c>--muted</c></summary>
    public AColor Muted { get; }

    /// <summary><c>--accent</c></summary>
    public AColor Accent { get; }

    /// <summary><c>--warning</c></summary>
    public AColor Warning { get; }

    public static ThemeColors For(bool dark) => dark ? Dark : Light;
}
