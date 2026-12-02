"""The Jamestown Expansion, a scored film made from KSP flight captures."""
import math
import subprocess
import tempfile
import wave
from array import array
from dataclasses import replace
from pathlib import Path

from crew import ED, MOLLY
from scenarios import KERBIN, SHACKLETON_DAYLIGHT, Orbit, Start
from season2_fleet import pathfinder
from season2_hardware import DEPOT
from season2_scenarios import orbital_demo, outpost_site, scenarios

CHAPTERS = (
    ("after-jamestown","Jamestown, one season later","The Jamestown Expansion"),
    ("sea-dragon-ocean","Sea Dragon","A power annex leaves Kerbin by sea."),
    ("annex-on-station","The new annex","A power annex joins the outpost at Shackleton."),
    ("power-hall-landing","Sea Dragon Heavy","Four Sparks bring the Power Hall down to the construction yard."),
    ("works-berth","The first pressure berth","The rover and lifting jib seat a corridor in the original habitat."),
    ("yard-assembly-computer","Yard Control","Read the work order and trim the hook with the control room suspended."),
    ("yard-haul","Carrying the next room","With the ballast extended, the tractor brings the control room to its berth."),
    ("commissioned-outpost","Jamestown expands","Seven docked berths bring the new rooms onto the outpost."),
    ("carrier-flight","Pathfinder","A jet carrier lifts the orbiter into its launch corridor."),
    ("air-release","Carrier separation","The crew waits for clearance before lighting the shoulder engines."),
    ("jet-ascent","Air-breathing ascent","Two shoulder engines draw air over Kerbin."),
    ("nuclear-ascent","Orbital ignition","Above Kerbin, the centerline NERVA takes over."),
    ("sea-dragon-17-escort","Sea Dragon 17 escort","Pathfinder keeps station beside the uncrewed freighter over the Mun."),
    ("runway-return","Runway return","Both pilots return to KSC after the Mun escort."),
    ("orbital-depot","Pathfinder cargo bay","Optional orbital service demonstration with a refueling depot."),
    ("joint-approach","Apollo–Soyuz","Two crews meet above Kerbin."),
    ("radar-final","Manual lunar approach","The LR-2 shows drift and braking height as the pilot descends."),
    ("lsam-on-surface","Rescue ferry down","Four landing pads carry the LSAM beside the annex."),
    ("blackout-breaker","The blackout","An EVA repair brings the annex back online."),
    ("shackleton-return","Home at Shackleton","Both rescuers take shelter in the annex Sea Dragon delivered."),
)


