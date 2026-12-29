# ChangeLog

## v1.5.0
- Fixed a crash caused by this mod: "Repair now" removed broken fences and roads that had lost the
  junction at one end, and the game crashes when such a segment is deleted. Present since v1.0.
- Fixed: roads next to a repaired one could end up with a "dead end" that no vehicle could pass,
  and paths or driveways that met a removed road between its ends were not rebuilt.
- Fixed: removing a broken road or power line could also remove the point of a building where it
  was connected.
- Fixed: a removed policy from a missing mod stayed in effect in its district, building or line.
- Nothing is removed any more from a city opened while Extra Assets Importer (or another mod) was
  still adding its assets in the main menu. They only looked missing. A message
  offers the way back to the main menu, or, with Asset Migration Utility, to wait until most of
  them are back. It also appears with the automatic repair on. "Repair now" asks before it removes
  anything from such a city.
- After loading a city, a message appears if the scan found something that can crash the game
  (a [SEVERE] line). Its "Open settings" button leads to the mod's options page, where the
  details and the Repair now button are. Nothing is removed by the message itself, and the city
  is paused while it is shown. It is not shown when the automatic repair is on. "Warn me when a
  city can crash" turns both messages off.
- Logs/CrashRepair.log always has the full details, also when the game runs with a lower log level.
- A pending level-up into a missing building is now reported as [SEVERE]: once finished it puts a
  broken building into the city. Level-ups into a building without a zone are cancelled too.
- The CSV reports are rewritten on every scan, also when nothing is found, so they never show an
  earlier city.
- Missing packs are listed by name with the number of objects a repair would remove. "Show missing
  packs" opens a page with links to them on Paradox Mods.
- Roads, pipes and power lines that lost the junction at their end get one again. This happens
  while the city loads, because the game can crash there before anything else could be done. It
  removes nothing, runs with the automatic repair off too, and has its own switch: "Repair road
  ends while loading". Damaged power and water connections are completed at the same time.
- New check, report only: trains and trucks that lost a part, and buildings simulated as zoned
  although their asset no longer is.
- Street trees replaced by something that is not a tree or object are now found too.
- Every run logs the mod and game version, the city and the settings.

## v1.4.0
- Every repair has its own toggle under "Repair options", with a short description, plus
  an "Enable all (recommended)" button. All are on by default. This replaces the split into
  the normal repair and "Advanced cleanup"; unchecked options are still scanned and reported.
  If you use the automatic repair, it now also covers what Advanced cleanup used to gate
  (brands, upgrades, policies, budgets, chirps); untick any you do not want.
- New check: buildings whose asset has no usable zone (no zone set in the asset, an asset bug,
  or a zone from a zone mod that is not enabled). The game's upkeep and about ten other
  simulation jobs read zone data from such a building unchecked, which can crash the game. The
  scan writes one report per source mod (asset names, link, fix) to
  ModsData/CrashRepair/AssetBugs/ for the mod author, and the repair bulldozes the placed
  copies. Signature buildings are only reported, never bulldozed automatically.
- New check: objects whose saved asset reference points at an installed asset of the wrong
  kind (a net lane pointing at an asset-menu category, a prop at a road type, a decal at a
  surface). Nothing is missing, so earlier versions passed them, but the game reads lane,
  road, surface or object data from that asset unchecked as soon as something nearby is
  rebuilt: a crash to desktop when bulldozing a road next to one. They count as broken
  objects and are removed with them (decal containers and their junctions with the roads).
  Found in a save where bulldozing one road always crashed the game.
- Broken objects and broken roads are one option, "Remove broken objects and roads". A road
  rebuilt after a removal reads the lanes, objects and junctions around it unchecked, so
  removing only one of the two could crash the game. With the option off nothing broken is
  removed and the repair rebuilds nothing: the other options still clean their data, and
  buildings without a zone that have their own roads or paths are kept.
- Utility lanes (pipes, cables, fences) that point at an asset without utility lane data count
  as the wrong kind too.
- A broken junction still used by live roads, none of a road type it can take, is no longer
  switched to an unsuitable type: it stays, is reported as [SEVERE] with its id in the log, and
  nothing is rebuilt in that run.
- Every status line in the options starts with a severity label: [SEVERE] (can still crash
  the game), [WARNING], [FIXED], [OK], [INFO], [ERROR]. The labels tell the final outcome of
  the run; a check that failed gets its own [ERROR] line.
- The options page has two tabs. "Repair" shows one status line at the top (how bad it is and
  what to do next), the Repair now button and the details. "Repair options" holds the toggles.
- All texts in the options are rewritten: shorter and in plain words.

## v1.3.0
- The repair restores missing power grid connections where a power line attaches to the
  middle of another line or road. The game only creates that connection when the pieces
  are built together, not when something is attached later, and at load it only logs
  "ElectricityFlowEdge for connected node ... not found!". The scan reports how many.
  It is part of the normal repair, needs no missing mods, and also runs with the
  automatic repair.
- Hardening from a code audit: a failing power-grid check no longer aborts the repair,
  stale entity references in route/vehicle buffers are skipped, a repair follow-up no
  longer carries over to the next city, and an overlong status keeps its "Details" line.

## v1.2.1
- The repair also drops the cargo/passenger statistics the game keeps for a missing station
  type (train, ship and air stations). The game marks that entry as a live reference on every
  save, so it alone kept the load menu asking for a removed rail pack even after every object
  was gone.
- Audited every other place the game marks prefabs as referenced on save; the one remaining
  gap is covered too: a current or upcoming weather effect from a removed climate/weather mod
  (the game only recovers when that entry is empty, not when it is missing) is cleared and the
  weather is re-rolled from the map's climate.

## v1.2.0
- The repair also clears the leftovers that keep spawning broken objects and keep the load
  menu asking for a removed pack: vehicle models chosen for transit lines, trees painted on
  roads, and the map's list of required content.
- New "Advanced cleanup" option (off by default; applies to "Repair now" and, when on, to
  the automatic repair) for the remaining data that can point at missing content: company
  brands, pending building upgrades, policies, service budgets and chirps. Each is handled the way the game itself would.
- The scan reports all of those, names missing assets held by data the mod does not
  handle, says when a "missing" pack is merely disabled in the playset, and when a missing
  asset was dropped from a pack that is still enabled.
- The scan result in the options is shown one finding per line, and the log lists every
  repaired road, junction, building and vehicle.
- Junctions switched to another road type get that type's node tags, and buildings that
  fronted a deleted road are registered with it so the game finds them a new road.
- Deleting a transit line with a missing prefab now also deletes its waypoints and
  segments, as the game's own bulldoze does.
- Roads of a missing road type are now removed the way the bulldozer does it: junctions
  that other roads still use are kept (and switched to a remaining road type) instead of
  being destroyed, which crashed the game.
- The repair now runs through the same frame path as bulldozing, so the game's own cleanup
  of lots, driveways and owned vehicles applies. The automatic repair scans at load and runs
  a moment later, once the city is fully set up.
- Wording: the mod-list tidy-up from v1.1.0 is housekeeping; it does not affect the
  load menu warning.

## v1.1.0
- Repair also cleans the list of mods stored in the save (missing mods and old versions
  of mods), so the load menu stops showing the missing content warning.
- Scan result now reports how many such stale entries the save has.

## v1.0.0
- Initial release.
- Scan on every save load, report in options + CSV.
- "Repair now" button with confirmation.
- Optional "Repair automatically on load" toggle (off by default).
