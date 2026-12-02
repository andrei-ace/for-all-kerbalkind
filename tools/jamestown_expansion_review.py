"""Publish the offline visual review from the expansion's Blender renders and measured meshes."""
import argparse
from html import escape
import json
from pathlib import Path
from shutil import copyfile

from PIL import Image, ImageDraw, ImageFont, ImageOps

from season2_review_index import write_index

FONT_DIR = Path("/System/Library/Fonts/Supplemental")


def font(size, bold=False):
    for name in (FONT_DIR/("Arial Bold.ttf" if bold else "Arial.ttf"),
                 "DejaVuSans-Bold.ttf" if bold else "DejaVuSans.ttf"):
        try:
            return ImageFont.truetype(str(name),size)
        except OSError:
            pass
    return ImageFont.load_default(size=size)


def fit_plate(out, measures):
    width,height=1800,1020
    im=Image.new("RGB",(width,height),"#192025")
    d=ImageDraw.Draw(im)
    white,mute,amber="#f2f0e5","#bac6c7","#e8b66d"
    d.text((62,49),"Can Sea Dragon carry the larger room?",font=font(53,True),fill=white)
    d.text((64,126),"One packed power hall and landing frame, plotted against three fairing profiles at the same scale.",
           font=font(25),fill=mute)
    stride=565
    scale=64
    floor_y=816
    grid="#364247"
    cells=[("Saturn V","Season 1 Jamestown fairing",measures["saturn"],False),
           ("Sea Dragon","Annex cargo fairing",measures["current_sea"],False),
           ("Sea Dragon Heavy","Flight E cargo fairing",measures["proposed_sea"],True)]
    envelope=measures["cargo_bins"]
    r_max=max(r for _,r in envelope)
    for i,(name,subtitle,profile,proposed) in enumerate(cells):
        cx=330+i*stride
        d.text((cx,201),name,font=font(34,True),anchor="mt",fill=white)
        d.text((cx,248),subtitle,font=font(22),anchor="mt",fill=mute)
        def xy(rad,z):
            return cx+rad*scale,floor_y-z*scale
        for z in range(0,9,2):
            d.line([xy(-4.13,z),xy(4.13,z)],width=1,fill=grid)
            if i==0:
                d.text((cx-4.18*scale,floor_y-z*scale),f"{z} m",font=font(15),anchor="rm",fill=mute)
        path=[xy(-r,z) for z,r in profile]+[xy(r,z) for z,r in reversed(profile)]
        d.polygon(path,fill="#293b41")
        rise=measures["pack_rise"]
        half=[xy(r,z+rise) for z,r in envelope]
        quarter=[xy(r,z+.12+rise) for z,r in envelope]
        side=[v for lo,hi in zip(half,quarter) for v in (lo,hi)]
        mirror=[(2*cx-x,y) for x,y in reversed(side)]
        cover=side+mirror
        d.polygon(cover,fill="#8d7048",outline=amber,width=2)
        d.line(path+[path[0]],width=4,fill="#9bc3c4",joint="curve")
        diam=2*max(r for _,r in profile)
        d.text((cx,854),f"{diam:.2f} m maximum diameter",font=font(25,True),fill=white,anchor="mt")
        verdict=f"{measures['radial_clearance']:.2f} m minimum radial clearance" if proposed else "Room exceeds this fairing"
        d.text((cx,897),verdict,font=font(21),fill=amber if not proposed else "#a5c7be",anchor="mt")
    d.rounded_rectangle((63,964,101,974),radius=3,fill=amber)
    d.text((114,954),f"Packed hardware envelope • {2*r_max:.2f} m maximum swept diameter",
           font=font(21),fill=mute)
    d.line([(931,969),(968,969)],fill="#9bc3c4",width=4)
    d.text((982,954),"Fairing panels • height from adapter pivot",font=font(21),fill=mute)
    im.save(out/"payload-fit.png")