def shots(configs):
    from render_scenarios import Shot
    sea,works,plane,joint,rescue=scenarios(configs)
    from expansion_fleet import power_hall, yard_hoist, yard_piece, yard_transporter
    from expansion_parts import JUNCTION, PASSAGE
    facility,intact_annex=outpost_site(configs)
    ferry,landing,outpost=rescue.flights
    # The mission craft supplies the reference assembly. The camera loads its flown checkpoint.
    air=plane.flights[0]
    orbit=Orbit(697000,5,0,1.36,body=KERBIN)
    demo=orbital_demo(configs,DEPOT)
    joint_close=tuple(replace(start,location=replace(start.location,anomaly=.78+i*20/700000))
                      for i,start in enumerate(joint.flights))
    from season2_scenarios import YARD_EPOCH, yard_position
    from yard_site import HALL_PAD, MUN_SOLAR_DAY
    hall_site=replace(yard_position((HALL_PAD.east,HALL_PAD.north),0,1.85),altitude=HALL_PAD.ground_asl,ground_grade=HALL_PAD.grade)
    loaded_jib = tuple(Start(craft,hall_site) for craft in
                       (yard_transporter(configs),yard_hoist(configs),yard_piece(configs,JUNCTION)))
    return (
        Shot("after-jamestown","Jamestown", (facility,),18,"lights",heading=-25,elevation=6,epoch=SHACKLETON_DAYLIGHT),
        Shot("sea-dragon-ocean","Sea Dragon offshore",sea.flights[:1],66,"launch",heading=-23,elevation=7),
        Shot("annex-on-station","Shackleton power annex",(intact_annex,facility),9,heading=20,elevation=6,epoch=SHACKLETON_DAYLIGHT),
        Shot("power-hall-landing","The Sea Dragon Heavy power hall",
             (Start(power_hall(configs),works.flights[0].location),),14,"hall-descent",
             heading=22,elevation=-8,checkpoint="construction-hall-final"),
        Shot("works-berth","The corridor meets the original habitat",(facility,Start(yard_piece(configs,PASSAGE),hall_site)),
             12,"works-berth",elevation=35,epoch=SHACKLETON_DAYLIGHT,checkpoint="yard-berth-passage"),
        Shot("yard-assembly-computer","Adjusting the loaded jib from Yard Control",loaded_jib,
             15,"yard-console",heading=35,elevation=13,epoch=YARD_EPOCH+MUN_SOLAR_DAY,
             checkpoint="all-wheels-planted",frames=200),
        Shot("yard-haul","The tractor hauls the control room",loaded_jib,13,"yard-haul",
             heading=-20,elevation=12,epoch=YARD_EPOCH+MUN_SOLAR_DAY,checkpoint="console-loaded-drive"),
        Shot("commissioned-outpost","The assembled Jamestown wing",(outpost,),34,"commissioned-outpost",
             elevation=18,epoch=SHACKLETON_DAYLIGHT,checkpoint="blackout-completed"),
        Shot("carrier-flight","Carrier flight",(air,),80,"airborne",heading=28,elevation=5,checkpoint="pf-carrier-climb"),
        Shot("air-release","Orbiter release",(air,),86,"release-pylon",heading=-25,elevation=9,checkpoint="pf-pre-release"),
        Shot("jet-ascent","Pathfinder on its shoulder engines",(Start(pathfinder(configs),air.location,(ED,MOLLY)),),
             46,"jet-burn",heading=156,elevation=10,checkpoint="pf-airbreathing"),
        Shot("nuclear-ascent","Centerline orbital engine",(Start(pathfinder(configs),orbit,(ED,MOLLY)),),
             44,"nuclear-burn",heading=148,elevation=11,checkpoint="pf-vacuum-burn"),
        Shot("sea-dragon-17-escort","Pathfinder and Sea Dragon 17 over the Mun",
             (Start(pathfinder(configs),orbit,(ED,MOLLY)),plane.flights[1]),
             22,"escort","Sea Dragon 17",checkpoint="pf-mun-sunward-formation"),
        Shot("runway-return","Pathfinder at KSC",(Start(pathfinder(configs),air.location,(ED,MOLLY)),),
             42,"runway-recovery",heading=25,elevation=7,checkpoint="pf-runway-landing"),
        Shot("orbital-depot","Optional depot flight",(demo,),47,"deploy-depot",heading=36,elevation=50),
        Shot("joint-approach","Apollo–Soyuz",joint_close,19,"soft-dock",joint.flights[1].craft.title,heading=-14,elevation=35),
        Shot("radar-final","LSAM manual radar approach",rescue.flights,20,"radar-display",heading=18,elevation=72,
             epoch=SHACKLETON_DAYLIGHT,checkpoint="lsam-radar-final"),
        Shot("lsam-on-surface","Rescue LSAM at Shackleton",rescue.flights,9,"landed-ferry",heading=-22,elevation=9,
             epoch=SHACKLETON_DAYLIGHT,checkpoint="lsam-touchdown"),
        Shot("blackout-breaker","Reset the exterior breaker",(landing,outpost),8,"repair",
             heading=7,elevation=7,checkpoint="blackout-at-breaker"),
        Shot("shackleton-return","Shackleton rescue",(landing,outpost,ferry),79,"settlement",heading=19,elevation=14,
             epoch=SHACKLETON_DAYLIGHT,checkpoint="blackout-completed"),
    )


def score(path,duration,chapters,indices,roots=(38,38,41,43,43,43,46,41,38,43,46,48,46,43,43,41,41,38,41,38)):
    rate=24000
    wav=wave.open(str(path),"wb")
    with wav:
        wav.setparams((2,2,rate,0,"NONE","not compressed"))
        for start in range(0,round(rate*duration),rate):
            frames=array("h")
            for n in range(start,min(start+rate,round(rate*duration))):
                t=n/rate
                ch=sum(t>=v for v in chapters[1:])
                chord=max(0,t-chapters[ch]); root=440*2**((roots[indices[ch]]-69)/12)
                fade=min(1,t/2.5,max(0,(duration-t)/3))
                attack=.22+.78*min(1,chord/1.4)
                pulse=(.5+.5*math.cos(t*math.pi))**6*math.exp(-.06*chord)
                left=right=0
                for interval,amp,stereo in ((1,.13,.0006),(1.5,.065,.0011),(2,.035,.0009),(2.3784,.025,.0012)):
                    a=math.tau*root*interval*t
                    left+=amp*math.sin(a)*(1+.14*math.sin(t*.9))
                    right+=amp*math.sin(a*(1+stereo))*(1+.14*math.sin(t*.93))
                beat=.073*math.sin(math.tau*root*.5*t)*pulse
                # A three-note call repeats across the flights and resolves at the base.
                note=(0,7,12,7)[int(t/1.8)%4]; arp=math.exp(-3.5*(t%1.8))
                melody=.043*math.sin(math.tau*root*2**(1+note/12)*t)*arp
                frames.extend((round(32767*fade*(attack*left+beat+melody)),
                               round(32767*fade*(attack*right+beat+melody))))
            wav.writeframes(frames.tobytes())


