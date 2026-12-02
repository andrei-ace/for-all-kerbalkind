"""Orbiter hold, flight deck, carrier empennage and the deployable flight article."""
from math import acos, atan2, cos, hypot, pi, sin, sqrt, tau
from typing import NamedTuple
from models import Surface, add_skin, animate_transform, box_collider, collar, hull_collider, node, unit
from vendor import mu
import season2_hardware as hw

BAY_AFT,BAY_FORE=-2.45,.86
CREW_HATCH_FORE, CREW_HATCH_HEIGHT = 2.82, -.014
# Keep a ring at the fitted airframe's 3.30 m longitudinal stretch break.
STATIONS=((-4.40,.914,.658,.018),(-3.76,.99,.70,0),(BAY_AFT,1.05,.74,0),(BAY_FORE,1.05,.74,0),
          (1.72,1.02,.750,-.035),(2.23,.94,.745,-.095),(2.76,.83,.705,-.095),
          (3.08,.75,.575,-.008),(3.30,.695,.518,.025),(3.42,.665,.487,.043),(3.78,.553,.413,.079),
          (4.02,.443,.357,.103),(4.20,.338,.288,.116),(4.31,.228,.201,.128),
          (4.37,.132,.122,.136),(4.40,.035,.038,.143))

GLYPHS={"O":(14,17,17,17,14),"V":(17,17,10,10,4),"-":(0,0,14,0,0),"2":(30,1,14,16,31),
        "0":(14,19,21,25,14),"1":(4,12,4,4,14),"K":(17,18,28,18,17),"S":(15,16,14,1,30),"C":(15,16,16,16,15)}
GLYPHS.update(A=(14,17,31,17,17), P=(30,17,30,16,16), T=(31,4,4,4,4), H=(17,17,31,17,17),
              F=(31,16,30,16,16), I=(14,4,4,4,14), N=(17,25,21,19,17), D=(30,17,17,17,30),
              E=(31,16,30,16,31), R=(30,17,30,18,17))


def stencil(skin,word,stations,side,front,spacing):
    # Viewed from outside, the word runs aft on the port side and forward on
    # starboard. Keep the same painted footprint and outward-facing triangles.
    start = front - side * (len(word)*6 - 1) * spacing
    for ci,char in enumerate(word):
        for row,mask in enumerate(GLYPHS[char]):
            for col in range(5):
                if not mask & (1<<(4-col)): continue
                z=start+(ci*6+col)*spacing*side
                y=-.24+row*spacing
                def surface(z,y):
                    a,b=next((a,b) for a,b in zip(stations,stations[1:]) if a[0]<=z<=b[0])
                    f=(z-a[0])/(b[0]-a[0]);rx,ry,c=(a[i]+f*(b[i]-a[i]) for i in (1,2,3))
                    return (side*(rx*(max(0,1-((y-c)/ry)**2)**.5)+.007),y,z)
                end=z+.89*spacing*side
                skin.face(tuple(surface(x,v) for x,v in ((z,y),(z,y+.89*spacing),
                          (end,y+.89*spacing),(end,y))),"ink")


def contour(station,angle):
    z,rx,ry,centre=station
    return (rx*cos(angle),centre+ry*sin(angle),z)



def section_power(z):
    curve=((-4.40,2.0),(-3.76,3.0),(BAY_AFT,3.6),(1.72,3.6),(2.81,3.0),(3.79,2.3),(4.40,2.0))
    a,b=next((a,b) for a,b in zip(curve,curve[1:]) if a[0]-.000001<=z<=b[0]+.000001)
    return a[1]+(b[1]-a[1])*(z-a[0])/(b[0]-a[0])


def squared_contour(station,angle):
    z,rx,ry,c=station
    exponent=2/section_power(z)
    def rounded(v):
        return (1 if v>=0 else -1)*abs(v)**exponent if abs(v)>1e-10 else 0
    return (rx*rounded(cos(angle)),c+ry*rounded(sin(angle)),z)


def hull_point(stations, contour_at, side, theta, z, offset=0.):
    # Interpolate on the same triangles as the 40-section pressure skin.
    # A polygon spanning the curved crown on one chord can sink into the paint.
    lo, hi = next((a, b) for a, b in zip(stations, stations[1:]) if a[0] <= z <= b[0])
    along = (z - lo[0]) / (hi[0] - lo[0])
    sector = ((-pi / 2 + side * theta) % tau) * 40 / tau
    first = int(sector)
    across = sector - first
    a, b = first * tau / 40, (first + 1) * tau / 40
    v0, v2 = contour_at(lo, a), contour_at(hi, b)
    if across >= along:
        v1 = contour_at(lo, b)
        weights = (1 - across, across - along, along)
    else:
        v1 = contour_at(hi, a)
        weights = (1 - along, along - across, across)
    x, y = (sum(w * v[k] for w, v in zip(weights, (v0, v1, v2))) for k in (0, 1))
    centre = lo[3] + along * (hi[3] - lo[3])
    length = hypot(x, y - centre)
    return x + offset * x / length, y + offset * (y - centre) / length, z


def flush_cockpit(root,skin,stations):
    # Each side has a forward windshield on the sloped visor and two smaller
    # panes along the cheek. The outlines use crown angle and hull station.
    panes = (
        ((.014, 2.82), (.052, 2.79), (.31, 2.79), (.36, 2.82),
         (.55, 3.11), (.52, 3.15), (.45, 3.18), (.055, 3.20), (.014, 3.17)),
        ((.41, 2.78), (.47, 2.75), (.63, 2.75), (.71, 2.79),
         (.95, 2.99), (.94, 3.03), (.70, 3.11), (.63, 3.09)),
        ((.75, 2.69), (.80, 2.63), (.96, 2.63), (1.14, 2.67),
         (1.24, 2.73), (1.25, 2.82), (1.20, 2.88), (1.09, 2.92), (.99, 2.89)),
    )

    cockpit_panes(root,stations,squared_contour,panes)
    for side in (-1,1):
        for z,theta,r in ((3.45,.28,.044),(3.62,.39,.042),(3.75,.28,.033)):
            center=hull_point(stations,squared_contour,side,theta,z,.0012)
            edge=[hull_point(stations,squared_contour,side,theta+r*cos(k*tau/16),z+.9*r*sin(k*tau/16),.0012) for k in range(16)]
            for k in range(16):
                skin.face((edge[k],edge[(k+1)%16],center),"nozzle")


