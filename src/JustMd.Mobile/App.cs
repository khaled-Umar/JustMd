using Microsoft.Maui.Controls.PlatformConfiguration.AndroidSpecific;
using AndroidPlatform = Microsoft.Maui.Controls.PlatformConfiguration.Android;
using Application = Microsoft.Maui.Controls.Application;

namespace JustMd.Mobile;

/// <summary>The application object. Android may recreate the window; everything worth keeping lives in <see cref="ViewerHost"/>.</summary>
public class App : Application
{
    public App()
    {
        // MAUI sets this on every new window, over what the activity declares, and its default pans the
        // window instead of reporting the keyboard's size on older Android versions.
        On<AndroidPlatform>().UseWindowSoftInputModeAdjust(WindowSoftInputModeAdjust.Resize);
    }

    protected override Window CreateWindow(IActivationState? activationState) => new(new ViewerPage());
}
