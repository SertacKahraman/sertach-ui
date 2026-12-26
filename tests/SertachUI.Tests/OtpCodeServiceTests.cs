using SertachUI.Services;
using Xunit;

namespace SertachUI.Tests;

public sealed class OtpCodeServiceTests
{
    [Fact]
    public void TryExtractOtp_ExtractsSixDigitNumericCode()
    {
        bool found = OtpCodeService.TryExtractOtp(
            "Your verification code is 482913. Do not share it.",
            "Messages",
            out string code,
            out _);

        Assert.True(found);
        Assert.Equal("482913", code);
    }

    [Fact]
    public void TryExtractOtp_ExtractsTurkishVerificationCode()
    {
        bool found = OtpCodeService.TryExtractOtp(
            "Giriş doğrulama kodunuz: 739104. Kimseyle paylaşmayın.",
            "SMS",
            out string code,
            out _);

        Assert.True(found);
        Assert.Equal("739104", code);
    }

    [Fact]
    public void TryExtractOtp_ExtractsAlphanumericCode()
    {
        bool found = OtpCodeService.TryExtractOtp(
            "Use OTP code AB7K92 to confirm your login.",
            "Mail",
            out string code,
            out _);

        Assert.True(found);
        Assert.Equal("AB7K92", code);
    }

    [Theory]
    [InlineData("Meeting scheduled for 2026 in room 12.")]
    [InlineData("Total price is $149.99 today.")]
    [InlineData("Call us at +90 555 123 4567 anytime.")]
    [InlineData("https://example.com/123456/details")]
    public void TryExtractOtp_RejectsNonOtpMessages(string text)
    {
        bool found = OtpCodeService.TryExtractOtp(text, "App", out _, out _);
        Assert.False(found);
    }
}
