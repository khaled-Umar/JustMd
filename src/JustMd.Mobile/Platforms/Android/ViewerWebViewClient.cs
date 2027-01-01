using System.Runtime.Versioning;
using Android.Webkit;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using AWebView = Android.Webkit.WebView;

namespace JustMd.Mobile;

/// <summary>
/// Keeps the web view on the app's own page. This is a required control: any page loaded here would see
/// the message bridge, which cannot tell who is calling it.
/// </summary>
internal sealed class ViewerWebViewClient : MauiHybridWebViewClient
{
    private readonly PageBridge _bridge;
    private readonly Action _rendererGone;

    public ViewerWebViewClient(HybridWebViewHandler handler, PageBridge bridge, Action rendererGone) : base(handler)
    {
        _bridge = bridge;
        _rendererGone = rendererGone;
    }

    public override bool ShouldOverrideUrlLoading(AWebView? view, IWebResourceRequest? request)
    {
        string? url = request?.Url?.ToString();
        bool mainFrame = request?.IsForMainFrame == true;
        if (mainFrame && url == PageBridge.PageUrl)
        {
            return false;
        }

        // The page reports link clicks itself. A click that got past its script takes the same route.
        if (mainFrame && url != null)
        {
            _bridge.ReportLink(url);
        }

        return true;
    }

    [SupportedOSPlatform("android26.0")]
    public override bool OnRenderProcessGone(AWebView? view, RenderProcessGoneDetail? detail)
    {
        Android.Util.Log.Warn("JustMd", "The page process is gone (crashed: " + detail?.DidCrash() + "); loading a new page.");
        _rendererGone();

        // Handled. Anything else makes Android end the app as well.
        return true;
    }
}
