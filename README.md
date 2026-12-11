# Leveling Buddy

![Leveling Buddy plugin icon](images/icon.png)

Independent Dalamud plugin. It does not modify or depend on DPS Check Buddy.

**Initial build: not yet validated inside a running game.** Exact player EXP is
read from the game, but reward predictions are estimates, not guaranteed payouts.
No future expansion release date, cap, or roulette redesign is assumed.

## Install in-game

1. Enter `/xlsettings` and open **Experimental**.
2. Under **Custom Plugin Repositories**, add:
   `https://raw.githubusercontent.com/BubbaCodes/LevelingBuddy/main/repo.json`
3. Enable the repository, then **Save and Close**.
4. Enter `/xlplugins`, find **Leveling Buddy**, and choose **Install**.
5. Open your Character window or enter `/levelbuddy`.

This is a custom repository, not a listing in the official Dalamud repository.
Dalamud API 15 is required.

## Features

- Opens/closes alongside the Character window by default. Closing Buddy manually
  suppresses reopening until the Character window is closed and reopened.
- `/levelbuddy` opens/closes it independently; automatic following can be disabled.
- Displays the current class/job, actual level, EXP progress, and EXP remaining.
  Refreshes every half second while visible, including after job changes.
- Compact, resizable 480x440 default layout with padded sections, smaller
  indented calculation notes, and scrollable duty results. Light theme is the
  default; **Settings > Dark theme** saves a plugin-local dark theme without
  changing other plugins. Existing windows resize once on upgrade; subsequent
  manual resizing is preserved. Sizes follow Dalamud's global UI scale.
- Ranks modeled duties by **estimated EXP per completion**, not EXP per minute.
  Roulette ranges are sorted by midpoint; overlapping ranges mean the first row
  is not guaranteed to award the most EXP.
- Select a row in **Duties**, then **Open selected duty**.
  You still choose Register and Commence yourself. No automatic registration,
  commencement, food consumption, or Duty Finder setting changes.
- Detects Well Fed and reads the actual meal's **+3%** or rare **+4%** EXP bonus
  from game data, including HQ meals. **Include detected food EXP** can exclude
  it from estimates; absent food never adds a hypothetical bonus.
- When food is missing, a red button opens the inventory page containing the
  highest-EXP usable food in your four main bags, accounting for inventory
  sorting and normal/expanded/open-all inventory layouts. Drinks count too.
  Selection ignores battle stats; equal EXP prefers NQ, then lower required
  level, then bag/slot order. Hover the button for the selected meal's name.
  No food is consumed automatically.
- Automatically includes active **Heat of Battle** FC buffs or **Squadron Battle
  Manual**, using the strongest 5/10/15% effect only, never adding both together.
- Automatic armoury bonus; optional full-run rested assumption and manually entered
  additional additive combat bonuses. Settings are saved through Dalamud.
- Automatically reads equipped EXP-bonus jewelry, recalculating after equipment
  and job changes. Displays each piece's actual game icon; hover for its name,
  bonus, inclusive level limit, and active/inactive state.
- Daily roulette completion is read from the game's current state, not a local
  date or character-agnostic checklist. Completed daily bonuses are excluded.

## Reward model and limitations

### Dungeons

The local `InstanceContent` sheet supplies `BossExp` and `FinalBossExp`. Each is
counted once. The separate `InstanceClearExp` field is **not added on top**.
Each boss payout is rounded down before summing. The multiplier is:

`(1 + armoury/100) * (1 + FC-or-manual/100) + (food + jewelry + rested + other)/100`

Food applies to eligible boss EXP, not to daily roulette or other fixed rewards.

### Equipped EXP jewelry

Only the actual equipped inventory is read: items in bags, saved gear sets, and
glamour appearances do not count. Known items are matched by stable item IDs,
not English name fragments or localized tooltip parsing. Display names come
from the client's localized item sheet.

| Jewelry | Bonus | Active through level (inclusive) |
| --- | --- | --- |
| Brand-new Ring | +30% | 30 |
| Ala Mhigan Earrings | +30% | 50 |
| Neophyte's Ring | +30% | 60 |
| Aetheryte Earring | +30% | 70 |
| Bozjan Earring | +10% | 80 |
| Menphina's Earring | +30% | 80 |
| Azeyma's Earrings | +30% | 90 |
| Halone's Earring | +30% | 100 |

