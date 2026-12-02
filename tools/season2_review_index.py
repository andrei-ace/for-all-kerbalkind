"""Build an offline visual index of the current Season 2 review."""
import argparse
import json
from html import escape
from os.path import relpath
from pathlib import Path
from shutil import copy2
from tempfile import TemporaryDirectory
from urllib.parse import quote

AIRCRAFT_GALLERY = {
    "pathfinder": "Pathfinder from the reference angle",
    "pathfinder-profile": "Pathfinder in profile, with the gear stowed",
    "pathfinder-front": "Pathfinder head-on, with the gear stowed",
    "windshields": "Two forward windscreens and four side panes",
    "cockpit-port": "Pathfinder flight deck from the port quarter",
    "cockpit-starboard": "Pathfinder flight deck from the starboard quarter",
    "carrier-trucks": "Port main bogies and folded doors",
    "scale-profile": "Pathfinder and the C-5A, nose-aligned at the same scale",
    "intakes": "Port intake lip and projecting centerbody",
    "intake-front": "Both shoulder intakes from the front",
    "tail-plan": "Upper fuselage and wing markings",
    "underside": "Tiled belly and engine section",
    "carrier": "Carrier after release",
    "mounted": "Pathfinder on the carrier",
    "carrier-cockpit": "Carrier windshields and side glazing",
    "carrier-nose": "C-5 forward fuselage and nose",
    "pathfinder-gear": "Pathfinder nose and main landing gear",
    "carrier-gear": "Carrier nose and main landing gear",
    "pathfinder-stance": "Pathfinder on its three landing wheels",
    "mounted-gear": "Carrier on its landing gear with Pathfinder mounted",
}

AIRCRAFT = (
    ("carrier", "Pathfinder carrier after release", ("review", "profile", "underside")),
    ("pathfinder", "OV-201 Pathfinder", ("review", "profile", "underside", "exhaust", "rear", "nozzles", "bay-travel", "cargo", "relay", "ksp-jets", "ksp-nerva", "ksp-bay", "escort", "ksp-landing")),
    ("air-launch", "Pathfinder on the carrier", ("review", "profile", "underside", "nose-gear", "ksp-nose-gear", "ksp-main-gear")),
    ("pathfinder-fuel-depot", "Pathfinder with orbital refueling depot", ("bay", "payload", "review", "profile", "underside")),
    ("pathfinder-station-builder", "Pathfinder with station junction", ("bay", "payload", "review", "profile", "underside")),
)
FLEET = (
    ("sea-dragon", "Sea Dragon and its packed cargo", ("closed", "review", "profile", "underside")),
    ("sea-dragon-17", "Sea Dragon 17 resupply flight", ("closed", "review", "profile", "underside")),
    ("sea-dragon-heavy", "Sea Dragon Heavy with the power hall", ("closed","review","profile","underside")),
    ("power-hall", "Jamestown power hall on the landing frame", ("review","profile","underside")),
    ("mobile-works", "Mobile works on the removable wheel bogies", ("review","profile","underside")),
    ("transporter", "Six-wheel lift transporter", ("review","profile","underside")),
    ("passage", "Long transfer passage", ("review","profile","underside")),
    ("junction", "Utility junction", ("review","profile","underside")),
    ("solar-crown", "Solar crown", ("review","profile","underside")),
    ("rear-passage", "Rear passage", ("review","profile","underside")),
    ("lab", "Research laboratory", ("review","profile","underside")),
    ("collar", "Outward transfer collar", ("review","profile","underside")),
    ("annex", "Jamestown power annex", ("review", "boarding", "ksp-repair", "roof", "profile", "underside")),
    ("rescue-lsam", "Reusable rescue LSAM", ("landed", "boarding", "review", "roof", "underside", "stowed", "profile")),
    ("jamestown", "Jamestown outpost from Season 1", ("review", "boarding", "raised-stairs", "service-hatch", "profile", "underside")),
    ("apollo", "Apollo and docking adapter", ("review", "profile", "underside")),
    ("soyuz", "Soyuz", ("review", "stowed", "profile", "underside")),
    ("joint-flight", "Apollo–Soyuz docking approach", ("review", "profile", "underside")),
    ("lr-2", "LR-2 surface-mount landing radar", ("review","profile","underside","instrument")),
    ("lk", "Season 1 LK", ("boarding","underside")),
    ("eagle", "Season 1 Eagle and Falcon", ("boarding","underside")),
    ("original-lsam", "Season 1 LSAM", ("boarding","underside")),
)
SHIPS = AIRCRAFT + FLEET
LABELS = {"review":"Front quarter","profile":"Side profile","plan":"From above","boarding":"Deployed boarding route","ksp-repair":"Exterior breaker repair on the Kelus in KSP","raised-stairs":"Stairs at expansion height",
          "service-hatch":"Service hatch and Kelus ladder","exhaust":"Rear quarter","rear":"Straight aft","nozzles":"Engine detail",
          "bay":"Open bay","bay-travel":"Cargo doors halfway open","payload":"Detached payload","cargo":"Open bay and manipulator","stowed":"Legs stowed",
          "closed":"Fairing closed","nose-gear":"Four-wheel C-5 nose gear","ksp-nose-gear":"C-5 nose gear on the KSC runway",
          "ksp-main-gear":"C-5 main bogies on the KSC runway","instrument":"Manual Mun descent in KSP",
          "ksp-jets":"Shoulder jets on air and LiquidFuel in KSP","ksp-nerva":"Centerline NERVA in vacuum in KSP",
          "escort":"Pathfinder and Sea Dragon 17 in Mun orbit in KSP","ksp-bay":"Cargo doors opening above Kerbin in KSP",
          "ksp-landing":"Pathfinder back on the KSC runway after the Mun escort",
          "landed":"On four stock pads at Shackleton in KSP","roof":"Roof and OX-STAT mounting plates",
          "relay":"Detached flight relay with its two OX-STATs"}


