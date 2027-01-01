using Android.OS;
using Android.Webkit;
using AWebView = Android.Webkit.WebView;

namespace JustMd.Mobile;

/// <summary>Refuses everything a page can ask the app for: permissions, windows, files and script dialogs.</summary>
internal sealed class ViewerChromeClient : WebChromeClient
{
    public override void OnPermissionRequest(PermissionRequest? request) => request?.Deny();

    public override void OnGeolocationPermissionsShowPrompt(string? origin, GeolocationPermissions.ICallback? callback) =>
        callback?.Invoke(origin, false, false);

    public override bool OnCreateWindow(AWebView? view, bool isDialog, bool isUserGesture, Message? resultMsg) => false;

    public override bool OnShowFileChooser(AWebView? webView, IValueCallback? filePathCallback, FileChooserParams? fileChooserParams)
    {
        filePathCallback?.OnReceiveValue(null);
        return true;
    }

    public override bool OnJsAlert(AWebView? view, string? url, string? message, JsResult? result) => Cancel(result);

    public override bool OnJsConfirm(AWebView? view, string? url, string? message, JsResult? result) => Cancel(result);

    public override bool OnJsPrompt(AWebView? view, string? url, string? message, string? defaultValue, JsPromptResult? result) => Cancel(result);

    private static bool Cancel(JsResult? result)
    {
        result?.Cancel();
        return true;
    }
}
