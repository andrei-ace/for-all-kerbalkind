"""Surveyed freight positions at the historic Shackleton site, in metres from Jamestown."""

from dataclasses import dataclass
from math import cos, degrees, pi, radians, sqrt

from config import Node


MUN_RADIUS = 200_000
MUN_ROTATION = 138_984.38
MUN_SOLAR_DAY = 141_115
# Body-fixed degrees, stock universal time in seconds, and installed plan heading.
LATITUDE, LONGITUDE = -83.1080906, 21.7767579
HABITAT_HEADING = 180.0
MARKER_LATITUDE, MARKER_LONGITUDE = LATITUDE, LONGITUDE
LEGACY_MARKER = (-77.0, 12.0)
DAYLIGHT = 47_797


@dataclass(frozen=True)
class YardPad:
    name: str
    east: float
    north: float
    ground_asl: float
    grade: tuple[float, float]  # rise per physical metre east and north


# The heights are from the loaded KSP terrain collider. On this shelf it can
# differ from an unloaded PQS height by several metres.
LEGACY_PADS = {
    "rover": YardPad("Surface transporter", -24, -14, 6038.040, (.08081, .05072)),
    "jib": YardPad("Lifting jib", -48, -14, 6036.041, (.08081, .05072)),
    "passage": YardPad("Straight passage", -24, -38, 6036.786, (.08081, .05072)),
    "junction": YardPad("Control junction", -48, -38, 6034.788, (.08057, .05072)),
    "crown": YardPad("Solar crown", -70, -70, 6031.336, (.07911, .04999)),
    "elbow": YardPad("Rear elbow", -70, -46, 6032.576, (.07936, .05023)),
    "lab": YardPad("Laboratory", -48, -62, 6033.543, (.07936, .05023)),
    "collar": YardPad("Transfer collar", -70, -22, 6033.820, (.07936, .05023)),
}
# Loaded collider heights and physical east/north slopes from the retained two-metre grid.
PADS = {
    "rover": YardPad("Surface transporter", -24, -14, 6174.8396, (.001310, -.000146)),
    "jib": YardPad("Lifting jib", -48, -14, 6174.6550, (.011616, .001479)),
    "passage": YardPad("Straight passage", -24, -38, 6174.6420, (-.006766, .015933)),
    "junction": YardPad("Control junction", -48, -38, 6174.5822, (.005238, .017509)),
    "crown": YardPad("Solar crown", -70, -70, 6173.8898, (.005141, .017340)),
    "elbow": YardPad("Rear elbow", -70, -48, 6174.2843, (.005141, .017461)),
    "lab": YardPad("Laboratory", -48, -62, 6174.1506, (.005238, .017388)),
    "collar": YardPad("Transfer collar", -70, -22, 6174.3810, (.011495, .001455)),
}
HALL_PAD = YardPad("Power hall aim point", 64, 0, 6174.6721, (-.006378, .016079))
HABITAT_PAD = YardPad("Historic habitat", 0, 0, 6174.8330, (-.000485, .000509))
ANNEX_PAD = YardPad("Repaired annex", 6, -34, 6174.5004, (-.006645, .015933))
FERRY_PAD = YardPad("Parked LSAM", 6, -48, 6174.2709, (-.006645, .015860))
FALCON_PAD = YardPad("Falcon survey deck", -96, 42, 6174.3356, (-.002740, .007930))

# Empty landers can remain on these stands while all eight loads are handled.
# These are optional parking positions; players can choose any clear ground.
FRAME_PARKING = {
    "rover": (-32, 2), "jib": (-68, 4), "passage": (-34, -76),
    "junction": (-62, -80), "crown": (-80, -80), "elbow": (-80, -56),
    "lab": (-48, -78), "collar": (-78, -34),
}


def coordinates(east=0, north=0, *, latitude=LATITUDE, longitude=LONGITUDE):
    """Map east/north metres at the Mun datum to KSP body-fixed degrees."""
    return latitude + degrees(north / MUN_RADIUS), (longitude + degrees(east / MUN_RADIUS / cos(radians(latitude))) + 180) % 360 - 180


def offset_from_home(latitude, longitude):
    east = radians((longitude - LONGITUDE + 180) % 360 - 180) * MUN_RADIUS * cos(radians(LATITUDE))
    return east, radians(latitude - LATITUDE) * MUN_RADIUS


def pad_coordinates(pad):
    return coordinates(pad.east, pad.north)


def polar_node(epoch, longitude, lead_seconds):
    """A southbound 90° orbital plane over the given body-fixed longitude at arrival."""
    # KSP measured the rescue LSAM's track with LAN 185.45° at UT 47,797.
    # The Mun continues turning during the coast from the start to the landing latitude.
    reference_lead = southbound_lead(-77.01, 215_000, pi + 1.03)
    return (185.45 + longitude - 11.2302 + 360 * ((epoch - 47_797) + lead_seconds - reference_lead) / MUN_ROTATION) % 360


def southbound_lead(latitude, axis, anomaly):
    return ((pi - radians(latitude) - anomaly) % (2 * pi)) * sqrt(axis ** 3 / 6.5138398e10)


def campaign_node(epoch=DAYLIGHT):
    # All four Season 1 orbiters share one plane. Align the 34 km habitat delivery orbit.
    return polar_node(epoch, LONGITUDE, southbound_lead(LATITUDE, 234_000, 4.1))


def survey_config():
    """Provide the flight plugin with the same map datum and collision survey as the saves."""
    survey = Node("FAM_JAMESTOWN_SITE", latitude=LATITUDE, longitude=LONGITUDE, heading=HABITAT_HEADING,
                  markerLatitude=MARKER_LATITUDE, markerLongitude=MARKER_LONGITUDE)
    for role, pad in (("habitat", HABITAT_PAD), ("annex", ANNEX_PAD), ("ferry", FERRY_PAD),
                      ("falcon", FALCON_PAD), ("hall", HALL_PAD), *PADS.items()):
        survey.child(Node("PAD", role=role, east=pad.east, north=pad.north, ground=pad.ground_asl,
                          gradeEast=pad.grade[0], gradeNorth=pad.grade[1]))
    # A new construction contract on a previously established base can still use
    # its measured freight landings. Saved vessels keep their own poses and part IDs.
    old = Node("LEGACY_SITE", latitude=-77.0, longitude=11.2221, heading=180,
               markerLatitude=LEGACY_MARKER[0], markerLongitude=LEGACY_MARKER[1])
    legacy_hall=YardPad("Power hall aim point",64,0,6048.489,(.03834,-.04805))
    for role, pad in (("hall", legacy_hall), *LEGACY_PADS.items()):
        old.child(Node("PAD", role=role, east=pad.east, north=pad.north, ground=pad.ground_asl,
                       gradeEast=pad.grade[0], gradeNorth=pad.grade[1]))
    return survey.child(old)
