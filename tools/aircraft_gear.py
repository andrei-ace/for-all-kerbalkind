"""Five independent C-5 struts, articulated split doors and stock wheel modules."""
from copy import deepcopy
from math import cos, sin, pi
from config import Node
from models import Surface, node, add_skin, finish_model, box_collider, animate_transform
from vendor import mu

NOSE='famCarrierNoseGear'
MAIN='famCarrierMainGear'
ORBITER='famPathfinderGear'


def geometry(kind):
    nose=kind==NOSE
    radius=.51 if nose else .61
    height=(1.67-(.82 if nose else .76))*3
    return radius,height,(1.48 if nose else 2.40),(-3.48 if nose else -3.96),(1.10 if nose else 1.58),(-.54 if nose else -.63)


def profile(kind,extension):
    # All tires clear the doors before the bogie travels. The truck turns
    # inside the well after its longitudinal axle has passed the opening.
    t=max(0.,min(1.,(extension-.23)/.77))
    ease=lambda x:x*x*(3-2*x)
    swing=(1-ease(t))*pi*.55
    twist=(1-ease(max(0,min(1,t/.80))))*(pi/2)
    open_angle=ease(min(1.,extension/.23))*pi*.72
    return swing,twist,open_angle


def wheel_model(kind,stock_collider):
    radius,height,half,aft,fore,lip=geometry(kind)
    nose=kind==NOSE
    root=node('c5GearMechanism');fixed=Surface()
    # A fork on the forward bulkhead supports the trunnion. Its plate sits
    # above the folded truck, which turns directly through the pivot plane.
    box_collider(root,'Mounting plate',(0,.72,1.25),(.65,.62,.10))
    root.children[-1].tag_and_layer.layer=26
    fixed.box((0,.72,1.25),(.65,.62,.10),'steel')
    for x in (-.115,.115):
        fixed.beam((x,.75,1.21),(x,.66,.12),.065,'alloy',16)
        fixed.beam((x,.66,.12),(x,.05,0),.038,'steel',16)
    # The roof and four sides belong to the well. The pressure hull and
    # adjacent sponson are cut at the opening, including its inboard edge.
    ceiling=1.30
    for side in (-1,1):
        fixed.box((side*(half+.024),(aft+fore)/2,(ceiling+lip)/2),(.045,fore-aft,ceiling-lip),'alloy')
    for y in (aft,fore):fixed.box((0,y,(ceiling+lip)/2),(2*half,.045,ceiling-lip),'alloy')
    fixed.box((0,(fore+aft)/2,ceiling),(2*half,fore-aft,.045),'steel')
    leg=node('Trunnion');root.children.append(leg)
    axle=radius-height
    skin=Surface()
    skin.beam((0,0,.04),(0,0,axle*.61),.155 if nose else .205,'alloy',24)
    slider=node('Piston');leg.children.append(slider)
    piston=Surface();piston.beam((0,0,axle*.50),(0,0,axle+.07),.112 if nose else .144,'steel',24)
    add_skin(slider,piston,'Sliding oleo piston')
    for x in (-.11,.11):
        skin.beam((x,-.46,.06),(x,-.30,axle*.53),.062,'alloy',14)
        skin.beam((x,-.30,axle*.53),(x,0,axle*.88),.052,'steel',14)
    add_skin(leg,skin,'Oleo and folding braces')
    carriage=node('Truck',(0,0,axle));leg.children.append(carriage)
    target=node('deployTgt');carriage.children.append(target)
    suspension=node('SuspensionPivot');carriage.children.append(suspension)
    steering=node('SteeringPivot');suspension.children.append(steering)
    rows=[(0,[-1.173,-.416,.416,1.173])] if nose else [(.8255,[-.61,.61]),(-.8255,[-1.536,-.673,.673,1.536])]
    truck=Surface()
    if not nose:truck.box((0,0,.08),(.30,1.84,.25),'alloy')
    for row,(y,offsets) in enumerate(rows):
        pivot=node('WheelPivot' if row==0 else 'AftAxle',(0,y,0));steering.children.append(pivot)
        truck.beam((min(offsets),y,0),(max(offsets),y,0),.125,'steel',24)
        for i,x in enumerate(offsets):
            wheel=Surface();width=.23 if nose else .367
            hub=node('Hub solid',(x,y,0),layer=26)
            hub.collider=mu.MuColliderMesh(True)
            hub.collider.isTrigger=0;hub.collider.convex=1
            rim=Surface()
            rim.lathe([(-width*.46,radius*.59),(width*.46,radius*.59)],'steel',16,
                      orient=lambda y,z,x:(x,y,z))
            hub.collider.mesh=rim.mesh
            steering.children.append(hub)
            def tire_point(dx,dz,along):return (along,dx,dz)
            sections=[(-width*.50,radius*.61),(-width*.48,radius*.81),(-width*.37,radius*.94),(-width*.22,radius),
                      (width*.22,radius),(width*.37,radius*.94),(width*.48,radius*.81),(width*.50,radius*.61)]
            wheel.lathe(sections,'gasket',40,orient=tire_point,caps=False)
            for s in (-1,1):
                wheel.lathe([(s*width*.50,radius*.63),(s*width*.495,radius*.47),(s*width*.40,radius*.38)],'steel',32,orient=tire_point,caps=False)
                wheel.lathe([(s*width*.40,radius*.39),(s*width*.52,radius*.20),(s*width*.55,radius*.13)],'alloy',32,orient=tire_point)
            add_skin(pivot,wheel,'Tire '+str(row+1)+'-'+str(i+1))
            pivot.children[-1].transform.localPosition=(x,0,0)
    add_skin(steering,truck,'Truck beam and axles')
    c=node('WheelCollider',(0,0,axle),layer=27);c.collider=deepcopy(stock_collider)
    c.collider.radius=radius;c.collider.center=(0,0,0)
    clip=mu.MuClip();clip.name='GearDeploy';clip.lbCenter=(0,0,0);clip.lbSize=(8,8,8);clip.wrapMode=0
    poses=[profile(kind,i/40) for i in range(41)]
    def rotate(path,quats):animate_transform(clip,path,'Rotation','xyzw',quats,3.8)
    compression=[(.60 if nose else .77)*a/(pi*.55) for a,y,d in poses]
    animate_transform(clip,'Trunnion/Truck','Position','xyz',[(0,axle+c,0) for c in compression],3.8)
    animate_transform(clip,'Trunnion/Piston','Position','xyz',[(0,c,0) for c in compression],3.8)
    rotate('Trunnion',[(sin(a/2),0,0,cos(a/2)) for a,y,d in poses])
    # Blender truck rotation is Rx(+a) Rz(+y). Mu animation uses Unity xyzw.
    rotate('Trunnion/Truck',[(-sin(a/2)*cos(y/2),-cos(a/2)*sin(y/2),sin(a/2)*sin(y/2),cos(a/2)*cos(y/2)) for a,y,d in poses])
    for edge,side in ((-1,'Left'),(1,'Right')):
        base=node(side+'Door',(edge*half,(fore+aft)/2,lip));root.children.append(base)
        inner=node('Fold',(-edge*half/2,0,0));base.children.append(inner)
        for part in (base,inner):
            panel=Surface()
            panel.box((-edge*half/4,0,0),(half/2-.012,fore-aft-.035,.045),'steel')
            if part is base or edge<0:
                panel.box((-edge*half/2,0,.026),(.058,fore-aft-.037,.012),"gasket")
            for pos in (-.32,.32):
                panel.beam((-edge*.06,(fore-aft)*pos,.04),(-edge*(half/2-.05),(fore-aft)*pos,.04),.026,'alloy',8)
            add_skin(part,panel,'Door panel')
        rotate(side+'Door',[(0,0,edge*sin(o/2),cos(o/2)) for a,y,o in poses])
        rotate(side+'Door/Fold',[(0,0,edge*sin(o*.40),cos(o*.40)) for a,y,o in poses])
    root.animation=mu.MuAnimation();root.animation.clips,root.animation.clip,root.animation.autoPlay=[clip],'',0
    # KSP renames the outer MODEL transform. Keep the animation on a named
    # child and its stock contact collider on the stationary part frame.
    model=finish_model(root,fixed)
    model.obj=node(kind)
    model.obj.children.extend((root,c))
    model.name=kind
    return model


