using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ZynstormECFPlatform.Abstractions.DataServices;
using ZynstormECFPlatform.Core.Entities;
using ZynstormECFPlatform.Dtos;
using System.Security.Claims;
using Asp.Versioning;
using System.Globalization;
using ZynstormECFPlatform.Common;
using ZynstormECFPlatform.Services.Production;

namespace ZynstormECFPlatform.Web.Api.Controllers
{
    [Authorize]
    [ApiVersion("1.0")]
    [Route("v{version:apiVersion}/[controller]")]
    [ApiController]
    public class EcfDocumentController(
        IEcfDocumentService ecfDocumentService,
        ISignedXmlExportService signedXmlExportService,
        IDgiiExcelReportService dgiiExcelReportService,
        IClientService clientService,
        IEcfRequeueService requeueService,
        IEcfSequenceExpirationCorrectionService correctionService,
        IConfiguration configuration,
        ILogger<EcfDocumentController> logger) : ControllerBase
    {
        private readonly IConfiguration _configuration = configuration;
        private readonly IEcfDocumentService _ecfDocumentService = ecfDocumentService;
        private readonly IEcfRequeueService _requeueService = requeueService;
        private readonly IEcfSequenceExpirationCorrectionService _correctionService = correctionService;
        private readonly ISignedXmlExportService _signedXmlExport = signedXmlExportService;
        private readonly IDgiiExcelReportService _dgiiExcelReport = dgiiExcelReportService;
        private readonly IClientService _clientService = clientService;
        private readonly ILogger<EcfDocumentController> _logger = logger;

        private string? CurrentUserId => User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        private bool IsSA => User.IsInRole("SA");

        /// <summary>
        /// Aplica filtros comunes: propiedad del usuario, cliente emisor y rango de fechas
        /// (fechas en hora local dominicana, ambos extremos inclusivos por día).
        /// </summary>
        private IQueryable<EcfDocument> ApplyCommonFilters(
            IQueryable<EcfDocument> query,
            int? clientId,
            DateTime? fromDate,
            DateTime? toDate)
        {
            // Filtrado por usuario / propiedad
            if (!IsSA)
            {
                var userId = CurrentUserId;
                query = query.Where(e => e.Client.UserClients.Any(uc => uc.UserId == userId));
            }

            if (clientId.HasValue && clientId.Value > 0)
            {
                query = query.Where(e => e.ClientId == clientId.Value);
            }

            if (fromDate.HasValue)
            {
                var fromUtc = fromDate.Value.Date.ConvertDominicanLocalToUtc();
                query = query.Where(e => e.RegisteredAt >= fromUtc);
            }

            if (toDate.HasValue)
            {
                var toUtcExclusive = toDate.Value.Date.AddDays(1).ConvertDominicanLocalToUtc();
                query = query.Where(e => e.RegisteredAt < toUtcExclusive);
            }

            return query;
        }

        [HttpGet]
        public async Task<IActionResult> Get(
            [FromQuery] string? search,
            [FromQuery] string? status,
            [FromQuery] string? type,
            [FromQuery] int? clientId,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            [FromQuery] int? pageNumber,
            [FromQuery] int? pageSize,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var query = _ecfDocumentService.Table
                    .AsNoTracking()
                    .AsQueryable();

                query = ApplyCommonFilters(query, clientId, fromDate, toDate);

                // Búsqueda por NCF, cliente emisor o comprador (nombre / RNC)
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var searchLower = search.ToLower().Trim();
                    query = query.Where(e =>
                        e.Ncf.ToLower().Contains(searchLower) ||
                        e.CustomerName.ToLower().Contains(searchLower) ||
                        e.CustomerRnc.Contains(searchLower) ||
                        e.Client.Name.ToLower().Contains(searchLower) ||
                        e.Client.Rnc.Contains(searchLower)
                    );
                }

                // Filtrar por Estado
                if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    if (status.Equals("accepted", StringComparison.OrdinalIgnoreCase))
                    {
                        query = query.Where(e => e.EcfStatus.Name == "Accepted");
                    }
                    else if (status.Equals("rejected", StringComparison.OrdinalIgnoreCase))
                    {
                        query = query.Where(e => e.EcfStatus.Name == "Rejected" || e.EcfStatus.Name == "ValidationFailed" || e.EcfStatus.Name == "Error");
                    }
                    else if (status.Equals("pending", StringComparison.OrdinalIgnoreCase))
                    {
                        query = query.Where(e => e.EcfStatus.Name == "SendPending" || e.EcfStatus.Name == "Sending" || e.EcfStatus.Name == "Sent");
                    }
                    else if (status.Equals("processing", StringComparison.OrdinalIgnoreCase))
                    {
                        query = query.Where(e => e.EcfStatus.Name != "Accepted" &&
                                                 e.EcfStatus.Name != "Rejected" &&
                                                 e.EcfStatus.Name != "ValidationFailed" &&
                                                 e.EcfStatus.Name != "Error" &&
                                                 e.EcfStatus.Name != "SendPending" &&
                                                 e.EcfStatus.Name != "Sending" &&
                                                 e.EcfStatus.Name != "Sent" &&
                                                 e.EcfStatus.Name != "Cancelled");
                    }
                    else if (status.Equals("replaced", StringComparison.OrdinalIgnoreCase))
                    {
                        // Intentos fallidos reemplazados por otro envío del mismo eNCF.
                        query = query.Where(e => e.EcfStatus.Name == "Cancelled");
                    }
                }

