"""Review and render exactly the Season 2 editor assemblies, with installed stock fittings."""

import argparse
from array import array
import os
import sys
from math import pi, radians
from pathlib import Path

import bpy
from mathutils import Matrix, Quaternion, Vector
from mathutils.bvhtree import BVHTree

sys.path.insert(0,str(Path(__file__).resolve().parent))
if os.environ.get("FAM_BLENDER_ADDONS"):
    sys.path.insert(0,os.environ["FAM_BLENDER_ADDONS"])
bpy.ops.preferences.addon_enable(module="io_object_mu")
from blender_review import fairing_shell, frame_camera, ladder_pose, load_mesh, painted_mesh, render, save_editable, strip_nnn
from modular_models import Piece as ReviewPart
from season2_fleet import Assembly, FAIRING_PROFILE, fleet, load_configs, released_carrier
from season2_scenarios import rescue_lsam, sea_dragon_17
from expansion_fleet import expansion_configs, expansion_editor_fleet, STOCK_PATHS, HEAVY_PROFILE
import expansion_parts as ex
from config import Node
import season2_hardware as hw
from vendor import mu

VIEWS = {
    "sea-dragon":(9,-14,4), "sea-dragon-17":(8,-12,3.5), "annex":(5,-10,4), "air-launch":(7,11,5),
    "pathfinder":(7,12,5), "carrier":(7,11,4), "apollo":(5,-9,3), "soyuz":(6,-9,3),
    "joint-flight":(3,-10,4), "rescue-lsam":(5,-9,3), "jamestown":(-8,-7,3.5),
    "pathfinder-fuel-depot":(6,9,6), "pathfinder-station-builder":(6,9,6),
    "lr-2":(4,-6,9),
    "lk":(4,-8,2), "eagle":(4,-8,2), "original-lsam":(4,-8,2),
}
EXPANSION_KITS = {"sea-dragon-heavy": "Sea Dragon Heavy", "power-hall": "Jamestown Power Hall",
                  "mobile-works": "Jamestown Utility Works", "transporter": "Surface Transporter",
                  "junction": "Utility Junction", "solar-crown": "Solar Crown", "lab": "Research Laboratory",
                  "passage": "Transfer Passage", "collar": "Transfer Collar", "rear-passage": "Rear Passage"}
VIEWS.update({kit:(-5,-10,4) for kit in EXPANSION_KITS})


def stock_texture(mesh, texture):
    # Workbench uses the active image and UV map. Squad DDS textures are stored
    # with inverted V; their alpha channel is specular data, not surface opacity.
    key="Stock review "+str(texture.relative_to(texture.parents[2]))
    material=bpy.data.materials.get(key)
    if material is None:
        material=bpy.data.materials.new(key)
        material.use_nodes=True
        node=material.node_tree.nodes.new("ShaderNodeTexImage")
        dds=bpy.data.images.load(str(texture.resolve()),check_existing=True)
        # Blender 3.6 Metal crashes uploading block-compressed KSP DDS images.
        # Preserve their decoded pixels in an ordinary texture for this render.
        width,height=dds.size
        pixels=array("f",[0])*(width*height*4)
        dds.pixels.foreach_get(pixels)
        pixels[3::4]=array("f",[1])*(width*height)
        node.image=bpy.data.images.new(key,width=width,height=height,alpha=False)
        node.image.pixels.foreach_set(pixels)
        node.image.update()
        material.node_tree.nodes.active=node
        material.node_tree.links.new(node.outputs["Color"],material.node_tree.nodes.get("Principled BSDF").inputs["Base Color"])
    uv=mesh.uv_layers.active
    if not uv: return
    for corner in uv.data: corner.uv.y=1-corner.uv.y
    mesh.materials.clear()
    mesh.materials.append(material)
    for poly in mesh.polygons: poly.material_index=0