CSS = """
:root{color-scheme:dark;font:16px/1.45 -apple-system,BlinkMacSystemFont,Arial,sans-serif;background:#151c20;color:#f1f0e9}
*{box-sizing:border-box}body,figure{margin:0}main{max-width:1450px;margin:auto;padding:28px clamp(16px,4vw,56px) 48px}
header,nav,footer{display:flex;align-items:baseline;flex-wrap:wrap;gap:10px 24px}header{justify-content:space-between;border-bottom:1px solid #465052;padding-bottom:15px}
h1,h2{line-height:1.13;letter-spacing:-.025em}h1{font-size:clamp(30px,4vw,50px);margin:0}h2{font-size:clamp(22px,2.4vw,32px);margin:0 0 14px}
a{color:#e3c18d;text-underline-offset:3px}a:hover{color:white}a:focus-visible{outline:2px solid #ffd490;outline-offset:3px}
section,footer{margin-top:30px;scroll-margin:16px}footer{border-top:1px solid #465052;padding-top:16px}
.pictures{display:grid;gap:12px 18px;grid-template-columns:repeat(auto-fill,minmax(min(245px,100%),1fr))}
.pair{grid-template-columns:repeat(2,minmax(0,1fr))}.trio{grid-template-columns:repeat(3,minmax(0,1fr))}
figure img{display:block;width:100%;height:auto}figure a{display:block}figcaption{padding:7px 0;color:#e0e2de}
.profile-overlay{display:block;width:100%;height:auto}
.catalog img{height:185px;object-fit:contain;background:#454545}.catalog nav{margin-top:20px}.catalog figcaption{color:#c6cece}
.single{max-width:890px}.reference-photo{position:relative;overflow:hidden}
.reference-photo img{position:absolute;max-width:none}.pathfinder-reference{aspect-ratio:1880/1000}
.pathfinder-reference img{width:114.943%;left:-12.644%;top:-17.279%}
.mounted-reference{aspect-ratio:1920/1080}.mounted-reference img{width:100%;left:0;top:-16%}
.nose-reference{aspect-ratio:1740/900}.nose-reference img{width:217.391%;left:-11.957%;top:-109.276%}
.schematic-reference{aspect-ratio:1700/650}.schematic-reference img{width:201.342%;left:-10.067%;top:-27.50%}
summary{cursor:pointer;color:#e3c18d;width:fit-content}details{margin-top:12px}details[open] summary{margin-bottom:12px}
@media(max-width:680px){.pair,.trio{grid-template-columns:1fr}main{padding-top:18px}section{margin-top:25px}}
"""


