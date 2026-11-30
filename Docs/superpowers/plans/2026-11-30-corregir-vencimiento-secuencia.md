# Corregir vencimiento de secuencia y reenviar — Plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Desde el modal del XML de un comprobante rechazado por la DGII, corregir `FechaVencimientoSecuencia`, firmarlo de nuevo y reenviarlo como un intento nuevo del mismo eNCF.

**Architecture:** Tres piezas puras y probadas (regla, parche del XML, copia del documento) más un servicio que las combina: carga el rechazado, parchea, valida XSD, firma, y en una transacción con el candado del eNCF crea el intento nuevo (estado 7) y marca el original como 13; luego encola `EcfTransmitJob`. El controlador expone el endpoint y dos campos nuevos en `GetByGuid`; el front agrega un botón y un diálogo.

**Tech Stack:** .NET 10, EF Core + Npgsql, Hangfire, xUnit; Next.js + TypeScript.

Spec: `Docs/superpowers/specs/2026-11-30-corregir-vencimiento-secuencia-design.md`

## Global Constraints

- **No romper lo existente:** solo se agregan archivos, un endpoint, dos propiedades opcionales en `EcfDocumentViewDto`, un parámetro en el constructor de `EcfDocumentController`, un registro DI, un botón y un diálogo. No se modifica la emisión (`ReceivedEcfProductionService`), `EcfTransmitJob`, `EcfRequeueService` ni el reenvío existente.
- Línea base de pruebas (2026-11-30, Staging): 907 aprobadas, 1 fallida preexistente (`AprobacionComercialResultTests.Codigo1_EsAprobacionComercialAceptada`). Al terminar debe quedar la misma única falla preexistente.
- Backend en rama `Staging`, front en rama `Dev`. Verificar la rama en el mismo comando del commit. Sin push.
- Estado 11 = Rechazado (DGII), 7 = En cola, 13 = Reemplazado.
- Formato de fecha en el XML: `dd-MM-yyyy`; `FechaHoraFirma`: `dd-MM-yyyy HH:mm:ss` (hora RD). En la API: `yyyy-MM-dd`.
- Commits terminan con `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.

Comandos (desde `C:\Projects\ZynstormECF-WorkSpace\ZynstormECFPlatform`):
- Pruebas filtradas: `dotnet test ZynstormECFPlatform.Tests/ZynstormECFPlatform.Tests.csproj --nologo -v q --filter "FullyQualifiedName~<Clase>"`
- Suite completa: `dotnet test ZynstormECFPlatform.Tests/ZynstormECFPlatform.Tests.csproj --nologo -v q`

---

### Task 1: Regla `EcfExpirationCorrectionPolicy`

**Files:**
- Create: `ZynstormECFPlatform.Services/Production/EcfExpirationCorrectionPolicy.cs`
- Test: `ZynstormECFPlatform.Tests/Production/EcfExpirationCorrectionPolicyTests.cs`

**Interfaces:**
- Produces: `EcfExpirationCorrectionPolicy.CanCorrect(int ecfStatusId, int ecfType, bool hasUnsignedXml, bool superseded) : bool`; `EcfExpirationCorrectionPolicy.ValidateNewDate(DateTime newExpiration, DateTime currentExpiration, DateTime todayDr) : string?` (null = válida); constantes `RejectedStatusId = 11`, `SupersededStatusId = 13`.

- [ ] **Step 1: Prueba que falla**

```csharp
using ZynstormECFPlatform.Services.Production;

namespace ZynstormECFPlatform.Tests.Production;

public class EcfExpirationCorrectionPolicyTests
{
    [Theory]
    [InlineData(31)]
    [InlineData(33)]
    [InlineData(41)]
    [InlineData(43)]
    [InlineData(44)]
    [InlineData(45)]
    [InlineData(46)]
    [InlineData(47)]
    public void RejectedWithExpirationField_CanBeCorrected(int type) =>
        Assert.True(EcfExpirationCorrectionPolicy.CanCorrect(11, type, hasUnsignedXml: true, superseded: false));

    [Theory]
    [InlineData(32)]
    [InlineData(34)]
    public void TypesWithoutExpirationField_CannotBeCorrected(int type) =>
        Assert.False(EcfExpirationCorrectionPolicy.CanCorrect(11, type, true, false));

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(13)]
    public void OnlyDgiiRejected_CanBeCorrected(int status) =>
        Assert.False(EcfExpirationCorrectionPolicy.CanCorrect(status, 31, true, false));

    [Fact]
    public void WithoutUnsignedXml_CannotBeCorrected() =>
        Assert.False(EcfExpirationCorrectionPolicy.CanCorrect(11, 31, hasUnsignedXml: false, superseded: false));

    [Fact]
    public void Superseded_CannotBeCorrected() =>
        Assert.False(EcfExpirationCorrectionPolicy.CanCorrect(11, 31, hasUnsignedXml: true, superseded: true));

    private static readonly DateTime Today = new(2026, 11, 30, 10, 0, 0);
    private static readonly DateTime Current = new(2027, 12, 31);

    [Fact]
    public void FutureDifferentDate_IsValid() =>
        Assert.Null(EcfExpirationCorrectionPolicy.ValidateNewDate(new DateTime(2028, 12, 31), Current, Today));

    [Fact]
    public void Today_IsValid() =>
        Assert.Null(EcfExpirationCorrectionPolicy.ValidateNewDate(new DateTime(2026, 11, 30), Current, Today));

    [Fact]
    public void PastDate_IsInvalid() =>
        Assert.NotNull(EcfExpirationCorrectionPolicy.ValidateNewDate(new DateTime(2026, 11, 29), Current, Today));

    [Fact]
    public void SameDate_IsInvalid() =>
        Assert.NotNull(EcfExpirationCorrectionPolicy.ValidateNewDate(new DateTime(2027, 12, 31), Current, Today));
}
```

- [ ] **Step 2: Correr y ver que falla**

Run: `dotnet test ZynstormECFPlatform.Tests/ZynstormECFPlatform.Tests.csproj --nologo -v q --filter "FullyQualifiedName~EcfExpirationCorrectionPolicyTests"`
Expected: error de compilación `EcfExpirationCorrectionPolicy` no existe.

- [ ] **Step 3: Implementación**

```csharp
namespace ZynstormECFPlatform.Services.Production;