def part_config(kind,stock,scale):
    cfg=deepcopy(stock)
    def setfield(n,k,v):
        if n.values(k):n.set(k,v)
        else:n.add(k,v)
    for key,value in dict(name=kind,author='FAM Seasons',TechRequired='famCarrierFlight',
           title={ORBITER:'Pathfinder retractable landing gear',NOSE:'C-5 four-wheel nose gear',MAIN:'C-5 six-wheel main gear'}[kind],
           mass=.39 if kind==ORBITER else .95 if kind==NOSE else 1.5,manufacturer='Jamestown Flight Works',
           breakingForce=1000,breakingTorque=1000,entryCost=0).items():setfield(cfg,key,value)
    model=cfg.children('MODEL')[0]
    modules={n.values('name')[0]:n for n in cfg.children('MODULE')}
    wheel=modules['ModuleWheelBase'];spring=modules['ModuleWheelSuspension']
    if kind==ORBITER:
        setfield(model,'scale',','.join([str(scale)]*3))
        for module,keys in ((wheel,('radius','groundHeightOffset')),(spring,('suspensionDistance',))):
            for key in keys:module.set(key,round(float(module.values(key)[0])*scale,5))
    else:
        radius,height,*_=geometry(kind)
        model.set('model','FAMSeasons/Season2/Parts/'+kind)
        keep={'ModuleWheelBase','ModuleWheelSuspension','ModuleWheelSteering','ModuleWheelBrakes',
              'ModuleWheelDeployment','ModuleWheelDamage','ModuleDragModifier','ModuleTestSubject'}
        cfg.entries=[e for e in cfg.entries if not isinstance(e,Node) or e.kind!='MODULE' or e.values('name')[0] in keep]
        wheel.set('radius',radius);wheel.set('groundHeightOffset',height)
        spring.set('suspensionDistance',.32)
        brakes=modules['ModuleWheelBrakes'];brakes.entries=[e for e in brakes.entries if not isinstance(e,tuple) or e[0]!='statusLightModuleIndex']
        deploy=modules['ModuleWheelDeployment'];deploy.set('animationTrfName','c5GearMechanism');deploy.set('animationStateName','GearDeploy')
        deploy.entries=[e for e in deploy.entries if not isinstance(e,tuple) or e[0]!='slaveModules']
        if kind==MAIN:
            cfg.child(Node('MODULE',name='FXModuleConstrainPosition',matchRotation='true',matchPosition='false').child(
                Node('CONSTRAINFX',targetName='WheelPivot',moversName='AftAxle')))
    spring.set('maximumLoad',120);modules['ModuleWheelBrakes'].set('maxBrakeTorque',45)
    return cfg
