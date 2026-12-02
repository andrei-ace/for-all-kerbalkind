"""Fly the exact Pathfinder SPH craft from the KSC runway in an isolated KSP 1.12.5."""

import argparse
import os
from pathlib import Path
import subprocess
from zipfile import ZipFile
from zlib import crc32

from build_plugin import compile_csharp, managed_directory
from parts import ROOT
from render_scenarios import clone_game


SPH_CRAFT = {"relay": "Air Launch", "depot": "Fuel Depot", "station": "Station Builder"}


def prepare(source, output, archive, dotnet, variant="relay", handling=None, escort=None):
    game = output / "game"
    if not game.exists():
        clone_game(source, game)
    elif not (output / ".pathfinder-fixture").exists():
        raise ValueError(f"Choose a new output directory for the disposable game: {output}")
    (output / ".pathfinder-fixture").touch()
    craft = {f"Ships/SPH/FAM S2 - Pathfinder {label}.craft" for label in (SPH_CRAFT[variant], "Orbiter", "Carrier")}
    with ZipFile(archive) as release:
        for name in craft:
            release.getinfo(name)
        # Keep identical files in place so ModuleManager can reuse its stock-part cache on a repeat flight.
        installed = game / "GameData/FAMSeasons"
        payload = {entry.filename: entry for entry in release.infolist() if not entry.is_dir() and
                   (entry.filename.startswith("GameData/FAMSeasons/") or entry.filename in craft)}
        for path in installed.rglob("*"):
            if path.is_file() and path.relative_to(game).as_posix() not in payload:
                path.unlink()
        for name, entry in payload.items():
            path = game / name
            if path.is_file() and path.stat().st_size == entry.file_size and crc32(path.read_bytes()) == entry.CRC:
                continue
            release.extract(entry, game)
        if handling == "orbit":
            save = game / "saves/FAM Pathfinder Flight/handling-orbit.sfs"
            save.parent.mkdir(parents=True, exist_ok=True)
            save.write_bytes(release.read("demos/season-2/Pathfinder - Flight Relay.sfs"))
        if escort == "mission":
            save = game / "saves/FAM Pathfinder Flight/escort-scenario.sfs"
            save.parent.mkdir(parents=True,exist_ok=True)
            save.write_bytes(release.read("saves/scenarios/FAM S2.3 Pathfinder.sfs"))
    plugin = game / "GameData/FAMPathfinderFlightTest/Plugins/PathfinderFlightTest.dll"
    plugin.parent.mkdir(parents=True, exist_ok=True)
    managed = managed_directory(game)
    compile_csharp(game, dotnet, ROOT / "tools/PathfinderFlightTest.cs", plugin, "library",
                   [managed / name for name in ("UnityEngine.PhysicsModule.dll", "UnityEngine.ScreenCaptureModule.dll",
                                                 "UnityEngine.ImageConversionModule.dll", "UnityEngine.UIModule.dll")],
                   extra_sources=[ROOT / "tools/FlightAttitude.cs", ROOT / "tools/PathfinderHandlingTest.cs",
                                  ROOT / "tools/PathfinderEscortFlightTest.cs"])
    return game


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path, required=True)
    parser.add_argument("--archive", type=Path, default=ROOT / "dist/FAMSeasons.zip")
    parser.add_argument("--output", type=Path, required=True, help="Disposable clone and flight telemetry")
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--prepare-only", action="store_true")
    parser.add_argument("--payload-demo", action="store_true", help="Exercise the optional relay release before reentry")
    parser.add_argument("--variant", choices=SPH_CRAFT, default="relay", help="Select the exact stock SPH payload configuration")
    parser.add_argument("--wheel-capture", action="store_true", help="Photograph the four-wheel C-5 nose gear on the runway")
    parser.add_argument("--window", action="store_true", help="Show the game window for interactive inspection")
    parser.add_argument("--handling", choices=("stack", "carrier", "orbiter", "orbit"),
                        help="Measure stock manual control response on the chosen aircraft")
    parser.add_argument("--escort", choices=("mission", "navigation", "sunlight"),
                        help="Fly the Mun mission, verify its navigation, or re-match the original ships for a sunlit photo")
    parser.add_argument("--until", choices=("runway", "climb", "orbit", "landing", "payload-release"), default="landing",
                        help="Choose the last flight phase to exercise")
    parser.add_argument("--resume", choices=("pf-carrier-climb", "pf-mid-climb", "pf-pre-release", "pf-separated", "pf-airbreathing", "pf-nuclear-ascent", "carrier-reference",
                                             "pf-orbit", "pf-deorbit", "pf-entry", "pf-high-overflight", "pf-runway-approach",
                                             "pf-flare", "approach-fixture", "pf-fixture-final", "pf-fixture-flare", "steering-check",
                                             "pf-escort-contact","pf-mun-transfer","pf-mun-approach","pf-mun-orbit","pf-mun-escort","pf-mun-formation",
                                             "pf-kerbin-return","pf-kerbin-capture"),
                        help="Continue a saved flight, or start an explicitly positioned independent runway approach")
    args = parser.parse_args()
    if args.escort == "sunlight" and args.resume != "pf-mun-formation":
        parser.error("The sunlit Mun photo requires --resume pf-mun-formation")
    if args.handling and (args.resume or args.until != "landing" or args.payload_demo):
        parser.error("The handling flight starts from its own SPH craft or packaged orbital demo")
    if args.until == "payload-release" and not (args.resume == "pf-orbit" and args.payload_demo):
        parser.error("Stop after payload release requires --resume pf-orbit --payload-demo")
    if args.resume and args.until not in ("landing", "payload-release"):
        parser.error("A resumed flight continues through landing")
    if args.variant != "relay" and args.payload_demo:
        parser.error("The relay release demo requires the relay configuration")
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    game = prepare(args.ksp_root.resolve(), output, args.archive.resolve(), args.dotnet, args.variant, args.handling, args.escort)
    if args.prepare_only:
        print(f"Set FAM_PATHFINDER_TEST={output} when starting {game}")
        return
    binary = next(game / name for name in ("KSP.app/Contents/MacOS/KSP", "KSP_x64", "KSP_x64.exe")
                  if (game / name).is_file())
    (output / "failure.txt").unlink(missing_ok=True)
    log = output / "Player.log"
    environment = dict(os.environ, FAM_PATHFINDER_TEST=str(output), FAM_PATHFINDER_RESUME=args.resume or "",
                       FAM_PATHFINDER_CRAFT={"orbiter": "Orbiter", "carrier": "Carrier"}.get(args.handling, SPH_CRAFT[args.variant]),
                       FAM_PATHFINDER_HANDLING=args.handling or "",
                       FAM_PATHFINDER_ESCORT=args.escort or "",
                       FAM_PATHFINDER_UNTIL=args.until, FAM_PATHFINDER_PAYLOAD="1" if args.payload_demo else "0",
                       FAM_PATHFINDER_WHEEL_CAPTURE="1" if args.wheel_capture else "0")
    # Unity's macOS batch player advances physics but has no valid screen backbuffer.
    display = [] if args.window or args.wheel_capture else ["-batchmode"]
    width, height = (1920, 1080) if args.wheel_capture else (960, 540)
    subprocess.run([binary, *display, "-screen-fullscreen", "0", "-screen-width", str(width), "-screen-height", str(height),
                    "-logFile", log], cwd=game, env=environment,
                    check=True, timeout=4200)
    expected = "handling " + args.handling if args.handling else args.until
    if args.escort == "sunlight":
        expected = "sunlit Mun formation"
    elif args.resume in ("carrier-reference", "steering-check"):
        expected = args.resume
    elif args.resume == "approach-fixture" or (args.resume or "").startswith("pf-fixture-"):
        expected = "independent runway landing"
    if f"[Pathfinder test] PASS {expected}" not in log.read_text(errors="replace"):
        raise RuntimeError(f"Flight did not complete. Inspect {log} and {output / 'flight.tsv'}")


if __name__ == "__main__":
    main()
