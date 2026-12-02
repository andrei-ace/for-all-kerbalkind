"""Publish the fleet plate, animated introduction and KSP menu banners from the reviewed meshes."""
import argparse
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw, ImageFont, ImageOps
from parts import ROOT
from season2_scenarios import TITLES

INK, PAPER, GOLD, SOFT = (15,26,37),(239,237,223),(236,188,111),(162,183,191)
PLATES = (("sea-dragon-closed","Sea Dragon","Ocean launch and polar delivery"),
          ("annex-review","Jamestown annex","Uncrewed landing deck and power shelter"),
          ("air-launch-review","Pathfinder carrier","Runway takeoff and dorsal air launch"),
          ("pathfinder-exhaust","Pathfinder","Two shoulder jets and a centerline NERVA"),
          ("joint-flight-review","Apollo–Soyuz","Two crews and a docking adapter"))


def font(size, title=False):
    family = Path("/System/Library/Fonts/Supplemental/DIN Alternate Bold.ttf" if title else
                  "/System/Library/Fonts/Avenir Next.ttc")
    return ImageFont.truetype(str(family) if family.exists() else
                              "DejaVuSans-Bold.ttf" if title else "DejaVuSans.ttf",size)


def radar_icon():
    icon=Image.new("RGBA",(152,152))
    pen=ImageDraw.Draw(icon)
    pen.rounded_rectangle((5,5,146,146),radius=17,fill=(40,44,43),outline=(149,153,145),width=5)
    pen.ellipse((21,21,131,131),fill=(26,44,36),outline=(158,191,148),width=5)
    pen.ellipse((48,48,104,104),outline=(90,131,103),width=3)
    pen.line(((29,77),(123,77)),fill=(84,123,92),width=3)
    pen.line(((77,122),(77,30)),fill=(84,123,92),width=3)
    pen.line(((76,78),(110,43)),fill=(168,225,166),width=7)
    pen.polygon(((49,78),(58,88),(49,98),(40,88)),fill=(239,194,108))
    p=ROOT/"GameData/FAMSeasons/Season2/UI/LandingRadar.png";p.parent.mkdir(parents=True,exist_ok=True)
    icon.resize((38,38),Image.Resampling.LANCZOS).save(p)


def subject(path):
    image=Image.open(path).convert("RGB")
    patch=Image.new("RGB",image.size,image.getpixel((0,0)))
    if path.stem in ("air-launch-review","s2-air-launch-review"):
        # The mounted review uses a sky gradient. Sample its empty left margin at each height.
        strip=image.crop((4,0,20,image.height)).resize((1,image.height),Image.Resampling.BOX)
        patch=strip.resize(image.size,Image.Resampling.NEAREST)
    mask=ImageChops.difference(image,patch).convert("L").point(lambda p:255 if p>7 else 0)
    # Flood-fill from the backdrop, retaining similarly shaded surfaces within the silhouette.
    ImageDraw.floodfill(mask,(0,0),128)
    mask=mask.point(lambda p:0 if p==128 else 255)
    image.putalpha(mask)
    return image.crop(mask.getbbox())


def place(image, hull, box):
    x,y,w,h=box
    hull=ImageOps.contain(hull,(w,h),Image.Resampling.LANCZOS)
    image.paste(hull,(int(x+(w-hull.width)/2),int(y+(h-hull.height)/2)),hull)


EXPANSION_VIEWS = {"jamestown": "outpost", "layout": "layout", "pickup": "lift",
                   "engine-frame": "frame", "boarding": "stairs", "packed-hall": "packed",
                   "payload-fit": "fit", "port-faces": "ports"}