/// <summary>
/// Cuándo se puede corregir la fecha de vencimiento de secuencia de un comprobante y reenviarlo.
/// </summary>
public static class EcfExpirationCorrectionPolicy
{
    public const int RejectedStatusId = 11;
    public const int SupersededStatusId = 13;

    /// <summary>
    /// Solo un rechazo de la DGII (11) de un tipo cuyo XML lleva FechaVencimientoSecuencia
    /// (todos menos 32 y 34), con XML sin firmar guardado y sin un intento más reciente.
    /// </summary>
    public static bool CanCorrect(int ecfStatusId, int ecfType, bool hasUnsignedXml, bool superseded) =>
        ecfStatusId == RejectedStatusId
        && ecfType is not (32 or 34)
        && hasUnsignedXml
        && !superseded;

    /// <summary>Null si la fecha nueva sirve; si no, el motivo para mostrar.</summary>
    public static string? ValidateNewDate(DateTime newExpiration, DateTime currentExpiration, DateTime todayDr)
    {
        if (newExpiration.Date < todayDr.Date)
            return "La fecha de vencimiento no puede ser anterior a hoy.";

        if (newExpiration.Date == currentExpiration.Date)
            return "La fecha nueva es igual a la que ya tiene el comprobante.";

        return null;
    }
}
```

- [ ] **Step 4: Correr y ver que pasa**

Run: el mismo comando del Step 2. Expected: todas PASS.

- [ ] **Step 5: Commit**

```bash
b=$(git branch --show-current) && [ "$b" = "Staging" ] && git add ZynstormECFPlatform.Services/Production/EcfExpirationCorrectionPolicy.cs ZynstormECFPlatform.Tests/Production/EcfExpirationCorrectionPolicyTests.cs && git commit -m "feat(ecf): regla para corregir el vencimiento de secuencia de un rechazado

Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>"
```

---

### Task 2: Parche del XML `EcfXmlExpirationPatcher`

**Files:**
- Create: `ZynstormECFPlatform.Services/Production/EcfXmlExpirationPatcher.cs`
- Test: `ZynstormECFPlatform.Tests/Production/EcfXmlExpirationPatcherTests.cs`

**Interfaces:**
- Produces: `EcfXmlExpirationPatcher.Apply(string unsignedXml, DateTime newExpiration, DateTime signatureTimeDr) : string`. Lanza `InvalidOperationException` si no hay `FechaVencimientoSecuencia`.

- [ ] **Step 1: Prueba que falla**

```csharp
using ZynstormECFPlatform.Services.Production;

namespace ZynstormECFPlatform.Tests.Production;

public class EcfXmlExpirationPatcherTests
{
    private const string Xml =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
        "<ECF><Encabezado><Version>1.0</Version><IdDoc><TipoeCF>31</TipoeCF><eNCF>E310000000001</eNCF>" +
        "<FechaVencimientoSecuencia>31-12-2027</FechaVencimientoSecuencia><TipoIngresos>01</TipoIngresos></IdDoc>" +
        "<Emisor><FechaEmision>30-11-2026</FechaEmision></Emisor></Encabezado>" +
        "<FechaHoraFirma>30-11-2026 12:20:00</FechaHoraFirma></ECF>";

    private static readonly DateTime NewExpiration = new(2028, 12, 31);
    private static readonly DateTime SignedAt = new(2026, 11, 30, 14, 5, 9);

    [Fact]
    public void ReplacesExpirationAndSignatureDate()
    {
        var result = EcfXmlExpirationPatcher.Apply(Xml, NewExpiration, SignedAt);

        Assert.Contains("<FechaVencimientoSecuencia>31-12-2028</FechaVencimientoSecuencia>", result);
        Assert.Contains("<FechaHoraFirma>30-11-2026 14:05:09</FechaHoraFirma>", result);
    }

    [Fact]
    public void LeavesEverythingElseAsIs()
    {
        var result = EcfXmlExpirationPatcher.Apply(Xml, NewExpiration, SignedAt);

        var expected = Xml
            .Replace("31-12-2027", "31-12-2028")
            .Replace("30-11-2026 12:20:00", "30-11-2026 14:05:09");
        Assert.Equal(expected, result);
    }

    [Fact]
    public void KeepsDeclaration() =>
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", EcfXmlExpirationPatcher.Apply(Xml, NewExpiration, SignedAt));

    [Fact]
    public void MissingExpirationNode_Throws()
    {
        var noExpiration = Xml.Replace("<FechaVencimientoSecuencia>31-12-2027</FechaVencimientoSecuencia>", "");
        Assert.Throws<InvalidOperationException>(() => EcfXmlExpirationPatcher.Apply(noExpiration, NewExpiration, SignedAt));
    }
}
```

- [ ] **Step 2: Correr y ver que falla**

Run: `dotnet test ZynstormECFPlatform.Tests/ZynstormECFPlatform.Tests.csproj --nologo -v q --filter "FullyQualifiedName~EcfXmlExpirationPatcherTests"`
Expected: error de compilación `EcfXmlExpirationPatcher` no existe.

- [ ] **Step 3: Implementación**

```csharp
using System.Globalization;
using System.Xml.Linq;

namespace ZynstormECFPlatform.Services.Production;

