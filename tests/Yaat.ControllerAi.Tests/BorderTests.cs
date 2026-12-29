using System.Reflection;
using Xunit;
using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Tests;

/// <summary>The core stands alone: it is built against no other YAAT project.</summary>
public class BorderTests
{
    [Fact]
    public void CoreAssembly_ReferencesNoYaatAssembly()
    {
        AssemblyName[] references = typeof(TrafficPicture).Assembly.GetReferencedAssemblies();

        Assert.NotEmpty(references);
        Assert.DoesNotContain(references, reference => (reference.Name ?? "").StartsWith("Yaat.", StringComparison.Ordinal));
    }
}
