using SuiMei.Session4.Contracts;
using SuiMei.Session4.Services;
using Xunit;

namespace SuiMei.Session4.Tests;

public class MaintenanceKpiCalculatorTests
{
    private readonly MaintenanceKpiCalculator _calc = new();
    private static readonly DateTime T0 = new(2026, 12, 8, 8, 0, 0);

    [Fact]
    public void InvalidInputsAndWindows_ReturnExpectedSentinelCodes()
    {
        Assert.Equal(ResultCode.InvalidInput, _calc.Calculate(null).Code);

        Assert.Equal(ResultCode.InvalidInput, _calc.Calculate(new MaintenanceKpiInput
        {
            WindowStart = T0, WindowEnd = T0.AddHours(8), Events = null
        }).Code);

        Assert.Equal(ResultCode.InvalidWindow, _calc.Calculate(new MaintenanceKpiInput
        {
            WindowStart = T0, WindowEnd = T0.AddMinutes(-1), Events = Array.Empty<MaintenanceEvent>()
        }).Code);

        Assert.Equal(ResultCode.InvalidInput, _calc.Calculate(new MaintenanceKpiInput
        {
            WindowStart = T0, WindowEnd = T0.AddHours(8), Events = new MaintenanceEvent[] { null! }
        }).Code);

        Assert.Equal(ResultCode.InvalidInput, _calc.Calculate(new MaintenanceKpiInput
        {
            WindowStart = T0, WindowEnd = T0.AddHours(8),
            Events = new[] { new MaintenanceEvent { EventType = "down", Start = T0, End = T0.AddHours(1) } }
        }).Code);

        Assert.Equal(ResultCode.InvalidInput, _calc.Calculate(new MaintenanceKpiInput
        {
            WindowStart = T0, WindowEnd = T0.AddHours(8),
            Events = new[] { new MaintenanceEvent { EventType = "DOWN", Start = T0.AddHours(2), End = T0.AddHours(1) } }
        }).Code);
    }

    [Fact]
    public void EmptyEvents_ReturnsWindowTotalHoursZeroFailuresAndAvailabilityOne()
    {
        var result = _calc.Calculate(new MaintenanceKpiInput
        {
            WindowStart = T0,
            WindowEnd = T0.AddHours(12),
            Events = Array.Empty<MaintenanceEvent>()
        });

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(12m, result.TotalHours);
        Assert.Equal(0m, result.DownHours);
        Assert.Equal(0m, result.RepairHours);
        Assert.Equal(0, result.FailureCount);
        Assert.Equal(0m, result.MttrHours);
        Assert.Equal(0m, result.MtbfHours);
        Assert.Equal(1m, result.Availability);
    }