/// <summary>
/// Cambia en el XML sin firmar solo FechaVencimientoSecuencia y FechaHoraFirma; el resto del
/// documento queda igual. El resultado hay que firmarlo de nuevo.
/// </summary>
public static class EcfXmlExpirationPatcher
{
    public static string Apply(string unsignedXml, DateTime newExpiration, DateTime signatureTimeDr)
    {
        var document = XDocument.Parse(unsignedXml, LoadOptions.PreserveWhitespace);
        var root = document.Root ?? throw new InvalidOperationException("El XML no tiene elemento raíz.");

        var expiration = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "FechaVencimientoSecuencia")
            ?? throw new InvalidOperationException("El XML no tiene FechaVencimientoSecuencia.");
        expiration.Value = newExpiration.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);

        var signatureDate = root.Elements().FirstOrDefault(e => e.Name.LocalName == "FechaHoraFirma");
        if (signatureDate is not null)
            signatureDate.Value = signatureTimeDr.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        var body = root.ToString(SaveOptions.DisableFormatting);
        return document.Declaration is null ? body : document.Declaration + body;
    }
}
```

- [ ] **Step 4: Correr y ver que pasa**

Run: el mismo comando del Step 2. Expected: 4 PASS.

- [ ] **Step 5: Commit**

```bash
b=$(git branch --show-current) && [ "$b" = "Staging" ] && git add ZynstormECFPlatform.Services/Production/EcfXmlExpirationPatcher.cs ZynstormECFPlatform.Tests/Production/EcfXmlExpirationPatcherTests.cs && git commit -m "feat(ecf): parche del XML para cambiar el vencimiento de secuencia

Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>"
```

---

### Task 3: Copia del documento `EcfDocumentCorrectionCloner`

**Files:**
- Create: `ZynstormECFPlatform.Services/Production/EcfDocumentCorrectionCloner.cs`
- Test: `ZynstormECFPlatform.Tests/Production/EcfDocumentCorrectionClonerTests.cs`

**Interfaces:**
- Produces: `EcfDocumentCorrectionCloner.Clone(EcfDocument original, DateTime newExpiration, DateTime signatureTimeDr, DateTime nowUtc) : EcfDocument` — documento nuevo sin rastrear, `EcfDocumentId = 0`, estado 7, hijos copiados con ids en 0.

- [ ] **Step 1: Prueba que falla**

```csharp
using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Services.Production;

namespace ZynstormECFPlatform.Tests.Production;

public class EcfDocumentCorrectionClonerTests
{
    private static readonly DateTime NewExpiration = new(2028, 12, 31);
    private static readonly DateTime SignedAt = new(2026, 11, 30, 14, 5, 9);
    private static readonly DateTime NowUtc = new(2026, 11, 30, 18, 5, 9, DateTimeKind.Utc);

    private static EcfDocument Original()
    {
        var original = new EcfDocument
        {
            EcfDocumentId = 50,
            GuidId = "old-guid",
            ClientId = 7,
            ClientBrancheId = 3,
            ApiKeyId = 9,
            EcfTypeId = 1,
            ExternalReference = "INV-1",
            Ncf = "E310000000001",
            CustomerRnc = "132717211",
            CustomerName = "IPIFILMS",
            Total = 2500m,
            EcfStatusId = 11,
            HangfireJobId = "job-1",
            BillingCountedAtUtc = new DateTime(2026, 11, 30),
            SequenceExpirationDate = new DateTime(2027, 12, 31),
            SignatureDateTime = new DateTime(2026, 11, 30, 12, 20, 0),
            PaymentType = 1,
            RegisteredAt = new DateTime(2026, 11, 30, 16, 0, 0),
            LastUpdateUtc = new DateTime(2026, 11, 30, 16, 23, 5)
        };
        original.EcfDocumentDetails.Add(new EcfDocumentDetail { EcfDocumentDetailId = 1, EcfDocumentId = 50, GuidId = "d1", LineNumber = 1, Description = "Consulta", ItemName = "Consulta", Quantity = 1, UnitPrice = 2500m, Total = 2500m });
        original.EcfDocumentTotals.Add(new EcfDocumentTotal { EcfDocumentTotalId = 2, EcfDocumentId = 50, GuidId = "t1", Total = 2500m, ExemptTotal = 2500m });
        original.EcfDocumentAdditionalTaxes.Add(new EcfDocumentAdditionalTax { EcfDocumentAdditionalTaxId = 3, EcfDocumentId = 50, GuidId = "a1", TaxTypeCode = "006", TaxRate = 10m });
        original.EcfGlobalAdjustments.Add(new EcfGlobalAdjustment { EcfGlobalAdjustmentId = 4, EcfDocumentId = 50, GuidId = "g1", LineNumber = 1, Amount = 5m });
        original.EcfTransmissions.Add(new EcfTransmission { EcfDocumentId = 50, TrackId = "track" });
        original.EcfXmlDocuments.Add(new EcfXmlDocument { EcfDocumentId = 50, XmlUnsigned = "<ECF/>", XmlSigned = "<ECF/>" });
        return original;
    }

    [Fact]
    public void CopiesScalarValues()
    {
        var clone = EcfDocumentCorrectionCloner.Clone(Original(), NewExpiration, SignedAt, NowUtc);

        Assert.Equal(7, clone.ClientId);
        Assert.Equal(3, clone.ClientBrancheId);
        Assert.Equal(9, clone.ApiKeyId);
        Assert.Equal("INV-1", clone.ExternalReference);
        Assert.Equal("E310000000001", clone.Ncf);
        Assert.Equal("IPIFILMS", clone.CustomerName);
        Assert.Equal(2500m, clone.Total);
        Assert.Equal(1, clone.PaymentType);
    }

    [Fact]
    public void ResetsIdentityAndSetsNewState()
    {
        var clone = EcfDocumentCorrectionCloner.Clone(Original(), NewExpiration, SignedAt, NowUtc);

        Assert.Equal(0, clone.EcfDocumentId);
        Assert.NotEqual("old-guid", clone.GuidId);
        Assert.True(Guid.TryParse(clone.GuidId, out _));
        Assert.Equal(7, clone.EcfStatusId);
        Assert.Equal(NewExpiration, clone.SequenceExpirationDate);
        Assert.Equal(SignedAt, clone.SignatureDateTime);
        Assert.Equal(NowUtc, clone.RegisteredAt);
        Assert.Null(clone.LastUpdateUtc);
        Assert.Null(clone.HangfireJobId);
        Assert.Null(clone.BillingCountedAtUtc);
    }

