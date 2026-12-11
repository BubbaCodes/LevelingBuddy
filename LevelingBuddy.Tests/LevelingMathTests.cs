using System;
using Xunit;

namespace LevelingBuddy.Tests;

public sealed class LevelingMathTests
{
    private static PlayerProgress Player(int level = 91) =>
        new(19, "Paladin", level, 100, 100, 10_000_000, true, false, 100, 650);

    [Fact]
    public void FoodIsAdditiveWithArmouryAndRoundedPerBoss()
    {
        uint[] bosses = [101, 101, 101];
        Assert.Equal(453, LevelingMath.BossExperience(bosses, 50, new(0, false, 0)));
        Assert.Equal(462, LevelingMath.BossExperience(bosses, 50, new(3, false, 0)));
        Assert.Equal(465, LevelingMath.BossExperience(bosses, 50, new(4, false, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => LevelingMath.BossExperience(bosses, 50, new(7, false, 0)));
    }

    [Fact]
    public void RanksTotalCompletionExpAndFiltersIneligibleDuties()
    {
        DutyReward[] duties =
        [
            new(1, "Eligible", 91, 92, 630, true, new uint[] { 1000 }),
            new(2, "Locked", 91, 92, 630, false, new uint[] { 99999999 }),
            new(3, "Too high", 93, 94, 630, true, new uint[] { 99999999 }),
            new(4, "Over synced", 89, 90, 630, true, new uint[] { 99999999 }),
            new(5, "Gear too low", 91, 92, 700, true, new uint[] { 99999999 }),
        ];
        RouletteReward[] roulettes =
        [
            new(1, "Leveling", 16, 0, true, false),
            new(3, "Already done", 50, 0, true, true),
        ];
        var ranked = LevelingMath.Rank(Player(), duties, roulettes, new(3, false, 0), true);
        Assert.Equal(2, ranked.Count);
        Assert.Equal("Leveling", ranked[0].Name);
        Assert.Equal(4_000_000, ranked[0].LowExp);
        Assert.Equal(5_000_000, ranked[0].HighExp);
        Assert.Equal(1530, ranked[1].LowExp);
    }

    [Fact]
    public void FoodDoesNotMultiplyRouletteTotalsAndCompletedDailyDoesNotRepeat()
    {
        RouletteReward[] roulettes = [new(1, "Leveling", 16, 0, true, false)];
        var off = Assert.Single(LevelingMath.Rank(Player(), [], roulettes, new(0, false, 0), true));
        var on = Assert.Single(LevelingMath.Rank(Player(), [], roulettes, new(4, true, 15, 15), true));
        Assert.Equal(off, on);
        Assert.Empty(LevelingMath.Rank(Player(), [], [roulettes[0] with { DailyComplete = true }], default, true));
        Assert.Single(LevelingMath.Rank(Player(), [], roulettes, default, true));
    }

    [Fact]
    public void FoodCanChangeTheHighestExpRecommendation()
    {
        var player = Player() with { RequiredExp = 10_000 };
        DutyReward[] duties = [new(1, "Dungeon", 91, 92, 630, true, new uint[] { 2960 })];
        RouletteReward[] roulettes = [new(1, "Leveling", 16, 0, true, false)];
        var noFood = LevelingMath.Rank(player, duties, roulettes, default, true);
        var food = LevelingMath.Rank(player, duties, roulettes, new(3, false, 0), true);
        Assert.True(noFood[0].IsRoulette);
        Assert.False(food[0].IsRoulette);
        Assert.Equal(4528, food[0].LowExp);
    }

    [Theory]
    [InlineData(0, 100, 2000)]
    [InlineData(5, 100, 2100)]
    [InlineData(10, 100, 2200)]
    [InlineData(15, 100, 2300)]
    [InlineData(5, 50, 1575)]
    [InlineData(10, 50, 1650)]
    [InlineData(15, 50, 1725)]
    [InlineData(15, 0, 1150)]
    public void CompanyBuffMultipliesBaseAndArmouryOnly(int company, int armoury, long expected)
    {
        Assert.Equal(expected, LevelingMath.BossExperience([1000], armoury, new(0, false, 0, company)));
    }

    [Fact]
    public void CompanyBuffDoesNotMultiplyOtherBonusesAndRoundsPerBoss()
    {
        Assert.Equal(771, LevelingMath.BossExperience([101, 101, 101], 50, new(3, true, 7, 10), 30));
        Assert.Equal(15, ExperienceBuffs.CompanyPercent([5, 15, 10, 15]));
        Assert.Equal(0, ExperienceBuffs.CompanyPercent([]));
        Assert.Throws<InvalidOperationException>(() => ExperienceBuffs.CompanyPercent([10, 7]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LevelingMath.BossExperience([1000], 50, new(3, false, 0, 7)));
    }

    [Fact]
    public void CompanyBuffChangesDungeonRankingWithoutChangingTheRouletteRange()
    {
        var player = Player() with { RequiredExp = 10_000 };
        DutyReward[] duties = [new(1, "Dungeon", 91, 92, 630, true, new uint[] { 2960 })];
        RouletteReward[] roulettes = [new(1, "Leveling", 16, 0, true, false)];
        var off = LevelingMath.Rank(player, duties, roulettes, default, true);
        var on = LevelingMath.Rank(player, duties, roulettes, new(0, false, 0, 10), true);
        Assert.True(off[0].IsRoulette);
        Assert.False(on[0].IsRoulette);
        Assert.Equal(4884, on[0].LowExp);
        Assert.Equal(off[0], on[1]);
        Assert.Equal(off, LevelingMath.Rank(player, duties, roulettes, default, true));
    }

    [Theory]
    [InlineData(173, 10173, 173u)]
    [InlineData(274, 10274, 274u)]
    public void NormalAndHqMealStatusesResolveTheSameFoodRow(ushort normal, ushort hq, uint row)
    {
        Assert.Equal(row, ExperienceBuffs.FoodRow(normal));
        Assert.Equal(row, ExperienceBuffs.FoodRow(hq));
    }

    [Fact]
    public void FoodSelectionPrefersExpThenPreservesHqAndIgnoresUnusableFood()
    {
        var ordinary = new LevelingFood(4650, "Boiled Egg", 1, 3, false, 1, 0, 0);
        var rare = new LevelingFood(20931, "Fat Choco Choco", 2, 4, true, 1, 3, 30);
        Assert.Equal(rare, ExperienceBuffs.BestFood([ordinary, rare], 20));
        var nqRare = rare with { HighQuality = false, Bag = 2 };
        Assert.Equal(nqRare, ExperienceBuffs.BestFood([rare, nqRare], 20));
        Assert.Equal(ordinary, ExperienceBuffs.BestFood([ordinary, rare with { RequiredLevel = 21 }], 20));
        Assert.Null(ExperienceBuffs.BestFood([rare with { RequiredLevel = 21 }], 20));
        Assert.Null(ExperienceBuffs.BestFood([], 20));
        Assert.Null(ExperienceBuffs.BestFood([ordinary with { Percent = 0 }], 20));
    }

    [Fact]
    public void EqualExpFoodSelectionUsesLevelThenStableBagSlotOrder()
    {
        var food = new LevelingFood(1, "Meal", 1, 3, false, 1, 0, 3);
        Assert.Equal(food, ExperienceBuffs.BestFood([
            food with { RequiredLevel = 20, Slot = 0 },
            food with { Bag = 1, Slot = 0 },
            food with { Slot = 4 }, food], 20));
    }

    [Theory]
    [InlineData(34, 35, 0)]
    [InlineData(35, 35, 1)]
    [InlineData(69, 70, 0)]
    [InlineData(70, 70, 1)]
    [InlineData(139, 35, 3)]
    [InlineData(139, 70, 1)]
    [InlineData(139, 140, 0)]
    public void SortedDisplayPositionSelectsThePageForEachInventoryLayout(int position, int slots, int tab)
    {
        Assert.Equal(tab, ExperienceBuffs.InventoryTab(position, slots));
    }

    [Fact]
    public void LockedUnderleveledAndUndergearedRoulettesAreNotRanked()
    {
        RouletteReward[] roulettes =
        [
            new(1, "Locked", 16, 0, false, false),
            new(3, "Too high", 99, 0, true, false),
            new(15, "Undergeared", 50, 700, true, false),
        ];
        Assert.Empty(LevelingMath.Rank(Player(), [], roulettes, default, true));
    }

    [Theory]
    [InlineData(14043u, 30, 30)]
    [InlineData(16039u, 50, 30)]
    [InlineData(24589u, 70, 30)]
    [InlineData(31393u, 80, 10)]
    [InlineData(33648u, 80, 30)]
    [InlineData(41081u, 90, 30)]
    [InlineData(44410u, 60, 30)]
    [InlineData(52439u, 100, 30)]
    public void JewelryAppliesThroughItsInclusiveLevelLimit(uint itemId, int limit, int percent)
    {
        var item = Assert.IsType<EquippedExpBonus>(EquipmentExperience.Find(itemId, "Localized item name"));
        Assert.Equal(percent, EquipmentExperience.PercentAtLevel([item], limit));
        Assert.Equal(0, EquipmentExperience.PercentAtLevel([item], limit + 1));
        Assert.Equal(percent, EquipmentExperience.PercentAtLevel([item], 18));
    }

    [Fact]
    public void EquippedRingsAndEarringStackAndReactivateWithLevelSync()
    {
        EquippedExpBonus[] equipment =
        [
            EquipmentExperience.Find(14043, "Brand-new Ring")!,
            EquipmentExperience.Find(44410, "Neophyte's Ring")!,
            EquipmentExperience.Find(41081, "Azeyma's Earrings")!,
        ];
        Assert.Equal(90, EquipmentExperience.PercentAtLevel(equipment, 30));
        Assert.Equal(60, EquipmentExperience.PercentAtLevel(equipment, 31));
        Assert.Equal(30, EquipmentExperience.PercentAtLevel(equipment, 61));
        Assert.Equal(0, EquipmentExperience.PercentAtLevel(equipment, 91));
        var synced = Player() with { SyncedLevel = 30 };
        Assert.Equal(90, EquipmentExperience.PercentAtLevel(equipment, synced.EffectiveLevel));
    }

    [Fact]
    public void JewelryStacksAdditivelyWithFoodAndArmouryBeforeBossRounding()
    {
        Assert.Equal(552, LevelingMath.BossExperience([101, 101, 101], 50, new(3, false, 0), 30));
    }

    [Fact]
    public void EquippingAndRemovingJewelryChangesTheRecommendedDuty()
    {
        var player = Player(20) with { RequiredExp = 6000 };
        DutyReward[] duties = [new(1, "Dungeon", 20, 23, 0, true, new uint[] { 1000 })];
        RouletteReward[] roulettes = [new(1, "Leveling", 16, 0, true, false)];
        EquippedExpBonus[] equipment =
        [
            EquipmentExperience.Find(14043, "Brand-new Ring")!,
            EquipmentExperience.Find(44410, "Neophyte's Ring")!,
            EquipmentExperience.Find(41081, "Azeyma's Earrings")!,
        ];
        var without = LevelingMath.Rank(player, duties, roulettes, default, true);
        var equipped = LevelingMath.Rank(player, duties, roulettes, default, true, equipment);
        var removed = LevelingMath.Rank(player, duties, roulettes, default, true, []);
        Assert.True(without[0].IsRoulette);
        Assert.False(equipped[0].IsRoulette);
        Assert.Equal(2900, equipped[0].LowExp);
        Assert.Equal(90, equipped[0].EquipmentPercent);
        Assert.Equal(without[0], equipped[1]);
        Assert.Equal(without, removed);
    }

    [Fact]
    public void CurrentSyncDoesNotApplyExpiredJewelryToTheNextHigherLevelDuty()
    {
        var player = Player() with { SyncedLevel = 18 };
        var earring = EquipmentExperience.Find(41081, "Azeyma's Earrings")!;
        DutyReward[] duties = [new(1, "Level 91 dungeon", 91, 92, 630, true, new uint[] { 1000 })];
        var result = Assert.Single(LevelingMath.Rank(player, duties, [], default, true, [earring]));
        Assert.Equal(30, EquipmentExperience.PercentAtLevel([earring], player.EffectiveLevel));
        Assert.Equal(0, result.EquipmentPercent);
        Assert.Equal(1500, result.LowExp);
        Assert.Null(EquipmentExperience.Find(19183, "Ala Mhigan Earrings of Fending"));
    }

    [Fact]
    public void JobSwitchChangesArmouryEligibilityAndRequiredLevel()
    {
        DutyReward[] duties = [new(1, "Dungeon", 91, 92, 630, true, new uint[] { 1000 })];
        Assert.Single(LevelingMath.Rank(Player(), duties, [], default, true));
        Assert.Empty(LevelingMath.Rank(Player(89), duties, [], default, true));
        Assert.Equal(100, LevelingMath.ArmouryPercent(Player(89)));
        Assert.Equal(50, LevelingMath.ArmouryPercent(Player(90)));
        Assert.Equal(0, LevelingMath.ArmouryPercent(Player() with { HighestCombatLevel = 91 }));
    }

    [Fact]
    public void UnsupportedJobsCapsAndFrontlinePreferenceAreRespected()
    {
        RouletteReward[] roulettes = [new(7, "Frontline", 30, 0, true, false)];
        Assert.Empty(LevelingMath.Rank(Player(), [], roulettes, default, false));
        Assert.Single(LevelingMath.Rank(Player(), [], roulettes, default, true));
        Assert.Empty(LevelingMath.Rank(Player(100), [], roulettes, default, true));
        Assert.Empty(LevelingMath.Rank(Player() with { IsLimited = true }, [], roulettes, default, true));
        Assert.Empty(LevelingMath.Rank(Player() with { IsCombat = false }, [], roulettes, default, true));
        Assert.Empty(LevelingMath.Rank(Player() with { Cap = 110 }, [], roulettes, default, true));
    }

    [Theory]
    [InlineData(23u, "Bard", 3)]
    [InlineData(19u, "Paladin", 1)]
    [InlineData(20u, "Monk", 2)]
    [InlineData(28u, "Scholar", 4)]
    public void SharedExpCombatJobsReceiveDutyRecommendations(uint jobId, string name, int role)
    {
        var player = Player() with
        {
            JobId = jobId,
            JobName = name,
            IsCombat = LevelingMath.IsCombatRole(role),
        };
        DutyReward[] duties = [new(1, "Dungeon", 91, 92, 630, true, new uint[] { 1000 })];
        var recommendation = Assert.Single(LevelingMath.Rank(player, duties, [], default, true));
        Assert.Equal(1500, recommendation.LowExp);
        Assert.True(player.CanRecommend);
    }

    [Fact]
    public void NoncombatRolesAndLimitedJobsRemainExcluded()
    {
        var crafter = Player() with { IsCombat = LevelingMath.IsCombatRole(0) };
        var limited = Player() with { IsCombat = LevelingMath.IsCombatRole(3), IsLimited = true };
        DutyReward[] duties = [new(1, "Dungeon", 91, 92, 630, true, new uint[] { 1000 })];
        Assert.Empty(LevelingMath.Rank(crafter, duties, [], default, true));
        Assert.Empty(LevelingMath.Rank(limited, duties, [], default, true));
        Assert.Equal(0, LevelingMath.ArmouryPercent(crafter));
        Assert.Equal(0, LevelingMath.ArmouryPercent(limited));
    }

    [Fact]
    public void RemainingAndRepeatCountsHandleExactBoundaries()
    {
        Assert.Equal(9_999_900, Player().Remaining);
        Assert.Equal(0, Player(100).Remaining);
        Assert.Equal(1, LevelingMath.RunsToNextLevel(100, 100));
        Assert.Equal(2, LevelingMath.RunsToNextLevel(101, 100));
        Assert.Null(LevelingMath.RunsToNextLevel(100, 0));
        Assert.Equal(0, LevelingMath.RunsToNextLevel(0, 100));
    }

    [Fact]
    public void CharacterWindowFollowsEdgesWithoutReopeningAfterManualClose()
    {
        var window = new CharacterWindowFollow();
        window.Observe(true, true);
        Assert.True(window.IsOpen);
        window.IsOpen = false;
        window.Observe(true, true);
        Assert.False(window.IsOpen);
        window.Observe(false, true);
        window.Observe(true, true);
        Assert.True(window.IsOpen);
        window.Observe(false, true);
        Assert.False(window.IsOpen);
        window.IsOpen = true;
        window.Observe(true, false);
        window.Observe(false, false);
        Assert.True(window.IsOpen);
        window.Reset();
        Assert.False(window.IsOpen);
    }
}
