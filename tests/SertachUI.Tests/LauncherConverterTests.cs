using System.Globalization;
using SertachUI.Services;
using Xunit;

namespace SertachUI.Tests;

public sealed class LauncherConverterTests
{
    private static CurrencyRatesCache SampleRates() => new()
    {
        Target = "TRY",
        FetchedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        Series = new Dictionary<string, CurrencyTickerSeries>(StringComparer.OrdinalIgnoreCase)
        {
            ["USD"] = new() { Rate = 35.0 },
            ["EUR"] = new() { Rate = 38.5 },
            ["GBP"] = new() { Rate = 44.0 },
            ["TRY"] = new() { Rate = 1.0 },
        },
    };

    [Fact]
    public void TryEvaluateMath_ComputesArithmetic()
    {
        Assert.True(LauncherIndexService.TryEvaluateMath("(12 + 8) * 3", out string res));
        Assert.Contains("60", res);
    }

    [Theory]
    [InlineData("100 usd to try", "TRY")]
    [InlineData("70 try usd", "USD")]
    [InlineData("$10 eur", "EUR")]
    public void TryConvert_CurrencyConversions_Work(string query, string expectedUnit)
    {
        bool ok = LauncherConverterService.TryConvert(query, SampleRates(), out var result);
        Assert.True(ok);
        Assert.EndsWith(expectedUnit, result.DisplayValue);
    }

    [Theory]
    [InlineData("10 km to mi", "mi")]
    [InlineData("5 kg to lb", "lb")]
    [InlineData("100 c to f", "°F")]
    [InlineData("2 gb to mb", "MB")]
    [InlineData("1 gal to l", "L")]
    public void TryConvert_UnitConversions_Work(string query, string expectedUnit)
    {
        bool ok = LauncherConverterService.TryConvert(query, SampleRates(), out var result);
        Assert.True(ok);
        Assert.EndsWith(expectedUnit, result.DisplayValue);
    }

    [Fact]
    public void TryConvert_TemperatureFreezingAndBoiling()
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            Assert.True(LauncherConverterService.TryConvert("0 c to f", null, out var freezing));
            Assert.Equal("32 °F", freezing.DisplayValue);

            Assert.True(LauncherConverterService.TryConvert("100 c to k", null, out var boiling));
            Assert.Contains("373", boiling.DisplayValue);
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void TryConvert_RegularAppQuery_ReturnsFalse()
    {
        Assert.False(LauncherConverterService.TryConvert("chrome", SampleRates(), out _));
        Assert.False(LauncherConverterService.TryConvert("hello world", SampleRates(), out _));
    }
}
