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
    NotAuthenticated,
    NotAuthorized,
    InvalidCredentials,
    AccountLocked,
    AccountInactive,
    SetupRequired,
    SetupAlreadyComplete,
    WeakPassword,
    UserNameTaken,
}

public sealed class BunyanException(BunyanError error, string message) : Exception(message)
{
    public BunyanError Error { get; } = error;
}
