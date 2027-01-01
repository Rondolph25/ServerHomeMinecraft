using Android.App;
using Android.Content.PM;
using Android.OS;

namespace ServerHomeMobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // Les demandes d'autofill/assist plantent quand la console change de texte en même temps.
        Window?.DecorView.ImportantForAutofill = Android.Views.ImportantForAutofill.NoExcludeDescendants;
    }
}
