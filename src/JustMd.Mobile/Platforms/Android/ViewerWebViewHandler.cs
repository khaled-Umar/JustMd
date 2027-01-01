using Android.Webkit;
using Microsoft.Maui.Handlers;
using AWebView = Android.Webkit.WebView;

namespace JustMd.Mobile;

/// <summary>MAUI's hybrid web view, locked down like the WebView2 control in the Windows app.</summary>
public sealed class ViewerWebViewHandler : HybridWebViewHandler
{
    private static ViewerHost Host => ViewerHost.Current;

    protected override AWebView CreatePlatformView()
    {
        AWebView view = base.CreatePlatformView();
        Harden(view);

        // What shows until the first paint.
        view.SetBackgroundColor(ThemeColors.For(Host.Controller.IsDarkTheme).Background);

        // Here, because ConnectHandler starts loading the page.
        Host.Bridge.Attach(view);
        return view;
    }

    protected override void ConnectHandler(AWebView platformView)
    {
        // The base sets MAUI's client, which serves the app's files; the replacement derives from it.
        base.ConnectHandler(platformView);
        platformView.SetWebViewClient(new ViewerWebViewClient(this, Host.Bridge, OnRendererGone));
        platformView.SetWebChromeClient(new ViewerChromeClient());
    }

    protected override void DisconnectHandler(AWebView platformView)
    {
        Host.Bridge.Detach(platformView);
        base.DisconnectHandler(platformView);
    }

    /// <summary>A web view whose page process is gone cannot be used again: start over with a new one.</summary>
    private void OnRendererGone()
    {
        Host.Controller.OnPageLost();
        if (VirtualView is HybridWebView { Parent: ViewerPage page })
        {
            page.LoadViewer();
        }
    }

    private static void Harden(AWebView view)
    {
#if DEBUG
        AWebView.SetWebContentsDebuggingEnabled(true);
#else
        AWebView.SetWebContentsDebuggingEnabled(false);
#endif

        WebSettings settings = view.Settings;
        settings.AllowFileAccess = false;
        settings.AllowContentAccess = false;
        settings.MixedContentMode = MixedContentHandling.NeverAllow;
        settings.SetSupportMultipleWindows(false);
        settings.JavaScriptCanOpenWindowsAutomatically = false;
        settings.SetGeolocationEnabled(false);
#pragma warning disable CS0618, CA1422 // Obsolete on new versions, still needed on old ones.
        settings.AllowFileAccessFromFileURLs = false;
        settings.AllowUniversalAccessFromFileURLs = false;
        settings.SaveFormData = false;
#pragma warning restore CS0618, CA1422

        // Items of the text selection menu that lead out of the app without the link confirmation.
        settings.DisabledActionModeMenuItems = MenuItems.WebSearch;
        if (OperatingSystem.IsAndroidVersionAtLeast(27))
        {
            // Otherwise a long press on an address offers to open it in the browser directly.
            view.TextClassifier = Android.Views.TextClassifiers.ITextClassifier.NoOp!;
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            // A document is not a form: no password or address suggestions while typing in it.
            view.ImportantForAutofill = Android.Views.ImportantForAutofill.NoExcludeDescendants;
        }

        // The keyboard only opens for a view that takes focus on a tap.
        view.Focusable = true;
        view.FocusableInTouchMode = true;

        view.SetDownloadListener(new IgnoreDownloads());
    }

    private sealed class IgnoreDownloads : Java.Lang.Object, IDownloadListener
    {
        public void OnDownloadStart(string? url, string? userAgent, string? contentDisposition, string? mimetype, long contentLength)
        {
        }
    }
}
