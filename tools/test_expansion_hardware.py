"""Exercise Jamestown's stock wheel bogies, docking ports and heavy delivery in an isolated KSP."""
import argparse
from math import cos, degrees, dist, hypot, pi, radians, sin
import os
from pathlib import Path
import shutil
import subprocess
from zipfile import ZipFile

from build_plugin import compile_csharp, managed_directory
from attachments import dot, mesh_triangles, surface_offset, world_direction, world_point
from config import read_node
from expansion_fleet import expansion_configs, expansion_editor_fleet, expansion_launcher, power_hall, transporter, utility_works
import expansion_parts as ex
from models import profile_radius
from vendor.mu import Mu
from parts import ROOT
from render_scenarios import clone_game
from scenarios import EPOCH, SHACKLETON_DAYLIGHT, Scenario, Start, Surface, habitat, scenario_state
from season2_scenarios import BASE_SITE, OCEAN
import season2_hardware as hw


def patch_area(east,north,height):
    radius=200000+BASE_SITE.altitude
    lat=BASE_SITE.latitude+degrees(north/radius)
    lon=BASE_SITE.longitude+degrees(east/(radius*cos(radians(BASE_SITE.latitude))))
    return Surface(lat,lon,BASE_SITE.altitude,heading=0,reference_height=height)


def fixture(configs,mode):
    if mode == "ascent":
        flights=(Start(expansion_launcher(configs),Surface(OCEAN.latitude,OCEAN.longitude,0,
                                                         site="Water",reference_height=18.0)),)
        epoch=EPOCH
    else:
        # All hardware settles on physical terrain. The existing habitat and both deliveries
        # start independently, with open ports and no programmed grapple or docking state.
        flights=(Start(utility_works(configs),patch_area(15.02,0,1.98)),
                 Start(habitat(),patch_area(0,0,2.0)),
                 Start(transporter(configs),patch_area(16.34,-15,.52)),
                 Start(power_hall(configs),patch_area(16.34,-9,1.86)))
        epoch=SHACKLETON_DAYLIGHT
    game=scenario_state(Scenario("Expansion hardware flight","Independent stock flight test.",flights,(),epoch),configs)
    return game


