"""Draw near-field stock exhaust and expansion limits on the exact assembled Jamestown flight meshes."""

import argparse
import sys
from math import cos, radians, sin, tan, tau
from pathlib import Path

import bpy
from mathutils import Vector

sys.path.insert(0, str(Path(__file__).resolve().parent))
import yard_delivery as freight
from blender_review import frame_camera
from blender_season2 import assembly
from blender_yard_freight import studio
from check_yard_delivery import Geometry, pose
from freight_plume import GIMBAL, GIMBAL_RADIUS, GUARD_RADIUS, GUARD_SLOPE, SPARK_RADIUS, SPARK_START


def ink(name, color):
    mat = bpy.data.materials.new(name)
    mat.diffuse_color = (*color, 1)
    # Texture display preserves the real stock engine and rover wheel textures.
    tex = bpy.data.images.new(name, 2, 2)
    tex.generated_color = (*color, 1)
    mat.use_nodes = True
    node = mat.node_tree.nodes.new('ShaderNodeTexImage')
    node.image = tex
    mat.node_tree.nodes.active = node
    return mat


def wire(scene, name, lines, thickness, material):
    curve = bpy.data.curves.new(name, 'CURVE')
    curve.dimensions = '3D'
    curve.resolution_u = 1
    curve.bevel_depth = thickness
    curve.bevel_resolution = 2
    for points in lines:
        spline = curve.splines.new('POLY')
        spline.points.add(len(points)-1)
        for p, q in zip(spline.points, points):
            p.co = (*q, 1)
    curve.materials.append(material)
    obj = bpy.data.objects.new(name, curve)
    scene.collection.objects.link(obj)


def guides(scene, geometry, ship, lift, length):
    stock = ink('Stock particle boundary', (1.0, .51, .12))
    guard = ink('Exhaust guard boundary', (.15, .87, .85))
    for engine in (p for p in ship.pieces if p.kind == freight.fleet.STOCK_ENGINE):
        [(tip, axis)] = geometry.local(engine.kind)[2]
        mat = pose(engine)
        tip = mat @ tip + Vector((0, 0, lift))
        axis = (mat.to_3x3() @ axis).normalized()
        fore = Vector((0, 1, 0))
        across = axis.cross(fore).normalized()
        for material, first, radius, slope, meridians in (
                (stock, SPARK_START, SPARK_RADIUS+GIMBAL_RADIUS, tan(radians(GIMBAL)), 2),
                (guard, 0., GUARD_RADIUS+GIMBAL_RADIUS, GUARD_SLOPE, 4)):
            def point(s, a):
                return tip + axis*s + (fore*cos(a) + across*sin(a))*(radius+slope*s)
            # Rings and longitudinal rulings show the limit without obscuring the steelwork or tyres.
            rings = [[point(s, tau*i/56) for i in range(57)] for s in (first, length)]
            sides = [[point(first, tau*j/meridians), point(length, tau*j/meridians)]
                     for j in range(meridians)]
            wire(scene, material.name, [*rings, *sides], .019 if material == stock else .017, material)


def panel(game, configs, geometry, kind, output, direction, rise=0., length=1.35):
    scene, camera = studio()
    scene.render.resolution_x, scene.render.resolution_y = 1500, 1050
    scene.display.shading.show_specular_highlight = False
    scene.view_settings.view_transform = 'Standard'
    scene.view_settings.exposure = .70
    ship = freight.fleet.power_hall(configs) if kind == freight.ex.HALL else freight.surface_freight(configs, kind)
    fitted = assembly(ship, game)
    if rise:
        yoke = next(i for i, p in enumerate(ship.pieces) if p.kind == freight.FREIGHT_LANDER)
        entries = iter(fitted)
        for i, p in enumerate(ship.pieces):
            for _ in range(max(1, len(configs[p.kind].children('MODEL')))):
                root = next(entries)[1]
                if i >= yoke-2:
                    root.location.z += rise
    guides(scene, geometry, ship, rise, length)
    frame_camera(scene, camera, fitted, direction)
    # The hardware defines the camera. Include the short length of exhaust drawn below it.
    camera.data.ortho_scale *= 1.07
    camera.location.z -= .34 if not rise else .12
    scene.render.filepath = str(output)
    bpy.ops.render.render(write_still=True)
    if kind == freight.ex.MOVER and not rise:
        # Inspect the forward starboard stock engine and adjacent landing shoe at legible scale.
        engine = next(p for p in ship.pieces if p.kind == freight.fleet.STOCK_ENGINE
                      and p.position[0] > 0 and p.position[2] < 0)
        [(tip, _)] = geometry.local(engine.kind)[2]
        center = pose(engine) @ tip + Vector((-.20, -.10, .02))
        direction = Vector((7, -13, .85)).normalized()
        camera.location = center + direction*32
        camera.rotation_euler = (-direction).to_track_quat('-Z','Y').to_euler()
        camera.data.ortho_scale = 4.55
        scene.render.filepath = str(output.with_name('engine-detail.png'))
        bpy.ops.render.render(write_still=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--ksp-root', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args(sys.argv[sys.argv.index('--')+1:])
    args.output.mkdir(parents=True, exist_ok=True)
    game = args.ksp_root.resolve()
    configs = freight.fleet.expansion_configs(game)
    geo = Geometry(game, configs)
    for kind, name, direction, rise in (
            (freight.ex.MOVER, 'tractor-side', (5, -12, 1.9), 0),
            (freight.ex.HOIST, 'jib-below', (-6, -12, -6.5), 0),
            (freight.ex.MOVER, 'tractor-release', (4, -12, 3.2), 3.),
            (freight.ex.HALL, 'hall-below', (-6,-12,-6), 0)):
        panel(game, configs, geo, kind, args.output/f'{name}.png', direction, rise)
