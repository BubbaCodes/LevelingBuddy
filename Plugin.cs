using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LevelingBuddy;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] private static IDalamudPluginInterface Interface { get; set; } = null!;
    [PluginService] private static ICommandManager Commands { get; set; } = null!;
    [PluginService] private static IClientState ClientState { get; set; } = null!;
    [PluginService] private static IGameGui GameGui { get; set; } = null!;
    [PluginService] private static IDataManager Data { get; set; } = null!;
    [PluginService] private static IObjectTable Objects { get; set; } = null!;
    [PluginService] private static ICondition Conditions { get; set; } = null!;
    [PluginService] private static IPluginLog Log { get; set; } = null!;

    private readonly Configuration config;
    private readonly GameReader reader;
    private readonly CharacterWindowFollow follow = new();
    private LevelingSnapshot? snapshot;
    private IReadOnlyList<Recommendation> recommendations = Array.Empty<Recommendation>();
    private DateTime nextRefresh;
    private (uint Id, bool Roulette)? selected;
    private string? error;

    public Plugin()
    {
        config = Interface.GetPluginConfig() as Configuration ?? new Configuration();
        if (config.OtherCombatBonusPercent is < 0 or > 1000)
        {
            Log.Warning("Invalid saved combat EXP bonus; resetting it to zero.");
            config.OtherCombatBonusPercent = 0;
            Interface.SavePluginConfig(config);
        }
        reader = new(Data, Objects);
        Commands.AddHandler("/levelbuddy", new CommandInfo((_, _) => Toggle())
        {
            HelpMessage = "Open or close Leveling Buddy.",
        });
        Interface.UiBuilder.Draw += Draw;
        Interface.UiBuilder.OpenMainUi += Toggle;
        Interface.UiBuilder.OpenConfigUi += Toggle;
        ClientState.Logout += OnLogout;
    }

    private void Toggle()
    {
        follow.IsOpen = !follow.IsOpen;
        nextRefresh = DateTime.MinValue;
    }

    private void OnLogout(int type, int code)
    {
        follow.Reset();
        snapshot = null;
        recommendations = Array.Empty<Recommendation>();
        selected = null;
        error = null;
        nextRefresh = DateTime.MinValue;
    }

    private void Draw()
    {
        if (!ClientState.IsLoggedIn)
            return;
        var character = GameGui.GetAddonByName("Character");
        follow.Observe(!character.IsNull && character.IsVisible, config.FollowCharacterWindow);
        if (!follow.IsOpen)
            return;
        if (DateTime.UtcNow >= nextRefresh)
            Refresh();

        ImGui.SetNextWindowSize(new Vector2(740, 540), ImGuiCond.FirstUseEver);
        var open = follow.IsOpen;
        var drawContents = ImGui.Begin("Leveling Buddy###LevelingBuddy", ref open);
        follow.IsOpen = open;
        try
        {
            if (!drawContents)
                return;
            if (error != null)
            {
                ImGui.TextWrapped(error);
                if (ImGui.Button("Retry"))
                    nextRefresh = DateTime.MinValue;
                return;
            }
            if (snapshot == null)
            {
                ImGui.TextUnformatted("Waiting for character EXP and equipped gear data...");
                return;
            }
            DrawProgress(snapshot.Player);
            DrawEquipmentBonuses();
            if (ImGui.BeginTabBar("LevelingTabs"))
            {
                if (ImGui.BeginTabItem("Recommended duties"))
                {
                    DrawRecommendations();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("Bonuses & settings"))
                {
                    DrawSettings();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("Estimate details"))
                {
                    DrawDetails();
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
        }
        finally
        {
            ImGui.End();
        }
    }

    private void Refresh()
    {
        nextRefresh = DateTime.UtcNow.AddMilliseconds(500);
        try
        {
            snapshot = reader.Read();
            recommendations = snapshot == null ? Array.Empty<Recommendation>() :
                LevelingMath.Rank(snapshot.Player, snapshot.Duties, snapshot.Roulettes,
                    new(config.UseFood ? config.RareFood ? 4 : 3 : 0,
                        config.AssumeRested, config.OtherCombatBonusPercent), config.IncludeFrontline,
                    snapshot.EquipmentBonuses);
            if (selected == null || !ContainsSelection())
                selected = recommendations.Count == 0 ? null :
                    (recommendations[0].Id, recommendations[0].IsRoulette);
            error = null;
        }
        catch (InvalidOperationException ex)
        {
            Log.Error(ex, "Unable to refresh Leveling Buddy game data");
            snapshot = null;
            recommendations = Array.Empty<Recommendation>();
            selected = null;
            error = "Game data could not be read. Recommendations are disabled. Check /xllog, then retry.";
            nextRefresh = DateTime.MaxValue;
        }
    }

    private bool ContainsSelection()
    {
        foreach (var row in recommendations)
            if (selected == (row.Id, row.IsRoulette))
                return true;
        return false;
    }

    private static void DrawProgress(PlayerProgress player)
    {
        ImGui.TextUnformatted($"{player.JobName} - Level {player.Level} / {player.Cap}");
        if (player.Level >= player.Cap)
            ImGui.TextUnformatted("This class/job is at its current level cap.");
        else if (player.RequiredExp > 0)
        {
            ImGui.TextUnformatted($"{player.CurrentExp:N0} / {player.RequiredExp:N0} EXP - {player.Remaining:N0} to next level");
            ImGui.ProgressBar((float)Math.Clamp((double)player.CurrentExp / player.RequiredExp, 0, 1),
                new Vector2(-1, 0));
        }
        else
            ImGui.TextUnformatted("Next-level EXP is unavailable; recommendations are disabled.");
        ImGui.Separator();
    }

    private void DrawRecommendations()
    {
        var player = snapshot!.Player;
        if (!player.IsCombat || player.IsLimited)
        {
            ImGui.TextWrapped("Duty leveling recommendations support standard combat classes/jobs, not crafters, gatherers, or limited jobs.");
            return;
        }
        if (player.Cap > 100)
        {
            ImGui.TextWrapped("A newer level cap was detected. EXP tracking works, but recommendations need an updated reward model.");
            return;
        }
        if (!player.CanRecommend)
            return;
        ImGui.TextWrapped("Ranked by estimated EXP per completion (range midpoint), not speed. Roulette ranges overlap; the top result is not a guaranteed winner.");
        ImGui.TextUnformatted($"Food assumption: {(config.UseFood ? config.RareFood ? "+4%" : "+3%" : "off")} | Armoury: +{LevelingMath.ArmouryPercent(player)}%");
        if (config.UseFood && !snapshot.FoodActive)
            ImGui.TextWrapped("Food is included in the plan, but Well Fed is not active. Eat before entering.");
        if (snapshot.Unsynced || snapshot.ExplorerMode)
            ImGui.TextWrapped("WARNING: Unrestricted Party / Explorer Mode is enabled. These estimates assume a normal synced run; review Duty Finder settings.");
        if (recommendations.Count == 0)
        {
            ImGui.TextWrapped("No modeled duties are eligible. Check unlocks, gear, and daily rewards. Older over-synced dungeons are omitted because their EXP penalty is not modeled.");
            return;
        }
        if (ImGui.BeginTable("Duties", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
        {
            ImGui.TableSetupColumn("Duty", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Estimated EXP / run");
            ImGui.TableSetupColumn("Runs to next level*");
            ImGui.TableHeadersRow();
            foreach (var row in recommendations)
            {
                ImGui.PushID($"{row.IsRoulette}:{row.Id}");
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable(row.Name, selected == (row.Id, row.IsRoulette),
                    ImGuiSelectableFlags.SpanAllColumns))
                    selected = (row.Id, row.IsRoulette);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.LowExp == row.HighExp ? $"~{row.LowExp:N0}" : $"~{row.LowExp:N0} - {row.HighExp:N0}");
                ImGui.TableNextColumn();
                if (row.IsRoulette)
                    ImGui.TextUnformatted(player.Remaining <= row.LowExp ? "Likely 1" : "1 daily bonus only");
                else
                    ImGui.TextUnformatted($"~{LevelingMath.RunsToNextLevel(player.Remaining, row.LowExp)}");
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        foreach (var row in recommendations)
        {
            if (selected != (row.Id, row.IsRoulette))
                continue;
            ImGui.TextWrapped(row.Basis);
            ImGui.TextUnformatted(row.IsRoulette
                ? "Jewelry is not added to the coarse roulette range; the eligible boss portion is unknown."
                : $"Equipped jewelry included for this duty: +{row.EquipmentPercent}% boss EXP");
            var blocked = ClientState.IsPvP || Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty] ||
                Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat];
            ImGui.BeginDisabled(blocked);
            if (ImGui.Button("Open selected duty in Duty Finder"))
                OpenDuty(row);
            ImGui.EndDisabled();
            if (blocked)
                ImGui.TextUnformatted("Leave combat / your current duty before opening Duty Finder.");
            break;
        }
        ImGui.TextWrapped("You choose Register and Commence in the game. This plugin never queues automatically.");
        ImGui.TextWrapped("*Dungeon repeat counts assume unchanged bonuses through the next level. Roulette daily bonuses are never multiplied across repeats.");
    }

    private void DrawEquipmentBonuses()
    {
        if (!ImGui.CollapsingHeader("Equipped EXP jewelry", ImGuiTreeNodeFlags.DefaultOpen))
            return;
        var player = snapshot!.Player;
        if (snapshot.EquipmentBonuses.Count == 0)
        {
            ImGui.TextUnformatted("No supported EXP-bonus jewelry equipped.");
            return;
        }
        var total = player.IsCombat
            ? EquipmentExperience.PercentAtLevel(snapshot.EquipmentBonuses, player.EffectiveLevel)
            : 0;
        ImGui.TextUnformatted($"Current battle EXP jewelry bonus: +{total}% (effective level {player.EffectiveLevel})");
        foreach (var item in snapshot.EquipmentBonuses)
        {
            var status = !player.IsCombat ? "not applied to this class"
                : player.EffectiveLevel <= item.MaxLevel ? "active" : "inactive - above level limit";
            ImGui.TextWrapped($"{item.Name}: +{item.Percent}% through level {item.MaxLevel} - {status}");
        }
        ImGui.TextWrapped("Actual equipped items only; glamour appearances do not count. Duty estimates check the projected duty level, not your current sync.");
    }

    private unsafe void OpenDuty(Recommendation row)
    {
        Refresh();
        if (error != null || !ContainsRecommendation(row))
        {
            error ??= "That duty is no longer eligible. Retry to refresh recommendations.";
            return;
        }
        var agent = AgentContentsFinder.Instance();
        if (agent == null)
        {
            Log.Error("Duty Finder agent is unavailable");
            error = "Duty Finder is unavailable. Retry after the game finishes loading.";
            return;
        }
        if (row.IsRoulette)
            agent->OpenRouletteDuty(checked((byte)row.Id));
        else
            agent->OpenRegularDuty(row.Id);
    }

    private bool ContainsRecommendation(Recommendation candidate)
    {
        foreach (var row in recommendations)
            if (row.Id == candidate.Id && row.IsRoulette == candidate.IsRoulette)
                return true;
        return false;
    }

    private void DrawSettings()
    {
        var changed = false;
        var auto = config.FollowCharacterWindow;
        if (ImGui.Checkbox("Open and close with the Character window", ref auto))
        {
            config.FollowCharacterWindow = auto;
            if (auto)
            {
                var character = GameGui.GetAddonByName("Character");
                follow.Reset();
                follow.Observe(!character.IsNull && character.IsVisible, true);
            }
            changed = true;
        }
        var food = config.UseFood;
        if (ImGui.Checkbox("Include food in dungeon estimates", ref food))
        {
            config.UseFood = food;
            changed = true;
        }
        var rare = config.RareFood;
        if (ImGui.Checkbox("Use rare event food (+4% instead of +3%)", ref rare))
        {
            config.RareFood = rare;
            changed = true;
        }
        ImGui.TextWrapped("Food is a planning choice, not auto-consumption. Well Fed confirms a meal is active, not its EXP percentage or remaining coverage.");
        var rested = config.AssumeRested;
        if (ImGui.Checkbox("Assume rested EXP lasts for the whole run (+50%)", ref rested))
        {
            config.AssumeRested = rested;
            changed = true;
        }
        var other = config.OtherCombatBonusPercent;
        if (ImGui.InputInt("Other additive combat EXP bonus (%)", ref other))
        {
            config.OtherCombatBonusPercent = Math.Clamp(other, 0, 1000);
            changed = true;
        }
        ImGui.TextWrapped("Supported EXP jewelry is detected automatically. Do not enter it here or double-count armoury, food, or rested. Enter only other applicable additive combat bonuses; other gear and multiplicative Road-to bonuses are not detected or modeled.");
        var frontline = config.IncludeFrontline;
        if (ImGui.Checkbox("Include daily Frontline (PvP)", ref frontline))
        {
            config.IncludeFrontline = frontline;
            changed = true;
        }
        if (changed)
        {
            Interface.SavePluginConfig(config);
            nextRefresh = DateTime.MinValue;
        }
    }

    private static void DrawDetails()
    {
        ImGui.TextWrapped("EXP remaining comes from the current class/job's player state, including shared class/job EXP. Job changes, equipped gear changes, and rewards refresh within 0.5 seconds while open.");
        ImGui.TextWrapped("Dungeon estimates sum game-data boss payouts once, rounding down per boss after additive bonuses. Only unlocked, level-appropriate dungeons within their sync range and your item level are ranked. Overlevel penalties are not guessed.");
        ImGui.TextWrapped("Armoury is automatic: +100% below level 90, +50% at 90+, when another standard combat job is higher. Equipped EXP jewelry stacks additively and uses inclusive level limits, including level sync. Jewelry, food, rested and other selected bonuses apply only to dungeon boss EXP.");
        ImGui.TextWrapped("Roulette ranges are coarse historical observations, not live server reward calculations or statistical confidence intervals. They include the daily reward and normal duty EXP, so no boss EXP is added again. Selected food/bonuses do not change these ranges because the eligible boss portion is unknown.");
        ImGui.TextWrapped("Completed daily roulettes are read from the game and omitted, including after daily reset. Modeled: Leveling, High-level Dungeons, Main Scenario, Trials, Alliance Raids, Normal Raids and Frontline. Guildhests, mentor, cap roulettes, deep dungeons and field operations are not modeled.");
        ImGui.TextWrapped("No queue-time optimization, first-time/challenge-log rewards, party eligibility, consumable duration, full rested-pool depletion, level-crossing bonus changes, or Road-to multiplier is modeled. Duty Finder remains the final authority on registration.");
        ImGui.TextWrapped("This initial build requires live-game validation. Future expansion roulette rules are intentionally not predicted. See README for estimate sources and the verification checklist.");
    }

    public void Dispose()
    {
        ClientState.Logout -= OnLogout;
        Interface.UiBuilder.Draw -= Draw;
        Interface.UiBuilder.OpenMainUi -= Toggle;
        Interface.UiBuilder.OpenConfigUi -= Toggle;
        Commands.RemoveHandler("/levelbuddy");
    }
}
