using Hangfire;
using Microsoft.Extensions.Logging;
using ZynstormECFPlatform.Services.Production;

namespace ZynstormECFPlatform.Services.Jobs;

/// <summary>
/// Job recurrente: vuelve a enviar a la DGII los comprobantes que quedaron rechazados por un fallo
/// de conexión (timeout, "Connection reset by peer"). El envío síncrono no reintenta nunca y el
/// diferido se rinde a los pocos minutos; sin este job esos comprobantes quedaban rechazados para
/// siempre. La selección está en <see cref="EcfTransportFailureSelection"/>.
/// </summary>
[AutomaticRetry(Attempts = 0)]
[DisableConcurrentExecution(timeoutInSeconds: 300)]
public class EcfTransportFailureRetryJob(IEcfRequeueService requeueService, ILogger<EcfTransportFailureRetryJob> logger)
{
    public async Task<string> RunAsync(CancellationToken cancellationToken)
    {
        var result = await requeueService.RequeueTransportFailuresAsync(
            clientId: null,
            userId: null,
            isSuperAdmin: true,
            performedBy: "el reintento automático",
            cancellationToken);

        // Siempre se registra, aunque no haya nada que reenviar, para saber que el job corrió y por qué
        // no envió (ya aceptados, rechazos reales de la DGII, etc.).
        logger.LogInformation("Reintento de fallos de conexión con la DGII: {Message}", result.Message);

        // Hangfire guarda el valor de retorno: se ve en el panel, en el detalle de cada ejecución.
        return result.Message;
    }
}
