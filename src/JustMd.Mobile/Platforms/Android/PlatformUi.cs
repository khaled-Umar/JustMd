using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Provider;
using AndroidX.AppCompat.App;
using JustMd.Core;
using JustMd.Core.Settings;
using JustMd.Mobile.Core;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using AUri = Android.Net.Uri;

namespace JustMd.Mobile;

/// <summary>The parts of the app that are native: the document pickers, dialogs, clipboard, theme and timed saves.</summary>
internal sealed class PlatformUi : IPlatformUi
{
    public const int PickDocumentsRequest = 1;
    public const int PickSaveTargetRequest = 2;

    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private static readonly string[] MarkdownTypes = { "text/markdown", "text/x-markdown", "text/plain", "application/octet-stream" };

    private readonly Func<ViewerController?> _controller;
    private TaskCompletionSource<IReadOnlyList<DocumentRef>>? _pick;
    private TaskCompletionSource<DocumentRef?>? _saveTarget;
    private AlertDialog? _dialog;
    private bool _saveScheduled;

    /// <param name="controller">Returns the controller, or null while it is still being constructed.</param>
    public PlatformUi(Func<ViewerController?> controller)
    {
        _controller = controller;
    }

    // The application context shows the system's setting. The activity's own follows the app's theme.
    public bool IsSystemDark =>
        (Android.App.Application.Context.Resources!.Configuration!.UiMode & UiMode.NightMask) == UiMode.NightYes;

    private static Activity? Activity => Platform.CurrentActivity is { IsFinishing: false, IsDestroyed: false } activity ? activity : null;

    // ---------- documents ----------

    /// <summary>Whether <see cref="PickSaveTargetAsync"/> is waiting for an answer.</summary>
    public bool IsPickingSaveTarget => _saveTarget != null;

    /// <summary>Only one system screen can be in front.</summary>
    private bool IsPicking => _pick != null || _saveTarget != null;

    public async Task<IReadOnlyList<DocumentRef>> PickDocumentsAsync()
    {
        if (IsPicking || Activity is not Activity activity)
        {
            return Array.Empty<DocumentRef>();
        }

        // Not MAUI's FilePicker: that copies the file and loses the URI, so it could not be reopened later.
        // Many file managers report Markdown as plain text or as unknown bytes.
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("*/*");
        intent.PutExtra(Intent.ExtraMimeTypes, MarkdownTypes);
        intent.PutExtra(Intent.ExtraAllowMultiple, true);

        var pick = new TaskCompletionSource<IReadOnlyList<DocumentRef>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pick = pick;
        try
        {
            activity.StartActivityForResult(intent, PickDocumentsRequest);
        }
        catch (ActivityNotFoundException)
        {
            _pick = null;
            await AlertAsync("This device has no app for choosing files.");
            return Array.Empty<DocumentRef>();
        }

        return await pick.Task;
    }

    /// <summary>Takes a lasting permission for everything in the picker's answer. Null means cancelled.</summary>
    public static Task<IReadOnlyList<DocumentRef>> TakeDocumentsAsync(Intent? result)
    {
        var uris = new List<AUri>();
        if (result?.ClipData is ClipData clip)
        {
            for (int i = 0; i < clip.ItemCount; i++)
            {
                if (clip.GetItemAt(i)?.Uri is AUri uri)
                {
                    uris.Add(uri);
                }
            }
        }
        else if (result?.Data is AUri single)
        {
            uris.Add(single);
        }

        // Asking a cloud provider for a name can take a while.
        return Task.Run<IReadOnlyList<DocumentRef>>(() => uris.ConvertAll(TakeDocument));
    }

    /// <summary>Answers the waiting <see cref="PickDocumentsAsync"/>. False when none is waiting.</summary>
    public bool CompletePick(IReadOnlyList<DocumentRef> documents)
    {
        TaskCompletionSource<IReadOnlyList<DocumentRef>>? pick = _pick;
        _pick = null;
        return pick != null && pick.TrySetResult(documents);
    }