    [Fact]
    public void CopiesChildrenWithNewIds()
    {
        var clone = EcfDocumentCorrectionCloner.Clone(Original(), NewExpiration, SignedAt, NowUtc);

        var detail = Assert.Single(clone.EcfDocumentDetails);
        Assert.Equal(0, detail.EcfDocumentDetailId);
        Assert.Equal(0, detail.EcfDocumentId);
        Assert.Equal("Consulta", detail.ItemName);
        Assert.Equal(2500m, detail.UnitPrice);
        Assert.NotEqual("d1", detail.GuidId);

        var total = Assert.Single(clone.EcfDocumentTotals);
        Assert.Equal(0, total.EcfDocumentTotalId);
        Assert.Equal(2500m, total.ExemptTotal);

        var tax = Assert.Single(clone.EcfDocumentAdditionalTaxes);
        Assert.Equal(0, tax.EcfDocumentAdditionalTaxId);
        Assert.Equal("006", tax.TaxTypeCode);

        var adjustment = Assert.Single(clone.EcfGlobalAdjustments);
        Assert.Equal(0, adjustment.EcfGlobalAdjustmentId);
        Assert.Equal(5m, adjustment.Amount);
    }

    [Fact]
    public void DoesNotCopyTransmissionsOrXml()
    {
        var clone = EcfDocumentCorrectionCloner.Clone(Original(), NewExpiration, SignedAt, NowUtc);

        Assert.Empty(clone.EcfTransmissions);
        Assert.Empty(clone.EcfXmlDocuments);
        Assert.Empty(clone.EcfStatusHistories);
    }

    [Fact]
    public void DoesNotChangeTheOriginal()
    {
        var original = Original();
        EcfDocumentCorrectionCloner.Clone(original, NewExpiration, SignedAt, NowUtc);

        Assert.Equal(50, original.EcfDocumentId);
        Assert.Equal(11, original.EcfStatusId);
        Assert.Equal(new DateTime(2027, 12, 31), original.SequenceExpirationDate);
        Assert.Equal(1, original.EcfDocumentDetails.Single().EcfDocumentDetailId);
    }
}
```

- [ ] **Step 2: Correr y ver que falla**

Run: `dotnet test ZynstormECFPlatform.Tests/ZynstormECFPlatform.Tests.csproj --nologo -v q --filter "FullyQualifiedName~EcfDocumentCorrectionClonerTests"`
Expected: error de compilación `EcfDocumentCorrectionCloner` no existe. (Si `EcfTransmission` exige otras propiedades `required`, completarlas en la prueba.)

- [ ] **Step 3: Implementación**

```csharp
using System.Reflection;
using ZynstormECFPlatform.Core.Entities;

namespace ZynstormECFPlatform.Services.Production;

/// <summary>
/// Copia un comprobante rechazado como un intento nuevo del mismo eNCF para la corrección de
/// vencimiento. Copia las columnas (no las navegaciones) del documento y de sus detalles,
/// totales, impuestos adicionales y descuentos/recargos; no copia transmisiones, XML, historial
/// ni logs. El original no se modifica.
/// </summary>
public static class EcfDocumentCorrectionCloner
{
    public const int SendPendingStatusId = 7;

    public static EcfDocument Clone(EcfDocument original, DateTime newExpiration, DateTime signatureTimeDr, DateTime nowUtc)
    {
        var clone = CopyColumns(original, nowUtc);
        clone.EcfDocumentId = 0;
        clone.EcfStatusId = SendPendingStatusId;
        clone.SequenceExpirationDate = newExpiration.Date;
        clone.SignatureDateTime = signatureTimeDr;
        clone.HangfireJobId = null;
        clone.BillingCountedAtUtc = null;

        foreach (var source in original.EcfDocumentDetails)
        {
            var copy = CopyColumns(source, nowUtc);
            copy.EcfDocumentDetailId = 0;
            copy.EcfDocumentId = 0;
            clone.EcfDocumentDetails.Add(copy);
        }

        foreach (var source in original.EcfDocumentTotals)
        {
            var copy = CopyColumns(source, nowUtc);
            copy.EcfDocumentTotalId = 0;
            copy.EcfDocumentId = 0;
            clone.EcfDocumentTotals.Add(copy);
        }

        foreach (var source in original.EcfDocumentAdditionalTaxes)
        {
            var copy = CopyColumns(source, nowUtc);
            copy.EcfDocumentAdditionalTaxId = 0;
            copy.EcfDocumentId = 0;
            clone.EcfDocumentAdditionalTaxes.Add(copy);
        }

        foreach (var source in original.EcfGlobalAdjustments)
        {
            var copy = CopyColumns(source, nowUtc);
            copy.EcfGlobalAdjustmentId = 0;
            copy.EcfDocumentId = 0;
            clone.EcfGlobalAdjustments.Add(copy);
        }

        return clone;
    }

    /// <summary>Copia las propiedades escalares (tipos de valor y string); deja las navegaciones vacías.</summary>
    private static T CopyColumns<T>(T source, DateTime nowUtc) where T : BaseEntity, new()
    {
        var target = new T();

        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0)
                continue;

            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (type.IsValueType || type == typeof(string))
                property.SetValue(target, property.GetValue(source));
        }

        target.GuidId = Guid.NewGuid().ToString();
        target.RegisteredAt = nowUtc;
        target.LastUpdateUtc = null;
        target.IsDeleted = false;
        target.DeletedTimeUtc = null;
        return target;
    }
}
```

- [ ] **Step 4: Correr y ver que pasa**

Run: el mismo comando del Step 2. Expected: 5 PASS.

- [ ] **Step 5: Commit**

```bash
b=$(git branch --show-current) && [ "$b" = "Staging" ] && git add ZynstormECFPlatform.Services/Production/EcfDocumentCorrectionCloner.cs ZynstormECFPlatform.Tests/Production/EcfDocumentCorrectionClonerTests.cs && git commit -m "feat(ecf): copia de un comprobante rechazado como intento nuevo

Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>"
```

---

### Task 4: Servicio `EcfSequenceExpirationCorrectionService` y registro DI

**Files:**
- Create: `ZynstormECFPlatform.Services/Production/EcfSequenceExpirationCorrectionService.cs`
- Modify: `ZynstormECFPlatform.Services/Extensions/ServiceCollectionExtensions.cs` (una línea después de la del `IEcfRequeueService`, línea 67)

**Interfaces:**
- Consumes: Task 1 (`CanCorrect`, `ValidateNewDate`, `RejectedStatusId`, `SupersededStatusId`), Task 2 (`Apply`), Task 3 (`Clone`); existentes `EcfEmitDecision.LockKey(int, string) : long`, `IEcfProductionGeneratorService.ValidateXmlAgainstSchema(string, int)`, `IXmlSignatureService.SignXml(string, string, string)`, `IClientCertificateService.GetActiveCertificateAsync(...)`, `IEncryptedService.DecryptString/DecryptWithSecret`, `IUnitOfWork.ExecuteInTransactionAsync<T>(..., IsolationLevel, ct)`, `EcfTransmitJob.Execute(int, int, DgiiEnvironment)`.
- Produces: `IEcfSequenceExpirationCorrectionService.CorrectAndResendAsync(string guid, DateTime newExpiration, string? userId, bool isSuperAdmin, string userName, CancellationToken ct) : Task<EcfCorrectionResult>`; `record EcfCorrectionResult(EcfCorrectionOutcome Outcome, string? NewGuid, string Message)`; `enum EcfCorrectionOutcome { Ok, NotFound, Invalid, Conflict }`.

Sin pruebas automáticas (el proyecto de pruebas no tiene base de datos); la lógica decisiva está probada en las Tasks 1–3 y el flujo se prueba a mano en Staging (Task 7).

- [ ] **Step 1: Crear el servicio**

```csharp
using System.Data;
using System.Globalization;
using System.Text;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using ZynstormECFPlatform.Abstractions.Data;
using ZynstormECFPlatform.Abstractions.DataServices;
using ZynstormECFPlatform.Abstractions.Services;
using ZynstormECFPlatform.Common;
using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Core.Enums;
using ZynstormECFPlatform.Data;
using ZynstormECFPlatform.Services.Jobs;