def cockpit_panes(root, stations, contour_at, panes, *, label="", frame="gasket", glass_fraction=.91):
    points=[p for outline in panes for p in outline]
    aft=min(p[1] for p in points)
    front=max(p[1] for p in points)
    sectors=int(max(p[0] for p in points)*40/tau)+1
    def clip_polygon(points, a, b):
        # Clip in angle/station space before projecting onto the native hull.
        def distance(p):
            return (b[0]-a[0])*(p[1]-a[1])-(b[1]-a[1])*(p[0]-a[0])
        result=[]
        for i,p in enumerate(points):
            prev=points[i-1]
            d0,d1=distance(prev),distance(p)
            if (d0>=0)!=(d1>=0):
                t=d0/(d0-d1)
                result.append(tuple(prev[k]+t*(p[k]-prev[k]) for k in (0,1)))
            if d1>=0:
                result.append(p)
        return result

    for side in (-1, 1):
        # Every painted triangle lies on exactly one of the pressure hull's
        # facets, including at the windshield brow and across the center post.
        facets=[]
        for lo,hi in zip(stations,stations[1:]):
            if lo[0]>front or hi[0]<aft: continue
            for i in range(sectors):
                t0,t1 = i*tau/40,(i+1)*tau/40
                corners=((t0,lo[0]),(t1,lo[0]),(t1,hi[0]),(t0,hi[0]))
                if side<0: corners=corners[1:]+corners[:1]
                facets.extend(((corners[0],corners[1],corners[2]),(corners[0],corners[2],corners[3])))
        for pane_name, outline in zip(("windshield", "quarter window", "side window"), panes):
            pane = Surface()
            middle = tuple(sum(p[k] for p in outline) / len(outline) for k in (0, 1))
            inside = [tuple(c + glass_fraction * (v - c) for v, c in zip(p, middle)) for p in outline]

            def triangle(u, v, w, material):
                for facet in facets:
                    polygon=[u,v,w]
                    for j,a in enumerate(facet):
                        polygon=clip_polygon(polygon,a,facet[(j+1)%3])
                        if not polygon: break
                    for j in range(1,len(polygon)-1):
                        a,b,c=polygon[0],polygon[j],polygon[j+1]
                        area=(b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])
                        if abs(area)<1e-10: continue
                        face=[hull_point(stations, contour_at, side, *p, 0. if label=="carrier " else .0022) for p in (a,b,c)]
                        pane.face(face if area*side>0 else face[::-1],material)

            for i, outer in enumerate(outline):
                j = (i + 1) % len(outline)
                triangle(outer, outline[j], inside[j], frame)
                triangle(outer, inside[j], inside[i], frame)
                triangle(inside[i], inside[j], middle, "glass")
            # Each physical pane reflects the sky as one sheet of glass.
            normal = unit(tuple(sum(c) for c in zip(*pane.mesh.normals)))
            pane.mesh.normals = [normal]*len(pane.mesh.verts)
            add_skin(root, pane, "Exterior " + label + ("port " if side < 0 else "starboard ") + pane_name)


def crew_hatch_seam(root, skin_point):
    """Trace the port-side mid-deck opening directly on the fuselage facets."""
    stations = STATIONS
    rings = [[skin_point(s, i*tau/40) for i in range(10,31)] for s in stations]

    def cheek(fore, height):
        j = next(i for i in range(len(stations)-1) if stations[i][0] <= fore <= stations[i+1][0])
        f = (fore - stations[j][0]) / (stations[j+1][0] - stations[j][0])
        y = -height
        for i in range(20):
            a, b = rings[j][i:i+2]
            d, c = rings[j+1][i:i+2]
            # At this station the loft's triangle diagonal divides the facet in two.
            left, middle, right = [tuple(u[k] + f*(v[k]-u[k]) for k in (0,1))
                                   for u, v in ((a,d),(a,c),(b,c))]
            for p, q in ((left,middle),(middle,right)):
                if p[1] >= y >= q[1] and p[1] > q[1]:
                    x = p[0] + (q[0]-p[0])*(y-p[1])/(q[1]-p[1])
                    return x-.002, y, fore
        raise ValueError(f"Port crew hatch is outside the pressure hull at {fore}, {height}")

    def outline(radius):
        points = []
        for u, v, angle in ((1,1,0),(-1,1,pi/2),(-1,-1,pi),(1,-1,3*pi/2)):
            for i in range(7):
                a = angle + i*pi/12
                points.append((CREW_HATCH_FORE + u*.100 + radius*cos(a),
                               CREW_HATCH_HEIGHT + v*.123 + radius*sin(a)))
        return points

    seam = Surface()
    outer, inner = outline(.124), outline(.116)
    for i, (a, b) in enumerate(zip(outer, inner)):
        j = (i+1) % len(outer)
        # Sample straight edges too, where they cross from one hull facet to the next.
        steps = max(1, round(hypot(outer[j][0]-a[0], outer[j][1]-a[1])/.025))
        prev = (cheek(*a), cheek(*b))
        for k in range(1, steps+1):
            t = k/steps
            edge = [cheek(*(p[n]+t*(q[n]-p[n]) for n in (0,1))) for p, q in ((a,outer[j]),(b,inner[j]))]
            seam.face((prev[0], prev[1], edge[1], edge[0]), "steel")
            prev = edge
    add_skin(root, seam, "Exterior port crew hatch seam")
    return cheek(CREW_HATCH_FORE, CREW_HATCH_HEIGHT)


def thermal_skin(skin,vertices):
    threshold=((-4.4,.42),(-2.45,.38),(1.72,.37),(2.81,.32),(3.30,.17),(3.70,.03),
               (3.96,-.74),(4.16,-1.02),(4.4,-1.02))
    def distance(v):
        x,y,z=v
        a,b=next((a,b) for a,b in zip(STATIONS,STATIONS[1:]) if a[0]<=z<=b[0])
        t=(z-a[0])/(b[0]-a[0])
        h,c=[a[i]+t*(b[i]-a[i]) for i in (2,3)]
        a,b=next((a,b) for a,b in zip(threshold,threshold[1:]) if a[0]<=z<=b[0])
        return (y-c)/h-(a[1]+(b[1]-a[1])*(z-a[0])/(b[0]-a[0]))
    split_thermal_paint(skin, vertices, [distance(v) for v in vertices])


