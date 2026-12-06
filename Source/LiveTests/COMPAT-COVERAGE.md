# Multiplayer Compatibility coverage

Which mods Multiplayer Compatibility patches, how popular they are, and which have a live-test suite. Suites are
listed by `multiplayer-livetests --help` and run with `--suite <name>`; see [README.md](README.md#running-it).

## How the ranking was made

On 2026-12-05, from `codex/rimworld-1.7-integration` of Multiplayer Compatibility:

- Every patch file's `[MpCompatFor]` package IDs and its Steam Workshop links: 217 patch files, 245 package IDs,
  204 Workshop items that still exist.
- Current subscribers from Steam's public `GetPublishedFileDetails`. These count everyone subscribed, on any game
  version, not active 1.7 players.
- The Workshop item's `1.7` tag, and a source repository from the Workshop description or the Vanilla Expanded
  GitHub organization. A mod on GitHub can be tested from a clone; a Workshop-only mod needs the tester to be
  subscribed.

| Share of all subscriptions | Items | Subscriptions |
|---|---|---|
| Top 10 | 10 | 26% |
| Top 30 | 30 | 52% |
| Top 50 | 50 | 66% |
| Tagged 1.7 | 120 | 70% |
| Tagged 1.7, source on GitHub | 89 | 62.5% |
| Not tagged 1.7 | 84 | 30% |

The most popular mods without a 1.7 tag are HugsLib, Pick Up And Haul, Allow Tool, Simple Sidearms, Adaptive
Storage Framework, Hospitality, QualityBuilder, RunAndGun and Blueprints. HugsLib and Allow Tool have unmerged
1.7 ports by anatolix (UnlimitedHugs/RimworldHugsLib#118, UnlimitedHugs/RimworldAllowTool#66, with built
assemblies), which their suites run against through `--mod`. The others wait for 1.7 releases; unofficial
continuations use other package IDs, which compat does not patch.

Vanilla Furniture Expanded and Vanilla Hair Expanded are tagged 1.7 on the Workshop, but their GitHub `About.xml` still
lists 1.6 only; their load folders run the 1.6 assemblies on 1.7, and their suites use those through `--mod`.

## Top 60

DLC is what the mod itself requires; a tester without it cannot run that suite. "(load)" suites check that compat
initializes for the mod and patches it without errors, because the patch has nothing a test can press here yet:
Vanilla Fishing Expanded's menu needs a fishing zone on water, and Vanilla Events Expanded's synced choices are in
event letters and debug tools. The vanilla-furniture-expanded and vanilla-hair-expanded suites change a field while
its gizmo or window draws, so they need both game windows visible, as do vfe-pirates, vfe-factory and
vqe-the-generator.

Beyond the top 60, vfe-insectoids-2 (#68) switches a hive's insect from the client, and vqe-the-generator (#87) moves
a genetron's maintenance slider in its tuning window. vfe-factory covers Vanilla Expanded Framework's production
overclock window through VFE Factory's smelter, on the factory floor it needs. Each of these and vfe-pirates fails
with its compat sync removed, with the client changed and the host not. The framework's ability autocast toggle and
hire dialog have no case yet: no mod found uses the first, and the second needs a hireable faction and a comms console.

| # | Mod | Subscribers | 1.7 | DLC | Source | Compat patch | Suite |
|---|---|---|---|---|---|---|---|
| 1 | HugsLib | 2,504,985 | port | | [1.7 port, PR #118](https://github.com/UnlimitedHugs/RimworldHugsLib/pull/118) | `HugsLib.cs` | hugslib (load) |
| 2 | Vanilla Expanded Framework | 2,059,883 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaExpandedFramework) | `VanillaExpandedFramework.cs` | vanilla-expanded-framework |
| 3 | Pick Up And Haul | 1,778,050 | no |  | [GitHub](https://github.com/Mehni/PickUpAndHaul) | `PickupAndHaul.cs` | waiting: no 1.7 tag |
| 4 | Allow Tool | 1,386,479 | port | | [1.7 port, PR #66](https://github.com/UnlimitedHugs/RimworldAllowTool/pull/66) | `AllowTool.cs` | allow-tool |
| 5 | Humanoid Alien Races | 1,132,232 | yes |  | [GitHub](https://github.com/erdelf/AlienRaces) | `AlienRace.cs` | humanoid-alien-races (load) |
| 6 | Vanilla Furniture Expanded | 1,120,493 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded) | `VanillaFurnitureExpanded.cs` || vanilla-furniture-expanded |
| 7 | Common Sense | 1,095,128 | yes |  | [GitHub](https://github.com/catgirlfighter/RimWorld_CommonSense) | `CommonSense.cs` | common-sense |
| 8 | Smarter Construction | 1,026,930 | yes |  | [GitHub](https://github.com/dhultgren/rimworld-smarter-construction) | `SmarterConstruction.cs` | smarter-construction |
| 9 | Dubs Mint Menus | 1,022,941 | yes |  | [GitHub](https://github.com/Dubwise56/Dubs-Mint-Menus) | `DubsMintMenu.cs` | dubs-mint-menus (load) |
| 10 | Simple sidearms | 970,601 | no |  | [GitHub](https://github.com/PeteTimesSix/SimpleSidearms) | `SimpleSidearms.cs` | waiting: no 1.7 tag |
| 11 | Adaptive Storage Framework | 942,149 | no |  | [GitHub](https://github.com/bbradson/Adaptive-Storage-Framework) | `AdaptiveStorageFramework.cs` | waiting: no 1.7 tag |
| 12 | Vanilla Furniture Expanded - Farming | 917,821 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Farming) | `VanillaFurnitureExpandedFarming.cs` |  |
| 13 | Vanilla Furniture Expanded - Security | 905,573 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Security) | `VanillaFurnitureExpandedSecurity.cs` || vfe-security |
| 14 | Vanilla Furniture Expanded - Power | 898,576 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Power) | `VanillaFurnitureExpandedPower.cs` |  |
| 15 | Vanilla Events Expanded | 837,252 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaEventsExpanded) | `VanillaEventsExpanded.cs` || vanilla-events-expanded (load) |
| 16 | Vanilla Fishing Expanded | 814,250 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFishingExpanded) | `VanillaFishingExpanded.cs` || vanilla-fishing-expanded (load) |
| 17 | Vehicle Framework | 799,264 | yes |  | [GitHub](https://github.com/SmashPhil/Vehicle-Framework) | `VehicleFramework.cs` |  |
| 18 | Hospitality | 765,303 | no |  | Workshop only | `Hospitality.cs` | waiting: no 1.7 tag |
| 19 | Vanilla Hair Expanded | 711,924 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaHairExpanded) | `VanillaHairExpanded.cs` || vanilla-hair-expanded |
| 20 | Dubs Bad Hygiene | 664,879 | yes |  | [GitHub](https://github.com/Dubwise56/Dubs-Bad-Hygiene) | `BadHygiene.cs` | dubs-bad-hygiene |
| 21 | Vanilla Traits Expanded | 659,774 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaTraitsExpanded) | `VanillaTraitsExpanded.cs` |  |
| 22 | Dubs Mint Minimap | 656,410 | yes |  | [GitHub](https://github.com/Dubwise56/Dubs-Mint-Minimap) | `DubsMintMinimap.cs` |  |
| 23 | Vanilla Vehicles Expanded | 620,647 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaVehiclesExpanded) | `VanillaVehiclesExpanded.cs` |  |
| 24 | Vanilla Outposts Expanded | 608,729 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaOutpostsExpanded) | `VanillaOutpostsExpanded.cs` |  |
| 25 | Vanilla Ideology Expanded - Memes and Structures | 605,755 | yes |  | Workshop only | `VanillaIdeologyMemes.cs` |  |
| 26 | Vanilla Brewing Expanded | 603,143 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaBrewingExpanded) | `VanillaBrewingExpanded.cs` |  |
| 27 | Vanilla Psycasts Expanded | 602,093 | yes | Royalty | [GitHub](https://github.com/Vanilla-Expanded/VanillaPsycastsExpanded) | `VanillaPsycastsExpanded.cs` |  |
| 28 | Vanilla Social Interactions Expanded | 584,018 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaSocialInteractionsExpanded) | `VanillaSocialInteractions.cs` |  |
| 29 | RPG Style Inventory Revamped | 579,725 | yes |  | [GitHub](https://github.com/catgirlfighter/-1.0-RPG-Style-Inventory-V3.0-) | `RPGStyleInventory.cs` | rpg-style-inventory |
| 30 | QualityBuilder | 526,088 | no |  | Workshop only | `QualityBuilder.cs` | waiting: no 1.7 tag |
| 31 | Vanilla Factions Expanded - Settlers | 504,054 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Settlers) | `VanillaFactionsSettlers.cs` |  |
| 32 | Vanilla Factions Expanded - Pirates | 482,819 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Pirates) | `VanillaFactionsPirates.cs` |  |
| 33 | Vanilla Plants Expanded - More Plants | 466,944 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaPlantsExpanded-MorePlants) | `VanillaPlantsMorePlants.cs` || vfe-pirates |
| 34 | Misc. Training | 465,989 | yes |  | Workshop only | `MiscTraining.cs` |  |
| 35 | Vanilla Animals Expanded — Endangered | 458,087 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaAnimalsExpanded-Endangered) | `VanillaAnimalsEndangered.cs` |  |
| 36 | RunAndGun | 456,028 | no |  | [GitHub](https://github.com/rheirman/RunAndGun) | `RunandGun.cs` | waiting: no 1.7 tag |
| 37 | Blueprints | 455,637 | no |  | [GitHub](https://github.com/fluffy-mods/Blueprints) | `Blueprints.cs` | waiting: no 1.7 tag |
| 38 | Alpha Animals | 430,164 | yes |  | [GitHub](https://github.com/juanosarg/AlphaAnimals) | `AlphaAnimals.cs` |  |
| 39 | Vanilla Factions Expanded - Empire | 414,624 | yes | Royalty | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Empire) | `VanillaFactionsEmpire.cs` |  |
| 40 | Vanilla Genetics Expanded | 412,198 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaGeneticsExpanded) | `VanillaGeneticsExpanded.cs` |  |
| 41 | LWM's Deep Storage | 403,086 | no |  | [GitHub](https://github.com/lilwhitemouse/RimWorld-LWM.DeepStorage) | `DeepStorage.cs` | waiting: no 1.7 tag |
| 42 | Performance Optimizer | 400,408 | no |  | [GitHub](https://github.com/Taranchuk/PerformanceOptimizer) | `PerformanceOptimizer.cs` | waiting: no 1.7 tag |
| 43 | JecsTools [Deprecated] | 399,106 | no |  | [GitHub](https://github.com/roxxploxx/RimWorldModGuide) | `JecsTools.cs` | waiting: no 1.7 tag |
| 44 | Medical Tab | 394,396 | no |  | [GitHub](https://github.com/fluffy-mods/MedicalTab) | `MedicalTab.cs` | waiting: no 1.7 tag |
| 45 | Vanilla Nutrient Paste Expanded | 381,315 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaNutrientPasteExpanded) | `VanillaNutrientPasteExpanded.cs` |  |
| 46 | Vanilla Factions Expanded - Classical | 364,378 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Classical) | `VanillaFactionsClassical.cs` |  |
| 47 | Vanilla Ideology Expanded - Dryads | 359,924 | yes | Ideology | [GitHub](https://github.com/Vanilla-Expanded/VanillaIdeologyExpanded-Dryads) | `VanillaIdeologyDryads.cs` |  |
| 48 | Vanilla Races Expanded - Sanguophage | 357,982 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Sanguophage) | `VanillaRacesSanguophage.cs` |  |
| 49 | Vanilla Races Expanded - Android | 352,596 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Android) | `VanillaRacesAndroid.cs` |  |
| 50 | Animals Logic | 352,283 | yes |  | [GitHub](https://github.com/quicksilverfox/RimworldMods) | `AnimalLogic.cs` |  |
| 51 | Vanilla Persona Weapons Expanded | 346,702 | yes | Royalty | [GitHub](https://github.com/Vanilla-Expanded/VanillaPersonaWeaponsExpanded) | `VanillaPersonaWeaponsExpanded.cs` |  |
| 52 | Misc. Robots | 341,664 | yes |  | [GitHub](https://github.com/HaploX1/RimWorld-Miscellaneous_Source) | `MiscRobots.cs` |  |
| 53 | Vanilla Factions Expanded - Mechanoids | 337,346 | no |  | Workshop only | `VanillaFactionsMechanoid.cs` | waiting: no 1.7 tag |
| 54 | Designator Shapes | 331,657 | yes |  | [GitHub](https://github.com/merthsoft/designator-shapes) | `DesignatorShapes.cs` | designator-shapes (load) |
| 55 | Vanilla Plants Expanded - Mushrooms | 331,624 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaPlantsExpanded-Mushrooms) | `VanillaPlantsMushrooms.cs` |  |
| 56 | Vanilla Factions Expanded - Medieval 2 | 328,274 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Medieval2) | `VanillaFactionsMedieval2.cs` |  |
| 57 | Vanilla Races Expanded - Hussar | 324,050 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Hussar) | `VanillaRacesHussar.cs` |  |
| 58 | Vanilla Temperature Expanded | 323,627 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaTemperatureExpanded) | `VanillaTemperatureExpanded.cs` |  |
| 59 | Vanilla Races Expanded - Saurid | 322,639 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Saurid) | `VanillaRacesSaurid.cs` |  |
| 60 | Vanilla Psycasts Expanded - Hemosage | 318,509 | yes | Royalty, Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaPsycastsExpanded-Hemosage) | `VanillaPsycastsExpandedHemosage.cs` |  |

