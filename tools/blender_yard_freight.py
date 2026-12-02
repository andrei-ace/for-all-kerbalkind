"""Inspect each packed advance flight and the stock port that releases its load on the Mun."""

import argparse
import sys
from pathlib import Path

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parent))
from blender_season2 import assembly
from blender_review import fairing_shell, render, save_editable
from expansion_fleet import expansion_configs, HEAVY_PROFILE, power_hall
import expansion_parts as ex
import season2_hardware as hw
import yard_delivery as freight


def studio():
    bpy.data.batch_remove(list(bpy.data.objects))
    bpy.data.orphans_purge(do_recursive=True)
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.render.resolution_x, scene.render.resolution_y = 1200, 1000
    scene.render.resolution_percentage = 100
    light = scene.display.shading
    light.light, light.color_type, light.cavity_type = "STUDIO", "TEXTURE", "BOTH"
    light.show_shadows = light.show_cavity = True
    light.background_type, light.background_color = "VIEWPORT", (.052, .070, .075)
    camera = bpy.data.objects.new("Freight camera", bpy.data.cameras.new("Freight camera"))
    camera.data.type, camera.data.sensor_fit = "ORTHO", "HORIZONTAL"
    scene.collection.objects.link(camera)
    scene.camera = camera
    return scene, camera


def main(game, output, editable):
    configs = expansion_configs(game)
    output.mkdir(parents=True, exist_ok=True)
    for ident in [*freight.MANIFESTS, "E"]:
        scene, camera = studio()
        is_hall = ident == "E"
        ship = power_hall(configs, "ocean") if is_hall else freight.advance_launcher(configs, ident)
        fitted = assembly(ship, game)
        launch_stages = {hw.BOOST, hw.UPPER, hw.RING, hw.BALLAST, hw.UPPER_ENGINE, hw.BOOST_ENGINE}
        cargo = []
        for ref, root in fitted:
            if ref.name.split(" / ")[0] in launch_stages:
                for obj in (root, *root.children_recursive):
                    obj.hide_render = True
            else:
                cargo.append((ref, root))
        if is_hall:
            origin = next(p.position[1] for p in ship.pieces if p.kind == ex.CRADLE)
            profile = HEAVY_PROFILE
        else:
            origin, profile = ship.pieces[0].position[1], ship.shell
        shell = fairing_shell(scene, origin, True, profile)
        render(scene, camera, [*cargo, shell], output / f"freight-{ident.lower()}.png", (7, -13, 4))

    scene, camera = studio()
    ship = freight.surface_freight(configs, ex.PASSAGE)
    fitted = assembly(ship, game)
    render(scene, camera, fitted, output / "freight-landed.png", (8, -13, 5))
    render(scene, camera, fitted, output / "freight-underside.png", (-8, 12, -6))
    # Move the departing subtree as one unit. The flight craft is rooted at the cargo.
    roof = ship.pieces[0].connections["handling"]
    port = ship.pieces[roof].connections["top"]
    departing = {port}
    for i, piece in enumerate(ship.pieces):
        if piece.parent in departing:
            departing.add(i)
    entries = iter(fitted)
    for i, piece in enumerate(ship.pieces):
        for _ in range(max(1, len(configs[piece.kind].children("MODEL")))):
            _, root = next(entries)
            if i in departing:
                root.location.z += 3.2
    bpy.context.view_layer.update()
    render(scene, camera, fitted, output / "freight-released.png", (8, -13, 4))
    if editable:
        # save_editable restores the flight poses and replaces stock meshes with references.
        for image in bpy.data.images:
            if "/FAMSeasons/Season2/Expansion/" in bpy.path.abspath(image.filepath) and not image.packed_file:
                image.pack()
        bpy.context.preferences.filepaths.save_version = 0
        save_editable(scene, fitted, editable)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--editable", type=Path, help="Save the editor-fit straddle lander and passage as a Blender file")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:])
    main(args.ksp_root.resolve(), args.output.resolve(), args.editable.resolve() if args.editable else None)
