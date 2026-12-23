using Xunit;

namespace Custodia.UnitTests;

public sealed class LayeringTests
{
    // The domain must stay free of EF Core and ASP.NET so its rules can be reused and tested alone.
    [Fact]
    public void Domain_does_not_reference_infrastructure_or_frameworks()
    {
        var references = System.Reflection.Assembly.Load("Custodia.Domain").GetReferencedAssemblies();
        Assert.DoesNotContain(references, r =>
            r.Name!.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
            r.Name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) ||
            r.Name.StartsWith("Custodia.", StringComparison.Ordinal));
    }
}
