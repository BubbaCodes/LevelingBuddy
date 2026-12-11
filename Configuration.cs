using Dalamud.Configuration;

namespace LevelingBuddy;

[System.Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public bool FollowCharacterWindow { get; set; } = true;
    public bool UseFood { get; set; } = true;
    public bool RareFood { get; set; }
    public bool IncludeFrontline { get; set; } = true;
    public bool AssumeRested { get; set; }
    public int OtherCombatBonusPercent { get; set; }
}
