"""Record the two seasons' flight reels in a disposable KSP 1.12.5 copy."""

import argparse
import os
import platform
import re
import shutil
import subprocess
import tempfile
from collections import Counter
from dataclasses import dataclass
from math import acos, dist, pi, sin
from pathlib import Path
from zipfile import ZipFile

from build_plugin import compile_csharp, managed_directory
from build_review import review_craft
from config import Node, read_node
from craft import Craft, fleet
from crew import ALEXEI, BUZZ, ELLEN, MICHAEL, NEIL
from parts import ROOT
from scenarios import (
    EPOCH,
    KERBIN,
    KERBIN_RADIUS,
    Orbit,
    Scenario,
    Start,
    Surface,
    flight_kit,
    habitat,
    lander,
    orbiter,
    scenario_state,
    scenarios,
)

SAVE_FOLDER = "FAM Preview"
MANIFEST = "capture.cfg"
FPS = 25
WIDTH, HEIGHT = 1920, 1080


@dataclass(frozen=True)
class Shot:
    name: str
    title: str
    flights: tuple[Start, ...]
    distance: int
    action: str = ""
    partner: str = ""
    heading: int = 0
    elevation: int = 9
    epoch: int = EPOCH
    checkpoint: str = ""
    frames: int | None = None


def entry_orbit():
    """Start above Kerbin's atmosphere on a Mun-return ellipse."""
    periapsis = KERBIN_RADIUS + 36_000
    axis = (12_000_000 + periapsis) / 2
    eccentricity = 1 - periapsis / axis
    anomaly = -acos((1 - (KERBIN_RADIUS + 150_000) / axis) / eccentricity)
    return Orbit(axis, anomaly=anomaly - eccentricity * sin(anomaly), eccentricity=eccentricity, body=KERBIN)


def shots():
    red, apollo, jamestown = scenarios()
    falcon, _, _, ferry, osprey = jamestown.flights
    lk = lander("LK", "famLK", "famLKPlatform")
    # Landing patches surveyed in KSP's stock terrain with the Sun above the local horizon.
    lk_site = Surface(0.24, 69.08, 4115.21)
    eagle_site = Surface(1.34, 24.14, 807.62)
    from season2_scenarios import HABITAT_SITE
    from yard_site import campaign_node
    habitat_site = HABITAT_SITE
    eagle_landed = lander("Eagle", "famLMAscent", "famLMDescent")
    eagle = Craft("Eagle", "", "famLMAscent", "Lander")
    columbia = orbiter("Columbia", "famApolloCM", "famRing250", "famApolloSM")
    delivery = next(craft for craft in fleet() if craft.title == "FAM S1 - Jamestown Delivery")
    upper_stage = next(i for i, piece in enumerate(delivery.pieces) if piece.kind == "famSaturnIVB")
    delivery.pieces = delivery.pieces[:upper_stage + 1]
    del delivery.pieces[-1].connections["bottom"]
    delivery.tip = upper_stage
    parking = 233_000
    # Keep the linked Jamestown orbital scenes together on the sunward pass.
    polar_capture = 7 * pi / 6
    carrier = flight_kit(Start(delivery, Orbit(parking, 90, campaign_node(), polar_capture), active_engine="famSaturnIVB"))
    # KSP compresses the two surviving stages when the detached upper stage loads.
    # Save its already-burning S-IVB at index 1 and the outpost release at index 0.
    surviving_stages = sorted({part.stage for part in carrier.craft.pieces if part.stage >= 0})
    for part in carrier.craft.pieces:
        if part.stage >= 0:
            part.stage = surviving_stages.index(part.stage)
    return (
        Shot("red-mun-launch", "Red Mun · N1 liftoff", red.flights, 60, action="launch", heading=-32, elevation=12),
        Shot(
            "lk-on-the-mun",
            "Red Mun · LK on the Mun",
            (Start(lk, lk_site, (ALEXEI,)),),
            9,
            elevation=6,
            epoch=26949,
        ),
        Shot(
            "apollo-11-launch",
            "Apollo 11 · Saturn V liftoff",
            apollo.flights,
            58,
            action="launch",
            heading=25,
        ),
        Shot(
            "eagle-on-the-mun",
            "Apollo 11 · Eagle on the Mun",
            (Start(eagle_landed, eagle_site, (NEIL, BUZZ)),),
            10,
            heading=-32,
            elevation=7,
            epoch=54746,
        ),
        Shot(
            "apollo-rendezvous",
            "Apollo 11 · Eagle and Columbia in Mun orbit",
            (
                Start(columbia, Orbit(parking), (MICHAEL,)),
                Start(eagle, Orbit(parking, anomaly=8 / parking), (NEIL, BUZZ)),
            ),
            11,
            partner="Eagle",
            heading=-20,
            elevation=35,
        ),
        Shot(
            "columbia-separation",
            "Apollo 11 · Columbia service separation",
            (Start(columbia, entry_orbit(), (MICHAEL, NEIL, BUZZ), "famApolloSM"),),
            9,
            action="separate",
            heading=13,
            elevation=40,
        ),
        Shot(
            "shackleton-survey",
            "Jamestown · Falcon at Shackleton",
            (falcon,),
            9,
            heading=21,
            epoch=jamestown.epoch,
        ),
        Shot(
            "jamestown-unpacking",
            "Jamestown · Outpost release in Mun orbit",
            (carrier,),
            23,
            action="unpack",
            heading=10,
            elevation=37,
        ),
        Shot(
            "jamestown-airlock-release",
            "Jamestown · Releasing the roof-stowed airlock",
            (Start(review_craft(habitat(), roof_stowed_airlock=True), carrier.location),),
            14,
            action="roof-release",
            heading=-12,
            elevation=27,
        ),
        Shot(
            "jamestown-base",
            "Jamestown · Boarding lights at Shackleton",
            (Start(habitat(), habitat_site),),
            11,
            action="lights",
            heading=32,
            elevation=18,
            epoch=jamestown.epoch,
        ),
        Shot(
            "apollo-24-rendezvous",
            "Jamestown · LSAM meets Apollo 24",
            (
                Start(ferry.craft, Orbit(parking, 90, campaign_node(), polar_capture), ferry.crew[:1]),
                Start(osprey.craft, Orbit(parking, 90, campaign_node(), polar_capture + 9 / parking), (ELLEN,)),
            ),
            12,
            partner=osprey.craft.title,
            heading=-25,
            elevation=37,
        ),
    )