def page(title, body, style=""):
    return (f'<!doctype html><html lang="en"><head><meta charset="utf-8">'
            f'<meta name="viewport" content="width=device-width,initial-scale=1">'
            f'<title>{escape(title)} · For All Kerbalkind</title><style>{CSS}</style></head>'
            f'<body><main class="{style}">{body}</main></body></html>\n')


def url(path, directory):
    return quote(relpath(path, directory))


def figure(directory, path, caption, subject=""):
    src = url(path, directory)
    alt = f"{subject} — {caption}" if subject else caption
    return (f'<figure><a href="{src}"><img loading="lazy" src="{src}" alt="{escape(alt)}"></a>'
            f'<figcaption>{escape(caption)}</figcaption></figure>')


def publish_aircraft_review(source, directory):
    """Replace the last complete review only after its successor has rendered."""
    directory=Path(directory).resolve()
    if directory.name!="pathfinder-release" or directory.parent.name!="review":
        raise ValueError(f"Unknown aircraft review destination {directory}")
    model_dir=directory.parent.parent/"pathfinder-assembly"
    images={name+".png" for name in AIRCRAFT_GALLERY}
    destinations={name:directory/name for name in images}
    for name in ("Pathfinder and carrier.blend","geometry.json"):
        destinations[name]=model_dir/name
    directory.mkdir(parents=True,exist_ok=True)
    model_dir.mkdir(parents=True,exist_ok=True)
    with TemporaryDirectory(dir=directory.parent) as temp:
        stage=Path(temp)
        for name in destinations:
            copy2(source/name,stage/name)
        for name,path in destinations.items():
            (stage/name).replace(path)
    count=write_aircraft_index(directory.parent,directory)
    for old in directory.iterdir():
        if old.is_file() and old.suffix.lower() in (".png",".jpg",".jpeg",".webp") and old.name not in images:
            old.unlink()
    return count


