using Android.App;
using Android.Content.Res;
using Android.Runtime;

namespace JustMd.Mobile;

/// <summary>The Android application. Creates the <see cref="ViewerHost"/> before any activity exists.</summary>
[Application]
public class MainApplication : MauiApplication
{
    private ViewerHost? _host;

    public MainApplication(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership)
    {
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public override void OnCreate()
    {
        base.OnCreate();

        // Created here so the night mode is set before the activity and its web view read it.
        _host = ViewerHost.Current;
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);

        // The application sees the system's own setting; an activity sees the app's override of it.
        _host?.OnSystemConfigurationChanged();
    }
}