def stock_display(root, path, piece):
    model = mu.Mu().read(str(path))
    if path.parent.name=="z-4kBattery":
        # The visible battery drum is parented to a collider transform in the
        # stock .mu. The visual-only importer drops its parent's quarter turn.
        mount=next(child for child in model.obj.children if child.transform.name=="node_collider")
        drum=next(child for child in mount.children if child.transform.name=="obj_base")
        def local(obj):
            t=obj.transform
            return Matrix.LocRotScale(Vector(t.localPosition),Quaternion(t.localRotation),Vector(t.localScale))
        display=next(obj for obj in root.children_recursive if strip_nnn(obj.name)=="obj_base")
        display.parent=root
        display.matrix_parent_inverse=Matrix.Identity(4)
        display.matrix_basis=local(mount) @ local(drum)
    hidden = {"canopy", "FLAG", *hw.HIDDEN_ENGINE_MESHES.get(piece.kind, ())}
    if any(m.values("selectedVariant")==["Bare"] for m in piece.settings):
        hidden.update(("BoatTail","LgMount","Shroud"))
    if piece.kind=="roverWheel1":
        hidden.add("wheelDamaged")
    textures = {}
    def atlas(part):
        renderer = getattr(part, "renderer", None) or getattr(part,"skinned_mesh_renderer",None)
        if renderer and renderer.materials:
            mat = model.materials[renderer.materials[0]]
            tex = mat.textureProperties.get("_MainTex")
            if tex:
                stem=Path(model.textures[tex.index].name).stem
                candidate=path.parent/(stem+".dds")
                if candidate.is_file(): textures[part.transform.name]=candidate
    if piece.kind in ("turboFanSize2", hw.CARRIER_JET):
        hidden.add("Fairing")  # The stock upper-stack shroud is absent on a surface mount.
    def visit(part):
        atlas(part)
        renderer = getattr(part, "renderer", None)
        # Unity draws the landing light's crossed cards additively. Workbench
        # renders them as solid triangles even when the light is switched off.
        if renderer and renderer.materials and all(
                "Additive" in model.materials[i].shaderName for i in renderer.materials):
            hidden.add(part.transform.name)
        if hasattr(part, "shared_mesh") and not hasattr(part, "renderer"):
            hidden.add(part.transform.name)
        for child in part.children:
            visit(child)
    visit(model.obj)
    wheel = next((s for s in piece.settings if s.values("name")==["ModuleWheelDeployment"]), None)
    for obj in [root,*root.children_recursive]:
        if strip_nnn(obj.name) in hidden:
            obj.hide_render=True
            if strip_nnn(obj.name) in {"canopy","wheelDamaged","BoatTail","LgMount","Shroud",*hw.HIDDEN_ENGINE_MESHES.get(piece.kind, ())}:
                for child in obj.children_recursive: child.hide_render=True
        elif obj.type == "MESH":
            key=strip_nnn(obj.name).removesuffix(".skin")
            if key in textures: stock_texture(obj.data,textures[key])
        if wheel and obj.animation_data:
            for track in obj.animation_data.nla_tracks:
                if "deploy" in track.name.lower() or "probeleg" in track.name.lower():
                    for strip in track.strips:
                        strip.use_animated_time = True
                        strip.strip_time = strip.action_frame_end if int(wheel.values("position")[0]) else strip.action_frame_start


def expansion_display(root,path):
    model=mu.Mu().read(str(path))
    textures={}
    def collect(part):
        renderer=getattr(part,"renderer",None)
        if renderer and renderer.materials:
            material=model.materials[renderer.materials[0]]
            index=material.textureProperties["_MainTex"].index
            textures[part.transform.name]=path.parent/(model.textures[index].name+".png")
        for child in part.children: collect(child)
    collect(model.obj)
    for obj in root.children_recursive:
        if obj.type!="MESH": continue
        texture=textures.get(strip_nnn(obj.name))
        obj.hide_render=texture is None
        if texture is None: continue
        key="Jamestown review "+texture.stem
        material=bpy.data.materials.get(key)
        if material is None:
            image=bpy.data.images.load(str(texture),check_existing=True)
            material=bpy.data.materials.new(key)
            material.diffuse_color=tuple(image.pixels[:4])
            material.use_nodes=True
            nodes=material.node_tree.nodes
            picture=nodes.new("ShaderNodeTexImage")
            picture.image=image
            nodes.active=picture
            material.node_tree.links.new(picture.outputs["Color"],nodes.get("Principled BSDF").inputs["Base Color"])
        obj.data.materials.clear()
        obj.data.materials.append(material)


