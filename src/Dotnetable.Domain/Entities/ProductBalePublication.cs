namespace Dotnetable.Domain.Entities;

/// <summary>A row means this product has been sent to Bale at least once.</summary>
public class ProductBalePublication
{
    public int ProductID { get; set; }
    public string? MessageId { get; set; }
    public DateTime PublishedAt { get; set; }
    public virtual Product Product { get; set; } = null!;
}

