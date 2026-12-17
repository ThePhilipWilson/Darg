using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;
using Darg.Mobile;

namespace Darg.Android;

[Activity(
    Label = "Darg",
    Name = "uk.co.philipwilson.darg.MainActivity",
    Theme = "@style/DargTheme",
    Icon = "@mipmap/ic_launcher",
    RoundIcon = "@mipmap/ic_launcher_round",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataScheme = "darg", DataHost = "pair")]
public class MainActivity : AvaloniaMainActivity
{
    AndroidVoice? _voice;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        App.Scanner = () => Scanner.Scan(this);
        App.DeviceName = Build.Model is { Length: > 0 } m ? m : "Android phone";
        base.OnCreate(savedInstanceState);
        Voice.Input = _voice = new AndroidVoice(this);
        HandleLink(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleLink(intent);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == AndroidVoice.RequestCode) _voice?.Result(resultCode, data);
    }

    static void HandleLink(Intent? intent)
    {
        if (intent?.Action == Intent.ActionView && intent.DataString is { } link && link.StartsWith("darg://", StringComparison.OrdinalIgnoreCase))
            App.OpenLink(link);
    }
}
