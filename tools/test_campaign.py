"""Run the release scenarios and Career offer checks in a separate KSP installation."""

import argparse
import os
import shutil
import subprocess
from pathlib import Path
from zipfile import ZipFile

from build_plugin import compile_csharp, managed_directory
from config import Node
from parts import ROOT
from render_scenarios import clone_game
from yard_site import FRAME_PARKING


def prepare(game, archive, output, dotnet):
    clone = output / "game"
    output.mkdir(parents=True, exist_ok=True)
    clone_game(game, clone)
    for retired in ("FAMSeasons", "FAMSeasonsReview"):
        if (clone / "GameData" / retired).is_dir():
            shutil.rmtree(clone / "GameData" / retired)
    with ZipFile(archive) as release:
        for member in release.namelist():
            if member.startswith(("GameData/", "Ships/", "saves/scenarios/")):
                release.extract(member, clone)
            elif member.startswith("demos/season-2/") and member.endswith(".sfs"):
                target=output/"sandbox-demos"/Path(member).name
                target.parent.mkdir(exist_ok=True)
                target.write_bytes(release.read(member))
    plugin = clone / "GameData/FAMCampaignTest/Plugins"
    plugin.mkdir(parents=True)
    stands = Node("FAM_YARD_TEST_STANDS")
    for role, (east, north) in FRAME_PARKING.items():
        stands.child(Node("STAND",role={"rover":"transporter","jib":"hoist"}.get(role,role),east=east,north=north))
    stands.write(plugin.parent / "YardStands.cfg")
    managed = managed_directory(clone)
    modules = ("PhysicsModule", "AnimationModule", "UIModule", "UI", "ImageConversionModule", "ScreenCaptureModule")
    compile_csharp(clone,dotnet,ROOT/"tools/SeasonTwoEditorSmoke.cs",plugin/"SeasonTwoEditorSmoke.dll","library",
                   [managed/"UnityEngine.UIModule.dll",managed/"UnityEngine.UI.dll"])
    refs = [managed / ("UnityEngine." + module + ".dll") for module in modules]
    refs.append(clone / "GameData/FAMSeasons/Plugins/FAMSeasons.dll")
    compile_csharp(clone, dotnet, ROOT / "tools/ScenarioMenuProbe.cs", plugin / "ScenarioMenuProbe.dll", "library", refs)
    compile_csharp(clone, dotnet, ROOT / "tools/CareerOfferSmoke.cs", plugin / "CareerOfferSmoke.dll", "library",
                   [clone / "GameData/FAMSeasons/Plugins/FAMSeasons.dll", managed / "UnityEngine.PhysicsModule.dll",
                    managed / "UnityEngine.AnimationModule.dll", managed / "UnityEngine.VehiclesModule.dll",
                    clone / "GameData/000_Harmony/0Harmony.dll"],
                   extra_sources=[ROOT / "tools/SeasonTwoCareerFlightTest.cs", ROOT / "tools/SurfaceServiceFlightTest.cs",
                                  ROOT / "tools/StationBuilderFlightTest.cs", ROOT / "tools/ExpansionCareerFlightTest.cs",
                                  ROOT / "tools/YardHallFlightTest.cs", ROOT / "tools/YardCrewFlightTest.cs",
                                  ROOT / "tools/YardRoverFlightTest.cs", ROOT / "tools/YardFreightDiagnostics.cs",
                                  ROOT / "tools/JamestownTerrainSurvey.cs", ROOT / "tools/JamestownPolarLandingTest.cs",
                                  ROOT / "tools/FlightAttitude.cs"])
    return clone


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True, help="New directory for the clone and logs")
    parser.add_argument("--archive", type=Path, default=ROOT / "dist/FAMSeasons.zip")
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--prepare-only", action="store_true")
    parser.add_argument("--only", choices=["expansion","expansion-yard","expansion-field"],
                        help="Select expansion checks, freight unloading, or the complete assembly in one Career session")
    args = parser.parse_args()
    output = args.output.resolve()
    game = prepare(args.ksp_root.resolve(), args.archive, output, args.dotnet)
    if args.prepare_only:
        print(f"Prepared {game}")
        return
    binary = next(game / n for n in ("KSP.app/Contents/MacOS/KSP", "KSP_x64", "KSP_x64.exe") if (game / n).is_file())
    runs = [("scenarios", {"FAM_SCENARIO_TEST_DIR": str(output)}, "All eight menu entries"),
            ("catalogue", {"FAM_EDITOR_TEST_DIR": str(output)}, "[FAM Editor] PASS")]
    for sortie in ("missions", "pathfinder", "depot", "station", "expansion"):
        primary = sortie == "missions"
        flags = {"FAM_CAREER_TEST_SAVE": "FAM Career Test" if primary else "FAM Career " + sortie, "FAM_CAREER_SORTIE": sortie}
        runs.append(("career" if primary else "career-" + sortie, flags, "[FAM Career] PASS " + sortie))
    if args.only=="expansion":
        runs=[("expansion-scenario",{"FAM_SCENARIO_TEST_DIR":str(output),"FAM_SCENARIO_TEST_ONLY":"expansion"},
               "Jamestown expansion menu start and resume passed.")]
        for sortie in ("expansion","expansion-starters"):
            runs.append(("career-"+sortie,{"FAM_CAREER_TEST_SAVE":"FAM Career "+sortie,"FAM_CAREER_SORTIE":sortie},
                         "[FAM Career] PASS "+sortie))
    elif args.only=="expansion-yard":
        runs=[("field-unloading",{"FAM_CAREER_TEST_SAVE":"FAM Yard Unloading","FAM_CAREER_SORTIE":"expansion",
                                  "FAM_TEST_YARD_FLYAWAYS":"1"},"Eight empty freight frames landed at separate stands")]
    elif args.only=="expansion-field":
        runs=[("field-assembly",{"FAM_CAREER_TEST_SAVE":"FAM Yard Unloading","FAM_CAREER_SORTIE":"expansion",
                                "FAM_TEST_YARD_ASSEMBLY":"1"},"[FAM Career] PASS expansion")]
    for name, flags, marker in runs:
        log = output / (name + ".log")
        subprocess.run([binary, "-screen-fullscreen", "0", "-logFile", log], cwd=game,
                       env=dict(os.environ, **flags), check=True,
                       timeout=10800 if args.only=="expansion-field" else 1500 if args.only=="expansion-yard" else 600)
        content = log.read_text(errors="replace")
        if marker not in content:
            raise RuntimeError(f"KSP exited before {name} passed. See {log}")
        # Unity catches event-listener and PartModule errors and can still return a successful process exit.
        frames = ("at FAMSeasons.", "at ModuleGrappleNode.", "at ModuleDeployableSolarPanel.",
                  "at Expansions.Serenity.ModuleRobotic")
        error = next((line.strip() for line in content.splitlines() if line.lstrip().startswith(frames)), None)
        if error:
            raise RuntimeError(f"KSP reported an add-on or fitted-hardware exception during {name}: {error}. See {log}")


if __name__ == "__main__":
    main()