                // Filtrar por Tipo (FE, FC, NC, ND)
                if (!string.IsNullOrWhiteSpace(type) && !type.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    if (type.Equals("FE", StringComparison.OrdinalIgnoreCase))
                    {
                        query = query.Where(e => e.EcfType.Code == "31");
                    }
                    else if (type.Equals("FC", StringComparison.OrdinalIgnoreCase))
                    {
                        query = query.Where(e => e.EcfType.Code == "32");
                    }
                    else if (type.Equals("ND", StringComparison.OrdinalIgnoreCase))
                    {
                        query = query.Where(e => e.EcfType.Code == "33");
                    }
                    else if (type.Equals("NC", StringComparison.OrdinalIgnoreCase))
                    {
                        query = query.Where(e => e.EcfType.Code == "34");
                    }
                }

                // El orden se aplica sobre la proyección (fecha de envío ascendente, ver más abajo)
                var totalCount = await query.CountAsync(cancellationToken);

                // Proyectar datos optimizados a tipo anónimo (sin XML para excelente rendimiento)
                var tempProjection = query.Select(e => new
                {
                    Id = e.GuidId,
                    Ncf = e.Ncf,
                    ClientId = e.ClientId,
                    ClientName = e.Client.Name,
                    ClientRnc = e.Client.Rnc,
                    BuyerName = e.CustomerName,
                    BuyerRnc = e.CustomerRnc,
                    Type = e.EcfType.Code == "31" ? "FE" :
                           e.EcfType.Code == "32" ? "FC" :
                           e.EcfType.Code == "33" ? "ND" :
                           e.EcfType.Code == "34" ? "NC" : "FE",
                    Amount = e.Total,
                    Itbis = e.Itbistotal,
                    Status = e.EcfStatus.Name == "Accepted" ? "accepted" :
                             (e.EcfStatus.Name == "Rejected" || e.EcfStatus.Name == "ValidationFailed" || e.EcfStatus.Name == "Error") ? "rejected" :
                             (e.EcfStatus.Name == "SendPending" || e.EcfStatus.Name == "Sending" || e.EcfStatus.Name == "Sent") ? "pending" :
                             e.EcfStatus.Name == "Cancelled" ? "replaced" : "processing",
                    DgiiTrackId = e.EcfTransmissions.OrderByDescending(t => t.SentAtUtc).Select(t => t.TrackId).FirstOrDefault(),
                    SentAtUtc = e.EcfTransmissions.OrderByDescending(t => t.SentAtUtc).Select(t => (DateTime?)t.SentAtUtc).FirstOrDefault(),
                    RegisteredAt = e.RegisteredAt,
                    SignatureDateTime = e.SignatureDateTime,
                    DgiiMessage = e.EcfTransmissions.OrderByDescending(t => t.SentAtUtc).Select(t => t.ResponseMessage).FirstOrDefault(),
                    EcfStatusId = e.EcfStatusId,
                    LastActivityUtc = e.LastUpdateUtc ?? e.RegisteredAt,
                    HasSignedXml = e.EcfXmlDocuments.Any(x => x.XmlSigned != null && x.XmlSigned != ""),
                    HasTrackId = e.EcfTransmissions.Any(t => t.TrackId != ""),
                    // Intento viejo: el eNCF ya se aceptó o tiene un envío más reciente (no se ofrece reenviar).
                    Superseded = _ecfDocumentService.Table.Any(o => o.ClientId == e.ClientId
                                                                    && o.Ncf == e.Ncf
                                                                    && o.EcfDocumentId != e.EcfDocumentId
                                                                    && (o.EcfStatusId == 10 || o.EcfDocumentId > e.EcfDocumentId))
                });

