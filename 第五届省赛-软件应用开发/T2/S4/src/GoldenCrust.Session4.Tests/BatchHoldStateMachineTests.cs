using GoldenCrust.Session4.Contracts;
using GoldenCrust.Session4.Services;
using Xunit;

namespace GoldenCrust.Session4.Tests;

public sealed class BatchHoldStateMachineTests
{
    private readonly BatchHoldStateMachine _sut = new();

    private static BatchHoldContext CreateContext(
        string status,
        string action,
        string role,
        string reason = "",
        string approvedBy = "",
        string placedBy = "",
        string approvalReference = "",
        string closingNote = "")
        => new()
        {
            CurrentStatus = status,
            Action = action,
            RoleCode = role,
            Reason = reason,
            ApprovedBy = approvedBy,
            PlacedBy = placedBy,
            ApprovalReference = approvalReference,
            ClosingNote = closingNote
        };

    [Fact]
    public void PlaceHold_FromReleased_WithExactTenCharTrimmedReason_Succeeds()
    {
        var result = _sut.TryTransition(
            CreateContext("RELEASED", "PLACE_HOLD", "QUALITY_MANAGER", reason: "  1234567890  "));

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal("RELEASED", result.FromStatus);
        Assert.Equal("HELD", result.ToStatus);
    }

    [Fact]
    public void Discard_FromHeldAndReleased_WithFiveCharClosingNote_Succeeds()
    {
        var fromHeld = _sut.TryTransition(
            CreateContext("HELD", "DISCARD", "STORE_MANAGER", closingNote: "  Bin01 "));
        var fromReleased = _sut.TryTransition(
            CreateContext("RELEASED", "DISCARD", "ADMIN", closingNote: "Bin02"));

        Assert.Equal(ResultCode.Ok, fromHeld.Code);
        Assert.Equal("HELD", fromHeld.FromStatus);
        Assert.Equal("DISCARDED", fromHeld.ToStatus);

        Assert.Equal(ResultCode.Ok, fromReleased.Code);
        Assert.Equal("RELEASED", fromReleased.FromStatus);
        Assert.Equal("DISCARDED", fromReleased.ToStatus);
    }

    [Fact]
    public void Release_SameApproverAsPlacer_FailsSeparationOfDutiesGuard()
    {
        var result = _sut.TryTransition(
            CreateContext("HELD", "RELEASE", "STORE_MANAGER",
                approvedBy: " E0010 ",
                placedBy: "E0010",
                approvalReference: "REF-001"));

        Assert.Equal(ResultCode.GuardFailed, result.Code);
        Assert.Equal("HELD", result.FromStatus);
        Assert.Equal("", result.ToStatus);
    }

    [Fact]
    public void Release_MissingPlacedByOrApprovedBy_FailsGuard()
    {
        var noPlacer = _sut.TryTransition(
            CreateContext("HELD", "RELEASE", "QUALITY_MANAGER",
                approvedBy: "E0001", placedBy: "   ", approvalReference: "REF-002"));
        var noApprover = _sut.TryTransition(
            CreateContext("HELD", "RELEASE", "QUALITY_MANAGER",
                approvedBy: "", placedBy: "E0002", approvalReference: "REF-002"));

        Assert.Equal(ResultCode.GuardFailed, noPlacer.Code);
        Assert.Equal(ResultCode.GuardFailed, noApprover.Code);
    }

    [Fact]
    public void QcChecker_CannotReleaseOrDiscard_ReturnsRoleNotAllowed()
    {
        var release = _sut.TryTransition(
            CreateContext("HELD", "RELEASE", "QC_CHECKER",
                approvedBy: "E0001", placedBy: "E0002", approvalReference: "REF-003"));
        var discard = _sut.TryTransition(
            CreateContext("HELD", "DISCARD", "QC_CHECKER", closingNote: "Spoiled batch"));

        Assert.Equal(ResultCode.RoleNotAllowed, release.Code);
        Assert.Equal("", release.ToStatus);
        Assert.Equal(ResultCode.RoleNotAllowed, discard.Code);
        Assert.Equal("", discard.ToStatus);
    }

    [Fact]
    public void ValidationOrder_EmptyActionBeatsInvalidStatus_AndStateInvalidBeatsRoleNotAllowed()
    {
        var emptyAction = _sut.TryTransition(CreateContext("UNKNOWN", "", ""));
        var invalidStatus = _sut.TryTransition(CreateContext("UNKNOWN", "PLACE_HOLD", ""));
        var invalidAction = _sut.TryTransition(CreateContext("NORMAL", "HOLD", ""));
        var disallowedTransition = _sut.TryTransition(CreateContext("NORMAL", "RELEASE", ""));
        var emptyRole = _sut.TryTransition(CreateContext("NORMAL", "PLACE_HOLD", ""));
        var roleBeforeGuard = _sut.TryTransition(CreateContext("HELD", "DISCARD", "QC_CHECKER", closingNote: "no"));

        Assert.Equal(ResultCode.InvalidInput, emptyAction.Code);
        Assert.Equal("UNKNOWN", emptyAction.FromStatus);
        Assert.Equal(ResultCode.StateInvalid, invalidStatus.Code);
        Assert.Equal(ResultCode.StateInvalid, invalidAction.Code);
        Assert.Equal(ResultCode.StateInvalid, disallowedTransition.Code);
        Assert.Equal(ResultCode.RoleNotAllowed, emptyRole.Code);
        Assert.Equal(ResultCode.RoleNotAllowed, roleBeforeGuard.Code);
    }

    [Fact]
    public void CaseSensitiveCodes_LowercaseStatusActionOrRole_Rejected()
    {
        var lowerStatus = _sut.TryTransition(CreateContext("normal", "PLACE_HOLD", "QC_CHECKER", reason: "Valid long reason"));
        var lowerAction = _sut.TryTransition(CreateContext("NORMAL", "place_hold", "QC_CHECKER", reason: "Valid long reason"));
        var lowerRole = _sut.TryTransition(CreateContext("NORMAL", "PLACE_HOLD", "qc_checker", reason: "Valid long reason"));

        Assert.Equal(ResultCode.StateInvalid, lowerStatus.Code);
        Assert.Equal(ResultCode.StateInvalid, lowerAction.Code);
        Assert.Equal(ResultCode.RoleNotAllowed, lowerRole.Code);
    }

    [Fact]
    public void NullGuardStrings_TreatedAsEmptyAndReturnGuardFailed()
    {
        var ctx = new BatchHoldContext
        {
            CurrentStatus = "HELD",
            Action = "DISCARD",
            RoleCode = "ADMIN",
            ClosingNote = null!
        };

        var result = _sut.TryTransition(ctx);

        Assert.Equal(ResultCode.GuardFailed, result.Code);
        Assert.Equal("HELD", result.FromStatus);
        Assert.Equal("", result.ToStatus);
    }
}
