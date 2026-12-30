// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>每种游戏保留当前局。双手机共用 0 号位置，同屏局按开局账号单独保存。</summary>
public sealed class GameSession {
    public int RelationshipId { get; set; }
    public string Kind { get; set; } = "";
    public int LocalUserId { get; set; }
    public int CreatorId { get; set; }
    public int PartnerId { get; set; }
    public string RoundId { get; set; } = "";
    public int Version { get; set; }
    public bool Joined { get; set; }
    public int? RematchBy { get; set; }
    public string State { get; set; } = "";
    public string Photos { get; set; } = "[]";
    public long RevealUntilMs { get; set; }
}
