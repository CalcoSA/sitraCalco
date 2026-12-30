using Inventory.Application.Interfaces;
using Inventory.Application.Constants;
using Microsoft.Extensions.Options;
using Inventory.Domain.Validators;
using Inventory.Domain.Interfaces;
using Inventory.Domain.Helpers;
using Inventory.Domain.Options;
using Inventory.Domain.Models;
using Inventory.Domain.Dtos;
using System.Data.Common;

namespace Inventory.Application.Services
{
    public class InventoryConfigurationApplication : IInventoryConfigurationApplication
    {
        private readonly IInventoryConfigurationRepository _inventoryConfigurationRepository;
        private readonly IPermissionApplication _permissionApplication;
        private readonly ISiesaRepository _siesaRepository;
        private readonly IStorageService? _storageService;
        private readonly GoogleCloudStorageOptions? _storageOptions;
        private readonly TimeProvider _timeProvider;

        public InventoryConfigurationApplication(IInventoryConfigurationRepository inventoryConfigurationRepository,
            IPermissionApplication permissionApplication,
            ISiesaRepository siesaRepository,
            IStorageService? storageService = null,
            IOptions<GoogleCloudStorageOptions>? storageOptions = null,
            TimeProvider? timeProvider = null)
        {
            _inventoryConfigurationRepository = inventoryConfigurationRepository;
            _permissionApplication = permissionApplication;
            _siesaRepository = siesaRepository;
            _storageService = storageService;
            _storageOptions = storageOptions?.Value;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }


        /// <summary>
        /// Método que recibe la solicitud del controlador para obtener todas las configuraciones de inventario asociadas a un centro de solución.
        /// </summary>
        /// <param name="solutionCenterId">Identificador del SolutionCenter</param>
        /// <param name="role">Rol del usuario autenticado</param>
        /// <returns>Type: AvailableInventoryConfigurationDto - Lista con la información solicitada</returns>
        public async Task<IEnumerable<AvailableInventoryConfigurationDto>?> GetInventoryConfigurationsBySolutionCenter(long solutionCenterId, string role)
        {
            try
            {
                if (solutionCenterId <= 0 || string.IsNullOrWhiteSpace(role))
                    return null;

                var canViewAll = await _permissionApplication.HasPermission(PermissionKeys.ViewAllSolutionCenters, role);
                var canViewWarehouses = !canViewAll && await _permissionApplication.HasPermission(PermissionKeys.ViewWarehousesOnly, role);

                if (!canViewAll && !canViewWarehouses)
                    return null;

                var center = await _inventoryConfigurationRepository.GetSolutionCenterById(solutionCenterId);

                if (center is null)
                    return new List<AvailableInventoryConfigurationDto>();

                if (!canViewAll && center.solution_center_type_id != 1)
                    return null;

                return await _inventoryConfigurationRepository.GetConfigsBySolutionCenterId(solutionCenterId);
            }
            catch
            {
                throw;
            }
        }

        /// <summary>
        /// Crea una nueva configuración de inventario.
        /// </summary>
        public async Task<long> Create(
            CreateInventoryConfigurationDto request)
        {
            try
            {
                if (request is null)
                    return 0;

                if (string.IsNullOrWhiteSpace(
                    request.InventoryConfigurationName))
                    return 0;

                if (!new CreateInventoryConfigurationDtoValidator().Validate(request).IsValid)
                {
                    return 0;
                }

                var configurationName =
                    request.InventoryConfigurationName.Trim();

                var nameExists =
                    await _inventoryConfigurationRepository
                        .ExistsByName(
                            configurationName);

                if (nameExists)
                    return 0;

                var inventoryConfiguration =
                    new InventoryConfiguration
                    {
                        inventory_configuration_name =
                            configurationName,

                        start_day =
                            request.StartDay,

                        end_day =
                            request.EndDay
                    };

                return await
                    _inventoryConfigurationRepository
                        .CreateInventoryConfiguration(
                            inventoryConfiguration);
            }
            catch
            {
                throw;
            }
        }

