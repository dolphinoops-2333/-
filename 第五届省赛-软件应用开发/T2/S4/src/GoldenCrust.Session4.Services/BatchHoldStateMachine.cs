using System;
using GoldenCrust.Session4.Contracts;

namespace GoldenCrust.Session4.Services;

public sealed class BatchHoldStateMachine : IBatchHoldStateMachine
{
    private const string StatusNormal = "NORMAL";
    private const string StatusHeld = "HELD";
    private const string StatusReleased = "RELEASED";
    private const string StatusDiscarded = "DISCARDED";

    private const string ActionPlaceHold = "PLACE_HOLD";
    private const string ActionRelease = "RELEASE";
    private const string ActionDiscard = "DISCARD";

    private const string RoleQcChecker = "QC_CHECKER";
    private const string RoleStoreManager = "STORE_MANAGER";
    private const string RoleQualityManager = "QUALITY_MANAGER";
    private const string RoleAdmin = "ADMIN";

    public BatchHoldResult TryTransition(BatchHoldContext? context)
    {
        if (context is null)
        {
            return Fail(ResultCode.InvalidInput, "");
        }

        var fromStatus = context.CurrentStatus ?? "";

        if (string.IsNullOrEmpty(context.Action))
        {
            return Fail(ResultCode.InvalidInput, fromStatus);
        }

        if (!IsValidStatus(fromStatus))
        {
            return Fail(ResultCode.StateInvalid, fromStatus);
        }

        if (!IsValidAction(context.Action))
        {
            return Fail(ResultCode.StateInvalid, fromStatus);
        }

        var targetStatus = ResolveTargetStatus(fromStatus, context.Action);
        if (targetStatus is null)
        {
            return Fail(ResultCode.StateInvalid, fromStatus);
        }

        if (string.IsNullOrEmpty(context.RoleCode) || !IsRoleAllowed(context.Action, context.RoleCode))
        {
            return Fail(ResultCode.RoleNotAllowed, fromStatus);
        }

        if (!PassesGuard(context))
        {
            return Fail(ResultCode.GuardFailed, fromStatus);
        }

        return new BatchHoldResult
        {
            Code = ResultCode.Ok,
            FromStatus = fromStatus,
            ToStatus = targetStatus
        };
    }

    private static bool IsValidStatus(string? status)
        => string.Equals(status, StatusNormal, StringComparison.Ordinal)
        || string.Equals(status, StatusHeld, StringComparison.Ordinal)
        || string.Equals(status, StatusReleased, StringComparison.Ordinal)
        || string.Equals(status, StatusDiscarded, StringComparison.Ordinal);

    private static bool IsValidAction(string action)
        => string.Equals(action, ActionPlaceHold, StringComparison.Ordinal)
        || string.Equals(action, ActionRelease, StringComparison.Ordinal)
        || string.Equals(action, ActionDiscard, StringComparison.Ordinal);

    private static string? ResolveTargetStatus(string currentStatus, string action)
    {
        if (string.Equals(action, ActionPlaceHold, StringComparison.Ordinal))
        {
            if (string.Equals(currentStatus, StatusNormal, StringComparison.Ordinal)
                || string.Equals(currentStatus, StatusReleased, StringComparison.Ordinal))
            {
                return StatusHeld;
            }
            return null;
        }

        if (string.Equals(action, ActionRelease, StringComparison.Ordinal))
        {
            return string.Equals(currentStatus, StatusHeld, StringComparison.Ordinal)
                ? StatusReleased
                : null;
        }

        if (string.Equals(action, ActionDiscard, StringComparison.Ordinal))
        {
            if (string.Equals(currentStatus, StatusHeld, StringComparison.Ordinal)
                || string.Equals(currentStatus, StatusReleased, StringComparison.Ordinal))
            {
                return StatusDiscarded;
            }
            return null;
        }

        return null;
    }

    private static bool IsRoleAllowed(string action, string roleCode)
    {
        if (string.Equals(roleCode, RoleAdmin, StringComparison.Ordinal)
            || string.Equals(roleCode, RoleStoreManager, StringComparison.Ordinal)
            || string.Equals(roleCode, RoleQualityManager, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(action, ActionPlaceHold, StringComparison.Ordinal)
            && string.Equals(roleCode, RoleQcChecker, StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static bool PassesGuard(BatchHoldContext context)
    {
        if (string.Equals(context.Action, ActionPlaceHold, StringComparison.Ordinal))
        {
            var reason = (context.Reason ?? "").Trim();
            return reason.Length >= 10;
        }

        if (string.Equals(context.Action, ActionRelease, StringComparison.Ordinal))
        {
            var approvedBy = (context.ApprovedBy ?? "").Trim();
            var placedBy = (context.PlacedBy ?? "").Trim();
            var approvalRef = (context.ApprovalReference ?? "").Trim();

            return approvedBy.Length > 0
                && placedBy.Length > 0
                && !string.Equals(approvedBy, placedBy, StringComparison.Ordinal)
                && approvalRef.Length > 0;
        }

        if (string.Equals(context.Action, ActionDiscard, StringComparison.Ordinal))
        {
            var closingNote = (context.ClosingNote ?? "").Trim();
            return closingNote.Length >= 5;
        }

        return false;
    }

    private static BatchHoldResult Fail(ResultCode code, string fromStatus)
        => new()
        {
            Code = code,
            FromStatus = fromStatus,
            ToStatus = ""
        };
}
