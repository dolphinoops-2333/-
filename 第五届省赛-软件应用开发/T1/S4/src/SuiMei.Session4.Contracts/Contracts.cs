namespace SuiMei.Session4.Contracts;

public enum ResultCode
{
    Ok = 0,
    InvalidInput = 1,
    StateInvalid = 2,
    RoleNotAllowed = 3,
    GuardFailed = 4,
    InsufficientStock = 5,
    NotFound = 6,
    OutOfTolerance = 7,
    InvalidWindow = 8
}

// ---------------------------------------------------------------- Module A

public sealed class RepairOrderContext
{
    public string CurrentStatus { get; init; } = "";
    public string RoleCode { get; init; } = "";
    public string TechnicianId { get; init; } = "";
    public bool TechnicianCertified { get; init; }
    public bool PartsReady { get; init; }
    public bool AcceptancePassed { get; init; }
    public string Reason { get; init; } = "";
}

public sealed class RepairTransitionResult
{
    public ResultCode Code { get; init; }
    public string FromStatus { get; init; } = "";
    public string ToStatus { get; init; } = "";
}

public interface IRepairOrderStateMachine
{
    RepairTransitionResult TryTransition(RepairOrderContext? context, string? action);
}

// ---------------------------------------------------------------- Module B

public sealed class SparePartRequestLine
{
    public string PartId { get; init; } = "";
    public decimal RequiredQty { get; init; }
}

public sealed class SparePartLot
{
    public string LotId { get; init; } = "";
    public string PartId { get; init; } = "";
    public decimal OnHandQty { get; init; }
    public decimal ReservedQty { get; init; }
    public DateTime ExpiryDate { get; init; }
    public string QualityStatus { get; init; } = "";
    public string LotStatus { get; init; } = "";
    public bool IsDeleted { get; init; }
}

public sealed class SpareAllocationLine
{
    public string PartId { get; init; } = "";
    public string LotId { get; init; } = "";
    public decimal Qty { get; init; }
    public DateTime ExpiryDate { get; init; }
}

public sealed class SpareAllocationResult
{
    public ResultCode Code { get; init; }
    public IReadOnlyList<SpareAllocationLine> Lines { get; init; } = Array.Empty<SpareAllocationLine>();
    public decimal AllocatedQty { get; init; }
    public decimal ShortageQty { get; init; }
}

public interface ISparePartAllocator
{
    SpareAllocationResult Allocate(
        IReadOnlyList<SparePartRequestLine>? requests,
        IReadOnlyList<SparePartLot>? lots,
        DateTime businessDate);
}

// ---------------------------------------------------------------- Module C

public enum CalibrationOutcome
{
    Passed = 0,
    Failed = 1
}

public sealed class CalibrationInput
{
    public string EquipmentId { get; init; } = "";
    public decimal LowerLimit { get; init; }
    public decimal UpperLimit { get; init; }
    public decimal Resolution { get; init; }
    public IReadOnlyList<decimal>? Readings { get; init; }
}

public sealed class CalibrationResult
{
    public ResultCode Code { get; init; }
    public CalibrationOutcome Outcome { get; init; }
    public decimal MaxDeviation { get; init; }
    public int OutOfToleranceCount { get; init; }
    public bool RequiresOutOfService { get; init; }
}

public interface ICalibrationEvaluator
{
    CalibrationResult Evaluate(CalibrationInput? input);
}

// ---------------------------------------------------------------- Module D

public sealed class MaintenanceEvent
{
    public string EventType { get; init; } = "";
    public DateTime Start { get; init; }
    public DateTime End { get; init; }
}

public sealed class MaintenanceKpiInput
{
    public DateTime WindowStart { get; init; }
    public DateTime WindowEnd { get; init; }
    public IReadOnlyList<MaintenanceEvent>? Events { get; init; }
}

public sealed class MaintenanceKpiResult
{
    public ResultCode Code { get; init; }
    public decimal TotalHours { get; init; }
    public decimal DownHours { get; init; }
    public decimal RepairHours { get; init; }
    public int FailureCount { get; init; }
    public decimal MttrHours { get; init; }
    public decimal MtbfHours { get; init; }
    public decimal Availability { get; init; }
}

public interface IMaintenanceKpiCalculator
{
    MaintenanceKpiResult Calculate(MaintenanceKpiInput? input);
}