        public async Task<AuditResult<int>> CreateAssignments(
            long inventoryConfigurationId,
            CreateInventoryConfigurationAssignmentsDto request)
        {
            if (inventoryConfigurationId <= 0)
                return new(0, "El identificador de la configuración de inventario debe ser mayor a cero.");
            if (request is null)
                return new(0, "La información de las asignaciones no es válida.");

            // Conservar las validaciones también para llamadas directas a Application.
            var validation = new CreateInventoryConfigurationAssignmentsDtoValidator().Validate(request);
            if (!validation.IsValid)
                return new(0, string.Join(" ", validation.Errors.Select(error => error.ErrorMessage).Distinct()));

            // Las reglas de base de datos se comprueban en lote dentro de la misma
            // transacción que guarda las asignaciones, después de tomar los bloqueos.
            return await _inventoryConfigurationRepository.CreateAssignments(
                request.Assignments.Select(assignment => new InventoryConfigurationAssignment
                {
                    inventory_configuration_id = inventoryConfigurationId,
                    solution_center_id = assignment.SolutionCenterId,
                    section_id = assignment.SectionId,
                    is_active = true
                }));
        }

        /// <summary>
        /// Obtiene las opciones disponibles para la
        /// configuración de inventarios.
        /// 1: Bodegas.
        /// 2: Puntos de Venta.
        /// 3: Secciones exclusivas de Puntos de Venta.
        /// </summary>
        public async Task<object?> GetOptions(
            int type)
        {
            try
            {
                switch (type)
                {
                    case 1:
                        return await _inventoryConfigurationRepository
                            .GetSolutionCentersByType(1);

                    case 2:
                        return await _inventoryConfigurationRepository
                            .GetSolutionCentersByType(2);

                    case 3:
                        return await _inventoryConfigurationRepository
                            .GetPointOfSaleOnlySections();

                    default:
                        return null;
                }
            }
            catch
            {
                throw;
            }
        }
        /// <summary>
        /// Obtiene una bodega o punto de venta
        /// junto con todas sus secciones asociadas.
        /// </summary>
        public async Task<SolutionCenterSectionsDto?>
            GetSolutionCenterWithSections(
                long solutionCenterId)
        {
            try
            {
                if (solutionCenterId <= 0)
                    return null;

                return await _inventoryConfigurationRepository
                    .GetSolutionCenterWithSections(
                        solutionCenterId);
            }
            catch
            {
                throw;
            }
        }
        /// <summary>
        /// Obtiene una sección junto con todos los
        /// Puntos de Venta asociados.
        /// </summary>
        public async Task<SectionSolutionCentersDto?>
            GetSectionWithPointOfSales(
                long sectionId)
        {
            try
            {
                if (sectionId <= 0)
                    return null;

                return await _inventoryConfigurationRepository
                    .GetSectionWithPointOfSales(
                        sectionId);
            }
            catch
            {
                throw;
            }
        }
        /// <summary>
        /// Obtiene las configuraciones disponibles hoy para realizar inventario en el centro.
        /// </summary>
        public async Task<AvailableInventoryConfigurationsResultDto> GetAvailableInventoryConfigurations(long solutionCenterId, string role, string? userSolutionCenterCode)
        {
            var result = new AvailableInventoryConfigurationsResultDto();

            if (solutionCenterId <= 0 || string.IsNullOrWhiteSpace(role))
                return result;

            var canViewAll = await _permissionApplication.HasPermission(PermissionKeys.ViewAllSolutionCenters, role);
            var canViewWarehouses = await _permissionApplication.HasPermission(PermissionKeys.ViewWarehousesOnly, role);
            var canViewAssigned = await _permissionApplication.HasPermission(PermissionKeys.ViewAssignedPointOfSales, role);

            if (!canViewAll && !canViewWarehouses && !canViewAssigned)
                return result;

            result.IsValidRole = true;

            var center = await _inventoryConfigurationRepository.GetSolutionCenterById(solutionCenterId);

            if (center is null)
            {
                result.IsAllowed = true;
                return result;
            }

            const long warehouseTypeId = 1;
            const long pointOfSaleTypeId = 2;

            var allowed =
                canViewAll ||
                (canViewWarehouses &&
                 center.solution_center_type_id == warehouseTypeId) ||
                (canViewAssigned &&
                 center.solution_center_type_id == pointOfSaleTypeId &&
                 !string.IsNullOrWhiteSpace(userSolutionCenterCode) &&
                 string.Equals(
                     center.solution_center_code,
                     userSolutionCenterCode.Trim(),
                     StringComparison.OrdinalIgnoreCase));

            if (!allowed)
                return result;

            result.IsAllowed = true;
            result.Data = new List<AvailableInventoryConfigurationDto>();

            if (!center.is_active)
                return result;

            var today = ColombiaTime.Today(_timeProvider);

            var currentDay = today.DayOfWeek switch
            {
                DayOfWeek.Monday => "Lunes",
                DayOfWeek.Tuesday => "Martes",
                DayOfWeek.Wednesday => "Miercoles",
                DayOfWeek.Thursday => "Jueves",
                DayOfWeek.Friday => "Viernes",
                DayOfWeek.Saturday => "Sabado",
                DayOfWeek.Sunday => "Domingo",
                _ => throw new InvalidOperationException("Día inválido.")
            };

            var configurations =
                await _inventoryConfigurationRepository
                    .GetAvailabilityCandidates(solutionCenterId);

            result.Data = configurations
                .Where(configuration =>
                    MonthlyInventoryRange.Includes(
                        today,
                        configuration.StartDay,
                        configuration.EndDay) &&
                    (configuration.Days.Count == 0 ||
                     configuration.Days.Any(day =>
                         string.Equals(
                             NormalizeDay(day),
                             currentDay,
                             StringComparison.OrdinalIgnoreCase))))
                .OrderBy(configuration =>
                    configuration.InventoryConfigurationName)
                .Select(configuration => new AvailableInventoryConfigurationDto
                {
                    InventoryConfigurationId =
                        configuration.InventoryConfigurationId,

                    InventoryConfigurationName =
                        configuration.InventoryConfigurationName
                })
                .ToList();

            return result;
        }