def layout_plate(out):
    source=Image.open(out/"plan.png").convert("RGB")
    width,height=source.size
    im=Image.new("RGB",(width,height+130),"#1c2429")
    im.paste(source,(0,112))
    d=ImageDraw.Draw(im)
    d.text((51,29),"Jamestown from above",font=font(44,True),fill="#f1eee3")
    d.text((width-51,55),"Surface assembly  /  boarding height",font=font(23),fill="#bdc9c8",anchor="rm")
    factor=width/25.4
    def projected(x,y,z):
        return width*.5+(x-8.20)*factor,112+height*.5-((y-.95)*.995037+(z-1.3)*.099504)*factor
    def callout(name, feature, position):
        px,py=projected(*feature)
        x,y=position
        f=font(23,True)
        size=d.textbbox((0,0),name,font=f)
        w=size[2]-size[0]
        if py>y:
            start=(x+w*.48,y+38)
        else:
            start=(x+w*.48,y)
        d.line([start,(start[0],(start[1]+py)/2),(px,py)],fill="#e1c490",width=3)
        d.ellipse((px-5,py-5,px+5,py+5),fill="#ecc382",outline="#322d27",width=1)
        d.rounded_rectangle((x-11,y-4,x+w+11,y+38),radius=5,fill="#242e32",outline="#6e7775",width=1)
        d.text((x,y),name,font=f,fill="#f4f0e5")
    callout("Original Jamestown",(-.55,-.19,2),(75,927))
    callout("Transfer passage",(4.66,-.13,2.52),(458,975))
    callout("Utility junction",(8.99,-.75,2.1),(803,954))
    callout("Short transfer collar",(12.05,-.35,2.0),(1115,992))
    callout("Power hall",(15.75,-1.34,3.54),(1551,944))
    callout("Laboratory",(4.78,4.87,3.37),(382,177))
    callout("Rear passage",(8.48,4.35,2.45),(853,204))
    im.save(out/"layout.png")


