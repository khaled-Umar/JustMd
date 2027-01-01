using System.Text.Json;
using System.Text.Json.Nodes;
using Android.App;
using Android.Webkit;
using Java.Interop;
using JustMd.Mobile.Core;
using Microsoft.Maui.Platform;
using AWebView = Android.Webkit.WebView;

namespace JustMd.Mobile;

/// <summary>
/// The message channel to the page. The page calls <c>window.justmdHost.post(json)</c>, a JavaScript
/// interface object, because its CSP (<c>connect-src 'none'</c>) rightly blocks MAUI's own fetch channel.
/// Answers are delivered by calling <c>window.JustMdHost.receive</c>, which host.js defines.
/// </summary>
internal sealed class PageBridge : IPageChannel
{
    /// <summary>The address MAUI serves the app's page at. Nothing else may ever be loaded.</summary>
    public const string PageUrl = "https://0.0.0.1/";

    /// <summary>Room for the longest document the editor sends (8 million characters) once JSON has escaped it.</summary>
    private const int MaxMessageLength = 20_000_000;

    private readonly Action<string> _received;
    private AWebView? _view;

    /// <param name="received">Gets each message from the page, on the main thread.</param>
    public PageBridge(Action<string> received)
    {
        _received = received;
    }

    /// <summary>Makes <paramref name="view"/> the page. Must run before it loads anything: a page only sees interfaces added earlier.</summary>
    public void Attach(AWebView view)
    {
        view.AddJavascriptInterface(new PageInterface(this, view), "justmdHost");
        _view = view;
    }

    /// <summary>Stops talking to <paramref name="view"/>, unless another one has taken its place already.</summary>
    public void Detach(AWebView view)
    {
        if (ReferenceEquals(_view, view))
        {
            _view = null;
        }
    }

    /// <summary>Whether the page lives in <paramref name="activity"/>.</summary>
    public bool IsPageIn(Activity activity) => ReferenceEquals(_view?.Context?.GetActivity(), activity);

    /// <summary>Shows the page's text at the system's text size, where 1 is normal.</summary>
    public void SetTextScale(float scale)
    {
        if (_view is AWebView view)
        {
            view.Settings.TextZoom = (int)Math.Round(100 * scale);
        }
    }

    public void Post(string json)
    {
        if (_view is AWebView view && IsPageLoaded(view))
        {
            // A JSON string literal is also a valid JavaScript string literal.
            view.EvaluateJavascript("window.JustMdHost.receive(" + JsonSerializer.Serialize(json) + ")", null);
        }
    }

    /// <summary>Hands a navigation the guard cancelled to the controller, as if the page had reported a click on that link.</summary>
    public void ReportLink(string url)
    {
        // A relative link that got past the page script was resolved against the page; undo that.
        string href = url.StartsWith(PageUrl, StringComparison.Ordinal) ? url[PageUrl.Length..] : url;
        _received(new JsonObject { ["type"] = "link", ["href"] = href }.ToJsonString());
    }

    private static bool IsPageLoaded(AWebView view) => view.Url?.Split('#')[0] == PageUrl;

    private void Receive(AWebView sender, string json)
    {
        // The interface object says nothing about its caller, so the loaded page is the only thing to check.
        if (ReferenceEquals(_view, sender) && IsPageLoaded(sender))
        {
            _received(json);
        }
    }

    /// <summary>The object the page sees as <c>window.justmdHost</c>.</summary>
    private sealed class PageInterface : Java.Lang.Object
    {
        private readonly PageBridge _bridge;
        private readonly AWebView _view;

        public PageInterface(PageBridge bridge, AWebView view)
        {
            _bridge = bridge;
            _view = view;
        }

        // Android calls this on its JavaBridge thread.
        [JavascriptInterface]
        [Export("post")]
        public void Post(string? json)
        {
            if (json is { Length: <= MaxMessageLength })
            {
                MainThread.BeginInvokeOnMainThread(() => _bridge.Receive(_view, json));
            }
        }
    }
}