These items and tooltip limits were checked against the installed game's item
data. Different equipped pieces stack additively, including both eligible rings
and an earring. Limits use effective level: bonuses can reactivate when level
synced below the cutoff. The window reports your current effective level, while
each dungeon estimate evaluates your projected level in that dungeon; being
synced down in your current duty does not enable jewelry for a higher-level
recommended duty.

Gear swaps, removal, and gear-set/job changes refresh within half a second while
the window is open. If equipped inventory is not loaded, recommendations wait
for gear data instead of assuming no bonus. Detected jewelry is added to dungeon
boss EXP only, not fixed roulette rewards or the coarse total-run roulette ranges.
Other EXP equipment, including headgear and full-set bonuses, is not automatically
detected. New jewelry needs a verified entry in the supported-item catalog.

**If you previously entered jewelry in "Other additive combat EXP bonus", remove
that amount to avoid double-counting it now that detection is automatic.**

### Other dungeon bonuses

Armoury is +100% below level 90 or +50% at 90+, provided another standard combat
class/job is higher. Shared class/job EXP is read through the game's own API.
Combat eligibility and highest-combat-job detection use the class/job's combat
role, not `BattleClassIndex`: jobs sharing EXP with a base class, including Bard,
have no separate battle-class index but still receive duty recommendations.

Heat of Battle's active status parameter supplies the 5%, 10%, or 15% strength.
The FC action and Squadron Battle Manual do not stack: the strongest active
effect is counted once. This effect multiplies the base plus armoury portion,
not food/jewelry/rested/other bonuses. For example, +100% armoury with a 10% FC
effect gives 2.2x before other bonuses; +50% armoury gives 1.65x.

Food uses Well Fed's ItemFood row parameter (HQ encoding is decoded) and the
sheet's EXPBonusPercent, not its combat-stat bonuses. The old rare-food planning
assumption is no longer used. Unknown active meal data or FC strengths explicitly
disable estimates with an error and a diagnostic in `/xllog`, rather than
silently assuming a percentage. These native status encodings still require
the live-game checks below.

Food searching waits for all four main bags to load. Retainers and saddlebags are
not searched. If no eligible food exists, the red button says so and opens
inventory without claiming to have found any. Navigation rechecks the physical
item and resolves its sorted display position before selecting a page. An item
that moves or an inventory layout/sort that fails to become ready produces a
visible notice and log warning, not a guessed page. Read the resulting page/slot
notice and use the food manually.

Only unlocked dungeons within the current job's required/synced level range and
equipped average item level are modeled. Older duties past their sync range are
omitted rather than guessing their overlevel penalty. This can leave no dungeon
recommendation when your appropriate dungeons are not yet unlocked.

Estimates assume a normal synced run. Unrestricted Party / Explorer Mode produce
a warning. Gear, party composition, and other registration rules remain subject
to Duty Finder validation. Bonus changes mid-run or on leveling, rested-pool
depletion, food expiration, first-time rewards, challenge logs, and multiplicative
Road-to bonuses are not modeled. Manually entered other gear bonuses must
actually apply at the duty's synced level. **Remove any FC/manual or jewelry
amount previously entered under Other bonus**, since these are now detected.

### Daily roulettes

The server determines rewards using the job level and matched duty. There is no
single exact payout known before matchmaking. The following **coarse historical
total-run observations** seed the first build; they are not current-patch
measurements, guaranteed bounds, or statistical confidence intervals:

| Roulette | Approximate fraction of current level's required EXP |
| --- | --- |
| Leveling | 40-50% |
| High-level Dungeons | 15-25% |
| Main Scenario | 33-66% |
| Trials | 10-40% |
| Frontline | 50-66% |
| Alliance Raids | 50-66% |
| Normal Raids | 5-10% |

These estimates include the daily reward and ordinary duty EXP. Dungeon EXP and
food/other bonus percentages are **not added on top**, because the eligible boss
portion is unknown. The food control therefore does not change roulette ranges.
Roulettes are considered only when unlocked and meeting level/item-level checks.
Dynamic roulette requirements are obtained from the game's content interface.
Daily rewards are never assumed repeatable when estimating runs to level.

Guildhests, mentor/cap roulettes, deep dungeons, field operations, and non-duty
leveling sources are not modeled. Crafting/gathering and limited jobs show EXP
but do not get standard combat-duty recommendations. A detected cap above 100
disables recommendations until the current reward policy is reviewed.

### Sources

