using SuiMei.Session4.Contracts;

namespace SuiMei.Session4.Services;

public sealed class RepairOrderStateMachine : IRepairOrderStateMachine
{
    private const string AdminRole = "ADMIN";

    private static readonly HashSet<string> ValidStatuses = new(StringComparer.Ordinal)
    {
        "REPORTED",
        "ACCEPTED",
        "ASSIGNED",
        "REPAIRING",
        "WAITING_PARTS",
        "PENDING_ACCEPTANCE",
        "CLOSED",
        "CANCELLED"
    };

    private static readonly HashSet<string> ValidActions = new(StringComparer.Ordinal)
    {
        "ACCEPT",
        "ASSIGN",
        "START",
        "WAIT_PARTS",
        "RESUME",
        "SUBMIT_ACCEPTANCE",
        "ACCEPT_CLOSE",
        "REJECT",
        "CANCEL"
    };

    private sealed record TransitionRule(
        string ToStatus,
        HashSet<string> AllowedRoles,
        Func<RepairOrderContext, bool> Guard);

    private static readonly Dictionary<(string From, string Action), TransitionRule> Rules =
        new(new PairOrdinalComparer())
        {
            [("REPORTED", "ACCEPT")] = new(
                "ACCEPTED",
                Roles("EQUIPMENT_MANAGER", "WORKSHOP_SUPERVISOR"),
                _ => true),

            [("ACCEPTED", "ASSIGN")] = new(
                "ASSIGNED",
                Roles("EQUIPMENT_MANAGER", "WORKSHOP_SUPERVISOR"),
                ctx => !string.IsNullOrWhiteSpace(ctx.TechnicianId) && ctx.TechnicianCertified),

            [("ASSIGNED", "START")] = new(
                "REPAIRING",
                Roles("TECHNICIAN"),
                ctx => !string.IsNullOrWhiteSpace(ctx.TechnicianId)),

            [("REPAIRING", "WAIT_PARTS")] = new(
                "WAITING_PARTS",
                Roles("TECHNICIAN", "SPARE_PARTS_KEEPER"),
                ctx => !string.IsNullOrWhiteSpace(ctx.Reason)),

            [("WAITING_PARTS", "RESUME")] = new(
                "REPAIRING",
                Roles("TECHNICIAN", "SPARE_PARTS_KEEPER"),
                ctx => ctx.PartsReady),

            [("REPAIRING", "SUBMIT_ACCEPTANCE")] = new(
                "PENDING_ACCEPTANCE",
                Roles("TECHNICIAN"),
                _ => true),

            [("PENDING_ACCEPTANCE", "ACCEPT_CLOSE")] = new(
                "CLOSED",
                Roles("WORKSHOP_SUPERVISOR", "EQUIPMENT_MANAGER"),
                ctx => ctx.AcceptancePassed),

            [("PENDING_ACCEPTANCE", "REJECT")] = new(
                "REPAIRING",
                Roles("WORKSHOP_SUPERVISOR", "EQUIPMENT_MANAGER"),
                ctx => !ctx.AcceptancePassed && !string.IsNullOrWhiteSpace(ctx.Reason)),

            [("REPORTED", "CANCEL")] = new(
                "CANCELLED",
                Roles("EQUIPMENT_MANAGER", "WORKSHOP_SUPERVISOR"),
                ctx => !string.IsNullOrWhiteSpace(ctx.Reason)),

            [("ACCEPTED", "CANCEL")] = new(
                "CANCELLED",
                Roles("EQUIPMENT_MANAGER", "WORKSHOP_SUPERVISOR"),
                ctx => !string.IsNullOrWhiteSpace(ctx.Reason)),

            [("ASSIGNED", "CANCEL")] = new(
                "CANCELLED",
                Roles("EQUIPMENT_MANAGER", "WORKSHOP_SUPERVISOR"),
                ctx => !string.IsNullOrWhiteSpace(ctx.Reason))
        };

    public RepairTransitionResult TryTransition(RepairOrderContext? context, string? action)
    {
        if (context is null)
        {
            return Fail(ResultCode.InvalidInput, "");
        }

        string fromStatus = context.CurrentStatus ?? "";

        if (string.IsNullOrEmpty(action))
        {
            return Fail(ResultCode.InvalidInput, fromStatus);
        }

        if (!ValidStatuses.Contains(fromStatus))
        {
            return Fail(ResultCode.StateInvalid, fromStatus);
        }

        if (!ValidActions.Contains(action))
        {
            return Fail(ResultCode.StateInvalid, fromStatus);
        }

        if (!Rules.TryGetValue((fromStatus, action), out TransitionRule? rule))
        {
            return Fail(ResultCode.StateInvalid, fromStatus);
        }

        string role = context.RoleCode ?? "";
        if (string.IsNullOrEmpty(role) ||
            (!string.Equals(role, AdminRole, StringComparison.Ordinal) && !rule.AllowedRoles.Contains(role)))
        {
            return Fail(ResultCode.RoleNotAllowed, fromStatus);
        }

        if (!rule.Guard(context))
        {
            return Fail(ResultCode.GuardFailed, fromStatus);
        }

        return new RepairTransitionResult
        {
            Code = ResultCode.Ok,
            FromStatus = fromStatus,
            ToStatus = rule.ToStatus
        };
    }

    private static HashSet<string> Roles(params string[] roles)
        => new(roles, StringComparer.Ordinal);

    private static RepairTransitionResult Fail(ResultCode code, string fromStatus)
        => new()
        {
            Code = code,
            FromStatus = fromStatus,
            ToStatus = ""
        };

    private sealed class PairOrdinalComparer : IEqualityComparer<(string From, string Action)>
    {
        public bool Equals((string From, string Action) x, (string From, string Action) y)
            => StringComparer.Ordinal.Equals(x.From, y.From) &&
               StringComparer.Ordinal.Equals(x.Action, y.Action);

        public int GetHashCode((string From, string Action) obj)
            => HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(obj.From),
                StringComparer.Ordinal.GetHashCode(obj.Action));
    }
}
