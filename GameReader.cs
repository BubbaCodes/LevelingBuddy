using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using GameInstanceContent = FFXIVClientStructs.FFXIV.Client.Game.UI.InstanceContent;
using SheetInstanceContent = Lumina.Excel.Sheets.InstanceContent;

namespace LevelingBuddy;

public sealed record LevelingSnapshot(PlayerProgress Player, IReadOnlyList<DutyReward> Duties,
    IReadOnlyList<RouletteReward> Roulettes, int FoodPercent, int CompanyPercent, bool Unsynced, bool ExplorerMode,
    IReadOnlyList<EquippedExpBonus> EquipmentBonuses, bool FoodInventoryReady, LevelingFood? BestFood);

internal sealed unsafe class GameReader(IDataManager data, IObjectTable objects)
{
    private readonly List<(ContentFinderCondition Duty, uint[] Bosses)> dungeons = LoadDungeons(data);
    private readonly List<Lumina.Excel.Sheets.ContentRoulette> roulettes = LoadRoulettes(data);

    public LevelingSnapshot? Read()
    {
        var player = objects.LocalPlayer;
        var state = PlayerState.Instance();
        var ui = UIState.Instance();
        var daily = GameInstanceContent.Instance();
        var finder = ContentsFinder.Instance();
        if (player == null || state == null || !state->IsLoaded || ui == null || daily == null || finder == null)
            return null;
        var equipment = ReadEquipment();
        if (equipment == null)
            return null;

        var job = data.GetExcelSheet<ClassJob>().GetRow(state->CurrentClassJobId);
        var level = (int)state->CurrentLevel;
        var highest = level;
        foreach (var other in data.GetExcelSheet<ClassJob>())
        {
            if (!LevelingMath.IsCombatRole(other.Role) || other.IsLimitedJob || other.ExpArrayIndex < 0 ||
                other.ExpArrayIndex >= state->ClassJobLevels.Length)
                continue;
            highest = Math.Max(highest, state->ClassJobLevels[other.ExpArrayIndex]);
        }
        var progress = new PlayerProgress(job.RowId, job.Name.ToString(), level,
            state->GetCurrentClassJobMaxLevel(), state->GetCurrentClassJobExp(),
            state->GetCurrentClassJobNeededExp(), LevelingMath.IsCombatRole(job.Role), job.IsLimitedJob,
            highest, ui->CurrentItemLevel, state->IsLevelSynced ? state->SyncedLevel : null);
        var duties = new List<DutyReward>();
        var dailyDuties = new List<RouletteReward>();
        if (progress.CanRecommend && progress.Cap <= 100)
        {
            var content = new GameInstanceContent.ContentUI();
            content.Ctor();
            try
            {
                foreach (var (duty, bosses) in dungeons)
                {
                    if (duty.ClassJobLevelRequired > level || duty.ClassJobLevelSync < level)
                        continue;
                    if (!content.LoadByContentFinderConditionId(duty.RowId))
                        throw new InvalidOperationException($"Unable to load duty eligibility for row {duty.RowId}.");
                    var eligibility = content.GetContentInterface();
                    if (eligibility == null)
                        throw new InvalidOperationException($"Duty eligibility is unavailable for row {duty.RowId}.");
                    duties.Add(new(duty.RowId, duty.Name.ToString(), eligibility->GetRequiredLevel(),
                        eligibility->GetSyncedLevel(), eligibility->GetItemLevelRequired(),
                        eligibility->IsInDutyFinderAndIsUnlocked(), bosses));
                }
                foreach (var roulette in roulettes)
                {
                    if (roulette.RequiredLevel > level)
                        continue;
                    var id = new ContentsId { ContentType = ContentsType.Roulette, Id = roulette.RowId };
                    if (!content.LoadByContentLookupInfo(&id))
                        throw new InvalidOperationException($"Unable to load roulette eligibility for row {roulette.RowId}.");
                    var eligibility = content.GetContentInterface();
                    if (eligibility == null)
                        throw new InvalidOperationException($"Roulette eligibility is unavailable for row {roulette.RowId}.");
                    dailyDuties.Add(new((byte)roulette.RowId, roulette.Name.ToString(),
                        eligibility->GetRequiredLevel(), eligibility->GetItemLevelRequired(),
                        eligibility->IsInDutyFinderAndIsUnlocked(), daily->IsRouletteComplete((byte)roulette.RowId)));
                }
            }
            finally
            {
                content.Dtor(0);
            }
        }
        var foodPercent = 0;
        var companyParameters = new List<ushort>();
        foreach (var status in player.StatusList)
        {
            if (status.StatusId == 48)
            {
                var rowId = ExperienceBuffs.FoodRow(status.Param);
                if (!data.GetExcelSheet<ItemFood>().TryGetRow(rowId, out var food) ||
                    food.EXPBonusPercent is not (3 or 4))
                    throw new InvalidOperationException($"Unsupported active meal: ItemFood row {rowId}.");
                foodPercent = Math.Max(foodPercent, food.EXPBonusPercent);
            }
            if (status.StatusId == 365)
                companyParameters.Add(status.Param);
        }
        var foods = ReadFoods(level);
        return new(progress, duties, dailyDuties, foodPercent, ExperienceBuffs.CompanyPercent(companyParameters),
            finder->IsUnrestrictedParty, finder->IsExplorerMode, equipment, foods.Ready, foods.Best);
    }

