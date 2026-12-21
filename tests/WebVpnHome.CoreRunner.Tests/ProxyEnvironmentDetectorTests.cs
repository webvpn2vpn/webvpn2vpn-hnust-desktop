using System.Net;
using System.Net.Sockets;
using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner.Tests;

public sealed class ProxyEnvironmentDetectorTests
{
    [Theory]
    [InlineData("HTTP_PROXY")]
    [InlineData("HTTPS_PROXY")]
    [InlineData("ALL_PROXY")]
    public void Detect_ProxyEnvironmentVariable_DisablesLocalProxy(string name)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [name] = "http://127.0.0.1:8888"
        };
        var detector = new ProxyEnvironmentDetector(
            getEnvironmentVariable: key => env.TryGetValue(key, out var value) ? value : null,
            isSystemProxyEnabled: () => false,
            isPortOccupied: _ => false);

        var result = detector.Detect(10808);

        Assert.True(result.Disabled);
        Assert.NotNull(result.Reason);
        Assert.Contains("环境变量", result.Reason);
        Assert.Contains(name, result.Reason);
        Assert.Contains("已禁用本地代理", result.Reason);
        Assert.Contains("仅保留端口映射", result.Reason);
        Assert.Equal("environment:" + name, result.Source);
    }

    [Theory]
    [InlineData("http_proxy")]
    [InlineData("https_proxy")]
    [InlineData("all_proxy")]
    public void Detect_LowercaseProxyEnvironmentVariable_IsCaseInsensitive(string name)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [name] = "http://127.0.0.1:8888"
        };
        var detector = new ProxyEnvironmentDetector(
            getEnvironmentVariable: key => env.TryGetValue(key, out var value) ? value : null,
            isSystemProxyEnabled: () => false,
            isPortOccupied: _ => false);

        var result = detector.Detect();

        Assert.True(result.Disabled);
        Assert.Contains("环境变量", result.Reason);
    }

    [Fact]
    public void Detect_EmptyProxyEnvironmentVariables_AreIgnored()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HTTP_PROXY"] = "   ",
            ["HTTPS_PROXY"] = "",
            ["ALL_PROXY"] = " "
        };
        var detector = new ProxyEnvironmentDetector(
            getEnvironmentVariable: key => env.TryGetValue(key, out var value) ? value : null,
            isSystemProxyEnabled: () => false,
            isPortOccupied: _ => false);

        var result = detector.Detect(10808);

        Assert.False(result.Disabled);
        Assert.Null(result.Reason);
        Assert.Null(result.Source);
    }

    [Fact]
    public void Detect_SystemProxyEnabled_DisablesLocalProxy()
    {
        var detector = new ProxyEnvironmentDetector(
            getEnvironmentVariable: _ => null,
            isSystemProxyEnabled: () => true,
            isPortOccupied: _ => false);

        var result = detector.Detect(10808);

        Assert.True(result.Disabled);
        Assert.Contains("系统代理", result.Reason);
        Assert.Contains("已禁用本地代理", result.Reason);
        Assert.Equal("system-proxy", result.Source);
    }

    [Fact]
    public void Detect_OccupiedPort_DisablesLocalProxy()
    {
        var detector = new ProxyEnvironmentDetector(
            getEnvironmentVariable: _ => null,
            isSystemProxyEnabled: () => false,
            isPortOccupied: port => port == 10809);

        var result = detector.Detect(10809);

        Assert.True(result.Disabled);
        Assert.Contains("10809", result.Reason);
        Assert.Contains("端口", result.Reason);
        Assert.Contains("已禁用本地代理", result.Reason);
        Assert.Equal("port:10809", result.Source);
    }

    [Fact]
    public void Detect_NoProxyEnvironment_AllowsLocalProxy()
    {
        var detector = new ProxyEnvironmentDetector(
            getEnvironmentVariable: _ => null,
            isSystemProxyEnabled: () => false,
            isPortOccupied: _ => false);

        var result = detector.Detect(10808);

        Assert.False(result.Disabled);
        Assert.Null(result.Reason);
        Assert.Null(result.Source);
    }

    [Fact]
    public void Detect_RealTcpListenerOccupiedPort_DisablesLocalProxy()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try
        {
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            var detector = new ProxyEnvironmentDetector(
                getEnvironmentVariable: _ => null,
                isSystemProxyEnabled: () => false);

            var result = detector.Detect(port);

            Assert.True(result.Disabled);
            Assert.Contains("端口", result.Reason);
            Assert.Contains(port.ToString(), result.Reason);
        }
        finally
        {
            probe.Stop();
        }
    }

    [Fact]
    public void DefaultWindowsSystemProxyProbe_DoesNotThrow()
    {
        _ = ProxyEnvironmentDetector.ReadWindowsSystemProxyEnabled();
    }
}
