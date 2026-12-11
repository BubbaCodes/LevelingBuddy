using System;
using System.Collections.Generic;
using System.Linq;

namespace LevelingBuddy;

public sealed record PlayerProgress(uint JobId, string JobName, int Level, int Cap, long CurrentExp,
    long RequiredExp, bool IsCombat, bool IsLimited, int HighestCombatLevel, int ItemLevel,
    int? SyncedLevel = null)
{
    public long Remaining => Level >= Cap ? 0 : Math.Max(0, RequiredExp - CurrentExp);
    public bool CanRecommend => IsCombat && !IsLimited && Level < Cap && RequiredExp > 0;
    public int EffectiveLevel => SyncedLevel is > 0 ? Math.Min(Level, SyncedLevel.Value) : Level;
}

public sealed record EquippedExpBonus(uint ItemId, string Name, int Percent, int MaxLevel, uint IconId = 0);

public static class EquipmentExperience
{
    // Stable item IDs avoid localized name/description matching and similarly named ordinary gear.
    private static readonly Dictionary<uint, (int Percent, int MaxLevel)> Jewelry = new()
    {
        [14043] = (30, 30),  // Brand-new Ring
        [16039] = (30, 50),  // Ala Mhigan Earrings
        [24589] = (30, 70),  // Aetheryte Earring
        [31393] = (10, 80),  // Bozjan Earring
        [33648] = (30, 80),  // Menphina's Earring
        [41081] = (30, 90),  // Azeyma's Earrings
        [44410] = (30, 60),  // Neophyte's Ring
        [52439] = (30, 100), // Halone's Earring
    };

    public static EquippedExpBonus? Find(uint itemId, string localizedName, uint iconId = 0) =>
        Jewelry.TryGetValue(itemId, out var bonus)
            ? new(itemId, localizedName, bonus.Percent, bonus.MaxLevel, iconId)
            : null;

    public static int PercentAtLevel(IReadOnlyList<EquippedExpBonus> equipment, int effectiveLevel)
    {
        var total = 0;
        foreach (var item in equipment)
            if (effectiveLevel > 0 && effectiveLevel <= item.MaxLevel)
                total += item.Percent;
        return total;
    }
}

public sealed record DutyReward(uint Id, string Name, int RequiredLevel, int SyncedLevel,
    int RequiredItemLevel, bool Unlocked, IReadOnlyList<uint> BossExp);

public sealed record RouletteReward(byte Id, string Name, int RequiredLevel, int RequiredItemLevel,
    bool Unlocked, bool DailyComplete);

public readonly record struct BonusOptions(int FoodPercent, bool Rested, int OtherPercent, int CompanyPercent = 0);

public sealed record LevelingFood(uint ItemId, string Name, uint IconId, int Percent, bool HighQuality,
    int RequiredLevel, int Bag, int Slot);

public static class ExperienceBuffs
{
    public static uint FoodRow(ushort statusParam) =>
        statusParam >= 10000 ? (uint)(statusParam - 10000) : statusParam;

    public static int CompanyPercent(IEnumerable<ushort> parameters)
    {
        var strongest = 0;
        foreach (var parameter in parameters)
        {
            if (parameter is not (5 or 10 or 15))
                throw new InvalidOperationException($"Unsupported Heat of Battle strength: {parameter}.");
            strongest = Math.Max(strongest, parameter);
        }
        return strongest;
    }

    public static LevelingFood? BestFood(IEnumerable<LevelingFood> foods, int level) =>
        foods.Where(f => f.Percent > 0 && f.RequiredLevel <= level)
            .OrderByDescending(f => f.Percent)
            .ThenBy(f => f.HighQuality)
            .ThenBy(f => f.RequiredLevel)
            .ThenBy(f => f.Bag).ThenBy(f => f.Slot).FirstOrDefault();

    public static int InventoryTab(int displayIndex, int visibleSlots)
    {
        if (displayIndex is < 0 or >= 140 || visibleSlots is not (35 or 70 or 140))
            throw new ArgumentOutOfRangeException(nameof(displayIndex), "Invalid inventory display position or layout.");
        return displayIndex / visibleSlots;
    }
}

public sealed record Recommendation(uint Id, bool IsRoulette, string Name, long LowExp, long HighExp,
    string Basis, int EquipmentPercent = 0)
{
    public decimal Midpoint => ((decimal)LowExp + HighExp) / 2;
}