def copy_directory(source, target):
    if platform.system() == "Darwin":
        # APFS clones the large immutable game files while keeping writes to the copy local.
        subprocess.run(["cp", "-cR", source, target], check=True)
    else:
        shutil.copytree(source, target)


def clone_game(source, target):
    target.mkdir()
    for folder in ("KSP.app", "KSP_x64_Data", "KSP_Data", "MonoBleedingEdge", "GameData", "Missions"):
        if (source / folder).is_dir():
            copy_directory(source / folder, target / folder)
    for name in (
        "KSP_x64",
        "KSP_x64.exe",
        "KSP.exe",
        "UnityPlayer.so",
        "UnityPlayer.dll",
        "Physics.cfg",
        "settings.cfg",
        "buildID.txt",
        "buildID64.txt",
    ):
        if (source / name).is_file():
            shutil.copy2(source / name, target / name)


def write_manifest(output, game, selected, frames, season=1, checkpoints=None):
    save_path = game / "saves" / SAVE_FOLDER
    save_path.mkdir(parents=True, exist_ok=True)
    plan = Node("CAPTURE", saveFolder=SAVE_FOLDER, fps=FPS, season=season)
    from expansion_fleet import expansion_configs
    from build_review import stock_configs
    configs = expansion_configs(game,game) if season==2 else stock_configs(game)
    if season==1:
        for path in (game/"GameData/FAMSeasons/Season1/Parts").glob("*.cfg"):
            config=read_node(path).children("PART")[0]
            configs[config.values("name")[0]]=config
    for shot in selected:
        scene = scenario_state(Scenario(shot.title, shot.title, shot.flights, (), epoch=shot.epoch), configs)
        eva_focus = None
        if shot.checkpoint:
            designs = scene.children("FLIGHTSTATE")[0].children("VESSEL")
            design = designs[0]
            path=checkpoints/(shot.checkpoint+".sfs") if checkpoints else None
            if path is None or not path.is_file():
                raise FileNotFoundError(f"{shot.name} needs the flight checkpoint {shot.checkpoint}.sfs")
            scene=read_node(path).children("GAME")[0]
            flight=scene.children("FLIGHTSTATE")[0]
            if shot.action in ("settlement", "repair"):
                annex=next(i for i,v in enumerate(flight.children("VESSEL"))
                           if any(p.values("name")==["famAnnex"] for p in v.children("PART")))
                flight.set("activeVessel",annex)
                progress = next(s for s in scene.children("SCENARIO")
                                if s.values("name")==["FAMScenarioObjectives"] and s.values("mission")==["jamestown-rescue"])
                milestone=1 if shot.action=="repair" else 3
                if int(progress.values("completed")[0])!=milestone:
                    raise ValueError(f"{path.name} requires Blackout at {milestone}/3 objectives")
                if shot.action=="repair":
                    candidates = [i for i,v in enumerate(flight.children("VESSEL")) if v.values("type")==["EVA"]]
                    if len(candidates)!=1:
                        raise ValueError(f"{path.name} needs the flown EVA rescuer at the breaker")
                    eva_focus = candidates[0]
            construction = shot.action in ("hall-descent","surface-hose","works-berth","commissioned-outpost")
            if construction:
                focus_kind = "famExpansionPassage" if shot.action == "works-berth" else "famExpansionHall"
                focus = [i for i,v in enumerate(flight.children("VESSEL"))
                         if any(p.values("name")==[focus_kind] for p in v.children("PART"))]
                if len(focus)!=1:
                    raise ValueError(f"{path.name} requires one flown {focus_kind}")
                flight.set("activeVessel",focus[0])
            carried_room = shot.action in ("yard-console", "yard-haul")
            if carried_room:
                rigs = [i for i, vessel in enumerate(flight.children("VESSEL"))
                        if {"famExpansionTransporter", "famExpansionHoist", "famExpansionJunction"}
                        <= {p.values("name")[0] for p in vessel.children("PART")}]
                ledgers = [s for s in scene.children("SCENARIO")
                           if s.values("name") == ["FAMScenarioObjectives"]
                           and s.values("mission") == ["jamestown-expansion"]]
                if len(rigs) != 1 or len(ledgers) != 1 or ledgers[0].values("completed") != ["3"]:
                    raise ValueError(f"{path.name} must show the live control-room work order and its loaded jib")
                flight.set("activeVessel", rigs[0])
                # Photograph the same landed assembly on the next sunlit pass.
                flight.set("UT", shot.epoch)
            actual = flight.children("VESSEL")[int(flight.values("activeVessel")[0])]
            checks=[(design,actual)]
            if shot.action=="surface-hose":
                hall = next(p for p in actual.children("PART") if p.values("name")==["famExpansionHall"])
                hose = next(m for m in hall.children("MODULE") if m.values("name")==["FAMSurfaceService"])
                donor = next(v for v in flight.children("VESSEL") if any(p.values("uid")==hose.values("donorFlightId") for p in v.children("PART")))
                if donor is actual or donor.values("sit")!=["LANDED"] or hose.values("pumping")!=["True"] or float(hose.values("deliveredFuel")[0])<=0:
                    raise ValueError(f"{path.name} requires a physically connected supply and a measured fuel transfer")
                checks.append((designs[1],donor))
            elif construction or carried_room:
                # The stock ports merge the original craft into one vessel after the drive.
                reference = Node("VESSEL",name=shot.title)
                for v in designs:
                    for part in v.children("PART"):
                        reference.child(part)
                checks=[(reference,actual)]
                if shot.action!="hall-descent" and actual.values("sit")!=["LANDED"]:
                    raise ValueError(f"{path.name} needs a landed surface assembly")
                if shot.action in ("works-berth", "commissioned-outpost"):
                    from yard_mission import STEPS
                    phase = "InstallPassage" if shot.action=="works-berth" else "CommissionYard"
                    milestone = next(i for i, step in enumerate(STEPS, 1) if step[0]==phase)
                    ledgers = scene.children("SCENARIO")
                    scenarios = [s for s in ledgers if s.values("name")==["FAMScenarioObjectives"]
                                 and s.values("mission")==["jamestown-expansion"]]
                    contracts = [c for s in ledgers if s.values("name")==["ContractSystem"]
                                 for entries in s.children("CONTRACTS") for c in entries.children("CONTRACT")
                                 if c.values("subtype")==["FAMS2JamestownExpansion"]]
                    credited = any(int(s.values("completed")[0])>=milestone for s in scenarios) or any(
                        p.values("phase")==[phase] and p.values("state")==["Complete"]
                        for contract in contracts for p in contract.children("PARAM"))
                    if shot.action=="commissioned-outpost" and not credited:
                        # The flown Blackout starts at the same completed, staffed wing.
                        credited = any(s.values("name")==["FAMScenarioObjectives"] and
                                       s.values("mission")==["jamestown-rescue"] and s.values("completed")==["3"]
                                       for s in ledgers)
                    if not credited:
                        raise ValueError(f"{path.name} needs credit for {phase} or the completed Blackout outpost")
                if shot.action=="commissioned-outpost":
                    crewed = {p.values("name")[0] for p in actual.children("PART") if p.values("crew")}
                    if not {"famExpansionHall","famExpansionLab","famExpansionJunction"} <= crewed:
                        raise ValueError(f"{path.name} needs the commissioned hall, laboratory and control room staffed")
                    docks = {p.values("uid")[0]: m.values("dockUId")[0] for p in actual.children("PART")
                             for m in p.children("MODULE") if m.values("name")==["ModuleDockingNode"] and
                             m.values("state")[0].startswith("Docked")}
                    if len(docks) != 14 or any(docks.get(mate) != port for port, mate in docks.items()):
                        raise ValueError(f"{path.name} needs all seven reciprocal stock pressure berths")
            if shot.action in ("escort", "runway-recovery"):
                missions = [s for s in scene.children("SCENARIO") if s.values("name") == ["FAMScenarioObjectives"]
                            and s.values("mission") == ["pathfinder"]]
                milestone = 5 if shot.action == "escort" else 6
                if len(missions) != 1 or int(missions[0].values("completed")[0]) < milestone:
                    raise ValueError(f"{path.name} needs the flown Pathfinder scenario with {milestone}/6 objectives")
                assets = {asset.values("role")[0]: asset for asset in missions[0].children("ASSET")}
                cockpit = next(p for p in actual.children("PART") if p.values("name") == ["famPathfinder"])
                if (assets["pathfinder"].values("partId") != cockpit.values("persistentId")
                        or sorted(assets["pathfinder"].values("crew")) != sorted(cockpit.values("crew"))
                        or len(cockpit.values("crew")) != 2):
                    raise ValueError(f"{path.name} must contain the scenario's original orbiter and its two pilots")
            if shot.action=="escort":
                freighters=[v for v in flight.children("VESSEL") if v.values("name")==[shot.partner]]
                if len(freighters)!=1 or freighters[0] is actual or any(p.values("crew") for p in freighters[0].children("PART")):
                    raise ValueError(f"{path.name} needs the distinct uncrewed {shot.partner}")
                freight_ids = {p.values("persistentId")[0] for p in freighters[0].children("PART")}
                if any(assets[role].values("partId")[0] not in freight_ids for role in ("upper","annex")):
                    raise ValueError(f"{path.name} needs the scenario's original resupply freighter and its payload")
                fairings=[m for part in freighters[0].children("PART") for m in part.children("MODULE")
                          if m.values("name")==["ModuleProceduralFairing"]]
                if len(fairings)!=1 or fairings[0].values("fsm")!=["st_idle"] or not fairings[0].children("XSECTION"):
                    raise ValueError(f"{path.name} must show the freighter carrying its sealed resupply payload")
                checks.append((designs[1],freighters[0]))
            for reference,flown in checks:
                expected_parts = Counter(p.values("name")[0] for p in reference.children("PART"))
                flown_parts = Counter(p.values("name")[0] for p in flown.children("PART"))
                if flown_parts != expected_parts:
                    raise ValueError(f"{path.name} does not contain the reviewed {reference.values('name')[0]} assembly. "
                                     f"Missing {dict(expected_parts-flown_parts)}, extra {dict(flown_parts-expected_parts)}")
                if "famPathfinder" in expected_parts:
                    # The stock save retains each fitted part's original mounting position.
                    # Check the rigid airframe. The payload arm can move on its servo in flight.
                    from aircraft_flight import dimensions
                    from aircraft_gear import MAIN, NOSE, ORBITER
                    fixed_parts=set(dimensions()["parts"]) | {MAIN,NOSE,ORBITER,"famCarrierTurbofan","SmallGearBay","GearSmall"}
                    def mounts(vessel):
                        return sorted((p.values("name")[0], tuple(map(float, p.values("position")[0].split(","))))
                                      for p in vessel.children("PART") if p.values("name")[0] in fixed_parts)
                    for (kind, expected), (_, position) in zip(mounts(reference), mounts(flown), strict=True):
                        if dist(expected, position) > .01:
                            raise ValueError(f"{path.name} uses an earlier {kind} attachment position")

        # Keep the authored flight state and roster. The capture controller supplies the camera.
        scene.entries = [entry for entry in scene.entries
                         if not isinstance(entry, Node) or entry.kind != "SCENARIO"
                         or (shot.action == "yard-console" and entry.values("name") == ["FAMScenarioObjectives"])]
        # A normal Sandbox save can resume at the space center even with an active EVA.
        # Start the capture copy on its selected vessel at the recorded flight state.
        scene.set("scene",7)
        if eva_focus is not None:
            scene.children("FLIGHTSTATE")[0].set("activeVessel",eva_focus)
        scene.write(save_path / (shot.name + ".sfs"))
        flight=scene.children("FLIGHTSTATE")[0]
        active=flight.children("VESSEL")[int((flight.values("activeVessel") or [0])[0])]
        location = shot.flights[0].location
        plan.child(
            Node(
                "SHOT",
                name=shot.name,
                title=shot.title,
                distance=shot.distance,
                heading=shot.heading,
                elevation=shot.elevation,
                sunlitSurface=str(isinstance(location, Surface) and not location.at_pad and not location.site and
                                  shot.action not in ("repair", "yard-console", "yard-haul")).title(),
                action=shot.action,
                partner=shot.partner,
                focusId=active.values("pid")[0],
                frames=shot.frames or frames,
            )
        )
    plan.write(output / MANIFEST)