def split_thermal_paint(skin, vertices, values):
    for sign,finish in ((1,"ink"),(-1,"white")):
        poly=[]
        for i,v in enumerate(vertices):
            prev=vertices[i-1]; dp,dv=values[i-1]*sign,values[i]*sign
            if (dp>0)!=(dv>0):
                t=dp/(dp-dv)
                poly.append(tuple(p+(q-p)*t for p,q in zip(prev,v)))
            if dv>0:poly.append(v)
        for i in range(1,len(poly)-1):
            t=(poly[0],poly[i],poly[i+1])
            if len(set(t))==3:skin.face(t,finish)


class WheelWell(NamedTuple):
    x: float
    z: float
    lip_depth: float
    half_width: float
    half_length: float
    outer_width: float
    outer_length: float
    depth: float


def wheel_wells(carrier):
    # The inner rim meets the closed stock doors. The longer outer fairing
    # blends the flat gear housing into the curved pressure hull on each side.
    wells=[]
    for side in (-1,1,0):
        if carrier:
            x,z,d=hw.carrier_gear_mount(side)
            wells.append(WheelWell(x,z-.151,d+.195,.258,.743,.49,1.30,.53))
        else:
            x,z,d=hw.pathfinder_gear_mount(side,True)
            wells.append(WheelWell(x,z+.032,d+.116,.136,.553,.254,.78,.36))
    return wells


def split_at_plane(points,axis,value):
    lower,upper=[],[]
    for i,b in enumerate(points):
        a=points[i-1]
        da,db=a[axis]-value,b[axis]-value
        if da*db<0:
            t=da/(da-db)
            c=tuple(p+(q-p)*t for p,q in zip(a,b))
            c=tuple(value if k==axis else v for k,v in enumerate(c))
            lower.append(c)
            upper.append(c)
        if db<=0:lower.append(b)
        if db>=0:upper.append(b)
    return lower,upper


def lower_fuselage(skin,face,wells,paint):
    def finish(polygon):
        for i in range(1,len(polygon)-1):
            tri=(polygon[0],polygon[i],polygon[i+1])
            paint(skin,tri)

    def intersects(poly,w):
        return (min(v[0] for v in poly)<w.x+w.outer_width and max(v[0] for v in poly)>w.x-w.outer_width
                and min(v[2] for v in poly)<w.z+w.outer_length and max(v[2] for v in poly)>w.z-w.outer_length)

    nearby=[w for w in wells if intersects(face,w)]
    if not nearby:
        paint(skin,face)
        return
    remaining=[face[:3],(face[0],face[2],face[3])]
    for w in nearby:
        exterior=[]
        planes=((0,w.x-w.outer_width),(0,w.x+w.outer_width),(2,w.z-w.outer_length),(2,w.z+w.outer_length))
        for polygon in remaining:
            if not intersects(polygon,w):
                exterior.append(polygon)
                continue
            hole=polygon
            for i,(axis,edge) in enumerate(planes):
                lower,upper=split_at_plane(hole,axis,edge)
                outside,hole=(lower,upper) if i%2==0 else (upper,lower)
                if len(outside)>2:exterior.append(outside)
                if len(hole)<3:break
            if len(hole)<3:continue
            # Use the actual intersection of each hull facet, including its
            # diagonal. Adjacent ribs then share the same vertices at the join.
            for i,a in enumerate(hole):
                b=hole[(i+1)%len(hole)]
                if a==b or not any(abs(a[k]-v)<1e-8 and abs(b[k]-v)<1e-8 for k,v in planes):
                    continue
                def inner(p):
                    return (w.x+(p[0]-w.x)*w.half_width/w.outer_width,w.lip_depth,
                            w.z+(p[2]-w.z)*w.half_length/w.outer_length)
                at,bt=inner(a),inner(b)
                last_a,last_b=a,b
                for t in (.25,.5,.75,1.):
                    depth=t*t*(3-2*t)
                    def fair(p,q):
                        return tuple(u+(v-u)*(depth if k==1 else t) for k,(u,v) in enumerate(zip(p,q)))
                    na,nb=fair(a,at),fair(b,bt)
                    finish((last_a,last_b,nb,na))
                    last_a,last_b=na,nb
                aa=(at[0],at[1]-w.depth,at[2])
                bb=(bt[0],bt[1]-w.depth,bt[2])
                skin.face((at,bt,bb,aa),"gasket")
                skin.face((aa,bb,(w.x,w.lip_depth-w.depth,w.z)),"gasket")
        remaining=exterior
    for polygon in remaining:finish(polygon)