namespace ZynstormECFPlatform.Services.Production;

public enum EcfCorrectionOutcome { Ok, NotFound, Invalid, Conflict }

public sealed record EcfCorrectionResult(EcfCorrectionOutcome Outcome, string? NewGuid, string Message);

public interface IEcfSequenceExpirationCorrectionService
{
    /// <summary>
    /// Corrige la FechaVencimientoSecuencia de un comprobante rechazado por la DGII, lo firma de
    /// nuevo y lo reenvía como un intento nuevo del mismo eNCF; el rechazado pasa a Reemplazado.
    /// </summary>
    Task<EcfCorrectionResult> CorrectAndResendAsync(
        string guid,
        DateTime newExpiration,
        string? userId,
        bool isSuperAdmin,
        string userName,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// No usa el flujo de emisión: parte del XML sin firmar guardado, cambia solo la fecha de
/// vencimiento y la hora de firma, y deja el intento nuevo en cola (7) para <see cref="EcfTransmitJob"/>.
/// La decisión se toma con el mismo candado por (cliente, eNCF) que la emisión, así que dos
/// correcciones simultáneas no crean dos intentos.
/// </summary>
public class EcfSequenceExpirationCorrectionService(
    StorageContext context,
    IUnitOfWork unitOfWork,
    IEcfProductionGeneratorService generatorService,
    IXmlSignatureService signerService,
    IEncryptedService encryptedService,
    IClientCertificateService clientCertificateService) : IEcfSequenceExpirationCorrectionService
{
    public async Task<EcfCorrectionResult> CorrectAndResendAsync(
        string guid,
        DateTime newExpiration,
        string? userId,
        bool isSuperAdmin,
        string userName,
        CancellationToken cancellationToken = default)
    {
        var query = context.Set<EcfDocument>()
            .AsNoTracking()
            .Include(d => d.EcfType)
            .Include(d => d.EcfDocumentDetails)
            .Include(d => d.EcfDocumentTotals)
            .Include(d => d.EcfDocumentAdditionalTaxes)
            .Include(d => d.EcfGlobalAdjustments)
            .Include(d => d.EcfXmlDocuments)
            .AsSplitQuery()
            .Where(d => d.GuidId == guid);

        if (!isSuperAdmin)
        {
            query = query.Where(d => d.Client.UserClients.Any(uc => uc.UserId == userId));
        }

        var original = await query.FirstOrDefaultAsync(cancellationToken);
        if (original is null)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.NotFound, null, "No se encontró el comprobante o no tiene permisos sobre él.");
        }

        var unsignedXml = original.EcfXmlDocuments
            .Select(x => x.XmlUnsigned)
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        var ecfType = int.TryParse(original.EcfType.Code, out var parsedType) ? parsedType : 0;
        var superseded = await IsSupersededAsync(original.ClientId, original.Ncf, original.EcfDocumentId, cancellationToken);

        if (!EcfExpirationCorrectionPolicy.CanCorrect(original.EcfStatusId, ecfType, unsignedXml is not null, superseded))
        {
            return new EcfCorrectionResult(
                EcfCorrectionOutcome.Conflict,
                null,
                "Este comprobante no se puede corregir: solo aplica a rechazados por la DGII cuyo tipo lleva fecha de vencimiento y que no tengan un intento más reciente.");
        }

        var nowUtc = DateTime.UtcNow;
        var nowDr = nowUtc.ToDrTime();
        var dateError = EcfExpirationCorrectionPolicy.ValidateNewDate(newExpiration, original.SequenceExpirationDate, nowDr);
        if (dateError is not null)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.Invalid, null, dateError);
        }

        var signatureTime = new DateTime(nowDr.Year, nowDr.Month, nowDr.Day, nowDr.Hour, nowDr.Minute, nowDr.Second);

        string patchedXml;
        try
        {
            patchedXml = EcfXmlExpirationPatcher.Apply(unsignedXml!, newExpiration, signatureTime);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.Conflict, null, $"No se pudo corregir el XML: {ex.Message}");
        }

        var xsdErrors = generatorService.ValidateXmlAgainstSchema(patchedXml, ecfType);
        if (xsdErrors.Count > 0)
        {
            return new EcfCorrectionResult(
                EcfCorrectionOutcome.Conflict,
                null,
                $"El XML corregido no cumple el esquema XSD de la DGII: {string.Join("; ", xsdErrors.Take(3))}");
        }

        var material = await LoadSigningMaterialAsync(original.ClientId, cancellationToken);
        if (material is null)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.Conflict, null, "El cliente no tiene un certificado activo para firmar.");
        }

        var signedXml = signerService.SignXml(patchedXml, material.Value.CertBase64, material.Value.CertPass);

        var oldText = original.SequenceExpirationDate.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
        var newText = newExpiration.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);

        var created = await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var lockKey = EcfEmitDecision.LockKey(original.ClientId, original.Ncf);
            await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockKey})", token);

            // Otra petición pudo corregirlo o reenviarlo mientras se firmaba.
            var stillRejected = await context.Set<EcfDocument>().AnyAsync(
                d => d.EcfDocumentId == original.EcfDocumentId && d.EcfStatusId == EcfExpirationCorrectionPolicy.RejectedStatusId,
                token);
            if (!stillRejected || await IsSupersededAsync(original.ClientId, original.Ncf, original.EcfDocumentId, token))
            {
                return null;
            }

            var clone = EcfDocumentCorrectionCloner.Clone(original, newExpiration, signatureTime, nowUtc);
            context.Set<EcfDocument>().Add(clone);
            await context.SaveChangesAsync(token);

            context.Set<EcfXmlDocument>().Add(new EcfXmlDocument
            {
                EcfDocumentId = clone.EcfDocumentId,
                XmlUnsigned = patchedXml,
                XmlSigned = signedXml,
                GuidId = Guid.NewGuid().ToString(),
                RegisteredAt = nowUtc
            });

            await context.Set<EcfDocument>()
                .Where(d => d.EcfDocumentId == original.EcfDocumentId && d.EcfStatusId == EcfExpirationCorrectionPolicy.RejectedStatusId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(d => d.EcfStatusId, EcfExpirationCorrectionPolicy.SupersededStatusId)
                        .SetProperty(d => d.LastUpdateUtc, (DateTime?)nowUtc),
                    token);

            context.Set<EcfStatusHistory>().Add(new EcfStatusHistory
            {
                EcfDocumentId = original.EcfDocumentId,
                EcfStatusId = EcfExpirationCorrectionPolicy.SupersededStatusId,
                Message = $"Reemplazado por corrección de vencimiento de secuencia ({oldText} → {newText}) hecha por {userName}; documento {clone.EcfDocumentId}."
            });
            context.Set<EcfStatusHistory>().Add(new EcfStatusHistory
            {
                EcfDocumentId = clone.EcfDocumentId,
                EcfStatusId = EcfDocumentCorrectionCloner.SendPendingStatusId,
                Message = $"Vencimiento de secuencia corregido ({oldText} → {newText}) por {userName}; la transmisión a la DGII quedó en cola. Reemplaza al documento {original.EcfDocumentId}."
            });
            context.Set<SystemLog>().Add(new SystemLog
            {
                ClientId = original.ClientId,
                EcfDocumentId = clone.EcfDocumentId,
                LogLevel = "Information",
                Message = $"Corrección de vencimiento de secuencia de {original.Ncf} ({oldText} → {newText}) por {userName}.",
                CreateAtUtc = nowUtc
            });
            await context.SaveChangesAsync(token);

            return clone;
        }, IsolationLevel.ReadCommitted, cancellationToken);

        if (created is null)
        {
            return new EcfCorrectionResult(EcfCorrectionOutcome.Conflict, null, "Este comprobante ya fue corregido o reenviado.");
        }

        // Se encola después de confirmar: el job nunca ve un documento que no existe. El ambiente
        // real lo impone EcfXmlValidation:TargetDgiiEnvironment, igual que en el re-encolado.
        BackgroundJob.Enqueue<EcfTransmitJob>(job => job.Execute(created.EcfDocumentId, 1, DgiiEnvironment.Production));

        return new EcfCorrectionResult(
            EcfCorrectionOutcome.Ok,
            created.GuidId,
            $"Vencimiento corregido a {newText}; el comprobante quedó en cola para reenviarse a la DGII.");
    }

    /// <summary>Misma regla que GetByGuid: hay otro intento del eNCF aceptado o más reciente.</summary>
    private Task<bool> IsSupersededAsync(int clientId, string ncf, int ecfDocumentId, CancellationToken cancellationToken) =>
        context.Set<EcfDocument>().AsNoTracking().AnyAsync(
            o => o.ClientId == clientId
                 && o.Ncf == ncf
                 && o.EcfDocumentId != ecfDocumentId
                 && (o.EcfStatusId == 10 || o.EcfDocumentId > ecfDocumentId),
            cancellationToken);

    /// <summary>
    /// Certificado activo del cliente y su contraseña, descifrados con la clave de su API key.
    /// Misma lógica que ReceivedEcfProductionService.LoadSigningMaterialAsync (privada allí; no
    /// se toca ese servicio).
    /// </summary>
    private async Task<(string CertBase64, string CertPass)?> LoadSigningMaterialAsync(int clientId, CancellationToken cancellationToken)
    {
        var apiKey = await context.Set<ApiKey>().AsNoTracking().FirstOrDefaultAsync(x => x.ClientId == clientId, cancellationToken);
        if (apiKey is null)
            return null;

        var certificate = await clientCertificateService.GetActiveCertificateAsync(x => x.ClientId == clientId, cancellationToken);
        if (certificate is null)
            return null;

        var decryptedSecretKey = encryptedService.DecryptString(apiKey.SecretKey ?? string.Empty);
        var certificateBytes = encryptedService.DecryptWithSecret(certificate.Certificate, decryptedSecretKey);
        var passwordBytes = encryptedService.DecryptWithSecret(certificate.Password, decryptedSecretKey);

        return (Convert.ToBase64String(certificateBytes), Encoding.UTF8.GetString(passwordBytes));
    }
}
```

- [ ] **Step 2: Registrar en DI**

En `ZynstormECFPlatform.Services/Extensions/ServiceCollectionExtensions.cs`, después de
`services.AddTransient<Production.IEcfRequeueService, Production.EcfRequeueService>();` agregar:

```csharp
        services.AddTransient<Production.IEcfSequenceExpirationCorrectionService, Production.EcfSequenceExpirationCorrectionService>();
