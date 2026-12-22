namespace ServerS1;

// 1.3 登录
public sealed record LoginRequest(string? Username, string? Password);

// 1.4.4 暂停原因（可选）
public sealed record PauseRequest(string? Reason);

// 1.5.1 报工
public sealed record ReportMaterialInput(string? LotNo, decimal? Qty);
public sealed record SubmitReportRequest(
    int? OperationId,
    int? BatchId,
    int? WorkstationId,
    DateTime? ReportTime,
    decimal? GoodQty,
    decimal? ReworkQty,
    decimal? ScrapQty,
    List<ReportMaterialInput>? MaterialLots);

// 1.5.2 报工冲销
public sealed record ReverseReportRequest(string? Reason);

// 1.6.2 创建领料申请
public sealed record MaterialIssueLineInput(int? MaterialId, string? LotNo, decimal? Qty);
public sealed record CreateMaterialIssueRequest(int? WorkOrderId, List<MaterialIssueLineInput>? Lines);

// 1.6.3 仓库发料
public sealed record WarehouseIssueLineInput(int? LineId, decimal? IssuedQty);
public sealed record WarehouseIssueRequest(List<WarehouseIssueLineInput>? Lines);

// 1.7.1 提交质检
public sealed record QcDefectInput(int? DefectCategoryId, int? Qty, int? SeverityId);
public sealed record SubmitQcRequest(
    string? InspectionType,
    int? WorkOrderId,
    string? BatchNo,
    string? LotNo,
    int? SampleSize,
    int? DefectQty,
    List<QcDefectInput>? Defects,
    DateTime? InspectedAt);

// 1.9.1 异常上报
public sealed record CreateExceptionRequest(
    int? ExceptionTypeId,
    int? WorkOrderId,
    string? BatchNo,
    int? WorkstationId,
    string? Description,
    List<string>? Attachments);

// 1.9.2 异常流转
public sealed record ExceptionTransitionRequest(
    string? Action,
    int? AssigneeEmployeeId,
    string? Note);