def aircraft_renderer_names(path):
    root = mu.Mu().read(str(path)).obj
    parts = [root]
    names = set()
    while parts:
        part = parts.pop()
        if getattr(part,"renderer",None):
            names.add(part.transform.name)
        parts.extend(part.children)
    return names


def assembly(ship, game, turn=Quaternion(), offset=Vector((0,0,0)), model_overrides=None):
    entries=[]
    for piece in ship.pieces:
        cfg=ship.configs[piece.kind]
        models=cfg.children("MODEL")
        stock_mesh={"parachuteRadial":"Squad/Parts/Utility/parachuteMk2-R/model",
                    "solarPanels1":"Squad/Parts/Electrical/3x2ShroudSolarPanels/model",
                    "miniLandingLeg":"Squad/Parts/Utility/landingLegLT-5/model",
                    "dockingPort2":"Squad/Parts/Utility/dockingPort/dockingPort",
                    "smallClaw":"Squad/Parts/Utility/smallClaw/smallClaw"}
        if not models:
            from modular_models import SOLAR_MODELS
            from parts import HAB_FIXTURES
            stock_mesh.update({name:"Squad/Parts/"+path.removesuffix(".mu") for path,name in SOLAR_MODELS.items()})
            stock_mesh.update({name:"Squad/Parts/"+item.model.removesuffix(".mu") for name,item in HAB_FIXTURES.items()})
            if piece.kind in STOCK_PATHS:
                relative=Path(STOCK_PATHS[piece.kind]).with_name(cfg.values("mesh")[0]).with_suffix("")
                stock_mesh[piece.kind]="Squad/Parts/"+relative.as_posix()
            models=[Node("MODEL",model=stock_mesh[piece.kind])]
        x,y,z=piece.position
        qx,qy,qz,qw=piece.rotation
        station=offset+turn@Vector((x,z,y))
        rot=turn@Quaternion((qw,-qx,-qz,-qy))
        for index,model in enumerate(models):
            url=model.values("model")[0]
            stock=url.startswith(("Squad/","SquadExpansion/"))
            path=(game if stock else hw.ROOT)/"GameData"/(url+".mu")
            path=(model_overrides or {}).get(piece.kind,path) if not stock else path
            root=load_mesh(path)
            sx,sy,sz=map(float,(model.values("scale") or ["1,1,1"])[0].split(","))
            dx,dy,dz=map(float,(model.values("position") or ["0,0,0"])[0].split(","))
            part_scale=float((cfg.values("rescaleFactor") or [1.25 if piece.kind=="roverWheel1" else 1])[0])
            root.scale=Vector((sx,sz,sy))*part_scale
            pos=station+rot@(Vector((dx,dz,dy))*part_scale)
            if stock:
                stock_display(root,path,piece)
            elif url.startswith("FAMSeasons/Season2/Expansion/"):
                expansion_display(root,path)
            else:
                authored = aircraft_renderer_names(path) if piece.kind in hw.AIRFRAMES | {hw.MAIN_GEAR,hw.NOSE_GEAR,hw.RIGHT_FIN} else set()
                for obj in root.children_recursive:
                    if obj.type!="MESH": continue
                    name=strip_nnn(obj.name)
                    fitted_shroud=name=="interstage" and piece.kind==hw.UPPER_ENGINE and "bottom" in piece.connections
                    obj.hide_render=not (name in authored or name.startswith("Exterior") or fitted_shroud)
                    if not obj.hide_render and len(obj.data.polygons): painted_mesh(obj)
            # Unity Quaternion.Euler applies local Z, then X, then Y. The Mu importer
            # exchanges Y and Z and reverses quaternion handedness.
            rx,ry,rz=map(float,(model.values("rotation") or ["0,0,0"])[0].split(","))
            local=(Quaternion((0,0,1),-radians(ry)) @ Quaternion((1,0,0),-radians(rx))
                   @ Quaternion((0,1,0),-radians(rz)))
            root.location=pos; root.rotation_mode="QUATERNION";root.rotation_quaternion=rot @ local
            if piece.kind in (hw.NOSE_GEAR,hw.MAIN_GEAR):
                deployment=next(m for m in piece.settings if m.values("name")==["ModuleWheelDeployment"])
                leg_pose([(ReviewPart(piece.kind,tuple(pos)),root)],int(deployment.values("position")[0]),piece.kind)
            if "/ladderTelescopic" in url: ladder_pose(root,False)
            label=piece.kind if not index else piece.kind+" / "+path.stem
            ref=ReviewPart(label,tuple(pos),stock=url.removeprefix("Squad/Parts/")+".mu" if stock else "",rotation=tuple(rot))
            entries.append((ref,root))
    return entries


