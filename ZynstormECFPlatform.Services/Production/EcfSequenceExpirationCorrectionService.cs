using System.Data;
using System.Globalization;
using System.Text;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using ZynstormECFPlatform.Abstractions.Data;
using ZynstormECFPlatform.Abstractions.DataServices;
using ZynstormECFPlatform.Abstractions.Services;
using ZynstormECFPlatform.Common;
using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Core.Enums;
using ZynstormECFPlatform.Data;
using ZynstormECFPlatform.Services.Jobs;

namespace ZynstormECFPlatform.Services.Production;

public enum EcfCorrectionOutcome { Ok, NotFound, Invalid, Conflict }

public sealed record EcfCorrectionResult(EcfCorrectionOutcome Outcome, string? NewGuid, string Message);

public interface IEcfSequenceExpirationCorrectionService
{
    /// <summary>
    /// Corrige la FechaVencimientoSecuencia de un comprobante rechazado por la DGII, lo firma de
    /// nuevo y lo reenvía como un intento nuevo del mismo eNCF; el rechazado pasa a Reemplazado.
    /// </summary>
    Task<EcfCorrectionResult> CorrectAndResendAsync(
        string guid,
        DateTime newExpiration,
        string? userId,
        bool isSuperAdmin,
        string userName,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// No usa el flujo de emisión: parte del XML sin firmar guardado, cambia solo la fecha de
/// vencimiento y la hora de firma, y deja el intento nuevo en cola (7) para <see cref="EcfTransmitJob"/>.
/// La decisión se toma con el mismo candado por (cliente, eNCF) que la emisión, así que dos
/// correcciones simultáneas no crean dos intentos.
/// </summary>
public class EcfSequenceExpirationCorrectionService(
    StorageContext context,
    IUnitOfWork unitOfWork,
    IEcfProductionGeneratorService generatorService,
    IXmlSignatureService signerService,
    IEncryptedService encryptedService,
    IClientCertificateService clientCertificateService) : IEcfSequenceExpirationCorrectionService
{
    public async Task<EcfCorrectionResult> CorrectAndResendAsync(
        string guid,
        DateTime newExpiration,
        string? userId,
        bool isSuperAdmin,
        string userName,
        CancellationToken cancellationToken = default)
    {
        var query = context.Set<EcfDocument>()
            .AsNoTracking()
            .Include(d => d.EcfType)
            .Include(d => d.EcfDocumentDetails)
            .Include(d => d.EcfDocumentTotals)
            .Include(d => d.EcfDocumentAdditionalTaxes)
            .Include(d => d.EcfGlobalAdjustments)
            .Include(d => d.EcfXmlDocuments)
            .AsSplitQuery()
            .Where(d => d.GuidId == guid);

        if (!isSuperAdmin)
        {
            query = query.Where(d => d.Client.UserClients.Any(uc => uc.UserId == userId));
        }

        var original = await query.FirstOrDefaultAsync(cancellationToken);
        if (original is null)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.NotFound, null, "No se encontró el comprobante o no tiene permisos sobre él.");
        }

        var unsignedXml = original.EcfXmlDocuments
            .Select(x => x.XmlUnsigned)
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        var ecfType = int.TryParse(original.EcfType.Code, out var parsedType) ? parsedType : 0;
        var superseded = await IsSupersededAsync(original.ClientId, original.Ncf, original.EcfDocumentId, cancellationToken);

        if (!EcfExpirationCorrectionPolicy.CanCorrect(original.EcfStatusId, ecfType, unsignedXml is not null, superseded))
        {
            return new EcfCorrectionResult(
                EcfCorrectionOutcome.Conflict,
                null,
                "Este comprobante no se puede corregir: solo aplica a rechazados por la DGII cuyo tipo lleva fecha de vencimiento y que no tengan un intento más reciente.");
        }

        var nowUtc = DateTime.UtcNow;
        var nowDr = nowUtc.ToDrTime();
        var dateError = EcfExpirationCorrectionPolicy.ValidateNewDate(newExpiration, original.SequenceExpirationDate, nowDr);
        if (dateError is not null)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.Invalid, null, dateError);
        }

        var signatureTime = new DateTime(nowDr.Year, nowDr.Month, nowDr.Day, nowDr.Hour, nowDr.Minute, nowDr.Second);

        string patchedXml;
        try
        {
            patchedXml = EcfXmlExpirationPatcher.Apply(unsignedXml!, newExpiration, signatureTime);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.Conflict, null, $"No se pudo corregir el XML: {ex.Message}");
        }

        var xsdErrors = generatorService.ValidateXmlAgainstSchema(patchedXml, ecfType);
        if (xsdErrors.Count > 0)
        {
            return new EcfCorrectionResult(
                EcfCorrectionOutcome.Conflict,
                null,
                $"El XML corregido no cumple el esquema XSD de la DGII: {string.Join("; ", xsdErrors.Take(3))}");
        }

        var material = await LoadSigningMaterialAsync(original.ClientId, cancellationToken);
        if (material is null)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.Conflict, null, "El cliente no tiene un certificado activo para firmar.");
        }

        var signedXml = signerService.SignXml(patchedXml, material.Value.CertBase64, material.Value.CertPass);

        var oldText = original.SequenceExpirationDate.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
        var newText = newExpiration.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);

        var created = await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var lockKey = EcfEmitDecision.LockKey(original.ClientId, original.Ncf);
            await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockKey})", token);

            // Otra petición pudo corregirlo o reenviarlo mientras se firmaba.
            var stillRejected = await context.Set<EcfDocument>().AnyAsync(
                d => d.EcfDocumentId == original.EcfDocumentId && d.EcfStatusId == EcfExpirationCorrectionPolicy.RejectedStatusId,
                token);
            if (!stillRejected || await IsSupersededAsync(original.ClientId, original.Ncf, original.EcfDocumentId, token))
            {
                return null;
            }

            var clone = EcfDocumentCorrectionCloner.Clone(original, newExpiration, signatureTime, nowUtc);
            context.Set<EcfDocument>().Add(clone);
            await context.SaveChangesAsync(token);

            context.Set<EcfXmlDocument>().Add(new EcfXmlDocument
            {
                EcfDocumentId = clone.EcfDocumentId,
                XmlUnsigned = patchedXml,
                XmlSigned = signedXml,
                GuidId = Guid.NewGuid().ToString(),
                RegisteredAt = nowUtc
            });

            await context.Set<EcfDocument>()
                .Where(d => d.EcfDocumentId == original.EcfDocumentId && d.EcfStatusId == EcfExpirationCorrectionPolicy.RejectedStatusId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(d => d.EcfStatusId, EcfExpirationCorrectionPolicy.SupersededStatusId)
                        .SetProperty(d => d.LastUpdateUtc, (DateTime?)nowUtc),
                    token);

            context.Set<EcfStatusHistory>().Add(new EcfStatusHistory
            {
                EcfDocumentId = original.EcfDocumentId,
                EcfStatusId = EcfExpirationCorrectionPolicy.SupersededStatusId,
                Message = $"Reemplazado por corrección de vencimiento de secuencia ({oldText} → {newText}) hecha por {userName}; documento {clone.EcfDocumentId}."
            });
            context.Set<EcfStatusHistory>().Add(new EcfStatusHistory
            {
                EcfDocumentId = clone.EcfDocumentId,
                EcfStatusId = EcfDocumentCorrectionCloner.SendPendingStatusId,
                Message = $"Vencimiento de secuencia corregido ({oldText} → {newText}) por {userName}; la transmisión a la DGII quedó en cola. Reemplaza al documento {original.EcfDocumentId}."
            });
            context.Set<SystemLog>().Add(new SystemLog
            {
                ClientId = original.ClientId,
                EcfDocumentId = clone.EcfDocumentId,
                LogLevel = "Information",
                Message = $"Corrección de vencimiento de secuencia de {original.Ncf} ({oldText} → {newText}) por {userName}.",
                CreateAtUtc = nowUtc
            });
            await context.SaveChangesAsync(token);

            return clone;
        }, IsolationLevel.ReadCommitted, cancellationToken);

        if (created is null)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.Conflict, null, "Este comprobante ya fue corregido o reenviado.");
        }

        // Se encola después de confirmar: el job nunca ve un documento que no existe. El ambiente
        // real lo impone EcfXmlValidation:TargetDgiiEnvironment, igual que en el re-encolado.
        BackgroundJob.Enqueue<EcfTransmitJob>(job => job.Execute(created.EcfDocumentId, 1, DgiiEnvironment.Production));

        return new EcfCorrectionResult(
            EcfCorrectionOutcome.Ok,
            created.GuidId,
            $"Vencimiento corregido a {newText}; el comprobante quedó en cola para reenviarse a la DGII.");
    }

    /// <summary>Misma regla que GetByGuid: hay otro intento del eNCF aceptado o más reciente.</summary>
    private Task<bool> IsSupersededAsync(int clientId, string ncf, int ecfDocumentId, CancellationToken cancellationToken) =>
        context.Set<EcfDocument>().AsNoTracking().AnyAsync(
            o => o.ClientId == clientId
                 && o.Ncf == ncf
                 && o.EcfDocumentId != ecfDocumentId
                 && (o.EcfStatusId == 10 || o.EcfDocumentId > ecfDocumentId),
            cancellationToken);

    /// <summary>
    /// Certificado activo del cliente y su contraseña, descifrados con la clave de su API key.
    /// Misma lógica que ReceivedEcfProductionService.LoadSigningMaterialAsync (privada allí; no
    /// se toca ese servicio).
    /// </summary>
    private async Task<(string CertBase64, string CertPass)?> LoadSigningMaterialAsync(int clientId, CancellationToken cancellationToken)
    {
        var apiKey = await context.Set<ApiKey>().AsNoTracking().FirstOrDefaultAsync(x => x.ClientId == clientId, cancellationToken);
        if (apiKey is null)
            return null;

        var certificate = await clientCertificateService.GetActiveCertificateAsync(x => x.ClientId == clientId, cancellationToken);
        if (certificate is null)
            return null;

        var decryptedSecretKey = encryptedService.DecryptString(apiKey.SecretKey ?? string.Empty);
        var certificateBytes = encryptedService.DecryptWithSecret(certificate.Certificate, decryptedSecretKey);
        var passwordBytes = encryptedService.DecryptWithSecret(certificate.Password, decryptedSecretKey);

        return (Convert.ToBase64String(certificateBytes), Encoding.UTF8.GetString(passwordBytes));
    }
}
