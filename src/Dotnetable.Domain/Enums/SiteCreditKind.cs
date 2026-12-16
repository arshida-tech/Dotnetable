namespace Dotnetable.Domain.Enums;

/// <summary>Why a site's balance with website 1 changed.</summary>
public enum SiteCreditKind : byte
{
    /// <summary>The site paid website 1 through an online gateway.</summary>
    OnlineTopUp = 1,

    /// <summary>A website 1 manager added credit after an email confirmation code.</summary>
    ManualGrant = 2,

    /// <summary>Website 1 billed the site for a service (support, shared SMS, and similar).</summary>
    ServiceCharge = 3,
}

/// <summary>Lifecycle of an online top-up before the gateway has been verified.</summary>
public enum SiteCreditTopUpStatus : byte
{
    Pending = 0,
    Credited = 1,
    Failed = 2,
}