def bay_pose(entries, fraction):
    for _,root in entries:
        for obj in root.children_recursive:
            if strip_nnn(obj.name) not in ("bayDoorPort","bayDoorStarboard"): continue
            for track in obj.animation_data.nla_tracks:
                for strip in track.strips:
                    strip.use_animated_time=True
                    strip.strip_time=strip.action_frame_start+fraction*(strip.action_frame_end-strip.action_frame_start)
    bpy.context.view_layer.update()


def visible_meshes(root):
    return [obj for obj in [root,*root.children_recursive] if obj.type == "MESH" and not obj.hide_render]


def check_boarding(entries, kind):
    from lander_access import BOARDING
    fit = BOARDING[kind]
    ladder = next(root for ref,root in entries if ref.name==kind+" / model")
    ladder_pose(ladder,True)
    bpy.context.view_layer.update()
    solid = [obj for ref,root in entries for obj in visible_meshes(root) if root!=ladder]
    ground = min((obj.matrix_world @ v.co).z for obj in solid for v in obj.data.vertices)
    rung = min((o.matrix_world @ v.co).z for o in visible_meshes(ladder) for v in o.data.vertices)
    trees = [world_tree(obj) for ref,root in entries if ref.name!=kind and root!=ladder
             for obj in visible_meshes(root)]
    closest = float("inf")
    for i in range(41):
        z = ground+.37 + (fit.height+.80-ground-.37)*i/40
        axis = Vector(fit.point(fit.radius+.32,0,z))
        for tree in trees:
            hit=tree.find_nearest(axis)
            if hit and hit[0] is not None: closest=min(closest,hit[3])
    print(f"Boarding {kind}: bottom rung {rung-ground:.3f} m above foot plane, minimum equipment-to-suit-axis distance {closest:.3f} m",flush=True)
    if not -.015 < rung-ground < .32 or closest<.245:
        raise ValueError(f"{kind} boarding lane or bottom rung is outside the reachable envelope")


def world_tree(obj):
    mesh = obj.evaluated_get(bpy.context.evaluated_depsgraph_get())
    return BVHTree.FromPolygons([mesh.matrix_world @ v.co for v in mesh.data.vertices],
                                [tuple(face.vertices) for face in mesh.data.polygons])


def bay_collision_meshes(part, root, model_path):
    """Read the exported solids omitted by the normal Blender visual import."""
    from mathutils import Matrix
    model=mu.Mu().read(str(model_path))
    hinges={strip_nnn(obj.name):obj for obj in root.children_recursive
            if strip_nnn(obj.name) in ("bayDoorPort","bayDoorStarboard")}
    layers={}
    def visit(obj, anchor, matrix):
        t=obj.transform
        if t.name in hinges:
            anchor=hinges[t.name]
            matrix=Matrix.Identity(4)
        elif obj is not model.obj:
            matrix=matrix @ Matrix.LocRotScale(Vector(t.localPosition),Quaternion(t.localRotation),Vector(t.localScale))
        solid=getattr(obj,"collider",None)
        if solid and not solid.isTrigger:
            if isinstance(solid,mu.MuColliderMesh):
                verts=solid.mesh.verts
                faces=[tri for group in solid.mesh.submeshes for tri in group]
            elif isinstance(solid,mu.MuColliderBox):
                verts=[Vector(solid.center)+Vector((x*solid.size[0],y*solid.size[1],z*solid.size[2]))*.5
                       for z in (-1,1) for x,y in ((-1,-1),(1,-1),(1,1),(-1,1))]
                faces=((3,2,1,0),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7))
            else:
                raise ValueError(f"Unsupported {part} bay clearance collider {type(solid).__name__}")
            vertices,polygons=layers.setdefault(anchor,([],[]))
            offset=len(vertices)
            vertices.extend(matrix @ Vector(v) for v in verts)
            polygons.extend(tuple(offset+i for i in face) for face in faces)
        for child in obj.children: visit(child,anchor,matrix)
    visit(model.obj,root,Matrix.Identity(4))
    return layers


