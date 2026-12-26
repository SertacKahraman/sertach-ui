using System.Globalization;
using System.Text.RegularExpressions;

namespace SertachUI.Services;

internal sealed record ConversionResult(
    string DisplayValue,
    string CopyValue,
    string Subtitle,
    string Glyph);

/// <summary>
/// Pure static inline currency and unit converter for the Launcher.
/// Zero allocations on non-matching queries after regex short-circuit; easily unit-testable.
/// </summary>
internal static class LauncherConverterService
{
    private static readonly Regex ConvertRegex = new(
        @"^(?<sym>[€$£₺])?\s*(?<val>\d+(?:[.,]\d+)?)\s*(?(sym)|(?<from>[a-zA-Z°€$£₺]+)\s*)(?:to|in|->|=)?\s*(?<to>[a-zA-Z°€$£₺]+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> CurrencyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["usd"] = "USD",
        ["$"] = "USD",
        ["eur"] = "EUR",
        ["€"] = "EUR",
        ["gbp"] = "GBP",
        ["£"] = "GBP",
        ["try"] = "TRY",
        ["tl"] = "TRY",
        ["₺"] = "TRY",
    };

    // Factor to base unit per category
    private static readonly Dictionary<string, (string Category, double ToBase, string Label)> Units =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // Length (base: meter)
            ["mm"] = ("len", 0.001, "mm"),
            ["cm"] = ("len", 0.01, "cm"),
            ["m"] = ("len", 1.0, "m"),
            ["km"] = ("len", 1000.0, "km"),
            ["in"] = ("len", 0.0254, "in"),
            ["inch"] = ("len", 0.0254, "in"),
            ["inches"] = ("len", 0.0254, "in"),
            ["ft"] = ("len", 0.3048, "ft"),
            ["feet"] = ("len", 0.3048, "ft"),
            ["foot"] = ("len", 0.3048, "ft"),
            ["yd"] = ("len", 0.9144, "yd"),
            ["mi"] = ("len", 1609.344, "mi"),
            ["mile"] = ("len", 1609.344, "mi"),
            ["miles"] = ("len", 1609.344, "mi"),

            // Weight / Mass (base: gram)
            ["mg"] = ("mass", 0.001, "mg"),
            ["g"] = ("mass", 1.0, "g"),
            ["kg"] = ("mass", 1000.0, "kg"),
            ["t"] = ("mass", 1_000_000.0, "t"),
            ["ton"] = ("mass", 1_000_000.0, "t"),
            ["oz"] = ("mass", 28.349523125, "oz"),
            ["lb"] = ("mass", 453.59237, "lb"),
            ["lbs"] = ("mass", 453.59237, "lb"),

            // Data (base: byte, 1024-based)
            ["b"] = ("data", 1.0, "B"),
            ["kb"] = ("data", 1024.0, "KB"),
            ["mb"] = ("data", 1024.0 * 1024.0, "MB"),
            ["gb"] = ("data", 1024.0 * 1024.0 * 1024.0, "GB"),
            ["tb"] = ("data", 1024.0 * 1024.0 * 1024.0 * 1024.0, "TB"),

