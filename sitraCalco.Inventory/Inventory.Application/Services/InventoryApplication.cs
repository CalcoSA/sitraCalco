using Inventory.Application.Interfaces;
using Inventory.Application.Constants;
using Inventory.Domain.Interfaces;
using Inventory.Domain.Helpers;
using Inventory.Domain.Models;
using Inventory.Domain.Dtos;

namespace Inventory.Application.Services
{
    public class InventoryApplication : IInventoryApplication
    {
        private readonly IInventoryRepository _inventoryRepository;
        private readonly IInventoryConfigurationApplication _configurationApplication;
        private readonly IPermissionApplication _permissionApplication;
        private readonly ILogApplication _logApplication;

        public InventoryApplication(
            IInventoryRepository inventoryRepository,
            IInventoryConfigurationApplication configurationApplication,
            IPermissionApplication permissionApplication,
            ILogApplication logApplication)
        {
            _inventoryRepository = inventoryRepository;
            _configurationApplication = configurationApplication;
            _permissionApplication = permissionApplication;
            _logApplication = logApplication;
        }

        public async Task<InventoryCountsResultDto> GetCounts(string inventoryExecutionId, int? countNumber, string role, string? solutionCenterCode)
        {
            if (string.IsNullOrWhiteSpace(inventoryExecutionId) || !Guid.TryParse(inventoryExecutionId.Trim(), out var executionGuid))
            {
                return CountsFailure(InventoryCountsStatus.InvalidRequest, "El identificador de ejecución debe tener formato GUID.");
            }

            if (countNumber.HasValue && countNumber.Value is < 1 or > 3)
            {
                return CountsFailure(InventoryCountsStatus.InvalidRequest, "El número de conteo debe ser 1, 2 o 3.");
            }

            if (string.IsNullOrWhiteSpace(role))
            {
                return CountsFailure(InventoryCountsStatus.Forbidden, "El token no contiene un nameRole válido.");
            }

            var canViewFullDetail = await _permissionApplication.HasPermission(PermissionKeys.ViewFullInventoryDetail, role);
            var canViewLimitedDetail = await _permissionApplication.HasPermission(PermissionKeys.ViewLimitedInventoryDetail, role);

            if (!canViewFullDetail && !canViewLimitedDetail)
            {
                return CountsFailure(InventoryCountsStatus.Forbidden, "El rol no tiene permisos para consultar inventarios.");
            }

            var canViewAll = await _permissionApplication.HasPermission(PermissionKeys.ViewAllSolutionCenters, role);
            var canViewWarehouses = await _permissionApplication.HasPermission(PermissionKeys.ViewWarehousesOnly, role);
            var canViewAssigned = await _permissionApplication.HasPermission(PermissionKeys.ViewAssignedPointOfSales, role);
            var executionId = executionGuid.ToString();
            var data = await _inventoryRepository.GetCountsContext(executionId);

            if (data is null)
            {
                return CountsFailure(InventoryCountsStatus.NotFound, "La ejecución de inventario no existe.");
            }

            const long warehouseTypeId = 1;
            const long pointOfSaleTypeId = 2;

            if (data.SolutionCenterTypeId != warehouseTypeId && data.SolutionCenterTypeId != pointOfSaleTypeId)
            {
                throw new InvalidOperationException($"La ejecución {executionId} contiene un tipo de centro no reconocido.");
            }

            var isPdv = string.Equals(role, "PDV", StringComparison.OrdinalIgnoreCase);

            if (isPdv)
            {
                if (!canViewAssigned || string.IsNullOrWhiteSpace(solutionCenterCode) || data.SolutionCenterTypeId != pointOfSaleTypeId || !string.Equals(data.SolutionCenterCode, solutionCenterCode.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return CountsFailure(InventoryCountsStatus.Forbidden, "No tiene permisos para consultar este punto de venta.");
                }
            }
            else if (!canViewAll && !(canViewWarehouses && data.SolutionCenterTypeId == warehouseTypeId))
            {
                return CountsFailure(InventoryCountsStatus.Forbidden, "No tiene permisos para consultar este centro de solución.");
            }

            var isWarehouse = data.SolutionCenterTypeId == warehouseTypeId;

            data.CountMode = isWarehouse ? "SINGLE" : "OPEN_CLOSED";
            data.SavedCountNumbers = await _inventoryRepository.GetSavedCountNumbers(executionId);
            data.NextCountNumber = Enumerable.Range(1, 3).Where(number => !data.SavedCountNumbers.Contains(number)).Select(number => (int?)number).FirstOrDefault();
            data.CanViewFullDetail = canViewFullDetail;

            if (canViewFullDetail)
            {
                data.Items = await _inventoryRepository.GetCounts(executionId, countNumber);

                foreach (var item in data.Items)
                {
                    foreach (var count in item.Counts)
                    {
                        if (isWarehouse)
                        {
                            count.Open = null;
                            count.Closed = null;
                        }
                        else
                        {
                            count.Value = null;
                        }
                    }
                }
            }
            else
            {
                data.Items = new List<InventoryProductCountsDto>();
            }

            return new InventoryCountsResultDto
            {
                Status = InventoryCountsStatus.Success,
                Data = data
            };
        }

        private static InventoryCountsResultDto CountsFailure(InventoryCountsStatus status, string message)
        {
            return new InventoryCountsResultDto { Status = status, Message = message };
        }

        public async Task<CreateInventoryResultDto> Create(CreateInventoryDto request, string userLogin, string role, string? solutionCenterCode)
        {
            var validationError = InventoryRequestValidation.Validate(request);
            if (validationError is not null)
                return Failure(InventorySaveStatus.InvalidRequest, validationError);
            if (string.IsNullOrWhiteSpace(userLogin))
                return Failure(InventorySaveStatus.Forbidden, "El token no contiene un userLogin válido.");
            if (string.IsNullOrWhiteSpace(role))
                return Failure(InventorySaveStatus.Forbidden, "El token no contiene un nameRole válido.");

            var isExistingExecution = !string.IsNullOrWhiteSpace(request.InventoryExecutionId);
            var executionGuid = Guid.Empty;
            if (isExistingExecution && !Guid.TryParse(request.InventoryExecutionId!.Trim(), out executionGuid))
                return Failure(InventorySaveStatus.InvalidExecution, "El identificador de ejecución debe tener formato GUID.");

            // Reutiliza visibilidad, centro activo, fechas/día y asignaciones activas de configuración/secciones.
            var availability = await _configurationApplication.GetAvailableInventorySections(
                request.SolutionCenterId, request.InventoryConfigurationId, role, solutionCenterCode);
            if (!availability.IsValidRole)
                return Failure(InventorySaveStatus.Forbidden, "El rol del token no tiene permisos para esta consulta.");
            if (!availability.IsAllowed)
                return Failure(InventorySaveStatus.Forbidden, "El rol no tiene permisos para consultar este centro.");

            var canViewFullDetail = await _permissionApplication.HasPermission(PermissionKeys.ViewFullInventoryDetail, role);
            var canViewLimitedDetail = !canViewFullDetail &&
                await _permissionApplication.HasPermission(PermissionKeys.ViewLimitedInventoryDetail, role);
            if (!canViewFullDetail && !canViewLimitedDetail)
                return Failure(InventorySaveStatus.Forbidden, "El rol no tiene permisos para consultar el detalle del inventario.");

            if (!availability.SolutionCenterExists)
                return Failure(InventorySaveStatus.InvalidContext, "La bodega o punto de venta no existe.");
            if (!availability.ConfigurationExists)
                return Failure(InventorySaveStatus.InvalidContext, "La configuración de inventario no existe.");
            if (!availability.IsAvailable)
                return Failure(InventorySaveStatus.InvalidContext, "La configuración de inventario no está disponible para este centro.");
            if (!availability.Data.Any(section => section.SectionId == request.SectionId))
                return Failure(InventorySaveStatus.InvalidContext, "La sección no está disponible para esta configuración y centro.");

            var context = await _inventoryRepository.GetContext(
                request.SolutionCenterId, request.InventoryConfigurationId, request.SectionId);
            if (context is null || !context.SolutionCenter.is_active || !context.Section.is_active)
                return Failure(InventorySaveStatus.InvalidContext, "El contexto del inventario ya no está disponible.");

            // Convención de tipos utilizada actualmente en InventoryConfigurationApplication/Repository.
            const long warehouseTypeId = 1;
            const long pointOfSaleTypeId = 2;
            var typeId = context.SolutionCenter.solution_center_type_id;
            if (typeId != warehouseTypeId && typeId != pointOfSaleTypeId)
                return Failure(InventorySaveStatus.InvalidContext, "El tipo de centro no permite este formato de inventario.");

            var items = request.Items!.Select(item => item!).ToList();
            if (typeId == warehouseTypeId && items.Any(item => item.Open.HasValue || item.Closed.HasValue))
                return Failure(InventorySaveStatus.InvalidRequest, "Un inventario de bodega no puede contener open ni closed.");
            if (typeId == pointOfSaleTypeId && items.Any(item => item.CountValue.HasValue))
                return Failure(InventorySaveStatus.InvalidRequest, "Un inventario de punto de venta no puede contener countValue.");

            // Rechazar valores no representables en la tabla, sin redondearlos ni recalcularlos.
            if (items.Any(item =>
                !FitsDecimal(item.CountValue) ||
                !FitsDecimal(item.Open) ||
                !FitsDecimal(item.Closed) ||
                !FitsDecimal(item.MultiplicationValue) ||
                !FitsDecimal(item.SiesaStock)))
            {
                return Failure(InventorySaveStatus.InvalidRequest, "Los valores numéricos deben caber en DECIMAL(18,4), sin más de cuatro decimales.");
            }

            var executionId = isExistingExecution ? executionGuid.ToString() : Guid.NewGuid().ToString();
            if (isExistingExecution)
            {
                var executionContexts = (await _inventoryRepository.GetExecutionContexts(executionId)).ToList();
                if (executionContexts.Count == 0)
                    return Failure(InventorySaveStatus.InvalidExecution, "La ejecución de inventario indicada no existe.");
                if (executionContexts.Any(existing => existing.SolutionCenterId != request.SolutionCenterId ||
                    existing.InventoryConfigurationId != request.InventoryConfigurationId || existing.SectionId != request.SectionId))
                    return Failure(InventorySaveStatus.InvalidExecution, "La ejecución de inventario pertenece a otro centro, configuración o sección.");
                if (request.CountNumber == 1 && executionContexts.Any(existing => existing.CountNumber == 1))
                    return Failure(InventorySaveStatus.Duplicate, "El Conteo 1 ya fue guardado para esta ejecución.");
            }

            var productIds = items.Select(item => item.ProductId).Distinct().ToList();
            var products = (await _inventoryRepository.GetProducts(
                request.SolutionCenterId, request.SectionId, productIds)).ToDictionary(product => product.product_id);
            if (productIds.Any(productId => !products.ContainsKey(productId)))
                return Failure(InventorySaveStatus.InvalidRequest, "Uno o más productos no existen o no pertenecen al centro y sección seleccionados.");

            if (items.GroupBy(item => new
                {
                    item.ProductId,
                    UnitOfMeasure = products[item.ProductId].unit_of_measure
                }).Any(group => group.Count() > 1))
                return Failure(InventorySaveStatus.Duplicate, "La petición contiene productos duplicados para el mismo conteo y unidad de medida.");

            var records = items.Select(item =>
            {
                var product = products[item.ProductId];
                return new InventoryRecord
                {
                    inventory_execution_id = executionId,
                    solution_center_id = context.SolutionCenter.solution_center_id,
                    solution_center_type_id = typeId,
                    solution_center_code = context.SolutionCenter.solution_center_code,
                    solution_center_name = context.SolutionCenter.solution_center_name,
                    inventory_configuration_id = context.Configuration.inventory_configuration_id,
                    inventory_configuration_name = context.Configuration.inventory_configuration_name,
                    section_id = context.Section.section_id,
                    section_name = context.Section.section_name,
                    product_id = product.product_id,
                    reference = product.reference,
                    product_name = product.product_name,
                    unit_of_measure = product.unit_of_measure,
                    plan_id = product.plan_id,
                    count_number = (byte)request.CountNumber,
                    count_value = typeId == warehouseTypeId ? item.CountValue : null,
                    open = typeId == pointOfSaleTypeId ? item.Open : null,
                    closed = typeId == pointOfSaleTypeId ? item.Closed : null,
                    multiplication_value = item.MultiplicationValue,
                    siesa_stock = item.SiesaStock,
                    observations = null,
                    entered_by = request.EnteredBy!.Trim()
                    // created_at queda a cargo del default de MySQL ya mapeado.
                };
            }).ToList();    

            const string duplicateMessage = "El conteo contiene registros ya guardados para esta ejecución.";
            if (await _inventoryRepository.HasDuplicates(records))
                return Failure(InventorySaveStatus.Duplicate, duplicateMessage);
            if (!await _inventoryRepository.Save(records, isExistingExecution))
                return Failure(InventorySaveStatus.Duplicate, duplicateMessage);

            var auditSuffix = $" Ejecución: {executionId}. Registros: {records.Count}.";
            var auditDescription = $"Se guardó el conteo {request.CountNumber} del inventario {context.Configuration.inventory_configuration_name} " +
                $"para el centro {context.SolutionCenter.solution_center_name}, sección {context.Section.section_name}.";
            // El log actual admite 500 caracteres; conservar siempre ejecución y cantidad.
            if (auditDescription.Length + auditSuffix.Length > 500)
                auditDescription = auditDescription[..(500 - auditSuffix.Length - 3)] + "...";

            // El repositorio ya confirmó la colección. Mantener el flujo existente de ILogApplication.
            try
            {
                var logId = await _logApplication.CreateLog(new CreateLogDto
                {
                    Action = "Crear",
                    Module = "Inventarios",
                    Description = auditDescription + auditSuffix,
                    UserName = userLogin.Trim()
                });
                if (logId <= 0)
                    throw new InvalidOperationException("No se pudo registrar la auditoría del inventario.");
            }
            catch (Exception ex)
            {
                // El Controller registra esta excepción sin exponer detalles internos al cliente.
                throw new InvalidOperationException(
                    $"El inventario ya fue guardado, pero falló la auditoría. Ejecución: {executionId}. Conteo: {request.CountNumber}. Registros: {records.Count}.", ex);
            }

            return new CreateInventoryResultDto
            {
                Status = InventorySaveStatus.Success,
                Data = new InventorySaveDto
                {
                    InventoryExecutionId = executionId,
                    CountNumber = request.CountNumber,
                    SavedItems = records.Count
                }
            };
        }

        private static bool FitsDecimal(decimal? value)
        {
            const decimal maximum = 99999999999999.9999m;
            return !value.HasValue || (value.Value >= -maximum && value.Value <= maximum &&
                decimal.Round(value.Value, 4) == value.Value);
        }

        private static CreateInventoryResultDto Failure(InventorySaveStatus status, string message)
        {
            return new CreateInventoryResultDto { Status = status, Message = message };
        }

        public async Task<(InventoryCountsStatus Status, string? ExecutionId, string? Message)> GetTodayExecution(long solutionCenterId, long inventoryConfigurationId, long sectionId, string role, string? solutionCenterCode)
        {
            if (solutionCenterId <= 0 || inventoryConfigurationId <= 0 || sectionId <= 0)
            {
                return (InventoryCountsStatus.InvalidRequest, null, "Los identificadores de centro, inventario y sección deben ser mayores a cero.");
            }

            if (string.IsNullOrWhiteSpace(role))
            {
                return (InventoryCountsStatus.Forbidden, null, "El token no contiene un rol válido.");
            }

            var canViewFullDetail = await _permissionApplication.HasPermission(PermissionKeys.ViewFullInventoryDetail, role);
            var canViewLimitedDetail = await _permissionApplication.HasPermission(PermissionKeys.ViewLimitedInventoryDetail, role);

            if (!canViewFullDetail && !canViewLimitedDetail)
            {
                return (InventoryCountsStatus.Forbidden, null, "El rol no tiene permisos para consultar inventarios.");
            }

            var context = await _inventoryRepository.GetContext(solutionCenterId, inventoryConfigurationId, sectionId);

            if (context is null)
            {
                return (InventoryCountsStatus.NotFound, null, "No se encontró el centro, inventario o sección.");
            }

            var center = context.SolutionCenter;
            var centerTypeId = center.solution_center_type_id;

            const long warehouseTypeId = 1;
            const long pointOfSaleTypeId = 2;

            var canViewAll = await _permissionApplication.HasPermission(PermissionKeys.ViewAllSolutionCenters, role);
            var canViewWarehouses = await _permissionApplication.HasPermission(PermissionKeys.ViewWarehousesOnly, role);
            var canViewAssigned = await _permissionApplication.HasPermission(PermissionKeys.ViewAssignedPointOfSales, role);
            var isPdv = string.Equals(role, "PDV", StringComparison.OrdinalIgnoreCase);

            if (isPdv)
            {
                if (!canViewAssigned || centerTypeId != pointOfSaleTypeId || string.IsNullOrWhiteSpace(solutionCenterCode) || !string.Equals(center.solution_center_code, solutionCenterCode.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return (InventoryCountsStatus.Forbidden, null, "No tiene permisos para consultar este punto de venta.");
                }
            }
            else if (!canViewAll && !(canViewWarehouses && centerTypeId == warehouseTypeId))
            {
                return (InventoryCountsStatus.Forbidden, null, "No tiene permisos para consultar este centro de solución.");
            }

            var bogotaTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
            var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, bogotaTimeZone).Date;
            var tomorrow = today.AddDays(1);
            var executionId = await _inventoryRepository.GetTodayExecutionId(solutionCenterId, inventoryConfigurationId, sectionId, today, tomorrow);

            return (InventoryCountsStatus.Success, executionId, null);
        }

        /// <summary>
        /// Método para obtener el historial de conteos de inventario, filtrado por fechas, centro, configuración y sección.
        /// </summary>
        /// <param name="fromDate">Fecha inicial obligatoria</param>
        /// <param name="toDate">Fecha final opcional</param>
        /// <param name="solutionCenterId">Identificador del SolutionCenter</param>
        /// <param name="inventoryConfigurationId">Identificador del InventoryConfiguration</param>
        /// <param name="sectionId">Identificador de la sección</param>
        /// <param name="role">Rol del usuario autenticado</param>
        /// <returns>Type: InventoryHistoryDto - Historial y estado de la consulta</returns>
        public async Task<(InventoryCountsStatus Status, List<InventoryHistoryDto>? Data, string? Message)> GetHistory(DateOnly? fromDate, DateOnly? toDate, long solutionCenterId, long inventoryConfigurationId, long? sectionId, string role)
        {
            try
            {
                if (!fromDate.HasValue || solutionCenterId <= 0 || inventoryConfigurationId <= 0)
                {
                    return (InventoryCountsStatus.InvalidRequest, null, "La fecha inicial, el centro de solución y la configuración de inventario son obligatorios.");
                }

                if (sectionId.HasValue && sectionId.Value <= 0)
                {
                    return (InventoryCountsStatus.InvalidRequest, null, "El identificador de sección debe ser mayor a cero.");
                }

                var endDate = toDate ?? fromDate.Value;

                if (endDate < fromDate.Value)
                {
                    return (InventoryCountsStatus.InvalidRequest, null, "La fecha final no puede ser anterior a la fecha inicial.");
                }

                if (string.IsNullOrWhiteSpace(role))
                {
                    return (InventoryCountsStatus.Forbidden, null, "El token no contiene un nameRole válido.");
                }

                var canViewFullDetail = await _permissionApplication.HasPermission(PermissionKeys.ViewFullInventoryDetail, role);

                if (!canViewFullDetail)
                {
                    return (InventoryCountsStatus.Forbidden, null, "El rol no tiene permisos para consultar el detalle histórico del inventario.");
                }

                var canViewAll = await _permissionApplication.HasPermission(PermissionKeys.ViewAllSolutionCenters, role);

                var canViewWarehouses = !canViewAll && await _permissionApplication.HasPermission(PermissionKeys.ViewWarehousesOnly, role);

                if (!canViewAll && !canViewWarehouses)
                {
                    return (InventoryCountsStatus.Forbidden, null, "El rol no tiene permisos para consultar centros de solución.");
                }

                var centerTypeId = await _inventoryRepository.GetHistorySolutionCenterType(solutionCenterId);

                if (centerTypeId.HasValue && centerTypeId.Value != 1 && centerTypeId.Value != 2)
                {
                    throw new InvalidOperationException("El historial contiene un tipo de centro de solución no reconocido.");
                }

                if (!canViewAll && centerTypeId.HasValue && centerTypeId.Value != 1)
                {
                    return (InventoryCountsStatus.Forbidden, null, "El rol no tiene permisos para consultar este centro de solución.");
                }

                var history = await _inventoryRepository.GetHistory(fromDate.Value, endDate, solutionCenterId, inventoryConfigurationId, sectionId, solutionCenterTypeId: canViewAll ? null : 1L);

                return (InventoryCountsStatus.Success, history, null);
            }
            catch
            {
                throw;
            }
        }

        /// <summary>
        /// Método para actualizar únicamente las observaciones de un registro de inventario.
        /// </summary>
        /// <param name="inventoryId">Identificador del registro de inventario</param>
        /// <param name="observations">Observaciones del inventario</param>
        /// <param name="userLogin">Usuario autenticado</param>
        /// <param name="role">Rol del usuario autenticado</param>
        /// <param name="solutionCenterCode">Código del centro de solución del usuario</param>
        /// <returns>Type: InventoryCountsStatus - Estado de la operación</returns>
        public async Task<(InventoryCountsStatus Status, string? Message)> UpdateObservations(long inventoryId, string? observations, string userLogin, string role, string? solutionCenterCode, bool append)
        {
            try
            {
                if (inventoryId <= 0 || string.IsNullOrWhiteSpace(observations) || observations.Trim().Length > 1000)
                {
                    return (InventoryCountsStatus.InvalidRequest, "El identificador debe ser mayor a cero y las observaciones deben contener entre 1 y 1000 caracteres.");
                }

                if (string.IsNullOrWhiteSpace(userLogin) || string.IsNullOrWhiteSpace(role))
                {
                    return (InventoryCountsStatus.Forbidden, "El token no contiene información válida del usuario.");
                }

                var canViewFullDetail = await _permissionApplication.HasPermission(PermissionKeys.ViewFullInventoryDetail, role);

                if (!canViewFullDetail)
                {
                    return (InventoryCountsStatus.Forbidden, "El rol no tiene permisos para actualizar observaciones.");
                }

                var record = await _inventoryRepository.GetInventoryRecordById(inventoryId);

                if (record is null)
                {
                    return (InventoryCountsStatus.NotFound, "El registro de inventario no existe.");
                }

                var canViewAll = await _permissionApplication.HasPermission(PermissionKeys.ViewAllSolutionCenters, role);
                var canViewWarehouses = await _permissionApplication.HasPermission(PermissionKeys.ViewWarehousesOnly, role);

                if (!canViewAll && !canViewWarehouses)
                {
                    return (InventoryCountsStatus.Forbidden, "No tiene permisos para actualizar observaciones de este centro de solución.");
                }

                var normalizedObservations = observations.Trim();

                if (!append && string.Equals(record.observations, normalizedObservations, StringComparison.Ordinal))
                {
                    return (InventoryCountsStatus.Success, null);
                }

                if (append)
                {
                    var previousLength = record.observations?.Length ?? 0;
                    var separatorLength = previousLength > 0 ? 1 : 0;
                    var totalLength = previousLength + separatorLength + normalizedObservations.Length;

                    if (totalLength > 1000)
                    {
                        return (InventoryCountsStatus.InvalidRequest, "Las observaciones acumuladas no pueden superar 1000 caracteres.");
                    }
                }

                var updated = await _inventoryRepository.UpdateObservations(inventoryId, normalizedObservations, append);

                if (!updated)
                {
                    var currentRecord = await _inventoryRepository.GetInventoryRecordById(inventoryId);

                    if (currentRecord is null)
                    {
                        return (InventoryCountsStatus.NotFound, "El registro de inventario no existe.");
                    }

                    return (InventoryCountsStatus.InvalidRequest, "No se pudo actualizar la observación. Verifique el límite de 1000 caracteres e intente nuevamente.");
                }

                var auditDescription = append
                    ? $"Se agregó una observación al registro de inventario {inventoryId}. " +
                      $"Ejecución: {record.inventory_execution_id}. Conteo: {record.count_number}."
                    : $"Se sobrescribieron las observaciones del registro de inventario {inventoryId}. " +
                      $"Ejecución: {record.inventory_execution_id}. Conteo: {record.count_number}.";

                var logId = await _logApplication.CreateLog(new CreateLogDto
                {
                    Action = "Actualizar",
                    Module = "Inventarios",
                    Description = auditDescription,
                    UserName = userLogin.Trim()
                });

                if (logId <= 0)
                {
                    throw new InvalidOperationException($"Las observaciones del registro {inventoryId} se guardaron, pero falló su auditoría.");
                }

                return (InventoryCountsStatus.Success, null);
            }
            catch
            {
                throw;
            }
        }
    }
}