def check_pathfinder_bay(entries, model_overrides=None):
    # Review only the orbiter when a kit also contains its detachable carrier.
    orbiter=entries[:next((i for i,(ref,_) in enumerate(entries) if ref.name==hw.RELEASE),len(entries))]
    bay_pose(orbiter,0)
    solids={hw.PLANE, hw.WING, hw.RIGHT_WING, hw.FIN, hw.RIGHT_FIN, hw.RAIL, hw.RELAY, hw.DEPOT, hw.STATION, hw.BOOM}
    fixed=[]
    moving={}
    for ref,root in orbiter:
        for obj in visible_meshes(root):
            if ref.name==hw.PLANE and strip_nnn(obj.name).startswith("Exterior bay door"):
                moving.setdefault(obj.parent,{})["skin"]=obj
            else:
                fixed.append((ref.name+" "+obj.name,world_tree(obj)))
        if ref.name not in solids: continue
        model=hw.ROOT/"GameData/FAMSeasons/Season2/Parts"/(ref.name+".mu")
        model=(model_overrides or {}).get(ref.name,model)
        for anchor,(vertices,faces) in bay_collision_meshes(ref.name,root,model).items():
            if anchor==root:
                fixed.append((ref.name+" fixed colliders",
                              BVHTree.FromPolygons([anchor.matrix_world @ v for v in vertices],faces)))
            else:
                moving.setdefault(anchor,{})["collider"]=(vertices,faces)
    if len(moving)!=2 or any(set(group)!={"skin","collider"} for group in moving.values()):
        raise ValueError("Could not locate both animated bay skins and their exported collision solids")
    def reject_overlap(a,b,fraction):
        if a[1].overlap(b[1]):
            raise ValueError(f"{a[0]} intersects {b[0]} at {fraction:.1%} of cargo door travel")
    try:
        for sample in range(65):
            fraction=sample/64
            bay_pose(orbiter,fraction)
            sides=[]
            for hinge,group in moving.items():
                vertices,faces=group["collider"]
                side=((hinge.name+" skin",world_tree(group["skin"])),
                      (hinge.name+" solid",BVHTree.FromPolygons([hinge.matrix_world @ v for v in vertices],faces)))
                for layer in side:
                    for item in fixed: reject_overlap(layer,item,fraction)
                sides.append(side)
            for left in sides[0]:
                for right in sides[1]: reject_overlap(left,right,fraction)
    finally:
        bay_pose(orbiter,0)
    print("Verified two bay doors, fixed hull, delta wings, stowed hardware and solids at 65 travel positions",flush=True)


