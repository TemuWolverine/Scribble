using System;
using Avalonia;
using Scribble.Integration;

namespace Scribble.Desktop;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        if (WindowsPenDisplayMapper.TryParseHelperArguments(args, out string? monitorDeviceName, out string? resultFilePath))
        {
            Environment.ExitCode = WindowsPenDisplayMapper.RunElevatedHelper(monitorDeviceName!, resultFilePath!);
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
