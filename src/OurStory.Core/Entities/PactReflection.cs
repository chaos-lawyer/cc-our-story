// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>一人一年一页。只在当时的两位成员间共享。</summary>
public sealed class PactReflection {
    public int RelationshipId { get; set; }
    public int AuthorId { get; set; }
    public int PartnerId { get; set; }
    public int Year { get; set; }
    public string Kept { get; set; } = "";
    public string Easier { get; set; } = "";
    public string Wish { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public int Version { get; set; }
}