```

- [ ] **Step 3: Compilar**

Run: `dotnet build ZynstormECFPlatform.Services/ZynstormECFPlatform.Services.csproj --nologo -v q 2>&1 | grep -E " error |Build succeeded|Compilación correcta" | head`
Expected: sin errores. Si un nombre no coincide (p. ej. `ClientCertificate.Certificate`), corregir contra la entidad real.

- [ ] **Step 4: Commit**

```bash
b=$(git branch --show-current) && [ "$b" = "Staging" ] && git add ZynstormECFPlatform.Services/Production/EcfSequenceExpirationCorrectionService.cs ZynstormECFPlatform.Services/Extensions/ServiceCollectionExtensions.cs && git commit -m "feat(ecf): servicio para corregir el vencimiento de secuencia y reenviar

Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>"
```

---

### Task 5: Endpoint y campos en `GetByGuid`

**Files:**
- Modify: `ZynstormECFPlatform.Dtos/EcfDocumentDtos.cs` (clase `EcfDocumentViewDto`, y una clase nueva al final del namespace)
- Modify: `ZynstormECFPlatform.Web.Api/Controllers/EcfDocumentController.cs` (constructor; inicializador del DTO en `GetByGuid`; endpoint nuevo después de `Requeue`)

**Interfaces:**
- Consumes: Task 1 (`CanCorrect`), Task 4 (`IEcfSequenceExpirationCorrectionService`, `EcfCorrectionOutcome`).
- Produces: JSON `canCorrectSequenceExpiration: bool`, `sequenceExpirationDate: "yyyy-MM-dd" | null` en `GET .../guid/{guid}`; `POST v1/EcfDocument/guid/{guid}/correct-sequence-expiration` con `{ sequenceExpirationDate: "yyyy-MM-dd" }` → `{ newGuid, message }` / `{ message }`.

- [ ] **Step 1: DTOs**

En `EcfDocumentViewDto`, después de `RequeueAction`:

```csharp
        public bool CanCorrectSequenceExpiration { get; set; } // Solo en consulta por GUID: rechazado por la DGII y se puede corregir el vencimiento
        public string? SequenceExpirationDate { get; set; } // yyyy-MM-dd; solo en consulta por GUID