def set_capture_quality(game):
    settings = game / "settings.cfg"
    if not settings.exists():
        return
    values = {
        "SCREEN_RESOLUTION_WIDTH": WIDTH,
        "SCREEN_RESOLUTION_HEIGHT": HEIGHT,
        "FULLSCREEN": "False",
        "QUALITY_PRESET": 5,
        "ANTI_ALIASING": 4,
        "TEXTURE_QUALITY": 0,
        "LIGHT_QUALITY": 8,
        "SHADOWS_QUALITY": 4,
        "TERRAIN_SHADER_QUALITY": 3,
        "INFLIGHT_HIGHLIGHT": "False",
        "HIGHLIGHT_FX": "False",
    }
    # Preserve the stock High terrain data and settings unrelated to the capture.
    text = re.sub(
        r"^(" + "|".join(values) + r") = .*",
        lambda match: f"{match[1]} = {values[match[1]]}",
        settings.read_text(),
        flags=re.MULTILINE,
    )
    settings.write_text(re.sub(r"^(\tpreset = )\w+", r"\g<1>High", text, count=1, flags=re.MULTILINE))


def check_capture_models(game, archive=ROOT / "dist/FAMSeasons.zip"):
    mod = Path("GameData/FAMSeasons")
    with ZipFile(archive) as release:
        expected = {Path(n) for n in release.namelist() if n.startswith(f"{mod.as_posix()}/") and not n.endswith("/")}
        installed = {p.relative_to(game) for p in (game / mod).rglob("*") if p.is_file()}
        if expected != installed or any(release.read(p.as_posix()) != (game / p).read_bytes() for p in expected):
            raise ValueError(f"Capture models differ from {archive}. Sync the isolated game before recording.")


