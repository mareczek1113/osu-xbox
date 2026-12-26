using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace UwpOsu;

sealed partial class App : Application
{
    public static string PointerMode { get; private set; } = "hybrid";

    public App()
    {
        InitializeComponent();

        // A fatal XAML error (0xc000027b) otherwise leaves no trace; this records what the runtime says before the process dies.
        UnhandledException += (_, e) =>
        {
            try
            {
                string status = System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "status.txt");
                System.IO.File.AppendAllText(status, $"{System.DateTime.Now:HH:mm:ss.fff} UNHANDLED: {e.Message} | {e.Exception}\n");
            }
            catch
            {
            }
        };

        try
        {
            string path = System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "pointer.txt");

            if (System.IO.File.Exists(path))
            {
                string mode = System.IO.File.ReadAllText(path).Trim().ToLowerInvariant();

                if (mode == "pad" || mode == "system" || mode == "hybrid")
                    PointerMode = mode;
            }
            else
                System.IO.File.WriteAllText(path, "hybrid\n");
        }
        catch
        {
            // Keep the default.
        }

        // Only "pad" switches the console's pointer off.
        RequiresPointerMode = PointerMode == "pad" ? ApplicationRequiresPointerMode.WhenRequested : ApplicationRequiresPointerMode.Auto;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs e)
    {
        if (Window.Current.Content is not Frame)
            Window.Current.Content = new Frame();

        var frame = (Frame)Window.Current.Content;

        if (frame.Content == null)
            frame.Navigate(typeof(MainPage), e.Arguments);

        Window.Current.Activate();
    }
}
