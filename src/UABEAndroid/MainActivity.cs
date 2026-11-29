using System.Globalization;
using System.IO;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Avalonia;
using Avalonia.Android;

namespace UABEAndroid
{
    [Activity(
        Label = "UABE Android",
        Theme = "@style/AppTheme",
        MainLauncher = true,
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout |
                               ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode)]
    public class MainActivity : AvaloniaMainActivity<App>
    {
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            // Os dumps usam ponto decimal. Sem isto, um telemóvel em português lê "1.5" como 15.
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

            App.WorkDirectory = Path.Combine(CacheDir!.AbsolutePath, "work");
            App.ClassDataPath = Path.Combine(FilesDir!.AbsolutePath, "classdata.tpk");

            using (Stream input = Assets!.Open("classdata.tpk"))
            using (FileStream output = File.Create(App.ClassDataPath))
            {
                input.CopyTo(output);
            }

            base.OnCreate(savedInstanceState);
        }

        protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        {
            return base.CustomizeAppBuilder(builder).WithInterFont();
        }
    }
}