def prepare(source, output, dotnet, requested, frames, season=1, checkpoints=None, archive=ROOT / "dist/FAMSeasons.zip"):
    if season==2:
        from season2_film import shots as second_shots
        from expansion_fleet import expansion_configs
        available=second_shots(expansion_configs(source,source))
    else:
        available=shots()
    selected = [shot for shot in available if not requested or shot.name in requested]
    if not selected or (requested and len(selected) != len(set(requested))):
        raise ValueError("Select a shot from --list-shots")
    if not (source / "GameData/FAMSeasons/Plugins/FAMSeasons.dll").is_file():
        raise FileNotFoundError("Choose the KSP copy with For All Kerbalkind installed")
    check_capture_models(source, archive)
    if output.exists() and any(output.iterdir()):
        raise FileExistsError(f"Choose an empty output directory: {output}")
    output.mkdir(parents=True, exist_ok=True)
    game = output / "game"
    clone_game(source, game)
    set_capture_quality(game)
    managed = managed_directory(game)
    plugin = game / "GameData/FAMPreviewCapture/Plugins/KspPreviewCapture.dll"
    plugin.parent.mkdir(parents=True)
    compile_csharp(
        game,
        dotnet,
        ROOT / "tools/KspPreviewCapture.cs",
        plugin,
        "library",
        extra_references=[
            managed / "UnityEngine.ScreenCaptureModule.dll",
            managed / "UnityEngine.ImageConversionModule.dll",
            managed / "UnityEngine.PhysicsModule.dll",
            managed / "UnityEngine.UIModule.dll",
            managed / "UnityEngine.ParticleSystemModule.dll",
        ],
        extra_sources=[ROOT / "tools/FlightAttitude.cs"],
    )
    write_manifest(output, game, selected, frames, season, checkpoints)
    print(f"Prepared {len(selected)} shots in {output}")
    return game


