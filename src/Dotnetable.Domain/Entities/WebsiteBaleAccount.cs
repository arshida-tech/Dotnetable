namespace Dotnetable.Domain.Entities;

/// <summary>A Bale bot destination a website publishes through.</summary>
public class WebsiteBaleAccount
{
    public int WebsiteBaleAccountID { get; set; }
    public int WebsiteID { get; set; }
    public string Title { get; set; } = "";
    public string? LanguageCode { get; set; }
    public string BotToken { get; set; } = null!;
    public string ChatId { get; set; } = null!;
    public string? Username { get; set; }
    public bool IsActive { get; set; }
    public DateTime UpdatedAt { get; set; }
    public virtual Website Website { get; set; } = null!;
}

