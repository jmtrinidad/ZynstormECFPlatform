using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace ZynstormECFPlatform.Services.Ri.EasyInvoice;

/// <summary>
/// Ticket térmico de factura del formato "EasyInvoice": port de
/// <c>EasyInvoice.Reports/Invoices/InvoicePdf.cs</c> (ticket de 72 mm, columna ITBIS visible,
/// código del producto encima de la descripción) leyendo el XML firmado. Cubre 31, 32, 33, 34,
/// 44 y 45, y también 46 y 47, que EasyInvoice no tiene y se imprimen como el recibo de factura.
/// </summary>
internal sealed class EasyInvoiceInvoicePdf(RiData data, RiCompanyHeader company) : IDocument
{
    public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

    public void Compose(IDocumentContainer container)
    {
        var ecfType = EasyInvoicePrint.EcfType(data);
        var isCreditNote = ecfType == 34;
        var isDebitNote = ecfType == 33;
        var isNote = isCreditNote || isDebitNote;
        var isCredit = EasyInvoicePrint.IsCredit(data);
        var paymentLine = EasyInvoicePrint.PaymentLine(data);
        var showProductCode = data.Items.Exists(item => !string.IsNullOrWhiteSpace(item.Code));

        container.Page(page =>
        {
            page.ContinuousSize(EasyInvoicePrint.ThermalPageWidth);
            page.MarginLeft(2);
            page.MarginRight(4);
            page.MarginVertical(4);

            page.Content().Column(col =>
            {
                col.Spacing(3);
                col.Item().Column(c =>
                {
                    c.Item().AlignCenter().Text(company.Name.ToUpper()).Bold().FontSize(12);
                    c.Item().AlignCenter().Text($"RNC.: {company.Rnc}").FontSize(9.5f);
                    c.Item().AlignCenter().Text(company.Address).FontSize(9.5f);

                    if (!string.IsNullOrEmpty(company.Phone))
                    {
                        c.Item().AlignCenter().Text($"Tel.: {company.Phone}").FontSize(9.5f);
                    }

                    if (!string.IsNullOrEmpty(company.Whatsapp))
                    {
                        c.Item().AlignCenter().Text($"WA: {company.Whatsapp}").FontSize(9.5f);
                    }

                    c.Item().LineHorizontal(1f);
                    c.Item().PaddingVertical(3).AlignCenter().Text(EasyInvoicePrint.Title(ecfType)).Bold().FontSize(8.5f);
                    c.Item().LineHorizontal(1f);
                });

                col.Item().Table(tb =>
                {
                    tb.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn();
                        columns.RelativeColumn();
                    });

                    tb.Cell().Text("eNCF:").SemiBold().FontSize(8.5f);
                    tb.Cell().AlignRight().Text(string.IsNullOrEmpty(data.ENcf) ? EasyInvoicePrint.NotAvailable : data.ENcf).FontSize(8.5f);

                    // 32 y 34 no llevan fecha de vencimiento de la secuencia.
                    var validUntil = EcfRiTemplateMapper.FormatDate(data.FechaVencimientoSecuencia);
                    if (ecfType != 32 && ecfType != 34 && !string.IsNullOrEmpty(validUntil))
                    {
                        tb.Cell().Text("VALIDO HASTA:").SemiBold().FontSize(8.5f);
                        tb.Cell().AlignRight().Text(validUntil).FontSize(8.5f);
                    }

                    if (!string.IsNullOrEmpty(data.NumeroFacturaInterna))
                    {
                        tb.Cell().Text(isCreditNote ? "NOTA CRÉDITO:" : (isDebitNote ? "NOTA DÉBITO:" : "FACTURA:")).SemiBold().FontSize(8.5f);
                        tb.Cell().AlignRight().Text(data.NumeroFacturaInterna).FontSize(8.5f);
                    }

                    if (!isNote && !string.IsNullOrEmpty(paymentLine))
                    {
                        tb.Cell().Text("TIPO DE PAGO:").SemiBold().FontSize(8.5f);
                        tb.Cell().AlignRight().Text(paymentLine).FontSize(8.5f);
                    }

                    tb.Cell().Text("FECHA:").SemiBold().FontSize(8.5f);
                    tb.Cell().AlignRight().Text(data.FechaEmision).FontSize(8.5f);

                    tb.Cell().Text("CAJERO:").SemiBold().FontSize(8.5f);
                    tb.Cell().AlignRight().Text(EcfRiTemplateMapper.CertificationCashier).FontSize(8.5f);
                });

                col.Item().LineHorizontal(1f);

                col.Item().Table(tb =>
                {
                    tb.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn();
                        columns.RelativeColumn();
                    });

                    tb.Cell().Text("CLIENTE:").SemiBold().FontSize(8.5f);
                    tb.Cell().AlignRight().Text(string.IsNullOrEmpty(data.Buyer.Name) ? "CONSUMIDOR FINAL" : data.Buyer.Name).FontSize(8.5f);

                    tb.Cell().Text("RNC/CED:").SemiBold().FontSize(8.5f);
                    tb.Cell().AlignRight().Text(string.IsNullOrEmpty(data.Buyer.Document) ? EasyInvoicePrint.NotAvailable : data.Buyer.Document).FontSize(8.5f);
                });

                if (isNote && !string.IsNullOrEmpty(data.NcfModificado))
                {
                    col.Item().LineHorizontal(1f);
                    col.Item().Table(tb =>
                    {
                        tb.ColumnsDefinition(columns =>
                        {
                            columns.RelativeColumn();
                            columns.RelativeColumn();
                        });

                        tb.Cell().ColumnSpan(2).PaddingBottom(2).Text("DATOS FACTURA AFECTADA").Bold().FontSize(8.5f);

                        tb.Cell().Text("NCF MODIFICADO:").SemiBold().FontSize(8.5f);
                        tb.Cell().AlignRight().Text(data.NcfModificado).FontSize(8.5f);

                        if (!string.IsNullOrEmpty(paymentLine))
                        {
                            tb.Cell().Text("TIPO DE PAGO:").SemiBold().FontSize(8.5f);
                            tb.Cell().AlignRight().Text(paymentLine).FontSize(8.5f);
                        }
                    });
                }

                col.Item().LineHorizontal(1f);

                col.Item().Table(tb =>
                {
                    tb.ColumnsDefinition(columns =>
                    {
                        columns.ConstantColumn(EasyInvoicePrint.DescriptionWidth);
                        columns.ConstantColumn(EasyInvoicePrint.UnitPriceWidth);
                        columns.ConstantColumn(EasyInvoicePrint.ItbisWidth);
                        columns.ConstantColumn(EasyInvoicePrint.TotalWidth);
                    });

                    tb.Header(header =>
                    {
                        // El código va en su propia línea, encima de la descripción.
                        if (showProductCode)
                        {
                            header.Cell().ColumnSpan(4).ShowOnce().PaddingTop(1).PaddingLeft(2).Text("COD").Bold().FontSize(8);
                        }

                        header.Cell().ShowOnce().PaddingVertical(1).PaddingLeft(2).Text("DESC").Bold().FontSize(8);
                        header.Cell().ShowOnce().PaddingHorizontal(2).PaddingVertical(1).AlignRight().Text("PRECIO").Bold().FontSize(8);
                        header.Cell().ShowOnce().PaddingHorizontal(2).PaddingVertical(1).AlignRight().Text("ITBIS").Bold().FontSize(8);
                        header.Cell().ShowOnce().PaddingHorizontal(2).PaddingVertical(1).AlignRight().Text("TOTAL").Bold().FontSize(8);
                    });

                    foreach (var item in data.Items)
                    {
                        // El XML trae el precio sin ITBIS (como EasyInvoice con la columna ITBIS
                        // visible); el total de la línea lleva el ITBIS incluido.
                        var itbis = EasyInvoicePrint.ItemItbis(item, data.Totals);
                        // Exento de ITBIS: el precio lleva una "E" al final (p. ej. 500.00E).
                        var isExempt = item.IndicadorFacturacion == 4 || itbis <= 0m;
                        var priceLabel = EasyInvoicePrint.Plain(item.Price) + (isExempt ? "E" : string.Empty);

                        if (showProductCode)
                        {
                            tb.Cell().ColumnSpan(4).PaddingTop(1.5f).PaddingLeft(2).Text(item.Code.Trim()).FontSize(7.5f).LineHeight(1f);
                        }

                        tb.Cell().ColumnSpan(4).PaddingTop(showProductCode ? 0 : 1.5f).PaddingLeft(2).Text(item.Description).FontSize(8).LineHeight(1f);
                        tb.Cell().PaddingLeft(2).Text(EasyInvoicePrint.QuantityLabel(item.Quantity, item.UnidadMedida).Replace(' ', ' ')).FontSize(7.5f).SemiBold().LineHeight(1f);
                        tb.Cell().AlignRight().PaddingHorizontal(2).Text(priceLabel).FontSize(7.5f).LineHeight(1f);
                        tb.Cell().AlignRight().PaddingHorizontal(2).Text(EasyInvoicePrint.Plain(itbis)).FontSize(7.5f).LineHeight(1f);
                        tb.Cell().AlignRight().PaddingHorizontal(2).Text(EasyInvoicePrint.Plain(item.Amount + itbis)).FontSize(7.5f).LineHeight(1f);
                    }
                });

                col.Item().LineHorizontal(1f);

                // MontoItem del XML ya viene neto del descuento: SUB-TOTAL se muestra antes del
                // descuento para que cuadre SUB-TOTAL - DESC + ITBIS == TOTAL, como en EasyInvoice.
                var discount = data.Items.Sum(item => item.Discount);
                col.Item().Table(tb =>
                {
                    tb.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn();
                        columns.RelativeColumn();
                    });

                    tb.Cell().Text("SUB-TOTAL:").Bold().FontSize(9);
                    tb.Cell().AlignRight().Text(EasyInvoicePrint.Money(data.Totals.SubTotal + discount)).Bold().FontSize(9);

                    tb.Cell().Text("DESC:").Bold().FontSize(9);
                    tb.Cell().AlignRight().Text("-" + EasyInvoicePrint.Money(discount)).Bold().FontSize(9);

                    tb.Cell().Text("ITBIS:").Bold().FontSize(9);
                    tb.Cell().AlignRight().Text(EasyInvoicePrint.Money(data.Totals.Itbis)).Bold().FontSize(9);

                    tb.Cell().Text("TOTAL RD$:").Bold().FontSize(11);
                    tb.Cell().AlignRight().Text(EasyInvoicePrint.Money(data.Totals.Total)).Bold().FontSize(11);
                });

                if (isNote && (!string.IsNullOrEmpty(data.CodigoModificacion) || !string.IsNullOrEmpty(data.RazonModificacion)))
                {
                    col.Item().LineHorizontal(1f);
                    col.Item().PaddingVertical(2).Column(noteCol =>
                    {
                        noteCol.Item().Text("INFORMACIÓN DE MODIFICACIÓN").Bold().FontSize(8);
                        noteCol.Item().Text(txt =>
                        {
                            txt.Span("Código Mod.: ").Bold().FontSize(7.5f);
                            txt.Span(EcfRiTemplateMapper.ModificationCodeLabel(data.CodigoModificacion)).FontSize(7.5f);
                        });
                        noteCol.Item().Text(txt =>
                        {
                            txt.Span("Razón / Concepto: ").Bold().FontSize(7.5f);
                            txt.Span(data.RazonModificacion).FontSize(7.5f);
                        });
                    });
                }

                col.Item().Table(tb =>
                {
                    tb.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn();
                        columns.RelativeColumn();
                    });

                    tb.Cell().Text("ARTÍCULOS:").SemiBold().FontSize(8.5f);
                    tb.Cell().AlignRight().Text($"{data.Items.Count}").FontSize(8.5f);

                    tb.Cell().Text(isCredit ? "CRÉDITO:" : "CONTADO:").SemiBold().FontSize(8.5f);
                    tb.Cell().AlignRight().Text(EasyInvoicePrint.Money(data.Totals.Total)).FontSize(8.5f);

                    if (!isCredit)
                    {
                        // El XML no trae lo entregado: se redondea el total hacia arriba (mismo
                        // criterio que el PDF por defecto de la certificación).
                        var received = data.Totals.Total == decimal.Truncate(data.Totals.Total)
                            ? data.Totals.Total
                            : Math.Ceiling(data.Totals.Total);

                        tb.Cell().Text("TOTAL RECIBIDO:").SemiBold().FontSize(8.5f);
                        tb.Cell().AlignRight().Text(EasyInvoicePrint.Money(received)).FontSize(8.5f);

                        tb.Cell().Text("SU CAMBIO:").SemiBold().FontSize(8.5f);
                        tb.Cell().AlignRight().Text(EasyInvoicePrint.Money(received - data.Totals.Total)).FontSize(8.5f);
                    }
                });

                if (isCredit)
                {
                    col.Item().Text("");
                    col.Item().LineHorizontal(1f);
                    col.Item().AlignCenter().Text("FIRMA REQUERIDA").SemiBold().FontSize(8.5f);
                }

                col.Item().LineHorizontal(1f);

                if (!string.IsNullOrEmpty(data.QrUrl))
                {
                    var qr = EasyInvoicePrint.QrPng(data.QrUrl);
                    if (qr is not null)
                    {
                        col.Item().AlignCenter().Width(110).Image(qr);
                    }

                    var (securityCode, signatureDate) = EasyInvoicePrint.Stamp(data);

                    col.Item().AlignCenter().Text(txt =>
                    {
                        txt.Span("Codigo seguridad: ").Bold().FontSize(8);
                        txt.Span(securityCode).FontSize(8);
                    });

                    col.Item().AlignCenter().Text(txt =>
                    {
                        txt.Span("Fecha firma digital: ").Bold().FontSize(8);
                        txt.Span(signatureDate).FontSize(8);
                    });

                    col.Item().AlignCenter().Text("REPRESENTACION IMPRESA DEL e-CF").Bold().FontSize(8);
                }

                col.Item().AlignCenter().Text("¡Gracias por preferirnos!").Italic().FontSize(8.5f);
            });
        });
    }
}