## What the suites found

Against the mods' current 1.7 builds, on 2026-12-05:

| Suite | Found | Fixed in compat |
|---|---|---|
| vanilla-expanded-framework | The animal draft gizmo moved out of the `Pawn.GetGizmos` postfix, so compat threw while patching it; the toggle itself stayed synced through Multiplayer's `Drafted` setter | `b0c4aa0` |
| rpg-style-inventory | Dropping from the gear tab threw a NullReferenceException on every peer: the tab built by the sync worker has no `cachedPawn` | `8224f7d` |
| allow-tool | Compat failed to load against the 1.7 port: the newer compiler captures the finish-off closure differently. AT06 then uses the finish-off menu option; with compat's registration removed it fails, because Multiplayer's own job sync loses the melee verb | `738a5ab` |
| vfe-security | Deploy and submerge moved only the presser's concealed barrier: compat's prefix did the transition itself and skipped the method body, where Multiplayer's sync is. Compat also logged an error looking for the turret attack prefix, which the 1.7 build made a postfix | `fb31a4e` |

## Adding a suite

A suite is a class in `Source/LiveTestsRunner` (see `ModSuites.cs`) registered in `Suites.cs`. It names the mods
it needs, and its cases use the test mod's generic actions: spawn a building or a frame, name a colonist or its
apparel, press a button, call a mod method from the interface, use a designator, run the game, and compare
everything the named things save on both peers. Pressing on one peer and comparing both is what makes a missing
sync patch fail: without it, only the presser's game changes. A case for a DLC-only feature passes the DLC as its
last argument, so it is BLOCKED instead of failing on a game without it.