def maneuvering_pod(skin, root, side, z, square):
    # Four apertures follow the actual forebody or aft skin. Each KSP thrust
    # transform shares its aperture's center and keeps its original firing axis.
    point = squared_contour if square else contour
    fore = 1 if z > 0 else -1
    # The aft lateral and axial outlets sit just below the larger shoulder lip.
    for theta, station, axis in ((1.47 if fore>0 else 1.83, z, (side, 0, 0)),
                                 (1.01, z-.065 if fore>0 else -2.51, (0, -1, 0)),
                                 (2.03, z-.050, (0, 1, 0)),
                                 (1.57 if fore>0 else 1.86, z+fore*.120, (0, 0, fore))):
        def surface(angle, along, relief):
            return hull_point(STATIONS, point, side, angle, along, relief)
        # A shallow pad puts the aft nozzles outside the shoulder taper. The
        # axial jet runs along the skin, so its outlet must clear the next facet.
        relief=.022 if fore<0 else .0015
        if axis[2]:
            # The fore/aft outlets face along the vehicle. Their mouth belongs
            # on the end of the fairing so that the rim clears that firing axis.
            base=surface(theta,station-axis[2]*.08,0)
            center=surface(theta,station,.057 if fore<0 else .026)
            radial=unit((center[0],center[1],0))
            tangent=(-radial[1],radial[0],0)
            def rim(point,radius):
                return [tuple(point[k]+radius*(radial[k]*cos(tau*i/16)+tangent[k]*sin(tau*i/16))
                              for k in range(3)) for i in range(16)]
            heel=rim(base,.018);edge=rim(center,.041);bore=rim(center,.029)
            for i in range(16):
                j=(i+1)%16
                casing=(heel[i],heel[j],edge[j],edge[i])
                lip=(edge[i],edge[j],bore[j],bore[i])
                skin.face(casing if fore>0 else casing[::-1],"steel")
                skin.face(lip if fore>0 else lip[::-1],"gasket")
                skin.face((bore[i],bore[j],center) if fore>0 else (bore[j],bore[i],center),"nozzle")
            thrust=(center[0],center[1],center[2]+axis[2]*.004)
            root.children.append(node("rcsJet",thrust,(1,0,0,0) if fore>0 else (0,1,0,0)))
            continue
        center = surface(theta, station, relief)
        rings = [[surface(theta+.064*r*cos(tau*i/20), station+.040*r*sin(tau*i/20), relief)
                  for i in range(20)] for r in (1., .77)]
        if fore<0:
            base=[surface(theta+.077*cos(tau*i/20),station+.049*sin(tau*i/20),.001) for i in range(20)]
            for i in range(20):
                j=(i+1)%20
                fillet=(base[i],base[j],rings[0][j],rings[0][i])
                skin.face(fillet if side>0 else fillet[::-1],"steel")
        for i in range(20):
            j = (i+1) % 20
            rim = (rings[0][i], rings[0][j], rings[1][j], rings[1][i])
            bore = (rings[1][i], rings[1][j], center)
            skin.face(rim if side > 0 else rim[::-1], "gasket")
            skin.face(bore if side > 0 else bore[::-1], "nozzle")
        dx,dy,dz = axis
        rotation=(0,1,0,0) if dz==-1 else (sqrt((1+dz)/2),-dy/sqrt(2*(1+dz)),dx/sqrt(2*(1+dz)),0)
        root.children.append(node("rcsJet", center, rotation))


def curved_plate(root,name,a,b,length,z,width=.06):
    dx,dy=b[0]-a[0],b[1]-a[1]
    rot=atan2(dy,dx)
    box_collider(root,name,((a[0]+b[0])/2,(a[1]+b[1])/2,z),(hypot(dx,dy),width,length),
                 rotation=(cos(rot/2),0,0,sin(rot/2)))


def fuselage_collider(root,stations):
    table={z:(rx,ry,c) for z,rx,ry,c in stations}
    hull_collider(root,[(z,rx) for z,rx,ry,c in stations],20,
                  orient=lambda x,y,z:(x,y*table[z][1]/table[z][0]+table[z][2],z))


def cockpit(skin,stations,carrier=False):
    # Faceted flight deck with flat windshields and opaque side pillars.
    rings=[]
    for z,half,sill,roof in stations:
        rings.append([(-half,sill,z),(-half*.88,roof+.10,z),(-half*.57,roof,z),
                      (half*.57,roof,z),(half*.88,roof+.10,z),(half,sill,z)])
    for j,(a,b) in enumerate(zip(rings,rings[1:])):
        for k in range(5):
            pane=(j in (1,2) and k in (0,1,3,4)) or (j==2 and k==2)
            skin.face((a[k],a[k+1],b[k+1],b[k]),"ivory" if carrier else "white")
            if pane:
                points=(a[k],a[k+1],b[k+1],b[k])
                mid=tuple(sum(v[c] for v in points)/4 for c in range(3))
                window=[tuple(mid[c]+(v[c]-mid[c])*(.73 if c==2 else .63)-(.017 if c==1 else 0) for c in range(3)) for v in points]
                skin.face(window,"gasket")
                if k in (1,2,3):
                    inner=[tuple(mid[c]+(v[c]-mid[c])*.83-(.004 if c==1 else 0) for c in range(3)) for v in window]
                    skin.face(inner,"glass")