def artwork(path,index):
    from PIL import Image,ImageDraw
    from season2_gallery import font
    w,h=1920,1080
    image=Image.new("RGBA",(w,h))
    d=ImageDraw.Draw(image)
    for y in range(800,1039):
        d.line((0,y,w,y),fill=(8,16,23,int(155*((y-800)/239)**1.4)))
    if index==0:
        for x in range(1070):
            d.line((x,0,x,h),fill=(9,18,26,int(210*(1-x/1070)**.8)))
    d.rectangle((0,0,w,51),fill=(6,12,17,255));d.rectangle((0,1028,w,h),fill=(6,12,17,255))
    gold=(247,200,128); ivory=(247,244,231)
    if index==0:
        d.line((96,315,164,315),fill=gold,width=4); d.text((187,294),"SEASON 2",font=font(34),fill=gold)
        d.text((89,357),"FOR ALL",font=font(105,True),fill=ivory)
        d.text((89,462),"KERBALKIND",font=font(105,True),fill=ivory)
        d.text((96,622),"The Jamestown Expansion",font=font(48),fill=ivory)
        d.text((97,700),"A KERBAL SPACE PROGRAM CAMPAIGN",font=font(25),fill=gold)
        d.text((97,937),"Previously  /  Season 1 established Jamestown on the Mun.",font=font(29),fill=ivory)
    else:
        ident,name,caption=CHAPTERS[index]
        x=89
        d.line((x,851,x+55,851),fill=gold,width=3)
        d.text((x+73,831),"FOR ALL KERBALKIND    /    SEASON 2",font=font(24),fill=gold)
        d.text((x-4,872),name,font=font(57,True),fill=ivory)
        d.text((x,949),caption,font=font(27),fill=ivory)
        if index==len(CHAPTERS)-1:
            d.text((1828,971),"KSP 1.12.5     /     START GAME  ›  SCENARIOS",font=font(22),fill=gold,anchor="rs")
    image.save(path)


def edit(output,ffmpeg,chosen,fps):
    from PIL import Image
    def run(*args):
        subprocess.run([ffmpeg,"-nostdin","-v","error","-y",*args],check=True)
    stills=output/"stills";stills.mkdir(exist_ok=True)
    starts=[]; indices=[]; length=0
    with tempfile.TemporaryDirectory(dir=output) as work:
        tmp=Path(work); track=[]
        for ident,(node,directory) in chosen.items():
            idx=next(i for i,c in enumerate(CHAPTERS) if c[0]==ident)
            count=int(node.values("frames")[0]); folder=directory/"frames"/ident
            if any(not (folder/f"{i:04d}.png").is_file() for i in range(count)):
                raise ValueError("Incomplete film frames in "+ident)
            starts.append(length)
            indices.append(idx)
            length+=count/fps
            card=tmp/(ident+".png");artwork(card,idx)
            still=folder/f"{int(count*.72):04d}.png"
            with Image.open(still) as im: im.convert("RGB").save(stills/(ident+".jpg"),quality=94,subsampling=0)
            dest=tmp/(ident+".mp4")
            # KSP writes zero alpha on opaque terrain rendered by its far camera.
            exposure="contrast=1.06:saturation=1.02:gamma=1.65" if ident=="commissioned-outpost" else "contrast=1.035:saturation=1.07"
            grade=f"format=rgb24,scale=1920:1080:force_original_aspect_ratio=decrease,pad=1920:1080:(ow-iw)/2:(oh-ih)/2,setsar=1,eq={exposure}"
            filters=f"[0:v]{grade}[scene];[scene][1:v]overlay=shortest=1,fade=in:st=0:d=.18,fade=out:st={count/fps-.23:.2f}:d=.22,format=yuv420p"
            filters=filters.replace("d=.18","d=0.18").replace("d=.22","d=0.22")
            run("-framerate",str(fps),"-i",folder/"%04d.png","-loop","1","-framerate",str(fps),"-i",card,
                "-filter_complex",filters,"-frames:v",str(count),"-c:v","libx264","-preset","fast","-crf","19",
                "-maxrate","8000k","-bufsize","16000k",dest)
            track.append("file '"+dest.name+"'")
        playlist=tmp/"edit.txt"; playlist.write_text("\n".join(track)+"\n")
        music=tmp/"score.wav";score(music,length,starts,indices)
        complete=all(ident in chosen for ident,_,_ in CHAPTERS)
        name="season-2-in-ksp" if complete else "season-2-"+(next(iter(chosen)) if len(chosen)==1 else "excerpt")
        movie=output/(name+".mp4")
        run("-f","concat","-safe","0","-i",playlist,"-i",music,"-map","0:v:0","-map","1:a:0",
            "-c:v","copy","-c:a","aac","-b:a","160k","-shortest","-movflags","+faststart",
            "-metadata","title=For All Kerbalkind — Season 2: The Jamestown Expansion",
            "-metadata","comment=Recorded in Kerbal Space Program 1.12.5. Original score.",movie)
        run("-ss","1.8","-i",movie,"-frames:v","1","-q:v","2",output/(name+".jpg"))
    print(movie)
