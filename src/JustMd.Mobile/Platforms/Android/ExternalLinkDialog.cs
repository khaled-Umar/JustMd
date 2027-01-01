using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Text.Style;
using Android.Util;
using Android.Views;
using Android.Widget;
using JustMd.Core;
using JustMd.Mobile.Core;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using AColor = Android.Graphics.Color;
using AScrollView = Android.Widget.ScrollView;

namespace JustMd.Mobile;

/// <summary>
/// Confirmation shown before an external link leaves the app, with the wording of the Windows dialog. The
/// real host name is shown large, so user-info tricks like <c>https://bank.com@evil.example</c> and
/// look-alike Unicode names are visible.
/// </summary>
internal static class ExternalLinkDialog
{
    public static void Build(Context context, AlertDialog.Builder builder, ExternalLinkInfo info, bool dark, Action<ExternalLinkChoice> choose)
    {
        ThemeColors colors = ThemeColors.For(dark);
        ExternalLinkParts parts = info.Parts;

        var layout = new LinearLayout(context) { Orientation = Orientation.Vertical };
        int side = Dp(context, 24);
        layout.SetPadding(side, Dp(context, 12), side, Dp(context, 8));

        AddText(layout, info.IsMail ? "Send an email to this address?" : "Open this link in your browser?", 16, colors.Text, 0, TypefaceStyle.Bold);
        AddText(layout,
            info.IsMail
                ? "This link opens your email app. Check the address before you continue."
                : "This link leads outside JustMd. Check where it goes before you continue.",
            14, colors.Muted, 6);

        AddText(layout, info.IsMail ? "EMAIL DOMAIN" : "WEBSITE", 11, colors.Muted, 18, TypefaceStyle.Bold);
        ShowAsAddress(AddText(layout, parts.Host, 20, colors.Accent, 2, TypefaceStyle.Bold));
        foreach (string warning in info.Warnings)
        {
            AddText(layout, warning, 14, colors.Warning, 4);
        }

        AddText(layout, info.IsMail ? "FULL LINK" : "FULL ADDRESS", 11, colors.Muted, 16, TypefaceStyle.Bold);
        TextView address = AddText(layout, string.Empty, 13, colors.Muted, 4);
        address.Typeface = Typeface.Monospace;
        address.TextFormatted = WithHostMarked(parts, colors.Accent);
        ShowAsAddress(address);

        var scroll = new AScrollView(context);
        scroll.AddView(layout);
        builder.SetTitle(info.IsMail ? "Send an email" : "Open external link");
        builder.SetView(scroll);
        builder.SetPositiveButton(info.IsMail ? "Open in mail app" : "Open in browser", (_, _) => choose(ExternalLinkChoice.Open));
        builder.SetNeutralButton("Copy link", (_, _) => choose(ExternalLinkChoice.Copy));
        builder.SetNegativeButton("Cancel", (_, _) => choose(ExternalLinkChoice.Cancel));
    }

    private static SpannableString WithHostMarked(ExternalLinkParts parts, AColor accent)
    {
        var text = new SpannableString(parts.FullText);
        int start = parts.Prefix.Length;
        int end = start + parts.Host.Length;
        text.SetSpan(new ForegroundColorSpan(accent), start, end, SpanTypes.ExclusiveExclusive);
        text.SetSpan(new StyleSpan(TypefaceStyle.Bold), start, end, SpanTypes.ExclusiveExclusive);
        return text;
    }

    /// <summary>An address always reads left to right, whatever letters it contains.</summary>
    private static void ShowAsAddress(TextView view) => view.TextDirection = TextDirection.Ltr;

    private static TextView AddText(LinearLayout layout, string text, float size, AColor color, int topMargin, TypefaceStyle style = TypefaceStyle.Normal)
    {
        var view = new TextView(layout.Context) { Text = text };
        view.SetTextSize(ComplexUnitType.Sp, size);
        view.SetTextColor(color);
        view.SetTypeface(null, style);
        layout.AddView(view, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(layout.Context!, topMargin),
        });
        return view;
    }

    private static int Dp(Context context, int value) =>
        (int)Math.Round(value * context.Resources!.DisplayMetrics!.Density);
}
