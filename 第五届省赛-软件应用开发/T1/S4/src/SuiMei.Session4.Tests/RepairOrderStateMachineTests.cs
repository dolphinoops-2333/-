using SuiMei.Session4.Contracts;
using SuiMei.Session4.Services;
using Xunit;

namespace SuiMei.Session4.Tests;

public class RepairOrderStateMachineTests
{
    private readonly RepairOrderStateMachine _machine = new();

    [Fact]
    public void FullLifecycle_WithWaitingPartsAndRejection_Succeeds()
    {
        var r1 = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "REPORTED",
            RoleCode = "WORKSHOP_SUPERVISOR"
        }, "ACCEPT");
        Assert.Equal(ResultCode.Ok, r1.Code);
        Assert.Equal("ACCEPTED", r1.ToStatus);

        var r2 = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = r1.ToStatus,
            RoleCode = "EQUIPMENT_MANAGER",
            TechnicianId = "TECH-01",
            TechnicianCertified = true
        }, "ASSIGN");
        Assert.Equal(ResultCode.Ok, r2.Code);
        Assert.Equal("ASSIGNED", r2.ToStatus);

        var r3 = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = r2.ToStatus,
            RoleCode = "TECHNICIAN",
            TechnicianId = "TECH-01"
        }, "START");
        Assert.Equal(ResultCode.Ok, r3.Code);
        Assert.Equal("REPAIRING", r3.ToStatus);

        var r4 = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = r3.ToStatus,
            RoleCode = "SPARE_PARTS_KEEPER",
            Reason = "Bearing out of stock"
        }, "WAIT_PARTS");
        Assert.Equal(ResultCode.Ok, r4.Code);
        Assert.Equal("WAITING_PARTS", r4.ToStatus);

        var r5 = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = r4.ToStatus,
            RoleCode = "TECHNICIAN",
            PartsReady = true
        }, "RESUME");
        Assert.Equal(ResultCode.Ok, r5.Code);
        Assert.Equal("REPAIRING", r5.ToStatus);

        var r6 = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = r5.ToStatus,
            RoleCode = "TECHNICIAN"
        }, "SUBMIT_ACCEPTANCE");
        Assert.Equal(ResultCode.Ok, r6.Code);
        Assert.Equal("PENDING_ACCEPTANCE", r6.ToStatus);

        var r7 = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = r6.ToStatus,
            RoleCode = "WORKSHOP_SUPERVISOR",
            AcceptancePassed = false,
            Reason = "Vibration still above limit"
        }, "REJECT");
        Assert.Equal(ResultCode.Ok, r7.Code);
        Assert.Equal("REPAIRING", r7.ToStatus);

        var r8 = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = r7.ToStatus,
            RoleCode = "TECHNICIAN"
        }, "SUBMIT_ACCEPTANCE");
        Assert.Equal(ResultCode.Ok, r8.Code);

        var r9 = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = r8.ToStatus,
            RoleCode = "EQUIPMENT_MANAGER",
            AcceptancePassed = true
        }, "ACCEPT_CLOSE");
        Assert.Equal(ResultCode.Ok, r9.Code);
        Assert.Equal("PENDING_ACCEPTANCE", r9.FromStatus);
        Assert.Equal("CLOSED", r9.ToStatus);
    }

    [Fact]
    public void NullContextOrEmptyAction_ReturnsInvalidInput()
    {
        var rNullCtx = _machine.TryTransition(null, "ACCEPT");
        Assert.Equal(ResultCode.InvalidInput, rNullCtx.Code);
        Assert.Equal("", rNullCtx.FromStatus);
        Assert.Equal("", rNullCtx.ToStatus);

        var rNullAction = _machine.TryTransition(new RepairOrderContext { CurrentStatus = "REPORTED" }, null);
        Assert.Equal(ResultCode.InvalidInput, rNullAction.Code);
        Assert.Equal("REPORTED", rNullAction.FromStatus);
        Assert.Equal("", rNullAction.ToStatus);

        var rEmptyAction = _machine.TryTransition(new RepairOrderContext { CurrentStatus = "REPORTED" }, "");
        Assert.Equal(ResultCode.InvalidInput, rEmptyAction.Code);
        Assert.Equal("REPORTED", rEmptyAction.FromStatus);
        Assert.Equal("", rEmptyAction.ToStatus);
    }

    [Fact]
    public void ValidationOrder_StateCheckedBeforeRole_AndRoleCheckedBeforeGuard()
    {
        // Unknown status beats empty role
        var rUnknownStatus = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "UNKNOWN_STATUS",
            RoleCode = ""
        }, "ACCEPT");
        Assert.Equal(ResultCode.StateInvalid, rUnknownStatus.Code);
        Assert.Equal("UNKNOWN_STATUS", rUnknownStatus.FromStatus);
        Assert.Equal("", rUnknownStatus.ToStatus);

        // Unknown action beats empty role
        var rUnknownAction = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "REPORTED",
            RoleCode = ""
        }, "accept");
        Assert.Equal(ResultCode.StateInvalid, rUnknownAction.Code);

        // Illegal transition from CLOSED beats disallowed role
        var rIllegal = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "CLOSED",
            RoleCode = "TECHNICIAN"
        }, "CANCEL");
        Assert.Equal(ResultCode.StateInvalid, rIllegal.Code);

        // Disallowed role beats unsatisfied guard
        var rRoleBeforeGuard = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "ACCEPTED",
            RoleCode = "TECHNICIAN",
            TechnicianId = "",
            TechnicianCertified = false
        }, "ASSIGN");
        Assert.Equal(ResultCode.RoleNotAllowed, rRoleBeforeGuard.Code);
        Assert.Equal("ACCEPTED", rRoleBeforeGuard.FromStatus);
        Assert.Equal("", rRoleBeforeGuard.ToStatus);
    }

    [Fact]
    public void RoleComparison_IsOrdinalCaseSensitive_AndRejectsEmptyRole()
    {
        var rLower = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "REPORTED",
            RoleCode = "equipment_manager"
        }, "ACCEPT");
        Assert.Equal(ResultCode.RoleNotAllowed, rLower.Code);

        var rEmpty = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "REPORTED",
            RoleCode = ""
        }, "ACCEPT");
        Assert.Equal(ResultCode.RoleNotAllowed, rEmpty.Code);
    }

    [Fact]
    public void AdminRole_IsAllowedEverywhere_ButDoesNotBypassGuards()
    {
        var ok = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "ASSIGNED",
            RoleCode = "ADMIN",
            TechnicianId = "TECH-99"
        }, "START");
        Assert.Equal(ResultCode.Ok, ok.Code);
        Assert.Equal("REPAIRING", ok.ToStatus);

        var guardFail = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "WAITING_PARTS",
            RoleCode = "ADMIN",
            PartsReady = false
        }, "RESUME");
        Assert.Equal(ResultCode.GuardFailed, guardFail.Code);
        Assert.Equal("WAITING_PARTS", guardFail.FromStatus);
        Assert.Equal("", guardFail.ToStatus);
    }

    [Theory]
    [InlineData("REPORTED")]
    [InlineData("ACCEPTED")]
    [InlineData("ASSIGNED")]
    public void Cancel_AllowedBeforeRepairStarts_WhenReasonProvided(string status)
    {
        var ok = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = status,
            RoleCode = "WORKSHOP_SUPERVISOR",
            Reason = "Duplicate fault report"
        }, "CANCEL");
        Assert.Equal(ResultCode.Ok, ok.Code);
        Assert.Equal(status, ok.FromStatus);
        Assert.Equal("CANCELLED", ok.ToStatus);

        var missingReason = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = status,
            RoleCode = "WORKSHOP_SUPERVISOR",
            Reason = "   "
        }, "CANCEL");
        Assert.Equal(ResultCode.GuardFailed, missingReason.Code);
    }

    [Theory]
    [InlineData("REPAIRING")]
    [InlineData("WAITING_PARTS")]
    [InlineData("PENDING_ACCEPTANCE")]
    [InlineData("CLOSED")]
    [InlineData("CANCELLED")]
    public void Cancel_DisallowedOnceRepairStartedOrTerminal(string status)
    {
        var res = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = status,
            RoleCode = "ADMIN",
            Reason = "Attempt cancel"
        }, "CANCEL");
        Assert.Equal(ResultCode.StateInvalid, res.Code);
        Assert.Equal("", res.ToStatus);
    }

    [Fact]
    public void Guards_ForStartWaitPartsAcceptCloseAndReject_EnforcedStrictly()
    {
        var startNoTech = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "ASSIGNED",
            RoleCode = "TECHNICIAN",
            TechnicianId = ""
        }, "START");
        Assert.Equal(ResultCode.GuardFailed, startNoTech.Code);

        var waitNoReason = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "REPAIRING",
            RoleCode = "TECHNICIAN",
            Reason = ""
        }, "WAIT_PARTS");
        Assert.Equal(ResultCode.GuardFailed, waitNoReason.Code);

        var closeNotPassed = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "PENDING_ACCEPTANCE",
            RoleCode = "EQUIPMENT_MANAGER",
            AcceptancePassed = false
        }, "ACCEPT_CLOSE");
        Assert.Equal(ResultCode.GuardFailed, closeNotPassed.Code);

        var rejectWhenPassedTrue = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "PENDING_ACCEPTANCE",
            RoleCode = "EQUIPMENT_MANAGER",
            AcceptancePassed = true,
            Reason = "Should fail guard"
        }, "REJECT");
        Assert.Equal(ResultCode.GuardFailed, rejectWhenPassedTrue.Code);

        var rejectWithoutReason = _machine.TryTransition(new RepairOrderContext
        {
            CurrentStatus = "PENDING_ACCEPTANCE",
            RoleCode = "EQUIPMENT_MANAGER",
            AcceptancePassed = false,
            Reason = ""
        }, "REJECT");
        Assert.Equal(ResultCode.GuardFailed, rejectWithoutReason.Code);
    }
}
