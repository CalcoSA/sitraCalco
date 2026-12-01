using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Authorization;
using Inventory.Application.Interfaces;
using Inventory.Domain.Responses;
using Inventory.Api.Extensions;
using Inventory.Domain.Helpers;
using Microsoft.AspNetCore.Mvc;
using Inventory.Domain.Dtos;

namespace Inventory.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class InventoryController : ControllerBase
    {
        private readonly IInventoryApplication _inventoryApplication;
        private readonly ILogger<InventoryController> _logger;

        public InventoryController(IInventoryApplication inventoryApplication,
            ILogger<InventoryController> logger)
        {
            _inventoryApplication = inventoryApplication;
            _logger = logger;
        }

        /// <summary>
        /// Guarda definitivamente la colección de productos correspondiente a un conteo.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> Create(
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CreateInventoryDto? request)
        {
            try
            {
                var validationError = InventoryRequestValidation.Validate(request);
                if (validationError is not null)
                    return Error(400, validationError);

                var userLogin = User.GetUserLogin();
                if (string.IsNullOrWhiteSpace(userLogin))
                    return Error(403, "El token no contiene un userLogin válido.");

                var role = User.GetRoleName();
                if (string.IsNullOrWhiteSpace(role))
                    return Error(403, "El token no contiene un nameRole válido.");

                var result = await _inventoryApplication.Create(request!, userLogin, role, User.GetSolutionCenterCode());
                return result.Status switch
                {
                    InventorySaveStatus.Success => Ok(new ResponseApi
                    {
                        IsSuccess = true,
                        Message = "Inventario guardado correctamente.",
                        Result = result.Data!
                    }),
                    InventorySaveStatus.InvalidRequest or InventorySaveStatus.InvalidExecution or InventorySaveStatus.Duplicate =>
                        Error(400, result.Message ?? "No se pudo guardar el inventario."),
                    InventorySaveStatus.Forbidden =>
                        Error(403, result.Message ?? "No se pudo guardar el inventario."),
                    InventorySaveStatus.InvalidContext =>
                        Error(404, result.Message ?? "No se pudo guardar el inventario."),
                    _ => throw new InvalidOperationException("Resultado de guardado de inventario no reconocido.")
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error al guardar el inventario. Centro {SolutionCenterId}, configuración {InventoryConfigurationId}, sección {SectionId}, conteo {CountNumber}, ejecución {InventoryExecutionId}.",
                    request?.SolutionCenterId,
                    request?.InventoryConfigurationId,
                    request?.SectionId,
                    request?.CountNumber,
                    request?.InventoryExecutionId);

                return Error(500, "Ocurrió un error al guardar el inventario.");
            }
        }

        /// <summary>
        /// Consulta los conteos guardados de una ejecución, con filtro opcional de conteo.
        /// </summary>
        [HttpGet("{inventoryExecutionId}/counts")]
        public async Task<IActionResult> GetCounts(string inventoryExecutionId, [FromQuery] int? countNumber = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(inventoryExecutionId) || !Guid.TryParse(inventoryExecutionId.Trim(), out var executionId))
                    return Error(400, "El identificador de ejecución debe tener formato GUID.");

                if (countNumber.HasValue && countNumber.Value is < 1 or > 3)
                    return Error(400, "El número de conteo debe ser 1, 2 o 3.");

                var role = User.GetRoleName();
                var solutionCenterCode = User.GetSolutionCenterCode();

                if (string.IsNullOrWhiteSpace(role))
                    return Error(403, "El token no contiene un nameRole válido.");

                var result = await _inventoryApplication.GetCounts(executionId.ToString(), countNumber, role, solutionCenterCode);

                if (result.Status == InventoryCountsStatus.Success)
                {
                    var hasRecords = result.Data!.SavedCountNumbers.Count > 0;

                    return Ok(new ResponseApi
                    {
                        IsSuccess = hasRecords,
                        Message = hasRecords ? "Conteos de inventario obtenidos correctamente." : "No se encontraron registros para el conteo solicitado.",
                        Result = result.Data
                    });
                }

                return result.Status switch
                {
                    InventoryCountsStatus.InvalidRequest =>
                        Error(400, result.Message ?? "No se pudieron consultar los conteos del inventario."),
                    InventoryCountsStatus.Forbidden =>
                        Error(403, result.Message ?? "No se pudieron consultar los conteos del inventario."),
                    InventoryCountsStatus.NotFound =>
                        Error(404, result.Message ?? "No se pudieron consultar los conteos del inventario."),
                    _ => throw new InvalidOperationException("Resultado de consulta de conteos no reconocido.")
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al consultar los conteos de la ejecución {InventoryExecutionId}. Conteo {CountNumber}.", inventoryExecutionId, countNumber);
                return Error(500, "Error al consultar los conteos del inventario.");
            }
        }

        /// <summary>
        /// Busca la ejecución de inventario iniciada en el día actual
        /// para el centro, configuración y sección seleccionados.
        /// </summary>
        [HttpGet("today-execution")]
        public async Task<IActionResult> GetTodayExecution([FromQuery] long solutionCenterId, [FromQuery] long inventoryConfigurationId, [FromQuery] long sectionId)
        {
            try
            {
                var role = User.GetRoleName();

                if (string.IsNullOrWhiteSpace(role))
                    return Error(403, "El token no contiene un nameRole válido.");

                var solutionCenterCode = User.GetSolutionCenterCode();
                var result = await _inventoryApplication.GetTodayExecution(solutionCenterId, inventoryConfigurationId, sectionId, role, solutionCenterCode);

                return result.Status switch
                {
                    InventoryCountsStatus.Success => Ok(new ResponseApi
                    {
                        IsSuccess = true,
                        Message = result.ExecutionId is null ? "No existen conteos guardados para el día actual." : "Ejecución de inventario encontrada.",
                        Result = new
                        {
                            inventoryExecutionId = result.ExecutionId
                        }
                    }),

                    InventoryCountsStatus.InvalidRequest =>
                        Error(400, result.Message ?? "Parámetros inválidos."),

                    InventoryCountsStatus.Forbidden =>
                        Error(403, result.Message ?? "Acceso no autorizado."),

                    InventoryCountsStatus.NotFound =>
                        Error(404, result.Message ?? "Contexto no encontrado."),

                    _ => throw new InvalidOperationException(
                        "Resultado de consulta no reconocido.")
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al buscar la ejecución del día. Centro {Center}, Inventario {Configuration}, Sección {Section}.", solutionCenterId, inventoryConfigurationId, sectionId);
                return Error(500, "Error al consultar la ejecución del día.");
            }
        }

        [HttpGet("history")]
        public async Task<IActionResult> GetHistory([FromQuery(Name = "from")] DateOnly? fromDate, [FromQuery(Name = "to")] DateOnly? toDate, [FromQuery] long solutionCenterId, [FromQuery] long inventoryConfigurationId, [FromQuery] long? sectionId = null)
        {
            try
            {
                var role = User.GetRoleName();

                if (string.IsNullOrWhiteSpace(role))
                    return Error(403, "El token no contiene un nameRole válido.");

                var result = await _inventoryApplication.GetHistory(fromDate, toDate, solutionCenterId, inventoryConfigurationId, sectionId, role);

                if (result.Status == InventoryCountsStatus.Success)
                {
                    var history = result.Data!;

                    return Ok(new ResponseApi
                    {
                        IsSuccess = history.Count > 0,
                        Message = history.Count > 0 ? "Historial de inventario consultado correctamente." : "No se encontraron registros de inventario para los filtros solicitados.",
                        Result = history
                    });
                }

                return result.Status switch
                {
                    InventoryCountsStatus.InvalidRequest =>
                        Error(400, result.Message ?? "Los parámetros de consulta no son válidos."),

                    InventoryCountsStatus.Forbidden =>
                        Error(403, result.Message ?? "No tiene permisos para consultar el historial de inventario."),

                    InventoryCountsStatus.NotFound =>
                        Error(404, result.Message ?? "No se encontraron los recursos solicitados."),

                    _ => throw new InvalidOperationException(
                        "Resultado de consulta de historial no reconocido.")
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al consultar historial de inventario. Desde {From}, hasta {To}, centro {SolutionCenterId}, configuración {InventoryConfigurationId}, sección {SectionId}.", fromDate, toDate, solutionCenterId, inventoryConfigurationId, sectionId);
                return Error(500, "Ocurrió un error al consultar el historial de inventario.");
            }
        }

        [HttpPatch("{inventoryId:long}/observations")]
        public async Task<IActionResult> UpdateObservations(long inventoryId, [FromBody] UpdateInventoryDto? request)
        {
            try
            {
                if (inventoryId <= 0)
                    return Error(400, "El identificador del inventario debe ser mayor a cero.");

                if (request is null || string.IsNullOrWhiteSpace(request.Observations) || request.Observations.Trim().Length > 1000)
                {
                    return Error(400, "Las observaciones son obligatorias y no pueden superar 1000 caracteres.");
                }

                var userLogin = User.GetUserLogin();

                if (string.IsNullOrWhiteSpace(userLogin))
                    return Error(403, "El token no contiene un userLogin válido.");

                var role = User.GetRoleName();

                if (string.IsNullOrWhiteSpace(role))
                    return Error(403, "El token no contiene un nameRole válido.");

                var result = await _inventoryApplication.UpdateObservations(inventoryId, request.Observations, userLogin, role, User.GetSolutionCenterCode(), request.Append);

                return result.Status switch
                {
                    InventoryCountsStatus.Success => Ok(new ResponseApi
                    {
                        IsSuccess = true,
                        Message = request.Append
                            ? "Observación agregada correctamente."
                            : "Observaciones sobrescritas correctamente.",
                        Result = new
                        {
                            InventoryId = inventoryId,
                            SubmittedObservations = request.Observations.Trim(),
                            Append = request.Append
                        }
                    }),

                    InventoryCountsStatus.InvalidRequest =>
                        Error(400, result.Message ?? "La solicitud no es válida."),

                    InventoryCountsStatus.Forbidden =>
                        Error(403, result.Message ?? "No tiene permisos para actualizar las observaciones."),

                    InventoryCountsStatus.NotFound =>
                        Error(404, result.Message ?? "El registro de inventario no existe."),

                    _ => throw new InvalidOperationException(
                        "Resultado de actualización de observaciones no reconocido.")
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al actualizar observaciones del inventario {InventoryId}.", inventoryId);
                return Error(500, "Ocurrió un error al actualizar las observaciones del inventario.");
            }
        }

        private ObjectResult Error(int statusCode, string message)
        {
            return StatusCode(statusCode, new ResponseApi
            {
                IsSuccess = false,
                Message = message,
                Result = new { }
            });
        }
    }
}