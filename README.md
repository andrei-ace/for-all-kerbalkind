# For All Kerbalkind

For All Kerbalkind is a fan-made campaign for **Kerbal Space Program 1.12.5**, inspired by the alternate-history space race in *For All Mankind*. The Soviet Union reaches the Moon first and the race continues. Play both seasons as standalone scenarios or Career contracts, or build your own missions in Sandbox with the supplied ships and modular parts.

![Animated preview of both seasons, from the first Mun landings and original Jamestown to the expanded outpost, Pathfinder escort and Apollo–Soyuz](docs/campaign-scenarios.gif)

[Install and start](#install-and-start) · [Season 1](#season-1) · [Season 2](#season-2) · [Build from source](#build-from-the-source-checkout) · [Campaign site](https://andrei-ace.github.io/for-all-kerbalkind/)

## Install and start

1. Enable the **Breaking Ground** expansion for Jamestown's servos and hydraulic landing gear. Install ModuleManager, Contract Configurator and its Harmony dependency alongside For All Kerbalkind. The release was tested with ModuleManager 4.2.3 and Contract Configurator 2.14.0. [ModuleManager](https://github.com/sarbian/ModuleManager/releases) · [Contract Configurator](https://github.com/KSP-RO/ContractConfigurator/releases) · [Harmony for KSP](https://github.com/KSPModdingLibs/HarmonyKSP/releases)
2. Download `FAMSeasons.zip` for both seasons. For a first install, unzip it into the folder that contains KSP and merge `GameData`, `Ships`, and `saves/scenarios`. For an existing install, follow the upgrade steps below first. The base game supplies the recovery parachutes, cabin interiors and engine effects. [Current campaign download](https://andrei-ace.github.io/for-all-kerbalkind/#install) · [Tagged releases](https://github.com/andrei-ace/for-all-kerbalkind/releases)

### Standalone scenarios

After installation, choose **Start Game → Scenarios → Red Mun** to begin on the launchpad with a crew and an on-screen checklist. Choose a **FAM S1** or **FAM S2** entry to fly another chapter directly. CommNet and crew experience limits are disabled in the standalone scenarios.

The **Mission Checklist** names the active craft, shows the next action, and marks it complete when the flight meets the objective. Use its **Switch to** button at a safe point to fly the next craft.

KSP's **Load** button resumes an existing scenario's `persistent.sfs`. If it opens the Space Center, select your saved craft in the Tracking Station. To use a new scenario start, close KSP and move the matching progress folder out of `saves/scenarios`. Keep the adjacent `.sfs` template in place and open the entry again. Preserve the progress folder before using KSP's **Restart** button, which deletes that folder.

### Career and Science

In Career, start with stock **Heavy Rocketry** and **Survivability**, then **Mun Launch Vehicles** and **Soviet L3 Landing System**. Upgrade the Launch Pad and Astronaut Complex to level 2. Purchase individual parts when your difficulty settings require it.

Mission Control offers **Red Mun → Apollo 11 → Jamestown Campaign** as you complete each predecessor and unlock every part on the supplied mission craft. The five Season 2 chapters follow the Jamestown Campaign. Science mode uses the same research tree.

### Sandbox

In Sandbox, enter the VAB and select **Load**. Search for **FAM S1** or **FAM S2**. Open the SPH for the Pathfinder carrier and orbiter. If a save hides stock craft, copy the supplied files from `Ships/VAB` and `Ships/SPH` into the matching folders under `saves/<your save>/Ships`.

### Upgrade a manual ZIP install

1. Close KSP. Move the old `GameData/FAMSeasons` folder outside `GameData` before extracting the new archive. This clears out the previous contract definitions. Back up `saves/scenarios` before moving any progress.
2. If you have the earlier Season 2 preview, move the four old scenario `.sfs` templates out of `saves/scenarios` and their matching `.png` banners out of `saves/scenarios/banners`. The table gives their filenames without extensions.
3. If you have progress, rename the matching progress folders under `saves/scenarios` to the new names. Keep the older progress folder in your backup if the new folder already exists. Then extract the new archive and use **Load** in the Scenarios menu to resume.

| Earlier preview | Current scenario |
| --- | --- |
| `FAM S2.5 Jamestown Expansion` | `FAM S2.2 Jamestown Expansion` |
| `FAM S2.2 Pathfinder` | `FAM S2.3 Pathfinder` |
| `FAM S2.3 Apollo-Soyuz` | `FAM S2.4 Apollo-Soyuz` |
| `FAM S2.4 Jamestown Blackout` | `FAM S2.5 Jamestown Blackout` |

## Season 1

Season 1 follows the Soviet N1 and Apollo 11 to the Mun and establishes Jamestown at Shackleton. Both seasons use the same surveyed shelf at 83.10809° S, 21.77676° E. [Shackleton landing chart](docs/jamestown-landing-site.md)

### Season 1 film

Watch the Soviet and American flights in KSP, from liftoff on Kerbin to a crewed outpost on the Mun.

[![Play the Season 1 in-game film, The Race to the Mun](docs/season-1-in-ksp.jpg)](docs/season-1-in-ksp.mp4)

[Watch on the campaign site](https://andrei-ace.github.io/for-all-kerbalkind/#season-1) · [Original YouTube trailer](https://www.youtube.com/watch?v=cf8Nhy6frKE) · [How we built the mod and filmed the trailer](docs/how-season-1-was-made.md) · [Flight guide](docs/flight-guide.md) · [Jamestown in daylight](docs/jamestown-on-the-mun.jpg)

### Season 1 missions

| Mission | Starting point | Objective |
| --- | --- | --- |
| [Red Mun](saves/scenarios/FAM%20S1.1%20-%20Red%20Mun.sfs) | Soviet N1-L3 on the Kerbin launchpad, with two Kerbals aboard the LOK | Launch, land the LK, reunite by docking or EVA, and recover both crew. |
| [Apollo 11](saves/scenarios/FAM%20S1.2%20-%20Apollo%2011.sfs) | American Saturn V on the Kerbin launchpad, with three Kerbals aboard Columbia | Land two Kerbals in Eagle and return all three crew to Kerbin. |
| [Jamestown Campaign](saves/scenarios/FAM%20S1.3%20-%20Jamestown%20Campaign.sfs) | Apollo 15’s Falcon on the Mun near Shackleton in daylight, with Endeavour, the habitat delivery stack, the LSAM, and Osprey in Mun orbit | Return a Shackleton core, deliver and crew the base, and use the same LSAM for the rescue. |

For the Jamestown survey, right-click Falcon’s sampler on the landing deck, choose **Drill a regolith core**, then select **Keep Experiment**. The checklist follows the survey, base delivery, and rescue.

The pad stacks begin at zero throttle with their engines shut down. Stage the lunar train at zero throttle to separate the craft and arm both engines. Columbia and the LOK each have a service burn stage, a service separation stage, and a dedicated two-chute stage. The survey craft, habitat, and LSAM stay in the same Jamestown flight save as the objectives advance. [Flight guide and objective criteria](docs/flight-guide.md)

The 47 custom parts unlock across six new research nodes. Apollo 11 awards enough science for the three Jamestown nodes. Jamestown also needs a level 2 VAB for its 51-part delivery stack and level 2 R&D for rescue fuel transfer. Osprey spawns in polar Mun orbit when you accept the campaign. [Flight guide and fuel budgets](docs/flight-guide.md)

### Season 1 model review

[Season 1 fleet plate](docs/season-1-fleet.png) · [Season 1 spacecraft and editable models](docs/season-1-model-review.md) · [Columbia’s hatch, service separation and rendezvous](docs/season-1-model-review.md#apollo-csm-and-lunar-module)

![Blender review of modular Jamestown with a side airlock, four landing pads, and separate exposed tanks and stock Sparks](docs/models/jamestown-assembled.jpg)

After jettisoning the delivery fairing, choose **Release roof airlock** on the habitat. Dock it at any of the four side ports and use that port’s F-12 servo to roll the stairs upright. **Gear** (default **G**) operates the hydraulic lift. Deploy the stairs and transfer a Kerbal into the airlock for EVA. A lower stair flight reaches toward the ground at expansion height. **Lights** (default **U**) switches the landing and stair lights. [Model review, packing cutaway and flight controls](docs/season-1-model-review.md#jamestown)

### Season 1 cast

The standalone scenarios include all ten principal Season 1 profiles. The crew textures use KSP's animated head meshes with original hairlines, colors, and facial details. Pilots use stock flight skills, while the ground staff use stock traits as gameplay counterparts to their roles. [Apple TV's Season 1 cast and character credits](https://www.apple.com/tv-pr/originals/for-all-mankind/cast-crew/)

| Counterpart | Kerbal | Role |
| --- | --- | --- |
| Ed Baldwin | Eddwin Kerman | Pilot, lunar commander |
| Gordo Stevens | Gordo Kerman | Pilot, Jamestown crew |
| Tracy Stevens | Tracie Kerman | Pilot, first women astronaut class |
| Karen Baldwin | Karrin Kerman | Civilian operations and crew support, Scientist slot |
| Margo Madison | Margo Kerman | Engineer, Mission Control |
| Ellen Waverly | Ellyn Kerman | Pilot, Apollo 24 survivor |
| Danielle Poole | Danni Kerman | Engineer, Jamestown crew |
| Octavio Rosales | Oktavio Kerman | Engineer, ground maintenance |
| Aleida Rosales | Alayda Kerman | Engineer, student profile |
| Molly Cobb | Mollie Kerman | Pilot, Shackleton survey |

## Season 2

The Jamestown expansion starts at the outpost established in Season 1. Fly the freight and construction missions first, then Pathfinder’s escort, Apollo–Soyuz, and the rescue at Shackleton.

### Season 2 film

[![Play the Season 2 in-game film, The Jamestown Expansion](docs/season-2-in-ksp.jpg)](docs/season-2-in-ksp.mp4)

The film opens at the base established in Season 1. Sea Dragon brings the power annex, and a rover fits the first new corridor. The Yard Control computer tracks the build as the jib raises the control room. The finished wing gives way to Pathfinder’s Mun escort and runway return, Apollo–Soyuz, and the rescue at Shackleton. [Cinematic MP4](docs/season-2-in-ksp.mp4) · [Watch the yard sequence](https://andrei-ace.github.io/for-all-kerbalkind/#yard-controls) · [Daylight Yard Control still](site/yard-assembly-console.png)

### Season 2 missions

| Mission | Objective |
| --- | --- |
| [Sea Dragon](saves/scenarios/FAM%20S2.1%20Sea%20Dragon.sfs) | Launch from the ocean and deliver the annex to Jamestown. |
| [Jamestown Expansion](saves/scenarios/FAM%20S2.2%20Jamestown%20Expansion.sfs) | Land the power hall, unload the tractor and its detachable jib, then fit each corridor, room and solar crown individually. Dock seven berths and staff the new wing. |
| [Pathfinder](saves/scenarios/FAM%20S2.3%20Pathfinder.sfs) | Air-launch from the carrier, rendezvous with Sea Dragon 17 above Kerbin, escort the freighter into Mun orbit and bring the crew back to the KSC runway. |
| [Apollo–Soyuz](saves/scenarios/FAM%20S2.4%20Apollo-Soyuz.sfs) | Dock in Kerbin orbit, exchange a visitor and bring both crews home. |
| [Jamestown Blackout](saves/scenarios/FAM%20S2.5%20Jamestown%20Blackout.sfs) | Land at the annex, reset its breaker on EVA and shelter the repair crew. |

[Season 2 flight guide and landing controls](docs/season-2-flight-guide.md)

### Season 2 practice flights

To start after the hall lands, copy the **Jamestown - Yard Assembly** save into `saves/scenarios` in your KSP installation and open it from **Start Game → Scenarios**. You begin aboard the tractor with the hall already on its pad. Follow the Mission Checklist to unload the equipment and build the wing. [Download the Yard Assembly save](https://andrei-ace.github.io/for-all-kerbalkind/demos/season-2/Jamestown%20-%20Yard%20Assembly.sfs) · [Save in the source checkout](demos/season-2/Jamestown%20-%20Yard%20Assembly.sfs)

Three Sandbox flights put Pathfinder’s relay, refueling depot or station junction in orbit. At Jamestown, practice refueling the LSAM on EVA or drive the solar-powered transporter with a pilot on local radio watch. [Sandbox demo files](demos/season-2/)

### Season 2 model review

[Season 2 fleet plate](docs/season-2-fleet.png) · [Animated fleet introduction](docs/season-2-scenarios.gif) · [Hardware and editable models](docs/season-2-model-review.md)

![Blender review of the assembled Jamestown expansion. The original habitat is on the left, the solar-crowned control room is in the center, the laboratory is behind it and the power hall is on the right.](docs/models/s2-expansion-outpost.jpg)

A straight passage connects the original Season 1 habitat to the control room. The rear elbow leads to the laboratory, and the short collar connects the power hall. Use the detachable jib to place the smaller modules along the route shown in Yard Control. The tractor’s lift table picks up the power hall directly. [Editable Blender assembly](art/season-2/modular/jamestown-expansion.blend) · [Annotated floor plan](docs/models/s2-expansion-layout.jpg) · [Completed wing in KSP](docs/models/s2-expansion-ksp-outpost.jpg) · [Assembly guide](docs/season-2-flight-guide.md#building-the-wing)

Pathfinder’s rounded nose and six cockpit panes are visible from the front quarter and head-on. [Forward-quarter model view](docs/models/s2-pathfinder-forward-quarter.jpg) · [Six-pane cockpit view](docs/models/s2-pathfinder-cockpit.jpg) · [Runway rollout in KSP](docs/models/s2-pathfinder-ksp-landing.jpg)

Fit the **LR-2 Mun landing radar** to any craft for manual guidance. The annex and rescue ferry each carry one, with four stock LT-05 legs and roof-mounted OX-STAT solar panels. Soyuz carries two folding SP-W arrays. Pathfinder has selectable air-breathing and orbital propulsion, a docking port and an articulated cargo arm.

For surface EVA from a lunar lander, choose **Extend Ladder** on its cabin. The rescue LSAM and the power annex each have a stock Kelus ladder between two landing legs. [LSAM boarding route](docs/models/s2-rescue-lsam-boarding.jpg) · [Annex boarding route](docs/models/s2-annex-boarding.jpg)

### Season 2 cast

The roster follows the supplied KSP scenarios and the crew-rotation practice flight. [Series cast credits](https://www.apple.com/tv-pr/originals/for-all-mankind/cast-crew/) · [Wubbo Ockels at ESA](https://www.esa.int/articles/about-us/directorates/human-and-robotic-exploration/astronauts/wubbo-j-ockels)

| Counterpart | Kerbal | Season 2 assignment |
| --- | --- | --- |
| Campaign character | Jules Kerman | Radio watch in the original Jamestown habitat |
| Campaign character | Rina Kerman | Jamestown control room watch |
| Campaign character | Mira Kerman | LSAM rotation pilot, power hall crew |
| Campaign character | Tobin Kerman | LSAM rotation engineer, laboratory crew |
| Ed Baldwin | Eddwin Kerman | Pathfinder pilot on the Sea Dragon 17 escort |
| Molly Cobb | Mollie Kerman | Pathfinder pilot on the Sea Dragon 17 escort |
| Danielle Poole | Danni Kerman | Apollo crew on the joint flight |
| Wubbo Ockels | Wubbo Kerman | Apollo crew on the joint flight |
| — | Aleksei Kerman and Lev Kerman | Returning Red Mun crew aboard Soyuz |
| Gordo Stevens | Gordo Kerman | LSAM crew on the Blackout rescue |
| Tracy Stevens | Tracie Kerman | LSAM crew on the Blackout rescue |
| Ellen Waverly | Ellyn Kerman | Apollo pilot in the crew-rotation practice |

## Later seasons

| Season | Planned setting | Ships, technology and campaign direction |
| --- | --- | --- |
| 3 | Kerbin orbit and Duna | Polaris, Phoenix, Sojourner and Mars-94 compete to establish a foothold at Happy Valley |
| 4 | Duna and the asteroids | Unity crew transfers, Ranger asteroid handling and the Goldilocks capture |
| 5 | Duna and Laythe | Surface hoppers and a Sojourner-T expedition to the stock analogue of Titan |

Seasons 3 through 5 are planned.

## Build from the source checkout

The game payload lives in `GameData/FAMSeasons`, `Ships/VAB`, `Ships/SPH` and `saves/scenarios`. The generators in `tools/` define the parts, craft, research and missions. Use Python 3.10 or newer and a KSP installation with Breaking Ground. [Season 1 editable assemblies](art/season-1/modular/) · [Season 2 editable assemblies](art/season-2/modular/)

### Package or regenerate the game files

```sh
python3 tools/verify.py --ksp-root "/path/to/Kerbal Space Program"
python3 tools/build.py --package-only --ksp-root "/path/to/Kerbal Space Program"
```

The second command verifies the extracted archive and writes `dist/FAMSeasons.zip`. The GitHub release tag identifies the version. To regenerate configs, ships, contracts and scenario starts, run `python3 tools/build.py --ksp-root "/path/to/Kerbal Space Program"`.

### Install into an isolated copy

```sh
FAM_KSP_ROOT="/path/to/isolated KSP" ./dist/"For All Kerbalkind.command" --install-only
```

On macOS, the launcher installs the archive into the specified game. To open it from Finder, save the absolute path to your isolated KSP folder on one line in `dist/.ksp-root`. Set `FAM_SANDBOX` to the name of an existing Sandbox save to install the editor craft and supplied practice flights there.

### Edit the Blender assemblies

The Blender workflow uses the KSP add-on to inspect exported meshes with actual stock and DLC fittings. [Blender KSP add-on revision](https://github.com/taniwha/io_object_mu/tree/ff04234928b2e66f92d2d1325225e9a29f0b415c)

Export the edited Jamestown expansion modules before building.

```sh
blender -b art/season-2/modular/jamestown-expansion.blend --python tools/blender_expansion_parts.py -- --from-scene
```

The generator writes the ten KSP meshes and their textures. The stock ports, wheels, engines and solar panels come from the player’s installation.

### Validate the release

The .NET SDK compiles the gameplay plug-in against the assemblies in your KSP installation. KSP runs the compiled plug-in with Unity's Mono runtime. The stock smoke test uses the game's configuration reader. On macOS it uses the bundled Mono runtime and Command Line Tools. On Linux install Mono for the test runner.

```sh
python3 tools/build_plugin.py --ksp-root "/path/to/Kerbal Space Program"
python3 tools/stock_smoke.py --ksp-root "/path/to/Kerbal Space Program"
python3 tools/test_campaign.py --ksp-root "/path/to/Kerbal Space Program" --output "/path/to/new/test"
python3 tools/test_saturn_ascent.py --ksp-root "/path/to/Kerbal Space Program" --output "/path/to/new/ascent-test"
python3 tools/test_pathfinder.py --escort mission --ksp-root "/path/to/Kerbal Space Program" --output "/path/to/new/escort-flight"
python3 tools/test_pathfinder_bay.py --ksp-root "/path/to/Kerbal Space Program" --output "/path/to/new/bay-test"
python3 tools/test_lander_access.py --ksp-root "/path/to/Kerbal Space Program" --output "/path/to/new/boarding-test"
```

The release checks apply the research patches to the stock tree and validate the packaged configs, crew, attachment poses, staging and fuel. The desktop campaign test opens all eight scenario entries, checks fresh starts and resumed progress, inspects the Season 2 Sandbox catalogue, and loads the three orbital demos and the surface refueling practice flight. In Career it exercises the unlocks and tracked objectives. The launcher in `dist` syncs the verified archive before starting the isolated game.

The boarding test uses stock EVA controls to descend, stand on the Mun, climb back up and reboard each cabin. It exercises Jamestown's stairs at both lift heights. Pass an existing rescue touchdown save with `--legacy` or an early ferry with its original cabin and four LT-05s with `--early-rescue` to check a saved flight.

### Preview or export the site

Open `site/index.html` directly from the working checkout to preview the showcase. The preview loads its images and films from the checkout and downloads playable files from GitHub Pages. After building the release, run `python3 tools/build_site.py --output "/path/to/new showcase"` to export it for GitHub Pages with the existing films, compact gameplay ZIP and individual practice saves.

### Record the in-game reel

Run with the .NET SDK and ffmpeg installed. The tool builds a capture plug-in, stages the shots in a disposable copy of the modded KSP installation, then writes a reel and individual stills to the output folder.

```sh
python3 tools/render_scenarios.py --list-shots
python3 tools/render_scenarios.py --ksp-root "/path/to/Kerbal Space Program" --output "/path/to/new capture folder"
```

Use `--shot <name>` to record an individual scene. To replace it in the full reel, run `--assemble --output <original-folder> --retake <completed-shot-folder>`. Each retained scene must have completed its flight checks. The output folder holds the raw frames, `stills/`, and `season-1-in-ksp.mp4`.

For the Season 2 film, use `--season 2 --frames 100` and supply the checkpoint folder with `--flight-checkpoints`. The Pathfinder shots use `pf-carrier-climb.sfs`, `pf-pre-release.sfs`, `pf-airbreathing.sfs`, `pf-vacuum-burn.sfs` and `pf-mun-sunward-formation.sfs`. The reel shows a daylight replay from `pf-runway-approach.sfs`. The capture tool's parked runway view uses `pf-runway-landing.sfs`. The construction footage uses `construction-hall-final.sfs`, `yard-berth-passage.sfs` and `yard-hall-carried.sfs`. The completed outpost and rescue use `lsam-radar-final.sfs`, `lsam-touchdown.sfs`, `blackout-at-breaker.sfs` and `blackout-completed.sfs` from `tools/test_sea_dragon.py`. `--season 2 --list-shots` lists the scenes in film order. The assembled film and its poster are `season-2-in-ksp.mp4` and `season-2-in-ksp.jpg`.

## Credits

- The campaign is inspired by *For All Mankind*, created by Ronald D. Moore, Ben Nedivi, and Matt Wolpert and produced by Sony Pictures Television for Apple TV+. [Apple's series credits](https://www.apple.com/tv-pr/news/2022/03/apples-coda-ted-lasso-for-all-mankind-and-carpool-karaoke-the-series-honored-at-2022-producers-guild-awards-and-more/)
- Jamestown's exterior proportions and landing arrangement draw on Daniel Jennings's set designs and *For All Mankind* screen imagery collected by Human Mars. [Jennings's Jamestown drawings](https://drjennings7.artstation.com/projects/obQ4GJ) · [Human Mars Season 1 exterior references](https://www.humanmars.net/2021/03/jamestown-us-moon-base-in-season-1-of.html)
- Futurographer's Project Grey fan art inspired the modular airlock's roof-stowed launch arrangement. [Project Grey launch study](https://www.reddit.com/r/ForAllMankindTV/comments/1spgs78/launch_of_jamestown_and_the_missions_before_it/)
- The Season 4 roadmap references the show's Art Directors Guild submission, which credits Seth Reed for production design, Ellen King for supervising art direction, and Kimberly Wannop for set decoration. [Season 4 design submission](https://assets.adg.org/media/submissions/2023-10-30_21-10-15/FAM_ADG_14mb.pdf)
- The Saturn V and Apollo parts depict hardware from NASA's Apollo program. The N1-L3 parts depict the Soviet lunar program chronicled by engineer Boris Chertok. [NASA's Apollo program history](https://www.nasa.gov/the-apollo-program/) · [Chertok's *Rockets and People, Volume IV*](https://www.nasa.gov/wp-content/uploads/2023/04/sp-4110-vol4.pdf)
- The exterior meshes and livery were made for this fan mod. The craft and captures reference stock assets from Squad's *Kerbal Space Program*. The part files credit NovaSilisko for the Mk2-R parachute, OX-STAT, ladder, girders, and Z-100 battery, Squad for the Communotron 16-S and rover wheels, AlexanderM for the Clamp-O-Tron and Probodobodyne QBE, and Porkjet for the Mk1 Crew Cabin. The game also supplies the cockpit interiors, engine effects, and fairing textures. [Kerbal Space Program credits on Steam](https://store.steampowered.com/app/220200/Kerbal_Space_Program/)
- Jamestown uses the stock 48-7S Spark, the Breaking Ground F-12 servo and 1P2 cylinder by RoverDude, and the stock Clamp-O-Tron by AlexanderM. The airlock, stair flight, shrouds, descent tanks, frame, footpads and light fixtures are original mod meshes. The fixtures use KSP’s stock lighting system. The editable assemblies store stock and DLC attachment references. [Kerbal Space Program credits on Steam](https://store.steampowered.com/app/220200/Kerbal_Space_Program/)
- The Blender workflow uses Bill Currie's `io_object_mu` add-on. The source checkout includes its standalone `mu.py` codec under GPL-2.0-or-later, with the license and upstream notice in `tools/vendor/`. [Pinned add-on revision](https://github.com/taniwha/io_object_mu/tree/ff04234928b2e66f92d2d1325225e9a29f0b415c)
- ModuleManager was created by Ialdabaoth and is maintained by sarbian and contributors. Contract Configurator was created by Jeremie Rossignol (nightingale) and is maintained by KSP-RO and contributors. Harmony for KSP is distributed by KSP Modding Libraries and uses Andreas Pardeike's Harmony library. [ModuleManager](https://github.com/sarbian/ModuleManager) · [Contract Configurator](https://github.com/KSP-RO/ContractConfigurator) · [Harmony for KSP](https://github.com/KSPModdingLibs/HarmonyKSP) · [Harmony](https://github.com/pardeike/Harmony)
