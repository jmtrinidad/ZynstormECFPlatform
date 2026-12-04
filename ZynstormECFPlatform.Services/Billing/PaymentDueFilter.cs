using System.Linq.Expressions;
using ZynstormECFPlatform.Core.Entities;

namespace ZynstormECFPlatform.Services.Billing;

/// <summary>
/// Filtros del seguimiento de pagos como expresiones, para que se resuelvan en la base de datos.
/// Un pago está "por pagar" si su fecha es hoy o ya pasó, está suspendido o debe excedente de meses cerrados.
/// </summary>
public static class PaymentDueFilter
{
    public static Expression<Func<Client, bool>> Clients(DateTime today, IEnumerable<int> clientIdsWithOverage)
    {
        var tomorrow = today.Date.AddDays(1);
        var ids = clientIdsWithOverage.ToList();

        return c => c.PaymentSuspendedAtUtc != null || c.NextPaymentDate < tomorrow || ids.Contains(c.ClientId);
    }

    public static Expression<Func<BillingAccount, bool>> Accounts(DateTime today, IEnumerable<int> accountIdsWithOverage)
    {
        var tomorrow = today.Date.AddDays(1);
        var ids = accountIdsWithOverage.ToList();

        return a => a.PaymentSuspendedAtUtc != null || a.NextPaymentDate < tomorrow || ids.Contains(a.BillingAccountId);
    }

    /// <summary>Únicos clientes que suman en las tarjetas resumen: suspendidos, vencidos o por vencer.</summary>
    public static Expression<Func<Client, bool>> SummaryCandidates(DateTime today, int warningDays)
    {
        var limit = today.Date.AddDays(warningDays + 1);

        return c => c.PaymentSuspendedAtUtc != null || c.NextPaymentDate < limit;
    }
}