def launch(game, output):
    executables = ("KSP.app/Contents/MacOS/KSP", "KSP_x64", "KSP_x64.exe", "KSP.exe")
    program = next((game / name for name in executables if (game / name).is_file()), None)
    if program is None:
        raise FileNotFoundError("KSP executable is missing from the capture copy")
    subprocess.run(
        [
            program,
            "-screen-fullscreen",
            "0",
            "-screen-width",
            str(WIDTH),
            "-screen-height",
            str(HEIGHT),
            "-logFile",
            output / "Player.log",
        ],
        cwd=game,
        env=dict(os.environ, FAM_PREVIEW_MANIFEST=str(output / MANIFEST)),
        check=True,
    )


def capture_font(bold=False):
    candidates = (
        ("/System/Library/Fonts/Supplemental/DIN Condensed Bold.ttf",
         "/usr/share/fonts/truetype/dejavu/DejaVuSansCondensed-Bold.ttf",
         "C:/Windows/Fonts/arialbd.ttf")
        if bold else
        ("/System/Library/Fonts/Supplemental/Arial.ttf",
         "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
         "C:/Windows/Fonts/arial.ttf")
    )
    selected = next((path for path in candidates if Path(path).is_file()), None)
    return "fontfile='" + selected.replace(":", "\\:") + "'" if selected else "font=Sans"