def hold(skin,root,*,square=False):
    skin_point=squared_contour if square else contour
    mid=(BAY_AFT+BAY_FORE)/2; length=BAY_FORE-BAY_AFT
    skin.box((0,.355,mid),(1.78,.07,length),"alloy")
    box_collider(root,"Bay floor",(0,.47,mid),(1.79,.30,length))
    for side in (-1,1):
        skin.box((side*.59,.305,mid),(.055,.04,length),"steel")
        for i in range(7):
            skin.box((side*.80,.28,BAY_AFT+.18+i*.48),(.105,.055,.100),"gold")
    for z in (BAY_FORE,BAY_AFT):
        skin.lathe([(z-.022,1.04),(z+.022,1.04)],"alloy",40,orient=lambda x,y,h:(x,y*.702,h))
    # Forward pressure tunnel meets the real Clamp-O-Tron below the closed doors.
    skin.lathe([(-.14,.46),(.12,.50),(.35,.50)],"ivory",28,orient=lambda x,y,z:(x,-z+.21,.35+y))
    box_collider(root,"Docking tunnel",(0,.10,.35),(.77,.44,.72))
    skin.box((-.71,.13,-2.25),(.31,.38,.25),"alloy")
    box_collider(root,"Arm pedestal",(-.71,.13,-2.25),(.31,.38,.25))
    clip=mu.MuClip();clip.name,clip.lbCenter,clip.lbSize,clip.wrapMode="bayDoors",(0,0,0),(8,8,8),0
    # The lower sidewall above each wing stays fixed. A shoulder hinge lets the
    # moving roof clear the delta through its entire 125-degree outward swing.
    hinge_angle=pi/9
    sill_end=hinge_angle-.022
    door_start=hinge_angle+.028
    # A squared crown spreads its last angular segment across the roof. Set the
    # meeting edge from the physical 7 mm half-gap at the closed centerline.
    door_end=acos((.007/1.05)**(section_power(BAY_AFT)/2)) if square else pi/2-.006
    half_length=length/2-.041
    for side in (-1,1):
        def shell(angle,z,r=1):
            if square:
                x,y,_=squared_contour((BAY_AFT,1.05,.74,0),-angle)
                return (side*x*r,y*r,z)
            return (side*1.05*r*cos(angle),-.74*r*sin(angle),z)
        for i in range(3):
            a,b=i*sill_end/3,(i+1)*sill_end/3
            sill=(shell(a,BAY_AFT),shell(b,BAY_AFT),shell(b,BAY_FORE),shell(a,BAY_FORE))
            skin.face(sill if side<0 else sill[::-1],"white")
            curved_plate(root,"Bay sill "+str(i),shell(a,0,.97),shell(b,0,.97),length,mid,.025)
        if square:
            # A recessed seal behind the bearing closes the sightline at the
            # sill. Fixed end jambs meet the rotating doors with a narrow joint.
            def jamb(a,b,z0,z1,r,finish):
                points=(shell(a,z0,r),shell(b,z0,r),shell(b,z1,r),shell(a,z1,r))
                skin.face(points if side<0 else points[::-1],finish)
            jamb(sill_end-.045,door_start+.05,BAY_AFT,BAY_FORE,.94,"steel")
            for j in range(10):
                a=sill_end+(door_end-sill_end)*j/10
                b=sill_end+(door_end-sill_end)*(j+1)/10
                for end,sign in ((BAY_AFT,1),(BAY_FORE,-1)):
                    z0,z1=sorted((end,end+sign*.035))
                    jamb(a,b,z0,z1,.997,"white")
                    z0,z1=sorted((end+sign*.030,end+sign*.054))
                    jamb(a,b,z0,z1,.93,"steel")
        # The bearing sits in the gap between the fixed sill and rotating skin.
        hx,hy,_=shell(hinge_angle,0)
        hinge=node("bayDoorPort" if side<0 else "bayDoorStarboard",(hx,hy,mid))
        root.children.append(hinge)
        door=Surface()
        def ring(angle,z,r):
            x,y,_=shell(angle,z,r)
            return (x-hx,y-hy,z)
        # Interleaved knuckles turn on the pin; the shell and sill have
        # separate mounting tabs and clearance around the common bearing.
        for dz in (-1.12,0,1.12):
            def stationary(x,y,z):
                return (hx+x,hy+y,mid+dz+z)
            def moving(x,y,z):
                return (x,y,dz+z)
            skin.lathe([(-.100,.006),(.100,.006)],"steel",12,orient=stationary)
            for location in (-.073,.073):
                profile=[(location-.023,.010),(location-.023,.014),(location+.023,.014),
                         (location+.023,.010),(location-.023,.010)]
                skin.lathe(profile,"alloy",12,orient=stationary,caps=False)
                mount=shell(sill_end-.012,mid+dz+location,.992)
                dx,dy=mount[0]-hx,mount[1]-hy
                reach=hypot(dx,dy)
                skin.beam((hx+.013*dx/reach,hy+.013*dy/reach,mount[2]),mount,.005,"steel",6)
            door.lathe([(-.042,.011),(-.042,.014),(.042,.014),(.042,.011),(-.042,.011)],
                       "steel",12,orient=moving,caps=False)
            mount=ring(door_start+.012,dz,.989)
            reach=hypot(mount[0],mount[1])
            door.beam((.013*mount[0]/reach,.013*mount[1]/reach,dz),mount,.005,"alloy",6)
        facets=[door_start+(door_end-door_start)*i/10 for i in range(11)]
        for i,(a,b) in enumerate(zip(facets,facets[1:])):
            for band in range(4):
                z0=half_length*(band/2-1);z1=z0+half_length/2
                for radius,material in ((1,"white"),(.965,"alloy" if band in (0,3) else "ivory")):
                    face=(ring(a,z0,radius),ring(b,z0,radius),ring(b,z1,radius),ring(a,z1,radius))
                    door.face(face if (side<0)==(radius==1) else face[::-1],material)
                if i in (0,9):
                    angle=a if i==0 else b
                    edge=(ring(angle,z0,1),ring(angle,z1,1),ring(angle,z1,.965),ring(angle,z0,.965))
                    door.face(edge[::-1] if (i==0)==(side>0) else edge,"steel")
                if band in (0,3):
                    z=z0 if band==0 else z1
                    end=(ring(a,z,1),ring(b,z,1),ring(b,z,.965),ring(a,z,.965))
                    door.face(end[::-1] if (band==3)==(side>0) else end,"steel")
                if band:
                    door.beam(ring(a+.01 if i==0 else a,z0,.958),
                              ring(b-.01 if i==9 else b,z0,.958),.007,"steel",4)
            # One convex, tightly fitted solid per facet. A box centered on an
            # ellipse chord projects past the hinge or the meeting edge.
            near,far=-half_length+.002,half_length-.002
            corners=[ring(t,z,r) for z in (near,far) for t,r in
                     ((a,.997),(b,.997),(b,.969),(a,.969))]
            solid=Surface()
            for face in ((3,2,1,0),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7)):
                solid.face([corners[k] for k in face],"steel")
            panel=node("Door panel "+str(i))
            panel.collider=mu.MuColliderMesh(True)
            panel.collider.mesh=solid.mesh;panel.collider.convex=1;panel.collider.isTrigger=0
            hinge.children.append(panel)
        add_skin(hinge,door,"Exterior bay door")
        angles=[side*2.18*(3*(i/20)**2-2*(i/20)**3)/2 for i in range(21)]
        animate_transform(clip,hinge.transform.name,"Rotation","xyzw",[(0,-sin(a),0,cos(a)) for a in angles],3.2)
    root.animation=mu.MuAnimation();root.animation.clips,root.animation.clip,root.animation.autoPlay=[clip],"",0
    for i in range(8):
        a=skin_point(STATIONS[2],i*pi/8);b=skin_point(STATIONS[2],(i+1)*pi/8)
        curved_plate(root,"Lower hull "+str(i),a,b,length,mid,.09)


