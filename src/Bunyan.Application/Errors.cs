namespace Bunyan.Application;

public enum BunyanError
{
    InvalidRequest,
    NotFound,
    PeriodNotOpen,
    AccountNotPostable,
    ProjectMismatch,
    CompanyMismatch,
    DuplicateOperation,
    AlreadyCancelled,
}

public sealed class BunyanException(BunyanError error, string message) : Exception(message)
{
    public BunyanError Error { get; } = error;
}
