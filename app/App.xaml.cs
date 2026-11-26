using Microsoft.UI.Xaml;

namespace WiiUDownloader;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            try
            {
                Directory.CreateDirectory(Store.Folder);
                File.AppendAllText(Path.Combine(Store.Folder, "crash.log"), $"{DateTime.Now:s} {e.Exception}\n");
            }
            catch (IOException) { }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
