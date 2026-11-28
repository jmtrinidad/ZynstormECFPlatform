using ZynstormECFPlatform.Services.Ri;
using ZynstormECFPlatform.Services.Ri.EasyInvoice;

namespace ZynstormECFPlatform.Tests.Ri;

public class EasyInvoiceRiRendererTests
{
    private static readonly RiCompanyHeader Company =
        new("Empresa Prueba SRL", "131000001", "Calle 1, Santo Domingo", "809-555-0000", "809-555-0000");

    private static string Load(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Ri", "Fixtures", name));

    private static (byte[] Bytes, string Text, float Width) Render(string fixture)
    {
        var bytes = EasyInvoiceRiRenderer.Render(Load(fixture), Company);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(bytes);
        var text = string.Join(" ", pdf.GetPages().SelectMany(p => p.GetWords().Select(w => w.Text)));
        return (bytes, text, (float)pdf.GetPage(1).Width);
    }

    [Fact]
    public void Type31_UsesEasyInvoiceThermalTicket()
    {
        var (bytes, text, width) = Render("Paso_1_E310000000402.xml");

        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(204f, width, 0.5f);   // ticket de 72 mm de EasyInvoice, no el de 80 mm por defecto
        Assert.Contains("EMPRESA PRUEBA SRL", text);
        Assert.Contains("CRÉDITO FISCAL ELECTRÓNICA", text);
        Assert.Contains("E310000000402", text);
        Assert.Contains("VALIDO HASTA:", text);
        Assert.Contains("PRECIO", text);
        Assert.Contains("SUB-TOTAL:", text);
        Assert.Contains("DESC:", text);
        Assert.Contains("ARTÍCULOS:", text);
        Assert.Contains("REPRESENTACION IMPRESA DEL e-CF", text);
        Assert.Contains("preferirnos!", text);
    }

    [Fact]
    public void Type32_HidesValidUntil()
    {
        var (_, text, width) = Render("Paso_25_E320000000344.xml");

        Assert.Equal(204f, width, 0.5f);
        Assert.Contains("CONSUMO ELECTRÓNICA", text);
        Assert.DoesNotContain("VALIDO HASTA:", text);
    }

    [Fact]
    public void Type34_PrintsAffectedInvoiceAndModification()
    {
        var (_, text, _) = Render("Paso_E340000000002.xml");

        Assert.Contains("NOTA DE CRÉDITO ELECTRÓNICA", text);
        Assert.DoesNotContain("VALIDO HASTA:", text);
        Assert.Contains("NCF MODIFICADO:", text);
        Assert.Contains("INFORMACIÓN DE MODIFICACIÓN", text);
    }

    [Fact]
    public void Type41_UsesLetterPurchaseSheet()
    {
        var (_, text, width) = Render("Paso_E410000000007.xml");

        Assert.Equal(612f, width, 0.5f);   // carta
        Assert.Contains("COMPRAS ELECTRÓNICO", text);
        Assert.Contains("SUPLIDOR", text);
        Assert.Contains("DETALLES DE FACTURACIÓN", text);
        Assert.Contains("MEDIDA", text);
        Assert.Contains("Retención ISR", text);
        Assert.Contains("Total Neto RD$:", text);
        Assert.Contains("informales", text);
    }

    [Fact]
    public void Type43_UsesExpenseTicket()
    {
        var (_, text, width) = Render("Paso_E430000000008.xml");

        Assert.Equal(204f, width, 0.5f);
        Assert.Contains("GASTOS MENORES ELECTRÓNICO", text);
        Assert.Contains("CONCEPTO:", text);
        Assert.Contains("INFORMAL", text);
        Assert.Contains("Gastos Menores E43", text);
    }

    [Theory]
    [InlineData("46", "EXPORTACIONES")]
    [InlineData("47", "EXTERIOR")]
    public void Types46And47_PrintAsInvoiceTicket(string tipo, string titleWord)
    {
        // EasyInvoice no tiene plantilla para 46/47: salen en el ticket de factura.
        var xml = Load("Paso_1_E310000000402.xml")
            .Replace("<TipoeCF>31</TipoeCF>", $"<TipoeCF>{tipo}</TipoeCF>");

        var bytes = EasyInvoiceRiRenderer.Render(xml, Company);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(bytes);
        var text = string.Join(" ", pdf.GetPages().SelectMany(p => p.GetWords().Select(w => w.Text)));

        Assert.Equal(204f, (float)pdf.GetPage(1).Width, 0.5f);
        Assert.Contains(titleWord, text);
        Assert.Contains("SUB-TOTAL:", text);
    }

    [Fact]
    public void DefaultPdf_IsUnchanged_ByEasyInvoiceFormat()
    {
        // El PDF por defecto sigue siendo el de 80 mm (227 pt).
        var bytes = RiPdfRenderer.Render(31, Load("Paso_1_E310000000402.xml"));
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(bytes);

        Assert.Equal(227f, (float)pdf.GetPage(1).Width, 0.5f);
    }
}