```

Al final del namespace (después de `EcfDocumentStatsDto`):

```csharp
    public class CorrectSequenceExpirationRequestDto
    {
        public string? SequenceExpirationDate { get; set; } // yyyy-MM-dd
    }
```

- [ ] **Step 2: Constructor del controlador**

Agregar el parámetro `IEcfSequenceExpirationCorrectionService correctionService,` justo antes de `ILogger<EcfDocumentController> logger` y el campo:

```csharp
        private readonly IEcfSequenceExpirationCorrectionService _correctionService = correctionService;
```

- [ ] **Step 3: Campos en `GetByGuid`**

En el inicializador `var dto = new EcfDocumentViewDto { ... }` de `GetByGuid`, después de la asignación de `RequeueAction` (antes de la `}` que cierra el inicializador), agregar una coma al final de `RequeueAction` y:

```csharp
                    CanCorrectSequenceExpiration = EcfExpirationCorrectionPolicy.CanCorrect(
                        document.EcfStatusId,
                        int.TryParse(document.EcfType.Code, out var ecfTypeCode) ? ecfTypeCode : 0,
                        document.EcfXmlDocuments.Any(x => !string.IsNullOrEmpty(x.XmlUnsigned)),
                        superseded),
                    SequenceExpirationDate = document.SequenceExpirationDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
```

- [ ] **Step 4: Endpoint**

Después del método `Requeue`:

```csharp
        /// <summary>
        /// Corrige la fecha de vencimiento de secuencia de un comprobante rechazado por la DGII, lo
        /// firma de nuevo y lo reenvía como un intento nuevo del mismo eNCF. Un SA puede sobre
        /// cualquier cliente; el resto, solo sobre los suyos.
        /// </summary>
        [HttpPost("guid/{guid}/correct-sequence-expiration")]
        public async Task<IActionResult> CorrectSequenceExpiration(
            string guid,
            [FromBody] CorrectSequenceExpirationRequestDto request,
            CancellationToken cancellationToken = default)
        {
            if (!DateTime.TryParseExact(request?.SequenceExpirationDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var newExpiration))
            {
                return BadRequest(new { message = "La fecha de vencimiento debe tener el formato yyyy-MM-dd." });
            }

            try
            {
                var userName = User.Identity?.Name ?? CurrentUserId ?? "usuario";
                var result = await _correctionService.CorrectAndResendAsync(guid, newExpiration, CurrentUserId, IsSA, userName, cancellationToken);

                return result.Outcome switch
                {
                    EcfCorrectionOutcome.Ok => Ok(new { newGuid = result.NewGuid, message = result.Message }),
                    EcfCorrectionOutcome.NotFound => NotFound(new { message = result.Message }),
                    EcfCorrectionOutcome.Invalid => BadRequest(new { message = result.Message }),
                    _ => Conflict(new { message = result.Message })
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error corrigiendo el vencimiento de la factura {Guid}: {Message}", guid, ex.Message);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Error interno al corregir el vencimiento de la factura." });
            }
        }
```

(`System.Globalization` ya está importado en el controlador; `ZynstormECFPlatform.Services.Production` también.)

- [ ] **Step 5: Compilar la API**

Run: `dotnet build ZynstormECFPlatform.Web.Api/ZynstormECFPlatform.Web.Api.csproj --nologo -v q 2>&1 | grep -E " error |Build succeeded|Compilación correcta" | head`
Expected: sin errores.

- [ ] **Step 6: Commit**

```bash
b=$(git branch --show-current) && [ "$b" = "Staging" ] && git add ZynstormECFPlatform.Dtos/EcfDocumentDtos.cs ZynstormECFPlatform.Web.Api/Controllers/EcfDocumentController.cs && git commit -m "feat(ecf): endpoint para corregir el vencimiento de secuencia y reenviar

Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>"
```

---

### Task 6: Front — botón y diálogo

**Files (repo `ZynstormECFPlatform-FrontEnd`, rama `Dev`):**
- Modify: `services/invoice.service.ts`
- Modify: `app/facturas/page.tsx`

**Interfaces:**
- Consumes: Task 5 (JSON).
- Produces: `correctSequenceExpiration(guid: string, sequenceExpirationDate: string): Promise<CorrectSequenceExpirationResult>`.

- [ ] **Step 1: Servicio**

En `interface Invoice`, después de `requeueAction`:

```ts
  /** Solo en consulta por GUID: rechazado por la DGII y se puede corregir el vencimiento de secuencia. */
  canCorrectSequenceExpiration?: boolean
  /** yyyy-MM-dd; vencimiento de secuencia actual (solo en consulta por GUID). */
  sequenceExpirationDate?: string | null
