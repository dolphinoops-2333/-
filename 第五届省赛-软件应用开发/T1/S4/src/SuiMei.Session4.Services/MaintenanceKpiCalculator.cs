using SuiMei.Session4.Contracts;

namespace SuiMei.Session4.Services;

public sealed class MaintenanceKpiCalculator : IMaintenanceKpiCalculator
{
    private const decimal TicksPerHour = TimeSpan.TicksPerHour;

    private static readonly HashSet<string> ValidEventTypes = new(StringComparer.Ordinal)
    {
        "RUN",
        "DOWN",
        "REPAIR",
        "PLANNED_STOP"
    };

    public MaintenanceKpiResult Calculate(MaintenanceKpiInput? input)
    {
        if (input is null || input.Events is null)
        {
            return Error(ResultCode.InvalidInput);
        }

        if (input.WindowEnd <= input.WindowStart)
        {
            return Error(ResultCode.InvalidWindow);
        }

        var downIntervals = new List<(long Start, long End)>();
        var repairIntervals = new List<(long Start, long End)>();

        long winStart = input.WindowStart.Ticks;
        long winEnd = input.WindowEnd.Ticks;

        for (int i = 0; i < input.Events.Count; i++)
        {
            MaintenanceEvent? ev = input.Events[i];
            if (ev is null ||
                string.IsNullOrEmpty(ev.EventType) ||
                !ValidEventTypes.Contains(ev.EventType) ||
                ev.End < ev.Start)
            {
                return Error(ResultCode.InvalidInput);
            }

            long effStart = ev.Start.Ticks > winStart ? ev.Start.Ticks : winStart;
            long effEnd = ev.End.Ticks < winEnd ? ev.End.Ticks : winEnd;
            if (effEnd <= effStart)
            {
                continue;
            }

            if (string.Equals(ev.EventType, "DOWN", StringComparison.Ordinal))
            {
                downIntervals.Add((effStart, effEnd));
            }
            else if (string.Equals(ev.EventType, "REPAIR", StringComparison.Ordinal))
            {
                repairIntervals.Add((effStart, effEnd));
            }
        }

        var mergedDown = MergeIntervals(downIntervals);
        var mergedRepair = MergeIntervals(repairIntervals);

        long totalTicks = winEnd - winStart;
        long downTicks = SumTicks(mergedDown);
        long repairTicks = SumTicks(mergedRepair);
        int failureCount = mergedDown.Count;

        decimal totalHours = Round4(totalTicks / TicksPerHour);
        decimal downHours = Round4(downTicks / TicksPerHour);
        decimal repairHours = Round4(repairTicks / TicksPerHour);

        decimal mttrHours = 0m;
        decimal mtbfHours = 0m;
        if (failureCount > 0)
        {
            decimal divisor = TicksPerHour * failureCount;
            mttrHours = Round6(repairTicks / divisor);
            mtbfHours = Round6((totalTicks - downTicks) / divisor);
        }

        decimal rawAvailability = (decimal)(totalTicks - downTicks) / totalTicks;
        decimal clampedAvailability = rawAvailability < 0m
            ? 0m
            : rawAvailability > 1m ? 1m : rawAvailability;
        decimal availability = Round6(clampedAvailability);

        return new MaintenanceKpiResult
        {
            Code = ResultCode.Ok,
            TotalHours = totalHours,
            DownHours = downHours,
            RepairHours = repairHours,
            FailureCount = failureCount,
            MttrHours = mttrHours,
            MtbfHours = mtbfHours,
            Availability = availability
        };
    }

    private static List<(long Start, long End)> MergeIntervals(List<(long Start, long End)> intervals)
    {
        if (intervals.Count <= 1)
        {
            return intervals;
        }

        intervals.Sort((a, b) =>
        {
            int cmp = a.Start.CompareTo(b.Start);
            return cmp != 0 ? cmp : a.End.CompareTo(b.End);
        });

        var merged = new List<(long Start, long End)>(intervals.Count);
        (long curStart, long curEnd) = intervals[0];

        for (int i = 1; i < intervals.Count; i++)
        {
            (long nextStart, long nextEnd) = intervals[i];
            if (nextStart <= curEnd)
            {
                if (nextEnd > curEnd)
                {
                    curEnd = nextEnd;
                }
            }
            else
            {
                merged.Add((curStart, curEnd));
                curStart = nextStart;
                curEnd = nextEnd;
            }
        }

        merged.Add((curStart, curEnd));
        return merged;
    }

    private static long SumTicks(List<(long Start, long End)> intervals)
    {
        long total = 0;
        for (int i = 0; i < intervals.Count; i++)
        {
            total += intervals[i].End - intervals[i].Start;
        }

        return total;
    }

    private static decimal Round4(decimal value)
        => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    private static decimal Round6(decimal value)
        => Math.Round(value, 6, MidpointRounding.AwayFromZero);

    private static MaintenanceKpiResult Error(ResultCode code)
        => new()
        {
            Code = code,
            TotalHours = 0m,
            DownHours = 0m,
            RepairHours = 0m,
            FailureCount = 0,
            MttrHours = 0m,
            MtbfHours = 0m,
            Availability = 0m
        };
}
