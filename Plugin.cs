using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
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
    [PluginService] private static ITextureProvider Textures { get; set; } = null!;

    private readonly Configuration config;
    private readonly GameReader reader;
    private readonly InventoryFoodNavigator foodNavigator;
    private readonly IFontHandle smallFont;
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
        foodNavigator = new(GameGui, Log);
        smallFont = Interface.UiBuilder.FontAtlas.NewDelegateFontHandle(toolkit =>
            toolkit.OnPreBuild(pre => toolkit.Font = pre.AddDalamudDefaultFont(
                Interface.UiBuilder.FontDefaultSizePx * 0.85f, null)));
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
        foodNavigator.Reset();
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
        foodNavigator.Update();
        var character = GameGui.GetAddonByName("Character");
        follow.Observe(!character.IsNull && character.IsVisible, config.FollowCharacterWindow);
        if (!follow.IsOpen)
            return;
        if (DateTime.UtcNow >= nextRefresh)
            Refresh();

        var scale = ImGui.GetIO().FontGlobalScale;
        ImGui.SetNextWindowSize(new Vector2(480, 440) * scale,
            config.LayoutRevision < 1 ? ImGuiCond.Always : ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(390, 340) * scale, new Vector2(float.MaxValue));
        if (config.LayoutRevision < 1)
        {
            config.LayoutRevision = 1;
            Interface.SavePluginConfig(config);
        }
        PushTheme();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 6) * scale);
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
            DrawBuffs();
            if (snapshot == null)
                return;
            DrawEquipmentBonuses();
            ImGui.Spacing();
            if (ImGui.BeginTabBar("LevelingTabs"))
            {
                if (ImGui.BeginTabItem("Duties"))
                {
                    DrawRecommendations();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("Settings"))
                {
                    DrawSettings();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("Details"))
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
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor(ThemeColorCount);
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
                    new(config.UseFood ? snapshot.FoodPercent : 0,
                        config.AssumeRested, config.OtherCombatBonusPercent, snapshot.CompanyPercent), config.IncludeFrontline,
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
            ImGui.TextUnformatted($"{player.Remaining:N0} EXP to next level");
            ImGui.ProgressBar((float)Math.Clamp((double)player.CurrentExp / player.RequiredExp, 0, 1),
                new Vector2(-1, 0), $"{player.CurrentExp:N0} / {player.RequiredExp:N0}");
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
        Note("Most EXP per completion, not speed. Roulette ranges are approximate.");
        if (snapshot.Unsynced || snapshot.ExplorerMode)
            ImGui.TextWrapped("WARNING: Unrestricted Party / Explorer Mode is enabled. These estimates assume a normal synced run; review Duty Finder settings.");
        if (recommendations.Count == 0)
        {
            ImGui.TextWrapped("No modeled duties are eligible. Check unlocks, gear, and daily rewards. Older over-synced dungeons are omitted because their EXP penalty is not modeled.");
            return;
        }
        var tableHeight = Math.Max(80 * ImGui.GetIO().FontGlobalScale,
            ImGui.GetContentRegionAvail().Y - 100 * ImGui.GetIO().FontGlobalScale);
        if (ImGui.BeginTable("Duties", 2, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg |
            ImGuiTableFlags.ScrollY, new Vector2(0, tableHeight)))
        {
            ImGui.TableSetupColumn("Duty", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("EXP / run", ImGuiTableColumnFlags.WidthFixed, 175 * ImGui.GetIO().FontGlobalScale);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var row in recommendations)
            {
                ImGui.PushID($"{row.IsRoulette}:{row.Id}");
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable(row.Name, selected == (row.Id, row.IsRoulette),
                    ImGuiSelectableFlags.SpanAllColumns))
                    selected = (row.Id, row.IsRoulette);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(row.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.LowExp == row.HighExp ? $"~{row.LowExp:N0}" : $"~{row.LowExp:N0} - {row.HighExp:N0}");
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        foreach (var row in recommendations)
        {
            if (selected != (row.Id, row.IsRoulette))
                continue;
            Note(row.IsRoulette
                ? "Daily reward: one bonus only. Food, FC and jewelry are not added to this range."
                : $"~{LevelingMath.RunsToNextLevel(player.Remaining, row.LowExp)} run(s) to next level; jewelry +{row.EquipmentPercent}% included.");
            var blocked = ClientState.IsPvP || Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty] ||
                Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat];
            ImGui.BeginDisabled(blocked);
            if (ImGui.Button("Open selected duty"))
                OpenDuty(row);
            ImGui.EndDisabled();
            if (blocked)
                ImGui.TextUnformatted("Leave combat / your current duty before opening Duty Finder.");
            break;
        }
        Note("You choose Register / Commence. No automatic queueing.");
    }

    private void DrawEquipmentBonuses()
    {
        var player = snapshot!.Player;
        if (snapshot.EquipmentBonuses.Count == 0)
        {
            Note("No EXP jewelry equipped.");
            return;
        }
        var total = player.IsCombat
            ? EquipmentExperience.PercentAtLevel(snapshot.EquipmentBonuses, player.EffectiveLevel)
            : 0;
        foreach (var item in snapshot.EquipmentBonuses)
        {
            var status = !player.IsCombat ? "not applied to this class"
                : player.EffectiveLevel <= item.MaxLevel ? "active" : "inactive - above level limit";
            var texture = Textures.GetFromGameIcon(new GameIconLookup(item.IconId)).GetWrapOrEmpty();
            ImGui.Image(texture.Handle, new Vector2(28) * ImGui.GetIO().FontGlobalScale);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{item.Name}\n+{item.Percent}% through level {item.MaxLevel}\n{status}");
            ImGui.SameLine();
        }
        ImGui.TextUnformatted($"Jewelry +{total}%");
    }

    private void DrawBuffs()
    {
        ImGui.TextUnformatted($"Food +{snapshot!.FoodPercent}%  |  FC / manual +{snapshot.CompanyPercent}%  |  Armoury +{LevelingMath.ArmouryPercent(snapshot.Player)}%");
        if (snapshot.FoodPercent == 0)
        {
            var food = snapshot.BestFood;
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.65f, 0.08f, 0.09f, 1));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.8f, 0.12f, 0.13f, 1));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.5f, 0.05f, 0.06f, 1));
            ImGui.PushStyleColor(ImGuiCol.Text, Vector4.One);
            ImGui.BeginDisabled(!snapshot.FoodInventoryReady);
            var label = !snapshot.FoodInventoryReady ? "Waiting for food inventory..."
                : food == null ? "No EXP food - open inventory"
                : $"Find leveling food (+{food.Percent}% EXP)";
            if (ImGui.Button(label))
            {
                Refresh();
                if (snapshot is { FoodInventoryReady: true } current)
                    foodNavigator.Open(current.BestFood);
            }
            ImGui.EndDisabled();
            ImGui.PopStyleColor(4);
            if (food != null && ImGui.IsItemHovered())
                ImGui.SetTooltip($"{food.Name}{(food.HighQuality ? " (HQ)" : "")}\n+{food.Percent}% EXP; battle stats are not considered.");
        }
        if (foodNavigator.Notice is { } notice)
            Note(notice);
        if (!config.UseFood && snapshot is { FoodPercent: > 0 })
            Note("Active food is excluded from estimates in Settings.");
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
        var dark = config.DarkTheme;
        if (ImGui.Checkbox("Dark theme", ref dark))
        {
            config.DarkTheme = dark;
            changed = true;
        }
        ImGui.Spacing();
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
        if (ImGui.Checkbox("Include detected food EXP", ref food))
        {
            config.UseFood = food;
            changed = true;
        }
        Note("Uses the active meal's actual EXP percentage, including rare +4% food. No food consumption or full-run duration guarantee.");
        ImGui.Spacing();
        var rested = config.AssumeRested;
        if (ImGui.Checkbox("Assume full-run rested EXP (+50%)", ref rested))
        {
            config.AssumeRested = rested;
            changed = true;
        }
        var other = config.OtherCombatBonusPercent;
        ImGui.SetNextItemWidth(100 * ImGui.GetIO().FontGlobalScale);
        if (ImGui.InputInt("Other bonus (%)", ref other))
        {
            config.OtherCombatBonusPercent = Math.Clamp(other, 0, 1000);
            changed = true;
        }
        Note("Do not enter jewelry, FC / Squadron Battle Manual, armoury, food or rested here: these are already included. Remove any previously entered FC/manual amount. Road-to multipliers are not modeled.");
        ImGui.Spacing();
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

    private void DrawDetails()
    {
        ImGui.TextUnformatted("EXP & equipment");
        Note("Current-job EXP and equipped items refresh every 0.5 seconds. Jewelry icons are actual game item icons; hover for the name, inclusive level cutoff and current status. Dungeon estimates use projected duty level, not your current sync.");
        ImGui.Spacing();
        ImGui.TextUnformatted("Dungeon calculations");
        Note("Sum game-data boss payouts once, rounded down per boss. Only unlocked, level-appropriate dungeons within their sync range and your item level are ranked. Overlevel penalties are not guessed.");
        Note("Armoury: +100% below 90, +50% at 90+, when another standard combat job is higher. Heat of Battle / Squadron Battle Manual: strongest active 5/10/15% effect only, multiplying the base + armoury portion. Food, jewelry, rested and other selected bonuses are additive afterward.");
        ImGui.Spacing();
        ImGui.TextUnformatted("Food selection");
        Note("Only your four main inventory bags are searched, including drinks. Highest EXP percentage wins, regardless of battle stats. Equal EXP prefers NQ, then lower required level. The red button selects the sorted inventory page; it never consumes food.");
        ImGui.Spacing();
        ImGui.TextUnformatted("Roulettes & limits");
        Note("Ranges are coarse historical total-run observations, not guaranteed rewards. Daily reward and normal duty EXP are already included; food, jewelry and FC bonuses are not added again. Completed daily bonuses are omitted and never repeated in run counts.");
        Note("No queue-time optimization, first-time/challenge-log rewards, party eligibility, buff expiration, rested-pool depletion, level-crossing bonus changes or Road-to multipliers. Duty Finder is the final authority on registration. Future expansion changes are not predicted.");
        Note("Live-game verification is still required. See README for sources and the acceptance checklist.");
    }

    private void Note(string text)
    {
        using (smallFont.Push())
        {
            ImGui.Indent(8 * ImGui.GetIO().FontGlobalScale);
            ImGui.TextWrapped(text);
            ImGui.Unindent(8 * ImGui.GetIO().FontGlobalScale);
        }
    }

    private const int ThemeColorCount = 25;

    private void PushTheme()
    {
        var dark = config.DarkTheme;
        var text = dark ? new Vector4(0.92f, 0.94f, 0.96f, 1) : new Vector4(0.12f, 0.16f, 0.2f, 1);
        var background = dark ? new Vector4(0.10f, 0.12f, 0.15f, 1) : new Vector4(0.94f, 0.95f, 0.97f, 1);
        var surface = dark ? new Vector4(0.19f, 0.23f, 0.28f, 1) : new Vector4(0.81f, 0.85f, 0.9f, 1);
        var hover = dark ? new Vector4(0.28f, 0.36f, 0.44f, 1) : new Vector4(0.66f, 0.76f, 0.86f, 1);
        var active = dark ? new Vector4(0.32f, 0.43f, 0.54f, 1) : new Vector4(0.54f, 0.68f, 0.81f, 1);
        ImGui.PushStyleColor(ImGuiCol.Text, text);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, dark ? new Vector4(0.6f, 0.65f, 0.7f, 1) : new Vector4(0.4f, 0.44f, 0.48f, 1));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, background);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, background);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, background);
        ImGui.PushStyleColor(ImGuiCol.TitleBg, surface);
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, hover);
        ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed, surface);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, surface);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, active);
        ImGui.PushStyleColor(ImGuiCol.Button, surface);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, active);
        ImGui.PushStyleColor(ImGuiCol.Header, surface);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, active);
        ImGui.PushStyleColor(ImGuiCol.Tab, surface);
        ImGui.PushStyleColor(ImGuiCol.TabHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.TabActive, active);
        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, surface);
        ImGui.PushStyleColor(ImGuiCol.TableRowBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, new Vector4(0.4f, 0.5f, 0.6f, 0.08f));
        ImGui.PushStyleColor(ImGuiCol.CheckMark, text);
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, active);
    }

    public void Dispose()
    {
        ClientState.Logout -= OnLogout;
        Interface.UiBuilder.Draw -= Draw;
        Interface.UiBuilder.OpenMainUi -= Toggle;
        Interface.UiBuilder.OpenConfigUi -= Toggle;
        Commands.RemoveHandler("/levelbuddy");
        smallFont.Dispose();
    }
}
