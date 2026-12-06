using Velopack;

namespace NovaCommander;

public static class Program
{
    /// <summary>Custom entry point: Velopack runs first (it may exit during install/update), then WPF</summary>
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
