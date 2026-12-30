// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>每人每版各有一个提醒和一个心意位置。结束后只保留版本用于防重放。</summary>
public sealed class PactGesture {
    public int Id { get; set; }
    public int RelationshipId { get; set; }
    public int PactId { get; set; }
    public int RevisionId { get; set; }
    public int ActorId { get; set; }
    public int PartnerId { get; set; }
    public bool IsGift { get; set; }
    public Guid? LetterId { get; set; }
    public bool Open { get; set; }
    public bool Accepted { get; set; }
    public int Version { get; set; }
}
