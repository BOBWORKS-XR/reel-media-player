namespace Reel;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var folder=AppContext.BaseDirectory;
        if(!DependencyInstaller.Ready(folder))
        {
            using var setup=new SetupWindow();
            if(setup.ShowDialog()!=DialogResult.OK)return;
        }
        OpenPlayer(args);
    }

    // Keep LibVLCSharp out of the first-run method's type resolution.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void OpenPlayer(string[] args)
    {
        using var form=new MainWindow(args);
        Application.Run(form);
    }
}

