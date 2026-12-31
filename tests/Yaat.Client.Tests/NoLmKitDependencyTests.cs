using System.Reflection;
using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

/// <summary>The client neither references LM-Kit nor ships any of its files.</summary>
public sealed class NoLmKitDependencyTests
{
    [Fact]
    public void ClientAssembly_ReferencesNoLmKitAssembly()
    {
        AssemblyName[] referenced = typeof(SpeechRecognitionService).Assembly.GetReferencedAssemblies();

        Assert.DoesNotContain(referenced, name => (name.Name ?? "").StartsWith("LM-Kit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TestOutput_HoldsNoLmKitFile()
    {
        IEnumerable<string> found = Directory.EnumerateFiles(AppContext.BaseDirectory, "LM-Kit*", SearchOption.AllDirectories);

        Assert.Empty(found);
    }
}
