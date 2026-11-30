using ZynstormECFPlatform.Services.Production;

namespace ZynstormECFPlatform.Tests.Production;

public class EcfExpirationCorrectionPolicyTests
{
    [Theory]
    [InlineData(31)]
    [InlineData(33)]
    [InlineData(41)]
    [InlineData(43)]
    [InlineData(44)]
    [InlineData(45)]
    [InlineData(46)]
    [InlineData(47)]
    public void RejectedWithExpirationField_CanBeCorrected(int type) =>
        Assert.True(EcfExpirationCorrectionPolicy.CanCorrect(11, type, hasUnsignedXml: true, superseded: false));

    [Theory]
    [InlineData(32)]
    [InlineData(34)]
    public void TypesWithoutExpirationField_CannotBeCorrected(int type) =>
        Assert.False(EcfExpirationCorrectionPolicy.CanCorrect(11, type, true, false));

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(13)]
    public void OnlyDgiiRejected_CanBeCorrected(int status) =>
        Assert.False(EcfExpirationCorrectionPolicy.CanCorrect(status, 31, true, false));

    [Fact]
    public void WithoutUnsignedXml_CannotBeCorrected() =>
        Assert.False(EcfExpirationCorrectionPolicy.CanCorrect(11, 31, hasUnsignedXml: false, superseded: false));

    [Fact]
    public void Superseded_CannotBeCorrected() =>
        Assert.False(EcfExpirationCorrectionPolicy.CanCorrect(11, 31, hasUnsignedXml: true, superseded: true));

    private static readonly DateTime Today = new(2026, 11, 30, 10, 0, 0);
    private static readonly DateTime Current = new(2027, 12, 31);

    [Fact]
    public void FutureDifferentDate_IsValid() =>
        Assert.Null(EcfExpirationCorrectionPolicy.ValidateNewDate(new DateTime(2028, 12, 31), Current, Today));

    [Fact]
    public void Today_IsValid() =>
        Assert.Null(EcfExpirationCorrectionPolicy.ValidateNewDate(new DateTime(2026, 11, 30), Current, Today));

    [Fact]
    public void PastDate_IsInvalid() =>
        Assert.NotNull(EcfExpirationCorrectionPolicy.ValidateNewDate(new DateTime(2026, 11, 29), Current, Today));

    [Fact]
    public void SameDate_IsInvalid() =>
        Assert.NotNull(EcfExpirationCorrectionPolicy.ValidateNewDate(new DateTime(2027, 12, 31), Current, Today));
}