def check_pathfinder_nozzles(entries):
    root = next(root for ref,root in entries if ref.name == hw.DRIVE)
    meshes = [(obj,world_tree(obj)) for ref,model in entries if ref.name == hw.PLANE or ref.name.startswith(hw.DRIVE)
              for obj in visible_meshes(model)]
    direction = (root.matrix_world.to_3x3() @ Vector((0,0,1))).normalized()
    aft=min(p.dot(direction) for obj,_ in meshes for p in (obj.matrix_world@v.co for v in obj.data.vertices))
    engines=[stock for ref,stock in entries if ref.name.startswith(hw.DRIVE+" /")]
    if len(engines)!=3:raise ValueError("Both shoulder nozzles and the centerline engine are required")
    for engine in engines:
        center=engine.matrix_world.translation
        axis=center+direction*(aft-center.dot(direction)-.30)
        radius=engine.matrix_world.to_scale().x*.22
        for dx, dy in ((0,0),(-radius,0),(radius,0),(0,-radius),(0,radius)):
            origin=axis+root.matrix_world.to_quaternion()@Vector((dx,dy,0))
            hits = []
            for obj,tree in meshes:
                _,_,face,distance = tree.ray_cast(origin,direction,12)
                if face is not None:
                    material=obj.data.materials[obj.data.polygons[face].material_index]
                    hits.append((distance,material.name))
            if not hits or min(hits)[1] in ("Review white", "Review ivory"):
                raise ValueError(f"{engine.name} is obscured from aft at {tuple(origin)}: {sorted(hits)[:2]}")

    body = next(model for ref,model in entries if ref.name == hw.PLANE)
    outlets = [obj for obj in body.children_recursive if strip_nnn(obj.name) == "rcsJet"]
    if len(outlets) != 16:
        raise ValueError("Expected four outlets on each of the orbiter's four maneuvering pods")
    orbiter = entries[:next((i for i,(ref,_) in enumerate(entries) if ref.name==hw.RELEASE),len(entries))]
    surfaces = [(obj.name,world_tree(obj)) for _,model in orbiter for obj in visible_meshes(model)]
    for outlet in outlets:
        direction = (outlet.matrix_world.to_3x3() @ Vector((0,0,1))).normalized()
        origin = outlet.matrix_world.translation + direction*.009
        for name,tree in surfaces:
            if tree.ray_cast(origin,direction,1.5)[2] is not None:
                raise ValueError(f"Maneuvering outlet {outlet.name} exhaust intersects {name}")
    print("Verified 16 unobstructed maneuvering outlets",flush=True)


def leg_pose(entries, deployed, kind="miniLandingLeg"):
    for ref,root in entries:
        if ref.name!=kind: continue
        for obj in [root,*root.children_recursive]:
            if not obj.animation_data: continue
            for track in obj.animation_data.nla_tracks:
                if "probeleg" in track.name.lower() or "deploy" in track.name.lower():
                    for strip in track.strips:
                        strip.use_animated_time=True
                        strip.strip_time=strip.action_frame_end if deployed else strip.action_frame_start


def solar_pose(entries, extended):
    for ref,root in entries:
        if ref.name!="solarPanels1": continue
        for obj in [root,*root.children_recursive]:
            if not obj.animation_data: continue
            for track in obj.animation_data.nla_tracks:
                if "solarpanels" in track.name.lower():
                    for strip in track.strips:
                        strip.use_animated_time=True
                        strip.strip_time=strip.action_frame_end if extended else strip.action_frame_start
    bpy.context.view_layer.update()


