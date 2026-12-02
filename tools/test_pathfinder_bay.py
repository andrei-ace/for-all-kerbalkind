"""Observe AG1 opening and closing all three shipped Pathfinder orbital demos in stock physics."""

import argparse
import os
from pathlib import Path
import subprocess
from zipfile import ZipFile
from zlib import crc32

from build_plugin import compile_csharp, managed_directory
from parts import ROOT
from render_scenarios import clone_game


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--archive", type=Path, default=ROOT / "dist/FAMSeasons.zip")
    parser.add_argument("--dotnet", default="dotnet")
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    game = output / "game"
    marker = output / ".pathfinder-bay-fixture"
    if not game.exists():
        clone_game(args.ksp_root.resolve(), game)
        marker.touch()
    elif not marker.is_file():
        raise ValueError(f"Choose a new disposable test directory: {output}")
    with ZipFile(args.archive) as archive:
        files = {e.filename:e for e in archive.infolist() if not e.is_dir() and e.filename.startswith("GameData/FAMSeasons/")}
        for path in (game / "GameData/FAMSeasons").rglob("*"):
            if path.is_file() and path.relative_to(game).as_posix() not in files:
                path.unlink()
        for name,entry in files.items():
            path = game / name
            if not path.exists() or path.stat().st_size != entry.file_size or crc32(path.read_bytes()) != entry.CRC:
                archive.extract(entry, game)
        saves = game / "saves/FAM Bay Test"
        saves.mkdir(parents=True,exist_ok=True)
        for variant in ("Flight Relay", "Fuel Depot", "Station Junction"):
            (saves / (variant + ".sfs")).write_bytes(archive.read("demos/season-2/Pathfinder - " + variant + ".sfs"))
    plugin = game / "GameData/FAMPathfinderBayTest/Plugins/PathfinderBayTest.dll"
    plugin.parent.mkdir(parents=True,exist_ok=True)
    compile_csharp(game,args.dotnet,ROOT/"tools/PathfinderBayTest.cs",plugin,"library",
                   [managed_directory(game)/name for name in ("UnityEngine.PhysicsModule.dll","UnityEngine.VehiclesModule.dll")])
    binary = next(game/name for name in ("KSP.app/Contents/MacOS/KSP","KSP_x64","KSP_x64.exe") if (game/name).is_file())
    for name in ("failure.txt","pass.txt"):
        (output/name).unlink(missing_ok=True)
    result = subprocess.run([binary,"-batchmode","-logFile",output/"Player.log"],cwd=game,
                            env=dict(os.environ,FAM_BAY_TEST=str(output)),timeout=800)
    if result.returncode or not (output/"pass.txt").is_file():
        failure = output/"failure.txt"
        raise RuntimeError(failure.read_text() if failure.exists() else f"Check {output/'Player.log'}")
    print((output/"pass.txt").read_text(),end="")


if __name__ == "__main__":
    main()
