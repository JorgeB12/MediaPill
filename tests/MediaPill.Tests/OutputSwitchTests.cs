using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class OutputSwitchTests
{
    private const string Endpoint = "{0.0.0.00000000}.{12d45d89-4b5b-450d-b4c4-8d2a98921350}";

    [Fact]
    public void ExtractsRenderEndpointFromInterface()
    {
        Assert.Equal(Endpoint, OutputSwitch.EndpointId(@"\\?\SWD#MMDEVAPI#" + Endpoint + "#{e6327cad-dcec-4949-ae8a-991e976a79d2}"));
        Assert.Equal(Endpoint, OutputSwitch.EndpointId(Endpoint));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Headphones")]
    [InlineData("{0.0.0.00000000}.invalid")]
    [InlineData("{0.0.1.00000000}.{12d45d89-4b5b-450d-b4c4-8d2a98921350}")]
    public void RejectsCaptureAndInvalidIds(string id) => Assert.Null(OutputSwitch.EndpointId(id));
}
