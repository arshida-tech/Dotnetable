using Dotnetable.Application.DTOs;

namespace Dotnetable.Application.Interfaces;

/// <summary>
/// The account each website keeps with website 1: online top-up, manual credit (email code required),
/// and charges for services such as annual support or shared SMS.
/// </summary>
public interface ISiteCreditService
{
    Task<SiteCreditBalanceDto> GetBalanceAsync(int websiteId, CancellationToken ct = default);

    Task<IReadOnlyList<SiteCreditEntryDto>> GetEntriesAsync(int websiteId, int take = 50, CancellationToken ct = default);

    /// <summary>Every website except website 1, with its current balance (zero when it has no account yet).</summary>
    Task<IReadOnlyList<SiteCreditAccountRowDto>> ListAccountsAsync(CancellationToken ct = default);

    /// <summary>
    /// Starts a payment on website 1's gateway. The payer is sent to <paramref name="returnUrl"/>,
    /// which should be this site's admin return page. Money is credited only after server-side verify.
    /// </summary>
    Task<GatewayInitiateResult> StartTopUpAsync(
        int websiteId, int memberId, decimal amount, int gatewayId, string returnUrl, CancellationToken ct = default);

    /// <summary>
    /// Verifies a gateway return, or the site's newest pending top-up when <paramref name="authority"/> is empty.
    /// A repeated call credits the account once.
    /// </summary>
    Task<SiteCreditMutationResult> CompleteTopUpAsync(
        int callerWebsiteId, bool callerIsMaster, string? authority, CancellationToken ct = default);

    Task<bool> IsSiteCreditPaymentAsync(int paymentId, CancellationToken ct = default);

    /// <summary>Credits a top-up whose payment row is already marked paid. Safe to call twice.</summary>
    Task ApplyVerifiedPaymentAsync(int paymentId, CancellationToken ct = default);

    /// <summary>Mails a one-time code to website 1's managers. The amount in the draft cannot be changed afterwards.</summary>
    Task<SiteCreditGrantSendResult> SendGrantCodeAsync(
        int actorWebsiteId, int targetWebsiteId, decimal amount, string description, CancellationToken ct = default);

    /// <summary>Applies the exact amount stored when the code was sent. The caller's form amount is ignored.</summary>
    Task<SiteCreditMutationResult> ApplyGrantAsync(
        int actorWebsiteId, int actorMemberId, string challengeId, string code, CancellationToken ct = default);

    /// <summary>
    /// Bills a site. The balance may go negative so the debt stays visible until they top up.
    /// Other features (shared SMS, support renewal) should call this rather than editing the balance.
    /// </summary>
    Task<SiteCreditMutationResult> ChargeAsync(
        int actorWebsiteId, int actorMemberId, int targetWebsiteId, decimal amount, string serviceKey, string description,
        CancellationToken ct = default);
}
