# Crash Repair

A Cities: Skylines II mod that repairs broken saves. It started as a fix for cities that crash
after mods or asset packs were removed, and by now it is a collection of save fixes.

Get it on [Paradox Mods](https://mods.paradoxplaza.com/mods/156593/Windows).

## What it fixes

Things that can crash the game:

- **Objects, buildings, vehicles and roads of removed mods and assets.** They stay in the save
  and point at something that no longer exists. Sooner or later the simulation touches one and
  the game goes down, often an hour after loading.
- **Objects that point at the wrong kind of asset.** A fence pointing at a menu category, a
  prop pointing at a road type. Nothing is missing, so the game loads fine, and then crashes
  when you build or bulldoze next to one.
- **Buildings whose asset has no working zone.** An asset bug, or a zone mod that is disabled.
- **Street trees painted with a missing tree.** The road keeps respawning the missing trees.

Things that keep the "missing content" warning in the load menu after the objects are gone:
a transit line set to a missing vehicle, the map's requirement list, station statistics, a
leftover weather effect, company brands, pending level-ups, policies, service budgets, chirps.

And two more: missing power connections (not related to removed mods at all), and old
entries in the list of mods the save remembers (harmless tidying).

## How to use it

1. Load the city. The mod scans it by itself and shows the result in its options. If it finds
   something that can crash the game, a message offers to open them. Nothing is removed yet.
2. Press **Repair now** and confirm.
3. Save the city **under a new name** and keep the original as a backup.

The **Repair** tab shows one status line at the top (how bad it is and what to do), the
button, and the details below. Every line starts with a label:

| Label | Meaning |
|---|---|
| `[SEVERE]` | Something that can crash the game is still in the city |
| `[WARNING]` | Leftovers that do not crash the game |
| `[FIXED]` | Repaired |
| `[OK]` | Nothing found |
| `[INFO]` | For your information |
| `[ERROR]` | A check failed, see the log |

The **Repair options** tab has one toggle per repair. All are on by default and
**Enable all (recommended)** turns them back on. A repair that is turned off is still scanned
and reported, just not changed.

**Repair automatically on load (Crash Prevention)** runs the same repairs right after every
city loads. It is off by default.

**Warn me when a city can crash** shows a message after loading when the scan finds a repairable `[SEVERE]`
problem. It is on by default and not needed while the automatic repair is on. The same switch
covers the message about a city that was opened too early, see "Before you repair".

**Repair road ends while loading** is the one repair that does not wait for the button. See
"Roads that lost a junction" below.

## Before you repair

- What the repair removes does not come back if you subscribe to the mod again later. Keep the
  original save.
- A pack that is only disabled in your playset looks exactly like a removed one, so its content
  is removed too. Enable it first if you want to keep it. The scan tells you when it sees this.
- Extra Assets Importer keeps adding assets while the main menu is already open. In a city
  opened before it is done, those assets look missing although they are not. The mod notices this,
  removes nothing (the automatic repair neither) and offers the way back to the main menu, so you
  can load the city again. With Asset Migration Utility you can also wait in the city until most
  objects are back. **Repair now** asks first and has a "Repair anyway" button for emergencies.
- The savegame file on disk is never touched. The repair happens in the loaded city and only
  sticks when you save.
- The mod can't fix every crash, and it does not fix saves that crash while loading. The one
  exception is a road that lost its junction.

## Details of the repairs

**Remove broken objects and roads.** Covers missing assets and wrong-kind assets, for
buildings, vehicles, props, surfaces, lanes, fences, markings and roads. Residents and
companies of removed buildings move out. A junction that other roads still use is kept and
takes the road type of one of them. If none of them fits, the junction stays broken and is
reported as `[SEVERE]`. Objects and roads are one option on purpose: a road rebuilt after a
removal reads everything around it, so removing only half could crash the game. With the
option off nothing broken is removed, and the other repairs only clean their data without
rebuilding any road.

**Roads that lost a junction.** Sometimes a road, pipe or power line stays in a save without the
junction at its end (the game logs `Start node has no ConnectedEdge`). The game reads that
junction without checking while the city loads, so it can crash before any button can be
pressed. This repair therefore runs during loading, also with the automatic repair off. It gives
the road its junction back. Roads are only joined when the save proves that they shared a
junction: by a traffic or track lane that led between them, or by what is left of the power and
water network. A road without such proof gets an end of its own and may need to be connected by
hand. It also completes power and water connections that lost an end. It removes nothing and
leaves a healthy city alone. The log lists the position of every junction, so check those
places: turn restrictions and other settings of the old one are gone. While something else in
the city can crash the game, the traffic lanes across the new junctions are built only once you
press **Repair now**.

**Remove buildings without a zone.** Some growable assets are published with no zone set
(the game logs `Trying to add null prefab in <asset>/SpawnableBuilding`). The building upkeep
and about ten other simulation jobs read zone data from such a building without checking.
Zoning never spawns these, so placed copies come from plop tools or an older version of the
asset. The repair bulldozes them and writes one report per mod to
`ModsData/CrashRepair/AssetBugs/` with the asset names, so you can tell the author. Signature
buildings are only reported, never bulldozed. While something broken stays in the city,
buildings with their own roads or paths are kept.

**Restore power connections.** Where a power line is attached to the middle of another line
or road, the game sometimes loses the link (it logs `ElectricityFlowEdge for connected node
... not found!`) and no power passes there. The repair puts the link back.

**Reset street trees.** Roads painted with a missing tree get their default trees back. Roads
that the repair rebuilds anyway get this even with the option off, otherwise they would respawn
the missing trees at once.

**The load menu leftovers.** Transit lines go back to random vehicles. Missing packs are
removed from the map's requirement list. Statistics of missing station types are dropped. A
missing weather effect is cleared and the weather is re-rolled. Companies get a new random
brand, or none if they have no other. Pending level-ups into a missing or broken building (these can crash the game) are
cancelled and the building stays as it is. Policies, service budgets and chirps of missing
content are removed.

**Show missing packs** opens a page in your browser with every pack the city misses, how many
objects use it, and a link to it on Paradox Mods. The button is there only when a pack is missing.

When a missing asset belongs to a pack you still have enabled, the pack's author removed or
renamed it. The objects are repaired the same way, and the pack rightly stays in the save's
requirements. When a missing asset is still used by something this mod cannot repair (for
example another mod's own data), the scan says so, and the warning stays.

**Clean up the mod list.** The game only ever adds to the list of mods a save has used.
Removing old entries changes nothing you can see.

## Files

- `Logs/CrashRepair.log`: everything the scan found and the repair did, with the mod and game
  version, the city, your settings and a link to every missing pack.
- `ModsData/CrashRepair/missing_prefabs_report.csv` and `secondary_references_report.csv`:
  the same as tables.
- `ModsData/CrashRepair/AssetBugs/`: reports about assets without a zone, for their authors.

## Something still crashes?

Tell me: the [forum thread](https://forum.paradoxplaza.com/forum/threads/crash-repair-mod.1939342/),
an issue here, or a message on the Cities: Skylines Modding Discord. Attach
`Logs/CrashRepair.log` and the game's `Player.log`. Most of these fixes started as somebody's
report.

## How it works

The game keeps an empty placeholder for every asset a save references and cannot find
(`ResolvePrefabsSystem`: `PrefabData` disabled, negative index). An object counts as broken
when its asset reference leads to such a placeholder or to nothing, or to an installed asset
that lacks the data its kind of object needs (a lane needs `NetLaneData`, a road
`NetData`, and so on). Runtime entities the game repairs by itself (`NetCompositionData`,
`EffectInstance`, `LivePath`) are left out, like in the game's own
`PrimaryPrefabReferencesSystem`.

Broken objects are removed the way the bulldozer does it (the `Deleted` tag, in the tool
phase of the frame), so the game's own systems clean up everything that pointed at them.

The load menu warning comes from `contentPrerequisites` in the save's metadata. The game
recomputes it on every save: a pack is listed while anything in the save still references
one of its assets, also through a placeholder. That is why removing the objects is sometimes
not enough, and why each of the leftovers above has its own repair.

## Removing the mod

Safe at any time. The mod adds no data to your saves. Repairs you already saved stay.

## Building

Standard CSII mod toolchain: `dotnet build` builds and deploys to the local mods folder. It
needs the environment variables set up by the official mod template.

Check out my other mod, [Realistic Vehicle Colors](https://mods.paradoxplaza.com/mods/143394/Windows) :)
