using ZynstormECFPlatform.Services.Production;

namespace ZynstormECFPlatform.Tests.Production;

public class EcfXmlExpirationPatcherTests
{
    private const string Xml =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
        "<ECF><Encabezado><Version>1.0</Version><IdDoc><TipoeCF>31</TipoeCF><eNCF>E310000000001</eNCF>" +
        "<FechaVencimientoSecuencia>31-12-2027</FechaVencimientoSecuencia><TipoIngresos>01</TipoIngresos></IdDoc>" +
        "<Emisor><FechaEmision>30-11-2026</FechaEmision></Emisor></Encabezado>" +
        "<FechaHoraFirma>30-11-2026 12:20:00</FechaHoraFirma></ECF>";

    private static readonly DateTime NewExpiration = new(2028, 12, 31);
    private static readonly DateTime SignedAt = new(2026, 11, 30, 14, 5, 9);

    [Fact]
    public void ReplacesExpirationAndSignatureDate()
    {
        var result = EcfXmlExpirationPatcher.Apply(Xml, NewExpiration, SignedAt);

        Assert.Contains("<FechaVencimientoSecuencia>31-12-2028</FechaVencimientoSecuencia>", result);
        Assert.Contains("<FechaHoraFirma>30-11-2026 14:05:09</FechaHoraFirma>", result);
    }

    [Fact]
    public void LeavesEverythingElseAsIs()
    {
        var result = EcfXmlExpirationPatcher.Apply(Xml, NewExpiration, SignedAt);

        var expected = Xml
            .Replace("31-12-2027", "31-12-2028")
            .Replace("30-11-2026 12:20:00", "30-11-2026 14:05:09");
        Assert.Equal(expected, result);
    }

    [Fact]
    public void KeepsDeclaration() =>
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", EcfXmlExpirationPatcher.Apply(Xml, NewExpiration, SignedAt));

    [Fact]
    public void MissingExpirationNode_Throws()
    {
        var noExpiration = Xml.Replace("<FechaVencimientoSecuencia>31-12-2027</FechaVencimientoSecuencia>", "");
        Assert.Throws<InvalidOperationException>(() => EcfXmlExpirationPatcher.Apply(noExpiration, NewExpiration, SignedAt));
    }
}
