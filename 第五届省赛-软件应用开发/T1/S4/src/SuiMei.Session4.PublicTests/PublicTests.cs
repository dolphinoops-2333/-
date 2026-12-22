using SuiMei.Session4.Contracts;
using SuiMei.Session4.Services;
using Xunit;

namespace SuiMei.Session4.PublicTests;

public class RepairOrderStateMachineTests
{
    [Fact]
    public void ReportedOrder_CanBeAcceptedByEquipmentManager()
    {
        var machine = new RepairOrderStateMachine();
        var context = new RepairOrderContext
        {
            CurrentStatus = "REPORTED",
            RoleCode = "EQUIPMENT_MANAGER"
        };

        var result = machine.TryTransition(context, "ACCEPT");

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal("REPORTED", result.FromStatus);
        Assert.Equal("ACCEPTED", result.ToStatus);
    }

    [Fact]
    public void Assign_RequiresCertifiedTechnician()
    {
        var machine = new RepairOrderStateMachine();
        var context = new RepairOrderContext
        {
            CurrentStatus = "ACCEPTED",
            RoleCode = "EQUIPMENT_MANAGER",
            TechnicianId = "T-001",
            TechnicianCertified = false
        };

        var result = machine.TryTransition(context, "ASSIGN");

        Assert.Equal(ResultCode.GuardFailed, result.Code);
        Assert.Equal("", result.ToStatus);
    }
}

public class SparePartAllocatorTests
{
    [Fact]
    public void Allocate_UsesEarliestExpiryFirst()
    {
        var allocator = new SparePartAllocator();
        var requests = new[]
        {
            new SparePartRequestLine { PartId = "SP-001", RequiredQty = 5m }
        };
        var lots = new[]
        {
            new SparePartLot
            {
                LotId = "LOT-B", PartId = "SP-001", OnHandQty = 10m, ReservedQty = 0m,
                ExpiryDate = new DateTime(2027, 6, 30), QualityStatus = "PASS", LotStatus = "NORMAL"
            },
            new SparePartLot
            {
                LotId = "LOT-A", PartId = "SP-001", OnHandQty = 3m, ReservedQty = 0m,
                ExpiryDate = new DateTime(2027, 3, 31), QualityStatus = "PASS", LotStatus = "NORMAL"
            }
        };

        var result = allocator.Allocate(requests, lots, new DateTime(2026, 11, 8));

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(5m, result.AllocatedQty);
        Assert.Equal(0m, result.ShortageQty);
        Assert.Equal("LOT-A", result.Lines[0].LotId);
        Assert.Equal(3m, result.Lines[0].Qty);
        Assert.Equal("LOT-B", result.Lines[1].LotId);
        Assert.Equal(2m, result.Lines[1].Qty);
    }

    [Fact]
    public void Allocate_ExcludesExpiredLots()
    {
        var allocator = new SparePartAllocator();
        var requests = new[]
        {
            new SparePartRequestLine { PartId = "SP-002", RequiredQty = 4m }
        };
        var lots = new[]
        {
            new SparePartLot
            {
                LotId = "LOT-X", PartId = "SP-002", OnHandQty = 20m, ReservedQty = 0m,
                ExpiryDate = new DateTime(2026, 11, 7), QualityStatus = "PASS", LotStatus = "NORMAL"
            }
        };

        var result = allocator.Allocate(requests, lots, new DateTime(2026, 11, 8));

        Assert.Equal(ResultCode.InsufficientStock, result.Code);
        Assert.Empty(result.Lines);
        Assert.Equal(4m, result.ShortageQty);
    }
}

public class CalibrationEvaluatorTests
{
    [Fact]
    public void ReadingsInsideTolerance_Pass()
    {
        var evaluator = new CalibrationEvaluator();
        var input = new CalibrationInput
        {
            EquipmentId = "EQ-100",
            LowerLimit = 9.8m,
            UpperLimit = 10.2m,
            Resolution = 0.01m,
            Readings = new[] { 9.85m, 10.0m, 10.15m }
        };

        var result = evaluator.Evaluate(input);

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(CalibrationOutcome.Passed, result.Outcome);
        Assert.Equal(0, result.OutOfToleranceCount);
        Assert.Equal(0m, result.MaxDeviation);
        Assert.False(result.RequiresOutOfService);
    }

    [Fact]
    public void ReadingOutsideTolerance_FailsAndRequiresOutOfService()
    {
        var evaluator = new CalibrationEvaluator();
        var input = new CalibrationInput
        {
            EquipmentId = "EQ-101",
            LowerLimit = 9.8m,
            UpperLimit = 10.2m,
            Resolution = 0.01m,
            Readings = new[] { 10.0m, 10.3m }
        };

        var result = evaluator.Evaluate(input);

        Assert.Equal(ResultCode.OutOfTolerance, result.Code);
        Assert.Equal(CalibrationOutcome.Failed, result.Outcome);
        Assert.Equal(1, result.OutOfToleranceCount);
        Assert.Equal(0.1m, result.MaxDeviation);
        Assert.True(result.RequiresOutOfService);
    }
}

public class MaintenanceKpiCalculatorTests
{
    [Fact]
    public void Calculate_ComputesAvailabilityAndMtbf()
    {
        var calculator = new MaintenanceKpiCalculator();
        var start = new DateTime(2026, 11, 8, 8, 0, 0);
        var input = new MaintenanceKpiInput
        {
            WindowStart = start,
            WindowEnd = start.AddHours(10),
            Events = new[]
            {
                new MaintenanceEvent
                {
                    EventType = "DOWN", Start = start.AddHours(1), End = start.AddHours(3)
                },
                new MaintenanceEvent
                {
                    EventType = "REPAIR", Start = start.AddHours(1), End = start.AddHours(3)
                }
            }
        };

        var result = calculator.Calculate(input);

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(10m, result.TotalHours);
        Assert.Equal(2m, result.DownHours);
        Assert.Equal(1, result.FailureCount);
        Assert.Equal(2m, result.MttrHours);
        Assert.Equal(8m, result.MtbfHours);
        Assert.Equal(0.8m, result.Availability);
    }

    [Fact]
    public void Calculate_RejectsInvalidWindow()
    {
        var calculator = new MaintenanceKpiCalculator();
        var start = new DateTime(2026, 11, 8, 8, 0, 0);
        var input = new MaintenanceKpiInput
        {
            WindowStart = start,
            WindowEnd = start,
            Events = Array.Empty<MaintenanceEvent>()
        };

        var result = calculator.Calculate(input);

        Assert.Equal(ResultCode.InvalidWindow, result.Code);
    }
}
