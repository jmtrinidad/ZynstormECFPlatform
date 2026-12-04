using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Core.Enums;
using ZynstormECFPlatform.Dtos;

namespace ZynstormECFPlatform.Services.Billing;

/// <summary>Totales del seguimiento de pagos. Función pura: los clientes llegan con su plan cargado.</summary>
public static class PaymentSummaryBuilder
{
    public static ClientPaymentSummaryDto Build(
        IEnumerable<Client> clients,
        int totalClients,
        int warningDays,
        DateTime today)
    {
        var summary = new ClientPaymentSummaryDto { TotalClients = totalClients };

        foreach (var client in clients)
        {
            var status = PaymentCalculator.GetPaymentStatus(client.NextPaymentDate, warningDays, today).Status;
            var suspended = client.PaymentSuspendedAtUtc != null;

            if (suspended) summary.SuspendedCount++;
            if (status == PaymentStatus.DueSoon) summary.DueSoonCount++;
            if (status != PaymentStatus.Overdue) continue;

            if (!suspended) summary.OverdueCount++;
            summary.OverdueAmount += PaymentCalculator.CalculateCycle(client, today).Total;
        }

        return summary;
    }
}