- [EXP mechanics, food, armoury, and boss EXP](https://ffxiv.consolegameswiki.com/wiki/Experience)
- [Heat of Battle III and Squadron Battle Manual non-stacking](https://ffxiv.consolegameswiki.com/wiki/The_Heat_of_Battle_III)
- [Brand-new Ring stacking and level sync](https://ffxiv.consolegameswiki.com/wiki/Brand-new_Ring)
- [Azeyma's Earrings level limit and level sync](https://ffxiv.consolegameswiki.com/wiki/Azeyma%27s_Earrings)
- [Roulette mechanics and variable rewards](https://ffxiv.consolegameswiki.com/wiki/Duty_Roulette)
- [Historical roulette EXP observations, July 23, 2024](https://hardcoregamer.com/final-fantasy-xiv-roulettes-ranked-by-leveling-efficiency/)

The installed client's sheets provide duty names, levels, dungeon rewards, and
unlock requirements at runtime; no web requests or character data uploads occur.
The roulette observations need live validation before treating rankings as reliable.
Future roulette changes should replace the policy in `LevelingMath`, with tests,
rather than applying undocumented future values.

## Build and development install

Requires .NET 10 and the Dalamud development assemblies, normally installed at
`%APPDATA%\XIVLauncher\addon\Hooks\dev`.

```powershell
dotnet build .\LevelingBuddy.csproj -c Release
dotnet test .\LevelingBuddy.Tests\LevelingBuddy.Tests.csproj -c Release
```

In `/xlsettings` > Experimental > Dev Plugin Locations, add the absolute path to
`bin\Release\LevelingBuddy.dll`. Enable **Leveling Buddy** in `/xlplugins`.
The black-and-white crystal/EXP-bar icon is copied to `images\icon.png` beside
the built DLL for Dalamud's development-plugin icon loader. Its illustrated
progress is static artwork, not the current character's live EXP.

## Publishing

Update the project version and the matching four-component `AssemblyVersion`
in `repo.json` together. Run the tests and Release build above, then:

```powershell
.\ValidateRelease.ps1 -Tag v0.2.1
git tag -a v0.2.1 -m "Release Leveling Buddy 0.2.1"
git push origin main
git push origin v0.2.1
```

Use the new version instead of `0.2.1` for subsequent releases. The tag workflow
tests, builds, validates the feed against the packaged manifest, and publishes
`LevelingBuddy.zip` as a GitHub release asset. The custom repository's stable
download URLs resolve to the latest published release. The public icon is
served from `images/icon.png` on the default branch.

## Live-game acceptance checklist

1. Open/close Character; manually close Buddy and verify it stays closed until
   the next Character opening. Test `/levelbuddy` and disabled auto-follow.
2. Switch between combat jobs with different levels, shared class/job pairs,
   capped jobs, limited jobs, and crafting/gathering. Compare displayed EXP with
   the game's EXP bar. Test while level synced and after logout/login.
3. Check dungeon unlock, level, synced-level, and item-level filtering against
   Duty Finder. Select regular and roulette rows; confirm the correct page opens
   without registration. Combat/current-duty opening should be disabled.
4. Compare boss payouts without food, with +3%, and with rare +4%, controlling
   armoury, equipment, rested, and FC/manual bonuses. Verify rounding and totals.
5. Complete each modeled roulette; verify its daily row disappears. Test the
   server daily reset and another character without restarting the plugin.
6. Measure roulette totals at several levels/duties and replace historical
   ranges where necessary. Test Frontline eligibility and its opt-out.
7. Test unsynced/Explorer warnings, food expiration, unavailable game data,
   configuration reload, and plugin unload/reload.
8. Equip and remove supported earrings/rings in either ring slot; test gear-set
   changes, stacking, and each inclusive cutoff and the following level. Confirm
   ordinary similarly named jewelry and glamours do not grant bonuses. Check
   synced activation and a next-duty estimate with a different projected level.
9. Verify the compact size migrates once, manual resizing persists, and light/dark
   themes remain readable without affecting other plugins. Check small notes,
   padding, jewelry icons/tooltips, scrolling, and different global UI scales.
10. Test no food, normal/HQ +3% meals, rare +4% meals, expiration, and the
    detected-food opt-out. Compare the displayed bonus with the actual meal.
11. Put +3% and +4% food/drinks on different pages; verify the red button chooses
    EXP over battle stats. Test NQ/HQ ties, sorted inventories, all three bag
    layouts, missing food, unloaded bags, moving items during opening, and
    opening inventory while the Character window closes. Nothing is consumed.
12. Check Heat of Battle I/II/III and Squadron Battle Manual: displayed 5/10/15%,
    no stacking, expiration/removal, and correct boss payouts with and without
    armoury, food, jewelry and rested. Roulette ranges must remain unchanged.
