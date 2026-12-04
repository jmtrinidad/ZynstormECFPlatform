using AutoMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ZynstormECFPlatform.Abstractions.Data;
using ZynstormECFPlatform.Abstractions.DataServices;
using ZynstormECFPlatform.Abstractions.Services;
using ZynstormECFPlatform.Common;
using ZynstormECFPlatform.Common.Utilities;
using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Core.Enums;
using ZynstormECFPlatform.Dtos;
using ZynstormECFPlatform.Services.Billing;
using ZynstormECFPlatform.Services.Credentials;
using ZynstormECFPlatform.Services.Reports;
using System.Security.Claims;

namespace ZynstormECFPlatform.Web.Api.Controllers
{
    [Authorize]
    public class ClientController(
        IClientService clientService,
        IApiKeyService apiKeyService,
        IEncryptedService encryptedService,
        IEmailService emailService,
        IUnitOfWork unitOfWork,
        IMapper mapper,
        ILoggerFactory loggerFactory,
        IRepository<EcfDocument> ecfDocumentRepository,
        IPlanService planService,
        IRepository<ClientMonthlyUsage> clientMonthlyUsageRepository,
        IRepository<PlanOverageTier> planOverageTierRepository,
        IRepository<UserClient> userClientRepository,
        IClientCertificateService clientCertificateService,
        IPaymentReminderService paymentReminderService,
        IClientPaymentRegistrationService paymentRegistrationService,
        IClientApiKeyService clientApiKeyService,
        IBillingAccountService billingAccountService,
        Microsoft.Extensions.Options.IOptions<ZynstormECFPlatform.Core.AppSettings> appSettings) : BaseController<ClientController, Client, ClientCreateDto, ClientUpdateDto, ClientViewDto>(clientService, mapper, loggerFactory)
    {
        private int CertificateWarningDays => appSettings.Value.CertificateExpirationWarningDays > 0
            ? appSettings.Value.CertificateExpirationWarningDays
            : ZynstormECFPlatform.Services.Certificates.CertificateExpirationHelper.DefaultWarningDays;

        /// <summary>Completa los datos del certificado vigente (vencimiento y aviso) en los clientes mapeados.</summary>
        private async Task FillCertificateExpirationAsync(IEnumerable<ClientViewDto> clients, CancellationToken cancellationToken)
        {
            var list = clients.ToList();
            if (list.Count == 0) return;

            var clientIds = list.Select(c => c.ClientId).ToList();
            var certificates = await clientCertificateService.Table
                .AsNoTracking()
                .Where(c => clientIds.Contains(c.ClientId))
                .ToListAsync(cancellationToken);

            var activeByClient = certificates
                .GroupBy(c => c.ClientId)
                .ToDictionary(g => g.Key, g => ZynstormECFPlatform.Services.Certificates.CertificateExpirationHelper.SelectActive(g));

            foreach (var dto in list)
            {
                if (!activeByClient.TryGetValue(dto.ClientId, out var active) || active?.ExpirationDateUtc == null) continue;

                var days = ZynstormECFPlatform.Services.Certificates.CertificateExpirationHelper.GetDaysToExpire(active.ExpirationDateUtc);
                dto.CertificateExpirationDateUtc = active.ExpirationDateUtc;
                dto.CertificateDaysToExpire = days;
                dto.CertificateExpiringSoon = ZynstormECFPlatform.Services.Certificates.CertificateExpirationHelper.IsExpiringSoon(days, CertificateWarningDays);
            }
        }

        private int PaymentWarningDays => appSettings.Value.PaymentWarningDays > 0
            ? appSettings.Value.PaymentWarningDays
            : PaymentCalculator.DefaultWarningDays;

        /// <summary>Usuarios activos y no eliminados por cliente.</summary>
        private async Task<Dictionary<int, int>> ActiveUserCountsAsync(List<int> clientIds, CancellationToken cancellationToken)
        {
            if (clientIds.Count == 0) return [];

            var counts = await userClientRepository.Table
                .AsNoTracking()
                .Where(uc => clientIds.Contains(uc.ClientId) && uc.User.IsActive && !uc.User.IsDeleted)
                .GroupBy(uc => uc.ClientId)
                .Select(g => new { ClientId = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken);

            return counts.ToDictionary(c => c.ClientId, c => c.Count);
        }

        /// <summary>Completa usuarios activos y, en los clientes con plan, estado del pago y monto del ciclo.</summary>
        private async Task FillPaymentStatusAsync(IEnumerable<ClientViewDto> clients, CancellationToken cancellationToken)
        {
            var list = clients.ToList();
            if (list.Count == 0) return;

            var countByClient = await ActiveUserCountsAsync(list.Select(c => c.ClientId).ToList(), cancellationToken);

            foreach (var dto in list)
            {
                var offer = FillOffer(dto);
                dto.ActiveUsersCount = countByClient.TryGetValue(dto.ClientId, out var count) ? count : 0;

                if (dto.PlanTypeId is null) continue;

                var (status, days) = PaymentCalculator.GetPaymentStatus(dto.NextPaymentDate, PaymentWarningDays);
                dto.PaymentStatus = (int)status;
                dto.PaymentDaysToDue = days;
                dto.PaymentCycleAmount = PaymentCalculator
                    .Calculate(
                        dto.EffectiveMonthlyFee ?? 0m,
                        dto.PaidMonths,
                        dto.PrepaymentDiscountPercent,
                        offer,
                        dto.NextPaymentDate?.Date ?? DateTimeExtensions.DrNow.Date)
                    .Total;
            }
        }

        /// <summary>Filas del reporte mensual para los clientes con plan de renta activo.</summary>
        private async Task<List<ClientMonthlyUsageDto>> BuildRentUsageRowsAsync(
            int year, int month, string? clientGuid, CancellationToken cancellationToken)
        {
            var query = ActivePlanClientsQuery().Where(c => c.Plan!.PlanTypeId == (int)PlanTypeEnum.Rent);
            if (!string.IsNullOrEmpty(clientGuid))
                query = query.Where(c => c.GuidId == clientGuid);

            var clients = await query.ToListAsync(cancellationToken);

            return clients.Select(c =>
            {
                var calculation = PaymentCalculator.CalculateCycle(c, DateTimeExtensions.DrNow.Date);
                var feeCharged = PaymentCalculator.GetAmountForMonth(calculation, c.NextPaymentDate, year, month);

                return new ClientMonthlyUsageDto
                {
                    ClientGuidId = c.GuidId,
                    ClientName = c.Name,
                    ClientRnc = c.Rnc,
                    ClientInactive = c.ClientInactive,
                    Year = year,
                    Month = month,
                    PlanName = c.Plan.Name,
                    PlanTypeId = (int)PlanTypeEnum.Rent,
                    MonthlyFee = PaymentCalculator.GetMonthlyFee(c),
                    MonthlyDocumentLimit = BillingCalculator.UnlimitedDocuments,
                    AcceptedDocuments = 0,
                    OverageDocuments = 0,
                    OverageAmount = 0m,
                    MonthlyFeeCharged = feeCharged,
                    MonthlyFeeCovered = PaymentCalculator.IsMonthCovered(c.NextPaymentDate, year, month),
                    Total = feeCharged,
                    Tiers = []
                };
            }).ToList();
        }

        /// <summary>Clientes con un plan activo de cualquier tipo.</summary>
        private IQueryable<Client> ActivePlanClientsQuery() =>
            Repository.Table.AsNoTracking()
                .Include(c => c.Plan)
                .Where(BillingScope.IndividuallyBilled)
                .Where(c => c.Plan != null && c.Plan.StatusId == (int)StatusEnum.Active);

        /// <summary>Clientes del seguimiento de pagos, opcionalmente de un solo tipo de plan.</summary>
        private IQueryable<Client> PaymentClientsQuery(int? planTypeId) =>
            planTypeId is int type
                ? ActivePlanClientsQuery().Where(c => c.Plan!.PlanTypeId == type)
                : ActivePlanClientsQuery();

        private string? CurrentUserId => User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        private bool IsSA => User.IsInRole("SA");

        /// <summary>Cuenta de facturación activa de la que el usuario actual es dueño, si tiene una.</summary>
        private async Task<int?> FindOwnedAccountIdAsync()
        {
            var userId = CurrentUserId;
            if (string.IsNullOrEmpty(userId)) return null;

            var account = await billingAccountService.GetNoTrackingByAsync(
                a => a.OwnerUserId == userId && a.StatusId == (int)StatusEnum.Active);

            return account?.BillingAccountId;
        }

        [HttpGet]
        [Route("", Order = 1)]
        public override async Task<ActionResult> Get(
            [FromQuery] string? guidId, 
            [FromQuery] string? id, 
            CancellationToken cancellationToken = default)
        {
            try
            {
                // Leer parámetros de consulta adicionales de Request.Query
                string? search = Request.Query.TryGetValue("search", out var searchVal) ? searchVal.ToString() : null;
                int? pageNumber = int.TryParse(Request.Query["pageNumber"], out var pn) ? pn : null;
                int? pageSize = int.TryParse(Request.Query["pageSize"], out var ps) ? ps : null;
                // Por defecto se incluyen los inactivos; includeInactive=false devuelve solo activos
                bool includeInactive = !bool.TryParse(Request.Query["includeInactive"], out var ii) || ii;
                bool offerExpiring = bool.TryParse(Request.Query["offerExpiring"], out var oe) && oe;
                // Si se proporciona 'id', buscamos un único cliente por su GUID
                if (!string.IsNullOrEmpty(id))
                {
                    var query = Repository.Table.AsNoTracking().Include(c => c.ApiKeys).Include(c => c.Plan).Where(c => c.GuidId == id).AsQueryable();
                    if (!IsSA)
                    {
                        var userId = CurrentUserId;
                        query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                    }

                    var result = await query.FirstOrDefaultAsync(cancellationToken);
                    if (result == null) return NotFound();

                    var single = Mapper.Map<Client, ClientViewDto>(result);
                    await FillPaymentStatusAsync([single], cancellationToken);
                    return Ok(single);
                }

                // Si no hay 'id', devolvemos una lista (opcionalmente filtrada por guidId)
                var listQuery = Repository.Table.AsNoTracking().Include(c => c.ApiKeys).Include(c => c.Plan).AsQueryable();
                if (!string.IsNullOrEmpty(guidId))
                {
                    listQuery = listQuery.Where(x => x.GuidId == guidId);
                }

                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    listQuery = listQuery.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                if (!includeInactive)
                {
                    listQuery = listQuery.Where(c => !c.ClientInactive);
                }

                if (offerExpiring)
                {
                    var expiringIds = await OfferExpiringClientIdsAsync(cancellationToken);
                    listQuery = listQuery.Where(c => expiringIds.Contains(c.ClientId));
                }

                // Aplicar búsqueda si se proporciona
                if (!string.IsNullOrEmpty(search))
                {
                    var searchLower = search.ToLower().Trim();
                    listQuery = listQuery.Where(c => 
                        c.Name.ToLower().Contains(searchLower) || 
                        c.Rnc.Contains(searchLower) || 
                        (c.Email != null && c.Email.ToLower().Contains(searchLower))
                    );
                }

                // Paginación si se especifica
                if (pageNumber.HasValue || pageSize.HasValue)
                {
                    var page = pageNumber ?? 1;
                    var size = pageSize ?? 10;

                    var totalCount = await listQuery.CountAsync(cancellationToken);

                    var results = await listQuery
                        .OrderBy(c => c.Name)
                        .Skip((page - 1) * size)
                        .Take(size)
                        .ToListAsync(cancellationToken);

                    var mappedItems = Mapper.Map<IEnumerable<Client>, IEnumerable<ClientViewDto>>(results).ToList();
                    await FillCertificateExpirationAsync(mappedItems, cancellationToken);
                    await FillPaymentStatusAsync(mappedItems, cancellationToken);

                    var paginatedResponse = new PaginatedResponseDto<ClientViewDto>
                    {
                        Items = mappedItems,
                        TotalCount = totalCount,
                        PageNumber = page,
                        PageSize = size,
                        TotalPages = (int)Math.Ceiling((double)totalCount / size)
                    };

                    return Ok(paginatedResponse);
                }
                else
                {
                    var results = await listQuery.OrderBy(c => c.Name).ToListAsync(cancellationToken);
                    var mappedList = Mapper.Map<IEnumerable<Client>, IEnumerable<ClientViewDto>>(results).ToList();
                    await FillCertificateExpirationAsync(mappedList, cancellationToken);
                    await FillPaymentStatusAsync(mappedList, cancellationToken);
                    return Ok(mappedList);
                }
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpPost]
        [Route("", Order = 1)]
        [ProducesResponseType(200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        [ProducesResponseType(422)]
        [ProducesResponseType(503)]
        public override async Task<ActionResult<ClientViewDto>> Post([FromBody] ClientCreateDto dto)
        {
            try
            {
                var ownedAccountId = await FindOwnedAccountIdAsync();
                dto.PlanId = ClientCreationRules.ResolvePlanId(dto.PlanId, ownedAccountId);

                var plan = await FindPlanAsync(dto.PlanId);
                if (dto.PlanId.HasValue && plan == null)
                    return BadRequest("El plan seleccionado no existe.");

                if (ValidatePaymentDates(dto) is string paymentDateError)
                    return BadRequest(paymentDateError);

                Client? model = null;

                string? apiKey = null;
                string? secretKey = null;

                await unitOfWork.ExecuteInTransactionAsync(async ct =>
                {
                    model = Mapper.Map<ClientCreateDto, Client>(dto);
                    model.OfferStartDate = OfferPricing.ResolveStartDate(
                        null, dto.PlanId, OfferPricing.PlanHasOffer(plan?.OfferPrice, plan?.OfferMonths), null, DateTimeExtensions.DrNow.Date);
                    model.CustomMonthlyFee = ClientPricing.ResolveCustomFee(IsSA, dto.CustomMonthlyFee, null);
                    model.BillingAccountId = ownedAccountId;

                    model = await Repository.InsertAsync(model);

                    if (model != null && !string.IsNullOrEmpty(model.Email))
                    {
                        apiKey = Tools.GenerateSecureRandomString(32);
                        secretKey = Tools.GenerateSecureRandomString(64);

                        var apiKeyEntity = new ApiKey
                        {
                            ClientId = model.ClientId,
                            Apikey = apiKey,
                            SecretKey = encryptedService.EncryptString(secretKey),
                            StatusId = (int)StatusEnum.Active
                        };

                        await apiKeyService.InsertAsync(apiKeyEntity);
                        model.ApiKeys.Add(apiKeyEntity);
                    }

                    // Asignamos el cliente al usuario que lo creó
                    var userId = CurrentUserId;

                    if (model != null && !string.IsNullOrEmpty(userId))
                    {
                        model.UserClients.Add(new UserClient
                        {
                            UserId = userId,
                            ClientId = model.ClientId
                        });

                        await Repository.UpdateAsync(model);
                    }
                });

                if (model != null && !string.IsNullOrEmpty(model.Email) && !string.IsNullOrEmpty(apiKey) && !string.IsNullOrEmpty(secretKey))
                {
                    await emailService.SendApiKeyEmailAsync(model.Email, apiKey, secretKey);
                }

                if (model?.PlanId != null)
                    model.Plan = await planService.GetNoTrackingByAsync(p => p.PlanId == model.PlanId);

                var created = Mapper.Map<Client, ClientViewDto>(model!);
                FillOffer(created);
                return Ok(created);
            }
            catch (AutoMapperMappingException exception)
            {
                Logger.LogError(exception, exception.Message);

                return StatusCode(422,
                    exception.InnerException != null ?
                        exception.InnerException.Message
                        : "Error validando campos"
                );
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException sqlEx &&
                                       (sqlEx.Number == 2601 || sqlEx.Number == 2627))
            {
                Logger.LogError(ex, ex.Message);

                var message = ex.InnerException.Message.Contains("DocumentTypeId_Document") ?
                                                   "Ya existe un registro con ese tipo y número de documento." : "Existe un registro con esta descripción.";
                return Conflict(new
                {
                    error = "Duplicate",
                    message,
                    code = 409
                });
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }
        [HttpPut]
        [Route("", Order = 1)]
        public override async Task<ActionResult<ClientViewDto>> Put([FromBody] ClientUpdateDto dto)
        {
            try
            {
                var guid = dto.GuidId;
                if (string.IsNullOrEmpty(guid))
                    return BadRequest("El GuidId es obligatorio para la actualización.");

                var plan = await FindPlanAsync(dto.PlanId);
                if (dto.PlanId.HasValue && plan == null)
                    return BadRequest("El plan seleccionado no existe.");

                if (ValidatePaymentDates(dto) is string paymentDateError)
                    return BadRequest(paymentDateError);

                var query = Repository.Table.Include(c => c.ApiKeys).Include(c => c.Plan).Where(c => c.GuidId == guid).AsQueryable();

                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                var model = await query.FirstOrDefaultAsync();

                if (model == null)
                    return NotFound("No se encontró el cliente o no tiene permisos para actualizarlo.");

                var wasPaymentSuspended = model.PaymentSuspendedAtUtc != null;
                var previousPlanId = model.PlanId;
                var previousCustomFee = model.CustomMonthlyFee;

                Mapper.Map(dto, model);
                model.OfferStartDate = OfferPricing.ResolveStartDate(
                    previousPlanId, model.PlanId, OfferPricing.PlanHasOffer(plan?.OfferPrice, plan?.OfferMonths), model.OfferStartDate, DateTimeExtensions.DrNow.Date);
                model.CustomMonthlyFee = ClientPricing.ResolveCustomFee(IsSA, dto.CustomMonthlyFee, previousCustomFee);

                if (!model.ClientInactive)
                {
                    // Reactivado a mano: deja de figurar como suspendido por pago.
                    model.PaymentSuspendedAtUtc = null;
                }
                else if (wasPaymentSuspended && model.NextPaymentDate?.Date > DateTimeExtensions.DrNow.Date)
                {
                    // Se registró el pago: reactivación automática.
                    model.ClientInactive = false;
                    model.PaymentSuspendedAtUtc = null;
                }

                await Repository.UpdateAsync(model);

                model.Plan = model.PlanId.HasValue
                    ? await planService.GetNoTrackingByAsync(p => p.PlanId == model.PlanId)
                    : null;

                var updated = Mapper.Map<Client, ClientViewDto>(model);
                FillOffer(updated);
                return Ok(updated);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpGet]
        [Route("guid/{guid}", Order = 1)]
        public override async Task<ActionResult<ClientViewDto>> GetByGuid(string guid, CancellationToken cancellationToken = default)
        {
            try
            {
                var query = Repository.Table.AsNoTracking().Include(c => c.ApiKeys).Include(c => c.Plan).Where(c => c.GuidId == guid).AsQueryable();
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                var result = await query.FirstOrDefaultAsync(cancellationToken);
                if (result == null) return NotFound();
                var view = Mapper.Map<Client, ClientViewDto>(result);
                FillOffer(view);
                return Ok(view);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpDelete]
        [Route("", Order = 1)]
        public override async Task<IActionResult> Delete([FromQuery] string id)
        {
            try
            {
                var query = Repository.Table.Where(x => x.GuidId == id).AsQueryable();
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                var result = await query.FirstOrDefaultAsync();
                if (result == null) return NotFound();

                await Repository.SoftDeleteAsync(result);
                return NoContent();
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpDelete]
        [Route("guid/{guid}", Order = 1)]
        public override async Task<IActionResult> DeleteByGuid(string guid)
        {
            try
            {
                var query = Repository.Table.Where(x => x.GuidId == guid).AsQueryable();
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                var result = await query.FirstOrDefaultAsync();
                if (result == null) return NotFound();

                await Repository.SoftDeleteAsync(result);
                return NoContent();
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpGet]
        [Route("guid/{guid}/daily-report/pdf")]
        public async Task<IActionResult> DownloadDailyReportPdf(string guid, CancellationToken cancellationToken = default)
        {
            try
            {
                var query = Repository.Table.AsNoTracking().Where(c => c.GuidId == guid);
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                var client = await query.FirstOrDefaultAsync(cancellationToken);
                if (client == null) return NotFound("Cliente no encontrado.");

                var now = DateTime.UtcNow;
                var start = now.AddDays(-1); // Last 24 Hours

                var documents = await ecfDocumentRepository.Table
                    .Include(d => d.EcfStatus)
                    .Where(d => d.ClientId == client.ClientId && !d.IsDeleted && d.RegisteredAt >= start && d.RegisteredAt <= now)
                    .ToListAsync(cancellationToken);

                var pdfBytes = ReportPdfGenerator.GenerateDailyReportPdf(client, documents, start, now);
                var filename = $"Resumen_Diario_{client.Name.Replace(" ", "_")}_{now.ToDrTime():yyyyMMdd}.pdf";

                return File(pdfBytes, "application/pdf", filename);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error generating daily report PDF via API: {Message}", exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpGet]
        [Route("guid/{guid}/weekly-report/pdf")]
        public async Task<IActionResult> DownloadWeeklyReportPdf(string guid, CancellationToken cancellationToken = default)
        {
            try
            {
                var query = Repository.Table.AsNoTracking().Where(c => c.GuidId == guid);
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                var client = await query.FirstOrDefaultAsync(cancellationToken);
                if (client == null) return NotFound("Cliente no encontrado.");

                var now = DateTime.UtcNow;
                var start = now.AddDays(-7); // Last 7 Days

                var documents = await ecfDocumentRepository.Table
                    .Include(d => d.EcfStatus)
                    .Where(d => d.ClientId == client.ClientId && !d.IsDeleted && d.RegisteredAt >= start && d.RegisteredAt <= now)
                    .ToListAsync(cancellationToken);

                var pdfBytes = ReportPdfGenerator.GenerateWeeklyReportPdf(client, documents, start, now);
                var filename = $"Reporte_Semanal_{client.Name.Replace(" ", "_")}_{now.ToDrTime():yyyyMMdd}.pdf";

                return File(pdfBytes, "application/pdf", filename);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error generating weekly report PDF via API: {Message}", exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpPost]
        [Route("guid/{guid}/certificate-expiration/notify", Order = 1)]
        public async Task<IActionResult> NotifyCertificateExpiration(string guid, CancellationToken cancellationToken = default)
        {
            try
            {
                var query = Repository.Table.AsNoTracking().Where(c => c.GuidId == guid);
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                var client = await query.FirstOrDefaultAsync(cancellationToken);
                if (client == null)
                    return NotFound(new { message = "No se encontró el cliente." });

                if (string.IsNullOrWhiteSpace(client.Email))
                    return BadRequest(new { message = "El cliente no tiene un correo electrónico registrado." });

                var certificates = await clientCertificateService.Table
                    .AsNoTracking()
                    .Where(c => c.ClientId == client.ClientId)
                    .ToListAsync(cancellationToken);

                var active = ZynstormECFPlatform.Services.Certificates.CertificateExpirationHelper.SelectActive(certificates);
                if (active?.ExpirationDateUtc == null)
                    return BadRequest(new { message = "El cliente no tiene un certificado con fecha de vencimiento." });

                var days = ZynstormECFPlatform.Services.Certificates.CertificateExpirationHelper.GetDaysToExpire(active.ExpirationDateUtc)!.Value;
                var (subject, htmlBody) = ZynstormECFPlatform.Services.Certificates.CertificateExpirationHelper
                    .BuildClientEmail(client.Name, active.ExpirationDateUtc.Value, days);

                await emailService.SendEmailAsync(client.Email, subject, htmlBody, cancellationToken: cancellationToken);

                return Ok(new { message = $"Aviso de vencimiento enviado a {client.Email}." });
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error enviando aviso de vencimiento de certificado al cliente {Guid}", guid);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "No se pudo enviar el aviso de vencimiento." });
            }
        }

        [HttpPost]
        [Route("guid/{guid}/api-key/send", Order = 1)]
        public async Task<IActionResult> SendApiKey(string guid, [FromBody] ClientSendApiKeyDto dto, CancellationToken cancellationToken = default)
        {
            try
            {
                var query = Repository.Table.AsNoTracking().Where(c => c.GuidId == guid);
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                var client = await query.FirstOrDefaultAsync(cancellationToken);
                if (client == null)
                    return NotFound(new { message = "No se encontró el cliente." });

                var result = await clientApiKeyService.SendAsync(client.ClientId, dto.Email, cancellationToken);

                return result.Outcome switch
                {
                    ClientApiKeySendOutcome.Sent => Ok(new ClientSendApiKeyResultDto
                    {
                        Message = result.Generated
                            ? $"Se generó la API Key y se envió a {dto.Email.Trim()}."
                            : $"API Key enviada a {dto.Email.Trim()}.",
                        ApiKey = result.ApiKey!,
                        Generated = result.Generated
                    }),
                    ClientApiKeySendOutcome.InvalidEmail => BadRequest(new { message = result.Error }),
                    _ => UnprocessableEntity(new { message = result.Error })
                };
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error enviando la API Key del cliente {Guid}", guid);
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    message = "No se pudo enviar el correo. Si la API Key se acababa de generar, quedó guardada; intente nuevamente para reenviarla."
                });
            }
        }


        [HttpPost]
        [Route("guid/{guid}/api-key/regenerate", Order = 1)]
        public async Task<IActionResult> RegenerateApiKey(string guid, [FromBody] ClientRegenerateApiKeyDto? dto, CancellationToken cancellationToken = default)
        {
            try
            {
                var query = Repository.Table.AsNoTracking().Where(c => c.GuidId == guid);
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(c => c.UserClients.Any(uc => uc.UserId == userId));
                }

                var client = await query.FirstOrDefaultAsync(cancellationToken);
                if (client == null)
                    return NotFound(new { message = "No se encontró el cliente." });

                var email = dto?.Email?.Trim();
                var result = await clientApiKeyService.RegenerateAsync(client.ClientId, email, cancellationToken);

                return result.Outcome switch
                {
                    ClientApiKeySendOutcome.Sent => Ok(new ClientSendApiKeyResultDto
                    {
                        Message = !string.IsNullOrWhiteSpace(email)
                            ? $"Se regeneró la API Key y se envió a {email}."
                            : "Se regeneró la API Key exitosamente.",
                        ApiKey = result.ApiKey!,
                        Generated = true
                    }),
                    ClientApiKeySendOutcome.InvalidEmail => BadRequest(new { message = result.Error }),
                    _ => UnprocessableEntity(new { message = result.Error })
                };
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error regenerando la API Key del cliente {Guid}", guid);
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    message = "No se pudo regenerar la API Key. Intente nuevamente."
                });
            }
        }

        [HttpGet]
        [Route("usage", Order = 1)]
        public async Task<IActionResult> GetMonthlyUsage([FromQuery] int year, [FromQuery] int month, CancellationToken cancellationToken = default)
        {
            if (!IsSA) return Forbid();
            if (year < 2000 || month is < 1 or > 12)
                return BadRequest("Año o mes inválido.");

            try
            {
                // Las filas de detalle de los miembros de una cuenta (sin plan) no se cobran: el cobro sale de la cuenta.
                var query = clientMonthlyUsageRepository.Table.AsNoTracking()
                    .Where(u => u.Year == year && u.Month == month)
                    .Where(u => u.Client.BillingAccountId == null || u.PlanId != null);

                var documentRows = await BuildUsageDtosAsync(query, cancellationToken);
                var rentRows = await BuildRentUsageRowsAsync(year, month, clientGuid: null, cancellationToken);

                return Ok(documentRows.Concat(rentRows).OrderBy(d => d.ClientName).ToList());
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpGet]
        [Route("guid/{guid}/usage", Order = 1)]
        public async Task<IActionResult> GetClientMonthlyUsage(string guid, [FromQuery] int year, [FromQuery] int month, CancellationToken cancellationToken = default)
        {
            if (!IsSA) return Forbid();
            if (year < 2000 || month is < 1 or > 12)
                return BadRequest("Año o mes inválido.");

            try
            {
                var query = clientMonthlyUsageRepository.Table.AsNoTracking()
                    .Where(u => u.Client.GuidId == guid && u.Year == year && u.Month == month);

                var result = (await BuildUsageDtosAsync(query, cancellationToken)).FirstOrDefault()
                    ?? (await BuildRentUsageRowsAsync(year, month, guid, cancellationToken)).FirstOrDefault();

                return result == null ? NotFound("El cliente no tiene consumo registrado en ese mes.") : Ok(result);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpGet]
        [Route("payments", Order = 1)]
        public async Task<IActionResult> GetPaymentClients(
            [FromQuery] bool onlyDue = false,
            [FromQuery] int? planTypeId = null,
            CancellationToken cancellationToken = default)
        {
            if (!IsSA) return Forbid();

            try
            {
                var query = PaymentClientsQuery(planTypeId);
                var candidateIds = await query.Select(c => c.ClientId).ToListAsync(cancellationToken);
                var pendingByClient = await paymentRegistrationService.GetPendingOveragesAsync(candidateIds, cancellationToken);

                if (onlyDue)
                    query = query.Where(PaymentDueFilter.Clients(DateTimeExtensions.DrNow, pendingByClient.Keys));

                var clients = await query.OrderBy(c => c.Name).ToListAsync(cancellationToken);
                var countByClient = await ActiveUserCountsAsync(clients.Select(c => c.ClientId).ToList(), cancellationToken);

                var rows = clients.Select(c =>
                {
                    var calculation = PaymentCalculator.CalculateCycle(c, DateTimeExtensions.DrNow.Date);
                    var (status, days) = PaymentCalculator.GetPaymentStatus(c.NextPaymentDate, PaymentWarningDays);
                    var due = c.NextPaymentDate?.Date;

                    return new ClientPaymentDto
                    {
                        ClientGuidId = c.GuidId,
                        ClientName = c.Name,
                        ClientRnc = c.Rnc,
                        ClientInactive = c.ClientInactive,
                        PlanName = c.Plan.Name,
                        PlanTypeId = c.Plan.PlanTypeId,
                        MonthlyFee = PaymentCalculator.GetMonthlyFee(c),
                        MaxUsers = c.Plan.MaxUsers,
                        ActiveUsersCount = countByClient.TryGetValue(c.ClientId, out var count) ? count : 0,
                        PaidMonths = c.PaidMonths,
                        PrepaymentDiscountPercent = c.PrepaymentDiscountPercent,
                        MonthsCovered = calculation.MonthsCovered,
                        GrossAmount = calculation.GrossAmount,
                        DiscountAmount = calculation.DiscountAmount,
                        Total = calculation.Total,
                        LastPaymentDate = c.LastPaymentDate,
                        NextPaymentDate = c.NextPaymentDate,
                        PaymentStatus = (int)status,
                        PaymentDaysToDue = days,
                        PaymentGraceDays = PaymentReminderPolicy.NormalizeGraceDays(c.PaymentGraceDays),
                        PaymentDeadline = due is DateTime d ? PaymentReminderPolicy.GetDeadline(d, c.PaymentGraceDays) : null,
                        FirstReminderSent = due != null && c.FirstPaymentReminderSentFor?.Date == due,
                        FinalReminderSent = due != null && c.FinalPaymentReminderSentFor?.Date == due,
                        PaymentSuspended = c.PaymentSuspendedAtUtc != null,
                        HasEmail = !string.IsNullOrWhiteSpace(c.Email),
                        PendingOverageAmount = pendingByClient.TryGetValue(c.ClientId, out var pending) ? pending.Sum(p => p.Amount) : 0m,
                        PendingOverageMonths = pending?.Count ?? 0
                    };
                }).ToList();

                return Ok(rows);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpGet]
        [Route("payments/summary", Order = 1)]
        public async Task<IActionResult> GetPaymentSummary(
            [FromQuery] int? planTypeId = null,
            CancellationToken cancellationToken = default)
        {
            if (!IsSA) return Forbid();

            try
            {
                var today = DateTimeExtensions.DrNow;
                var query = PaymentClientsQuery(planTypeId);
                var totalClients = await query.CountAsync(cancellationToken);
                var candidates = await query
                    .Where(PaymentDueFilter.SummaryCandidates(today, PaymentWarningDays))
                    .ToListAsync(cancellationToken);

                return Ok(PaymentSummaryBuilder.Build(candidates, totalClients, PaymentWarningDays, today));
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error consultando el resumen del seguimiento de pagos");
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        [HttpPost]
        [Route("guid/{guid}/payment-reminder/notify", Order = 1)]
        public async Task<IActionResult> NotifyPaymentReminder(string guid, CancellationToken cancellationToken = default)
        {
            if (!IsSA) return Forbid();

            try
            {
                var result = await paymentReminderService.SendClientReminderAsync(guid, cancellationToken);
                return result.Success ? Ok(new { message = result.Message }) : BadRequest(new { message = result.Message });
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error enviando recordatorio de pago al cliente {Guid}", guid);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "No se pudo enviar el recordatorio de pago." });
            }
        }

        [HttpPost]
        [Route("payments/reminders/summary", Order = 1)]
        public async Task<IActionResult> SendPaymentSummary(CancellationToken cancellationToken = default)
        {
            if (!IsSA) return Forbid();

            try
            {
                var result = await paymentReminderService.SendAdminSummaryAsync(cancellationToken);
                return result.Success ? Ok(new { message = result.Message }) : BadRequest(new { message = result.Message });
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error enviando el resumen de pagos pendientes");
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "No se pudo enviar el resumen de pagos." });
            }
        }

        [HttpGet]
        [Route("guid/{guid}/payments/preview", Order = 1)]
        public async Task<IActionResult> GetPaymentPreview(string guid, CancellationToken cancellationToken = default)
        {
            if (!IsSA) return Forbid();

            try
            {
                return ToPaymentActionResult(await paymentRegistrationService.GetPreviewAsync(guid, cancellationToken));
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error consultando el pago a registrar del cliente {Guid}", guid);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "No se pudo consultar el pago a registrar." });
            }
        }

        [HttpPost]
        [Route("guid/{guid}/payments", Order = 1)]
        public async Task<IActionResult> RegisterPayment(string guid, [FromBody] RegisterPaymentRequestDto dto, CancellationToken cancellationToken = default)
        {
            if (!IsSA) return Forbid();

            try
            {
                var result = await paymentRegistrationService.RegisterAsync(guid, dto, CurrentUserId, cancellationToken);
                return ToPaymentActionResult(result);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error registrando el pago del cliente {Guid}", guid);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "No se pudo registrar el pago." });
            }
        }

        [HttpGet]
        [Route("guid/{guid}/payments", Order = 1)]
        public async Task<IActionResult> GetPaymentHistory(string guid, CancellationToken cancellationToken = default)
        {
            if (!IsSA) return Forbid();

            try
            {
                return ToPaymentActionResult(await paymentRegistrationService.GetHistoryAsync(guid, cancellationToken));
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error consultando el historial de pagos del cliente {Guid}", guid);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "No se pudo consultar el historial de pagos." });
            }
        }

        private IActionResult ToPaymentActionResult<T>(PaymentRegistrationResult<T> result) => result.Outcome switch
        {
            PaymentRegistrationOutcome.Ok => Ok(result.Value),
            PaymentRegistrationOutcome.NotFound => NotFound(new { message = result.Errors.FirstOrDefault() }),
            PaymentRegistrationOutcome.Conflict => Conflict(new { message = string.Join(" ", result.Errors), errors = result.Errors }),
            _ => BadRequest(new { message = string.Join(" ", result.Errors), errors = result.Errors })
        };

        /// <summary>
        /// Consulta y valida si un cliente se encuentra activo a partir de su ApiKey.
        /// Acepta el ApiKey en la ruta, en query string (?apiKey=...) o en el header 'X-Api-Key'.
        /// </summary>
        [HttpGet]
        [AllowAnonymous]
        [Route("status-by-key/{apiKey?}", Order = 1)]
        public async Task<ActionResult<ClientActiveStatusDto>> GetStatusByKey(
            [FromRoute] string? apiKey,
            [FromQuery(Name = "apiKey")] string? queryApiKey,
            [FromHeader(Name = "X-Api-Key")] string? headerApiKey,
            CancellationToken cancellationToken = default)
        {
            var effectiveKey = (string.IsNullOrWhiteSpace(apiKey)
                ? (!string.IsNullOrWhiteSpace(queryApiKey) ? queryApiKey : headerApiKey)
                : apiKey)?.Trim();

            if (string.IsNullOrWhiteSpace(effectiveKey))
            {
                return BadRequest(new ClientActiveStatusDto
                {
                    IsActive = false,
                    Message = "Debe proporcionar una ApiKey válida en la ruta, query string o header 'X-Api-Key'."
                });
            }

            try
            {
                var apiKeyEntity = await apiKeyService.Table
                    .AsNoTracking()
                    .Include(k => k.Client)
                        .ThenInclude(c => c.Plan)
                    .Include(k => k.Client)
                        .ThenInclude(c => c.BillingAccount)
                            .ThenInclude(a => a!.Plan)
                    .FirstOrDefaultAsync(k => k.Apikey == effectiveKey, cancellationToken);

                var statusDto = ClientStatusEvaluator.Evaluate(apiKeyEntity);
                return Ok(statusDto);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Error al consultar estado del cliente por ApiKey");
                return StatusCode(StatusCodes.Status500InternalServerError, new ClientActiveStatusDto
                {
                    IsActive = false,
                    Message = "Ocurrió un error interno al consultar el estado del cliente."
                });
            }
        }

        private async Task<List<ClientMonthlyUsageDto>> BuildUsageDtosAsync(IQueryable<ClientMonthlyUsage> query, CancellationToken cancellationToken)
        {
            var usages = await query.Include(u => u.Client).ToListAsync(cancellationToken);

            var planIds = usages.Where(u => u.PlanId.HasValue).Select(u => u.PlanId!.Value).Distinct().ToList();
            var tiers = await planOverageTierRepository.Table.AsNoTracking()
                .Where(t => planIds.Contains(t.PlanId))
                .ToListAsync(cancellationToken);

            return usages
                .Select(u =>
                {
                    // El precio propio del cliente reemplaza la copia del precio del plan guardada al crear el mes.
                    var fee = u.Client.CustomMonthlyFee ?? u.MonthlyFee;

                    var calculation = BillingCalculator.Calculate(
                        fee,
                        u.MonthlyDocumentLimit,
                        tiers.Where(t => t.PlanId == u.PlanId).Select(t => new OverageTier(t.FromUnit, t.ToUnit, t.UnitPrice)),
                        u.AcceptedDocuments);

                    // El pago adelantado cubre solo la mensualidad; el excedente se cobra siempre.
                    var payment = PaymentCalculator.Calculate(fee, u.Client.PaidMonths, u.Client.PrepaymentDiscountPercent);
                    var feeCharged = PaymentCalculator.GetAmountForMonth(payment, u.Client.NextPaymentDate, u.Year, u.Month);

                    return new ClientMonthlyUsageDto
                    {
                        ClientGuidId = u.Client.GuidId,
                        ClientName = u.Client.Name,
                        ClientRnc = u.Client.Rnc,
                        ClientInactive = u.Client.ClientInactive,
                        Year = u.Year,
                        Month = u.Month,
                        PlanName = u.PlanName,
                        PlanTypeId = (int)PlanTypeEnum.Documents,
                        MonthlyFee = calculation.MonthlyFee,
                        MonthlyDocumentLimit = calculation.MonthlyDocumentLimit,
                        AcceptedDocuments = calculation.AcceptedDocuments,
                        OverageDocuments = calculation.OverageDocuments,
                        OverageAmount = calculation.OverageAmount,
                        MonthlyFeeCharged = feeCharged,
                        MonthlyFeeCovered = PaymentCalculator.IsMonthCovered(u.Client.NextPaymentDate, u.Year, u.Month),
                        Total = feeCharged + calculation.OverageAmount,
                        Tiers = calculation.Tiers.Select(t => new OverageTierChargeDto
                        {
                            FromUnit = t.FromUnit,
                            ToUnit = t.ToUnit,
                            UnitPrice = t.UnitPrice,
                            Units = t.Units,
                            Amount = t.Amount
                        }).ToList()
                    };
                })
                .OrderBy(d => d.ClientName)
                .ToList();
        }

        private async Task<Plan?> FindPlanAsync(int? planId) =>
            planId.HasValue ? await planService.GetNoTrackingByAsync(p => p.PlanId == planId.Value) : null;

        /// <summary>
        /// Completa el precio vigente y los datos de la oferta del cliente; devuelve las condiciones de oferta vigentes.
        /// El precio propio reemplaza la oferta del plan: con él el cliente se muestra sin oferta.
        /// </summary>
        private static OfferTerms? FillOffer(ClientViewDto dto)
        {
            dto.HasCustomPrice = dto.CustomMonthlyFee.HasValue;
            dto.EffectiveMonthlyFee = dto.PlanMonthlyFee is null ? null : dto.CustomMonthlyFee ?? dto.PlanMonthlyFee;

            var terms = dto.HasCustomPrice
                ? null
                : OfferPricing.TermsFor(dto.PlanOfferPrice, dto.PlanOfferMonths, dto.OfferStartDate);
            var state = OfferPricing.Evaluate(terms, DateTimeExtensions.DrNow.Date);

            dto.OfferStatus = (int)state.Status;
            dto.OfferEndDate = state.EndDate;
            dto.OfferDaysRemaining = state.DaysRemaining;
            dto.OfferMonthsRemaining = state.MonthsRemaining;
            return terms;
        }

        /// <summary>Ids de los clientes con oferta activa que vence dentro de la ventana de aviso.</summary>
        private async Task<List<int>> OfferExpiringClientIdsAsync(CancellationToken cancellationToken)
        {
            var today = DateTimeExtensions.DrNow.Date;

            var candidates = await Repository.Table.AsNoTracking()
                .Where(c => c.CustomMonthlyFee == null && c.OfferStartDate != null && c.Plan != null && c.Plan.OfferPrice != null && c.Plan.OfferMonths != null)
                .Select(c => new { c.ClientId, c.OfferStartDate, c.Plan!.OfferPrice, c.Plan.OfferMonths })
                .ToListAsync(cancellationToken);

            return candidates
                .Where(c => OfferPricing.IsExpiringSoon(OfferPricing.TermsFor(c.OfferPrice, c.OfferMonths, c.OfferStartDate), today))
                .Select(c => c.ClientId)
                .ToList();
        }

        private static string? ValidatePaymentDates(ClientCreateDto dto) =>
            dto.LastPaymentDate is DateTime last
            && dto.NextPaymentDate is DateTime next
            && next.Date < last.Date
                ? "La fecha de próximo pago no puede ser anterior a la del último pago."
                : null;
    }
}