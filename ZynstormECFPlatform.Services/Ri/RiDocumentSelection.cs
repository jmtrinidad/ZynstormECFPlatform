using ZynstormECFPlatform.Core.Entities;

namespace ZynstormECFPlatform.Services.Ri;

/// <summary>
/// Qué documento de certificación usa la RI de un eNCF. Un 32 menor de 250 mil queda guardado dos
/// veces con el mismo eNCF: el RFCE enviado (resumen, sin ítems) y el XML completo que se sube a la
/// DGII (TrackId <see cref="ManualTrackId"/>). La RI sale del completo, que tiene los productos.
/// </summary>
public static class RiDocumentSelection
{
    public const string ManualTrackId = "MANUAL";

    public static CertificationDocument? Pick(IEnumerable<CertificationDocument> sameNcf) =>
        sameNcf
            .OrderByDescending(d => d.TrackId == ManualTrackId)
            .ThenBy(d => d.CertificationDocumentId)
            .FirstOrDefault();

    /// <summary>Un documento por eNCF (para el ZIP de RI), en el orden en que aparece cada eNCF.</summary>
    public static List<CertificationDocument> OnePerNcf(IEnumerable<CertificationDocument> docs) =>
        docs.GroupBy(d => d.ENcfSecuence)
            .Select(group => Pick(group)!)
            .ToList();
}