        /// <summary>
        /// Obtiene las secciones activas de una configuración disponible hoy para el centro.
        /// </summary>
        public async Task<AvailableInventorySectionsResultDto> GetAvailableInventorySections(long solutionCenterId, long inventoryConfigurationId, string role, string? userSolutionCenterCode)
        {
            var result = new AvailableInventorySectionsResultDto();

            if (solutionCenterId <= 0 ||
                inventoryConfigurationId <= 0 ||
                string.IsNullOrWhiteSpace(role))
            {
                return result;
            }

            var availability = await GetAvailableInventoryConfigurations(
                solutionCenterId,
                role,
                userSolutionCenterCode);

            result.IsValidRole = availability.IsValidRole;
            result.IsAllowed = availability.IsAllowed;

            if (!result.IsValidRole ||
                !result.IsAllowed ||
                availability.Data is null)
            {
                return result;
            }

            result.SolutionCenterExists = true;

            result.ConfigurationExists =
                await _inventoryConfigurationRepository
                    .ConfigurationExists(inventoryConfigurationId);

            if (!result.ConfigurationExists)
                return result;

            result.IsAvailable = availability.Data.Any(configuration =>
                configuration.InventoryConfigurationId ==
                inventoryConfigurationId);

            if (!result.IsAvailable)
                return result;

            result.Data = (await _inventoryConfigurationRepository
                .GetAvailableInventorySections(
                    solutionCenterId,
                    inventoryConfigurationId)).ToList();

            return result;
        }

