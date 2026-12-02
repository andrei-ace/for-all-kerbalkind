"""Fly the packaged Season 2 offshore launch or a controlled Mun arrival in stock KSP 1.12.5."""

import argparse
from math import hypot
import os
from pathlib import Path
import shutil
import subprocess
from zipfile import ZipFile

from attachments import local_direction, mesh_triangles, minus, surface_offset, world_direction, world_point
from build_plugin import compile_csharp, managed_directory
from config import read_node
from models import profile_radius
from parts import ROOT
from render_scenarios import clone_game
from vendor.mu import Mu


def vector(node, field):
    return tuple(map(float,node.values(field)[0].split(",")))


def modules(node, name):
    return [m for m in node.children("MODULE") if m.values("name") == [name]]


def stock_strut(model_path, deployed):
    """Evaluate the shipped LT-05's probeleg clip, including nested animated stock transforms."""
    root = Mu().read(model_path).obj
    holder = next(o for o in root.children if hasattr(o, "animation"))
    clip = next(c for c in holder.animation.clips if c.name == "probeleg")
    values = {(curve.path,curve.property):curve.keys[-1 if deployed else 0].value for curve in clip.curves}
    vertices = []
    def visit(obj, path, ancestors):
        tr = obj.transform
        x,y,z = tr.localPosition
        qw,qx,qy,qz = tr.localRotation
        sx,sy,sz = tr.localScale
        transform = ((x,z,y),(-qx,-qz,-qy,qw),(sx,sz,sy))
        if obj is root:
            transform = ((0,0,0),(0,0,0,1),(1,1,1))
        keys = ("m_LocalPosition","m_LocalRotation","m_LocalScale")
        transform = tuple(tuple(values.get((path,p+"."+axis),value) for axis,value in zip("xyzw",v))
                          for p,v in zip(keys,transform))
        chain = [transform,*ancestors]
        if hasattr(obj,"renderer") and hasattr(obj,"shared_mesh"):
            for x,y,z in obj.shared_mesh.verts:
                point = (x,z,y)
                for position,rotation,scale in chain:
                    point = world_point(position,rotation,tuple(a*b for a,b in zip(scale,point)))
                vertices.append((tr.name,point))
        for child in obj.children:
            child_path = child.transform.name if obj is holder else path+"/"+child.transform.name
            visit(child,child_path,chain)
    visit(root,"",[])
    return vertices


