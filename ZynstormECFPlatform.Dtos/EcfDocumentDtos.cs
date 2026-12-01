namespace ZynstormECFPlatform.Dtos
{
    public class EcfDocumentViewDto
    {
        public string Id { get; set; } = null!; // GuidId
        public string Ncf { get; set; } = null!;
        public int ClientId { get; set; } // Cliente emisor (nuestro cliente)
        public string ClientName { get; set; } = null!; // Client.Name
        public string ClientRnc { get; set; } = null!; // Client.Rnc
        public string BuyerName { get; set; } = null!; // CustomerName (comprador)
        public string BuyerRnc { get; set; } = null!; // CustomerRnc (comprador)
        public string Type { get; set; } = null!; // FE, FC, NC, ND
        public decimal Amount { get; set; } // Total
        public decimal Itbis { get; set; } // Itbistotal
        public string Status { get; set; } = null!; // accepted, pending, rejected, processing
        public string? DgiiTrackId { get; set; } // TrackId de la última transmisión
        public string SentDate { get; set; } = null!; // Fecha de emisión formateada
        public string? ResponseDate { get; set; } // Fecha de procesamiento o respuesta
        public string? Xml { get; set; } // Solo poblado en consulta por GUID
        public string? DgiiMessage { get; set; } // Mensaje devuelto por la DGII
        public string? RequeueAction { get; set; } // "transmit" | "track" | null: qué se puede hacer con un comprobante atascado
        public bool CanCorrectSequenceExpiration { get; set; } // Solo en consulta por GUID: rechazado por la DGII y se puede corregir el vencimiento
        public string? SequenceExpirationDate { get; set; } // yyyy-MM-dd; solo en consulta por GUID
        public string? QrUrl { get; set; } // Solo en consulta por GUID: URL de consulta DGII (ConsultaTimbre/ConsultaTimbreFC) del comprobante
        public string? SecurityCode { get; set; } // Solo en consulta por GUID: código de seguridad del QR
        public string? SignatureDate { get; set; } // Solo en consulta por GUID: FechaHoraFirma usada en el QR
    }

    public class EcfDocumentStatsDto
    {
        public int Aceptadas { get; set; }
        public int Pendientes { get; set; }
        public int Procesando { get; set; }
        public int Rechazadas { get; set; }
        public int Reemplazadas { get; set; } // Intentos fallidos reemplazados por otro envío del mismo eNCF
    }

    public class CorrectSequenceExpirationRequestDto
    {
        public string? SequenceExpirationDate { get; set; } // yyyy-MM-dd
    }
}