        /// <summary>
        /// Obtiene una página de productos de una sección disponible para la configuración y el centro.
        /// </summary>
        public async Task<AvailableInventoryProductsResultDto> GetAvailableInventoryProducts(long solutionCenterId, long inventoryConfigurationId, long sectionId, string role, string? userSolutionCenterCode)
        {
            var result = new AvailableInventoryProductsResultDto();

            if (solutionCenterId <= 0 ||
                inventoryConfigurationId <= 0 ||
                sectionId <= 0 ||
                string.IsNullOrWhiteSpace(role))
            {
                return result;
            }

            var availability = await GetAvailableInventorySections(
                solutionCenterId,
                inventoryConfigurationId,
                role,
                userSolutionCenterCode);

            result.IsValidRole = availability.IsValidRole;
            result.IsAllowed = availability.IsAllowed;
            result.SolutionCenterExists = availability.SolutionCenterExists;
            result.ConfigurationExists = availability.ConfigurationExists;
            result.IsAvailable = availability.IsAvailable;

            if (!result.IsValidRole || !result.IsAllowed)
                return result;

            var canViewFullDetail =
                await _permissionApplication.HasPermission(
                    PermissionKeys.ViewFullInventoryDetail,
                    role);

            var canViewLimitedDetail =
                await _permissionApplication.HasPermission(
                    PermissionKeys.ViewLimitedInventoryDetail,
                    role);

            result.HasDetailPermission =
                canViewFullDetail || canViewLimitedDetail;

            if (!result.HasDetailPermission ||
                !result.SolutionCenterExists ||
                !result.ConfigurationExists ||
                !result.IsAvailable)
            {
                return result;
            }

            result.IsSectionAvailable = availability.Data.Any(section =>
                section.SectionId == sectionId);

            if (!result.IsSectionAvailable)
                return result;

            result.Data = await _inventoryConfigurationRepository.GetAvailableInventoryProducts(solutionCenterId, sectionId);

            if (canViewFullDetail && result.Data.Count > 0)
            {
                try
                {
                    var center = await _inventoryConfigurationRepository
                        .GetSolutionCenterById(solutionCenterId);

                    if (center is null)
                        throw new InvalidOperationException(
                            "El centro de solución dejó de existir.");

                    var warehouseCode = center.solution_center_code.Trim();

                    var references = result.Data
                        .Select(product => product.Reference)
                        .ToArray();

                    var stocks = await _siesaRepository.GetExistences(
                        warehouseCode,
                        references);

                    foreach (var product in result.Data)
                    {
                        if (stocks.TryGetValue(
                            product.Reference.Trim(),
                            out var stock))
                        {
                            product.UnidadInventario = stock.UnitInventory;
                            product.Existencia1 = stock.Existence1;
                            product.Existencia2 = stock.Existence2;
                            product.SiesaStockStatus = "FOUND";
                        }
                        else
                        {
                            product.SiesaStockStatus = "NOT_FOUND";
                        }
                    }
                }
                catch (Exception ex) when (ex is DbException || ex is TimeoutException)
                {
                    foreach (var product in result.Data)
                    {
                        product.UnidadInventario = null;
                        product.Existencia1 = null;
                        product.Existencia2 = null;
                        product.SiesaStockStatus = "UNAVAILABLE";
                    }
                }
            }

            var productsWithImages = result.Data
                .Where(product => !string.IsNullOrWhiteSpace(product.ImagePath))
                .ToList();

            if (productsWithImages.Count > 0)
            {
                var storageService = _storageService
                    ?? throw new InvalidOperationException(
                        "El servicio de almacenamiento es obligatorio para las imágenes.");

                var storageOptions = _storageOptions
                    ?? throw new InvalidOperationException(
                        "La configuración de almacenamiento es obligatoria.");

                var expiresAt = DateTimeOffset.UtcNow.AddMinutes(
                    storageOptions.SignedUrlExpirationMinutes);

                foreach (var product in productsWithImages)
                {
                    product.ImageUrl =
                        await storageService.GenerateSignedUrlAsync(
                            product.ImagePath!,
                            expiresAt);
                }
            }

            return result;
        }

