namespace Dotnetable.Infrastructure.Social;

/// <summary>Bale implements the Telegram Bot API with its own API host.</summary>
public sealed class BaleBotClient(HttpClient http) : TelegramBotClient(http, "https://tapi.bale.ai", supportsLinkPreviewOptions: false, useHtml: false), IBaleBot;
