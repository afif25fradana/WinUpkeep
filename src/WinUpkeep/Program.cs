using System.Runtime.CompilerServices;

namespace WinUpkeep;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--elevated-worker", StringComparison.Ordinal))
        {
            return RunElevatedWorker(args);
        }

        return RunGuiApplication();
    }

    private static int RunElevatedWorker(string[] args)
    {
        Console.Error.WriteLine($"Elevated worker mode is unavailable in Milestone 1 scaffold (received {args.Length} argument(s)).");
        return 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunGuiApplication()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
