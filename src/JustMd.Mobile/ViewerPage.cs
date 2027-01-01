namespace JustMd.Mobile;

/// <summary>The only page: the shared web page in a <see cref="HybridWebView"/>, which draws the whole app.</summary>
public class ViewerPage : ContentPage
{
    public ViewerPage()
    {
        LoadViewer();
    }

    /// <summary>Puts a fresh web view in the page, discarding the current one if there is one.</summary>
    public void LoadViewer()
    {
        var old = Content as HybridWebView;
        IViewHandler? oldHandler = old?.Handler;
        var oldView = oldHandler?.PlatformView as Android.Webkit.WebView;

        Content = new HybridWebView { HybridRoot = "wwwroot", DefaultFile = "viewer.html" };

        oldHandler?.DisconnectHandler();
        oldView?.Destroy();
    }
}
