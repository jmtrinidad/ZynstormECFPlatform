using System.Globalization;
using System.Xml.Linq;

namespace ZynstormECFPlatform.Services.Production;

/// <summary>
/// Cambia en el XML sin firmar solo FechaVencimientoSecuencia y FechaHoraFirma; el resto del
/// documento queda igual. El resultado hay que firmarlo de nuevo.
/// </summary>
public static class EcfXmlExpirationPatcher
{
    public static string Apply(string unsignedXml, DateTime newExpiration, DateTime signatureTimeDr)
    {
        var document = XDocument.Parse(unsignedXml, LoadOptions.PreserveWhitespace);
        var root = document.Root ?? throw new InvalidOperationException("El XML no tiene elemento raíz.");

        var expiration = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "FechaVencimientoSecuencia")
            ?? throw new InvalidOperationException("El XML no tiene FechaVencimientoSecuencia.");
        expiration.Value = newExpiration.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);

        var signatureDate = root.Elements().FirstOrDefault(e => e.Name.LocalName == "FechaHoraFirma");
        if (signatureDate is not null)
            signatureDate.Value = signatureTimeDr.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        var body = root.ToString(SaveOptions.DisableFormatting);
        return document.Declaration is null ? body : document.Declaration + body;
    }
}