def orbiter(skin,root,*,markings=True,square=True):
    skin_point=squared_contour if square else contour
    wells=wheel_wells(False) if square else ()
    for j,(low,high) in enumerate(zip(STATIONS,STATIONS[1:])):
        for i in range(40):
            if j==2 and i>=20: continue  # The two animated doors close this opening.
            a=tau*i/40;b=tau*(i+1)/40
            tile=i<20 or (j>=7 and (i>36 or 20<=i<23)) or j>=9
            paint="ink" if tile else "white"
            points=(skin_point(low,a),skin_point(low,b),skin_point(high,b),skin_point(high,a))
            if square and i<20:lower_fuselage(skin,points,wells,thermal_skin)
            elif square:thermal_skin(skin,points)
            else:skin.face(points,paint)
    for s in (STATIONS[0],STATIONS[-1]):
        cap=[skin_point(s,tau*i/40) for i in range(40)]
        for i in range(1,39): skin.face((cap[0],cap[i],cap[i+1]),"ink")
    # Separate the forward collision solids at the nose shoulder so the loft's
    # extra cap stations fit in the convex hulls used by KSP.
    for stations in (STATIONS[:3],STATIONS[3:9],STATIONS[8:]):
        if square:
            table={s[0]:s for s in stations}
            hull_collider(root,[(s[0],s[1]) for s in stations],24,
                          orient=lambda x,y,z:squared_contour(table[z],atan2(y,x)))
        else:
            fuselage_collider(root,stations)
    hold(skin,root,square=square)
    if square:
        flush_cockpit(root,skin,STATIONS)
    else:
        cockpit(skin,((.88,.61,-.47,-.70),(1.72,.72,-.49,-.83),(2.37,.68,-.44,-.87),
                  (2.98,.49,-.37,-.62),(3.20,.36,-.31,-.45)))
    hatch_x,hatch_y,hatch_z = crew_hatch_seam(root, skin_point)
    box_collider(root,"Airlock",(hatch_x-.048,hatch_y,hatch_z),(.38,.53,.61),True)
    box_collider(root,"Ladder",(hatch_x-.060,hatch_y+.25,hatch_z),(.35,.74,.55),True)
    # A single short, swept dorsal fin is rooted in the pressure hull, between
    # the two engine pods. It stays with the orbiter when the drive is removed.
    fin = Surface()
    ribs = []
    for height, fore, aft, width in ((.615, -3.62, -4.17, .038),
                                     (1.185, -4.09, -4.25, .017),
                                     (1.213, -4.13, -4.25, .013)):
        shoulder = .72 * fore + .28 * aft
        ribs.append(((0, -height, fore), (width, -height, shoulder), (.48*width, -height, aft),
                     (-.48*width, -height, aft), (-width, -height, shoulder)))
    for lower, upper in zip(ribs, ribs[1:]):
        for i in range(5):
            j = (i + 1) % 5
            fin.face((lower[i], upper[i], upper[j], lower[j]), "ivory")
    for i in range(1, 4):
        fin.face((ribs[-1][0], ribs[-1][i+1], ribs[-1][i]), "ivory")
    add_skin(root, fin, "Exterior dorsal fin")
    for side in (-1,1):
        if markings:
            stencil(skin,"OV-201",STATIONS,side,-.13+side*.54,.032)
        from season2_models import shoulder_intake
        shoulder_intake(skin,root,side)
        for z in (-3.55,3.37):
            maneuvering_pod(skin,root,side,z,square)
    socket = hw.NODES[hw.PLANE]["belly"][1]
    # The carrier pin engages a socket in the belly, flush with the tiled skin.
    for i in range(32):
        def lip(k, radius):
            a = tau*k/32
            return hull_point(STATIONS,skin_point,1,pi+radius*cos(a),socket+radius*sin(a),.0014)
        skin.face((lip(i,.098),lip(i+1,.098),lip(i+1,.077),lip(i,.077)), "gasket")


CARRIER_AFT=((-9,.10,.14,-.78),(-8.2,.53,.55,-.62),(-6.45,1.01,.88,-.36),(-4.8,1.32,1.13,-.11),
             (-3,1.45,1.31,-.09),(2.7,1.50,1.39,-.11))
# Longitudinal station, half breadth, crown height and keel height of the C-5
# visor and flight deck, traced from the FAA C-5A side elevation (figure 3-7).
# The terminal sections roll down around the radome into a rounded chin.
CARRIER_FORE=((2.7,1.50,1.50,-1.28),(4.45,1.48,1.49,-1.22),(5.65,1.435,1.47,-1.15),
              (6.10,1.41,1.46,-1.13),(6.53,1.37,1.45,-1.12),(6.74,1.34,1.445,-1.12),
              (7.05,1.29,1.44,-1.14),(7.26,1.24,1.42,-1.15),(7.52,1.16,1.30,-1.13),
              (7.82,1.055,1.07,-1.10),(8.02,.96,.88,-1.04),(8.22,.85,.73,-.97),
              (8.42,.72,.56,-.88),(8.55,.63,.45,-.81),(8.72,.51,.28,-.67),
              (8.90,.315,.08,-.50),(8.98,.195,-.06,-.385),(9.011,.061,-.18,-.286))


def carrier_sections():
    def tangent(i,k):
        j=max(0,i-1);n=min(len(CARRIER_FORE)-1,i+1)
        a,b,c=CARRIER_FORE[j],CARRIER_FORE[i],CARRIER_FORE[n]
        left=(b[k]-a[k])/(b[0]-a[0]) if i>0 else None
        right=(c[k]-b[k])/(c[0]-b[0]) if i<n else None
        if left is None:return right
        if right is None:return left
        return 2*left*right/(left+right) if left*right>0 else 0
    sections=list(CARRIER_AFT)
    for i,(a,b) in enumerate(zip(CARRIER_FORE,CARRIER_FORE[1:])):
        dz=b[0]-a[0]
        steps=max(3,round(dz/.12))
        for j in range(1,steps+1):
            t=j/steps;s=1-t
            width,crown,keel=(s*s*(1+2*t)*a[k]+t*t*(3-2*t)*b[k]
                              +dz*t*s*(s*tangent(i,k)-t*tangent(i+1,k)) for k in (1,2,3))
            sections.append((a[0]+t*dz,width,(crown-keel)/2,-(crown+keel)/2))
    return tuple(sections)


CARRIER_STATIONS=carrier_sections()


def carrier_paint(skin,face):
    # One waterline wraps the visor at the tip. It stays level under the
    # cockpit and rises gently with the aft upsweep.
    def waterline(z):
        nose=max(0.,min(1.,(z-6.7)/(9.015-6.7)))
        return .51-1.28*(max(0.,-1-z)/8)**2-.275*nose*nose*(3-2*nose)
    def draw(poly,finish):
        for i in range(1,len(poly)-1):
            tri=(poly[0],poly[i],poly[i+1])
            if len(set(tri))==3:skin.face(tri,finish)
    # Translate to the waterline coordinate while clipping; retain the exact
    # original hull coordinates at existing vertices.
    flat=[(x,y-waterline(z),z) for x,y,z in face]
    top,rest=split_at_plane(flat,1,-.016)
    stripe,belly=split_at_plane(rest,1,.023)
    for poly,material in ((top,"ivory"),(stripe,"ink"),(belly,"steel")):
        draw([(x,y+waterline(z),z) for x,y,z in poly],material)


