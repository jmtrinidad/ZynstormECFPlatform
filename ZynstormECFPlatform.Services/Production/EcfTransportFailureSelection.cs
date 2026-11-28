namespace ZynstormECFPlatform.Services.Production;

/// <summary>Un comprobante del mismo cliente y eNCF, visto para decidir si se reenvía.</summary>
public sealed record EcfTransportFailureCandidate(
    int EcfDocumentId,
    int ClientId,
    string Ncf,
    int EcfStatusId,
    bool HasSignedXml,
    bool HasTrackId,
    bool LastTransmissionWasTransportFailure,
    int Transmissions,
    DateTime RegisteredAtUtc,
    DateTime LastActivityUtc);

/// <summary>
/// Qué comprobantes rechazados por fallo de conexión con la DGII (timeout, "Connection reset by
/// peer") se vuelven a enviar. Lo usan el job recurrente y el botón manual.
///
/// Por cada cliente y eNCF se mira solo el documento más reciente: el cliente puede haber reenviado
/// el mismo eNCF varias veces y cada envío es un documento. Ese eNCF se omite si alguno de sus
/// documentos ya fue aceptado, está en curso o tiene TrackId (la DGII ya lo tiene). El más reciente
/// se reenvía solo si su último intento fue un fallo de transporte: un rechazo de la DGII no se
/// reintenta porque volvería a ser rechazado.
/// </summary>
public static class EcfTransportFailureSelection
{
    /// <summary>7 en cola, 8 enviando, 9 enviado, 10 aceptado, 11 aceptado condicional, 13 omitido por ya aceptado.</summary>
    private static readonly HashSet<int> BlockingStatuses = [7, 8, 9, 10, 11, 13];

    private const int Rejected = 12;

    public static IReadOnlyList<EcfTransportFailureCandidate> Select(
        IEnumerable<EcfTransportFailureCandidate> documents,
        DateTime nowUtc,
        TimeSpan maxAge)
    {
        var result = new List<EcfTransportFailureCandidate>();

        foreach (var group in documents.GroupBy(d => (d.ClientId, Ncf: d.Ncf.Trim().ToUpperInvariant())))
        {
            if (group.Any(d => BlockingStatuses.Contains(d.EcfStatusId) || d.HasTrackId))
                continue;

            var latest = group.MaxBy(d => d.EcfDocumentId)!;

            if (latest.EcfStatusId == Rejected
                && latest.HasSignedXml
                && latest.LastTransmissionWasTransportFailure
                && nowUtc - latest.LastActivityUtc >= EcfRequeuePolicy.Cooldown
                && nowUtc - latest.RegisteredAtUtc <= maxAge)
            {
                result.Add(latest);
            }
        }

        return result.OrderBy(d => d.EcfDocumentId).ToList();
    }
}
