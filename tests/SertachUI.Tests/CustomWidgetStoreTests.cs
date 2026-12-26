using System.Net;
using SertachUI.Services;
using Xunit;

namespace SertachUI.Tests;

public sealed class CustomWidgetStoreTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.16.0.5", true)]
    [InlineData("192.168.1.10", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("1.1.1.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("93.184.216.34", false)]
    public void IsBlockedIpAddress_ValidatesPrivateAndPublicRanges(string ipText, bool expectedBlocked)
    {
        var ip = IPAddress.Parse(ipText);
        Assert.Equal(expectedBlocked, CustomWidgetStore.IsBlockedIpAddress(ip));
    }

    [Theory]
    [InlineData("https://api.example.com/data.json", true)]
    [InlineData("http://example.org/status", true)]
    [InlineData("http://localhost/admin", false)]
    [InlineData("http://127.0.0.1:8080/metrics", false)]
    [InlineData("http://169.254.169.254/latest/meta-data/", false)]
    [InlineData("http://printer.local/status", false)]
    [InlineData("http://service.internal/api", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("javascript:alert(1)", false)]
    public void IsSafeHttpUrl_BlocksSsrfAndNonHttpSchemes(string url, bool expectedSafe)
    {
        Assert.Equal(expectedSafe, CustomWidgetStore.IsSafeHttpUrl(url));
    }

    [Theory]
    [InlineData("ms-settings:display", true)]
    [InlineData("ms-settings:network-wifi", true)]
    [InlineData("https://example.com", true)]
    [InlineData("ms-settings:display?foo=bar", false)]
    [InlineData("ms-settings:../evil", false)]
    [InlineData("cmd.exe", false)]
    public void IsSafeActionUrl_AllowsSafeSettingsAndPublicUrls(string url, bool expectedSafe)
    {
        Assert.Equal(expectedSafe, CustomWidgetStore.IsSafeActionUrl(url));
    }

    [Fact]
    public void TryParseJson_ValidWidget_Succeeds()
    {
        const string json = """
        {
          "name": "Clock Test",
          "size": "1x1",
          "elements": [
            { "type": "text", "text": "{{time.HH:mm}}", "size": 24 }
          ]
        }
        """;

        bool ok = CustomWidgetStore.TryParseJson(json, out var def, out string? error);
        Assert.True(ok, error);
        Assert.NotNull(def);
        Assert.Equal("Clock Test", def!.Name);
        Assert.Equal("1x1", def.Size);
    }

    [Fact]
    public void TryParseJson_OversizedPayload_IsRejected()
    {
        string big = "{\"name\":\"Big\",\"elements\":[{\"type\":\"text\",\"text\":\"" + new string('a', CustomWidgetStore.MaxJsonBytes + 100) + "\"}]}";
        Assert.False(CustomWidgetStore.TryParseJson(big, out _, out _));
    }

    [Fact]
    public void TryParseJson_TooManyElements_IsRejected()
    {
        var items = Enumerable.Range(0, 130).Select(i => $"{{\"type\":\"text\",\"text\":\"{i}\"}}");
        string json = $"{{\"name\":\"Many\",\"elements\":[{string.Join(',', items)}]}}";
        Assert.False(CustomWidgetStore.TryParseJson(json, out _, out _));
    }

    [Fact]
    public void TryParseJson_ExcessiveNestingDepth_IsRejected()
    {
        string inner = "{\"type\":\"text\",\"text\":\"deep\"}";
        for (int i = 0; i < 10; i++)
            inner = $"{{\"type\":\"stack\",\"items\":[{inner}]}}";
        string json = $"{{\"name\":\"Deep\",\"elements\":[{inner}]}}";
        Assert.False(CustomWidgetStore.TryParseJson(json, out _, out _));
    }

    [Fact]
    public void TryParseJson_OutOfRangeDimensions_AreRejected()
    {
        const string json = """
        {
          "name": "Huge",
          "elements": [
            { "type": "spacer", "width": 9999 }
          ]
        }
        """;
        Assert.False(CustomWidgetStore.TryParseJson(json, out _, out _));
    }
}
