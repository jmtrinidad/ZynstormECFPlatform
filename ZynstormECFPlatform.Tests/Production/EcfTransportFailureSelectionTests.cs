using ZynstormECFPlatform.Services.Production;

namespace ZynstormECFPlatform.Tests.Production;

public class EcfTransportFailureSelectionTests
{
    private static readonly DateTime Now = new(2026, 11, 28, 15, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(72);

    private static EcfTransportFailureCandidate Doc(
        int id,
        string ncf = "E320000000524",
        int status = 12,
        bool transportFailure = true,
        bool hasTrackId = false,
        bool hasSignedXml = true,
        int clientId = 1,
        double minutesIdle = 10,
        double hoursOld = 1) =>
        new(id, clientId, ncf, status, hasSignedXml, hasTrackId, transportFailure, 1,
            Now.AddHours(-hoursOld), Now.AddMinutes(-minutesIdle));

    [Fact]
    public void TransportFailure_IsSelected()
    {
        var selected = EcfTransportFailureSelection.Select([Doc(1)], Now, MaxAge);
        Assert.Equal([1], selected.Select(d => d.EcfDocumentId));
    }

    [Fact]
    public void SameNcfSentSeveralTimes_OnlyTheLatestIsRequeued()
    {
        // Como E320000000524 en la captura: cuatro envíos rechazados por conexión.
        var selected = EcfTransportFailureSelection.Select([Doc(1), Doc(2), Doc(3), Doc(4)], Now, MaxAge);
        Assert.Equal([4], selected.Select(d => d.EcfDocumentId));
    }

    [Fact]
    public void Decide_ExplainsWhyEachNcfIsNotRequeued()
    {
        var decisions = EcfTransportFailureSelection.Decide(
            [
                Doc(1, ncf: "E320000000522"), Doc(2, ncf: "E320000000522", status: 10, transportFailure: false),
                Doc(3, ncf: "E320000000525", transportFailure: false),
                Doc(4, ncf: "E320000000524"),
            ],
            Now, MaxAge);

        Assert.Equal(EcfRetrySkipReason.AlreadyAccepted, decisions.Single(d => d.Ncf == "E320000000522").Reason);
        Assert.Equal(EcfRetrySkipReason.DgiiRejected, decisions.Single(d => d.Ncf == "E320000000525").Reason);
        Assert.Equal(EcfRetrySkipReason.None, decisions.Single(d => d.Ncf == "E320000000524").Reason);

        var text = EcfTransportFailureSelection.DescribeSkipped(decisions);
        Assert.Contains("1 ya aceptado(s) en otro envío (E320000000522)", text);
        Assert.Contains("E320000000525", text);
        Assert.DoesNotContain("E320000000524", text);
    }

    [Fact]
    public void ReplacedOlderAttempts_DoNotBlockTheLatest()
    {
        // Los intentos viejos quedan en 13 (reemplazado); el último fallido se sigue reintentando.
        var selected = EcfTransportFailureSelection.Select([Doc(1, status: 13), Doc(2, status: 13), Doc(3)], Now, MaxAge);
        Assert.Equal([3], selected.Select(d => d.EcfDocumentId));
    }

    [Fact]
    public void Superseded_OlderFailedAttemptsAreReplacedByTheLatest()
    {
        // E320000000524: cuatro envíos fallidos; quedan reemplazados los tres primeros.
        var superseded = EcfTransportFailureSelection.Superseded([Doc(1), Doc(2), Doc(3), Doc(4)]);
        Assert.Equal([(1, 4), (2, 4), (3, 4)], superseded);
    }

    [Fact]
    public void Superseded_WhenAccepted_AllFailedAttemptsAreReplacedByTheAcceptedOne()
    {
        // E320000000522: dos fallidos y luego aceptado. También un fallido posterior al aceptado.
        var superseded = EcfTransportFailureSelection.Superseded(
            [Doc(1), Doc(2), Doc(3, status: 10, transportFailure: false), Doc(4)]);
        Assert.Equal([(1, 3), (2, 3), (4, 3)], superseded);
    }

    [Fact]
    public void Superseded_LeavesInFlightAndAlreadyReplacedAlone()
    {
        var superseded = EcfTransportFailureSelection.Superseded(
            [Doc(1, status: 13), Doc(2, status: 8, transportFailure: false), Doc(3)]);
        Assert.Empty(superseded);
    }

    [Fact]
    public void Superseded_SingleDocument_IsNeverReplaced()
    {
        Assert.Empty(EcfTransportFailureSelection.Superseded([Doc(1)]));
    }

    [Fact]
    public void Superseded_DifferentClientsOrNcfs_AreIndependent()
    {
        var superseded = EcfTransportFailureSelection.Superseded(
            [Doc(1, clientId: 1), Doc(2, clientId: 2), Doc(3, ncf: "E320000000530"), Doc(4, ncf: "E320000000530")]);
        Assert.Equal([(3, 4)], superseded);
    }

    [Theory]
    [InlineData(10)] // aceptado (como E320000000522)
    [InlineData(11)] // aceptado condicional
    [InlineData(7)]  // en cola
    [InlineData(8)]  // enviando
    [InlineData(9)]  // enviado, esperando estado
    public void NcfWithAnAcceptedOrInFlightDocument_IsSkipped(int otherStatus)
    {
        var selected = EcfTransportFailureSelection.Select([Doc(1), Doc(2, status: otherStatus, transportFailure: false)], Now, MaxAge);
        Assert.Empty(selected);
    }

    [Fact]
    public void NcfThatDgiiAlreadyHas_IsSkipped()
    {
        var selected = EcfTransportFailureSelection.Select([Doc(1), Doc(2, hasTrackId: true)], Now, MaxAge);
        Assert.Empty(selected);
    }

    [Fact]
    public void RealDgiiRejection_IsNotRetried()
    {
        // El último intento recibió respuesta de la DGII (p. ej. "Rechazado | 004"): reenviar daría lo mismo.
        var selected = EcfTransportFailureSelection.Select([Doc(1), Doc(2, transportFailure: false)], Now, MaxAge);
        Assert.Empty(selected);
    }

    [Fact]
    public void WithoutSignedXml_IsSkipped()
    {
        Assert.Empty(EcfTransportFailureSelection.Select([Doc(1, hasSignedXml: false)], Now, MaxAge));
    }

    [Fact]
    public void JustChanged_WaitsForTheCooldown()
    {
        Assert.Empty(EcfTransportFailureSelection.Select([Doc(1, minutesIdle: 0.5)], Now, MaxAge));
    }

    [Fact]
    public void OlderThanMaxAge_IsNotRetriedAnymore()
    {
        Assert.Empty(EcfTransportFailureSelection.Select([Doc(1, hoursOld: 73)], Now, MaxAge));
    }

    [Fact]
    public void SameNcfOfDifferentClients_AreIndependent()
    {
        var selected = EcfTransportFailureSelection.Select([Doc(1, clientId: 1), Doc(2, clientId: 2)], Now, MaxAge);
        Assert.Equal([1, 2], selected.Select(d => d.EcfDocumentId));
    }
}
