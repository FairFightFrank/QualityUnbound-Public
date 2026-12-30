# Quality Unbound

Quality Unbound is a Barotrauma mod that extends crafting and loot beyond Masterwork. A Q4 item is **Legendary**. A Q5 item is **Legendary +1**. Hover over an item to compare its base and effective stats, then hold Shift for more detail.

**Version 0.2.31 · Multiplayer testing in progress.** This repository contains the C# source, game content definitions, build scripts and automated tests. See [Building and testing](BUILDING.md) for a local build.

## Getting started

1. Install [LuaCsForBarotrauma](https://steamcommunity.com/sharedfiles/filedetails/?id=2559634234). Choose either the [Quality Unbound Workshop subscription](https://steamcommunity.com/sharedfiles/filedetails/?id=3858636870) or a local build.
2. Under **Mods → Installed Mods**, enable LuaCs and one copy of Quality Unbound. Disable Extra Quality & Mob Tiers to avoid overlapping quality systems.
3. Apply changes, review the game's C# approval prompt and restart. Open **Settings → Mod Gameplay Settings → Quality Unbound** to adjust the rules.

## Changes in 0.2.31

- Fixed a multiplayer sync timer that could leave items showing Masterwork when the server had already applied a higher grade.
- Newly crafted items and equipment upgrades now refresh the tooltip while you hover. Reconnecting restores current grades and remaining medicine effects.
- Fixed poison updates when no other medicine is active. The server stops sending effect updates after the last effect expires.
- Update the host and all players together. If items stop syncing for more than six seconds, `qu_status` reports the stall.

## Changes in 0.2.30

- Turrets aim steadily at extremely high Weapons levels. Your crew keeps the full skill level.
- Small XP gains accumulate across saves. When [Skills Unbound](https://github.com/FairFightFrank/SkillsUnbound-Public) 0.1.3 is active, it handles XP and skill caps.
- Player-owned Home & Harbor outposts put up to 100 physical items per resource group in the room by default. Workstations keep any lower limits. Excess stock stays in reserve. If both mods are active, the lower configured stock limit wins.

**Planned change for 0.3.0**

Quality Unbound still lets you gain skills above 100 in this release. Starting with 0.3.0, use Skills Unbound or another compatible skill mod if you want to continue gaining skills past 100. Crafting will still use your crew's full skill levels. Skills Unbound remains optional.

## How quality works

Skills can advance past 100. Eligible crafts earn one extra quality level for every 20 points over 100 in the lowest required skill. A recipe that checks only Weapons gains five extra levels at Weapons 200. Talents and rare loot can also raise quality.

**Unlimited** is the default. **Capped** limits effective quality to a configurable maximum, initially Q20. The item keeps its stored grade when the cap changes.

| Equipment | Examples of effects |
| --- | --- |
| Weapons, ammunition and explosives | Damage, firing intervals and blast damage. Ammunition keeps its own grade. |
| Armor, tools and supplies | Protection, swimming speed, repair speed, reach and usable fuel or charge capacity. |
| Medicine and poisons | Potency, timed effects and poison persistence. Native affliction limits still apply. |
| Home & Harbor meals | Farming affects cooking quality. Food has separate potency and duration settings. |
| Cybernetics | Existing bonuses scale, and built-in tools and weapons follow the limb's grade. |
| Submarine machinery | Power generation, battery capacity, grid tolerance, fabrication speed and turret performance. |

Raw materials and crafting-only ingredients stay ungraded. Standard components on modded items can benefit automatically. Custom scripted effects may require specific support.

Enter per-quality rates as decimals. Both `0.01` and `0,01` mean 1% per level. At Q20 that gives a 20% bonus. Apply changes and restart Barotrauma to use the new rates. Existing settings and native item coefficients are preserved.

## Upgrading a submarine

Craft a Machinery Upgrade Kit at a fabricator with two steel, two copper and one plastic. Equip it in both hands, aim at a nearby installed machine and press **Use**. A Q20 kit raises a Q5 machine to Q20. If the machine is already Q20 or better, you keep the kit.

Choose floating labels, electrician's goggles or both to see condition, quality and shipyard upgrades. Upgrade relays and junction boxes before testing a much stronger reactor.

## Testing and troubleshooting

Use a disposable Sandbox round first. The host and all players need matching builds with LuaCs and C# enabled. The server supplies the gameplay settings.

Open F3 and run `qu_status`. Anyone can check their local client, including the host, without admin permissions or playtest commands. Run the command directly in the dedicated server console to see how many clients are ready.

- Compare the eight characters after `Sync` on both ends. Different IDs mean the builds differ.
- If the client reports no reply, check that the server loaded LuaCs and Quality Unbound. The message alone cannot identify why the server is silent.
- `syncReady=True` describes local readiness. Look for `Server confirmed the rules` to verify that the server received the client's confirmation. The item and character counts show how many tracked objects received updates.

Each new round gives clients a fresh confirmation timeout. If synchronization fails, include the status lines from both ends in your report.

For single-player tests, turn on **Enable playtest commands**, apply and restart. Type `qu_give revo` and press Tab to complete the item identifier. Then enter a grade, for example `qu_give revolver 20`. Playtest commands default to off.

If you report a problem, include the mod and game versions, the item identifier, grade, enabled integrations and steps to reproduce it. For multiplayer, include what each player saw. Redact names, account details and local paths from any logs.

## License

The original code and content definitions are available under the [MIT License](LICENSE). The mod references textures in the installed game. Game files and third-party libraries are separate dependencies.
