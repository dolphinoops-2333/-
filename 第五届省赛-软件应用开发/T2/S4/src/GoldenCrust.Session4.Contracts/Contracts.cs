using System;
using System.Collections.Generic;

namespace GoldenCrust.Session4.Contracts
{
    public enum ResultCode
    {
        Ok = 0,
        InvalidInput = 1,
        InvalidWindow = 2,
        StateInvalid = 3,
        RoleNotAllowed = 4,
        GuardFailed = 5,
        StandardNotFound = 6,
        ShelfLifeExpired = 7
    }

    // ----- Module A: batch hold state machine -----

    public sealed class BatchHoldContext
    {
        public string CurrentStatus { get; set; } = "";
        public string Action { get; set; } = "";
        public string RoleCode { get; set; } = "";
        public string Reason { get; set; } = "";
        public string ApprovedBy { get; set; } = "";
        public string PlacedBy { get; set; } = "";
        public string ApprovalReference { get; set; } = "";
        public string ClosingNote { get; set; } = "";
    }

    public sealed class BatchHoldResult
    {
        public ResultCode Code { get; set; }
        public string FromStatus { get; set; } = "";
        public string ToStatus { get; set; } = "";
    }

    public interface IBatchHoldStateMachine
    {
        BatchHoldResult TryTransition(BatchHoldContext? context);
    }

    // ----- Module B: shelf-life standard resolver -----

    public sealed class ShelfLifeStandardRecord
    {
        public string ProductCode { get; set; } = "";
        public string CategoryCode { get; set; } = "";
        public string StorageZone { get; set; } = "";
        public DateTime EffectiveFrom { get; set; }
        public DateTime? EffectiveTo { get; set; }
        public int VersionNumber { get; set; }
        public bool IsActive { get; set; }
        public string CreatedBy { get; set; } = "";
        public string ApprovedBy { get; set; } = "";
        public decimal SellableHours { get; set; }
        public decimal MarkdownAfterHours { get; set; }
        public string DisplayText { get; set; } = "";
    }

    public sealed class ShelfLifeResolveInput
    {
        public string ProductCode { get; set; } = "";
        public string CategoryCode { get; set; } = "";
        public string StorageZone { get; set; } = "";
        public DateTime EffectiveDate { get; set; }
    }

    public sealed class ShelfLifeResolveResult
    {
        public ResultCode Code { get; set; }
        public decimal SellableHours { get; set; }
        public decimal MarkdownAfterHours { get; set; }
        public string DisplayText { get; set; } = "";
        public int VersionNumber { get; set; }
    }

    public interface IShelfLifeStandardResolver
    {
        ShelfLifeResolveResult Resolve(
            ShelfLifeResolveInput? input,
            IReadOnlyList<ShelfLifeStandardRecord>? standards);
    }

    // ----- Module C: freshness markdown evaluator -----

    public sealed class FreshnessMarkdownInput
    {
        public DateTime BakedAt { get; set; }
        public DateTime ReferenceAt { get; set; }
        public decimal SellableHours { get; set; }
        public decimal MarkdownAfterHours { get; set; }
    }

    public sealed class FreshnessMarkdownResult
    {
        public ResultCode Code { get; set; }
        public decimal ElapsedHours { get; set; }
        public decimal RemainingHours { get; set; }
        public string Verdict { get; set; } = "";
        public int MarkdownPercent { get; set; }
    }

    public interface IFreshnessMarkdownEvaluator
    {
        FreshnessMarkdownResult Evaluate(FreshnessMarkdownInput? input);
    }

    // ----- Module D: exception response calculator -----

    public sealed class ExceptionRecord
    {
        public string ExceptionNo { get; set; } = "";
        public string Severity { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime? AcknowledgedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public string ReportedBy { get; set; } = "";
        public string ClosedBy { get; set; } = "";
        public string CloseApprovedBy { get; set; } = "";
    }

    public sealed class ExceptionResponseInput
    {
        public DateTime WindowStart { get; set; }
        public DateTime WindowEnd { get; set; }
        public decimal TargetAcknowledgeMinutes { get; set; }
        public decimal TargetCloseMinutes { get; set; }
        public IReadOnlyList<ExceptionRecord>? Exceptions { get; set; } = new List<ExceptionRecord>();
    }

    public sealed class ExceptionResponseResult
    {
        public ResultCode Code { get; set; }
        public int ExceptionCount { get; set; }
        public int AcknowledgedCount { get; set; }
        public int ClosedCount { get; set; }
        public int OpenCount { get; set; }
        public int WithinTargetAckCount { get; set; }
        public int ClosedWithinTargetCount { get; set; }
        public int EscalatedCount { get; set; }
        public decimal AverageAckMinutes { get; set; }
        public decimal P90AckMinutes { get; set; }
        public decimal ComplianceRate { get; set; }
    }

    public interface IExceptionResponseCalculator
    {
        ExceptionResponseResult Calculate(ExceptionResponseInput? input);
    }
}