def verify_struts(game):
    """Check the stock brackets, fairing and extended feet in the exact two scenario saves."""
    stock = game/"GameData/Squad/Parts/Utility/landingLegLT-5/model.mu"
    poses = [stock_strut(stock, extended) for extended in (False, True)]
    for title,host in (("FAM S2.1 Sea Dragon","famAnnexDeck"),("FAM S2.5 Jamestown Blackout","famLSAMDriveTank")):
        save = read_node(game/"saves/scenarios"/(title+".sfs"))
        vessel = save.children("GAME")[0].children("FLIGHTSTATE")[0].children("VESSEL")[0]
        parts = vessel.children("PART")
        if title.startswith("FAM S2.5"):
            assert sum(p.values("name") == ["famLSAMRescueFrame"] for p in parts) == 1, title
            assert all(p.values("name") != ["famLSAMDriveFrame"] for p in parts), title
            frame_path = game/"GameData/FAMSeasons/Season2/Parts/famLSAMRescueFrame.mu"
            frame = Mu().read(frame_path).obj
            assert {child.transform.name for child in frame.children} == {"Hull","fuelMount","Exterior"}
            assert min(point[1] for tri in mesh_triangles(frame_path,("Exterior",)) for point in tri) > .47
            datum = read_node(game/"GameData/FAMSeasons/Season1/Parts/famLSAMDriveFrame.cfg").children("PART")[0]
            variant = read_node(frame_path.with_suffix(".cfg")).children("PART")[0]
            for field in ("node_stack_top","node_stack_bottom","mass","breakingForce","breakingTorque"):
                assert variant.values(field) == datum.values(field), field
        struts = [p for p in parts if p.values("name") == ["miniLandingLeg"]]
        assert len(struts) == 4 and any(p.values("name") == ["famLandingRadar"] for p in parts), title
        parent = next(p for p in parts if p.values("name") == [host])
        parent_position, parent_rotation = vector(parent,"position"),vector(parent,"rotation")
        host_path = next((game/"GameData/FAMSeasons").rglob(host+".mu"))
        skin = mesh_triangles(host_path,("Exterior",))
        fairing = next((p for p in parts if p.values("name") == ["famSeaCradle"]),None)
        if fairing:
            rings = modules(fairing,"ModuleProceduralFairing")[0].children("XSECTION")
            profile = [(float(s.values("h")[0]),float(s.values("r")[0])) for s in rings]
            definition = read_node(host_path.with_name("famSeaCradle.cfg")).children("PART")[0]
            fairing_base = vector(fairing,"position")[1] + vector(modules(definition,"ModuleProceduralFairing")[0],"pivot")[1]
            cells=[p for p in parts if p.values("name")==["solarPanels5"]]
            faces=mesh_triangles(game/"GameData/Squad/Parts/Electrical/radialFlatSolarPanel/model.mu",("panel",))
            stock_vertices={v for triangle in faces for v in triangle}
            fitted=(world_point(vector(cell,"position"),vector(cell,"rotation"),v) for cell in cells for v in stock_vertices)
            clearance=min(profile_radius(profile,y-fairing_base)-hypot(x,z) for x,y,z in fitted)
            assert len(cells)==4 and clearance>.04, (title,"roof array touches fairing",clearance)
            print(f"The four full-size annex OX-STATs clear the closed fairing by at least {clearance:.3f} m")
        minimum_clearance, seating_errors, shoe_heights = float("inf"),[],[]
        for leg in struts:
            assert parts[int(leg.values("parent")[0])] is parent, title
            assert modules(leg,"ModuleWheelDeployment")[0].values("stateString") == ["Retracted"], title
            pos,rot = vector(leg,"position"),vector(leg,"rotation")
            outward = local_direction(parent_rotation,world_direction(rot,(-1,0,0)))
            for name,vertex in poses[0]:
                point = world_point(pos,rot,vertex)
                if fairing:
                    clearance = profile_radius(profile,point[1]-fairing_base)-hypot(point[0],point[2])
                    minimum_clearance = min(minimum_clearance,clearance)
                # Back faces of the two stock mounting brackets, checked across their full width.
                if name in ("LowerBracket","base") and vertex[0] > .073:
                    sample = local_direction(parent_rotation,minus(point,parent_position))
                    seating_errors.append(surface_offset(skin,sample,outward))
            shoe_heights.append(min(world_point(pos,rot,p)[1] for _,p in poses[1]))
        assert seating_errors and max(map(abs,seating_errors)) < .025, (title,min(seating_errors),max(seating_errors))
        assert max(shoe_heights)-min(shoe_heights) < .002, (title,shoe_heights)
        if fairing:
            assert minimum_clearance > .30, (title,minimum_clearance)
        print(f"{title}: 4 LT-05s, bracket-to-skin {min(seating_errors):+.3f} to {max(seating_errors):+.3f} m; "
              f"extended shoe plane {min(shoe_heights):.3f} m relative to root"
              + (f"; minimum packed fairing clearance {minimum_clearance:.3f} m" if fairing else ""))


