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
    /// <summary>
    /// 7 en cola, 8 enviando, 9 enviado, 10 aceptado, 11 aceptado condicional (o rechazo de
    /// seguimiento: ante la duda no se reintenta). El 13 (reemplazado/omitido) no bloquea: es un
    /// intento viejo; si el eNCF se aceptó, ese documento aceptado ya bloquea.
    /// </summary>
    private static readonly HashSet<int> BlockingStatuses = [7, 8, 9, 10, 11];

    private const int Rejected = 12;

    /// <summary>Intentos fallidos que pasan a "Reemplazado": validación fallida (3) y rechazado/error (12).</summary>
    private static readonly HashSet<int> FailedStatuses = [3, 12];

    /// <summary>
    /// Intentos fallidos de un eNCF que ya no cuentan: si el eNCF tiene un documento aceptado (10), todos
    /// sus fallidos quedan reemplazados por ese; si no, los fallidos anteriores al documento más
    /// reciente quedan reemplazados por él (el cliente lo volvió a enviar). El más reciente nunca se toca.
    /// </summary>
    public static IReadOnlyList<(int EcfDocumentId, int ReplacedBy)> Superseded(IEnumerable<EcfTransportFailureCandidate> documents)
    {
        var result = new List<(int, int)>();

        foreach (var group in documents.GroupBy(d => (d.ClientId, Ncf: d.Ncf.Trim().ToUpperInvariant())))
        {
            var accepted = group.Where(d => d.EcfStatusId == 10).MaxBy(d => d.EcfDocumentId);
            var replacement = accepted ?? group.MaxBy(d => d.EcfDocumentId)!;

            result.AddRange(group
                .Where(d => d.EcfDocumentId != replacement.EcfDocumentId
                            && FailedStatuses.Contains(d.EcfStatusId)
                            && (accepted is not null || d.EcfDocumentId < replacement.EcfDocumentId))
                .Select(d => (d.EcfDocumentId, replacement.EcfDocumentId)));
        }

        return result.OrderBy(r => r.Item1).ToList();
    }

    public static IReadOnlyList<EcfTransportFailureCandidate> Select(
        IEnumerable<EcfTransportFailureCandidate> documents,
        DateTime nowUtc,
        TimeSpan maxAge) =>
        Decide(documents, nowUtc, maxAge)
            .Where(d => d.Requeue is not null)
            .Select(d => d.Requeue!)
            .OrderBy(d => d.EcfDocumentId)
            .ToList();

    /// <summary>Qué se hace con cada eNCF y, si no se reenvía, por qué (para el mensaje del botón y el log del job).</summary>
    public static IReadOnlyList<EcfRetryGroupDecision> Decide(
        IEnumerable<EcfTransportFailureCandidate> documents,
        DateTime nowUtc,
        TimeSpan maxAge)
    {
        var result = new List<EcfRetryGroupDecision>();

        foreach (var group in documents.GroupBy(d => (d.ClientId, Ncf: d.Ncf.Trim().ToUpperInvariant())))
        {
            var latest = group.MaxBy(d => d.EcfDocumentId)!;
            var reason = SkipReason(group.ToList(), latest, nowUtc, maxAge);
            result.Add(new EcfRetryGroupDecision(
                group.Key.ClientId,
                latest.Ncf,
                reason == EcfRetrySkipReason.None ? latest : null,
                reason));
        }

        return result;
    }

    private static EcfRetrySkipReason SkipReason(
        List<EcfTransportFailureCandidate> group,
        EcfTransportFailureCandidate latest,
        DateTime nowUtc,
        TimeSpan maxAge)
    {
        if (group.Any(d => d.EcfStatusId == 10))
            return EcfRetrySkipReason.AlreadyAccepted;
        if (group.Any(d => BlockingStatuses.Contains(d.EcfStatusId)))
            return EcfRetrySkipReason.InProcess;
        if (group.Any(d => d.HasTrackId))
            return EcfRetrySkipReason.DgiiHasIt;
        if (latest.EcfStatusId != Rejected)
            return EcfRetrySkipReason.LatestNotRejected;
        if (!latest.HasSignedXml)
            return EcfRetrySkipReason.NotSigned;
        if (!latest.LastTransmissionWasTransportFailure)
            return EcfRetrySkipReason.DgiiRejected;
        if (nowUtc - latest.LastActivityUtc < EcfRequeuePolicy.Cooldown)
            return EcfRetrySkipReason.CoolingDown;
        if (nowUtc - latest.RegisteredAtUtc > maxAge)
            return EcfRetrySkipReason.TooOld;
        return EcfRetrySkipReason.None;
    }

    /// <summary>Resumen legible de lo que no se reenvió, p. ej. "3 ya aceptados, 1 rechazado por la DGII (E320000000525)".</summary>
    public static string DescribeSkipped(IEnumerable<EcfRetryGroupDecision> decisions)
    {
        var parts = decisions
            .Where(d => d.Reason != EcfRetrySkipReason.None)
            .GroupBy(d => d.Reason)
            .OrderBy(g => g.Key)
            .Select(g => $"{g.Count()} {ReasonText(g.Key)} ({string.Join(", ", g.Select(d => d.Ncf).OrderBy(n => n))})")
            .ToList();

        return parts.Count == 0 ? string.Empty : string.Join("; ", parts);
    }

    private static string ReasonText(EcfRetrySkipReason reason) => reason switch
    {
        EcfRetrySkipReason.AlreadyAccepted => "ya aceptado(s) en otro envío",
        EcfRetrySkipReason.InProcess => "en proceso o aceptado condicional",
        EcfRetrySkipReason.DgiiHasIt => "ya recibido(s) por la DGII (con TrackId)",
        EcfRetrySkipReason.LatestNotRejected => "cuyo último envío no está rechazado",
        EcfRetrySkipReason.NotSigned => "sin XML firmado",
        EcfRetrySkipReason.DgiiRejected => "rechazado(s) por la DGII: hay que corregirlo(s) y emitir de nuevo",
        EcfRetrySkipReason.CoolingDown => "cambiado(s) hace menos de un minuto",
        EcfRetrySkipReason.TooOld => "con más del tiempo máximo de reintento",
        _ => string.Empty
    };
}

public enum EcfRetrySkipReason
{
    None,
    AlreadyAccepted,
    InProcess,
    DgiiHasIt,
    DgiiRejected,
    LatestNotRejected,
    NotSigned,
    CoolingDown,
    TooOld
}

/// <param name="Requeue">El documento a reenviar; null si el eNCF no se reenvía (<paramref name="Reason"/>).</param>
public sealed record EcfRetryGroupDecision(int ClientId, string Ncf, EcfTransportFailureCandidate? Requeue, EcfRetrySkipReason Reason);