    public async Task<DocumentRef?> PickSaveTargetAsync(string suggestedName, bool isPlain)
    {
        if (IsPicking || Activity is not Activity activity)
        {
            return null;
        }

        var intent = new Intent(Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(isPlain ? "text/plain" : "text/markdown");
        intent.PutExtra(Intent.ExtraTitle, suggestedName);

        var pick = new TaskCompletionSource<DocumentRef?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _saveTarget = pick;
        try
        {
            activity.StartActivityForResult(intent, PickSaveTargetRequest);
        }
        catch (ActivityNotFoundException)
        {
            _saveTarget = null;
            await AlertAsync("This device has no app for saving files.");
            return null;
        }

        return await pick.Task;
    }

    /// <summary>Takes a lasting permission for the document to save to and asks for its name, which the provider may have changed.</summary>
    public static Task<DocumentRef> TakeSaveTargetAsync(AUri uri) => Task.Run(() => TakeDocument(uri));

    /// <summary>Answers the waiting <see cref="PickSaveTargetAsync"/>, if there is one. Null means cancelled.</summary>
    public void CompleteSaveTarget(DocumentRef? document)
    {
        TaskCompletionSource<DocumentRef?>? pick = _saveTarget;
        _saveTarget = null;
        pick?.TrySetResult(document);
    }

    /// <summary>
    /// Deletes a document the "save as" screen created and nothing will be written to. Only when it is
    /// really empty: that screen also returns an existing document the user agreed to replace.
    /// </summary>
    public static Task DiscardSaveTargetAsync(AUri uri) => Task.Run(() =>
    {
        try
        {
            new DocumentSource().ReadAllBytes(uri.ToString()!, 0); // throws when there is any content
            DocumentsContract.DeleteDocument(Android.App.Application.Context.ContentResolver!, uri);
        }
        catch (Exception)
        {
            // It has content, or its provider does not let it be deleted. It stays.
        }
    });

    private static DocumentRef TakeDocument(AUri uri)
    {
        // Permission for both is refused as a whole when the provider gives only one.
        if (!TryTakePermission(uri, ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission))
        {
            // If this fails too, the document can still be used until the app closes.
            TryTakePermission(uri, ActivityFlags.GrantReadUriPermission);
        }

        string key = uri.ToString()!;
        return new DocumentRef(key, new DocumentSource().GetDisplayName(key));
    }

    private static bool TryTakePermission(AUri uri, ActivityFlags modes)
    {
        try
        {
            Android.App.Application.Context.ContentResolver!.TakePersistableUriPermission(uri, modes);
            return true;
        }
        catch (Java.Lang.SecurityException)
        {
            return false;
        }
    }

    // ---------- links and clipboard ----------

    public Task<ExternalLinkChoice> ConfirmExternalLinkAsync(Uri uri, ExternalLinkInfo info) =>
        ShowDialogAsync(ExternalLinkChoice.Cancel, (context, builder, choose) =>
            ExternalLinkDialog.Build(context, builder, info, IsDark, choose));

    public bool OpenExternal(Uri uri)
    {
        var intent = new Intent(Intent.ActionView, AUri.Parse(uri.AbsoluteUri));
        intent.AddFlags(ActivityFlags.NewTask);
        try
        {
            Android.App.Application.Context.StartActivity(intent);
            return true;
        }
        catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException)
        {
            return false;
        }
    }

    public bool SetClipboardText(string text)
    {
        try
        {
            var clipboard = (ClipboardManager)Android.App.Application.Context.GetSystemService(Context.ClipboardService)!;
            clipboard.PrimaryClip = ClipData.NewPlainText("JustMd", text);
            return true;
        }
        catch (Java.Lang.Throwable)
        {
            // Android limits how much text fits in one clipboard call.
            return false;
        }
    }

    // ---------- dialogs ----------

    public Task AlertAsync(string message) =>
        ShowDialogAsync(false, (_, builder, _) => builder
            .SetMessage(message)!
            .SetPositiveButton("OK", (_, _) => { }));

