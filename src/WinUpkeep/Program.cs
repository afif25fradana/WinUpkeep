using System.Runtime.CompilerServices;
using WinUpkeep.Core.Services;
using WinUpkeep.Ipc;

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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunElevatedWorker(string[] args)
    {
        var handler = new ElevatedWorkerHandler(new WinGetExecutionService(new ProcessRunner()));
        return handler.RunFromArgsAsync(args).GetAwaiter().GetResult();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunGuiApplication()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