def verify_interfaces(configs,root):
    for ship in expansion_editor_fleet(configs):
        for i,piece in enumerate(ship.pieces[1:],1):
            if piece.surface:
                continue
            parent=ship.pieces[piece.parent]
            own=next(n for n,idx in piece.connections.items() if idx==piece.parent)
            host=next(n for n,idx in parent.connections.items() if idx==i)
            a,b=(tuple(map(float,configs[p.kind].values("node_stack_"+n)[0].split(",")[:6]))
                 for p,n in ((piece,own),(parent,host)))
            gap=dist(world_point(piece.position,piece.rotation,a[:3]),world_point(parent.position,parent.rotation,b[:3]))
            facing=dot(world_direction(piece.rotation,a[3:]),world_direction(parent.rotation,b[3:]))
            assert gap<.00002 and facing<-.99999,(ship.title,piece.kind,own,parent.kind,host,gap,facing)
    ship=expansion_launcher(configs)
    def rendered(node):
        names=[node.transform.name] if hasattr(node,"renderer") else []
        return names+[name for child in node.children for name in rendered(child)]
    hall=root/"GameData/FAMSeasons/Season2/Expansion"/(ex.HALL+".mu")
    shell=mesh_triangles(hall,tuple(set(rendered(Mu().read(hall).obj))))
    head=next(p for p in ship.pieces if p.kind==hw.RADAR)
    outward=world_direction(head.rotation,(0,1,0))
    for i in range(72):
        t=2*pi*i/72
        point=world_point(head.position,head.rotation,(.084*cos(t),-.0475,.084*sin(t)))
        assert abs(surface_offset(shell,point,outward))<.0005,"LR-2 backing misses the hall pressure skin"
    radar=root/"GameData/FAMSeasons/Season2/Parts"/(hw.RADAR+".mu")
    vertices={v for triangle in mesh_triangles(radar,tuple(set(rendered(Mu().read(radar).obj)))) for v in triangle}
    pivot=next(p for p in ship.pieces if p.kind==ex.CRADLE).position[1]
    clearance=min(profile_radius(ship.fairing()[1],y-pivot)*cos(pi/32)-hypot(x,z)
                  for x,y,z in (world_point(head.position,head.rotation,v) for v in vertices))
    assert clearance>.80,("LR-2 shroud clearance",clearance)
    print(f"All opposing stack nodes meet; full LR-2 foot seated and all radar vertices clear the shroud by {clearance:.3f} m.")


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root",type=Path,required=True)
    parser.add_argument("--output",type=Path,required=True)
    parser.add_argument("--mode",choices=("ground","pickup","ascent","transfer","descent","assembly","staffing"),required=True)
    parser.add_argument("--checkpoint","--from-landed",type=Path,help="A native landed or parked checkpoint from the previous flight")
    parser.add_argument("--archive",type=Path)
    parser.add_argument("--manual-truck-springs",action="store_true",help="Compare the two stock suspension sliders on the six transporter wheels")
    parser.add_argument("--dotnet",default="dotnet")
    parser.add_argument("--prepare-only",action="store_true")
    args=parser.parse_args()
    output=args.output.resolve()
    output.mkdir(parents=True,exist_ok=True)
    game=output/"game"
    marker=output/".jamestown-expansion-test"
    if not game.exists():
        clone_game(args.ksp_root.resolve(),game)
        marker.touch()
    elif not marker.is_file():
        raise ValueError(f"{game} is not this fixture's disposable game")
    if args.archive:
        with ZipFile(args.archive) as z:
            for name in z.namelist():
                if name.startswith(("GameData/FAMSeasons/","Ships/")):
                    z.extract(name,game)
    else:
        shutil.copytree(ROOT/"GameData/FAMSeasons",game/"GameData/FAMSeasons",dirs_exist_ok=True)
        shutil.copytree(ROOT/"Ships",game/"Ships",dirs_exist_ok=True)
    configs=expansion_configs(game,game)
    verify_interfaces(configs,game)
    save=game/"saves/FAM Expansion Flight"
    save.mkdir(parents=True,exist_ok=True)
    if args.mode in ("assembly","transfer","staffing"):
        if not args.checkpoint:
            parser.error(f"--mode {args.mode} requires --checkpoint")
        shutil.copyfile(args.checkpoint,save/"expanded.sfs")
    elif args.mode=="descent":
        name="saves/scenarios/FAM S2.2 Jamestown Expansion.sfs"
        data=ZipFile(args.archive).read(name) if args.archive else (ROOT/name).read_bytes()
        (save/"expanded.sfs").write_bytes(data)
    else:
        fixture(configs,args.mode).write(save/"expanded.sfs")
    if args.manual_truck_springs:
        saved=read_node(save/"expanded.sfs")
        flights=saved.children("GAME")[0].children("FLIGHTSTATE")[0]
        truck=next(v for v in flights.children("VESSEL") if any(p.values("name")==[ex.MOVER] for p in v.children("PART")))
        wheels=[p for p in truck.children("PART") if p.values("name")==["roverWheel1"]]
        assert len(wheels)==6
        for wheel in wheels:
            spring=next(m for m in wheel.children("MODULE") if m.values("name")==["ModuleWheelSuspension"])
            for key,value in (("autoSpringDamper","False"),("springTweakable",1.65),("damperTweakable",1.2)):
                if spring.values(key):spring.set(key,value)
                else:spring.add(key,value)
        saved.write(save/"expanded.sfs")
    plugin=game/"GameData/FAMExpansionHardwareTest/Plugins/ExpansionHardwareTest.dll"
    plugin.parent.mkdir(parents=True,exist_ok=True)
    managed=managed_directory(game)
    compile_csharp(game,args.dotnet,ROOT/"tools/ExpansionHardwareTest.cs",plugin,"library",
                   [managed/"UnityEngine.PhysicsModule.dll",game/"GameData/000_Harmony/0Harmony.dll"],
                   extra_sources=[ROOT/"tools/FlightAttitude.cs",ROOT/"tools/ExpansionTransferTest.cs",ROOT/"tools/ExpansionCrewTest.cs"])
    if args.prepare_only:
        return
    binary=next(game/n for n in ("KSP.app/Contents/MacOS/KSP","KSP_x64","KSP_x64.exe") if (game/n).is_file())
    log=output/"Player.log"
    env=dict(os.environ,FAM_EXPANSION_HARDWARE=args.mode)
    # Stock EVA creates a suit camera and its render texture while boarding the crew.
    graphics=[] if args.mode in ("assembly","staffing") else ["-nographics"]
    result=subprocess.run([str(binary),"-batchmode",*graphics,"-logFile",str(log)],cwd=game,env=env)
    if result.returncode or f"[Expansion flight] PASS {args.mode}" not in log.read_text(errors="replace"):
        raise SystemExit(f"Native {args.mode} failed; see {log}")


if __name__=="__main__":
    main()
