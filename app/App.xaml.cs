using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Lumina.Data;
using Microsoft.Win32;

namespace AetherFrame;

public partial class App : Application
{
    static readonly Mutex Single = new(false, "AetherFrame");

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["prepare-scenes", .. var folders]) Environment.Exit(ShareScenes.Run(folders));
        if (e.Args is ["pictures", .. var wanted]) Environment.Exit(Pictures.Run(wanted));
        if (e.Args is ["--help" or "-h" or "/?", ..]) Environment.Exit(Pictures.Run(["--help"]));      // not a window
        if (e.Args is ["update", var studio])      // the new version, started by the old one
        {
            UseTeal(Resources);
            base.OnStartup(e);
            if (int.TryParse(studio, out int id) && Updates.RootOf(AppContext.BaseDirectory) is { } root) new UpdateWindow(id, root).Show();
            else Shutdown(1);
            return;
        }
        if (!Single.WaitOne(0)) { Shutdown(); return; }
        var updates = Updates.For(AppContext.BaseDirectory);
        if (e.Args is not ["over", ..] && PutInPlace(updates)) { Shutdown(); return; }
        DispatcherUnhandledException += (_, x) =>
        {
            MessageBox.Show(x.Exception.Message, "AetherFrame");
            x.Handled = true;
            if (!Windows.OfType<Window>().Any(w => w.IsVisible)) Environment.Exit(1);      // unseen, it would keep the studio from starting again
        };
        UseTeal(Resources);
        GameFiles.Names = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch { "fr" => Language.French, "de" => Language.German, "ja" => Language.Japanese, _ => Language.English };
        base.OnStartup(e);
        var saved = Saved.Read(AppContext.BaseDirectory);
        if (!GameFiles.UseFolder(saved.Game))
        {
            var dialog = new OpenFolderDialog { Title = "Choose your installed FINAL FANTASY XIV folder (or its game or sqpack folder)" };
            while (true)
            {
                if (dialog.ShowDialog() != true) { Shutdown(); return; }
                if (GameFiles.UseFolder(dialog.FolderName)) break;
                MessageBox.Show("The game data was not found there. Choose the folder for the full game installation.", "AetherFrame");
            }
        }
        saved.Game = GameFiles.Folder;
        var window = new MainWindow(saved, updates);
        if (e.Args is ["over", var installer, ..] && int.TryParse(installer, out int over)) WindowPlace.Of(over)?.Give(window);     // after an update
        window.Show();
    }

    /// <summary>
    /// What was downloaded in an earlier session replaces this version now, before the engine starts. Pictures go first.
    /// Not in a studio that an installing window opens: that one shows the version its user has just been told.
    /// </summary>
    static bool PutInPlace(Updates? updates)
    {
        try
        {
            if (updates?.Kept() is not { } kept || updates.InUse(true)) return false;
            Task.Run(() => updates.HandOver(kept.Stage)).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception) { return false; }     // the studio offers it again
    }

    /// <summary>Replaces the Windows accent colour with the icon's.</summary>
    void UseTeal(ResourceDictionary theme)
    {
        Color[] accents = [SystemColors.AccentColor, SystemColors.AccentColorLight1, SystemColors.AccentColorLight2, SystemColors.AccentColorLight3];
        Color Teal(Color c) => accents.Contains(Color.FromRgb(c.R, c.G, c.B)) ? Color.FromArgb(c.A, 0x90, 0xDD, 0xD9) : c;
        foreach (var inner in theme.MergedDictionaries.ToList()) UseTeal(inner);
        foreach (object key in theme.Keys.Cast<object>().ToList())
            if (theme[key] is SolidColorBrush brush && Teal(brush.Color) != brush.Color)
                Resources[key] = new SolidColorBrush(Teal(brush.Color)) { Opacity = brush.Opacity };
            else if (theme[key] is LinearGradientBrush line && line.GradientStops.Any(s => Teal(s.Color) != s.Color))       // under text boxes
            {
                line = line.Clone();
                foreach (var stop in line.GradientStops) stop.Color = Teal(stop.Color);
                Resources[key] = line;
            }
    }
}
