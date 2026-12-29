using System.Reflection;
using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>The words stand alone: the library is built against no other YAAT project.</summary>
public class BorderTests
{
    [Fact]
    public void LibraryAssembly_ReferencesNoYaatAssembly()
    {
        AssemblyName[] references = typeof(NumberWords).Assembly.GetReferencedAssemblies();

        Assert.NotEmpty(references);
        Assert.DoesNotContain(references, reference => (reference.Name ?? "").StartsWith("Yaat.", StringComparison.Ordinal));
    }
}
