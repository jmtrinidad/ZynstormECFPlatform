using System.Net;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using ZynstormECFPlatform.Abstractions.Services;

namespace ZynstormECFPlatform.Services.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddServices(this IServiceCollection services)
    {
        services.AddTransient<IJwtTokenService, JwtTokenService>();
        services.AddScoped<ISerialGeneratorService, SerialGeneratorService>();
        services.AddTransient<IEncryptedService, EncryptedService>();
        services.AddTransient<IEmailService, EmailService>();
        services.AddTransient<Notifications.IEcfEmailNotificationService, Notifications.EcfEmailNotificationService>();
        
        services.AddMemoryCache();
        services.AddSingleton<ICacheService, CacheService>();
        services.AddTransient<IInboundEcfService, InboundEcfService>();
        
        services.AddTransient<IXmlSignatureService, XmlSignatureService>();
        // DGII servers (Test & Production) do not support HTTP/2.
        // Forcing HTTP/1.1 prevents the 'ResponseEnded' premature connection drop.
        services.AddHttpClient<IDgiiAuthService, DgiiAuthService>(client =>
        {
            client.DefaultRequestVersion = HttpVersion.Version11;
            client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        });
        services.AddHttpClient<IDgiiTransmissionService, DgiiTransmissionService>(client =>
        {
            client.DefaultRequestVersion = HttpVersion.Version11;
            client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        });

        // --- Padrón RNC de la DGII (autocompletar el nombre del cliente por RNC) ---
        services.AddHttpClient("DGII");
        services.AddTransient<IDgiiRncService, Dgii.DgiiRncService>();
        

        // --- Certification: Excel Passthrough (Data Testing) ---
        services.AddTransient<ICertificationExcelMappingService, Certification.CertificationExcelMappingService>();
        services.AddTransient<ICertificationExcelGeneratorService, Certification.CertificationExcelGeneratorService>();
        services.AddTransient<ICertificationExcelService, Certification.CertificationExcelService>();

        // --- Certification: Simulation ---
        services.AddTransient<ICertificationSimulationMappingService, Certification.CertificationSimulationMappingService>();
        services.AddTransient<ICertificationSimulationGeneratorService, Certification.CertificationSimulationGeneratorService>();
        services.AddTransient<ICertificationSimulationService, Certification.CertificationSimulationService>();

        // --- Old Simulation (Legacy Matrix) ---
        services.AddTransient<Certification.OldSimulation.IOldEcfGeneratorService, Certification.OldSimulation.OldEcfGeneratorService>();
        services.AddTransient<Certification.OldSimulation.IOldCertificationSimulationService, Certification.OldSimulation.OldCertificationSimulationService>();

        // --- Certification: Representación Impresa (RI) ---
        services.AddTransient<ICertificationRiModelService, Ri.CertificationRiModelService>();
        services.AddTransient<Ri.RiFormatService>();
        services.AddTransient<IRiFormatService>(sp => sp.GetRequiredService<Ri.RiFormatService>());

        // --- Production ---
        // Singleton: no guarda estado propio, todo vive en ICacheService (también singleton).
        services.AddSingleton<Production.EcfReferenceCache>();
        services.AddTransient<IEcfProductionGeneratorService, Production.EcfProductionGeneratorService>();
        services.AddTransient<IEcfProductionService, Production.EcfProductionService>();
        services.AddTransient<Production.IReceivedEcfProductionService, Production.ReceivedEcfProductionService>();
        // Re-encolar comprobantes atascados o con fallo de conexión (se había perdido en el merge 27c8c8b).
        services.AddTransient<Production.IEcfRequeueService, Production.EcfRequeueService>();
        // Corregir la fecha de vencimiento de secuencia de un rechazado y reenviarlo.
        services.AddTransient<Production.IEcfSequenceExpirationCorrectionService, Production.EcfSequenceExpirationCorrectionService>();
        services.AddTransient<Production.IEcfLookupService, Production.EcfLookupService>();
        services.AddTransient<Production.IReceivedEcfService, Production.ReceivedEcfService>();
        services.AddTransient<Production.ISignedXmlExportService, Production.SignedXmlExportService>();
        services.AddTransient<Production.IDgiiExcelReportService, Production.DgiiExcelReportService>();
        services.AddTransient<Billing.IClientUsageService, Billing.ClientUsageService>();
        services.AddTransient<Billing.IPaymentReminderService, Billing.PaymentReminderService>();
        services.AddTransient<Billing.IClientPaymentRegistrationService, Billing.ClientPaymentRegistrationService>();
        services.AddTransient<Billing.IBillingAccountPaymentService, Billing.BillingAccountPaymentService>();
        services.AddTransient<Billing.IBillingAccountReminderService, Billing.BillingAccountReminderService>();
        services.AddTransient<Billing.IBillingAccountViewService, Billing.BillingAccountViewService>();
        services.AddTransient<Credentials.IClientApiKeyService, Credentials.ClientApiKeyService>();
        services.AddScoped<Users.IUserPageAccessManager, Users.UserPageAccessManager>();
        services.AddScoped<Users.IClientAccessService, Users.ClientAccessService>();

        // --- XML Validation (Standalone) ---
        // Singleton because it maintains an internal ConcurrentDictionary cache for Verificaciones
        services.AddSingleton<IEcfXmlValidationService, Validation.EcfXmlValidationService>();

        services.AddTransient<Jobs.EcfTrackingJob>();
        services.AddTransient<Jobs.AutomaticReportsJob>();
        services.AddTransient<Jobs.ReceivedB2BMessagesCleanupJob>();
        services.AddTransient<Jobs.CertificateExpirationJob>();
        services.AddTransient<Jobs.PaymentReminderJob>();
        services.AddTransient<Jobs.PaymentSuspensionJob>();
        services.AddTransient<Jobs.DgiiRncRefreshJob>();

        return services;
    }
}
