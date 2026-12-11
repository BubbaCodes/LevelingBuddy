using System;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace LevelingBuddy;

internal sealed unsafe class InventoryFoodNavigator(IGameGui gui, IPluginLog log)
{
    private LevelingFood? pending;
    private bool opening;
    private DateTime deadline;
    public string? Notice { get; private set; }

    public void Reset()
    {
        pending = null;
        opening = false;
        Notice = null;
    }

    public void Open(LevelingFood? food)
    {
        var ui = UIModule.Instance();
        if (ui == null)
        {
            Fail("Inventory is unavailable. Try again after loading.");
            return;
        }
        pending = food;
        opening = true;
        deadline = DateTime.UtcNow.AddSeconds(5);
        Notice = food == null ? "No usable EXP food in your four main bags. Opening inventory..." : "Locating food...";
        ui->OpenInventory(0);
    }

    public void Update()
    {
        if (!opening)
            return;
        if (DateTime.UtcNow > deadline)
        {
            Fail("Could not locate food: inventory layout or sorting was not ready. Try again.");
            return;
        }
        var normal = gui.GetAddonByName("Inventory");
        var large = gui.GetAddonByName("InventoryLarge");
        var expanded = gui.GetAddonByName("InventoryExpansion");
        var normalReady = !normal.IsNull && normal.IsVisible && normal.IsReady;
        var largeReady = !large.IsNull && large.IsVisible && large.IsReady;
        var expandedReady = !expanded.IsNull && expanded.IsVisible && expanded.IsReady;
        if (!normalReady && !largeReady && !expandedReady)
            return;
        if (pending is not { } food)
        {
            Notice = "No usable EXP food in your four main bags. Inventory opened.";
            opening = false;
            return;
        }
        var inventory = InventoryManager.Instance();
        var order = ItemOrderModule.Instance();
        if (inventory == null || order == null || order->InventorySorter == null)
            return;
        var container = inventory->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1 + food.Bag));
        if (container == null || !container->IsLoaded)
            return;
        var item = container->GetInventorySlot(food.Slot);
        if (item == null || item->Quantity == 0 || item->GetBaseItemId() != food.ItemId ||
            ((item->Flags & InventoryItem.ItemFlags.HighQuality) != 0) != food.HighQuality)
        {
            Fail("The selected food moved or changed. Press the food button again.");
            return;
        }
        var sorter = order->InventorySorter;
        if (sorter->SortFunctionIndex != -1 || sorter->Items.Count != 140)
            return;
        var displayIndex = -1;
        for (var index = 0; index < sorter->Items.Count; index++)
        {
            var entry = sorter->Items[index].Value;
            if (entry != null && entry->Page == food.Bag && entry->Slot == food.Slot)
            {
                displayIndex = index;
                break;
            }
        }
        if (displayIndex < 0)
            return;

        int tab;
        int visibleSlots;
        if (normalReady)
        {
            visibleSlots = 35;
            tab = ExperienceBuffs.InventoryTab(displayIndex, visibleSlots);
            var addon = (AddonInventory*)normal.Address;
            addon->SetTab(tab);
            if (addon->TabIndex != tab)
                return;
        }
        else if (largeReady)
        {
            visibleSlots = 70;
            tab = ExperienceBuffs.InventoryTab(displayIndex, visibleSlots);
            var addon = (AddonInventoryLarge*)large.Address;
            addon->SetTab(tab);
            if (addon->TabIndex != tab)
                return;
        }
        else if (expandedReady)
        {
            visibleSlots = 140;
            tab = ExperienceBuffs.InventoryTab(displayIndex, visibleSlots);
            var addon = (AddonInventoryExpansion*)expanded.Address;
            addon->SetTab(tab, false);
            if (addon->TabIndex != tab)
                return;
        }
        else
            return;
        Notice = $"{food.Name}{(food.HighQuality ? " (HQ)" : "")} (+{food.Percent}% EXP): " +
            $"inventory page {tab + 1}, slot {displayIndex % visibleSlots + 1}. Use it manually.";
        pending = null;
        opening = false;
    }

    private void Fail(string message)
    {
        pending = null;
        opening = false;
        Notice = message;
        log.Warning("{Message}", message);
    }
}
