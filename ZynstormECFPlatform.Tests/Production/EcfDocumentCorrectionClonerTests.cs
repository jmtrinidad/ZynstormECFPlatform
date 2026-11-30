using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Services.Production;

namespace ZynstormECFPlatform.Tests.Production;

public class EcfDocumentCorrectionClonerTests
{
    private static readonly DateTime NewExpiration = new(2028, 12, 31);
    private static readonly DateTime SignedAt = new(2026, 11, 30, 14, 5, 9);
    private static readonly DateTime NowUtc = new(2026, 11, 30, 18, 5, 9, DateTimeKind.Utc);

    private static EcfDocument Original()
    {
        var original = new EcfDocument
        {
            EcfDocumentId = 50,
            GuidId = "old-guid",
            ClientId = 7,
            ClientBrancheId = 3,
            ApiKeyId = 9,
            EcfTypeId = 1,
            ExternalReference = "INV-1",
            Ncf = "E310000000001",
            CustomerRnc = "132717211",
            CustomerName = "IPIFILMS",
            Total = 2500m,
            EcfStatusId = 11,
            HangfireJobId = "job-1",
            BillingCountedAtUtc = new DateTime(2026, 11, 30),
            SequenceExpirationDate = new DateTime(2027, 12, 31),
            SignatureDateTime = new DateTime(2026, 11, 30, 12, 20, 0),
            PaymentType = 1,
            RegisteredAt = new DateTime(2026, 11, 30, 16, 0, 0),
            LastUpdateUtc = new DateTime(2026, 11, 30, 16, 23, 5)
        };
        original.EcfDocumentDetails.Add(new EcfDocumentDetail { EcfDocumentDetailId = 1, EcfDocumentId = 50, GuidId = "d1", LineNumber = 1, Description = "Consulta", ItemName = "Consulta", Quantity = 1, UnitPrice = 2500m, Total = 2500m });
        original.EcfDocumentTotals.Add(new EcfDocumentTotal { EcfDocumentTotalId = 2, EcfDocumentId = 50, GuidId = "t1", Total = 2500m, ExemptTotal = 2500m });
        original.EcfDocumentAdditionalTaxes.Add(new EcfDocumentAdditionalTax { EcfDocumentAdditionalTaxId = 3, EcfDocumentId = 50, GuidId = "a1", TaxTypeCode = "006", TaxRate = 10m });
        original.EcfGlobalAdjustments.Add(new EcfGlobalAdjustment { EcfGlobalAdjustmentId = 4, EcfDocumentId = 50, GuidId = "g1", LineNumber = 1, Amount = 5m });
        original.EcfTransmissions.Add(new EcfTransmission { EcfDocumentId = 50, TrackId = "track" });
        original.EcfXmlDocuments.Add(new EcfXmlDocument { EcfDocumentId = 50, XmlUnsigned = "<ECF/>", XmlSigned = "<ECF/>" });
        return original;
    }

    [Fact]
    public void CopiesScalarValues()
    {
        var clone = EcfDocumentCorrectionCloner.Clone(Original(), NewExpiration, SignedAt, NowUtc);

        Assert.Equal(7, clone.ClientId);
        Assert.Equal(3, clone.ClientBrancheId);
        Assert.Equal(9, clone.ApiKeyId);
        Assert.Equal("INV-1", clone.ExternalReference);
        Assert.Equal("E310000000001", clone.Ncf);
        Assert.Equal("IPIFILMS", clone.CustomerName);
        Assert.Equal(2500m, clone.Total);
        Assert.Equal(1, clone.PaymentType);
    }

    [Fact]
    public void ResetsIdentityAndSetsNewState()
    {
        var clone = EcfDocumentCorrectionCloner.Clone(Original(), NewExpiration, SignedAt, NowUtc);

        Assert.Equal(0, clone.EcfDocumentId);
        Assert.NotEqual("old-guid", clone.GuidId);
        Assert.True(Guid.TryParse(clone.GuidId, out _));
        Assert.Equal(7, clone.EcfStatusId);
        Assert.Equal(NewExpiration, clone.SequenceExpirationDate);
        Assert.Equal(SignedAt, clone.SignatureDateTime);
        Assert.Equal(NowUtc, clone.RegisteredAt);
        Assert.Null(clone.LastUpdateUtc);
        Assert.Null(clone.HangfireJobId);
        Assert.Null(clone.BillingCountedAtUtc);
    }

    [Fact]
    public void CopiesChildrenWithNewIds()
    {
        var clone = EcfDocumentCorrectionCloner.Clone(Original(), NewExpiration, SignedAt, NowUtc);

        var detail = Assert.Single(clone.EcfDocumentDetails);
        Assert.Equal(0, detail.EcfDocumentDetailId);
        Assert.Equal(0, detail.EcfDocumentId);
        Assert.Equal("Consulta", detail.ItemName);
        Assert.Equal(2500m, detail.UnitPrice);
        Assert.NotEqual("d1", detail.GuidId);

        var total = Assert.Single(clone.EcfDocumentTotals);
        Assert.Equal(0, total.EcfDocumentTotalId);
        Assert.Equal(2500m, total.ExemptTotal);

        var tax = Assert.Single(clone.EcfDocumentAdditionalTaxes);
        Assert.Equal(0, tax.EcfDocumentAdditionalTaxId);
        Assert.Equal("006", tax.TaxTypeCode);

        var adjustment = Assert.Single(clone.EcfGlobalAdjustments);
        Assert.Equal(0, adjustment.EcfGlobalAdjustmentId);
        Assert.Equal(5m, adjustment.Amount);
    }

    [Fact]
    public void DoesNotCopyTransmissionsOrXml()
    {
        var clone = EcfDocumentCorrectionCloner.Clone(Original(), NewExpiration, SignedAt, NowUtc);

        Assert.Empty(clone.EcfTransmissions);
        Assert.Empty(clone.EcfXmlDocuments);
        Assert.Empty(clone.EcfStatusHistories);
    }

    [Fact]
    public void DoesNotChangeTheOriginal()
    {
        var original = Original();
        EcfDocumentCorrectionCloner.Clone(original, NewExpiration, SignedAt, NowUtc);

        Assert.Equal(50, original.EcfDocumentId);
        Assert.Equal(11, original.EcfStatusId);
        Assert.Equal(new DateTime(2027, 12, 31), original.SequenceExpirationDate);
        Assert.Equal(1, original.EcfDocumentDetails.Single().EcfDocumentDetailId);
    }
}