def write_aircraft_index(directory, study):
    model_dir=directory.parent / "pathfinder-assembly"
    model=model_dir / "Pathfinder and carrier.blend"
    sources=directory.parent / "images"
    views={name:study/(name+".png") for name in AIRCRAFT_GALLERY}
    for path in (model, *views.values()):
        if not path.is_file():
            raise FileNotFoundError(path)

    data=json.loads((model_dir/"geometry.json").read_text())
    nav=('<nav><a href="#proportions">Proportions</a><a href="#scale">Dimensions</a><a href="#pathfinder-cockpit">Flight deck</a><a href="#intakes">Intakes</a><a href="#gear">Landing gear</a><a href="#carrier">Carrier</a>'
         f'<a href="{url(model,directory)}">Editable Blender assembly</a></nav>')
    body=f'<header><h1>Carrier &amp; Pathfinder</h1>{nav}</header>'
    def picture(name):
        return figure(directory,views[name],AIRCRAFT_GALLERY[name])
    def reference_picture(file,style,caption):
        path=sources/file
        if not path.is_file():return ""
        src=url(path,directory)
        return (f'<figure><a class="reference-photo {style}" href="{src}">'
                f'<img src="{src}" alt="{caption}"></a><figcaption>{caption}</figcaption></figure>')
    front=picture("pathfinder")+reference_picture("pathfinder1.png","pathfinder-reference","Supplied Pathfinder reference")
    mounted=picture("mounted")+reference_picture("carrier_and_pathfinder.png","mounted-reference","Mounted flight reference")
    nose=picture("carrier-nose")+reference_picture("carrier_and_pathfinder2.png","nose-reference","C-5 nose in the supplied still")
    measured=data.get("dimensions",{})
    def overlay(view,box):
        drawing=sources/"pathfinder_schematics.png"
        trace=measured.get("schematic_traces",{}).get(view)
        if not trace or not drawing.is_file():return ""
        return (f'<figure><svg class="profile-overlay" viewBox="{box}" role="img" aria-label="Pathfinder {view} outline over the supplied drawing">'
                f'<image href="{url(drawing,directory)}" width="900" height="600"/>'
                f'<path d="{trace}" fill="none" stroke="#ffd28a" stroke-width="1.15"/></svg>'
                '<figcaption><label><input type="checkbox" checked onchange="this.closest(\'figure\').querySelector(\'path\').style.opacity=this.checked?1:0"> Show model outline</label></figcaption></figure>')
    side=overlay("side","43 40 448 171")
    top=overlay("plan","45 208 447 355")
    end=overlay("front","510 53 349 138")
    def reference_links(pairs):
        links=[f'<a href="{url(sources/name,directory)}">{title}</a>' for name,title in pairs if (sources/name).is_file()]
        return " · ".join(links)
    game_stills = {
        "carrier": ("s2-air-launch-ksp-flight.jpg", "Both aircraft climbing from KSC in the flown scenario"),
        "gear": ("s2-pathfinder-ksp-landing.jpg", "Pathfinder on its wheels at KSC after the Mun escort"),
    }
    for ident,title,pictures,refs in (
            ("scale","C-5A and Pathfinder at the same scale",picture("scale-profile"),()),
            ("proportions","Pathfinder proportions",picture("pathfinder-profile")+side+picture("tail-plan")+top+picture("pathfinder-front")+end,()),
            ("pathfinder","Pathfinder",front,()),
            ("pathfinder-cockpit","Pathfinder flight deck",picture("windshields")+picture("cockpit-port")+picture("cockpit-starboard"),()),
            ("intakes","Shoulder intakes",picture("intakes")+picture("intake-front"),
             (("pathfinder2.png","Second flight reference"),("pathfinder_schematics.png","Pathfinder schematic"))),
            ("carrier","Mounted on the carrier",mounted,()),
            ("cockpit","C-5 nose and cockpit",nose+picture("carrier-cockpit")+picture("carrier"),()),
            ("gear","Deployed landing gear",picture("pathfinder-stance")+picture("mounted-gear")
             +picture("pathfinder-gear")+picture("carrier-gear")+picture("carrier-trucks"),()),
            ("hull","Belly and wing roots",picture("underside"),())):
        layout="pictures pair" if pictures.count("<figure>")>1 else "single"
        note=reference_links(refs)
        if ident in game_stills:
            name,caption=game_stills[ident]
            flight=Path(__file__).resolve().parents[1]/"docs/models"/name
            if flight.is_file():
                note=f'<a href="{url(flight,directory)}">{caption}</a>'
        if ident=="proportions" and "bay_depth" in measured:
            note=(f'<p>At the payload bay, the model measures {measured["bay_depth"]:.2f} m from belly to roof and '
                  f'{measured["bay_width"]:.2f} m across. The winglets bring its overall height to '
                  f'{measured["pathfinder_m"]["height"]:.2f} m with the wheels retracted.</p>')
        if ident=="scale" and "dimensions" in data:
            c,p=data["dimensions"]["carrier_m"],data["dimensions"]["pathfinder_m"]
            note=(f'<p>The C-5A measures {c["length"]:.2f} m long, {c["span"]:.2f} m across the wings and {c["height"]:.2f} m high on its 28 wheels. '
                  f'Pathfinder is {p["length"]:.2f} m long and spans {p["span"]:.2f} m. That gives it '
                  f'{p["length"]/c["length"]:.1%} of the carrier’s length and {p["span"]/c["span"]:.1%} of its wingspan. '
                  'The mounted still sets the estimated span. The schematic gives the length-to-span ratio. '
                  '<a href="https://rosap.ntl.bts.gov/view/dot/68996/dot_68996_DS1.pdf#page=76">FAA C-5A drawing</a></p>')
        body+=f'<section id="{ident}"><h2>{title}</h2><div class="{layout}">{pictures}</div>{note}</section>'

    body+=(f'<details><summary>Blender clearance checks</summary><p>The crew hatch is {data["hatch_wing_clearance"]:.2f} m ahead of the wing. '
           f'The rising release path cleared the carrier at all {data["combined_poses"]} sampled attitudes.</p></details>')
    links=[f'<a href="{url(path,directory)}">{title}</a>' for path,title in (
        (directory/"jamestown-expansion/index.html","Jamestown expansion"),
        (directory/"flight-fleet/index.html","Sea Dragon and the rest of the fleet")) if path.is_file()]
    if links:body+="<footer>"+"".join(links)+"</footer>"
    (directory/"index.html").write_text(page("Carrier & Pathfinder",body),encoding="utf-8")
    return len(views)


