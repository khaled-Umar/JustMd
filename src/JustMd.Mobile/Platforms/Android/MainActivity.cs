using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.OS;
using Android.Views;
using AndroidX.Activity;

namespace JustMd.Mobile;

/// <summary>The only activity. Forwards lifecycle events to the <see cref="ViewerHost"/>, which outlives it.</summary>
[Activity(MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop, Theme = "@style/Maui.SplashTheme",
    WindowSoftInputMode = SoftInput.AdjustResize,
    // Recreating the activity would discard the page together with the text being edited in it, so the
    // changes that can happen while it is visible are handled in place.
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.Touchscreen
        | ConfigChanges.FontScale | ConfigChanges.Locale | ConfigChanges.LayoutDirection)]
public class MainActivity : MauiAppCompatActivity
{
    private static ViewerHost Host => ViewerHost.Current;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SystemBars.KeepContentClear(this);
        SystemBars.ApplyTheme(this, Host.Controller.IsDarkTheme);

        // After the base, which adds MAUI's own callback: the one added last is asked first.
        OnBackPressedDispatcher.AddCallback(this, new BackCallback(this));
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);

        // On every rotation the base picks bar icons for the system's theme, which need not be the app's.
        SystemBars.ApplyTheme(this, Host.Controller.IsDarkTheme);

        // A web view reads the system's text size only when it is created.
        Host.Bridge.SetTextScale(newConfig.FontScale);
    }

    protected override void OnPause()
    {
        base.OnPause();

        // From here on Android may kill the process without another word.
        Host.Controller.SaveSettings();
    }

    protected override void OnStop()
    {
        base.OnStop();
        Host.OnBackground();
    }

    // Unlike OnStart, not called for an activity that is new.
    protected override void OnRestart()
    {
        base.OnRestart();
        Host.OnForeground();
    }

    protected override void OnDestroy()
    {
        Host.OnActivityDestroyed(this);
        base.OnDestroy();
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        Intent? result = resultCode == Result.Ok ? data : null;
        if (requestCode == PlatformUi.PickDocumentsRequest)
        {
            Host.OnDocumentsPicked(result);
        }
        else if (requestCode == PlatformUi.PickSaveTargetRequest)
        {
            Host.OnSaveTargetPicked(result);
        }
    }

    /// <summary>Offers the system's Back button and gesture to the controller first.</summary>
    private sealed class BackCallback : OnBackPressedCallback
    {
        private readonly MainActivity _activity;

        public BackCallback(MainActivity activity) : base(true)
        {
            _activity = activity;
        }

        public override void HandleOnBackPressed()
        {
            if (Host.OnBackPressed())
            {
                return;
            }

            // Before Android 12, Back would end the activity, and with it the page that holds the unsaved text
            // of other tabs. Newer versions only put the app in the background; this does so on all of them.
            if (_activity.MoveTaskToBack(false))
            {
                return;
            }

            // Another app's activity is below this one. Step aside, so the same Back reaches the default.
            Enabled = false;
            try
            {
                _activity.OnBackPressedDispatcher.OnBackPressed();
            }
            finally
            {
                Enabled = true; // leaving usually keeps the activity
            }
        }
    }
}