    [Fact]
    public void ClippingAndMerging_HandlesOverlappingTouchingOutOfWindowAndOtherEventTypes()
    {
        var eventsA = new[]
        {
            // Clipped on left: effective [0, 1]
            new MaintenanceEvent { EventType = "DOWN", Start = T0.AddHours(-2), End = T0.AddHours(1) },
            // Touching [1, 2] -> merges with [0, 1] into [0, 2]
            new MaintenanceEvent { EventType = "DOWN", Start = T0.AddHours(1), End = T0.AddHours(2) },
            // Overlapping [1.5, 2.5] -> merges into [0, 2.5]
            new MaintenanceEvent { EventType = "DOWN", Start = T0.AddMinutes(90), End = T0.AddMinutes(150) },
            // Separate DOWN clipped on right: [9, 10]
            new MaintenanceEvent { EventType = "DOWN", Start = T0.AddHours(9), End = T0.AddHours(12) },
            // Completely outside window -> discarded
            new MaintenanceEvent { EventType = "DOWN", Start = T0.AddHours(12), End = T0.AddHours(14) },
            // Zero-duration event -> discarded
            new MaintenanceEvent { EventType = "DOWN", Start = T0.AddHours(5), End = T0.AddHours(5) },
            // Overlapping repairs: [0.5, 2] + [1.5, 2.5] -> [0.5, 2.5] (2h), plus [9, 10] (1h) = 3h
            new MaintenanceEvent { EventType = "REPAIR", Start = T0.AddMinutes(30), End = T0.AddHours(2) },
            new MaintenanceEvent { EventType = "REPAIR", Start = T0.AddMinutes(90), End = T0.AddMinutes(150) },
            new MaintenanceEvent { EventType = "REPAIR", Start = T0.AddHours(9), End = T0.AddHours(10) },
            // RUN and PLANNED_STOP should be accepted and not counted in DOWN/REPAIR
            new MaintenanceEvent { EventType = "RUN", Start = T0.AddHours(3), End = T0.AddHours(8) },
            new MaintenanceEvent { EventType = "PLANNED_STOP", Start = T0.AddHours(8), End = T0.AddHours(9) }
        };
        var eventsB = eventsA.Reverse().ToArray();

        var r1 = _calc.Calculate(new MaintenanceKpiInput { WindowStart = T0, WindowEnd = T0.AddHours(10), Events = eventsA });
        var r2 = _calc.Calculate(new MaintenanceKpiInput { WindowStart = T0, WindowEnd = T0.AddHours(10), Events = eventsB });

        Assert.Equal(ResultCode.Ok, r1.Code);
        Assert.Equal(10m, r1.TotalHours);
        Assert.Equal(3.5m, r1.DownHours);
        Assert.Equal(3m, r1.RepairHours);
        Assert.Equal(2, r1.FailureCount);
        Assert.Equal(1.5m, r1.MttrHours);
        Assert.Equal(3.25m, r1.MtbfHours);
        Assert.Equal(0.65m, r1.Availability);

        Assert.Equal(r1.TotalHours, r2.TotalHours);
        Assert.Equal(r1.DownHours, r2.DownHours);
        Assert.Equal(r1.RepairHours, r2.RepairHours);
        Assert.Equal(r1.FailureCount, r2.FailureCount);
        Assert.Equal(r1.MttrHours, r2.MttrHours);
        Assert.Equal(r1.MtbfHours, r2.MtbfHours);
        Assert.Equal(r1.Availability, r2.Availability);
    }

    [Fact]
    public void ExactTicksCalculation_ProducesAccurateSixDecimalRates()
    {
        // Window = 1h, 1 DOWN of 20m (1/3 h), 1 REPAIR of 20m (1/3 h)
        var result = _calc.Calculate(new MaintenanceKpiInput
        {
            WindowStart = T0,
            WindowEnd = T0.AddHours(1),
            Events = new[]
            {
                new MaintenanceEvent { EventType = "DOWN", Start = T0.AddMinutes(10), End = T0.AddMinutes(30) },
                new MaintenanceEvent { EventType = "REPAIR", Start = T0.AddMinutes(10), End = T0.AddMinutes(30) }
            }
        });

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(1m, result.TotalHours);
        Assert.Equal(0.3333m, result.DownHours);
        Assert.Equal(0.3333m, result.RepairHours);
        Assert.Equal(1, result.FailureCount);
        Assert.Equal(0.333333m, result.MttrHours);
        Assert.Equal(0.666667m, result.MtbfHours);
        Assert.Equal(0.666667m, result.Availability);
    }

    [Fact]
    public void FullWindowDowntime_ClampsAvailabilityToZeroAndMtbfToZero()
    {
        var result = _calc.Calculate(new MaintenanceKpiInput
        {
            WindowStart = T0,
            WindowEnd = T0.AddHours(4),
            Events = new[]
            {
                new MaintenanceEvent { EventType = "DOWN", Start = T0.AddHours(-1), End = T0.AddHours(6) }
            }
        });

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(4m, result.TotalHours);
        Assert.Equal(4m, result.DownHours);
        Assert.Equal(1, result.FailureCount);
        Assert.Equal(0m, result.MtbfHours);
        Assert.Equal(0m, result.Availability);
    }
}
