using Dotnetable.Application.DTOs;

namespace Dotnetable.Application.Interfaces;

public interface IBaleAccountService
{
    Task<TelegramAccountStatus> GetAsync(int websiteId, CancellationToken ct = default);
    Task<IReadOnlyList<TelegramAccountStatus>> ListAsync(int websiteId, CancellationToken ct = default);
    Task<TelegramAccountStatus> SaveAsync(int websiteId, TelegramAccountInput input, CancellationToken ct = default);
    Task DisconnectAsync(int websiteId, int accountId, CancellationToken ct = default);
}