public static class LevelingMath
{
    // Observed total-run ranges, not the server's roulette bonus formula. See README sources.
    private static readonly Dictionary<byte, (decimal Low, decimal High)> RouletteFractions = new()
    {
        [1] = (0.40m, 0.50m),
        [2] = (0.15m, 0.25m),
        [3] = (0.33m, 0.66m),
        [6] = (0.10m, 0.40m),
        [7] = (0.50m, 0.66m),
        [15] = (0.50m, 0.66m),
        [17] = (0.05m, 0.10m),
    };

    public static bool ModelsRoulette(uint id) => id <= byte.MaxValue && RouletteFractions.ContainsKey((byte)id);

    // BattleClassIndex is -1 for jobs such as Bard that share EXP with a base class.
    public static bool IsCombatRole(int role) => role is >= 1 and <= 4;

    public static int ArmouryPercent(PlayerProgress player) =>
        player.IsCombat && !player.IsLimited && player.Level < player.HighestCombatLevel
            ? player.Level < 90 ? 100 : 50
            : 0;

    public static long BossExperience(IReadOnlyList<uint> bosses, int armouryPercent, BonusOptions options,
        int equipmentPercent = 0)
    {
        if (options.FoodPercent is not (0 or 3 or 4))
            throw new ArgumentOutOfRangeException(nameof(options), "Food must be 0%, 3%, or 4%.");
        if (options.OtherPercent is < 0 or > 1000 || armouryPercent < 0 || equipmentPercent < 0 ||
            options.CompanyPercent is not (0 or 5 or 10 or 15))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid combat EXP bonus.");

        var multiplier = (100m + armouryPercent) * (100m + options.CompanyPercent) / 10000m +
            (options.FoodPercent + equipmentPercent + (options.Rested ? 50 : 0) + options.OtherPercent) / 100m;
        long total = 0;
        foreach (var boss in bosses)
            total = checked(total + (long)decimal.Floor(boss * multiplier));
        return total;
    }

    public static IReadOnlyList<Recommendation> Rank(PlayerProgress player, IEnumerable<DutyReward> duties,
        IEnumerable<RouletteReward> roulettes, BonusOptions options, bool includeFrontline,
        IReadOnlyList<EquippedExpBonus>? equipment = null)
    {
        if (!player.CanRecommend || player.Cap > 100)
            return Array.Empty<Recommendation>();

        equipment ??= Array.Empty<EquippedExpBonus>();
        var result = new List<Recommendation>();
        foreach (var duty in duties)
        {
            if (!duty.Unlocked || duty.RequiredLevel > player.Level || duty.SyncedLevel < player.Level ||
                duty.RequiredItemLevel > player.ItemLevel)
                continue;
            var equipmentPercent = EquipmentExperience.PercentAtLevel(equipment, Math.Min(player.Level, duty.SyncedLevel));
            var exp = BossExperience(duty.BossExp, ArmouryPercent(player), options, equipmentPercent);
            if (exp > 0)
                result.Add(new(duty.Id, false, duty.Name, exp, exp,
                    "Game-data boss EXP + equipped jewelry + selected combat bonuses", equipmentPercent));
        }

        foreach (var roulette in roulettes)
        {
            if (!roulette.Unlocked || roulette.DailyComplete || roulette.RequiredLevel > player.Level ||
                roulette.RequiredItemLevel > player.ItemLevel || (!includeFrontline && roulette.Id == 7) ||
                !RouletteFractions.TryGetValue(roulette.Id, out var range))
                continue;
            result.Add(new(roulette.Id, true, roulette.Name,
                (long)decimal.Floor(player.RequiredExp * range.Low),
                (long)decimal.Floor(player.RequiredExp * range.High),
                "Coarse total-run range, including daily reward; food/buffs not modeled"));
        }

        return result.OrderByDescending(r => r.Midpoint)
            .ThenByDescending(r => r.LowExp).ThenBy(r => r.Name, StringComparer.Ordinal).ToArray();
    }

    public static long? RunsToNextLevel(long remaining, long expPerRun) =>
        remaining <= 0 ? 0 : expPerRun <= 0 ? null : 1 + (remaining - 1) / expPerRun;
}

public sealed class CharacterWindowFollow
{
    private bool wasVisible;
    public bool IsOpen { get; set; }

    public void Observe(bool visible, bool follow)
    {
        if (follow && visible != wasVisible)
            IsOpen = visible;
        wasVisible = visible;
    }

    public void Reset()
    {
        wasVisible = false;
        IsOpen = false;
    }
}