```

Después de `requeueInvoice`:

```ts
export interface CorrectSequenceExpirationResult {
  newGuid: string
  message: string
}

/** Corrige el vencimiento de secuencia de un rechazado, lo firma de nuevo y lo reenvía (intento nuevo). */
export const correctSequenceExpiration = async (
  guid: string,
  sequenceExpirationDate: string
): Promise<CorrectSequenceExpirationResult> => {
  return await post<CorrectSequenceExpirationResult>(
    `${INVOICE_URL}/guid/${guid}/correct-sequence-expiration`,
    { sequenceExpirationDate }
  )
}
```

- [ ] **Step 2: Imports en la página**

En el import de `@/services/invoice.service` agregar `correctSequenceExpiration` después de `requeueInvoice`. Después de `import { Input } from "@/components/ui/input"` agregar:

```ts
import { Label } from "@/components/ui/label"
```

- [ ] **Step 3: Estado y handler**

Después de `const [requeueMessage, setRequeueMessage] = ...`:

```ts
  const [correctionTarget, setCorrectionTarget] = useState<Invoice | null>(null)
  const [correctionDate, setCorrectionDate] = useState("")
  const [correcting, setCorrecting] = useState(false)
  const [correctionError, setCorrectionError] = useState<string | null>(null)
```

Después de la función `handleRequeue`:

```ts
  const handleCorrectExpiration = async () => {
    const invoice = correctionTarget
    if (!invoice || !correctionDate) return
    setCorrecting(true)
    setCorrectionError(null)
    try {
      const result = await correctSequenceExpiration(invoice.id, correctionDate)
      setCorrectionTarget(null)
      setRequeueMessage({ type: "success", text: `${invoice.ncf}: ${result.message}` })
      await Promise.all([fetchInvoices(), fetchStats()])
    } catch (err) {
      setCorrectionError(err instanceof Error ? err.message : "No se pudo corregir el comprobante.")
    } finally {
      setCorrecting(false)
    }
  }
```

- [ ] **Step 4: Botón en el modal del XML**

Dentro de `<div className="flex justify-end gap-2">` del modal, antes de `{selectedInvoice?.requeueAction && (`:

```tsx
                    {selectedInvoice?.canCorrectSequenceExpiration && (
                      <Button
                        variant="outline"
                        className="gap-2"
                        onClick={() => {
                          setCorrectionTarget(selectedInvoice)
                          setCorrectionDate(selectedInvoice.sequenceExpirationDate ?? "")
                          setCorrectionError(null)
                          setIsDetailDialogOpen(false)
                        }}
                        disabled={correcting}
                      >
                        <CalendarDays className="h-4 w-4" />
                        Corregir vencimiento y reenviar
                      </Button>
                    )}
```

- [ ] **Step 5: Diálogo**

Justo antes de `<AlertDialog open={requeueTarget !== null} ...>`:

```tsx
      <Dialog
        open={correctionTarget !== null}
        onOpenChange={(open) => {
          if (!open && !correcting) setCorrectionTarget(null)
        }}
      >
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>Corregir vencimiento de secuencia</DialogTitle>
            <DialogDescription>
              {correctionTarget?.ncf}: indique la fecha de vencimiento que la DGII autorizó para esta secuencia. El
              comprobante se firmará de nuevo y se reenviará; cambian el código de seguridad y el QR, así que debe
              reimprimir la factura.
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-2">
            <Label htmlFor="sequence-expiration-date">Fecha de vencimiento</Label>
            <Input
              id="sequence-expiration-date"
              type="date"
              value={correctionDate}
              onChange={(e) => setCorrectionDate(e.target.value)}
              disabled={correcting}
            />
            {correctionError && <p className="text-sm text-destructive">{correctionError}</p>}
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setCorrectionTarget(null)} disabled={correcting}>
              Cancelar
            </Button>
            <Button onClick={handleCorrectExpiration} disabled={correcting || !correctionDate}>
              {correcting ? "Reenviando..." : "Corregir y reenviar"}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
```

- [ ] **Step 6: Verificar tipos y lint**

Run (en `ZynstormECFPlatform-FrontEnd`): `npx tsc --noEmit -p . 2>&1 | grep -E "facturas/page.tsx|invoice.service.ts" | head` y `npx eslint app/facturas/page.tsx services/invoice.service.ts`
Expected: sin errores nuevos en esos archivos (comparar con `git stash`-free: si hay errores, que no estén en las líneas tocadas).

- [ ] **Step 7: Commit**

```bash
b=$(git branch --show-current) && [ "$b" = "Dev" ] && git add services/invoice.service.ts app/facturas/page.tsx && git commit -m "feat(facturas): corregir el vencimiento de secuencia de un rechazado y reenviarlo

Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>"
```

---

### Task 7: Verificación final

- [ ] **Step 1: Suite completa del backend**

Run: `dotnet test ZynstormECFPlatform.Tests/ZynstormECFPlatform.Tests.csproj --nologo -v q 2>&1 | tail -5`
Expected: `Failed: 1` (solo `AprobacionComercialResultTests.Codigo1_EsAprobacionComercialAceptada`, preexistente) y `Passed` = 907 + las nuevas (≥ 926).

- [ ] **Step 2: Compilar la solución**

Run: `dotnet build --nologo -v q 2>&1 | grep -E " error |Build succeeded|Compilación correcta" | head`
Expected: sin errores.

- [ ] **Step 3: Prueba manual en Staging (cuando se despliegue)**

1. Abrir el rechazado E310000000001 de CURAKIDS → aparece "Corregir vencimiento y reenviar".
2. Poner la fecha autorizada por la DGII → mensaje de éxito; en la lista, el anterior "Reemplazada" y uno nuevo "En proceso" → luego "Aceptada".
3. Un comprobante aceptado, uno tipo 34 o uno con fallo de conexión (12) no muestran el botón.
4. Corregir dos veces el mismo (dos pestañas) → la segunda responde "ya fue corregido o reenviado".
