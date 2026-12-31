using SherpaOnnx;

namespace Yaat.SpeechSandbox;

/// <summary>
/// The <c>--sherpa-smoke</c> mode: proves the sherpa-onnx native library loads and runs on this machine. It needs no model,
/// so a release check can run it on hardware that has none.
/// </summary>
public static class SherpaSmoke
{
    /// <summary>Prints the native library's version and returns 0; on any load failure prints the exception and returns 1.</summary>
    public static int Run()
    {
        try
        {
            // Each property calls into the native C API, so reading it fails unless the library loaded.
            Console.WriteLine($"sherpa-onnx {VersionInfo.Version} (onnxruntime {VersionInfo.OnnxruntimeVersion})");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FATAL: the sherpa-onnx native library did not load: {ex}");
            return 1;
        }
    }
}
