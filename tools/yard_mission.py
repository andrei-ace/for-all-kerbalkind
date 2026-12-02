"""The Jamestown advance cargo, surveyed parking sites, and shared player checklist."""

from dataclasses import dataclass

import expansion_parts as ex
from yard_delivery import CARGO_NAMES, manifest_id
from yard_site import PADS


@dataclass(frozen=True)
class YardShipment:
    role: str
    kind: str

    @property
    def name(self):
        return f"FAM S2 - Freight {manifest_id(self.kind)} - {CARGO_NAMES[self.kind]}"

    @property
    def pad(self):
        return PADS[{"transporter": "rover", "hoist": "jib"}.get(self.role, self.role)]

    @property
    def file(self):
        return "Yard" + self.role.title()


SHIPMENTS = (
    YardShipment("transporter", ex.MOVER),
    YardShipment("hoist", ex.HOIST),
    YardShipment("passage", ex.PASSAGE),
    YardShipment("junction", ex.JUNCTION),
    YardShipment("collar", ex.COLLAR),
    YardShipment("elbow", ex.ELBOW),
    YardShipment("lab", ex.LAB),
    YardShipment("crown", ex.CROWN),
)

# Career loads the same text and predicates as the standalone flight guide.
# Each entry contains an enduring parameter ID, the spacecraft to switch to,
# the player-facing title, and the instructions shown while flying the step.
STEPS = (
    ("LandYardHall", "hall", "Land the power hall beside Jamestown",
     "Sea Dragon Heavy flight E is in a 15 km polar orbit. Target historic Jamestown on the landing radar. It stays in place as the anchor for your new wing. On the polar shelf, aim for the surveyed Power Hall pad 64 m due east of the habitat. Leave a straight rover approach between the engine pods. Any clear landing within 250 m qualifies. Brake with the transfer stage, separate the shroud and stage, then land the hall on its four Sparks."),
    ("RigYardHoist", "transporter", "Unload the rover and fit its lifting jib",
     "Brake and cut the throttle. Unlock the tractor table and extend it until all wheels touch the ground. Undock the upper transport port. Switch to the empty frame, turn on SAS and activate the Sparks. Lift straight up until the frame clears the load, then park on open ground northwest of the yard. Release the jib and park its frame the same way. Retract the tractor table fully. Select Forward and Control From Here on the tractor and drive under the braked jib from the north. Stop with the hitch ports centred and raise the table until Docked. The jib’s shipping lock releases when the tractor docks."),
    ("InstallPassage", "transporter", "Dock the straight passage to the historic habitat",
     "Choose Lower to boarding height on the historic frame. Release the passage and park its descent frame clear. Centre the jib’s small port over the roof pickup ring and lower it until Docked. Lift just enough to clear the feet and drive with the passage suspended. Level either end with a free habitat port and creep forward until the ports dock. Undock the small hook and back away."),
    ("InstallJunction", "transporter", "Dock the control room to the passage",
     "EVA the pilot to historic Jamestown so the room is empty for the lift. Park the descent frame clear. Open Assembly computer on the tractor. Dock the small hook to the roof ring, extend the ballast and lift the feet clear. Keep the driven wheels down as you haul. Set the west port level with the passage’s free end. Set the room down just short of contact and undock the hook. Let the large ports dock, then back out."),
    ("InstallCrown", "transporter", "Lift the solar crown onto the control room roof",
     "Release the crown and park the descent frame clear. Lower the jib’s small port onto the crown’s top pickup ring until Docked. Lift the crown clear of its support and drive it to the room. Raise the jib until the crown clears the roof. Centre the crown’s lower port over the roof port, brake and undock the small hook. Let the large ports seat the crown, then reverse straight out with the hook raised."),
    ("InstallElbow", "transporter", "Dock the elbow to the junction’s north berth",
     "Release the elbow and park the descent frame clear. Dock the small hook to the roof pickup ring. Lift the feet clear and drive to the north side of the control room. Level the elbow’s south port with the control room’s north port. Brake just short of contact, lower the elbow onto its feet and undock the small hook. Wait for the large ports to dock. Leave the west port clear for the lab."),
    ("InstallLab", "transporter", "Install the research laboratory on the rear branch",
     "Release the empty laboratory and park the descent frame clear. Dock the small hook to its roof pickup ring. Lift the feet clear and drive to the elbow’s open end. Match the lab’s east port to the elbow’s west port. Set the lab on its feet just short of contact, undock the small hook and let the large ports capture. Leave the EVA hatch clear."),
    ("InstallCollar", "transporter", "Dock the short collar to the junction’s east port",
     "Release the collar and park the descent frame clear. Dock the small hook to the roof pickup ring, lift the feet clear and drive to the control room. Level the collar’s west port with the control room’s east port. Set the collar down just short of contact and undock the small hook. Wait for the large ports to dock. The free end receives the power hall."),
    ("InstallHall", "transporter", "Carry and berth the heavy power hall",
     "Park the jib and undock the tractor. Retract the table fully and drive the bare tractor straight between the hall’s engine pods. Stop with the pickup ports centred and raise the table until Docked. Lift the hall’s legs clear. Select Forward and Control From Here on the tractor, release the brakes and drive with the hall raised. Level the hall’s west port with the collar’s free end. Set the hall onto its legs, undock the table and let the pressure ports capture. Retract the table and reverse straight out."),
    ("CommissionYard", "junction", "Staff the control room, laboratory and hall",
     "Undock the handling gear and park the rover at least 6 m from the base and each new module. Transfer a pilot from the historic habitat to the joined control room. Take the two crew out of the rotation LSAM, walk to the wing and board one in the lab and one in the hall. Keep all seven berths docked, the base stationary, a crown panel working and at least 5 EC aboard."),
)
