namespace PaymentGateway.Domain.Enums;

public enum MerchantStatus
{
    Pending = 0,
    Active = 1,
    Suspended = 2,
    Closed = 3
}

public enum PaymentStatus
{
    Created = 0,
    RequiresAction = 1,
    Processing = 2,
    Authorized = 3,
    Captured = 4,
    Failed = 5,
    Cancelled = 6,
    PartiallyRefunded = 7,
    Refunded = 8
}

public enum PaymentOperationType
{
    Create = 0,
    Authorize = 1,
    Capture = 2,
    Cancel = 3,
    Refund = 4,
    Reconcile = 5,
    Verify = 6
}

public enum PaymentAttemptStatus
{
    Initiated = 0,
    Succeeded = 1,
    Failed = 2,
    Unknown = 3
}

public enum RefundStatus
{
    Created = 0,
    Pending = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4,
    Processing = 5
}

public enum IdempotencyStatus
{
    InProgress = 0,
    Completed = 1,
    Failed = 2
}

public enum ProviderEventSignatureStatus
{
    Valid = 0,
    Invalid = 1
}

public enum ProviderEventOutcome
{
    Received = 0,
    Processed = 1,
    IgnoredDuplicate = 2,
    Failed = 3
}

public enum WebhookEndpointStatus
{
    Active = 0,
    Paused = 1,
    Disabled = 2
}

public enum WebhookDeliveryStatus
{
    Pending = 0,
    Succeeded = 1,
    Retrying = 2,
    Failed = 3,
    DeadLettered = 4,
    Processing = 5
}

public enum OutboxMessageStatus
{
    Pending = 0,
    Processed = 1,
    Failed = 2,
    Processing = 3
}

public enum AdminRole
{
    SuperAdmin = 0,
    Admin = 1,
    Support = 2,
    ReadOnly = 3
}
