using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Services.Billing;

namespace ZynstormECFPlatform.Tests.Billing;

public class PaymentSummaryBuilderTests
{
    private static readonly DateTime Today = new(2026, 12, 4);

    private static Client ClientDueIn(int? days, bool suspended = false) => new()
    {
        Plan = new Plan { MonthlyFee = 1000m },
        PaidMonths = 1,
        NextPaymentDate = days is int value ? Today.AddDays(value) : null,
        PaymentSuspendedAtUtc = suspended ? Today : null
    };

    [Fact]
    public void Build_CountsOverdueSuspendedAndDueSoonSeparately()
    {
        var clients = new[]
        {
            ClientDueIn(-2),
            ClientDueIn(-10, suspended: true),
            ClientDueIn(0),
            ClientDueIn(8),
            ClientDueIn(40)
        };

        var summary = PaymentSummaryBuilder.Build(clients, totalClients: 9, warningDays: 15, today: Today);

        Assert.Equal(9, summary.TotalClients);
        Assert.Equal(1, summary.OverdueCount);
        Assert.Equal(1, summary.SuspendedCount);
        Assert.Equal(2, summary.DueSoonCount);
    }

    [Fact]
    public void Build_AddsTheCycleTotalOfEveryOverdueClient_IncludingSuspendedOnes()
    {
        var clients = new[] { ClientDueIn(-2), ClientDueIn(-10, suspended: true), ClientDueIn(0), ClientDueIn(null) };

        var summary = PaymentSummaryBuilder.Build(clients, totalClients: 4, warningDays: 15, today: Today);

        Assert.Equal(2000m, summary.OverdueAmount);
    }
}
