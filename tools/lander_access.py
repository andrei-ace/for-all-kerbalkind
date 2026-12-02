"""Cabin-fixed EVA fittings in metres, relative to each shipped cabin's origin."""

from dataclasses import dataclass
from math import cos, radians, sin

from config import Node


@dataclass(frozen=True)
class BoardingLadder:
    # Outward direction in Blender's horizontal XY plane. The Squad bay opens on local -X.
    bearing: float
    radius: float
    height: float
    long: bool = False
    vertical_scale: float = 1.0
    offset_x: float = 0.0

    def point(self, radius, side, height):
        angle = radians(self.bearing)
        return (self.offset_x + radius*cos(angle) - side*sin(angle),
                radius*sin(angle) + side*cos(angle), height)

    def install(self, cfg):
        x, y, z = self.point(self.radius, 0, self.height)
        folder = 'ladderTelescopicBay' if self.long else 'ladderTelescopic'
        cfg.child(Node('MODEL', model='Squad/Parts/Utility/'+folder+'/model',
                       position=f'{x:.6f}, {z:.6f}, {y:.6f}', rotation=f'0, {(180-self.bearing+180)%360-180}, 0',
                       scale=f'1, {self.vertical_scale:g}, 1'))
        cfg.child(Node('MODULE', name='RetractableLadder', ladderAnimationRootName='Telescopic ladder' if self.long else 'TelusBay',
                       ladderColliderName='ladderCollider', ladderRetractAnimationName='Retract'))


BOARDING = {
    'famLK': BoardingLadder(-90, .89, -.43),
    'famLMAscent': BoardingLadder(-90, 1.15, -.43),
    # This cabin also flies on early rescue ferries. Halfway between the two
    # sets of leg bearings keeps both the fixed and the retractable fits clear.
    'famLSAMCab': BoardingLadder(-112.5, 1.29, -.71, long=True, vertical_scale=.76),
    'famLSAMRescueCab': BoardingLadder(-135, 1.105, -.73, long=True, vertical_scale=.82),
    'famAnnex': BoardingLadder(-135, 1.285, -.45),
    'famJamestown': BoardingLadder(90, 1.94, -.65, vertical_scale=.84, offset_x=.91),
}
