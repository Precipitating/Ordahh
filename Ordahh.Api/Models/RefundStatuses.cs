namespace Ordahh.Api.Models;

public static class RefundStatuses
{
    public const string Pending = "pending";
    public const string RequiresAction = "requires_action";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Canceled = "canceled";

    // a new refund may be created only if none exists yet, or the last one is dead
    public static bool CanRetry(string? refundId, string? status) =>
        string.IsNullOrWhiteSpace(refundId) || status is Failed or Canceled;

    public static bool IsFinished(string? status) =>
        status is Succeeded or Failed or Canceled;
}