def prepare(source, archive_path, output, dotnet):
    game = output / "game"
    clone_game(source, game)
    if (source / "PartDatabase.cfg").is_file():
        shutil.copy2(source / "PartDatabase.cfg", game / "PartDatabase.cfg")
    for mod in ("FAMSeasons", "FAMSeasonsReview", "FAMSeaDragonTest"):
        old = game / "GameData" / mod
        if old.exists():
            shutil.rmtree(old)
    save = game / "saves" / "scenarios"
    save.mkdir(parents=True)
    with ZipFile(archive_path) as archive:
        for scenario in ("FAM S2.1 Sea Dragon", "FAM S2.5 Jamestown Blackout"):
            name = f"saves/scenarios/{scenario}.sfs"
            (game / name).write_bytes(archive.read(name))
        for name in archive.namelist():
            if name.startswith("GameData/") or name in ("Ships/VAB/FAM S2 - Sea Dragon Delivery.craft",
                                                      "Ships/VAB/FAM S2 - Jamestown Annex.craft"):
                archive.extract(name, game)
    plugin = game / "GameData/FAMSeaDragonTest/Plugins/SeaDragonFlightTest.dll"
    verify_struts(game)
    plugin.parent.mkdir(parents=True)
    compile_csharp(game, dotnet, ROOT / "tools/SeaDragonFlightTest.cs", plugin, "library",
                   [managed_directory(game) / name for name in ("UnityEngine.PhysicsModule.dll",
                                                               "UnityEngine.ScreenCaptureModule.dll")]
                   + [game / "GameData/000_Harmony/0Harmony.dll"],
                   extra_sources=[ROOT / "tools/LanderBoardingTest.cs"])
    return game


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path, help="New directory for the disposable game and flight log")
    parser.add_argument("--archive", type=Path, default=ROOT / "dist/FAMSeasons.zip")
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--phase", choices=("offshore","ascent","arrival","terminal","both","annex-sensor","rescue","rescue-final","rescue-terminal","rescue-sensor","rescue-walk"), default="both",
                        help="Float hold; continuous Kerbin ascent; controlled polar arrival; terminal radar fixture; "
                             "ascent, transfer injection and controlled polar arrival in one flight; or Blackout from "
                             "the rescue LSAM's 15 km orbit through both Kerbals boarding the repaired annex.")
    parser.add_argument("--prepare-only", action="store_true")
    parser.add_argument("--landed-save", type=Path, help="Resume the flown annex or LSAM for sensor checks or the Blackout EVA route.")
    parser.add_argument("--approach-save", type=Path, help="Resume the flown S2.5 LSAM final approach for HUD capture.")
    args = parser.parse_args()
    if (args.phase.endswith("-sensor") or args.phase=="rescue-walk") != (args.landed_save is not None):
        parser.error("Use --landed-save with --phase annex-sensor, rescue-sensor or rescue-walk.")
    if (args.phase=="rescue-final") != (args.approach_save is not None):
        parser.error("Use --approach-save and --phase rescue-final together.")
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    game = prepare(args.ksp_root.resolve(), args.archive, output, args.dotnet)
    checkpoint = args.landed_save or args.approach_save
    if checkpoint:
        target = "FAM S2.1 Sea Dragon.sfs" if args.phase=="annex-sensor" else "FAM S2.5 Jamestown Blackout.sfs"
        shutil.copy2(checkpoint,game/"saves/scenarios"/target)
    if args.prepare_only:
        print(f"Prepared {game}. Launch with FAM_SEA_DRAGON_TEST={args.phase}.")
        return
    binary = next(game / name for name in ("KSP.app/Contents/MacOS/KSP", "KSP_x64", "KSP_x64.exe")
                  if (game / name).is_file())
    log = output / "Player.log"
    subprocess.run([binary, "-screen-fullscreen", "0", "-logFile", log], cwd=game, check=True, timeout=1500,
                   env=dict(os.environ, FAM_SEA_DRAGON_TEST=args.phase))
    if f"[Sea Dragon] PASS {args.phase}" not in log.read_text(errors="replace"):
        raise RuntimeError(f"The flight did not pass. See {log}")


if __name__ == "__main__":
    main()
