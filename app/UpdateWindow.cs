using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AetherFrame;

/// <summary>What the new version shows while it takes the place of the old one.</summary>
sealed class UpdateWindow : Window
{
    readonly CancellationTokenSource stop = new();
    readonly TextBlock text = new() { Text = "Updating AetherFrame…", FontSize = 16, TextWrapping = TextWrapping.Wrap };
    readonly Button cancel = new() { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Hidden };

    public UpdateWindow(int studio, string root)
    {
        (Title, Width, SizeToContent, ResizeMode, WindowStartupLocation) = ("AetherFrame", 440, SizeToContent.Height, ResizeMode.NoResize, WindowStartupLocation.CenterScreen);
        Content = new StackPanel { Margin = new(20), Children = { text, new ProgressBar { IsIndeterminate = true, Margin = new(0, 16, 0, 16) }, cancel } };
        cancel.Click += (_, _) => stop.Cancel();
        Closing += (_, e) => { stop.Cancel(); e.Cancel = !finished; };
        Loaded += (_, _) => Run(studio, root);
    }

    bool finished;

    async void Run(int studio, string root)
    {
        bool open = true;
        try
        {
            string was = Updates.ProgramIn(root);
            var waiting = Updates.WaitFor(studio, root, stop.Token);
            if (await Task.WhenAny(waiting, Task.Delay(8000)) != waiting)
            {
                text.Text = "AetherFrame is still in use, by a picture run perhaps. The update goes on when that has finished.";
                cancel.Visibility = Visibility.Visible;
            }
            var program = await waiting;
            (text.Text, cancel.Visibility) = ("Updating AetherFrame…", Visibility.Hidden);
            string stage = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.FullName;
            open = await Task.Run(() => Updates.Install(root, stage, was, program));      // or another update did, and opened the studio
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { MessageBox.Show(this, $"The update didn't work, and the version you had is back.\n\n{e.Message}", "AetherFrame"); }
        finished = true;
        try { if (open) Process.Start(new ProcessStartInfo(Path.Combine(root, Updates.Program)) { WorkingDirectory = root }); }
        catch (Exception e) { MessageBox.Show(this, $"AetherFrame can't be opened.\n\n{e.Message}", "AetherFrame"); }
        Close();
    }
}
