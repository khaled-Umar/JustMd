using Android.App;
using Android.Views;
using AndroidX.Core.View;
using AColor = Android.Graphics.Color;
using AWindow = Android.Views.Window;
using AInsets = AndroidX.Core.Graphics.Insets;
using AView = Android.Views.View;

namespace JustMd.Mobile;

/// <summary>
/// Keeps the page clear of the status bar, the navigation bar, the camera cutout and the on-screen keyboard on every Android
/// version, and colours the strips that leaves around it.
/// <para>
/// The window always covers the whole screen (Android 15 enforces that), and the insets become padding on
/// the activity's root view. MAUI's SafeAreaEdges is not used: it does not decide how the window treats a
/// cutout in landscape, and it leaves the strips uncoloured.
/// </para>
/// </summary>
internal static class SystemBars
{
    public static void KeepContentClear(Activity activity)
    {
        AWindow window = activity.Window!;
        WindowCompat.SetDecorFitsSystemWindows(window, false);

        if (OperatingSystem.IsAndroidVersionAtLeast(28))
        {
            // Without this, versions before 15 leave a black bar beside the cutout in landscape.
            WindowManagerLayoutParams attributes = window.Attributes!;
            attributes.LayoutInDisplayCutoutMode = OperatingSystem.IsAndroidVersionAtLeast(30)
                ? LayoutInDisplayCutoutMode.Always
                : LayoutInDisplayCutoutMode.ShortEdges;
            window.Attributes = attributes;
        }

#pragma warning disable CA1422 // No effect from Android 15 on, where the bars are always transparent.
        window.SetStatusBarColor(AColor.Transparent);
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            window.SetNavigationBarColor(AColor.Transparent);
        }
#pragma warning restore CA1422

        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            // The strip has the theme's own colour; Android need not put a scrim over it.
            window.NavigationBarContrastEnforced = false;
        }

        AView content = Content(activity);
        ViewCompat.SetOnApplyWindowInsetsListener(content, new InsetsAsPadding());
        ViewCompat.RequestApplyInsets(content);
    }

    /// <summary>Paints the strips in the page's app bar colour, with bar icons that are readable on it.</summary>
    public static void ApplyTheme(Activity activity, bool dark)
    {
        AWindow window = activity.Window!;
        Content(activity).SetBackgroundColor(ThemeColors.For(dark).AppBar);

        // Before Android 8 the navigation bar icons are always light; the bar keeps its black background there.
        WindowInsetsControllerCompat controller = WindowCompat.GetInsetsController(window, window.DecorView)!;
        controller.AppearanceLightStatusBars = !dark;
        controller.AppearanceLightNavigationBars = !dark;
    }

    private static AView Content(Activity activity) => activity.FindViewById(Android.Resource.Id.Content)!;

    private sealed class InsetsAsPadding : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        public WindowInsetsCompat? OnApplyWindowInsets(AView? view, WindowInsetsCompat? insets)
        {
            AInsets covered = insets!.GetInsets(WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout())!;

            // The keyboard covers the navigation bar, so its inset includes the bar's. The page ends above it
            // and scrolls the caret into view itself.
            int keyboard = insets.GetInsets(WindowInsetsCompat.Type.Ime())!.Bottom;
            view!.SetPadding(covered.Left, covered.Top, covered.Right, Math.Max(covered.Bottom, keyboard));

            // Dealt with here; MAUI and the web view must not add them again.
            return WindowInsetsCompat.Consumed;
        }
    }
}
