"""Walk the packaged lunar landers with stock EVA controls in a disposable KSP 1.12.5 game."""

import argparse
import copy
import os
from pathlib import Path
import shutil
import subprocess
from zipfile import ZipFile
from zlib import crc32

from build_plugin import compile_csharp, managed_directory
from config import Node, read_node
from parts import ROOT
from render_scenarios import clone_game

FOLDER = "FAM Boarding Test"


def fixtures(archive, directory, legacy, early_rescue):
    def scenario(prefix):
        name = next(n for n in archive.namelist() if n.startswith("saves/scenarios/" + prefix) and n.endswith(".sfs"))
        return read_node(Path(archive.extract(name, directory.parent / "templates"))).children("GAME")[0]

    s1 = scenario("FAM S1.3")
    s2 = scenario("FAM S2.5")
    red = scenario("FAM S1.1")
    def vessel(game, name):
        return next(v for v in game.children("FLIGHTSTATE")[0].children("VESSEL") if v.values("name") == [name])

    site = vessel(s2, "FAM S2 - Jamestown Annex")
    for label, game, source, height in (
        ("Rescue",s2,"LSAM",3.076), ("Annex",s2,"FAM S2 - Jamestown Annex",2.046),
        ("Eagle",s1,"Falcon",2.04), ("LK",red,"Red Mun",2.03), ("Ferry",s1,"LSAM",2.79),
        ("Habitat",s2,"Jamestown",2.00), ("Stairs",s2,"Jamestown",2.00), ("RaisedStairs",s2,"Jamestown",2.00)):
        fixture = copy.deepcopy(game)
        state = fixture.children("FLIGHTSTATE")[0]
        craft = vessel(fixture,source)
        if label == "LK":
            # Remove the launch stack at the two actual decoupling interfaces.
            parts = craft.children("PART")
            first = next(i for i,p in enumerate(parts) if p.values("name")==["famLK"])
            last = next(i for i,p in enumerate(parts) if p.values("name")==["famLKPlatformMotor"])
            origin = float(parts[first].values("position")[0].split(",")[1])
            craft.entries = [e for e in craft.entries if e not in parts[:first] + parts[last+1:]]
            for index,p in enumerate(parts[first:last+1]):
                p.set("parent",max(0,index-1))
                x,y,z = p.values("position")[0].split(",")
                p.set("position",f"{x},{float(y)-origin:.7f},{z}")
                for j,field in enumerate(p.entries):
                    if isinstance(field, tuple) and field[0]=="attN":
                        face,linked = field[1].split(",")
                        k = int(linked)
                        p.entries[j] = ("attN",f"{face}, {k-first if first<=k<=last else -1}")
            craft.set("ref",parts[first].values("uid")[0])
            craft.set("stg",1)
        # The fixture changes only the test starting location and active craft.
        for key in ("sit","landed","splashed","skipGroundPositioning","lat","lon","alt","rot","nrm"):
            craft.set(key, site.values(key)[0])
        craft.set("hgt",height)
        craft.entries = [e for e in craft.entries if not (isinstance(e, tuple) and e[0] in ("landedAt","displaylandedAt","launchedFrom"))]
        craft.entries[craft.entries.index(craft.children("ORBIT")[0])] = copy.deepcopy(site.children("ORBIT")[0])
        state.entries = [e for e in state.entries if not isinstance(e,Node) or e.kind!="VESSEL" or e is craft]
        state.set("activeVessel",0) if state.values("activeVessel") else None
        fixture.write(directory/(label+".sfs"))
    if legacy:
        shutil.copy2(legacy, directory/"Legacy.sfs")
    if early_rescue:
        shutil.copy2(early_rescue, directory/"Preview.sfs")


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--ksp-root",type=Path,required=True)
    p.add_argument("--archive",type=Path,default=ROOT/"dist/FAMSeasons.zip")
    p.add_argument("--output",type=Path,required=True)
    p.add_argument("--legacy",type=Path,help="An existing crewed rescue LSAM touchdown save")
    p.add_argument("--early-rescue",type=Path,help="An early rescue save with the original LSAM cabin and four LT-05s")
    p.add_argument("--ship",choices=("Rescue","Annex","Eagle","LK","Ferry","Habitat","Stairs","RaisedStairs","Legacy","Preview"),action="append")
    p.add_argument("--dotnet",default="dotnet")
    args=p.parse_args()
    out=args.output.resolve()
    out.mkdir(parents=True,exist_ok=True)
    game=out/"game"
    marker=out/".lander-boarding-fixture"
    if not game.exists():
        source=args.ksp_root.resolve()
        clone_game(source, game)
        if (source/"PartDatabase.cfg").is_file(): shutil.copy2(source/"PartDatabase.cfg",game/"PartDatabase.cfg")
        marker.touch()
    elif not marker.is_file():
        raise ValueError("Choose a new disposable test directory")
    with ZipFile(args.archive) as archive:
        # A reused clone must not load a part or plugin retired from the archive.
        shipped=set(archive.namelist())
        for path in (game/"GameData/FAMSeasons").rglob("*"):
            if path.is_file() and path.relative_to(game).as_posix() not in shipped:
                path.unlink()
        for info in archive.infolist():
            path = game/info.filename
            if info.filename.startswith("GameData/FAMSeasons/") and not info.is_dir() and (
                not path.exists() or path.stat().st_size != info.file_size or crc32(path.read_bytes()) != info.CRC):
                archive.extract(info,game)
        saves=game/"saves"/FOLDER
        saves.mkdir(parents=True,exist_ok=True)
        fixtures(archive,saves,args.legacy,args.early_rescue)
    plugin=game/"GameData/FAMBoardingTest/Plugins/LanderBoardingTest.dll"
    plugin.parent.mkdir(parents=True,exist_ok=True)
    compile_csharp(game,args.dotnet,ROOT/"tools/LanderBoardingTest.cs",plugin,"library",
                   [managed_directory(game)/"UnityEngine.PhysicsModule.dll",game/"GameData/000_Harmony/0Harmony.dll"])
    selected=args.ship or (["Rescue","Annex","Eagle","LK","Ferry","Habitat","Stairs","RaisedStairs"]+
                           (["Legacy"] if args.legacy else [])+(["Preview"] if args.early_rescue else []))
    for label, saved in (("Legacy", args.legacy), ("Preview", args.early_rescue)):
        if label in selected and not saved:
            p.error(f"{label} needs its corresponding previously flown save")
    for name in ("pass.txt","failure.txt"):
        (out/name).unlink(missing_ok=True)
    binary = next(game/n for n in ("KSP.app/Contents/MacOS/KSP","KSP_x64","KSP_x64.exe") if (game/n).is_file())
    result=subprocess.run([binary,"-batchmode","-logFile",out/"Player.log"],cwd=game,
            env=dict(os.environ,FAM_BOARDING_TEST=str(out),FAM_BOARDING_SHIPS=",".join(selected)),timeout=1800)
    if result.returncode or not (out/"pass.txt").exists():
        raise RuntimeError((out/"failure.txt").read_text() if (out/"failure.txt").exists() else f"Check {out/'Player.log'}")
    print((out/"pass.txt").read_text(),end="")


if __name__=="__main__":
    main()