def publish(renders, expansion):
    radar_icon()
    docs=ROOT/"docs"
    gallery=docs/"models"
    extra=("rescue-lsam-boarding","annex-boarding","annex-ksp-repair","jamestown-raised-stairs","jamestown-service-hatch",
           "sea-dragon-underside","sea-dragon-17-closed","carrier-review","air-launch-ksp-nose-gear",
           "air-launch-ksp-main-gear","air-launch-ksp-runway","air-launch-ksp-flight","pathfinder-profile","pathfinder-plan","pathfinder-nozzles",
           "pathfinder-cargo","pathfinder-bay-travel","pathfinder-fuel-depot-payload","pathfinder-station-builder-payload",
           "pathfinder-ksp-jets","pathfinder-ksp-nerva","pathfinder-ksp-bay","pathfinder-ksp-landing","pathfinder-escort",
           "apollo-review","soyuz-review","soyuz-stowed","pathfinder-relay","annex-roof","rescue-lsam-roof",
           "rescue-lsam-review","rescue-lsam-underside","rescue-lsam-stowed",
           "rescue-lsam-landed","lr-2-review","sea-dragon-heavy-closed","mobile-works-review","transporter-review")
    if renders:
        for file in [*(name for name,_,_ in PLATES),*extra]:
            if not (renders/(file+".png")).is_file() and ("-ksp-" in file or file in ("rescue-lsam-landed","pathfinder-escort")):
                if not (gallery/("s2-"+file+".jpg")).is_file():
                    raise FileNotFoundError(file)
                continue
            with Image.open(renders/(file+".png")) as im:
                im.convert("RGB").save(gallery/("s2-"+file+".jpg"),quality=94,subsampling=0,optimize=True)
        if (renders/"lr-2-instrument.png").is_file():
            with Image.open(renders/"lr-2-instrument.png") as instrument:
                instrument.convert("RGB").save(gallery/"s2-lsam-radar.jpg",quality=94,subsampling=0,optimize=True)
        elif not (gallery/"s2-lsam-radar.jpg").is_file():
            raise FileNotFoundError("The LR-2 instrument needs its in-game descent capture")
    for stem, name in EXPANSION_VIEWS.items():
        with Image.open(expansion/(stem+".png")) as photo:
            photo.convert("RGB").save(gallery/("s2-expansion-"+name+".jpg"),quality=94,subsampling=0,optimize=True)
    def fleet_image(stem):
        return renders/(stem+".png") if renders else gallery/("s2-"+stem+".jpg")
    plate=Image.new("RGB",(1680,1380),INK)
    d=ImageDraw.Draw(plate)
    d.text((60,35),"FOR ALL KERBALKIND     /     SEASON 2",font=font(20),fill=GOLD)
    d.text((57,70),"The Jamestown expansion fleet",font=font(62,True),fill=PAPER)
    bounds=((65,178,268,630),(405,189,510,248),(1000,180,590,260),(414,551,505,250),(1010,542,574,257))
    for (file,name,role),(x,y,w,h) in zip(PLATES,bounds):
        place(plate,subject(fleet_image(file)),(x,y,w,h))
        d.line((x,y+h+18,x+w,y+h+18),fill=(69,87,94),width=1)
        d.text((x,y+h+26),name,font=font(34,True),fill=PAPER)
        d.text((x,y+h+68),role,font=font(18),fill=SOFT)
    outpost=Image.open(expansion/"jamestown.png").convert("RGB")
    plate.paste(ImageOps.fit(outpost,(1015,419),Image.Resampling.LANCZOS,centering=(.5,.57)),(60,913))
    d.text((1125,988),"Jamestown works",font=font(43,True),fill=PAPER)
    d.multiline_text((1127,1065),"The transfer passage connects\nthe original habitat to a solar crown,\nresearch lab and 5.70 m power hall.",font=font(24),fill=SOFT,spacing=11)
    plate.save(docs/"season-2-fleet.png",optimize=True)
    publish_chapters(fleet_image,outpost)


def publish_chapters(fleet_image,outpost):
    docs=ROOT/"docs"
    chapters=(("sea-dragon-closed","Sea Dragon","Send Jamestown its first expansion."),
              ("expansion-outpost","Jamestown Expansion","Dock the power hall and\nopen the research laboratory."),
              ("air-launch-review","Pathfinder","Escort Sea Dragon 17 to the Mun."),
              ("joint-flight-review","Apollo–Soyuz","Open a passage between two programs."),
              ("annex-review","Jamestown Blackout","Reach the annex before the night shift."))
    frames=[]
    for i,(file,title,sub) in enumerate(chapters):
        lunar = file=="expansion-outpost"
        hull = outpost if lunar else subject(fleet_image(file))
        for j in range(18):
            im=Image.new("RGB",(832,400),INK)
            draw=ImageDraw.Draw(im)
            draw.text((34,40),"FOR ALL KERBALKIND",font=font(18),fill=SOFT)
            draw.line((35,97,91,97),fill=GOLD,width=3)
            draw.text((104,83),"SEASON 2",font=font(19),fill=GOLD)
            title_size=min(43, int(43*352/draw.textlength(title,font=font(43,True))))
            draw.text((32,132),title,font=font(title_size,True),fill=PAPER)
            lines=sub.replace(" Bring","\nBring").replace(" two programs","\ntwo programs").replace(" night shift","\nnight shift")
            draw.multiline_text((34,210),lines,font=font(21),fill=SOFT,spacing=4)
            draw.text((34,342),"KERBAL SPACE PROGRAM    /    MISSION "+str(i+1),font=font(13),fill=GOLD)
            if lunar:
                picture=ImageOps.fit(hull,(430+int(j*.8),400+int(j*.45)),Image.Resampling.LANCZOS,centering=(.55,.56))
                im.paste(picture,(403-int(j*.4),-int(j*.22)))
            else:
                place(im,hull,(410-j*.4,36-j*.22,388+int(j*.8),321+int(j*.45)))
            if j in (0,1) and frames: im=Image.blend(frames[-1],im,.45 if j==0 else .75)
            frames.append(im)
        banner=Image.new("RGB",(322,120),INK); bd=ImageDraw.Draw(banner)
        if lunar:
            banner.paste(ImageOps.fit(hull,(150,120),Image.Resampling.LANCZOS),(172,0))
        else:
            place(banner,hull,(155,6,162,107))
        bd.text((11,25),"SEASON 2",font=font(12),fill=GOLD)
        bd.multiline_text((10,49),title.replace("Jamestown ","Jamestown\n"),font=font(20,True),fill=PAPER,spacing=2)
        banner.save(ROOT/"saves/scenarios/banners"/(TITLES[i]+".png"))
    frames[0].save(docs/"season-2-scenarios.gif",save_all=True,append_images=frames[1:],duration=125,loop=0,optimize=True)


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--renders",type=Path,help="Fresh original-fleet render directory. Omit to use the published fleet stills.")
    p.add_argument("--expansion",type=Path,required=True,help="Reviewed expansion assembly render directory")
    args=p.parse_args()
    publish(args.renders,args.expansion)