    private (bool Ready, LevelingFood? Best) ReadFoods(int level)
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return (false, null);
        var candidates = new List<LevelingFood>();
        var items = data.GetExcelSheet<Item>();
        var foods = data.GetExcelSheet<ItemFood>();
        for (var bag = 0; bag < 4; bag++)
        {
            var container = inventory->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1 + bag));
            if (container == null || !container->IsLoaded || container->Items == null)
                return (false, null);
            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (item == null)
                    throw new InvalidOperationException($"Inventory bag {bag + 1}, slot {slot} is unavailable.");
                var id = item->GetBaseItemId();
                if (id == 0 || item->Quantity == 0)
                    continue;
                if (!items.TryGetRow(id, out var row))
                    throw new InvalidOperationException($"Missing inventory Item row {id}.");
                if (row.ItemAction.RowId == 0)
                    continue;
                var action = row.ItemAction.Value;
                if (action.CondPVPOnly || action.CondLv > level)
                    continue;
                var hq = (item->Flags & InventoryItem.ItemFlags.HighQuality) != 0;
                var status = hq ? action.DataHQ[0] : action.Data[0];
                var foodId = hq ? action.DataHQ[1] : action.Data[1];
                if (status != 48)
                    continue;
                if (!foods.TryGetRow(foodId, out var food))
                    throw new InvalidOperationException($"Missing consumable ItemFood row {foodId}.");
                if (food.EXPBonusPercent > 0)
                    candidates.Add(new(id, row.Name.ToString(), row.Icon, food.EXPBonusPercent, hq,
                        action.CondLv, bag, slot));
            }
        }
        return (true, ExperienceBuffs.BestFood(candidates, level));
    }

    private List<EquippedExpBonus>? ReadEquipment()
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return null;
        var equipped = inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null || !equipped->IsLoaded || equipped->Items == null)
            return null;

        var result = new List<EquippedExpBonus>();
        var items = data.GetExcelSheet<Item>();
        for (var slot = 0; slot < equipped->Size; slot++)
        {
            var item = equipped->GetInventorySlot(slot);
            if (item == null)
                throw new InvalidOperationException($"Equipped inventory slot {slot} is unavailable.");
            var id = item->GetBaseItemId();
            if (id == 0)
                continue;
            if (!items.TryGetRow(id, out var row))
                throw new InvalidOperationException($"Missing equipped Item row {id}.");
            var bonus = EquipmentExperience.Find(id, row.Name.ToString(), row.Icon);
            if (bonus != null)
                result.Add(bonus);
        }
        return result;
    }

    private static List<(ContentFinderCondition, uint[])> LoadDungeons(IDataManager data)
    {
        var result = new List<(ContentFinderCondition, uint[])>();
        var instances = data.GetExcelSheet<SheetInstanceContent>();
        foreach (var duty in data.GetExcelSheet<ContentFinderCondition>())
        {
            if (duty.ContentType.RowId != 2 || duty.PvP || duty.Content.RowId == 0 ||
                duty.ClassJobLevelRequired == 0 || duty.ClassJobLevelSync == 0)
                continue;
            if (!instances.TryGetRow(duty.Content.RowId, out var instance))
                throw new InvalidOperationException($"Missing InstanceContent row {duty.Content.RowId}.");
            var bosses = new List<uint> { instance.FinalBossExp };
            foreach (var exp in instance.BossExp)
                if (exp > 0)
                    bosses.Add(exp);
            // Use boss payouts only; do not add InstanceClearExp on top.
            if (bosses.Exists(exp => exp > 0))
                result.Add((duty, bosses.ToArray()));
        }
        if (result.Count == 0)
            throw new InvalidOperationException("No dungeon EXP data was found. The game data schema may have changed.");
        return result;
    }

    private static List<Lumina.Excel.Sheets.ContentRoulette> LoadRoulettes(IDataManager data)
    {
        var result = new List<Lumina.Excel.Sheets.ContentRoulette>();
        foreach (var row in data.GetExcelSheet<Lumina.Excel.Sheets.ContentRoulette>())
            if (LevelingMath.ModelsRoulette(row.RowId))
                result.Add(row);
        return result;
    }
}