def hero_artwork(ffmpeg, target):
    title_face, caption_face = capture_font(True), capture_font()
    # The launch stack occupies the right of the shot. A feathered scrim keeps the
    # title readable against both sky and grass while the uncovered footage moves.
    layers = [
        "format=rgba",
        "geq=r=10:g=19:b=27:a='175*clip(1-X/(W*0.64)\\,0\\,1)'",
        "drawbox=x=105:y=347:w=57:h=4:color=0xF2C576:t=fill:replace=1",
        f"drawtext={caption_face}:text='SEASON 1':x=181:y=335:fontsize=28:fontcolor=0xF9D18A",
        f"drawtext={title_face}:text='FOR ALL':x=99:y=393:fontsize=115:fontcolor=0xF8F6EF",
        f"drawtext={title_face}:text='KERBALKIND':x=99:y=495:fontsize=115:fontcolor=0xF8F6EF",
        f"drawtext={caption_face}:text='The race to the Mun':x=105:y=638:fontsize=37:fontcolor=white",
    ]
    subprocess.run([ffmpeg, "-v", "error", "-y", "-f", "lavfi", "-i",
                    f"color=s={WIDTH}x{HEIGHT}:d=1", "-vf", ",".join(layers),
                    "-frames:v", "1", "-threads", "1", target], check=True)


def completed_take(output):
    error = output / "capture-error.txt"
    if error.is_file():
        raise RuntimeError(error.read_text())
    if not (output / "capture-complete.txt").is_file():
        raise RuntimeError(f"KSP has not finished recording. Check {output / 'Player.log'}")
    return read_node(output / MANIFEST).children("CAPTURE")[0]


