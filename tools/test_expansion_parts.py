"""Verify native Jamestown expansion part prefabs, solar generation, lift and hatch in KSP."""

import argparse
from hashlib import sha256
import os
from pathlib import Path
import subprocess
from zipfile import ZipFile
from zlib import crc32

from build_plugin import compile_csharp, managed_directory
from config import Node, read_node
from crew import ED
from expansion_fleet import expansion_configs, power_hall, transporter, utility_works
from parts import ROOT
from render_scenarios import clone_game
from scenarios import SHACKLETON_DAYLIGHT, Scenario, Start, Surface, scenario_state
from season2_scenarios import BASE_SITE
from season2_fleet import annex


def fixture(game, walking, pickup, wheel_suspension):
    configs = expansion_configs(game, game)

    def start(craft, offset, height, crew=()):
        return Start(
            craft,
            Surface(
                BASE_SITE.latitude,
                BASE_SITE.longitude + offset,
                BASE_SITE.altitude,
                heading=0,
                reference_height=height,
            ),
            crew,
        )

    flights = [start(power_hall(configs), 0, 1.85, (ED,))]
    if pickup:
        # Stock treats the hall as terrain if an on-ground proto-vessel initially
        # spawns directly under it. Settle both independently before positioning.
        truck = transporter(configs)
        if wheel_suspension:
            spring, damper = wheel_suspension
            for wheel in (part for part in truck.pieces if part.kind == "roverWheel1"):
                wheel.settings += (
                    Node(
                        "MODULE",
                        name="ModuleWheelSuspension",
                        isEnabled="True",
                        autoSpringDamper="False",
                        springTweakable=spring,
                        damperTweakable=damper,
                    ),
                )
        flights.append(start(truck, 0.017, 0.50))
    elif not walking:
        flights += [
            start(transporter(configs), 0.035, 0.50),
            start(utility_works(configs), -0.045, 1.85),
            start(annex(configs), 0.017, 1.63),
        ]
    seed = scenario_state(
        Scenario(
            "Expansion native parts",
            "Three construction vehicles.",
            tuple(flights),
            (),
            SHACKLETON_DAYLIGHT,
        ),
        configs,
    )
    seed.set("Mode", "SANDBOX")
    objectives = next(
        node
        for node in seed.children("SCENARIO")
        if node.values("name") == ["FAMScenarioObjectives"]
    )
    seed.entries.remove(objectives)
    folder, name = (
        ("FAM Boarding Test", "ExpansionHall")
        if walking
        else ("FAM Expansion Hardware", "Hardware")
    )
    path = game / "saves" / folder
    path.mkdir(parents=True, exist_ok=True)
    seed.write(path / (name + ".sfs"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path, required=True)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--dotnet", default="dotnet")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument(
        "--resume-hose",
        type=Path,
        help="Resume a native mid-transfer save with the power hall active and check its saved donor.",
    )
    mode.add_argument(
        "--editor",
        action="store_true",
        help="Open the supplied hall and check every real Sandbox VAB part icon.",
    )
    mode.add_argument(
        "--pickup",
        action="store_true",
        help="Capture the landed hall, drive it three metres with the stock wheels and set it down.",
    )
    parser.add_argument(
        "--wheel-suspension",
        type=float,
        nargs=2,
        metavar=("SPRING", "DAMPER"),
        help="Set the ordinary M1 manual spring and damper sliders on the pickup test vehicle.",
    )
    mode.add_argument(
        "--walk",
        action="store_true",
        help="Use the real EVA keybindings to walk down and reboard.",
    )
    mode.add_argument(
        "--existing-annex",
        type=Path,
        help="Check the four stock bell fittings on a fresh and a previously saved annex.",
    )
    args = parser.parse_args()
    if args.wheel_suspension and not args.pickup:
        parser.error("--wheel-suspension requires --pickup")
    out = args.output.resolve()
    out.mkdir(parents=True, exist_ok=True)
    game = out / "game"
    marker = out / ".expansion-parts-test"
    if not game.exists():
        clone_game(args.ksp_root.resolve(), game)
        marker.touch()
    elif not marker.is_file():
        raise ValueError(f"Choose a new disposable output for {game}")
    (out / "archive.sha256").write_text(
        f"{sha256(args.archive.read_bytes()).hexdigest()}  {args.archive.name}\n"
    )
    with ZipFile(args.archive) as source:
        shipped = set(source.namelist())
        for path in (game / "GameData/FAMSeasons").rglob("*"):
            if path.is_file() and path.relative_to(game).as_posix() not in shipped:
                path.unlink()
        for entry in source.infolist():
            if entry.is_dir() or not entry.filename.startswith("GameData/FAMSeasons/"):
                continue
            path = game / entry.filename
            if (
                not path.is_file()
                or path.stat().st_size != entry.file_size
                or crc32(path.read_bytes()) != entry.CRC
            ):
                source.extract(entry, game)
        if args.existing_annex:
            save = game / "saves/FAM Annex Mounts"
            save.mkdir(parents=True, exist_ok=True)
            (save / "Fresh.sfs").write_bytes(
                source.read("saves/scenarios/FAM S2.1 Sea Dragon.sfs")
            )
            (save / "Legacy.sfs").write_bytes(args.existing_annex.read_bytes())
        if args.editor:
            source.extract("Ships/VAB/FAM S2 - Jamestown Power Hall.craft", game)
    if args.resume_hose:
        state = read_node(args.resume_hose).children("GAME")[0]
        flight = state.children("FLIGHTSTATE")[0]
        index = next(
            i
            for i, vessel in enumerate(flight.children("VESSEL"))
            if any(
                part.values("name") == ["famExpansionHall"]
                for part in vessel.children("PART")
            )
        )
        state.set("scene", 7)
        flight.set("activeVessel", index)
        save = game / "saves/FAM Expansion Resume"
        save.mkdir(parents=True, exist_ok=True)
        state.write(save / "Hose.sfs")
    elif not args.existing_annex and not args.editor:
        fixture(game, args.walk, args.pickup, args.wheel_suspension)
    env = dict(os.environ)
    if args.resume_hose:
        source = "ExpansionHoseResumeProbe"
        env["FAM_HALL_HOSE_RESUME"] = str(out)
    elif args.existing_annex:
        source = "AnnexMountProbe"
        env["FAM_ANNEX_MOUNTS_TEST"] = str(out)
    elif args.walk:
        source = "LanderBoardingTest"
        env.update(FAM_BOARDING_TEST=str(out), FAM_BOARDING_SHIPS="ExpansionHall")
    else:
        source = "ExpansionPartsProbe"
        env["FAM_EXPANSION_PARTS"] = str(out)
        if args.pickup:
            env["FAM_EXPANSION_PICKUP"] = "1"
        if args.editor:
            env["FAM_EXPANSION_EDITOR"] = "1"
    installed = game / "GameData/FAMExpansionPartsProbe/Plugins" / (source + ".dll")
    installed.parent.mkdir(parents=True, exist_ok=True)
    refs = [
        managed_directory(game) / "UnityEngine.PhysicsModule.dll",
        managed_directory(game) / "UnityEngine.UIModule.dll",
        managed_directory(game) / "UnityEngine.UI.dll",
        game / "GameData/FAMSeasons/Plugins/FAMSeasons.dll",
    ]
    if args.walk:
        refs.append(game / "GameData/000_Harmony/0Harmony.dll")
    compile_csharp(
        game, args.dotnet, ROOT / "tools" / (source + ".cs"), installed, "library", refs
    )
    for name in ("pass.txt", "failure.txt", "hardware.txt", "annex.txt", "resume.txt"):
        (out / name).unlink(missing_ok=True)
    binary = next(
        game / n
        for n in ("KSP.app/Contents/MacOS/KSP", "KSP_x64", "KSP_x64.exe")
        if (game / n).is_file()
    )
    subprocess.run(
        [binary, "-batchmode", "-logFile", out / "Player.log"],
        cwd=game,
        env=env,
        timeout=750,
    )
    if not (out / "pass.txt").is_file():
        raise RuntimeError(
            (out / "failure.txt").read_text()
            if (out / "failure.txt").exists()
            else f"Check {out}/Player.log"
        )
    print((out / "pass.txt").read_text(), end="")


if __name__ == "__main__":
    main()