                // Paginación si se especifica
                int page = pageNumber ?? 1;
                int size = pageSize ?? 10;

                // Orden ascendente por la misma fecha que se muestra en "Fecha Envío" (NCF como desempate),
                // para que un comprobante mayor no aparezca antes que uno menor.
                var tempResults = await tempProjection
                    .OrderBy(x => x.SentAtUtc ?? x.RegisteredAt)
                    .ThenBy(x => x.Ncf)
                    .Skip((page - 1) * size)
                    .Take(size)
                    .ToListAsync(cancellationToken);

                // Mapear y formatear fechas en memoria usando ToDrTime() para tener fecha y hora exacta dominicana
                var results = tempResults.Select(x => new EcfDocumentViewDto
                {
                    Id = x.Id,
                    Ncf = x.Ncf,
                    ClientId = x.ClientId,
                    ClientName = x.ClientName,
                    ClientRnc = x.ClientRnc,
                    BuyerName = x.BuyerName,
                    BuyerRnc = x.BuyerRnc,
                    Type = x.Type,
                    Amount = x.Amount,
                    Itbis = x.Itbis,
                    Status = x.Status,
                    DgiiTrackId = x.DgiiTrackId,
                    SentDate = (x.SentAtUtc ?? x.RegisteredAt).ToDrTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    ResponseDate = x.SignatureDateTime.HasValue ? x.SignatureDateTime.Value.ToString("yyyy-MM-dd HH:mm:ss") : null,
                    DgiiMessage = x.DgiiMessage,
                    RequeueAction = x.Superseded
                        ? null
                        : _requeueService
                            .Evaluate(new EcfRequeueSnapshot(x.EcfStatusId, x.HasSignedXml, x.HasTrackId, x.LastActivityUtc))
                            ?.ToString().ToLowerInvariant()
                }).ToList();

                var paginatedResponse = new PaginatedResponseDto<EcfDocumentViewDto>
                {
                    Items = results,
                    TotalCount = totalCount,
                    PageNumber = page,
                    PageSize = size,
                    TotalPages = (int)Math.Ceiling((double)totalCount / size)
                };