def confirmed_shots(output):
    # This line is emitted after the last frame and all physical flight checks for a shot.
    log = (output / "Player.log").read_text(errors="replace")
    return set(re.findall(r"^\[FAM Preview\] Captured ([\w-]+)[ \t]*$", log, re.MULTILINE))


def assemble(output, ffmpeg, retakes=(), archive=ROOT / "dist/FAMSeasons.zip", archived_takes=()):
    confirmed = None
    if (retakes or archived_takes) and not (output / "capture-complete.txt").exists():
        confirmed = confirmed_shots(output)
        plan = read_node(output / MANIFEST).children("CAPTURE")[0]
    else:
        plan = completed_take(output)
    check_capture_models(output / "game", archive)
    fps = plan.values("fps")[0]
    season=int((plan.values("season") or ["1"])[0])
    chosen = {shot.values("name")[0]: (shot, output) for shot in plan.children("SHOT")}
    takes = [(directory, archive) for directory in retakes] + list(archived_takes)
    for directory, recorded_archive in takes:
        completed = (directory / "capture-complete.txt").is_file()
        take = completed_take(directory) if completed else read_node(directory / MANIFEST).children("CAPTURE")[0]
        passed = None if completed else confirmed_shots(directory)
        check_capture_models(directory / "game", recorded_archive)
        if take.values("fps") != [fps] or (take.values("season") or ["1"]) != [str(season)]:
            raise ValueError(f"Capture season or frame rate changed in {directory}")
        for shot in take.children("SHOT"):
            name = shot.values("name")[0]
            if passed is not None and name not in passed:
                continue
            if name not in chosen and season != 2:
                raise ValueError(f"Unknown replacement shot {name}")
            chosen[name] = shot, directory
    if confirmed is not None:
        missing = [name for name, (_, directory) in chosen.items() if directory == output and name not in confirmed]
        if missing:
            raise RuntimeError(f"Finish or retake these interrupted shots before assembly: {', '.join(missing)}")
    if season==2:
        from season2_film import CHAPTERS, edit
        order = [chapter[0] for chapter in CHAPTERS]
        unknown = set(chosen) - set(order)
        if unknown:
            raise ValueError("Unknown Season 2 shots: " + ", ".join(sorted(unknown)))
        edit(output,ffmpeg,{name: chosen[name] for name in order if name in chosen},int(fps))
        return
    stills = output / "stills"
    stills.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output) as tmp:
        sequence = Path(tmp)
        hero = sequence / "hero.png"
        hero_artwork(ffmpeg, hero)
        index = 0
        captions = []
        starts = []
        for shot, directory in chosen.values():
            name = shot.values("name")[0]
            count = int(shot.values("frames")[0])
            starts.append(index / int(fps))
            if index:
                caption = sequence / (name + ".txt")
                caption.write_text(shot.values("title")[0], encoding="utf-8")
                label_end = index + min(count, round(float(fps) * 2.5))
                captions.append(
                    f"drawtext={capture_font()}:textfile='{caption.as_posix()}':fontsize=33:"
                    "fontcolor=white:box=1:boxcolor=0x0E1C29@0.76:boxborderw=12:"
                    f"x=80:y=h-th-64:enable='gte(n,{index})*lt(n,{label_end})'"
                )
            frames = [directory / "frames" / name / f"{i:04d}.png" for i in range(count)]
            if not all(frame.is_file() and frame.stat().st_size > 0 for frame in frames):
                raise RuntimeError(f"Missing frames for {name}")
            for frame in frames:
                (sequence / f"{index:06d}.png").symlink_to(frame)
                index += 1
            # These moments show the facing ports and, after service separation, all three silhouettes.
            still_time = {"apollo-rendezvous": 0.25, "columbia-separation": 0.64}.get(name, 0.8)
            still_frame = int(count * still_time)
            shutil.copy2(frames[still_frame], stills / (name + ".png"))
        scale = (f"scale={WIDTH}:{HEIGHT}:force_original_aspect_ratio=decrease:force_divisible_by=2,"
                 f"pad={WIDTH}:{HEIGHT}:(ow-iw)/2:(oh-ih)/2,format=yuv420p,setsar=1")
        first_shot, _ = next(iter(chosen.values()))
        duration = min(3.65, int(first_shot.values("frames")[0]) / int(fps))
        title = (f"[0:v]{scale}[footage];[1:v]format=rgba,fade=t=out:"
                 f"st={duration-.5:.2f}:d=0.5:alpha=1[title];[footage][title]overlay=shortest=1")
        if captions:
            title += "," + ",".join(captions)
        from season2_film import score
        music = sequence / "score.wav"
        score(music, index / int(fps), starts, range(len(starts)),
              roots=(38, 41, 43, 46, 43, 41, 38, 41, 46, 43, 38))
        subprocess.run(
            [
                ffmpeg,
                "-nostdin",
                "-hide_banner",
                "-loglevel",
                "error",
                "-y",
                "-framerate",
                fps,
                "-i",
                sequence / "%06d.png",
                "-loop", "1", "-framerate", fps, "-i", hero,
                "-i", music,
                "-filter_complex", title,
                "-c:v",
                "libx264",
                "-preset", "slow",
                "-crf", "20",
                "-c:a", "aac", "-b:a", "160k", "-shortest",
                "-pix_fmt",
                "yuv420p",
                "-movflags",
                "+faststart",
                "-metadata", "title=For All Kerbalkind — Season 1",
                "-metadata", "comment=The race to the Mun. Recorded in Kerbal Space Program.",
                output / "season-1-in-ksp.mp4",
            ],
            check=True,
        )
        subprocess.run([ffmpeg, "-v", "error", "-y", "-ss", f"{duration * .52:.2f}",
                        "-i", output / "season-1-in-ksp.mp4", "-frames:v", "1", "-q:v", "2",
                        output / "season-1-in-ksp.jpg"], check=True)
        exports = {
            "jamestown-base": "jamestown-on-the-mun.jpg",
            "columbia-separation": "ksp-columbia-separation.jpg",
            "apollo-rendezvous": "ksp-eagle-rendezvous.jpg",
        }
        for name in chosen:
            if name in exports:
                subprocess.run([ffmpeg, "-v", "error", "-y", "-i", stills / (name + ".png"),
                                "-frames:v", "1", "-q:v", "2", output / exports[name]], check=True)
    print(output / "season-1-in-ksp.mp4")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, default=ROOT / "dist/FAMSeasons.zip",
                        help="Verify the source game and every recorded take against this exact release archive")
    parser.add_argument("--ksp-root", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--shot", action="append")
    parser.add_argument("--season", type=int,choices=(1,2),default=1)
    parser.add_argument("--flight-checkpoints", type=Path,help="Directory of verified in-flight checkpoints for the air launch")
    parser.add_argument("--retake", action="append", default=[], type=Path,
                        help="Use successfully recorded replacement shots from this capture directory during assembly")
    parser.add_argument("--take-from", action="append", nargs=2, default=[], type=Path,
                        metavar=("CAPTURE", "ARCHIVE"),
                        help="Include completed KSP footage recorded with a different archived build, verifying it against that build")
    parser.add_argument("--frames", type=int, default=100)
    action = parser.add_mutually_exclusive_group()
    action.add_argument("--prepare-only", action="store_true")
    action.add_argument("--assemble", action="store_true")
    action.add_argument("--list-shots", action="store_true")
    args = parser.parse_args()
    if args.list_shots:
        if args.season==2:
            from season2_film import CHAPTERS
            for ident,title,_ in CHAPTERS: print(ident,title)
            return
        for shot in shots():
            print(shot.name, shot.title)
        return
    if args.output is None:
        parser.error("--output is required")
    output = args.output.resolve()
    if args.assemble:
        assemble(output, args.ffmpeg, [d.resolve() for d in args.retake], args.archive,
                 [(d.resolve(), a.resolve()) for d, a in args.take_from])
        return
    if args.retake or args.take_from:
        parser.error("--retake and --take-from require --assemble")
    if args.ksp_root is None or not 50 <= args.frames <= 250:
        parser.error("--ksp-root and 50 to 250 frames per shot are required")
    game = prepare(args.ksp_root.resolve(), output, args.dotnet, args.shot, args.frames,args.season,args.flight_checkpoints,args.archive)
    if not args.prepare_only:
        launch(game, output)
        assemble(output, args.ffmpeg, archive=args.archive)


if __name__ == "__main__":
    main()
