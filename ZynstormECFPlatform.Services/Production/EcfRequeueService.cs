using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Core.Enums;
using ZynstormECFPlatform.Data;
using ZynstormECFPlatform.Services.Jobs;

namespace ZynstormECFPlatform.Services.Production;

public enum EcfRequeueOutcome { Ok, NotFound, Conflict }

public sealed record EcfRequeueResult(EcfRequeueOutcome Outcome, EcfRequeueAction? Action, string Message);

/// <summary>Resultado del reenvío masivo de los fallos de conexión.</summary>
public sealed record EcfBulkRequeueResult(int Requeued, IReadOnlyList<string> Ncfs, string Message);

public interface IEcfRequeueService
{
    /// <summary>Qué se puede hacer con un comprobante ahora (null si nada). Misma regla que usa <see cref="RequeueAsync"/>.</summary>
    EcfRequeueAction? Evaluate(EcfRequeueSnapshot snapshot);

    Task<EcfRequeueResult> RequeueAsync(
        string guid,
        string? userId,
        bool isSuperAdmin,
        string userName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Vuelve a enviar a la DGII los comprobantes rechazados por fallo de conexión
    /// (<see cref="EcfTransportFailureSelection"/>). Con <paramref name="isSuperAdmin"/> = false solo
    /// los clientes del usuario; con <paramref name="clientId"/>, solo ese cliente.
    /// </summary>
    Task<EcfBulkRequeueResult> RequeueTransportFailuresAsync(
        int? clientId,
        string? userId,
        bool isSuperAdmin,
        string performedBy,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Re-encola un comprobante atascado: lo reenvía a la DGII (<see cref="EcfTransmitJob"/>) o vuelve a
/// consultar su estado (<see cref="EcfRetrackJob"/>). La transición se reclama con un UPDATE
/// condicional, así que dos peticiones simultáneas no encolan dos veces.
/// </summary>
public class EcfRequeueService(StorageContext context, IConfiguration configuration) : IEcfRequeueService
{
    /// <summary>Marca que <c>SaveTransmissionAsync</c> deja en el ResponsePayload cuando la DGII no respondió.</summary>
    private const string TransportFailureMarker = "\"TransportFailure\":true";

    private TimeSpan StaleAfter => TimeSpan.FromMinutes(Math.Clamp(
        configuration.GetValue<int?>("EcfIdempotency:StaleInFlightMinutes") ?? 5,
        1,
        120));

    /// <summary>Hasta cuándo se sigue reintentando un fallo de conexión (por defecto 72 horas).</summary>
    private TimeSpan TransportRetryMaxAge => TimeSpan.FromHours(Math.Clamp(
        configuration.GetValue<int?>("EcfTransmit:TransportRetryMaxAgeHours") ?? 72,
        1,
        720));

    public EcfRequeueAction? Evaluate(EcfRequeueSnapshot snapshot) =>
        EcfRequeuePolicy.Evaluate(snapshot, DateTime.UtcNow, StaleAfter);

    public async Task<EcfRequeueResult> RequeueAsync(
        string guid,
        string? userId,
        bool isSuperAdmin,
        string userName,
        CancellationToken cancellationToken = default)
    {
        var query = context.Set<EcfDocument>().AsNoTracking().Where(d => d.GuidId == guid);

        if (!isSuperAdmin)
        {
            query = query.Where(d => d.Client.UserClients.Any(uc => uc.UserId == userId));
        }

        var row = await query
            .Select(d => new
            {
                d.EcfDocumentId,
                d.ClientId,
                d.EcfStatusId,
                d.RegisteredAt,
                d.LastUpdateUtc,
                HasSignedXml = d.EcfXmlDocuments.Any(x => x.XmlSigned != null && x.XmlSigned != ""),
                HasTrackId = d.EcfTransmissions.Any(t => t.TrackId != ""),
                Transmissions = d.EcfTransmissions.Count()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return new EcfRequeueResult(EcfRequeueOutcome.NotFound, null, "No se encontró el comprobante o no tiene permisos sobre él.");
        }

        var observed = row.LastUpdateUtc ?? row.RegisteredAt;
        var action = Evaluate(new EcfRequeueSnapshot(row.EcfStatusId, row.HasSignedXml, row.HasTrackId, observed));

        if (action is null)
        {
            return new EcfRequeueResult(EcfRequeueOutcome.Conflict, null, "Este comprobante ya no se puede re-encolar: cambió de estado o se re-encoló hace poco.");
        }

        var note = action == EcfRequeueAction.Transmit
            ? $"Re-encolado por {userName}: reenviar a la DGII."
            : $"Re-encolado por {userName}: reconsultar el estado a la DGII.";

        var claimed = await ClaimAndEnqueueAsync(
            row.EcfDocumentId, row.ClientId, row.EcfStatusId, observed, row.Transmissions, action.Value, note, cancellationToken);

        if (!claimed)
        {
            return new EcfRequeueResult(EcfRequeueOutcome.Conflict, null, "Otro usuario ya re-encoló este comprobante.");
        }

        var message = action == EcfRequeueAction.Transmit
            ? "Comprobante en cola para reenviarse a la DGII."
            : "Comprobante en cola para volver a consultar su estado a la DGII.";

        return new EcfRequeueResult(EcfRequeueOutcome.Ok, action, message);
    }

    public async Task<EcfBulkRequeueResult> RequeueTransportFailuresAsync(
        int? clientId,
        string? userId,
        bool isSuperAdmin,
        string performedBy,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var maxAge = TransportRetryMaxAge;
        var since = now - maxAge;

        var scoped = context.Set<EcfDocument>().AsNoTracking();
        if (!isSuperAdmin)
        {
            scoped = scoped.Where(d => d.Client.UserClients.Any(uc => uc.UserId == userId));
        }
        if (clientId is > 0)
        {
            scoped = scoped.Where(d => d.ClientId == clientId.Value);
        }

        // eNCF con algún rechazo reciente; luego se cargan TODOS sus documentos para saber si ese
        // eNCF ya se aceptó o sigue en curso en otro documento.
        var rejectedKeys = await scoped
            .Where(d => d.EcfStatusId == 12 && d.RegisteredAt >= since)
            .Select(d => new { d.ClientId, d.Ncf })
            .Distinct()
            .ToListAsync(cancellationToken);

        if (rejectedKeys.Count == 0)
        {
            return new EcfBulkRequeueResult(0, [], "No hay comprobantes rechazados por fallo de conexión para reenviar.");
        }

        var clientIds = rejectedKeys.Select(k => k.ClientId).Distinct().ToList();
        var ncfs = rejectedKeys.Select(k => k.Ncf).Distinct().ToList();
        var keys = rejectedKeys.Select(k => (k.ClientId, k.Ncf)).ToHashSet();

        var rows = await context.Set<EcfDocument>().AsNoTracking()
            .Where(d => clientIds.Contains(d.ClientId) && ncfs.Contains(d.Ncf))
            .Select(d => new
            {
                d.EcfDocumentId,
                d.ClientId,
                d.Ncf,
                d.EcfStatusId,
                d.RegisteredAt,
                d.LastUpdateUtc,
                HasSignedXml = d.EcfXmlDocuments.Any(x => x.XmlSigned != null && x.XmlSigned != ""),
                HasTrackId = d.EcfTransmissions.Any(t => t.TrackId != ""),
                LastWasTransportFailure = d.EcfTransmissions
                    .OrderByDescending(t => t.SentAtUtc)
                    .Select(t => t.ResponsePayload != null && t.ResponsePayload.Contains(TransportFailureMarker))
                    .FirstOrDefault(),
                Transmissions = d.EcfTransmissions.Count()
            })
            .ToListAsync(cancellationToken);

        var candidates = rows
            .Where(r => keys.Contains((r.ClientId, r.Ncf)))
            .Select(r => new EcfTransportFailureCandidate(
                r.EcfDocumentId, r.ClientId, r.Ncf, r.EcfStatusId, r.HasSignedXml, r.HasTrackId,
                r.LastWasTransportFailure, r.Transmissions, r.RegisteredAt, r.LastUpdateUtc ?? r.RegisteredAt));

        var requeued = new List<string>();
        foreach (var doc in EcfTransportFailureSelection.Select(candidates, now, maxAge))
        {
            var claimed = await ClaimAndEnqueueAsync(
                doc.EcfDocumentId,
                doc.ClientId,
                doc.EcfStatusId,
                doc.LastActivityUtc,
                doc.Transmissions,
                EcfRequeueAction.Transmit,
                $"Re-encolado por {performedBy}: fallo de conexión con la DGII, reenviar.",
                cancellationToken);

            if (claimed)
                requeued.Add(doc.Ncf);
        }

        var message = requeued.Count == 0
            ? "No hay comprobantes rechazados por fallo de conexión para reenviar."
            : $"{requeued.Count} comprobante(s) en cola para reenviarse a la DGII.";

        return new EcfBulkRequeueResult(requeued.Count, requeued, message);
    }

    /// <summary>
    /// Reclama el documento con un UPDATE condicional (solo gana quien todavía lo ve como lo evaluó),
    /// deja el rastro y encola el job. False si otro proceso lo cambió antes.
    /// </summary>
    private async Task<bool> ClaimAndEnqueueAsync(
        int ecfDocumentId,
        int clientId,
        int observedStatusId,
        DateTime observedActivity,
        int transmissions,
        EcfRequeueAction action,
        string note,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var newStatus = action == EcfRequeueAction.Transmit ? 7 : observedStatusId;

        var claimed = await context.Set<EcfDocument>()
            .Where(d => d.EcfDocumentId == ecfDocumentId
                        && d.EcfStatusId == observedStatusId
                        && (d.LastUpdateUtc ?? d.RegisteredAt) == observedActivity)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(d => d.EcfStatusId, newStatus)
                    .SetProperty(d => d.LastUpdateUtc, (DateTime?)now),
                cancellationToken);

        if (claimed == 0)
            return false;

        context.Set<EcfStatusHistory>().Add(new EcfStatusHistory
        {
            EcfDocumentId = ecfDocumentId,
            EcfStatusId = newStatus,
            Message = note
        });
        context.Set<SystemLog>().Add(new SystemLog
        {
            ClientId = clientId,
            EcfDocumentId = ecfDocumentId,
            LogLevel = "Information",
            Message = note,
            CreateAtUtc = now
        });
        await context.SaveChangesAsync(cancellationToken);

        // El ambiente de la DGII lo impone EcfXmlValidation:TargetDgiiEnvironment. Desde el intento 2
        // el job le pregunta primero a la DGII si ya recibió el comprobante, así que no se duplica.
        if (action == EcfRequeueAction.Transmit)
        {
            BackgroundJob.Enqueue<EcfTransmitJob>(job => job.Execute(
                ecfDocumentId,
                EcfRequeuePolicy.NextAttemptNumber(transmissions),
                DgiiEnvironment.Production));
        }
        else
        {
            BackgroundJob.Enqueue<EcfRetrackJob>(job => job.Execute(ecfDocumentId, 1, DgiiEnvironment.Production));
        }

        return true;
    }
}