def fleet_page(directory, images, expansion, ships):
    nav = "".join(f'<a href="#{kit}">{escape(title)}</a>' for kit, title, _ in ships)
    links = []
    if expansion.is_file():
        links.append(f'<a href="{url(expansion, directory)}">Jamestown expansion modules</a>')
    study = directory.parent / "index.html"
    if study.is_file():
        links.append(f'<a href="{url(study, directory)}">Carrier and Pathfinder</a>')
    body = '<header><h1>Season 2 fleet review</h1>' + "".join(links) + f"</header><nav>{nav}</nav>"
    for kit, title, angles in ships:
        figures = []
        for angle in angles:
            path = images.get(f"{kit}-{angle}.png")
            if path is None:
                continue
            label = LABELS.get(angle, angle.capitalize())
            if kit in ("sea-dragon", "sea-dragon-17","sea-dragon-heavy") and angle == "review":
                label = "Fairing cutaway"
            if kit == "soyuz" and angle == "stowed":
                label = "SP-W arrays retracted"
            figures.append(figure(directory, path, label, title))
        body += f'<section id="{kit}"><h2>{escape(title)}</h2><div class="pictures">{"".join(figures)}</div></section>'
    return page("Season 2 fleet review", body, "catalog")


def write_index(directory):
    study = directory / "pathfinder-release"
    if study.is_dir():
        return write_aircraft_index(directory, study)
    images = {}
    split_review = directory.name == "flight-fleet" and (directory.parent/"pathfinder-release").is_dir()
    ships = FLEET if split_review else SHIPS
    for kit, _, angles in ships:
        for angle in angles:
            name = f"{kit}-{angle}.png"
            path = directory / name
            if not path.is_file() and (angle.startswith("ksp-") or angle in ("escort","instrument","landed")):
                gallery = Path(__file__).resolve().parents[1] / "docs/models"
                stem = "s2-lsam-radar" if angle=="instrument" else "s2-"+name[:-4]
                path = gallery/(stem+".jpg")
            if path.is_file():
                images[name] = path
            elif not (angle.startswith("ksp-") or angle == "escort"):
                raise FileNotFoundError(path)
    other = {p.name for p in directory.iterdir() if p.is_file() and p.suffix.lower() in (".png", ".jpg")} - images.keys()
    if split_review:
        # The current aircraft have their own assembled model and views. Retire
        # only their known earlier filenames when the full fleet is re-rendered.
        retired = other & {f"{kit}-{angle}.png" for kit, _, angles in AIRCRAFT for angle in angles}
        for name in retired:
            (directory/name).unlink()
        other -= retired
    if other:
        raise ValueError("Unindexed review images: " + ", ".join(sorted(other)))
    expansion = (".." if directory.name=="flight-fleet" else ".") + "/jamestown-expansion/index.html"
    html = fleet_page(directory, images, directory / expansion,ships)
    (directory / "index.html").write_text(html, encoding="utf-8")
    return len(images)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    print(f"{write_index(parser.parse_args().directory)} full-resolution review views")
