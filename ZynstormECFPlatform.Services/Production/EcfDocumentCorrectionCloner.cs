using System.Reflection;
using ZynstormECFPlatform.Core.Entities;

namespace ZynstormECFPlatform.Services.Production;

/// <summary>
/// Copia un comprobante rechazado como un intento nuevo del mismo eNCF para la corrección de
/// vencimiento. Copia las columnas (no las navegaciones) del documento y de sus detalles,
/// totales, impuestos adicionales y descuentos/recargos; no copia transmisiones, XML, historial
/// ni logs. El original no se modifica.
/// </summary>
public static class EcfDocumentCorrectionCloner
{
    public const int SendPendingStatusId = 7;

    public static EcfDocument Clone(EcfDocument original, DateTime newExpiration, DateTime signatureTimeDr, DateTime nowUtc)
    {
        var clone = CopyColumns(original, nowUtc);
        clone.EcfDocumentId = 0;
        clone.EcfStatusId = SendPendingStatusId;
        clone.SequenceExpirationDate = newExpiration.Date;
        clone.SignatureDateTime = signatureTimeDr;
        clone.HangfireJobId = null;
        clone.BillingCountedAtUtc = null;

        foreach (var source in original.EcfDocumentDetails)
        {
            var copy = CopyColumns(source, nowUtc);
            copy.EcfDocumentDetailId = 0;
            copy.EcfDocumentId = 0;
            clone.EcfDocumentDetails.Add(copy);
        }

        foreach (var source in original.EcfDocumentTotals)
        {
            var copy = CopyColumns(source, nowUtc);
            copy.EcfDocumentTotalId = 0;
            copy.EcfDocumentId = 0;
            clone.EcfDocumentTotals.Add(copy);
        }

        foreach (var source in original.EcfDocumentAdditionalTaxes)
        {
            var copy = CopyColumns(source, nowUtc);
            copy.EcfDocumentAdditionalTaxId = 0;
            copy.EcfDocumentId = 0;
            clone.EcfDocumentAdditionalTaxes.Add(copy);
        }

        foreach (var source in original.EcfGlobalAdjustments)
        {
            var copy = CopyColumns(source, nowUtc);
            copy.EcfGlobalAdjustmentId = 0;
            copy.EcfDocumentId = 0;
            clone.EcfGlobalAdjustments.Add(copy);
        }

        return clone;
    }

    /// <summary>Copia las propiedades escalares (tipos de valor y string); deja las navegaciones vacías.</summary>
    private static T CopyColumns<T>(T source, DateTime nowUtc) where T : BaseEntity, new()
    {
        var target = new T();

        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0)
                continue;

            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (type.IsValueType || type == typeof(string))
                property.SetValue(target, property.GetValue(source));
        }

        target.GuidId = Guid.NewGuid().ToString();
        target.RegisteredAt = nowUtc;
        target.LastUpdateUtc = null;
        target.IsDeleted = false;
        target.DeletedTimeUtc = null;
        return target;
    }
}
