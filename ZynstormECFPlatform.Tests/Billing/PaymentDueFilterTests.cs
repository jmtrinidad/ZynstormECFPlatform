using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Services.Billing;

namespace ZynstormECFPlatform.Tests.Billing;

public class PaymentDueFilterTests
{
    private static readonly DateTime Today = new(2026, 12, 4);

    private static bool ClientMatches(Client client, params int[] withOverage) =>
        PaymentDueFilter.Clients(Today.AddHours(15), withOverage).Compile()(client);

    private static bool AccountMatches(BillingAccount account, params int[] withOverage) =>
        PaymentDueFilter.Accounts(Today.AddHours(15), withOverage).Compile()(account);

    [Theory]
    [InlineData(-30, true)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(40, false)]
    public void Clients_IncludesPaymentsDueTodayOrEarlier(int daysFromToday, bool expected)
    {
        Assert.Equal(expected, ClientMatches(new Client { NextPaymentDate = Today.AddDays(daysFromToday) }));
    }

    [Fact]
    public void Clients_IncludesATimeLaterOnTheDueDay()
    {
        Assert.True(ClientMatches(new Client { NextPaymentDate = Today.AddHours(23) }));
    }

    [Fact]
    public void Clients_ExcludesAClientWithoutPaymentDate()
    {
        Assert.False(ClientMatches(new Client()));
    }

    [Fact]
    public void Clients_IncludesASuspendedClient()
    {
        Assert.True(ClientMatches(new Client { PaymentSuspendedAtUtc = Today }));
    }

    [Fact]
    public void Clients_IncludesAnUpToDateClientWithPendingOverage()
    {
        var client = new Client { ClientId = 7, NextPaymentDate = Today.AddDays(40) };

        Assert.True(ClientMatches(client, 7));
        Assert.False(ClientMatches(client, 8));
    }

    [Fact]
    public void Accounts_FollowTheSameRules()
    {
        Assert.True(AccountMatches(new BillingAccount { NextPaymentDate = Today }));
        Assert.True(AccountMatches(new BillingAccount { PaymentSuspendedAtUtc = Today }));
        Assert.True(AccountMatches(new BillingAccount { BillingAccountId = 3, NextPaymentDate = Today.AddDays(5) }, 3));
        Assert.False(AccountMatches(new BillingAccount { NextPaymentDate = Today.AddDays(1) }));
        Assert.False(AccountMatches(new BillingAccount()));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(15, true)]
    [InlineData(16, false)]
    public void SummaryCandidates_ReachesUpToTheWarningWindow(int daysFromToday, bool expected)
    {
        var matches = PaymentDueFilter.SummaryCandidates(Today.AddHours(15), 15).Compile();

        Assert.Equal(expected, matches(new Client { NextPaymentDate = Today.AddDays(daysFromToday) }));
    }

    [Fact]
    public void SummaryCandidates_IncludesSuspendedAndExcludesClientsWithoutDate()
    {
        var matches = PaymentDueFilter.SummaryCandidates(Today, 15).Compile();

        Assert.True(matches(new Client { PaymentSuspendedAtUtc = Today }));
        Assert.False(matches(new Client()));
    }
}
