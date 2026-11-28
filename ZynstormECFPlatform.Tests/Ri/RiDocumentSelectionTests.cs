using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Services.Ri;

namespace ZynstormECFPlatform.Tests.Ri;

/// <summary>
/// Un 32 menor de 250 mil se guarda dos veces con el mismo eNCF: el RFCE enviado (resumen, sin
/// ítems) y el XML completo para subir a la DGII (TrackId MANUAL). La RI debe salir del completo;
/// con el RFCE mostraba un único ítem "Resumen factura consumo".
/// </summary>
public class RiDocumentSelectionTests
{
    private static CertificationDocument Doc(int id, string ncf, string? trackId, string xml) => new()
    {
        CertificationDocumentId = id,
        ENcfSecuence = ncf,
        TrackId = trackId,
        XmlSent = xml,
        GuidId = Guid.NewGuid().ToString(),
    };

    [Fact]
    public void Pick_PrefersTheFullManualXmlOverTheRfceSummary()
    {
        var rfce = Doc(1, "E320000000010", "track-123", "<RFCE/>");
        var manual = Doc(2, "E320000000010", "MANUAL", "<ECF/>");

        Assert.Same(manual, RiDocumentSelection.Pick([rfce, manual]));
        Assert.Same(manual, RiDocumentSelection.Pick([manual, rfce]));
    }

    [Fact]
    public void Pick_WithASingleDocument_ReturnsIt()
    {
        var only = Doc(1, "E310000000001", "track-1", "<ECF/>");
        Assert.Same(only, RiDocumentSelection.Pick([only]));
    }

    [Fact]
    public void Pick_WithNoDocuments_ReturnsNull()
    {
        Assert.Null(RiDocumentSelection.Pick([]));
    }

    [Fact]
    public void OnePerNcf_KeepsOneDocumentPerNcf_PreferringManual()
    {
        var docs = new[]
        {
            Doc(1, "E310000000001", "t1", "<ECF/>"),
            Doc(2, "E320000000010", "t2", "<RFCE/>"),
            Doc(3, "E320000000010", "MANUAL", "<ECF/>"),
            Doc(4, "E320000000011", "t3", "<RFCE/>"),
        };

        var result = RiDocumentSelection.OnePerNcf(docs);

        Assert.Equal(["E310000000001", "E320000000010", "E320000000011"], result.Select(d => d.ENcfSecuence));
        Assert.Equal("MANUAL", result.Single(d => d.ENcfSecuence == "E320000000010").TrackId);
    }
}
