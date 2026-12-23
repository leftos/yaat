using Microsoft.Build.Locator;

namespace Yaat.LoggerMessageCodemod;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var options = CliOptions.Parse(args);
        if (options is null)
        {
            await Console.Error.WriteLineAsync(CliOptions.Usage);
            return 2;
        }

        MSBuildLocator.RegisterDefaults();
        return await Runner.RunAsync(options);
    }
}