# The four stations describe the upper and lower edge of each mullion in the
# supplied close-up. The two middle panes wrap from the windshield onto the cheek.
# Each pair is (angle from crown, longitudinal station) on the C-5 mould line.
C5_MULLIONS=(((.008,7.535),(.008,7.778)),((.502,7.419),(.643,7.653)),
             ((.561,7.263),(.836,7.331)),((.582,7.027),(.847,7.075)))


def c5_glazing():
    panes=[]
    for (a,b),(c,d) in zip(C5_MULLIONS,C5_MULLIONS[1:]):
        corners=(a,b,d,c)
        centre=tuple(sum(p[i] for p in corners)/4 for i in (0,1))
        ring=[tuple(x+.95*(v-x) for x,v in zip(centre,p)) for p in corners]
        # Very small clipped corners preserve the recognizable angular windows.
        panes.append(tuple(tuple(p[k]*.96+q[k]*.04 for k in (0,1))
                           for i,p in enumerate(ring) for q in (ring[i-1],ring[(i+1)%4])))
    return panes


def partition_outline(cell,outline):
    """Return convex pieces of a hull triangle outside the glazing aperture."""
    remaining=cell
    outside=[]
    sign=1 if sum(a[0]*b[1]-a[1]*b[0] for a,b in zip(outline,outline[1:]+outline[:1]))>0 else -1
    for a,b in zip(outline,outline[1:]+outline[:1]):
        if not remaining:break
        inside=[];off=[]
        for i,p in enumerate(remaining):
            q=remaining[i-1]
            def side(v):
                return sign*((b[0]-a[0])*(v[1]-a[1])-(b[1]-a[1])*(v[0]-a[0]))
            u,v=side(q),side(p)
            if (u>=0)!=(v>=0):
                t=u/(u-v);crossing=tuple(x+t*(y-x) for x,y in zip(q,p))
                inside.append(crossing);off.append(crossing)
            (inside if v>=0 else off).append(p)
        if len(off)>=3:outside.append(off)
        remaining=inside
    return outside


def c5_window_surround(skin,panes,i,low,high):
    side=1 if i>=30 else -1
    angles=[side*(j-30)*tau/40 for j in (i,i+1)]
    a,b=angles
    corners=((a,low[0]),(b,low[0]),(b,high[0]),(a,high[0]))
    pieces=[corners[:3],(corners[0],corners[2],corners[3])]
    for outline in panes:
        if max(p[0] for p in outline)<min(a,b) or min(p[0] for p in outline)>max(a,b):continue
        if max(p[1] for p in outline)<low[0] or min(p[1] for p in outline)>high[0]:continue
        pieces=[fragment for poly in pieces for fragment in partition_outline(poly,outline)]
    for poly in pieces:
        verts=[hull_point(CARRIER_STATIONS,contour,side,*point) for point in poly]
        for j in range(1,len(poly)-1):
            area=(poly[j][0]-poly[0][0])*(poly[j+1][1]-poly[0][1])-(poly[j+1][0]-poly[0][0])*(poly[j][1]-poly[0][1])
            if abs(area)>1e-10:skin.face((verts[0],verts[j],verts[j+1]),"ivory")


def carrier_body(skin,root,*,markings=True,c5_well=False):
    stations=CARRIER_STATIONS
    panes=c5_glazing()
    cockpit_panes(root,stations,contour,panes,label="carrier ",frame="steel",glass_fraction=.975)
    # The opening extends aft of the strut to receive the rotating four-wheel axle.
    wells=(WheelWell(0,6.125,1.10,.615,.573,.83,.78,.92),) if c5_well else wheel_wells(True)
    for low,high in zip(stations,stations[1:]):
        for i in range(40):
            a=tau*i/40;b=tau*(i+1)/40
            face=(contour(low,a),contour(low,b),contour(high,b),contour(high,a))
            if c5_well and i<20 and low[0]<2.19 and high[0]>-.64:
                # The inboard part of each main truck enters the pressure-shell
                # outline. The independent gear part supplies the well liner.
                for side in (-1,1):
                    bounds=((0,side*(3.9497-2.44)/(3*1.22/1.5)),(2,-.64),(2,2.19),(1,.10))
                    fragments=[]
                    for tri in (face[:3],(face[0],face[2],face[3])):
                        rest=list(tri)
                        for j,(axis,edge) in enumerate(bounds):
                            if not rest:break
                            lo,hi=split_at_plane(rest,axis,edge)
                            inside,outside=(hi,lo) if (j==0 and side>0) or j in (1,3) else (lo,hi)
                            if len(outside)>2:fragments.append(outside)
                            rest=inside
                    if side==(1 if sum(p[0] for p in face)>=0 else -1):
                        for poly in fragments:carrier_paint(skin,poly)
                        break
            elif i<20:lower_fuselage(skin,face,wells,carrier_paint)
            elif 23<=i<=36 and low[0]<7.79 and high[0]>7.01:c5_window_surround(skin,panes,i,low,high)
            else:carrier_paint(skin,face)
    for station,tip in ((stations[-1],(0,.235,9.015)),(stations[0],(0,-.78,-9.03))):
        for i in range(40):
            a,b=contour(station,tau*i/40),contour(station,tau*(i+1)/40)
            carrier_paint(skin,(a,b,tip) if station==stations[-1] else (b,a,tip))
    fuselage_collider(root,(*CARRIER_AFT,*(s for s in stations if any(abs(s[0]-f[0])<1e-6 for f in CARRIER_FORE[1:]))))
    if markings:
        for side in (-1,1):
            stencil(skin,"KSC",stations,side,3.5+side*.43,.047)



