namespace Bunyan.Domain;

/// <summary>أنواع الأحداث التي تُسجَّل في سجل التدقيق.</summary>
public enum AuditAction
{
    SetupCompleted = 0,
    SignedIn = 1,
    SignInFailed = 2,
    SignedOut = 3,
    PasswordChanged = 4,
    PasswordReset = 5,
    UserCreated = 6,
    UserActivated = 7,
    UserDeactivated = 8,
    UserRoleChanged = 9,
    RoleCreated = 10,
    RoleUpdated = 11,
    RoleDeleted = 12,
    DocumentPosted = 13,
    DocumentCancelled = 14,
    ProjectCreated = 15,
    ProjectUpdated = 16,
    ProjectStatusChanged = 17,
    CertificateCreated = 18,
    CertificateUpdated = 19,
    CertificateApproved = 20,
    CertificatePosted = 21,
    MovementCreated = 22,
    SupplierCreated = 23,
    PurchaseCreated = 24,
    PurchasePosted = 25,
    StoreItemCreated = 26,
    StoreDocumentCreated = 27,
    StoreDocumentPosted = 28,
    PaymentCreated = 29,
    ExpenseCreated = 30,
    EquipmentCreated = 31,
    EquipmentUsageRecorded = 32,
    EmployeeCreated = 33,
    PayrollRunCreated = 34,
    PayrollRunPosted = 35,
    ChequeRegistered = 36,
    ChequeSettled = 37,
    PeriodClosed = 38,
    PeriodReopened = 39,
    YearClosed = 40,
    BackupCreated = 41,
    BackupRestored = 42,
    PartyCreated = 43,
    PartyUpdated = 44,
    AccountCreated = 45,
    AccountUpdated = 46,
    PartyOpeningPosted = 47,
    CertificateCancelled = 48,
    PurchaseCancelled = 49,
    AttachmentUploaded = 50,
    AttachmentDeleted = 51,
    PaymentAllocationUpdated = 52,
    PaymentAllocationReleased = 53,
    PartyImported = 54,
    ApprovalPolicyChanged = 55,
    PurchaseApproved = 56,
    PurchaseRejected = 57,
}

/// <summary>
/// سجل تدقيق إضافي فقط: لا تعديل ولا حذف من التطبيق، والقاعدة تمنعهما بالـTriggers.
/// يحتفظ باسم المستخدم وقت الحدث، فلا يتغيّر السجل لو غيّر المستخدم اسمه أو حُذف.
/// </summary>
public sealed class AuditEntry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? CompanyId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public Guid? UserId { get; set; }
    public string UserName { get; set; } = "";
    public AuditAction Action { get; set; }
    public string EntityType { get; set; } = "";
    public Guid? EntityId { get; set; }
    public string Details { get; set; } = "";
}
