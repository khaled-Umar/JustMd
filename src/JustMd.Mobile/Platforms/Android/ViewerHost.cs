using Android.App;
using Android.Content;
using JustMd.Core.Settings;
using JustMd.Core.Tabs;
using JustMd.Mobile.Core;
using AUri = Android.Net.Uri;

namespace JustMd.Mobile;

/// <summary>
/// Wires the <see cref="ViewerController"/> to Android. One per process: it outlives the activity and the
/// web view, so the open tabs survive both being recreated.
/// </summary>
public sealed class ViewerHost
{
    private const string LogTag = "JustMd";

    public ViewerHost()
    {
        var store = new SettingsStore(Path.Combine(FileSystem.AppDataDirectory, "settings.json"), DocumentKeys.FilePathsAndContentUris);
        Bridge = new PageBridge(json => Run(() => Controller!.HandleMessageAsync(json)));
        Ui = new PlatformUi(() => Controller);
        Controller = new ViewerController(store, new DocumentSource(), Bridge, Ui,
            new DraftStore(Path.Combine(FileSystem.AppDataDirectory, "drafts")));

        // Before any activity exists, so its web view already starts in the right theme.
        Ui.ApplyTheme(Controller.IsDarkTheme);
    }

    /// <summary>The host of this process.</summary>
    public static ViewerHost Current => IPlatformApplication.Current!.Services.GetRequiredService<ViewerHost>();

    public ViewerController Controller { get; }

    internal PageBridge Bridge { get; }

    internal PlatformUi Ui { get; }

    /// <summary>The system configuration changed; only light/dark is of interest.</summary>
    public void OnSystemConfigurationChanged() => Controller.OnSystemThemeChanged();

    /// <summary>The system picker closed. <paramref name="result"/> is null when it was cancelled.</summary>
    public void OnDocumentsPicked(Intent? result) => Run(async () =>
    {
        IReadOnlyList<DocumentRef> documents = await PlatformUi.TakeDocumentsAsync(result);

        // Android may kill the app while the picker is in front. Then nobody is waiting for the answer any more.
        if (!Ui.CompletePick(documents) && documents.Count > 0)
        {
            await Controller.OpenDocumentsAsync(documents);
        }
    });

    /// <summary>The system "save as" screen closed. <paramref name="result"/> is null when it was cancelled.</summary>
    public void OnSaveTargetPicked(Intent? result) => Run(async () =>
    {
        if (result?.Data is not AUri uri)
        {
            Ui.CompleteSaveTarget(null);
        }
        else if (Ui.IsPickingSaveTarget)
        {
            Ui.CompleteSaveTarget(await PlatformUi.TakeSaveTargetAsync(uri));
        }
        else
        {
            // Android killed the app while that screen was in front, so there is nothing to write into the
            // document it has just created.
            await PlatformUi.DiscardSaveTargetAsync(uri);
        }
    });

    /// <summary>Whether the controller took the system's Back. If it fails, Back does what it normally does: nobody may get stuck in the app.</summary>
    public bool OnBackPressed()
    {
        try
        {
            return Controller.OnBackPressed();
        }
        catch (Exception ex)
        {
            LogFailure(ex);
            return false;
        }
    }

    /// <summary>The app is no longer in front.</summary>
    public void OnBackground() => Run(Controller.OnBackgroundAsync);

    /// <summary>The app is in front again.</summary>
    public void OnForeground() => Run(Controller.OnForegroundAsync);

    /// <summary>The activity goes away, and its dialog and its page with it.</summary>
    public void OnActivityDestroyed(Activity activity)
    {
        Ui.OnActivityDestroyed(activity);
        if (Bridge.IsPageIn(activity))
        {
            Controller.OnPageLost();
        }
    }

    /// <summary>Runs work nobody awaits. A failure is logged, never thrown into Android's event loop.</summary>
    private static async void Run(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            LogFailure(ex);
        }
    }

    private static void LogFailure(Exception ex) => Android.Util.Log.Error(LogTag, ex.ToString());
}