def carrier(skin,root):
    carrier_body(skin,root)
    # Raised, swept T-tail sits aft of the orbiter's engine face and clear of its release path.
    levels=((-.76,-5.72,-8.12),(-2.22,-6.51,-8.39),(-4.05,-7.58,-8.67))
    for side in (-1,1):
        for a,b in zip(levels,levels[1:]):
            skin.face(((side*.09,a[0],a[1]),(side*.09,a[0],a[2]),(side*.042,b[0],b[2]),(side*.042,b[0],b[1])),"ivory")
        for i in range(len(levels)-1):
            a,b=levels[i:i+2]
            skin.face(((-.089,a[0],a[1]),(.089,a[0],a[1]),(.043,b[0],b[1]),(-.043,b[0],b[1])),"alloy")
    box_collider(root,"Fin core",(0,-2.30,-7.61),(.14,2.95,.76))
    fin_frame=node("carrierFinFrame",(0,-.76,-8.17),(.70710678,0,0,.70710678))
    root.children.append(fin_frame)
    rudder=node("carrierRudder")
    blade=Surface()
    for face in (-.032,.032):
        blade.face(((0,face,0),(-3.19,face,-.50),(-3.12,face,-.71),(-.06,face,-.41)),"ivory")
    add_skin(rudder,blade,"Exterior rudder");fin_frame.children.append(rudder)
    for side in (-1,1):
        stations=((.02,-7.41,-8.60),(1.45,-7.76,-8.68),(2.87,-8.10,-8.74))
        for (x,a,b),(xx,c,d) in zip(stations,stations[1:]):
            skin.face(((side*x,-4.11,a),(side*x,-4.11,b),(side*xx,-4.11,d),(side*xx,-4.11,c)),"ivory")
            skin.face(((side*x,-4.02,b),(side*x,-4.02,a),(side*xx,-4.02,c),(side*xx,-4.02,d)),"alloy")
            skin.beam((side*x,-4.065,a),(side*xx,-4.065,c),.046,"ivory")
        box_collider(root,"Tailplane",(side*1.31,-4.065,-8.17),(2.58,.09,.69))
    elevator=node("carrierElevator",(0,-4.055,-8.65));blades=Surface()
    for side in (-1,1):
        blades.box((side*1.43,0,-.16),(2.57,.075,.32),"ivory")
        box_collider(elevator,"Elevator blade",(side*1.43,0,-.16),(2.57,.075,.32))
    add_skin(elevator,blades,"Exterior elevator blades");root.children.append(elevator)
    sx,sz,sy,*_=hw.NODES[hw.CARRIER]["saddle"]
    skin.box((sx,sy,sz),(.85,.08,1.30),"steel")


def payload(skin,root,p):
    if p.id==hw.BOOM:
        skin.lathe([(-.355,.090),(-.29,.097),(-.235,.075),(.235,.075),(.29,.097),(.355,.09)],"ivory",20,
                   stripe=lambda b,i:"steel" if b in (0,4) else "white")
        for z in (-.23,.23): skin.lathe([(z-.025,.079),(z+.025,.079)],"ink",20)
        skin.beam((.055,.058,-.30),(.055,.058,.30),.014,"gold")
        hull_collider(root,[(-.355,.09),(.355,.09)])
    elif p.id in (hw.DEPOT,hw.STATION):
        top=p.height/2
        if p.id==hw.DEPOT:
            for side in (-1,1):
                shape=[(-.73,.04),(-.68,.13),(-.53,.22),(.54,.22),(.68,.14),(.73,.04)]
                # Equal-area elliptical tanks leave a recessed side seat for a full-size OX-STAT.
                turn=lambda x,y,z:(side*.196+.86*x,z,y/.86)
                skin.lathe(shape,"ivory",22,orient=turn,stripe=lambda b,i:"foil" if b in (0,4) else "ivory")
                for y in (-.44,.44):skin.lathe([(y-.025,.225),(y+.025,.225)],"steel",20,orient=turn)
            skin.box((0,0,0),(.776,1.26,.22),"alloy")
            # Side cheeks keep the solar plates clear of both axial docking collars.
            for side in (-1,1):
                skin.box((side*.388,0,0),(.030,.51,.37),"alloy")
        else:
            skin.lathe([(-.56,.29),(-.40,.36),(.40,.36),(.56,.29)],"ivory",16,
                       orient=lambda x,y,z:(x,z,y))
            for sign in (-1,1):
                orient=lambda x,y,z:(x,sign*z,y)
                skin.lathe([(.48,.30),(.63,.45),(.67,.46),(.70,.43)],"alloy",24,orient=orient)
                skin.lathe([(.700,.30),(.702,.29)],"gasket",24,orient=orient)
                root.children.append(node("foreDock" if sign==1 else "aftDock",(0,sign*.70,0),
                                          (1,0,0,0) if sign==1 else (0,0,0,1)))
            for side in (-1,1):
                skin.box((side*.35,0,0),(.060,.51,.37),"alloy")
        box_collider(root,"Payload bus",(0,0,0),(.806 if p.id==hw.DEPOT else .91,1.37,.44))
        collar(skin,root,p)
        skin.lathe([(-top,.49),(-top+.04,.51),(-top+.10,.46)],"alloy",28)
        skin.lathe([(-top-.003,.36),(-top,.36)],"gasket",24)
        root.children.append(node("lowerDock",(0,0,-top),(.70710678,-.70710678,0,0)))
        if p.id==hw.DEPOT:
            skin.box((.403,.42,0),(.090,.16,.14),"copper")
            root.children.append(node("fuelCoupling",(.45,.42,0)))
    elif p.id==hw.RAIL:
        for side in (-1,1): skin.box((side*.22,0,0),(.12,.82,.10),"steel")
        skin.lathe([(-.055,.27),(.04,.26),(.06,.23)],"gold",20)
        box_collider(root,"Release rail",(0,0,0),(.57,.82,.12))
    else:
        skin.lathe([(-.34,.23),(-.28,.34),(.06,.34),(.11,.25)],"foil",8)
        hull_collider(root,[(-.34,.23),(-.28,.34),(.06,.34),(.11,.25)],8)
        for side in (-1,1):
            skin.box((side*.424,0,-.07),(.36,.49,.040),"alloy")
            box_collider(root,"Array shelf",(side*.424,0,-.07),(.36,.49,.040))
        skin.lathe([(.11,.075),(.245,.037),(.275,.23),(.29,.25)],"ivory",20)
        skin.beam((0,0,.24),(0,0,.34),.014,"steel")
