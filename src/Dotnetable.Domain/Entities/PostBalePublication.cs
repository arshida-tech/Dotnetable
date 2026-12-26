namespace Dotnetable.Domain.Entities;

/// <summary>A row means this post has been sent to Bale at least once.</summary>
public class PostBalePublication
{
    public int PostID { get; set; }
    public string? MessageId { get; set; }
    public DateTime PublishedAt { get; set; }
    public virtual Post Post { get; set; } = null!;
}

