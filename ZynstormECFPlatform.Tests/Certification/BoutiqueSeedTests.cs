using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Data;

namespace ZynstormECFPlatform.Tests.Certification;

/// <summary>
/// Las muestras de Boutique (Id 8) se clonaban de Transporte sin cambiar los nombres de los ítems,
/// así que la simulación de una boutique facturaba jarabes, tabletas y aguacates.
/// </summary>
public class BoutiqueSeedTests
{
    private const int BoutiqueId = 8;

    private static readonly IModel Model = BuildModel();

    private static IModel BuildModel()
    {
        var options = new DbContextOptionsBuilder<StorageContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=x;Password=x")
            .Options;
        using var context = new StorageContext(options);
        return context.GetService<IDesignTimeModel>().Model;
    }

    private static string JsonOf(string ecfType) =>
        (string)Model.FindEntityType(typeof(BusinessSimulationSample))!.GetSeedData()
            .Single(d => (int)d["BusinessTypeId"]! == BoutiqueId && (string)d["EcfType"]! == ecfType)["JsonData"]!;

    private record Item(string Name, decimal UnitPrice, int BillingIndicator, decimal TaxPercentage);

    private static List<Item> ItemsOf(string ecfType)
    {
        using var doc = JsonDocument.Parse(JsonOf(ecfType));
        var root = doc.RootElement;
        var items = root.TryGetProperty("items", out var lower) ? lower : root.GetProperty("Items");
        return items.EnumerateArray()
            .Select(e => new Item(
                (e.TryGetProperty("name", out var n) ? n : e.GetProperty("Name")).GetString()!,
                (e.TryGetProperty("unitPrice", out var p) ? p : e.GetProperty("UnitPrice")).GetDecimal(),
                e.TryGetProperty("billingIndicator", out var b) ? b.GetInt32() : 0,
                e.TryGetProperty("taxPercentage", out var t) ? t.GetDecimal()
                    : e.TryGetProperty("TaxPercentage", out var t2) ? t2.GetDecimal() : 0m))
            .ToList();
    }

    // Nombres de las plantillas de Transporte (farmacia, colmado, transporte) que no deben aparecer.
    [Theory]
    [InlineData("31")]
    [InlineData("32")]
    [InlineData("33")]
    [InlineData("34")]
    [InlineData("41")]
    [InlineData("43")]
    [InlineData("44")]
    [InlineData("45")]
    [InlineData("46")]
    [InlineData("47")]
    public void Sample_HasNoTemplateItemsFromOtherBusinesses(string ecfType)
    {
        var json = JsonOf(ecfType).ToUpperInvariant();

        foreach (var foreign in new[] { "JARABE", "TABS.", "AGUACATE", "PIGEON PEAS", "VERIFON", "COMPANIA DE TRANSPORTE", "PROFESIONAL EXTERIOR", "\"GENERAL\"" })
        {
            Assert.DoesNotContain(foreign, json);
        }
    }

    [Theory]
    [InlineData("31", "CAMISAS DE VESTIR CABALLERO (LOTE)")]
    [InlineData("33", "AJUSTE DE PRECIO EN PRENDAS")]
    [InlineData("34", "CARGO ADICIONAL POR ARREGLO DE PRENDAS")]
    [InlineData("41", "SERVICIO DE COSTURA Y AJUSTE DE PRENDAS")]
    [InlineData("43", "REEMBOLSO CAJA CHICA GANCHOS Y BOLSAS")]
    [InlineData("44", "VESTIDO DE NOVIA BORDADO")]
    [InlineData("45", "UNIFORMES INSTITUCIONALES BORDADOS")]
    [InlineData("46", "PRENDAS DE VESTIR PARA EXPORTACION")]
    [InlineData("47", "DISENO DE COLECCION DE MODA EXTERIOR")]
    public void MainItem_IsThemedForABoutique(string ecfType, string expectedName)
    {
        Assert.Equal(expectedName, ItemsOf(ecfType)[0].Name);
    }

    // Ropa gravada con ITBIS 18% y TaxPercentage explícito (patrón de Farmacia y Renta de Vehículos);
    // 43, 44 y 47 exentos y 46 con su indicador de exportación.
    [Theory]
    [InlineData("31", 1, 18)]
    [InlineData("33", 1, 18)]
    [InlineData("34", 1, 18)]
    [InlineData("41", 1, 18)]
    [InlineData("45", 1, 18)]
    [InlineData("43", 4, 0)]
    [InlineData("44", 4, 0)]
    [InlineData("46", 3, 0)]
    [InlineData("47", 4, 0)]
    public void BillingIndicatorAndTaxPercentage_FollowTheRentaPattern(string ecfType, int indicator, int taxPercentage)
    {
        Assert.All(ItemsOf(ecfType), i =>
        {
            Assert.Equal(indicator, i.BillingIndicator);
            Assert.Equal(taxPercentage, i.TaxPercentage);
        });
    }

    [Theory]
    [InlineData("31", 4)]
    [InlineData("44", 3)]
    [InlineData("45", 3)]
    public void FreeDetailTypes_HaveExtraBoutiqueItems(string ecfType, int expectedCount)
    {
        Assert.Equal(expectedCount, ItemsOf(ecfType).Count);
    }
}
