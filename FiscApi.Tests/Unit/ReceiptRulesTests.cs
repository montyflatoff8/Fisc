using FiscApi.Services;
using FiscApi.Tests.Helpers;

namespace FiscApi.Tests.Unit;

/// <summary>The receipt upload rules on their own: type, file signature, and size.</summary>
public class ReceiptRulesTests
{
    private const long FiveMb = 5 * 1024 * 1024;

    [Fact]
    public void Validate_ValidJpeg_ReturnsNull()
    {
        Assert.Null(ReceiptRules.Validate("image/jpeg", 1000, TestImages.Jpeg, FiveMb));
    }

    [Fact]
    public void Validate_ValidPng_ReturnsNull()
    {
        Assert.Null(ReceiptRules.Validate("image/png", TestImages.Png.Length, TestImages.Png, FiveMb));
    }

    [Theory]
    [InlineData("image/jpg")]
    [InlineData("IMAGE/JPEG")]
    [InlineData(" image/jpeg ")]
    public void Validate_JpegTypeVariants_AreAccepted(string contentType)
    {
        Assert.Null(ReceiptRules.Validate(contentType, 1000, TestImages.Jpeg, FiveMb));
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/gif")]
    [InlineData("")]
    [InlineData(null)]
    public void Validate_UnsupportedType_ReturnsError(string? contentType)
    {
        Assert.Equal("The receipt must be a JPEG or PNG image.",
            ReceiptRules.Validate(contentType, 1000, TestImages.Jpeg, FiveMb));
    }

    [Fact]
    public void Validate_ContentDoesNotMatchType_ReturnsError()
    {
        Assert.Equal("The file content doesn't match its image type.",
            ReceiptRules.Validate("image/jpeg", 100, TestImages.NotAnImage, FiveMb));
    }

    [Fact]
    public void Validate_PngBytesLabelledJpeg_ReturnsError()
    {
        Assert.NotNull(ReceiptRules.Validate("image/jpeg", TestImages.Png.Length, TestImages.Png, FiveMb));
    }

    [Fact]
    public void Validate_EmptyFile_ReturnsError()
    {
        Assert.Equal("The receipt file is empty.", ReceiptRules.Validate("image/jpeg", 0, [], FiveMb));
    }

    [Fact]
    public void Validate_TooLarge_ReturnsError()
    {
        Assert.Equal("The receipt must be 5 MB or smaller.",
            ReceiptRules.Validate("image/jpeg", FiveMb + 1, TestImages.Jpeg, FiveMb));
    }

    [Fact]
    public void Validate_ExactlyMaxSize_IsAccepted()
    {
        Assert.Null(ReceiptRules.Validate("image/jpeg", FiveMb, TestImages.Jpeg, FiveMb));
    }
}
