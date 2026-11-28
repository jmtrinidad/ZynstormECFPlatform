using System.Globalization;

namespace ZynstormECFPlatform.Services.Ri.EasyInvoice;

/// <summary>
/// Reglas compartidas de las plantillas portadas de EasyInvoice (<c>EasyInvoice.Reports</c>):
/// ancho del papel térmico, formato de montos, títulos por tipo de e-CF y el sello del e-CF
/// (QR, código de seguridad y fecha de firma). Los datos salen del XML firmado (<see cref="RiData"/>).
/// </summary>
internal static class EasyInvoicePrint
{
    private static readonly CultureInfo Culture = new("es-DO");

    /// <summary>EasyInvoice ThermalPaper: 204 pt ≈ 72 mm, el máximo que admite la impresora térmica.</summary>
    public const float ThermalPageWidth = 204f;

    // EasyInvoice ThermalDetailLayout con la columna ITBIS visible.
    private const float HorizontalMargins = 6f;
    public const float UnitPriceWidth = 44f;
    public const float ItbisWidth = 38f;
    public const float TotalWidth = 46f;
    public const float DescriptionWidth = ThermalPageWidth - HorizontalMargins - UnitPriceWidth - ItbisWidth - TotalWidth;

    public const string NotAvailable = "N/D";

    /// <summary>EasyInvoice ThermalMoney.Format: "RD$1,234.50".</summary>
    public static string Money(decimal amount) => amount < 0
        ? $"-RD${(-amount).ToString("N2", Culture)}"
        : $"RD${amount.ToString("N2", Culture)}";

    /// <summary>EasyInvoice ThermalMoney.Plain: monto sin signo para las columnas del detalle.</summary>
    public static string Plain(decimal amount) => amount < 0
        ? $"-{(-amount).ToString("N2", Culture)}"
        : amount.ToString("N2", Culture);

    /// <summary>Formato {0:C2} de EasyInvoice (cultura es-DO).</summary>
    public static string Currency(decimal amount) => string.Format(Culture, "{0:C2}", amount);

    /// <summary>
    /// Título del comprobante: la descripción del NcfType de EasyInvoice en mayúsculas. 46 y 47
    /// no tienen plantilla propia en EasyInvoice y se imprimen como el recibo de factura.
    /// </summary>
    public static string Title(int ecfType) => ecfType switch
    {
        31 => "FACTURA DE CRÉDITO FISCAL ELECTRÓNICA",
        32 => "FACTURA DE CONSUMO ELECTRÓNICA",
        33 => "NOTA DE DÉBITO ELECTRÓNICA",
        34 => "NOTA DE CRÉDITO ELECTRÓNICA",
        41 => "COMPRAS ELECTRÓNICO",
        43 => "GASTOS MENORES ELECTRÓNICO",
        44 => "REGÍMENES ESPECIALES ELECTRÓNICO",
        45 => "GUBERNAMENTAL ELECTRÓNICO",
        46 => "COMPROBANTE PARA EXPORTACIONES ELECTRÓNICO",
        47 => "COMPROBANTE PARA PAGOS AL EXTERIOR ELECTRÓNICO",
        _ => "FACTURA"
    };

    public static int EcfType(RiData data) =>
        int.TryParse(data.TipoeCF, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;

    public static bool IsCredit(RiData data) => data.TipoPago == 2;

    /// <summary>
    /// Línea única de TIPO DE PAGO del ticket: "CONTADO", o en crédito "CRÉDITO 30 DÍAS" (los días
    /// salen de TerminoPago o de FechaLimitePago; sin ellos 30, como EasyInvoice). Vacío sin TipoPago.
    /// </summary>
    public static string PaymentLine(RiData data)
    {
        switch (data.TipoPago)
        {
            case 1:
                return "CONTADO";
            case 2:
                // "30 DÍAS" calculado, o el TerminoPago del XML tal cual.
                return $"CRÉDITO {EcfRiTemplateMapper.PaymentCondition(data).ToUpperInvariant()}";
            case 3:
                return "GRATUITO";
            default:
                return string.Empty;
        }
    }

    /// <summary>Tasa ITBIS de la línea (porcentaje, 18 = 18%); 0 = exenta.</summary>
    public static decimal ItbisRate(RiItem item, RiTotals totals) =>
        EcfRiTemplateMapper.ItbisRateFor(item.IndicadorFacturacion, totals);

    /// <summary>ITBIS de la línea: MontoITBIS si viene; si no, monto x tasa.</summary>
    public static decimal ItemItbis(RiItem item, RiTotals totals) =>
        item.Itbis > 0 ? item.Itbis : Math.Round(item.Amount * ItbisRate(item, totals) / 100m, 2);

    /// <summary>
    /// EasyInvoice MeasureBreakdown.QuantityOfBaseLabel para la medida base: "2.00 Und". La
    /// abreviatura sale del código DGII de UnidadMedida; sin unidad queda solo la cantidad.
    /// </summary>
    public static string QuantityLabel(decimal quantity, int unidadMedida)
    {
        var qty = quantity.ToString("N2", CultureInfo.InvariantCulture);
        var code = EcfRiTemplateMapper.UnitAbbreviation(unidadMedida);
        var unit = code.Length > 0 ? char.ToUpperInvariant(code[0]) + code[1..].ToLowerInvariant() : string.Empty;
        return unit.Length > 0 ? $"{qty} {unit}" : qty;
    }

    /// <summary>Abreviatura de la medida en mayúsculas (columna MEDIDA de la compra); "-" sin unidad.</summary>
    public static string MeasureCode(int unidadMedida)
    {
        var code = EcfRiTemplateMapper.UnitAbbreviation(unidadMedida);
        return string.IsNullOrEmpty(code) ? "-" : code.ToUpperInvariant();
    }

    /// <summary>
    /// Sello del e-CF con las reglas de EcfStampInfo de EasyInvoice: primero los parámetros del QR
    /// (largos o cortos) y, si faltan, el valor del XML firmado.
    /// </summary>
    public static (string SecurityCode, string SignatureDate) Stamp(RiData data) =>
        (FirstAvailable(QueryParam(data.QrUrl, "CodigoSeguridad"), QueryParam(data.QrUrl, "CS"), data.SecurityCode),
         FirstAvailable(QueryParam(data.QrUrl, "FechaFirma"), QueryParam(data.QrUrl, "FF"), data.FechaFirma));

    /// <summary>PNG del QR, o null si no se pudo generar (el documento se imprime sin la imagen).</summary>
    public static byte[]? QrPng(string url)
    {
        try
        {
            using var generator = new QRCoder.QRCodeGenerator();
            using var data = generator.CreateQrCode(url, QRCoder.QRCodeGenerator.ECCLevel.M);
            using var code = new QRCoder.PngByteQRCode(data);
            return code.GetGraphic(5);
        }
        catch
        {
            return null;
        }
    }

    private static string FirstAvailable(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && candidate != NotAvailable)
            {
                return candidate;
            }
        }

        return NotAvailable;
    }

    private static string? QueryParam(string url, string name)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        var queryStart = url.IndexOf('?');
        if (queryStart == -1)
        {
            return null;
        }

        foreach (var part in url[(queryStart + 1)..].Split('&'))
        {
            var keyValue = part.Split('=', 2);
            if (keyValue.Length == 2 && string.Equals(keyValue[0], name, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(keyValue[1]);
            }
        }

        return null;
    }
}
