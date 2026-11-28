using System.Text.Json;
using ZynstormECFPlatform.Abstractions.Services;
using ZynstormECFPlatform.Dtos;

namespace ZynstormECFPlatform.Tests.Production;

/// <summary>
/// El reintento de fallos de conexión reconoce la transmisión por el texto que SaveTransmissionAsync
/// guarda en ResponsePayload. Si el serializador cambia, la selección deja de encontrar nada.
/// </summary>
public class TransportFailurePayloadTests
{
    [Fact]
    public void SavedPayload_ContainsTheTransportFailureMarker()
    {
        var transmission = new DgiiTransmissionResult
        {
            Error = "No fue posible conectar con DGII para Resumen B2C/RFCE.",
            Mensaje = "Connection reset by peer",
            TransportFailure = true
        };

        // Misma forma que ReceivedEcfProductionService.SaveTransmissionAsync.
        var payload = JsonSerializer.Serialize(new { transmission, status = (DgiiStatusResponse?)null });

        Assert.Contains("\"TransportFailure\":true", payload);
    }
}