                return Ok(paginatedResponse);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error obteniendo listado de facturas: {Message}", ex.Message);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Error interno al recuperar facturas." });
            }
        }

        [HttpGet("guid/{guid}")]
        public async Task<IActionResult> GetByGuid(string guid, CancellationToken cancellationToken = default)
        {
            try
            {
                var query = _ecfDocumentService.Table
                    .Include(e => e.Client)
                    .Include(e => e.EcfStatus)
                    .Include(e => e.EcfType)
                    .Include(e => e.EcfTransmissions)
                    .Include(e => e.EcfXmlDocuments)
                    .Where(e => e.GuidId == guid)
                    .AsQueryable();

                // Filtrado por usuario / propiedad
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(e => e.Client.UserClients.Any(uc => uc.UserId == userId));
                }

                var document = await query.FirstOrDefaultAsync(cancellationToken);
                if (document == null)
                    return NotFound(new { message = "No se encontró la factura o no tiene permisos para verla." });

                var superseded = await _ecfDocumentService.Table.AnyAsync(o => o.ClientId == document.ClientId
                                                                             && o.Ncf == document.Ncf
                                                                             && o.EcfDocumentId != document.EcfDocumentId
                                                                             && (o.EcfStatusId == 10 || o.EcfDocumentId > document.EcfDocumentId),
                                                                        cancellationToken);

                var dto = new EcfDocumentViewDto
                {
                    Id = document.GuidId,
                    Ncf = document.Ncf,
                    ClientId = document.ClientId,
                    ClientName = document.Client.Name,
                    ClientRnc = document.Client.Rnc,
                    BuyerName = document.CustomerName,
                    BuyerRnc = document.CustomerRnc,
                    Type = document.EcfType.Code == "31" ? "FE" :
                           document.EcfType.Code == "32" ? "FC" :
                           document.EcfType.Code == "33" ? "ND" :
                           document.EcfType.Code == "34" ? "NC" : "FE",
                    Amount = document.Total,
                    Itbis = document.Itbistotal,
                    Status = document.EcfStatus.Name == "Accepted" ? "accepted" :
                             (document.EcfStatus.Name == "Rejected" || document.EcfStatus.Name == "ValidationFailed" || document.EcfStatus.Name == "Error") ? "rejected" :
                             (document.EcfStatus.Name == "SendPending" || document.EcfStatus.Name == "Sending" || document.EcfStatus.Name == "Sent") ? "pending" :
                             document.EcfStatus.Name == "Cancelled" ? "replaced" : "processing",
                    DgiiTrackId = document.EcfTransmissions.OrderByDescending(t => t.SentAtUtc).Select(t => t.TrackId).FirstOrDefault(),
                    SentDate = (document.EcfTransmissions.OrderByDescending(t => t.SentAtUtc).Select(t => (DateTime?)t.SentAtUtc).FirstOrDefault() ?? document.RegisteredAt).ToDrTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    ResponseDate = document.SignatureDateTime.HasValue ? document.SignatureDateTime.Value.ToString("yyyy-MM-dd HH:mm:ss") : null,
                    Xml = document.EcfXmlDocuments.Select(x => !string.IsNullOrEmpty(x.XmlSigned) ? x.XmlSigned : x.XmlUnsigned).FirstOrDefault(),
                    DgiiMessage = document.EcfTransmissions.OrderByDescending(t => t.SentAtUtc).Select(t => t.ResponseMessage).FirstOrDefault(),
                    RequeueAction = superseded ? null : _requeueService
                        .Evaluate(new EcfRequeueSnapshot(
                            document.EcfStatusId,
                            document.EcfXmlDocuments.Any(x => !string.IsNullOrEmpty(x.XmlSigned)),
                            document.EcfTransmissions.Any(t => !string.IsNullOrEmpty(t.TrackId)),
                            document.LastUpdateUtc ?? document.RegisteredAt))
                        ?.ToString().ToLowerInvariant(),
                    CanCorrectSequenceExpiration = EcfExpirationCorrectionPolicy.CanCorrect(
                        document.EcfStatusId,
                        int.TryParse(document.EcfType.Code, out var ecfTypeCode) ? ecfTypeCode : 0,
                        document.EcfXmlDocuments.Any(x => !string.IsNullOrEmpty(x.XmlUnsigned)),
                        superseded),
                    SequenceExpirationDate = document.SequenceExpirationDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                };

                // QR de consulta DGII: misma lógica que la consulta de e-CF por API (EcfLookupLogic),
                // solo para comprobantes aceptados / aceptados condicional / en proceso con XML firmado.
                var lastTransmission = document.EcfTransmissions.OrderByDescending(t => t.SentAtUtc).FirstOrDefault();
                var lookupState = EcfLookupLogic.ResolveState(document.EcfStatusId, lastTransmission?.ResponsePayload);
                var signedXml = document.EcfXmlDocuments
                    .Where(x => !string.IsNullOrEmpty(x.XmlSigned))
                    .OrderByDescending(x => x.EcfXmlDocumentId)
                    .Select(x => x.XmlSigned)
                    .FirstOrDefault();
                if (EcfLookupLogic.IsUsable(lookupState) && !string.IsNullOrEmpty(signedXml))
                {
                    var qr = EcfLookupLogic.BuildResponse(
                        new EcfLookupSource(
                            document.EcfDocumentId,
                            document.Ncf,
                            document.Total,
                            document.IssueDateUtc,
                            document.SignatureDateTime,
                            document.Client.Rnc,
                            document.CustomerRnc ?? string.Empty,
                            dto.DgiiTrackId,
                            signedXml),
                        lookupState,
                        attempts: 0,
                        EcfLookupLogic.ResolveEnvironment(_configuration["EcfXmlValidation:TargetDgiiEnvironment"]));
                    dto.QrUrl = qr.QrUrl;
                    dto.SecurityCode = qr.SecurityCode;
                    dto.SignatureDate = qr.SignatureDate;
                }

                return Ok(dto);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error obteniendo factura por GUID {Guid}: {Message}", guid, ex.Message);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Error interno al recuperar factura." });
            }
        }

        /// <summary>
        /// Descarga el XML firmado de un comprobante (cualquier estado). 404 si no existe, no es del
        /// usuario o no tiene XML firmado.
        /// </summary>
        [HttpGet("guid/{guid}/signed-xml")]
        public async Task<IActionResult> DownloadSignedXml(string guid, CancellationToken cancellationToken = default)
        {
            try
            {
                var query = _ecfDocumentService.Table
                    .AsNoTracking()
                    .Where(e => e.GuidId == guid && !e.IsDeleted);

                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    query = query.Where(e => e.Client.UserClients.Any(uc => uc.UserId == userId));
                }

                var documentId = await query
                    .Select(e => (int?)e.EcfDocumentId)
                    .FirstOrDefaultAsync(cancellationToken);

                if (documentId is null)
                {
                    return NotFound(new { message = "No se encontró la factura o no tiene permisos para verla." });
                }

                return SignedXmlResult(await _signedXmlExport.GetForDocumentAsync(documentId.Value, cancellationToken));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error descargando el XML firmado de {Guid}", guid);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Error interno al descargar el XML firmado." });
            }
        }

        /// <summary>
        /// Descarga los XML firmados del cliente en un rango de fechas (días de RD, inclusivos):
        /// un XML si hay uno, un ZIP si hay varios. El cliente es obligatorio.
        /// </summary>
        [HttpGet("signed-xml")]
        public async Task<IActionResult> DownloadSignedXmlRange(
            [FromQuery] int? clientId,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            CancellationToken cancellationToken = default)
        {
            if (clientId is null or <= 0 || fromDate is null || toDate is null)
            {
                return BadRequest(new { message = "Indique el cliente y el rango de fechas (fromDate y toDate)." });
            }

            if (toDate.Value.Date < fromDate.Value.Date)
            {
                return BadRequest(new { message = "La fecha final no puede ser anterior a la inicial." });
            }

            try
            {
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    var owns = await _clientService.Table
                        .AsNoTracking()
                        .AnyAsync(c => c.ClientId == clientId.Value && c.UserClients.Any(uc => uc.UserId == userId), cancellationToken);

                    if (!owns)
                    {
                        return NotFound(new { message = "No se encontró el cliente o no tiene permisos para verlo." });
                    }
                }

                return SignedXmlResult(await _signedXmlExport.GetRangeAsync(clientId.Value, fromDate.Value, toDate.Value, cancellationToken));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error descargando los XML firmados del cliente {ClientId}", clientId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Error interno al descargar los XML firmados." });
            }
        }

        /// <summary>
        /// Genera y descarga el reporte Excel DGII (exentos y gravados) con todos los comprobantes
        /// aceptados (incluyendo Aceptado Condicional) en el rango de fechas (días de RD, inclusivos).
        /// </summary>
        [HttpGet("dgii-report-excel")]
        public async Task<IActionResult> DownloadDgiiReportExcel(
            [FromQuery] int? clientId,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            CancellationToken cancellationToken = default)
        {
            if (clientId is null or <= 0 || fromDate is null || toDate is null)
            {
                return BadRequest(new { message = "Indique el cliente y el rango de fechas (fromDate y toDate)." });
            }

            if (toDate.Value.Date < fromDate.Value.Date)
            {
                return BadRequest(new { message = "La fecha final no puede ser anterior a la inicial." });
            }

            try
            {
                if (!IsSA)
                {
                    var userId = CurrentUserId;
                    var owns = await _clientService.Table
                        .AsNoTracking()
                        .AnyAsync(c => c.ClientId == clientId.Value && c.UserClients.Any(uc => uc.UserId == userId), cancellationToken);

                    if (!owns)
                    {
                        return NotFound(new { message = "No se encontró el cliente o no tiene permisos para verlo." });
                    }
                }

                return SignedXmlResult(await _dgiiExcelReport.GetRangeExcelAsync(clientId.Value, fromDate.Value, toDate.Value, cancellationToken));






            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generando el reporte Excel DGII para el cliente {ClientId}", clientId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Error interno al generar el reporte Excel." });
            }
        }

        private IActionResult SignedXmlResult(SignedXmlExportResult result)
        {
            switch (result.Kind)
            {
                case SignedXmlExportKind.Ok:
                    Response.Headers["X-Ecf-Count"] = result.File!.Count.ToString(CultureInfo.InvariantCulture);
                    return File(result.File.Content, result.File.ContentType, result.File.FileName);

                case SignedXmlExportKind.TooMany:
                    return BadRequest(new { tooMany = true, total = result.Total, message = result.Message });

                default:
                    return NotFound(new { message = result.Message });
            }
        }

        /// <summary>
        /// Re-encola un comprobante atascado: lo reenvía a la DGII o vuelve a consultar su estado,
        /// según lo que corresponda. Un SA puede sobre cualquier cliente; el resto, solo sobre los suyos.
        /// </summary>
        [HttpPost("guid/{guid}/requeue")]
        public async Task<IActionResult> Requeue(string guid, CancellationToken cancellationToken = default)
        {
            try
            {
                var userName = User.Identity?.Name ?? CurrentUserId ?? "usuario";
                var result = await _requeueService.RequeueAsync(guid, CurrentUserId, IsSA, userName, cancellationToken);

                return result.Outcome switch
                {
                    EcfRequeueOutcome.Ok => Ok(new { action = result.Action!.Value.ToString().ToLowerInvariant(), message = result.Message }),
                    EcfRequeueOutcome.NotFound => NotFound(new { message = result.Message }),
                    _ => Conflict(new { message = result.Message })
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error re-encolando la factura {Guid}: {Message}", guid, ex.Message);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Error interno al re-encolar la factura." });
            }
        }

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

        /// <summary>
        /// Reenvía a la DGII todos los comprobantes rechazados por fallo de conexión (timeout,
        /// "Connection reset by peer"), por si el job recurrente no los logró enviar. Uno por eNCF y
        /// nunca si ese eNCF ya fue aceptado. Un SA sobre todos (o el cliente indicado); el resto,
        /// sobre sus clientes.
        /// </summary>
        [HttpPost("requeue-transport-failures")]
        public async Task<IActionResult> RequeueTransportFailures([FromQuery] int? clientId, CancellationToken cancellationToken = default)
        {
            try
            {
                var userName = User.Identity?.Name ?? CurrentUserId ?? "usuario";
                var result = await _requeueService.RequeueTransportFailuresAsync(clientId, CurrentUserId, IsSA, userName, cancellationToken);
                return Ok(new
                {
                    requeued = result.Requeued,
                    ncfs = result.Ncfs,
                    message = result.Message,
                    superseded = result.Superseded,
                    skipped = result.Skipped ?? []
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reenviando los fallos de conexión: {Message}", ex.Message);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Error interno al reenviar los comprobantes." });
            }
        }

        [HttpGet("stats")]
        public async Task<IActionResult> GetStats(
            [FromQuery] int? clientId,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var query = _ecfDocumentService.Table
                    .AsNoTracking()
                    .AsQueryable();

                query = ApplyCommonFilters(query, clientId, fromDate, toDate);

                var statsList = await query
                    .Select(e => e.EcfStatus.Name)
                    .ToListAsync(cancellationToken);

                var aceptadas = statsList.Count(name => name == "Accepted");
                var rechazadas = statsList.Count(name => name == "Rejected" || name == "ValidationFailed" || name == "Error");
                var pendientes = statsList.Count(name => name == "SendPending" || name == "Sending" || name == "Sent");
                var procesando = statsList.Count(name => name != "Accepted" &&
                                                        name != "Rejected" &&
                                                        name != "ValidationFailed" &&
                                                        name != "Error" &&
                                                        name != "SendPending" &&
                                                        name != "Sending" &&
                                                        name != "Sent" &&
                                                        name != "Cancelled");
                var reemplazadas = statsList.Count(name => name == "Cancelled");

                var dto = new EcfDocumentStatsDto
                {
                    Aceptadas = aceptadas,
                    Pendientes = pendientes,
                    Procesando = procesando,
                    Reemplazadas = reemplazadas,
                    Rechazadas = rechazadas
                };

                return Ok(dto);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error obteniendo estadísticas de facturas: {Message}", ex.Message);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Error interno al recuperar estadísticas." });
            }
        }
    }
}
