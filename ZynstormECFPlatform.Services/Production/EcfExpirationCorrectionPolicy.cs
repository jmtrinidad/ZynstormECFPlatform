namespace ZynstormECFPlatform.Services.Production;

/// <summary>
/// Cuándo se puede corregir la fecha de vencimiento de secuencia de un comprobante y reenviarlo.
/// </summary>
public static class EcfExpirationCorrectionPolicy
{
    public const int RejectedStatusId = 11;
    public const int SupersededStatusId = 13;

    /// <summary>
    /// Solo un rechazo de la DGII (11) de un tipo cuyo XML lleva FechaVencimientoSecuencia
    /// (todos menos 32 y 34), con XML sin firmar guardado y sin un intento más reciente.
    /// </summary>
    public static bool CanCorrect(int ecfStatusId, int ecfType, bool hasUnsignedXml, bool superseded) =>
        ecfStatusId == RejectedStatusId
        && ecfType is not (32 or 34)
        && hasUnsignedXml
        && !superseded;

    /// <summary>Null si la fecha nueva sirve; si no, el motivo para mostrar.</summary>
    public static string? ValidateNewDate(DateTime newExpiration, DateTime currentExpiration, DateTime todayDr)
    {
        if (newExpiration.Date < todayDr.Date)
            return "La fecha de vencimiento no puede ser anterior a hoy.";

        if (newExpiration.Date == currentExpiration.Date)
            return "La fecha nueva es igual a la que ya tiene el comprobante.";

        return null;
    }
}