        /// <summary>
        /// Obtiene las configuraciones de inventario asociadas
        /// a una bodega o punto de venta aplicando permisos por rol.
        /// </summary>
        public async Task<SolutionCenterInventoryConfigurationsResultDto>
            GetInventoryConfigurationsBySolutionCenterId(
                long solutionCenterId,
                string role)
        {
            try
            {
                var result =
                    new SolutionCenterInventoryConfigurationsResultDto
                    {
                        IsValidRole = false,
                        IsAllowed = false,
                        Data = null
                    };

                if (solutionCenterId <= 0)
                    return result;

                if (string.IsNullOrWhiteSpace(role))
                    return result;

                var canViewAll = await _permissionApplication.HasPermission(
                    PermissionKeys.ViewAllSolutionCenters, role);
                var canViewWarehouses = !canViewAll && await _permissionApplication.HasPermission(
                    PermissionKeys.ViewWarehousesOnly, role);

                if (!canViewAll && !canViewWarehouses)
                    return result;

                result.IsValidRole = true;

                var data =
                    await _inventoryConfigurationRepository
                        .GetInventoryConfigurationsBySolutionCenterId(
                            solutionCenterId);

                // El Solution Center no existe.
                if (data is null)
                {
                    result.IsAllowed = true;
                    return result;
                }

                const long warehouseTypeId = 1;

                // La visibilidad de bodegas se obtiene de Permission, no del nombre del rol.
                if (!canViewAll &&
                    data.SolutionCenterTypeId != warehouseTypeId)
                {
                    result.IsAllowed = false;
                    return result;
                }

                result.IsAllowed = true;
                result.Data = data;

                return result;
            }
            catch
            {
                throw;
            }
        }
        /// <summary>
        /// Obtiene una configuración de inventario por su identificador
        /// aplicando visibilidad según el rol.
        /// </summary>
        public async Task<InventoryConfigurationByIdResultDto>
            GetInventoryConfigurationById(
                long inventoryConfigurationId,
                string role)
        {
            try
            {
                var result =
                    new InventoryConfigurationByIdResultDto
                    {
                        IsValidRole = false,
                        Data = null
                    };

                if (inventoryConfigurationId <= 0)
                    return result;

                if (string.IsNullOrWhiteSpace(role))
                    return result;

                var canViewAll = await _permissionApplication.HasPermission(
                    PermissionKeys.ViewAllSolutionCenters, role);
                var canViewWarehouses = !canViewAll && await _permissionApplication.HasPermission(
                    PermissionKeys.ViewWarehousesOnly, role);

                if (!canViewAll && !canViewWarehouses)
                    return result;

                result.IsValidRole = true;

                var data =
                    await _inventoryConfigurationRepository
                        .GetInventoryConfigurationById(
                            inventoryConfigurationId);

                // La configuración no existe.
                if (data is null)
                    return result;

                const long warehouseTypeId = 1;

                // Mantener el filtro actual según el permiso de visibilidad configurado.
                if (!canViewAll)
                {
                    data.SolutionCenters =
                        data.SolutionCenters
                            .Where(solutionCenter =>
                                solutionCenter.SolutionCenterTypeId ==
                                warehouseTypeId)
                            .ToList();
                }

                result.Data = data;

                return result;
            }
            catch
            {
                throw;
            }
        }
        /// <summary>
        /// Actualiza el estado de una asociación entre
        /// configuración de inventario, bodega o punto de venta y sección.
        /// </summary>
        public async Task<AuditResult<bool>> UpdateAssignmentStatus(
            long inventoryConfigurationId,
            long solutionCenterId,
            long sectionId,
            bool isActive)
        {
            try
            {
                if (inventoryConfigurationId <= 0)
                    return new(false);

                if (solutionCenterId <= 0)
                    return new(false);

                if (sectionId <= 0)
                    return new(false);

                return await _inventoryConfigurationRepository
                    .UpdateAssignmentStatus(
                        inventoryConfigurationId,
                        solutionCenterId,
                        sectionId,
                        isActive);
            }
            catch
            {
                throw;
            }
        }
        /// <summary>
        /// Actualiza el nombre y el rango de días mensuales
        /// de una configuración de inventario.
        /// </summary>
        public async Task<InventoryConfigurationDto?> UpdateInventoryConfiguration(
            long inventoryConfigurationId,
            UpdateInventoryConfigurationDto request)
        {
            if (inventoryConfigurationId <= 0 || request is null ||
                !new UpdateInventoryConfigurationDtoValidator().Validate(request).IsValid)
                return null;

            return await _inventoryConfigurationRepository.UpdateInventoryConfiguration(inventoryConfigurationId, request);
        }