            // Volume (base: liter)
            ["ml"] = ("vol", 0.001, "ml"),
            ["l"] = ("vol", 1.0, "L"),
            ["lt"] = ("vol", 1.0, "L"),
            ["gal"] = ("vol", 3.785411784, "gal"),
            ["ozfl"] = ("vol", 0.0295735295625, "fl oz"),
            ["floz"] = ("vol", 0.0295735295625, "fl oz"),
            ["cup"] = ("vol", 0.2365882365, "cup"),
        };

    private static readonly Dictionary<string, string> TempAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["c"] = "C",
        ["°c"] = "C",
        ["celsius"] = "C",
        ["f"] = "F",
        ["°f"] = "F",
        ["fahrenheit"] = "F",
        ["k"] = "K",
        ["kelvin"] = "K",
    };

    public static bool TryConvert(string rawQuery, CurrencyRatesCache? currencyCache, out ConversionResult result)
    {
        result = null!;
        if (string.IsNullOrWhiteSpace(rawQuery) || rawQuery.Length > 64) return false;
        string trimmed = rawQuery.Trim();
        if (!char.IsDigit(trimmed[0]) && trimmed[0] is not ('$' or '€' or '£' or '₺')) return false;

        var m = ConvertRegex.Match(trimmed);
        if (!m.Success) return false;

        string sym = m.Groups["sym"].Value;
        string valStr = m.Groups["val"].Value.Replace(',', '.');
        string fromRaw = !string.IsNullOrEmpty(sym) ? sym : m.Groups["from"].Value;
        string toRaw = m.Groups["to"].Value;

        if (string.IsNullOrEmpty(fromRaw) || string.IsNullOrEmpty(toRaw)) return false;
        if (!double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) || !double.IsFinite(amount))
            return false;

        string kindLabel = Loc.T("launcher.kind.converter");
        var cul = Loc.Culture;

        // 1. Currency conversion
        if (CurrencyAliases.TryGetValue(fromRaw, out string? fromCur)
            && CurrencyAliases.TryGetValue(toRaw, out string? toCur)
            && !string.Equals(fromCur, toCur, StringComparison.OrdinalIgnoreCase)
            && currencyCache != null
            && currencyCache.Series.Count > 0)
        {
            if (TryGetCurrencyRateToTarget(currencyCache, fromCur, out double fromInTarget)
                && TryGetCurrencyRateToTarget(currencyCache, toCur, out double toInTarget)
                && toInTarget > 0)
            {
                double converted = amount * (fromInTarget / toInTarget);
                string formatted = FormatDecimal(converted, 2, cul);
                string srcAmt = FormatDecimal(amount, 2, cul);
                result = new ConversionResult(
                    DisplayValue: $"{formatted} {toCur}",
                    CopyValue: formatted,
                    Subtitle: $"{srcAmt} {fromCur} = {formatted} {toCur} · {kindLabel}",
                    Glyph: "\uE8C7");
                return true;
            }
        }

        // 2. Temperature conversion
        if (TempAliases.TryGetValue(fromRaw, out string? fromTemp)
            && TempAliases.TryGetValue(toRaw, out string? toTemp)
            && !string.Equals(fromTemp, toTemp, StringComparison.Ordinal))
        {
            double celsius = fromTemp switch
            {
                "F" => (amount - 32.0) * (5.0 / 9.0),
                "K" => amount - 273.15,
                _ => amount,
            };
            double converted = toTemp switch
            {
                "F" => (celsius * 9.0 / 5.0) + 32.0,
                "K" => celsius + 273.15,
                _ => celsius,
            };
            string fUnit = fromTemp == "K" ? "K" : $"°{fromTemp}";
            string tUnit = toTemp == "K" ? "K" : $"°{toTemp}";
            string formatted = FormatDecimal(converted, 2, cul);
            string srcAmt = FormatDecimal(amount, 2, cul);
            result = new ConversionResult(
                DisplayValue: $"{formatted} {tUnit}",
                CopyValue: formatted,
                Subtitle: $"{srcAmt} {fUnit} = {formatted} {tUnit} · {kindLabel}",
                Glyph: "\uE8EF");
            return true;
        }

        // 3. Linear unit conversion (length, mass, data, volume)
        if (Units.TryGetValue(fromRaw, out var fromUnit)
            && Units.TryGetValue(toRaw, out var toUnit)
            && fromUnit.Category == toUnit.Category
            && fromUnit.Label != toUnit.Label)
        {
            double baseVal = amount * fromUnit.ToBase;
            double converted = baseVal / toUnit.ToBase;
            int maxDec = converted is > 0 and < 0.01 ? 6 : 4;
            string formatted = FormatDecimal(converted, maxDec, cul);
            string srcAmt = FormatDecimal(amount, 4, cul);
            result = new ConversionResult(
                DisplayValue: $"{formatted} {toUnit.Label}",
                CopyValue: formatted,
                Subtitle: $"{srcAmt} {fromUnit.Label} = {formatted} {toUnit.Label} · {kindLabel}",
                Glyph: "\uE8EF");
            return true;
        }

        return false;
    }

    private static bool TryGetCurrencyRateToTarget(CurrencyRatesCache cache, string code, out double rate)
    {
        if (string.Equals(cache.Target, code, StringComparison.OrdinalIgnoreCase))
        {
            rate = 1.0;
            return true;
        }
        if (cache.Series.TryGetValue(code, out var series) && series.Rate > 0)
        {
            rate = series.Rate;
            return true;
        }
        rate = 0;
        return false;
    }

    private static string FormatDecimal(double value, int maxDecimals, CultureInfo culture)
    {
        if (!double.IsFinite(value)) return "0";
        double rounded = Math.Round(value, maxDecimals);
        if (Math.Abs(rounded - Math.Round(rounded)) < 1e-9 && Math.Abs(rounded) < 1e15)
        {
            return ((long)Math.Round(rounded)).ToString("N0", culture);
        }
        string fmt = "0." + new string('#', maxDecimals);
        return rounded.ToString(fmt, culture);
    }
}