def publish_yard_views(out, gallery, selected=None):
    """Make the field manual plates from the same fitted meshes as the review gallery."""
    shelf = out / "yard"
    if selected is None:
        copyfile(out / "freight-yard.jpg", gallery / "s2-expansion-freight-yard.jpg")
    groups = {
        "freight-manifests": [("freight-a", "A   Tractor and jib"), ("freight-b", "B   Passage and junction"),
                              ("freight-c", "C   Elbow and laboratory"), ("freight-d", "D   Collar and crown")],
        "cargo-release": [("freight-landed", "Touchdown on the cargo’s own feet"),
                          ("freight-released", "Stock lock released, empty lander lifting clear")],
        "field-lift": [("corridor-on-jib", "Carrying the straight passage"),
                       ("installing-solar-crown", "Crown above the junction’s roof berth")],
        "tractor-hitch": [("jib-hitch-side", "Tractor entering beneath the counterweight"),
                          ("jib-hitch-underside", "Stock hitch between the wheel mounting plates")],
    }
    for stem, shots in groups.items():
        if selected is not None and stem not in selected:
            continue
        width = 2160 if len(shots) == 4 else 1920
        panel = width // len(shots)
        height = 698 if len(shots) == 4 else 660
        sheet = Image.new("RGB", (width, height + 72), "#1c2629")
        pen = ImageDraw.Draw(sheet)
        for i, (name, title) in enumerate(shots):
            with Image.open(shelf / (name + ".png")) as photo:
                # The launcher cutaways are upright in a landscape camera. Trim the
                # two empty sides to give the stacked flight hardware the available width.
                if len(shots) == 4:
                    mid = photo.width // 2
                    photo = photo.crop((mid - round(photo.height * .39), 0,
                                        mid + round(photo.height * .39), photo.height))
                pic = ImageOps.contain(photo.convert("RGB"), (panel - 10, height), Image.Resampling.LANCZOS)
            tile = Image.new("RGB", (panel - 10, height), pic.getpixel((0, 0)))
            tile.paste(pic, ((tile.width - pic.width) // 2, (height - pic.height) // 2))
            sheet.paste(tile, (i * panel + 5, 0))
            pen.text(((i + .5) * panel, height + 36), title, font=font(26, True), anchor="mm", fill="#f3eddf")
        sheet.save(gallery / ("s2-expansion-" + stem + ".jpg"), quality=94, subsampling=0)
    with Image.open(shelf / "freight-e.png") as hall:
        hall.convert("RGB").save(gallery / "s2-expansion-hall-freight.jpg", quality=94, subsampling=0)


def build(out, *, fleet_index=True):
    m=json.loads((out/"dimensions.json").read_text())
    fit_plate(out,m)
    layout_plate(out)
    def figure(image,title,copy):
        path = image if Path(image).suffix else image + ".png"
        p=out/path
        if not p.is_file():
            raise FileNotFoundError(p)
        with Image.open(p) as im:
            w,h=im.size
        return (f'<figure><a href="{path}"><img loading="lazy" src="{path}" width="{w}" height="{h}" '
                f'alt="{escape(title)}"></a><figcaption><h3>{escape(title)}</h3><p>{escape(copy)}</p></figcaption></figure>')
    def section(ident,title,figures):
        return (f'<section id="{ident}"><h2>{escape(title)}</h2><div class="grid">'+
                ''.join(figure(*f) for f in figures)+'</div></section>')
    body=section("layout","Surface layout",[
        ("layout","From the original outpost to the power hall","The leftmost module is the Season 1 habitat. Follow its east port through the ribbed passage to the central junction. The laboratory connects around the back."),
        ("power-hall","Sea Dragon power hall","A 5.70 m pressure vessel with a shallow insulated roof, two lateral expansion ports and a forward EVA hatch.")])
    if (out/"yard").is_dir():
        art = Path(__file__).resolve().parents[1] / "art/season-2/modular"
        copyfile(art.parents[2] / "docs/models/jamestown-landing-site.png", out / "jamestown-landing-site.png")
        copyfile(art.parents[2] / "docs/models/s2-jamestown-freight-exhaust.jpg", out / "yard"/"freight-exhaust.jpg")
        for model in ("jamestown-expansion.blend", "jamestown-freight.blend"):
            copyfile(art / model, out / "yard" / model)
        body+=section("freight","Delivery and field assembly",[
            ("jamestown-landing-site.png", "Polar approach to Jamestown", "The outpost stands on the level shelf west of the crater. The chart shows the crest, both crater floors and the direction of sunlight at the Falcon survey."),
            ("freight-yard.jpg", "Shackleton freight yard", "Match each loaded lander to its outlined parking stand after release. These eight stands leave the tractor routes and the eastern power hall approach open."),
            ("yard/freight-landed", "Straight passage at touchdown", "The four-Spark lander straddles the passage. Both the pressure tunnel and the lander stand on their own feet."),
            ("yard/freight-exhaust.jpg", "Freight engine and exhaust clearance", "The front and underside views follow the four stock Spark nozzles, the cage, the cargo, and the empty frame after release. Amber outlines bound the stock particles. Cyan outlines the wider exhaust clearance."),
            ("yard/freight-released", "Clearing the landing frame", "At idle the stock freight lock releases. The empty lander lifts vertically, leaving the passage’s upper handling ring clear for the rover."),
            ("yard/crew-ladder", "Control-room access", "The operator can leave the junction before lifting and return when the new wing is docked."),
            ("yard/jib-hitch-side", "Driving under the jib", "Enter nose first from the counterweight end. Keep the table fully down while the front wheels pass the downward-facing stock Clamp-O-Tron."),
            ("yard/jib-hitch-underside", "Inside the tractor hitch", "The underside cutaway shows the stock ring between the front wheel mounting plates. Each 20 mm plate carries two near-flush fasteners. The wheels and chassis covers are hidden in this view."),
            ("yard/corridor-on-jib", "The loaded construction rover", "The detachable wheeled jib holds the roof lifting ring. The full-size stock port at either end of the pressure tunnel remains available for docking."),
            ("yard/installing-solar-crown", "Installing the solar crown", "The same rover raises the tower above the control room, centres its lower port on the roof and lowers it to capture."),
            ("yard/hall-pickup", "Heavy hall pickup", "The jib parks on its wheels. The tractor fits beneath the power hall and bears the load on its short central table."),
            ("yard/freight-e", "Sea Dragon Heavy flight E", "The hall’s descent frame and roof battery travel together. Four stock Sparks sit beneath the tank pods."),
            *[("yard/freight-"+flight, "Sea Dragon Heavy flight "+flight.upper(), manifest)
              for flight,manifest in (("a","Tractor and jib, each with a separate landing frame."),
                                      ("b","Straight passage and control junction."),
                                      ("c","Rear elbow and laboratory."), ("d","Short transfer collar and solar crown."))]])
    body+=section("modules","Rooms and interfaces",[
        ("transfer-passage","Pressurized transfer passage","The straight passage has its own leveling feet, utility lines and a full-size stock Clamp-O-Tron at each end."),
        ("utility-junction","Utility junction and removable crown","Four lateral berths surround the junction. The separately docked tower carries 36 stock OX-STAT panels in three rows."),
        ("rear-lab","Laboratory and rear passage","A quarter-turn in the transfer tunnel gives the laboratory its own branch and leaves the original habitat’s approaches clear."),
        ("port-faces","Approach to Jamestown’s east port","The passage is pulled back 0.90 m in this view to expose both stock mating faces. Their axes line up 1.85 m above the surface."),
        ("docking","Mated passage","The opposed Clamp-O-Trons meet at the habitat’s expansion berth. The original habitat’s airlock faces the foreground."),
        ("boarding","Power-hall boarding route",f"Seven treads lead up between the front outriggers to the hatch. The first tread is {m['first_tread']:.2f} m above the surface.")])
    body+=section("move","Moving a module",[
        ("transporter","Six-wheel surface transporter","Six full-size stock RoveMax M1 wheels support the low carriage. The central lift carries a stock Clamp-O-Tron and four bearing pads."),
        ("pickup-approach","Approach with the stairs folded",f"The carriage enters between the engine pods and parking feet. The narrowest side clearance in the measured approach lane is {(m['aisle_width']-m['mover_width'])/2:.2f} m."),
        ("pickup","Power hall on the transporter",f"The lift rises {m['pickup_stroke']:.2f} m to meet the downward-facing pickup port. Another {m['carry_lift']:.2f} m lifts the four feet clear for the move."),
        ("lift-detail","Pickup and landing frame","The room is hidden here to show the lift under the landing frame. Lowering the frame restores the 1.85 m lateral docking height.")])
    body+=section("descent","Landing hardware",[
        ("engine-frame","Four matching Spark installations","An underside view shows four separate stock Spark meshes in their bare configuration, each mounted below its own tank and outside the transporter’s path."),
        ("spark-detail","One tank and engine mount",f"Each stock nozzle exit sits {m['nozzle_heights'][0]:.2f} m above the foot plane. The feet extend below the nozzles.")])
    body+=section("cargo","Launch envelope",[
        ("packed-hall","Proposed Sea Dragon shroud cutaway","The hall and descent frame ride together, with the stairs folded. The transporter and the other settlement modules are separate loads."),
        ("payload-fit","Same cargo, three fairings",f"Sea Dragon Heavy’s 7.70 m shroud leaves {m['radial_clearance']:.2f} m of minimum radial clearance around the power hall and its four landing shoes.")])
    css='''
:root{color-scheme:dark;font-family:-apple-system,BlinkMacSystemFont,"Inter",Arial,sans-serif;background:#172024;color:#eeeee3}
*{box-sizing:border-box}body{margin:0}main{max-width:1640px;padding:32px clamp(18px,4.2vw,70px) 65px;margin:auto}
header{display:flex;justify-content:space-between;align-items:center;gap:12px;border-bottom:1px solid #485451;padding-bottom:18px}
a{color:#d9bd86;text-underline-offset:4px}a:hover,a:focus-visible{color:#fff2d5}h1{font-size:clamp(35px,5vw,74px);line-height:1.04;letter-spacing:-.043em;font-weight:650;margin:42px 0 15px}
.intro{font-size:clamp(16px,1.35vw,22px);max-width:930px;color:#c3ceca;line-height:1.55;margin-bottom:25px}nav{display:flex;gap:10px 24px;flex-wrap:wrap;margin:27px 0 33px;font-size:16px}
.hero,.hero img{display:block;width:100%;height:auto}.hero{background:#292c2a}.grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:26px}
section{margin-top:57px;scroll-margin-top:15px}h2{font-size:clamp(26px,3vw,40px);margin:0 0 18px;font-weight:620;letter-spacing:-.03em}
figure{margin:0;border-top:1px solid #4b5856}figure img{display:block;width:100%;height:auto;max-height:490px;object-fit:contain;background:#252b2c}
h3{font-weight:600;line-height:1.3;font-size:22px;margin:12px 0 4px}figcaption p{max-width:650px;color:#becac5;line-height:1.47;margin:0 0 8px}footer{margin-top:49px;color:#becac5}
@media(max-width:750px){.grid{grid-template-columns:1fr}section{margin-top:35px}main{padding-top:18px}nav{gap:9px 16px}header{font-size:14px}}
'''
    has_yard=(out/"yard").is_dir()
    yard_link='<a href="#freight">Delivery and field assembly</a>' if has_yard else ""
    source_links=('<a href="yard/jamestown-expansion.blend">Editable outpost</a>'
                  '<a href="yard/jamestown-freight.blend">Editable freight lander</a>' if has_yard else
                  '<a href="Jamestown%20expansion.blend">Editable outpost</a>')
    html=f'''<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Jamestown expansion · Season 2 visual review</title><style>{css}</style></head><body><main>
<header><a href="../index.html">Season 2 fleet review</a>{source_links}</header>
<h1>Jamestown expansion</h1><p class="intro">The crew extends the original Jamestown from the left. One six-wheel rover sets the pressure sections, hoists the solar tower onto the control room and brings the power hall to its final berth.</p>
<a class="hero" href="jamestown.png"><img src="jamestown.png" width="2160" height="1080" alt="The original Jamestown, transfer passage, central tower and large power hall on the lunar surface"></a>
<nav><a href="#layout">Surface layout</a>{yard_link}<a href="#modules">Rooms and interfaces</a><a href="#move">Hall transporter</a><a href="#descent">Landing hardware</a><a href="#cargo">Launch envelope</a></nav>
{body}<footer>Dimensions are in KSP metres. In flight, the Season 1 habitat settled 0.067° from horizontal on all four landing shoes.</footer></main></body></html>'''
    (out/"index.html").write_text(html+"\n")
    if fleet_index and ((out.parent/"pathfinder-release"/"pathfinder.png").is_file() or (out.parent/"pathfinder-review.png").is_file()):
        write_index(out.parent)


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("directory",type=Path)
    p.add_argument("--publish-yard",type=Path,help="Documentation image directory")
    p.add_argument("--yard-only",action="store_true",help="Refresh the Jamestown page independently of the fleet index")
    args=p.parse_args()
    build(args.directory.resolve(),fleet_index=not args.yard_only)
    if args.publish_yard:
        publish_yard_views(args.directory.resolve(),args.publish_yard.resolve())
