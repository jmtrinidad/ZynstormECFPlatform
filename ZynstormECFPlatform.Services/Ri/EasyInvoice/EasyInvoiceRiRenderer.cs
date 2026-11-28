using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using ZynstormECFPlatform.Core.Enums;

namespace ZynstormECFPlatform.Services.Ri.EasyInvoice;

/// <summary>
/// PDF de la RI con el formato "EasyInvoice" (<see cref="Core.Entities.RiTemplateEngine.EasyInvoice"/>):
/// las plantillas de EasyInvoice validadas por la DGII. 41 → hoja carta de compras, 43 → ticket de
/// gastos menores, el resto (31-34, 44-47) → ticket de factura. Independiente de
/// <see cref="RiPdfRenderer"/>, que sigue siendo el PDF por defecto.
/// </summary>
public static class EasyInvoiceRiRenderer
{
    static EasyInvoiceRiRenderer()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public static byte[] Render(string signedXml, RiCompanyHeader? company = null)
    {
        var data = EcfRiDataMapper.Map(signedXml, DgiiEnvironment.CerteCF);

        // Sin cliente (pruebas) el encabezado sale del emisor del XML.
        company ??= new RiCompanyHeader(data.Issuer.Name, data.Issuer.Document, data.Issuer.Address, data.Issuer.Phone, string.Empty);

        IDocument document = EasyInvoicePrint.EcfType(data) switch
        {
            41 => new EasyInvoicePurchasePdf(data, company),
            43 => new EasyInvoiceExpensePdf(data, company),
            _ => new EasyInvoiceInvoicePdf(data, company),
        };

        return document.GeneratePdf();
    }
}
