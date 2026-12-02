"""Original Sea Dragon, Pathfinder, annex and joint-flight meshes in Blender coordinates."""

from math import cos, pi, sin, sqrt, tau
from shutil import copyfile

from models import (Surface, add_skin, bare_landing_frame, box_collider, cabin, cabin_hatch, collar, engines, finish_model, hull_collider,
                    node, point, rcs_fittings)
import season2_hardware as hw
from parts import ART as SEED, PARTS
from vendor import mu

H = sqrt(.5)


def rim(skin, z, r, paint, width=.06):
    skin.lathe([(z-width/2, r), (z+width/2, r)], paint, 40)


def tank(skin, root, p):
    lo, hi, r = -p.height / 2, p.height / 2, p.radius
    profile = [(lo, r*.98), (lo+.14, r), (hi-.14, r), (hi,r*.98)]
    base = "ivory" if p.id == hw.UPPER else "alloy"
    skin.lathe(profile, base, 40, stripe=lambda band,i: "steel" if band != 1 else base)
    hull_collider(root, profile)
    for z in (lo+.35, lo+.53, hi-.51, hi-.33):
        rim(skin,z,r+.012,"ink",.085)
    for z in (lo+p.height*.25, lo+p.height*.68):
        rim(skin,z,r+.018,"red",.15)
        rim(skin,z+.12,r+.021,"white",.045)
    for i in range(8):
        a = tau*i/8
        skin.beam(point(r+.025,a,lo+.20),point(r+.025,a,hi-.20),.032,"steel")
    # Alternating roll marks remain legible at ocean-launch camera distance.
    skin.lathe([(hi-.99,r+.016),(hi-.57,r+.016)],base,40,
               stripe=lambda band,i: "ink" if i//5%2 else "white")
    # External pressurisation trunk, inspection covers and painted waterline gauges.
    for a in (-1.35,1.68):
        skin.beam(point(r+.048,a,lo+.64),point(r+.048,a,hi-.63),.055,"alloy")
        for mark in range(7):
            h=lo+1.0+mark*(p.height-2.0)/6
            skin.box(point(r+.037,a+.22,h),(.028,.24 if mark%2==0 else .15,.055),"ink",a+.22)
    for h in (lo+.90,hi-1.12):
        skin.box(point(r+.025,-.78,h),(.055,.63,.46),"steel",-.78)
        skin.box(point(r+.056,-.78,h),(.014,.55,.38),"ivory",-.78)


def flight_engine(skin, root, p):
    lo, hi, r = -p.height / 2, p.height / 2, p.radius
    profile = [(hi-.35*p.height,r*.65),(hi-.15*p.height,r*.96),(hi,r)]
    if p.id == hw.SERVICE:
        profile = [(lo+.43,.73),(lo+.60,.94),(hi-.08,.87),(hi,.75)]
    skin.lathe(profile, "olive" if p.id == hw.SERVICE else "alloy", 40)
    rim(skin,hi-.08,r*.99,"ink",.07)
    hull_collider(root, profile)
    # The visible engines are Squad MODEL references. This manifold supplies the
    # named FX/thrust axes at their measured bell lips, separate from stock FX locators.
    for _, (x, at, y), (_, sy, _) in hw.ENGINE_VISUALS[p.id]:
        nozzle = {hw.BOOST_ENGINE:-1.970, hw.UPPER_ENGINE:-2.550,
                  hw.DECK:-.340, hw.SERVICE:-.760}[p.id]
        axis = at + sy * nozzle
        pivot = min(hi-.07, axis + .45*p.height)
        gimbal = node("famGimbal",(x,y,pivot),(H,-H,0,0))
        gimbal.children.append(node("famThrust",(0,pivot-axis,0)))
        root.children.append(gimbal)
    if p.id == hw.UPPER_ENGINE:
        shell = Surface()
        shell.lathe([(lo,r*.99),(profile[1][0],r*.99)],"ivory",40,
                    stripe=lambda band,i: "ink" if i//5%2 else "ivory", caps=False)
        add_skin(root,shell,"interstage")
    if p.id == hw.SERVICE:
        for sign in (-1,1):
            skin.box((sign*.886,0,.12),(.12,.59,.61),"alloy")
    if p.id == hw.DECK:
        # The LT-05's stationary mounting bracket seats against the outboard face.
        for spoke in range(4):
            azimuth = spoke*tau/4
            skin.box(point(1.20,azimuth,.22),(.20,.24,.70),"steel",azimuth)
            skin.beam(point(.94,azimuth,.14),point(1.26,azimuth,.08),.05,"alloy")


def annulus(skin, root, p):
    lo, hi, r = -p.height/2,p.height/2,p.radius
    machine = p.id == hw.BALLAST
    profile = [(lo,r*.96),(lo+p.height*.18,r),(hi-p.height*.16,r),(hi,r*.96)]
    skin.lathe(profile,"steel",40,stripe=lambda band,i: "warning" if p.id==hw.RING and band==1 else "steel")
    hull_collider(root,profile)
    if machine:
        for i in range(8):
            a = i*tau/8
            center = point(r+.09,a,0)
            skin.box(center,(.59,1.65,.48),"red",a)
            skin.box(point(r+.39,a,0),(.035,1.52,.14),"ivory",a)
            box_collider(root,"Float chamber",center,(.58,1.64,.47),rotation=(cos(a/2),0,0,sin(a/2)))


# Cowl dimensions are axial station, distance from centerline, height, half
# width, half height, lip rake and inboard extension. Both parts share a mating rib.
SHOULDER_JOIN = (.935, .689, .490, .460, 0., .235)
INTAKE_MOUTH = (-2.82, 1.055, .669, .405, .430, .069, 0.)


def intake_outline():
    # Normalized outboard distance and height, starting at the outer jamb.
    # A long shallow roof turns sharply at its outer corner. The floor curves
    # up to the inboard edge that is buried in the fuselage shoulder.
    curves = (
        ((1.,.04), (1.,-.30), (.91,-.64), (.72,-.83)),
        ((.72,-.83), (.53,-1.), (.20,-1.03), (-.03,-.99)),
        ((-.03,-.99), (-.47,-.96), (-.78,-.77), (-.90,-.54)),
        ((-.90,-.54), (-1.,-.29), (-.92,.17), (-.94,.55)),
        ((-.94,.55), (-.96,.79), (-1.02,.92), (-.82,.955)),
        ((-.82,.955), (-.41,1.074), (.36,1.056), (.79,.976)),
        ((.79,.976), (.93,.955), (.991,.914), (.999,.79)),
        ((.999,.79), (1.01,.58), (1.01,.30), (1.,.04)),
    )
    outline=[]
    for a,b,c,d in curves:
        for i in range(6):
            t=i/6
            outline.append(tuple((1-t)**3*a[k]+3*(1-t)**2*t*b[k]+3*(1-t)*t*t*c[k]+t**3*d[k] for k in (0,1)))
    return outline


def cowl_point(side, station, u, v, scale=1., setback=0.):
    z,cx,height,width,depth,rake,inboard=station
    span=width*u-inboard*max(-u,0.)**2
    return (side*(cx+scale*span), -(height+scale*depth*v), z+rake*(v-.70*u)-setback)


def shoulder_cowl(skin, side, stations, *, tiled_lip=False):
    from pathfinder_models import split_thermal_paint
    profile=intake_outline()
    ribs=[[cowl_point(side,station,u,v) for u,v in profile] for station in stations]
    def boundary(station):
        run=INTAKE_MOUTH[0]-station[0]
        return min(.02-.95*run,1.35-3.52*run)
    for k,(rear,fore) in enumerate(zip(ribs,ribs[1:])):
        back,front=boundary(stations[k]),boundary(stations[k+1])
        for i,(_,height) in enumerate(profile):
            j=(i+1)%len(profile)
            face=(rear[i],rear[j],fore[j],fore[i])
            if tiled_lip:
                # The black cheek starts below the forward opening and sweeps
                # down the outer panel. The rest of the nacelle is a white shell.
                values=(back-height,back-profile[j][1],front-profile[j][1],front-height)
                split_thermal_paint(skin,face if side>0 else face[::-1],values if side>0 else values[::-1])
            else:
                skin.face(face if side>0 else face[::-1],"white")
    return ribs


def shoulder_intake(skin, root, side):
    mouth=INTAKE_MOUTH
    z,cx,height=mouth[:3]
    # The two intake crowns stand above the cabin in the front elevation.
    stations=((-4.40,*SHOULDER_JOIN),(-4.12,.962,.689,.481,.458,0.,.255),
              (-3.81,.995,.688,.468,.452,.012,.180),(-3.42,1.024,.678,.445,.442,.030,.072),
              (-3.02,1.046,.670,.418,.432,.049,.015),mouth)
    shoulder_cowl(skin,side,stations,tiled_lip=True)
    tag="port" if side<0 else "starboard"
    profile=intake_outline()
    duct=Surface()
    rings=[(1.,0.,"white"),(.980,-.009,"white"),(.914,-.012,"alloy"),
           (.891,.012,"steel"),(.867,.068,"gasket"),(.827,.18,"gasket"),(.790,.39,"nozzle")]
    for (r0,z0,_),(r1,z1,finish) in zip(rings,rings[1:]):
        for i,(u,v) in enumerate(profile):
            U,V=profile[(i+1)%len(profile)]
            face=(cowl_point(side,mouth,u,v,r0,z0),cowl_point(side,mouth,U,V,r0,z0),
                  cowl_point(side,mouth,U,V,r1,z1),cowl_point(side,mouth,u,v,r1,z1))
            # The white leading edge follows the hood. Below the cheek it
            # meets the dark tile and the recess reads as one opening.
            edge="ink" if r1>=.958 and (V+v)*.5<.03 else finish
            duct.face(face if side>0 else face[::-1],edge)
    for i,(u,v) in enumerate(profile):
        U,V=profile[(i+1)%len(profile)]
        face=(cowl_point(side,mouth,u,v,.79,.39),cowl_point(side,mouth,U,V,.79,.39),(side*cx,-height,z-.43))
        duct.face(face if side>0 else face[::-1],"gasket")
    smooth_skin(duct.mesh)
    add_skin(root,duct,"Exterior "+tag+" intake duct")

    # In plan the centers project ahead of the lips as two points, with an
    # almost straight flank. The roll into the shoulder is confined to the base.
    center=Surface()
    nose_x=side*(cx+.018)
    nose_h=height+.008
    count=48
    profile=((-.38,.238),(-.22,.286),(-.125,.294),(-.068,.285),
             (-.015,.264),(.071,.207),(.159,.139),(.246,.066),(.309,.010))
    def ring_at(axial,radius):
        return [(nose_x+radius*cos(tau*i/count),-nose_h+radius*sin(tau*i/count),z+axial) for i in range(count)]
    previous=ring_at(*profile[0])
    for axial,radius in profile[1:]:
        ring=ring_at(axial,radius)
        for i in range(count):
            j=(i+1)%count
            center.face((previous[i],previous[j],ring[j],ring[i]),"nozzle")
        previous=ring
    for i in range(count):
        center.face((previous[i],previous[(i+1)%count],(nose_x,-nose_h,z+.318)),"nozzle")
    smooth_skin(center.mesh)
    add_skin(root,center,"Exterior "+tag+" intake centerbody")
    # KSP samples unobstructed flow in the outer annulus, alongside the body.
    root.children.append(node("intakePort" if side<0 else "intakeStarboard",
                              (side*(cx+.338),-height,z+.012),(H,H,0,0)))


def orbital_drive(skin, root, p):
    from pathfinder_models import STATIONS, contour, split_thermal_paint
    lo,hi=-p.height/2,p.height/2
    # The modular joint shares the body's exact forty-vertex ring. Through the
    # boat-tail the lower tiles enclose the LV-N plumbing up to its nozzle.
    _, join_w, join_h, join_y = STATIONS[0]
    stations = ((lo,.545,.435,.130),(-.40,.596,.492,.124),(-.20,.665,.549,.114),
                (.03,.755,.599,.080),(.25,.843,.632,.046),(.46,.891,.652,.028),
                (hi,join_w,join_h,join_y))
    count = 40
    rings, boundaries = [], []
    for z,w,h,cy in stations:
        ring=[]
        for i in range(count):
            x,y,_=contour((z,w,h,cy),tau*i/count)
            delta=abs(x)-.66
            if abs(delta)<.343 and y<.10 and z<.46:
                # The upper-shell scallop clears the shoulder nozzles, then
                # fades out completely before the fuselage mating plane.
                recess=max(0.,-.46+sqrt(.343**2-delta**2)-y)
                y+=recess*min(1.,(.46-z)/.64)
            ring.append((x,y,z))
        rings.append(ring)
        boundaries.append([(v[1]-cy)/h-.42 for v in ring])
    for k,(low,high) in enumerate(zip(rings,rings[1:])):
        for i in range(count):
            j=(i+1)%count
            split_thermal_paint(skin,(low[i],low[j],high[j],high[i]),
                                (boundaries[k][i],boundaries[k][j],boundaries[k+1][j],boundaries[k+1][i]))
    # This opening receives the actual, extended stock LV-N nozzle.
    for i in range(count):
        a,b=tau*i/count,tau*(i+1)/count
        hole=lambda t:(.377*cos(t),.145+.377*sin(t),lo+.013)
        skin.face((rings[0][(i+1)%count],rings[0][i],hole(a),hole(b)),"gasket")
    hull_collider(root,[(lo,.49),(-.05,.64),(hi,.914)],orient=lambda x,y,z:(x,y*.68,z))
    # Independent native gimbal and force transforms for both propulsion modes.
    gimbal=node("famGimbal",(0,.145,-.03-.924*.54),(H,-H,0,0))
    gimbal.children.append(node("orbitalThrust",(0,gimbal.transform.localPosition[2]+.970,0)))
    nozzle_trim=Surface()
    pivot_z=gimbal.transform.localPosition[2]
    def main_bell(x,y,z): return (x,pivot_z-z,y)
    for z,radius in ((-.961,.349),(-.917,.341),(-.866,.332)):
        nozzle_trim.lathe([(z-.009,radius),(z,radius+.010),(z+.012,radius-.002)],
                          "steel",48,orient=main_bell,caps=False)
    add_skin(gimbal,nozzle_trim,"Exterior orbital bell reinforcement")
    root.children.append(gimbal)
    for sign in (-1,1):
        # The high rear shoulder fairs down around the real stock jet.
        rings=shoulder_cowl(skin,sign,[(-.176,.765,.505,.512,.458,-.070,0.),
                                      (-.077,.819,.540,.519,.467,-.043,.055),
                                      (.15,.865,.620,.513,.468,-.018,.140),
                                      (.38,.905,.673,.505,.462,0.,.215),(hi,*SHOULDER_JOIN)])
        aft=rings[0]
        outline=intake_outline()
        for i,(u,v) in enumerate(outline):
            j=(i+1)%len(aft)
            def exhaust_lip(p):
                x,h=p
                radius=.312/(x*x+h*h)**.5
                return (sign*(.66+radius*x),-.46-radius*h,-.181)
            face=(aft[j],aft[i],exhaust_lip((u,v)),exhaust_lip(outline[j]))
            skin.face(face if sign>0 else face[::-1],"gasket")
        # A turbojet has a flame holder between its turbine and variable-area
        # nozzle. Recess it inside the stock Whiplash, where the forward skin
        # would otherwise be visible through the entire length of the duct.
        center=(sign*.66,-.46)
        skin.lathe([(-.140,.273),(-.124,.256),(-.091,.174),(-.028,.157),(.105,.110)],
                   "gasket",48,center,caps=False)
        skin.lathe([(.104,.111),(.115,.109)],"ink",40,center)
        for i in range(24):
            a=tau*i/24
            def petal(r,t,z): return (center[0]+r*cos(t),center[1]+r*sin(t),z)
            skin.face((petal(.252,a,-.128),petal(.248,a+.135,-.126),
                       petal(.201,a+.143,-.102),petal(.199,a+.044,-.100)),
                      "nozzle" if i%2 else "steel")
        pivot=.116+.15*.56
        gimbal=node("famJetGimbal",(sign*.66,-.46,pivot),(H,-H,0,0))
        gimbal.children.append(node("jetThrust",(0,pivot+.22,0)))
        root.children.append(gimbal)
        # The small dark recesses either side of the orbital bell are visible on the aft bulkhead.
        skin.lathe([(-.65,.085),(-.64,.102),(-.56,.082)],"steel",24,(sign*.403,.21),caps=False)


def annex(skin,root,p):
    profile=[(-.90,1.00),(-.72,1.25),(.63,1.25),(.82,1.12),(.90,.69)]
    skin.lathe(profile,"ivory",12,angle=pi/12,
               stripe=lambda band,i:"foil" if band in (0,3) else "gold" if i in (2,3,8,9) else "ivory")
    hull_collider(root,profile,12)
    for z in (-.64,.54): rim(skin,z,1.24,"steel",.08)
    for a in (pi/3,2*pi/3,pi,5*pi/3):
        for depth,size,paint in ((1.205,(.12,.45,.37),"ink"),(1.264,(.018,.36,.26),"glass")):
            skin.box(point(depth,a,.16),size,paint,a)
    from lander_access import BOARDING
    cabin_hatch(skin,root,1.216,-.10,BOARDING[p.id])
    skin.box((.52,-1.14,-.22),(.25,.18,.35),"gasket")
    skin.box((.52,-1.24,-.22),(.20,.035,.24),"warning")
    skin.box((.52,-1.265,-.22),(.105,.045,.048),"ink")
    for x in (-.70,.70):
        skin.beam((x,-1.01,-.59),(x,-1.01,.50),.028,"alloy")
    for sign in (-1,1):
        skin.box((sign*.45,0,.885),(.40,1.04,.060),"alloy")
    skin.lathe([(1.19,.10),(1.29,.11),(1.32,.080)],"copper",16,
               orient=lambda x,y,z:(-.53+x,-z,-.24+y))
    root.children.append(node("fuelCoupling",(-.53,-1.32,-.24)))
    # Lateral Clamp-O-Tron face. Blender +Y (Unity +Z) points along +X.
    skin.lathe([(1.16,.48),(1.36,.52),(1.43,.55),(1.48,.50)],"alloy",
               orient=lambda x,y,z:(z,x,y+.15))
    root.children.append(node("dockingNode",(1.48,0,.15),(H,0,0,-H)))
    rcs_fittings(skin,root,1.8,1.27)


def pathfinder_wing(skin,root,sections):
    """Build the elevon and aileron as the aft portion of the same wing ribs."""
    panels=[Surface(),Surface()]
    pivots=[node("elevon"),node("aileron")]
    root.children.extend(pivots)
    def rib(x):
        a,b=next((a,b) for a,b in zip(sections,sections[1:]) if b[0]-.00001<=x<=a[0]+.00001)
        t=(x-a[0])/(b[0]-a[0])
        lead,aft,h=(a[i]+t*(b[i]-a[i]) for i in (1,2,3))
        hinge=aft+.21*(lead-aft)
        fixed=((x,0,lead),(x,-.45*h,lead*.89+hinge*.11),(x,-h,(lead+hinge)/2),
               (x,-.33*h,hinge),(x,.25*h,hinge),(x,.68*h,lead*.63+hinge*.37),(x,.32*h,lead*.90+hinge*.10))
        blade=(fixed[3],(x,-.12*h,aft),(x,.11*h,aft),fixed[4])
        return fixed,blade
    for part,x in zip(pivots,(-.03,-1.69)):
        part.transform.localPosition=(x,0,rib(x)[1][0][2])
    cuts=sorted({*(s[0] for s in sections),-.03,-1.68,-1.69,-3.36},reverse=True)
    for start,end in zip(cuts,cuts[1:]):
        a,ap=rib(start);b,bp=rib(end)
        for i,finish in enumerate(("ink","ivory","ivory","steel","ink","ink","ink")):
            j=(i+1)%7
            skin.face((a[i],b[i],b[j],a[j]),finish)
        middle=(start+end)/2
        index=0 if -.03>middle>-1.68 else 1 if -1.69>middle>-3.36 else None
        panel=skin if index is None else panels[index]
        origin=(0,0,0) if index is None else pivots[index].transform.localPosition
        def local(v):return tuple(n-o for n,o in zip(v,origin))
        for i,finish in enumerate(("ivory","steel","ink","gasket")):
            j=(i+1)%4
            panel.face(tuple(local(v) for v in (ap[i],bp[i],bp[j],ap[j])),finish)
        for x,face in ((start,ap),(end,bp[::-1])):
            if x in (cuts[0],-.03,-1.68,-1.69,-3.36,cuts[-1]):
                panel.face(tuple(local(v) for v in face),"steel")
        for x,face in ((start,a),(end,b[::-1])):
            if x in (cuts[0],cuts[-1]):
                for i in range(1,len(face)-1):skin.face((face[0],face[i],face[i+1]),"steel")
    for i,(pivot,panel) in enumerate(zip(pivots,panels)):
        add_skin(pivot,panel,"Exterior control surface "+str(i+1))


def airfoil(skin,root,p):
    sections={
        hw.WING: ((.13,3.06,-1.98,.13),(-.68,1.17,-2.03,.095),(-2.65,-.87,-2.15,.060),(-3.4,-1.44,-2.23,.036)),
        hw.BIGWING: ((0,3.15,-2.47,.22),(-2.86,2.12,-2.43,.17),(-5.85,.29,-2.28,.105),(-8.3,-1.16,-2.12,.038)),
        hw.FIN: ((0,.57,-.66,.070),(-.79,.12,-.78,.050),(-1.38,-.36,-.87,.039),(-1.52,-.46,-.88,.029))
    }[p.id]
    if p.id==hw.WING:
        pathfinder_wing(skin,root,sections)
        collider=node("Wing collider")
        collider.collider=mu.MuColliderMesh(True)
        collider.collider.isTrigger=0;collider.collider.convex=1;collider.collider.mesh=skin.mesh
        root.children.append(collider)
        return
    def section(station):
        x,lead,back,h=station
        return ((x,0,lead),(x,-h*.45,lead*.89+back*.11),(x,-h,lead*.50+back*.50),
                (x,-h*.33,back),(x,h*.25,back),(x,h*.68,lead*.63+back*.37),(x,h*.32,lead*.90+back*.10))
    ribs=[section(s) for s in sections]
    for row,(a,b) in enumerate(zip(ribs,ribs[1:])):
        for j in range(7):
            k=(j+1)%7
            finish="ivory" if p.id==hw.BIGWING or j in (1,2) else "ink"
            if j==0 and p.id==hw.BIGWING: finish="alloy"
            if p.id==hw.FIN: finish="ink" if j in (0,3,6) or row==2 else "white"
            skin.face((a[j],b[j],b[k],a[k]),finish)
    for end in (0,-1):
        ring=ribs[end] if end==0 else ribs[end][::-1]
        for i in range(1,len(ring)-1):skin.face((ring[0],ring[i],ring[i+1]),"steel")
    pivot=node("elevon",(0,0,sections[0][2]));root.children.append(pivot)
    for i in range(2):
        if i and p.id!=hw.FIN:
            pivot=node("aileron",(0,0,sections[0][2]));root.children.append(pivot)
        flap=Surface()
        start,end=(.08,.50) if i==0 else (.52,.94)
        x0=sections[-1][0]*start;x1=sections[-1][0]*end
        b0=(sections[-1][2]-sections[0][2])*start;b1=(sections[-1][2]-sections[0][2])*end
        chord=.45 if p.id==hw.BIGWING else .25
        stable=((x0,-.025,b0),(x1,-.018,b1),(x1,-.015,b1-chord*.62),(x0,-.018,b0-chord))
        flap.face(stable,"ivory");flap.face([(x,.016,z) for x,y,z in stable[::-1]],"alloy")
        add_skin(pivot,flap,"Exterior control surface "+str(i+1))
    collider=node("Wing collider")
    collider.collider=mu.MuColliderMesh(True)
    collider.collider.isTrigger=0; collider.collider.convex=1; collider.collider.mesh=skin.mesh
    root.children.append(collider)


def reflected_wing(skin,root,kind):
    airfoil(skin,root,hw.CATALOG[kind])
    # A roll of 180 degrees would expose the black belly tiles and invert the
    # starboard camber. Reflect every actual mesh winding in its own local frame.
    seen=set()
    def mirror(mesh):
        if id(mesh) in seen: return
        seen.add(id(mesh))
        mesh.verts=[(-x,y,z) for x,y,z in mesh.verts]
        mesh.normals=[(-x,y,z) for x,y,z in mesh.normals]
        mesh.submeshes=[[(a,c,b) for a,b,c in face] for face in mesh.submeshes]
    def reflect(obj):
        x,y,z=obj.transform.localPosition;obj.transform.localPosition=(-x,y,z)
        if hasattr(obj,"shared_mesh"):mirror(obj.shared_mesh)
        if hasattr(obj,"collider") and hasattr(obj.collider,"mesh"):mirror(obj.collider.mesh)
        for child in obj.children:reflect(child)
    mirror(skin.mesh);reflect(root)


def wing_markings(skin, side):
    from pathfinder_models import GLYPHS
    knots=((0,3.20,-1.98,.13),(.68,1.17,-2.03,.095),(2.65,-.87,-2.15,.06),(3.4,-1.44,-2.23,.036))
    def panel(x,z):
        a,b=next((a,b) for a,b in zip(knots,knots[1:]) if a[0]<=abs(x)<=b[0])
        t=(abs(x)-a[0])/(b[0]-a[0])
        lead,back,h=(a[i]+(b[i]-a[i])*t for i in (1,2,3))
        f=(z-back)/((lead-back)*.5)
        return (x,-h*(.33+.67*f)-.002,z)
    left=-1.92 if side<0 else .56
    for word,z0,pitch in (("KSA",-1.06,.044),("PATHFINDER",-1.36,.020)):
        for c,char in enumerate(word):
            for row,mask in enumerate(GLYPHS[char]):
                for col in range(5):
                    if mask & (16>>col):
                        x=left+(6*c+col)*pitch; z=z0-row*pitch
                        skin.face((panel(x,z),panel(x,z-pitch),panel(x+pitch,z-pitch),panel(x+pitch,z)),"ink")


def spacecraft(skin,root,p):
    lo,hi=-p.height/2,p.height/2
    if p.id==hw.DESCENT:
        profile=[(lo,.73),(lo+.10,.90),(-.39,.91),(.31,.79),(.60,.65),(hi,.54)]
        paint="sage"
    elif p.id==hw.ORBITAL:
        profile=[(lo,.55),(-.65,.73),(-.31,.93),(.19,.91),(.53,.75),(.72,.47),(hi,.43)]
        paint="olive"
    else:
        profile=[(lo,.52),(lo+.13,.56),(-.40,.59),(.42,.59),(hi-.09,.50),(hi,.50)]
        paint="ivory"
    skin.lathe(profile,paint,32,stripe=lambda band,i:"steel" if band==0 else paint)
    hull_collider(root,profile)
    if p.id!=hw.ADAPTER:
        cabin_hatch(skin,root,.86 if p.id==hw.DESCENT else .91,-.04)
        rcs_fittings(skin,root,p.height,.89)
    if p.id==hw.DESCENT:
        rim(skin,lo+.065,.83,"nozzle",.10)
        for a in (pi*.33,pi*.75):
            pos=point(.795,a,.28);skin.box(pos,(.08,.35,.24),"gasket",a)
            skin.box(point(.837,a,.28),(.018,.26,.15),"glass",a)
    else:
        collar(skin,root,p)
        rim(skin,lo+.12,profile[1][1]+.012,"gold",.07)
    if p.id==hw.ADAPTER:
        for i in range(8):
            a=tau*i/8
            skin.beam(point(.586,a,-.40),point(.586,a,.40),.016,"alloy")
    if p.id==hw.ORBITAL:
        for a in (.42,2.42):
            at=point(.912,a,.045);skin.box(at,(.050,.40,.31),"steel",a)
            skin.box(point(.944,a,.045),(.021,.31,.22),"glass",a)
        for a in (pi/7,pi*5/7):
            skin.beam(point(.82,a,-.43),point(.91,a,.29),.027,"alloy")


def landing_radar(skin, root, p):
    h = p.height / 2
    skin.lathe([(-h,.084),(-h+.012,.146),(-.010,.155),(.025,.147),(.035,.139)], "alloy", 12,
               stripe=lambda band,sector: "gasket" if band == 1 else "alloy")
    skin.lathe([(.033,.130),(.041,.126)], "ink", 24)
    for i in range(3):
        angle = tau*i/3
        skin.box(point(.056,angle,.044),(.061,.069,.007),"gold",angle)
    for i in range(6):
        center = point(.136,tau*i/6,.033)
        skin.lathe([(.031,.009),(.038,.007)],"steel",6,center[:2])
    hull_collider(root,[(-h,.083),(-.013,.154),(.041,.129)],12)


def smooth_skin(mesh):
    # Share normals across gently curving loft panels while keeping cockpit
    # glazings, tile lips, fairing edges and the split mesh parts crisp.
    from collections import defaultdict
    from models import unit
    normals=defaultdict(set)
    keys=[tuple(round(c,6) for c in v) for v in mesh.verts]
    for key,n in zip(keys,mesh.normals): normals[key].add(n)
    original=mesh.normals
    mesh.normals=[]
    for key,n in zip(keys,original):
        peers=[v for v in normals[key] if sum(a*b for a,b in zip(v,n)) > .90]
        mesh.normals.append(unit(tuple(sum(axis) for axis in zip(*peers))))


def write_fixed_panel_state():
    # KSP looks through every attached child for an Animation, even on a fixed panel.
    # Its solar module always samples the selected clip. Give it a stationary, named
    # transform so it never picks up the animation of a leg or docking visitor.
    from models import animate_transform
    root = node("FAMFixedPanel")
    root.children.append(node("fixedPanelState"))
    clip = mu.MuClip()
    clip.name, clip.lbCenter, clip.lbSize, clip.wrapMode = "FAMFixedPanelState", (0, 0, 0), (0, 0, 0), 0
    animate_transform(clip, "fixedPanelState", "Position", "x", [(0,), (0,)], 1)
    root.animation = mu.MuAnimation()
    root.animation.clips, root.animation.clip, root.animation.autoPlay = [clip], "", 0
    model = mu.Mu(root.transform.name)
    model.obj, model.materials, model.textures = root, [], []
    folder = hw.SEASON / "Patches"
    folder.mkdir(parents=True, exist_ok=True)
    model.write(folder / "FixedPanelState.mu")


def write_models():
    from pathfinder_models import carrier, orbiter, payload
    write_fixed_panel_state()
    target=hw.ART/"parts"
    target.mkdir(parents=True,exist_ok=True)
    copyfile(SEED/"livery.png",target/"livery.png")
    for p in hw.CATALOG.values():
        if p.id in hw.AIRFRAMES|{hw.RIGHT_FIN}:
            # Native aircraft meshes, solids and pivots are baked together by --export-flight.
            if not (target/(p.id+".mu")).is_file():raise FileNotFoundError(target/(p.id+".mu"))
            continue
        skin,root=Surface(),node(p.id)
        if p.id == hw.RESCUE_FRAME: bare_landing_frame(skin,root,PARTS["famLSAMDrive"])
        elif p.id == hw.RESCUE_CAB: cabin(skin,root,PARTS["famLSAMCab"],stock_solar=True)
        elif p.id in (hw.BOOST,hw.UPPER): tank(skin,root,p)
        elif p.id==hw.DRIVE: orbital_drive(skin,root,p)
        elif p.thrust: flight_engine(skin,root,p)
        elif p.id==hw.HAB: annex(skin,root,p)
        elif p.id==hw.RADAR: landing_radar(skin,root,p)
        elif p.id==hw.CARRIER: carrier(skin,root)
        elif p.id==hw.PLANE: orbiter(skin,root)
        elif p.id in (hw.RAIL,hw.RELAY,hw.DEPOT,hw.STATION,hw.BOOM): payload(skin,root,p)
        elif p.id in (hw.WING,hw.BIGWING,hw.FIN): airfoil(skin,root,p)
        elif p.id in (hw.RIGHT_WING,hw.RIGHT_MAINPLANE):
            reflected_wing(skin,root,hw.WING if p.id==hw.RIGHT_WING else hw.BIGWING)
        elif p.id in (hw.DESCENT,hw.ORBITAL,hw.ADAPTER): spacecraft(skin,root,p)
        elif p.id==hw.RELEASE:
            for sign in (-1,1):
                for along in (-1,1):
                    lower=(sign*.34,along*.55,-.47)
                    upper=(sign*.25,along*.33,.48)
                    skin.beam(lower,upper,.060,"alloy")
                    skin.beam((sign*.34,-along*.45,-.46),upper,.031,"steel")
                for at,span in ((-.496,1.25),(.496,.85)):
                    skin.box((sign*(.34 if at<0 else .25),0,at),(.15,span,.058),"gasket")
                    box_collider(root,"Saddle rail",(sign*(.34 if at<0 else .25),0,at),(.15,span,.058))
                skin.box((sign*.25,0,.445),(.105,.28,.075),"warning")
            skin.beam((-.34,0,-.44),(.34,0,-.44),.055,"alloy")
        else: annulus(skin,root,p)
        if p.id in (hw.WING,hw.RIGHT_WING): wing_markings(skin,-1 if p.id==hw.WING else 1)
        if p.id in (hw.PLANE,hw.CARRIER,hw.DRIVE,hw.BOOST,hw.UPPER):
            smooth_skin(skin.mesh)
        finish_model(root,skin).write(target/(p.id+".mu"))