        public async Task<PagedDto<InventoryConfigurationListDto>?> GetInventoryConfigurations(
            string role, int page, int take)
        {
            if (string.IsNullOrWhiteSpace(role))
                return null;

            var canViewAll = await _permissionApplication.HasPermission(PermissionKeys.ViewAllSolutionCenters, role);
            var canViewWarehouses = !canViewAll && await _permissionApplication.HasPermission(PermissionKeys.ViewWarehousesOnly, role);
            if (!canViewAll && !canViewWarehouses)
                return null;

            return await _inventoryConfigurationRepository.GetInventoryConfigurations(page, take);
        }
        private static string? NormalizeDay(
    string day)
        {
            return day
                .Trim()
                .ToUpperInvariant() switch
            {
                "LUNES" =>
                    "Lunes",

                "MARTES" =>
                    "Martes",

                "MIERCOLES" =>
                    "Miercoles",

                "JUEVES" =>
                    "Jueves",

                "VIERNES" =>
                    "Viernes",

                "SABADO" =>
                    "Sabado",

                "DOMINGO" =>
                    "Domingo",

                _ => null
            };
        }
        /// <summary>
        /// Agrega uno o varios días a una configuración
        /// de inventario.
        /// </summary>
        public async Task<AuditResult<int>> AddDays(
            long inventoryConfigurationId,
            AddInventoryConfigurationDaysDto request)
        {
            try
            {
                if (inventoryConfigurationId <= 0)
                    return new(0);

                if (request is null)
                    return new(0);

                if (request.Days is null ||
                    request.Days.Count == 0)
                    return new(0);

                // Validar que la configuración exista.
                var configurationExists =
                    await _inventoryConfigurationRepository
                        .ConfigurationExists(
                            inventoryConfigurationId);

                if (!configurationExists)
                    return new(0);

                // Protección adicional contra días repetidos
                // dentro del mismo request.
                var duplicatedDays =
                    request.Days
                        .Select(day =>
                            day.Trim().ToUpperInvariant())
                        .GroupBy(day => day)
                        .Any(group =>
                            group.Count() > 1);

                if (duplicatedDays)
                    return new(0);

                var daysToCreate =
                    new List<InventoryConfigurationDay>();

                // Primero validamos TODOS los días.
                foreach (var day in request.Days)
                {
                    if (string.IsNullOrWhiteSpace(day))
                        return new(0);

                    var normalizedDay =
                        NormalizeDay(day);

                    if (normalizedDay is null)
                        return new(0);

                    var dayExists =
                        await _inventoryConfigurationRepository
                            .DayExists(
                                inventoryConfigurationId,
                                normalizedDay);

                    if (dayExists)
                        return new(0);

                    daysToCreate.Add(
                        new InventoryConfigurationDay
                        {
                            inventory_configuration_id =
                                inventoryConfigurationId,

                            day_of_week =
                                normalizedDay
                        });
                }

                // Solo guardamos cuando TODOS pasaron
                // correctamente las validaciones.
                return await _inventoryConfigurationRepository
                    .AddDays(daysToCreate);
            }
            catch
            {
                throw;
            }
        }
        /// <summary>
        /// Elimina un día específico de una
        /// configuración de inventario.
        /// </summary>
        public async Task<AuditResult<bool>> DeleteDay(
            long inventoryConfigurationId,
            string dayOfWeek)
        {
            try
            {
                if (inventoryConfigurationId <= 0)
                    return new(false);

                if (string.IsNullOrWhiteSpace(dayOfWeek))
                    return new(false);

                var configurationExists =
                    await _inventoryConfigurationRepository
                        .ConfigurationExists(
                            inventoryConfigurationId);

                if (!configurationExists)
                    return new(false);

                var normalizedDay =
                    NormalizeDay(dayOfWeek);

                if (normalizedDay is null)
                    return new(false);

                return await _inventoryConfigurationRepository
                    .DeleteDay(
                        inventoryConfigurationId,
                        normalizedDay);
            }
            catch
            {
                throw;
            }
        }
        /// <summary>
        /// Elimina una asociación específica entre
        /// configuración de inventario, Solution Center y sección.
        /// </summary>
        public async Task<AuditResult<bool>> DeleteAssignment(
            long inventoryConfigurationId,
            long solutionCenterId,
            long sectionId)
        {
            try
            {
                if (inventoryConfigurationId <= 0)
                    return new(false);

                if (solutionCenterId <= 0)
                    return new(false);

                if (sectionId <= 0)
                    return new(false);

                return await _inventoryConfigurationRepository
                    .DeleteAssignment(
                        inventoryConfigurationId,
                        solutionCenterId,
                        sectionId);
            }
            catch
            {
                throw;
            }
        }
        /// <summary>
        /// Elimina una sección de todos los Solution Centers
        /// asociados dentro de una configuración de inventario.
        /// </summary>
        public async Task<AuditResult<int>> DeleteAssignmentsBySection(
            long inventoryConfigurationId,
            long sectionId)
        {
            try
            {
                if (inventoryConfigurationId <= 0)
                    return new(0);

                if (sectionId <= 0)
                    return new(0);

                var configurationExists =
                    await _inventoryConfigurationRepository
                        .ConfigurationExists(
                            inventoryConfigurationId);

                if (!configurationExists)
                    return new(0);

                var sectionExists =
                    await _inventoryConfigurationRepository
                        .SectionExists(
                            sectionId);

                if (!sectionExists)
                    return new(0);

                return await _inventoryConfigurationRepository
                    .DeleteAssignmentsBySection(
                        inventoryConfigurationId,
                        sectionId);
            }
            catch
            {
                throw;
            }
        }

        public async Task<AuditResult<int>> DeleteAssignmentsBySolutionCenter(
            long inventoryConfigurationId, long solutionCenterId)
        {
            if (inventoryConfigurationId <= 0 || solutionCenterId <= 0)
                return new(0);

            return await _inventoryConfigurationRepository.DeleteAssignmentsBySolutionCenter(
                inventoryConfigurationId, solutionCenterId);
        }
    }
}
