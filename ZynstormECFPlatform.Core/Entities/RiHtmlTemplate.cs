namespace ZynstormECFPlatform.Core.Entities;

/// <summary>
/// Formato de Representación Impresa de la biblioteca (reutilizable). Con <see cref="Engine"/>
/// = <see cref="RiTemplateEngine.Html"/> es un HTML subido y ya saneado; con
/// <see cref="RiTemplateEngine.EasyInvoice"/> es el formato fijo del sistema que genera los PDF
/// de EasyInvoice y su <see cref="Html"/> queda vacío.
/// </summary>
public class RiHtmlTemplate : BaseEntity
{
    public int RiHtmlTemplateId { get; set; }

    public string Name { get; set; } = null!;

    public string FileName { get; set; } = null!;

    public string Html { get; set; } = null!;

    /// <summary>Motor que genera la RI: <see cref="RiTemplateEngine"/>.</summary>
    public string Engine { get; set; } = RiTemplateEngine.Html;

    public virtual ICollection<ClientType> ClientTypes { get; set; } = [];

    public virtual ICollection<ClientTypeTemplate> ClientTypeLinks { get; set; } = [];

    public virtual ICollection<Client> Clients { get; set; } = [];
}

/// <summary>Motores de formato de RI.</summary>
public static class RiTemplateEngine
{
    /// <summary>HTML con marcadores {{...}} subido por el usuario.</summary>
    public const string Html = "Html";

    /// <summary>Formato del sistema: PDF de EasyInvoice (ticket 80mm; 41 y 43 con sus propias plantillas).</summary>
    public const string EasyInvoice = "EasyInvoice";

    /// <summary>GuidId fijo del formato "EasyInvoice" sembrado por la migración.</summary>
    public const string EasyInvoiceGuidId = "6f1c2a3e-7d84-4b0e-9a51-ea5e1f0ce001";

    public const string EasyInvoiceName = "EasyInvoice";
}
