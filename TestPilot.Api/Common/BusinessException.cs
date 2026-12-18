namespace TestPilot.Api.Common;

internal enum FailureKind { Invalid, Missing, Conflict, Gone }

internal sealed class BusinessException(FailureKind kind, string message) : Exception(message)
{
    public FailureKind Kind { get; } = kind;
}
