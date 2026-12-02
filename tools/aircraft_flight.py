"""Flight configuration for the full-size aircraft exported by the Blender assembly."""
import json
from functools import lru_cache
from pathlib import Path

from aircraft_gear import MAIN,NOSE,ORBITER
from config import Node

ART=Path(__file__).resolve().parents[1]/'art/season-2/modular'
# Fuel, empty mass and rated thrust scale together, preserving the two engine-mode budgets.
LOAD=9.
# Each external nacelle carries the fan and engine. The wing carry-through,
# pylons, and installation mass are accounted for in the carrier structure.
C5_ENGINE_MASS=6.25


@lru_cache(maxsize=1)
def dimensions():
    return json.loads((ART/'aircraft-fit.json').read_text())


def vector(values):
    return ', '.join(f'{float(v):.7g}' for v in values)


def scale_field(cfg,key,multiplier):
    if cfg.values(key):cfg.set(key,f'{float(cfg.values(key)[0])*multiplier:.8g}')


def fit_part(cfg,kind):
    import season2_hardware as hw
    spec=dimensions()
    for key,coords in spec['parts'][kind].items():
        name='node_stack_'+key
        if cfg.values(name):cfg.set(name,vector(coords))
        else:cfg.add(name,vector(coords))
    for key in ('mass','breakingForce','breakingTorque'):scale_field(cfg,key,LOAD)
    for tank in cfg.children('RESOURCE'):
        for key in ('amount','maxAmount'):scale_field(tank,key,LOAD)
    for mod in cfg.children('MODULE'):
        name=mod.values('name')[0]
        if name in ('ModuleControlSurface','ModuleLiftingSurface'):scale_field(mod,'deflectionLiftCoeff',LOAD)
        elif name=='ModuleEnginesFX':scale_field(mod,'maxThrust',LOAD)
        elif name=='ModuleResourceIntake':scale_field(mod,'area',LOAD)
        elif name=='ModuleRCSFX':scale_field(mod,'thrusterPower',LOAD*1.6)
        elif name=='ModuleReactionWheel':
            for key in ('PitchTorque','YawTorque','RollTorque'):scale_field(mod,key,LOAD*2.9)
        elif name=='ModuleCargoBay':scale_field(mod,'lookupRadius',3.3)
        elif name=='ModuleDecouple':scale_field(mod,'ejectionForce',LOAD)
    if kind==hw.DRIVE:
        for model,fit in zip(cfg.children('MODEL')[1:],spec['driveModels'],strict=True):
            model.set('position',vector(fit['position']));model.set('scale',vector(fit['scale']))
    spans=3.45 if kind in (hw.CARRIER,hw.BIGWING,hw.RIGHT_MAINPLANE) else 2.91
    for key in ('CoMOffset','CoLOffset','CoPOffset'):
        if cfg.values(key):cfg.set(key,vector(float(c)*spans for c in cfg.values(key)[0].split(',')))
    # Most of the two shoulder engines is physically inside the pressure-shell
    # part. Assign that machinery to its host and center the tank beneath the bay.
    # This keeps wheel load and control authority throughout propellant drawdown.
    if kind==hw.PLANE:
        cfg.set('mass',float(cfg.values('mass')[0])+8.5)
        cfg.set('CoMOffset','0, -3.72, 0')
    elif kind==hw.DRIVE:cfg.set('mass',float(cfg.values('mass')[0])-8.5)
    elif kind==hw.CARRIER:
        cfg.set('mass',float(cfg.values('mass')[0])+4*(2.25*LOAD-C5_ENGINE_MASS))
        cfg.add('CoMOffset','0, 9.0, 0')
    elif kind in (hw.WING,hw.RIGHT_WING):
        cfg.set('CoLOffset',vector(spec['controlCenters'][kind]))
    return cfg
