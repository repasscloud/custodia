#if CUSTODIA_DEMO
namespace Custodia.Infrastructure.Licensing;

/// <summary>Accepts only deploy/demo/demo-licence.json. The matching private key was discarded after signing it.</summary>
public static class DemoKey
{
    public static readonly TrustedKey Value = new("custodia-demo-2026", "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE2q9Qf57dl4AhaPBT6lOCGaMUUV4yR9++QISqjkISAjxLfNBe9SvPZ48ERBBm1REaAjWmLp0Q2dNKysZK5kdcXw==");
}
#endif
