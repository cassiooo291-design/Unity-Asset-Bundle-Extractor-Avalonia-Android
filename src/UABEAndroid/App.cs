using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace UABEAndroid
{
    public class App : Application
    {
        public static string WorkDirectory { get; set; } = "";
        public static string ClassDataPath { get; set; } = "";

        public override void Initialize()
        {
            FluentTheme theme = new FluentTheme();
            theme.Palettes.Add(ThemeVariant.Dark, new ColorPaletteResources { Accent = Ui.AccentColor });
            Styles.Add(theme);
            RequestedThemeVariant = ThemeVariant.Dark;
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
            {
                singleView.MainView = new MainView();
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}