    public Task<bool> ConfirmAsync(string message, string acceptLabel, string cancelLabel) =>
        ShowDialogAsync(false, (_, builder, choose) => builder
            .SetMessage(message)!
            .SetPositiveButton(acceptLabel, (_, _) => choose(true))!
            .SetNegativeButton(cancelLabel, (_, _) => { }));

    public Task<ThreeWayChoice> ConfirmThreeWayAsync(string message, string yesLabel, string noLabel, string cancelLabel) =>
        ShowDialogAsync(ThreeWayChoice.Cancel, (_, builder, choose) => builder
            .SetMessage(message)!
            .SetPositiveButton(yesLabel, (_, _) => choose(ThreeWayChoice.Yes))!
            .SetNegativeButton(noLabel, (_, _) => choose(ThreeWayChoice.No))!
            .SetNeutralButton(cancelLabel, (_, _) => { }));

    /// <summary>An activity cannot take its dialog along: close it, which answers it as cancelled.</summary>
    public void OnActivityDestroyed(Activity activity)
    {
        if (_dialog?.OwnerActivity == activity)
        {
            _dialog.Dismiss();
        }
    }

    /// <summary>Shows a dialog and completes with the chosen value, or with <paramref name="dismissed"/> on Back or a tap outside.</summary>
    private async Task<T> ShowDialogAsync<T>(T dismissed, Action<Context, AlertDialog.Builder, Action<T>> build)
    {
        if (Activity is not Activity activity)
        {
            return dismissed;
        }

        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Context context = WithNightMode(activity, IsDark);
        var builder = new AlertDialog.Builder(context);
        build(context, builder, choice => result.TrySetResult(choice));
        AlertDialog dialog = builder.Create()!;
        dialog.OwnerActivity = activity;
        dialog.DismissEvent += (_, _) =>
        {
            if (_dialog == dialog)
            {
                _dialog = null;
            }

            result.TrySetResult(dismissed);
        };
        _dialog = dialog;
        dialog.Show();
        return await result.Task;
    }

    /// <summary>
    /// The activity handles theme changes without being recreated, so its own resources can still be those of
    /// the theme it started with. Dialogs get a context in the current one.
    /// </summary>
    private static Context WithNightMode(Activity activity, bool dark)
    {
        var night = new Configuration { UiMode = dark ? UiMode.NightYes : UiMode.NightNo };
        var context = new AndroidX.AppCompat.View.ContextThemeWrapper(activity, Resource.Style.Maui_MainTheme_NoActionBar);
        context.ApplyOverrideConfiguration(night);
        return context;
    }

    // ---------- theme ----------

    private bool IsDark => _controller()?.IsDarkTheme ?? IsSystemDark;

    public void ApplyTheme(bool dark)
    {
        bool followsSystem = (_controller()?.Settings.Theme ?? ThemeMode.System) == ThemeMode.System;

        // Native dialogs and the page's prefers-color-scheme (its first paint) follow this.
        AppCompatDelegate.DefaultNightMode = followsSystem
            ? AppCompatDelegate.ModeNightFollowSystem
            : dark ? AppCompatDelegate.ModeNightYes : AppCompatDelegate.ModeNightNo;

        if (Activity is Activity activity)
        {
            SystemBars.ApplyTheme(activity, dark);
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                // Android draws the splash screen before the app runs, so it is told now for the next start.
                activity.SplashScreen.SetSplashScreenTheme(
                    followsSystem ? 0 : dark ? Resource.Style.JustMd_Splash_Dark : Resource.Style.JustMd_Splash_Light);
            }
        }
    }

    // ---------- settings ----------

    public void ScheduleSave()
    {
        if (_saveScheduled)
        {
            return;
        }

        _saveScheduled = true;
        new Android.OS.Handler(Android.OS.Looper.MainLooper!).PostDelayed(
            () =>
            {
                _saveScheduled = false;
                _controller()?.SaveSettings();
            },
            (long)SaveDelay.TotalMilliseconds);
    }
}