def review_ships(configs):
    from build_review import review_craft
    from scenarios import ferry, habitat, lander
    sea,land,combined,orbiter,apollo,soyuz,depot,station=fleet(configs)
    carrier=released_carrier(configs)
    base=review_craft(habitat())
    lsam=rescue_lsam(configs)
    older = {"lk":review_craft(lander("LK","famLK","famLKPlatform")),
             "eagle":review_craft(lander("Falcon","famLMAscent","famLMDescent",corer=True)),
             "original-lsam":review_craft(ferry())}
    for craft in (base,lsam,*older.values()):
        craft.configs=configs; craft.editor="VAB"
    return {"sea-dragon":sea,"sea-dragon-17":sea_dragon_17(configs),"annex":land,"air-launch":combined,"pathfinder":orbiter,"carrier":carrier,
            "joint-flight":apollo,"apollo":apollo,"soyuz":soyuz,"jamestown":base,"rescue-lsam":lsam,
            "pathfinder-fuel-depot":depot,"pathfinder-station-builder":station,
            "lr-2":Assembly("LR-2","Surface-mount landing radar",hw.RADAR,configs),**older}


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--ksp-root",type=Path,required=True);p.add_argument("--output",type=Path,required=True)
    p.add_argument("--kit",choices=tuple(VIEWS),action="append")
    args=p.parse_args(sys.argv[sys.argv.index("--")+1:])
    bpy.context.preferences.filepaths.save_version=0
    args.output.mkdir(parents=True,exist_ok=True)
    configs=expansion_configs(args.ksp_root)
    ships=review_ships(configs)
    editor_parts={craft.title.removeprefix("FAM S2 - "):craft for craft in expansion_editor_fleet(configs)}
    ships.update({kit:editor_parts[title] for kit,title in EXPANSION_KITS.items()})
    for name in args.kit or VIEWS:
        ship=ships[name]
        bpy.data.batch_remove(list(bpy.data.objects))
        bpy.data.orphans_purge(do_recursive=True)
        scene=bpy.context.scene
        scene.render.engine="BLENDER_WORKBENCH"
        rocket=name in ("sea-dragon","sea-dragon-17","sea-dragon-heavy")
        scene.render.resolution_x,scene.render.resolution_y=(1200,1620) if rocket else (1800,1200)
        scene.render.resolution_percentage=100
        sh=scene.display.shading
        sh.light="STUDIO";sh.color_type="TEXTURE";sh.show_shadows=True;sh.show_cavity=True
        sh.cavity_type="BOTH";sh.background_type="WORLD"
        camera=bpy.data.objects.new("Fleet review",bpy.data.cameras.new("Fleet review"))
        camera.data.type="ORTHO";camera.data.sensor_fit="HORIZONTAL"
        scene.collection.objects.link(camera);scene.camera=camera
        turn=Quaternion((1,0,0),-pi/2) if ship.editor=="SPH" and name not in EXPANSION_KITS else Quaternion()
        if name=="joint-flight": turn=Quaternion((0,1,0),pi/2)
        entries=assembly(ship,args.ksp_root,turn)
        if name in ("pathfinder","pathfinder-fuel-depot","pathfinder-station-builder"):
            check_pathfinder_bay(entries)
            check_pathfinder_nozzles(entries)
        def shot(suffix,direction,frame=None):
            render(scene,camera,entries if frame is None else frame,args.output/(name+"-"+suffix+".png"),direction)
        if name in ("lk","eagle","original-lsam"):
            check_boarding(entries,ship.pieces[0].kind)
            shot("boarding",(3,-11,1.5))
            shot("underside",(3,-6,-7))
            continue  # These editable cabins and assemblies belong to the Season 1 kits.
        if name=="joint-flight":
            soyuz=ships["soyuz"]
            def face(craft,kind):
                piece=next(p for p in craft.pieces if p.kind==kind)
                return piece.position[1]+hw.CATALOG[kind].height/2
            gap=face(ship,hw.ADAPTER)+face(soyuz,hw.ORBITAL)+.65
            entries+=assembly(soyuz,args.ksp_root,Quaternion((0,1,0),-pi/2),Vector((gap,0,0)))
        if name in ("soyuz","joint-flight"): solar_pose(entries,True)
        if rocket:
            heavy=name=="sea-dragon-heavy"
            base=ex.CRADLE if heavy else hw.FAIRING
            origin=next(obj.location.z for part,obj in entries if part.name==base)+(0 if heavy else .225)
            profile=HEAVY_PROFILE if heavy else FAIRING_PROFILE
            shell=fairing_shell(scene,origin,False,profile)
            shot("closed",VIEWS[name],entries+[shell])
            bpy.data.objects.remove(shell[1],do_unlink=True)
            entries.append(fairing_shell(scene,origin,True,profile))
        if name=="rescue-lsam": leg_pose(entries,True)
        for suffix,direction in (("review",VIEWS[name]),("profile",(11,.15,.5)),("underside",(3,5,-8))):
            shot(suffix,direction)
        if name in EXPANSION_KITS:
            continue  # These original editable modules share the assembled Jamestown expansion scene.
        if name=="rescue-lsam":
            leg_pose(entries,False)
            shot("stowed",(5,-9,-3))
        if name in ("rescue-lsam","annex"):
            leg_pose(entries,True)
            kind=ship.pieces[0].kind
            check_boarding(entries,kind)
            shot("boarding",(-7,-10,1.7))
            ladder_pose(next(root for ref,root in entries if ref.name==kind+" / model"),False)
            shot("roof",(4,-6,13))
        if name=="jamestown":
            check_boarding(entries,"famJamestown")
            shot("service-hatch",(4,10,1))
            # Sample both poses of the real flight animation with the installed
            # hydraulic shoes at their two working heights.
            bpy.context.scene.frame_set(999)
            barrel=next(root for ref,root in entries if ref.name=="famJamestownAirlock")
            slide=next(obj for obj in barrel.children_recursive if strip_nnn(obj.name)=="stairExtension")
            for ref,root in entries:
                if ref.name=="famJamestownFootpad": root.location.z-=.75
                if ref.name=="piston_02":
                    joint=next(o for o in root.children_recursive if strip_nnn(o.name)=="TopJoint")
                    joint.location.z+=.75
            stroke=(.75+.044-.035)/1.055  # Rise, stowed toe height and loaded ground clearance, in metres.
            slide.location=Vector((0,-stroke*1.055,stroke*1.03))
            shot("raised-stairs",(5,-9,1.3))
            for ref,root in entries:
                if ref.name=="famJamestownFootpad": root.location.z+=.75
                if ref.name=="piston_02":
                    joint=next(o for o in root.children_recursive if strip_nnn(o.name)=="TopJoint")
                    joint.location.z-=.75
            slide.location=Vector((0,0,0))
            shot("boarding",(5,-9,1.3))
        if name=="soyuz":
            solar_pose(entries,False)
            shot("stowed",VIEWS[name])
            solar_pose(entries,True)
        if name=="air-launch":
            nose=[(part,obj) for part,obj in entries if part.name==hw.NOSE_GEAR]
            shot("nose-gear",(6,10,-2),nose)
        if name=="pathfinder":
            leg_pose(entries,False,hw.ORBITER_GEAR)
            shot("plan",(0,0,1))
            shot("exhaust",(5,-13,5))
            shot("rear",(0,-12,.42))
            motors=[(r,o) for r,o in entries if r.name.startswith(hw.DRIVE)]
            shot("nozzles",(3,-12,4),motors)
            bay_pose(entries,.5)
            hinges=[(r,child) for r,obj in entries if r.name==hw.PLANE for child in obj.children_recursive
                    if strip_nnn(child.name) in ("bayDoorPort","bayDoorStarboard")]
            shot("bay-travel",(3,-5,9),hinges)
            bay_pose(entries,True)
            shot("cargo",(5,5,12))
            relay=[(r,o) for r,o in entries if r.name in (hw.RELAY,"solarPanels5")]
            hide=[obj for r,root in entries if r.name not in (hw.RELAY,"solarPanels5")
                  for obj in visible_meshes(root)]
            for obj in hide: obj.hide_render=True
            shot("relay",(4,3,10),relay)
            for obj in hide: obj.hide_render=False
            bay_pose(entries,False)
            leg_pose(entries,True,hw.ORBITER_GEAR)
        if name in ("pathfinder-fuel-depot","pathfinder-station-builder"):
            first=next(i for i,(r,_) in enumerate(entries) if r.name==hw.RELEASE)
            for _,root in entries[first:]:
                for obj in [root,*root.children_recursive]: obj.hide_render=True
            orbiter=entries[:first]
            bay_pose(orbiter,True)
            shot("bay",(3,-1,11),orbiter)
            kind=hw.DEPOT if name=="pathfinder-fuel-depot" else hw.STATION
            for ref,root in orbiter:
                if ref.name not in (kind,"solarPanels5"):
                    for obj in [root,*root.children_recursive]: obj.hide_render=True
            shot("payload",(5,-7,4),[(r,o) for r,o in orbiter if r.name in (kind,"solarPanels5")])
            # Restore the editable assembly's normal closed, mounted configuration.
            for _,root in entries:
                for obj in [*root.children_recursive,root]: bpy.data.objects.remove(obj,do_unlink=True)
            entries=assembly(ship,args.ksp_root,turn)
        frame_camera(scene,camera,entries,VIEWS[name])
        save_editable(scene,entries,hw.ART/(name+".blend"))
        print("Reviewed "+name,flush=True)


if __name__=="__main__": main()
