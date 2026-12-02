// Isolated stock KSP pilot for the Jamestown expansion's independent construction vehicles.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Expansions.Serenity;
using KSP.UI.Screens;
using ModuleWheels;
using UnityEngine;

public sealed class ExpansionContactProbe : MonoBehaviour
{
    void OnCollisionEnter(Collision collision)
    {
        if(collision.contactCount==0)return;
        var c=collision.GetContact(0);
        var a=c.thisCollider.GetComponentInParent<Part>();
        var b=c.otherCollider.GetComponentInParent<Part>();
        if(a!=null && b!=null && a.vessel!=b.vessel)
            Debug.Log($"[Expansion flight] CONTACT {a.partInfo.name}/{c.thisCollider.name} at {a.transform.InverseTransformPoint(c.point):F3} with {b.partInfo.name}/{c.otherCollider.name} at {b.transform.InverseTransformPoint(c.point):F3}, normal speed {Vector3.Dot(collision.relativeVelocity,c.normal):F3}, gap {c.separation:F4}");
    }
}

[KSPAddon(KSPAddon.Startup.MainMenu,true)]
public sealed partial class ExpansionHardwareTest : MonoBehaviour
{
    const string Folder="FAM Expansion Flight", Hall="famExpansionHall", Frame="famExpansionFrame";
    const string Works="famExpansionJunction", Mover="famExpansionTransporter", Spark="liquidEngineMini.v2";
    static readonly WaitForFixedUpdate Tick=new WaitForFixedUpdate();
    Vessel ship;
    float throttle,drive,steer;
    Vector3 stick;
    static double Now => Planetarium.GetUniversalTime();
    static void Log(string message) => Debug.Log("[Expansion flight] "+message);
    static void Need(bool condition,string message) { if(!condition)throw new InvalidOperationException(message); }
    static Vector3d Up(Vessel v) => (v.GetWorldPos3D()-v.mainBody.position).normalized;
    static bool Is(Part p,string kind) => p.partInfo.name==kind;
    static Part PartOf(Vessel v,string kind) => v.parts.First(p=>Is(p,kind));
    static Vessel VesselWith(string kind) => FlightGlobals.VesselsLoaded.First(v=>v.parts.Any(p=>Is(p,kind)));
    static ModuleEngines Motor(Vessel v,string kind) => PartOf(v,kind).FindModuleImplementing<ModuleEngines>();
    static double LF(Vessel v) => v.parts.Sum(p=>p.Resources.Get("LiquidFuel")?.amount??0);
    static void Save(string name)
    {
        var saved=HighLogic.CurrentGame.Updated(GameScenes.FLIGHT);
        saved.startScene=GameScenes.FLIGHT;
        GamePersistence.SaveGame(saved,name,Folder,SaveMode.OVERWRITE);
        Log("Saved "+name);
    }

    IEnumerator Start()
    {
        string mode=Environment.GetEnvironmentVariable("FAM_EXPANSION_HARDWARE");
        if(string.IsNullOrEmpty(mode))yield break;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground=true;
        var actions=new Stack<IEnumerator>();
        actions.Push(Run(mode));
        while(actions.Count>0)
        {
            object next;
            try
            {
                if(!actions.Peek().MoveNext()){actions.Pop();continue;}
                next=actions.Peek().Current;
                if(next is IEnumerator){actions.Push((IEnumerator)next);continue;}
            }
            catch(Exception e){Debug.LogError("[Expansion flight] FAIL "+mode+" "+e);Application.Quit(1);yield break;}
            yield return next;
        }
        Log("PASS "+mode);
        Application.Quit();
    }

    IEnumerator Run(string mode)
    {
        while(FindObjectOfType<MainMenu>()==null)yield return null;
        yield return new WaitForSecondsRealtime(4);
        HighLogic.SaveFolder=Folder;
        var game=GamePersistence.LoadGame("expanded",Folder,true,false);
        Need(game!=null,"Missing expansion flight start");
        HighLogic.CurrentGame=game;
        GamePersistence.UpdateScenarioModules(game);
        GameEvents.onGameStateCreated.Fire(game);
        GamePersistence.SaveGame(game,"persistent",Folder,SaveMode.OVERWRITE);
        game.Start();
        while(!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel==null ||
              FlightGlobals.ActiveVessel.packed)yield return null;
        yield return SetPilot(FlightGlobals.ActiveVessel);
        if(mode=="ascent") yield return Ascent();
        else if(mode=="transfer") yield return TransferHeavy();
        else if(mode=="descent") yield return Descent();
        else if(mode=="staffing") yield return Staff(false);
        else
        {
            yield return Ground(mode=="pickup");
        }
    }

    IEnumerator SetPilot(Vessel next)
    {
        if(ship!=null)ship.OnFlyByWire-=Pilot;
        ship=next;
        if(FlightGlobals.ActiveVessel!=next)FlightGlobals.SetActiveVessel(next);
        while(ship.packed || FlightGlobals.ActiveVessel!=ship)yield return null;
        throttle=drive=steer=0;
        stick=Vector3.zero;
        ship.Autopilot.Disable();
        ship.ActionGroups.SetGroup(KSPActionGroup.SAS,false);
        ship.OnFlyByWire+=Pilot;
    }

    void Pilot(FlightCtrlState s)
    {
        s.pitch=stick.x;s.roll=stick.y;s.yaw=stick.z;s.mainThrottle=throttle;
        s.wheelThrottle=drive;s.wheelSteer=steer;
    }

    IEnumerator Stage(int number)
    {
        double start=Now;
        while(!StageManager.CanSeparate){Need(Now-start<12,"Stock staging never became ready");yield return Tick;}
        Need(StageManager.CurrentStage==number,"Unexpected stage "+StageManager.CurrentStage+" expected "+number);
        StageManager.ActivateNextStage();yield return Tick;
    }

    IEnumerator Ascent()
    {
        yield return new WaitForSeconds(8);
        Need(ship.Splashed && ship.IsControllable && Is(ship.rootPart,Hall),"Heavy launch stack is not floating upright and controllable");
        double start=Now,maxQ=0,last=0;
        double landingFuel=PartOf(ship,Frame).GetResourceMass();
        Log($"OCEAN {ship.parts.Count} parts, {ship.GetTotalMass():F2} t, {landingFuel:F3} t landing fuel, "+
            $"tilt {Vector3.Angle(ship.ReferenceTransform.up,(Vector3)Up(ship)):F2}, {ship.situation}");
        Save("heavy-offshore");
        throttle=1;yield return Stage(4);
        bool upper=false;
        while(ship.orbit.PeA<70500)
        {
            Need(Now-start<780 && ship.state!=Vessel.State.DEAD && TimeWarp.CurrentRateIndex==0,"Heavy ascent failed");
            string kind=upper?"famSeaUpperMotor":"famSeaFirstMotor";
            var motor=Motor(ship,kind);
            if(!upper && (PartOf(ship,"famSeaFirstTank").GetResourceMass()<.015 || Now-start>6&&motor.flameout))
            {
                Log($"HANDOFF {ship.altitude:F0} m {ship.srfSpeed:F0} m/s");yield return Stage(3);upper=true;continue;
            }
            var up=Up(ship);
            var east=Vector3d.Cross(up,ship.mainBody.transform.up).normalized;
            float turn=Mathf.Clamp((float)(ship.srfSpeed-55)*.072f,0,84);
            turn=Mathf.Lerp(turn,90,Mathf.InverseLerp(38000,65000,(float)ship.altitude));
            Vector3d aim=up*Math.Cos(turn*Math.PI/180)+east*Math.Sin(turn*Math.PI/180);
            throttle=1;
            if(upper && ship.orbit.ApA>80700)
            {
                aim=Vector3d.Exclude(up,ship.obt_velocity).normalized;
                double gap=Math.Sqrt(ship.mainBody.gravParameter/(ship.mainBody.Radius+84000))-
                           Vector3d.Exclude(up,ship.obt_velocity).magnitude;
                double acceleration=motor.maxThrust/ship.GetTotalMass();
                throttle=(ship.orbit.timeToAp<Math.Max(5,.60*gap/acceleration+4)||ship.verticalSpeed<0)
                    ? Mathf.Clamp((float)(gap/(1.5*acceleration)),.04f,1):0;
            }
            stick=FlightAttitude.Stick(ship,aim,false);
            maxQ=Math.Max(maxQ,ship.dynamicPressurekPa);
            if(Now>last){Log($"ASCENT {Now-start:F0}s {ship.altitude:F0} m {ship.srfSpeed:F0} m/s Ap {ship.orbit.ApA:F0} Pe {ship.orbit.PeA:F0} q {ship.dynamicPressurekPa:F1}");last=Now+16;}
            yield return Tick;
        }
        throttle=0;stick=Vector3.zero;
        double prop=PartOf(ship,"famSeaUpperTank").GetResourceMass();
        double mass=ship.GetTotalMass(),dv=365*9.80665*Math.Log(mass/(mass-prop));
        Need(upper&&dv>1180 && Math.Abs(landingFuel-PartOf(ship,Frame).GetResourceMass())<.005,"Heavy orbital transfer or landing reserve insufficient");
        Log($"ORBIT {ship.orbit.PeA:F0} x {ship.orbit.ApA:F0} m, upper {prop:F3} t and {dv:F0} m/s, peak q {maxQ:F1}, independent landing fuel {landingFuel:F3} t");
        Save("heavy-parking");
    }

    IEnumerator Descent()
    {
        // The supplied orbit carries the complete fairing, transfer stage, hall and landing frame.
        var body=ship.mainBody;
        Need(body.bodyName=="Mun" && Is(ship.rootPart,Hall),"Expected the wide polar delivery");
        yield return new WaitForSeconds(2);
        yield return Stage(2);
        yield return new WaitForSeconds(3);
        Need(ship.parts.Count(p=>Is(p,Spark))==4 && !ship.parts.Any(p=>Is(p,"famSeaHeavyCradle")) && !ship.rootPart.ShieldedFromAirstream,
             "The heavy cradle did not release all protected hall hardware");
        yield return Stage(1);
        var engines=ship.FindPartModulesImplementing<ModuleEngines>();
        Need(engines.Count==4 && engines.All(e=>e.EngineIgnited),"Four stock Sparks must ignite independently");
        Log($"SEPARATION {ship.parts.Count} hall parts, four bare stock Sparks, {LF(ship):F1} LF");
        var others=FlightGlobals.Vessels.Where(v=>v!=ship && v.Landed && v.mainBody==body).ToArray();
        Need(others.Length>=4,"The landing requires the populated Jamestown yard and repaired annex");
        var radar=FindObjectsOfType<MonoBehaviour>().Single(m=>m.GetType().FullName=="FAMSeasons.MunLandingGuidance");
        var fields=BindingFlags.NonPublic|BindingFlags.Instance;
        var instrument=PartOf(ship,"famLandingRadar").Modules.Cast<PartModule>().Single(m=>m.moduleName=="FAMLandingRadar");
        var menu=instrument.Events["OpenRadar"];
        Need(menu!=null && menu.guiActive,"Missing native LR-2 part menu");
        menu.Invoke();
        var latField=radar.GetType().GetField("latitude",fields);
        var lonField=radar.GetType().GetField("longitude",fields);
        var beacon=(Vessel)radar.GetType().GetField("target",fields).GetValue(radar);
        Need(beacon!=null && beacon.protoVessel.protoPartSnapshots.Any(p=>p.partName=="famJamestown"),"The new hall did not acquire the original Jamestown beacon");
        double latitude=(double)latField.GetValue(radar),longitude=(double)lonField.GetValue(radar);
        Log($"RADAR {beacon.vesselName} {latitude:F7},{longitude:F7}, {others.Length} parked facilities");
        var where=body.GetRelSurfaceNVector(latitude,longitude);
        double ground=body.pqsController.GetSurfaceHeight(where)-body.Radius;
        double start=Now,next=0,contactSpeed=0;
        bool savedApproach=false,savedFinal=false;
        while(!ship.Landed)
        {
            Need(ship.state!=Vessel.State.DEAD && Now-start<1100 && engines.All(e=>e.EngineIgnited),"The four-engine hall descent failed");
            var up=Up(ship);
            latitude=(double)latField.GetValue(radar);longitude=(double)lonField.GetValue(radar);
            ground=body.pqsController.GetSurfaceHeight(body.GetRelSurfaceNVector(latitude,longitude))-body.Radius;
            var velocity=Vector3d.Exclude(up,ship.srf_velocity);
            var offset=Vector3d.Exclude(up,body.GetWorldSurfacePosition(latitude,longitude,ground)-ship.GetWorldPos3D());
            double height=Math.Max(0,ship.radarAltitude-1.85);
            if(!savedApproach && height<1200){savedApproach=true;Save("heavy-approach");}
            if(!savedFinal && height<240){savedFinal=true;Save("heavy-final");}
            double gravity=body.gravParameter/Math.Pow(body.Radius+ship.altitude,2);
            double maximum=engines.Sum(e=>e.maxThrust)/ship.GetTotalMass();
            double down=-Math.Min(45,Math.Sqrt(.65*.65+1.25*height));
            if(offset.magnitude>3000&&height<3200)down=Math.Max(-3,down);
            if(height<40&&offset.magnitude>3)down=Math.Max(-.35,down);
            if(height<4)down=-.55;
            double needed=Math.Min(maximum,Math.Max(.10,gravity-velocity.sqrMagnitude/(body.Radius+ship.altitude)+
                .75*(down-ship.verticalSpeed)+(down> -44.9 && height>4?.55:0)));
            double speed=Math.Min(545,Math.Min(offset.magnitude*.19,Math.Sqrt(2*4.8*offset.magnitude)));
            var side=Vector3.ClampMagnitude((Vector3)((offset.normalized*speed-velocity)*.7),
                        (float)Math.Sqrt(Math.Max(0,maximum*maximum-needed*needed)));
            var force=up*needed+(Vector3d)side;
            stick=FlightAttitude.Stick(ship,force,false);
            if(height<1600 && Vector3d.Dot(up,force.normalized)>.85)
            {
                var east=Vector3d.Cross(up,body.transform.up).normalized;
                float roll=Vector3.SignedAngle(Vector3.ProjectOnPlane(ship.rootPart.transform.right,(Vector3)up),(Vector3)east,(Vector3)up);
                float rate=Vector3.Dot(ship.rootPart.rb.angularVelocity,ship.ReferenceTransform.up);
                stick.y=Mathf.Clamp(-4*(Mathf.Clamp(roll*Mathf.Deg2Rad*.8f,-.35f,.35f)-rate),-1,1);
            }
            throttle=Mathf.Clamp01((float)(force.magnitude/maximum*Math.Max(0,Vector3d.Dot(ship.ReferenceTransform.up,force.normalized))));
            if(height<4)contactSpeed=ship.srfSpeed;
            if(Now>next){Log($"DESCENT h {height:F1} miss {offset.magnitude:F0} v {ship.srfSpeed:F2} vertical {ship.verticalSpeed:F2} LF {LF(ship):F1}");next=Now+12;}
            yield return Tick;
        }
        throttle=0;stick=Vector3.zero;
        yield return new WaitForSeconds(30);
        Need(ship.Landed&&ship.srfSpeed<.5&&engines.Count==4&&Is(ship.rootPart,Hall),"The four-foot frame did not settle");
        Log($"TOUCHDOWN {contactSpeed:F2} m/s, {ship.latitude:F6}/{ship.longitude:F6}, {LF(ship):F1} LF still aboard, 30 s stable");
        foreach(var parked in others)
        {
            double clearance=Vector3d.Distance(body.GetWorldSurfacePosition(ship.latitude,ship.longitude,0),
                                              body.GetWorldSurfacePosition(parked.latitude,parked.longitude,0));
            Log($"CLEARANCE from {parked.vesselName}: {clearance:F1} m");
            Need(clearance>15,"The ten-part landed hall is too close to an occupied facility");
        }
        Save("heavy-landed");
    }

    static ModuleDockingNode Dock(Part host,string name) =>
        host.FindAttachNode(name).attachedPart.FindModuleImplementing<ModuleDockingNode>();

    static void WheelReport(Vessel v)
    {
        var wheels=v.FindPartModulesImplementing<ModuleWheelBase>();
        var command=v.FindPartModulesImplementing<ModuleCommand>().First();
        var saved=new ConfigNode("MODULE");command.Save(saved);
        Log($"REFERENCE {v.vesselName} {saved.GetValue("activeControlPointName")}, forward {v.rootPart.transform.InverseTransformDirection(v.ReferenceTransform.up):F3}, ground {v.rootPart.transform.InverseTransformDirection(v.ReferenceTransform.forward):F3}");
        Log($"WHEELS {v.vesselName} {v.situation}, mass {v.GetTotalMass():F2}, "+
            $"{wheels.Count(w=>w.Wheel.IsGrounded)}/{wheels.Count} loaded; "+
            string.Join(" ",wheels.Select(w=>$"{w.Wheel.IsGrounded}/{w.Wheel.LegacyWheelLoad:F2}")));
    }

    static string SteeredWheels(Vessel v)
    {
        return string.Join(" ",v.FindPartModulesImplementing<ModuleWheelSteering>().Select(w=>
        {
            var value=w.GetType().GetField("steerAngle",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
            return $"{w.part.flightID}:{Convert.ToSingle(value.GetValue(w)):F1}";
        }));
    }

    IEnumerator Approach(ModuleDockingNode source,ModuleDockingNode target)
    {
        var up=Up(ship);
        var approach=Vector3d.Exclude(up,-(Vector3d)target.nodeTransform.forward).normalized;
        Vector3d beginning=source.nodeTransform.position-target.nodeTransform.position;
        double start=Now,next=0,lastRange=beginning.magnitude;
        int sign=Vector3d.Dot(ship.ReferenceTransform.up,approach)>0 ? 1 : -1;
        bool backing=false;
        ship.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
        while(source.part.vessel!=target.part.vessel)
        {
            var displacement=(Vector3d)(target.nodeTransform.position-source.nodeTransform.position);
            double along=Vector3d.Dot(approach,displacement);
            var velocity=(Vector3d)(source.part.rb.GetPointVelocity(source.nodeTransform.position)-target.part.rb.GetPointVelocity(target.nodeTransform.position));
            double rate=Vector3d.Dot(approach,velocity);
            var cross=Vector3d.Exclude(approach,Vector3d.Exclude(up,displacement));
            var crossSpeed=Vector3d.Exclude(approach,Vector3d.Exclude(up,velocity));
            var heading=Vector3d.Exclude(up,(Vector3d)source.nodeTransform.forward).normalized;
            if(along<1.6 && cross.magnitude>.28)backing=true;
            if(along>5)backing=false;
            var lateral=backing ? -cross*.12 : cross/Math.Max(.9,Math.Abs(along)*.5)-crossSpeed*.9;
            var desiredHeading=(approach+Vector3.ClampMagnitude((Vector3)lateral,.31f)).normalized;
            float error=Vector3.SignedAngle((Vector3)heading,(Vector3)desiredHeading,(Vector3)up);
            float yawRate=Vector3.Dot(ship.rootPart.rb.angularVelocity,(Vector3)up)*Mathf.Rad2Deg;
            steer=(backing?-1:1)*sign*Mathf.Clamp(-.065f*error+.14f*yawRate,-.85f,.85f);
            var angular=ship.ReferenceTransform.InverseTransformDirection((Vector3)(up*(Mathf.Clamp(error*.07f,-.2f,.2f)-yawRate*Mathf.Deg2Rad)));
            stick=new Vector3(-5*angular.x,-4*angular.y,-4*angular.z);
            double speed=backing?-.45:Math.Max(.1,Math.Min(.40,along*.23));
            drive=sign*Mathf.Clamp((float)((speed-rate)*2.1),-.80f,.80f);
            if(Now>next){Log($"DRIVE {Now-start:F1}s gap {displacement.magnitude:F3} along {along:F3} cross {cross.magnitude:F3}, vertical {Vector3d.Dot(displacement,up):F3}, speed {rate:F2}, throttle {drive:F2}, yaw {error:F1}/{yawRate:F1}, steer {steer:F2}, angles {SteeredWheels(ship)}, {source.state}/{target.state}");next=Now+2;}
            Need(Now-start<140 && displacement.magnitude<lastRange+12,"The stock bogies did not align and capture");
            yield return Tick;
        }
        drive=steer=0;stick=Vector3.zero;
        source.part.vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        Need(Vector3d.Distance(source.nodeTransform.position,target.nodeTransform.position)<.30,
             "The saved KSP stock dock is displaced");
        Log($"DOCKED {source.part.flightID}/{target.part.flightID} {source.state}/{target.state}");
    }

    IEnumerator DriveWaypoint(Part chassis,Func<Vector3> position,double tolerance)
    {
        var up=Up(ship);
        var initial=Vector3d.Exclude(up,(Vector3d)(position()-chassis.transform.position));
        int direction=Vector3d.Dot(ship.ReferenceTransform.up,initial)>0 ? 1 : -1;
        double start=Now,next=0;
        while(true)
        {
            var offset=Vector3d.Exclude(up,(Vector3d)(position()-chassis.transform.position));
            var velocity=Vector3d.Exclude(up,ship.srf_velocity);
            if(offset.magnitude<tolerance && velocity.magnitude<.8)break;
            var motion=Vector3d.Exclude(up,ship.ReferenceTransform.up).normalized*direction;
            var desired=(offset-velocity*.6).normalized;
            float error=Vector3.SignedAngle((Vector3)motion,(Vector3)desired,(Vector3)up);
            float yawRate=Vector3.Dot(ship.rootPart.rb.angularVelocity,(Vector3)up)*Mathf.Rad2Deg;
            steer=direction*Mathf.Clamp(-.065f*error+.14f*yawRate,-.84f,.84f);
            var angular=ship.ReferenceTransform.InverseTransformDirection((Vector3)(up*(Mathf.Clamp(error*.06f,-.2f,.2f)-yawRate*Mathf.Deg2Rad)));
            stick=new Vector3(-5*angular.x,-4*angular.y,-4*angular.z);
            double speed=Math.Min(Math.Abs(error)>40?.45:.9,Math.Max(.14,offset.magnitude*.35));
            var along=Vector3d.Dot(velocity,motion);
            drive=direction*Mathf.Clamp((float)(1.3*(speed-along)),-.5f,.5f);
            ship.ActionGroups.SetGroup(KSPActionGroup.Brakes,velocity.magnitude>speed+.55);
            if(Now>next){Log($"WAYPOINT {Now-start:F0}s, {offset.magnitude:F2} m, speed {velocity.magnitude:F2}, angle {error:F1}/{yawRate:F1}, input {drive:F2}/{steer:F2}");next=Now+3;}
            Need(Now-start<240 && offset.magnitude<initial.magnitude+16,"The rover did not reach its outside maneuvering point");
            yield return Tick;
        }
        drive=steer=0;stick=Vector3.zero;ship.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        yield return new WaitForSeconds(.65f);
    }

    IEnumerator AlignOnGround(ModuleDockingNode source,ModuleDockingNode target,Vector3 lane,double tolerance)
    {
        var up=Up(ship);
        var forward=Vector3d.Exclude(up,(Vector3d)lane).normalized;
        double start=Now,next=0,fitTime=0,stoppedSince=0;
        var chassis=ship.parts.FirstOrDefault(p=>Is(p,Mover));
        var hall=target.part.vessel.parts.FirstOrDefault(p=>Is(p,Hall));
        var axleBoxes=ship.FindPartModulesImplementing<ModuleWheelBase>().SelectMany(w=>
            w.part.FindModelComponents<BoxCollider>().Where(c=>c.name=="suspensionBaseCollider")).ToArray();
        var wheelGround=typeof(ModuleWheelBase).GetField("gCollider",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
        var hallFloor=hall?.FindModelComponents<Collider>().First(c=>c.name=="Hull");
        bool retreat=false,corridorChecked=false,outerSaved=false,innerSaved=false;
        while(source.part.vessel!=target.part.vessel)
        {
            var offset=(Vector3d)(target.nodeTransform.position-source.nodeTransform.position);
            var horizontal=Vector3d.Exclude(up,offset);
            var velocity=(Vector3d)(source.part.rb.GetPointVelocity(source.nodeTransform.position)-target.part.rb.GetPointVelocity(target.nodeTransform.position));
            double along=Vector3d.Dot(forward,horizontal);
            var cross=horizontal-forward*along;
            var nose=Vector3d.Exclude(up,ship.ReferenceTransform.up).normalized;
            int sign=Vector3d.Dot(nose,forward)>0?1:-1;
            var heading=nose*sign;
            float lineAngle=Vector3.SignedAngle((Vector3)heading,(Vector3)forward,(Vector3)up);
            if(!retreat && along<4.8 && !corridorChecked)
            {
                if(Math.Abs(lineAngle)>5 || cross.magnitude>.115)retreat=true;
                else corridorChecked=true;
            }
            if(corridorChecked && !outerSaved && along<4.1){Save("transport-corridor");outerSaved=true;}
            if(corridorChecked && !innerSaved && along<2.66){Save("transport-foot-clearance");innerSaved=true;}
            if(chassis!=null && hall!=null && along<3.25 && along>.8 && Now>fitTime)
            {
                var axis=hall.transform.up;
                var tops=axleBoxes.Select(c=>c.ClosestPoint(c.bounds.center+axis*4)).ToArray();
                var hit=tops.Select(pt=>new{point=pt,closest=hallFloor.ClosestPoint(pt)}).OrderBy(p=>(p.point-p.closest).sqrMagnitude).First();
                var ground=string.Join(",",ship.FindPartModulesImplementing<ModuleWheelBase>().Select(w=>(wheelGround.GetValue(w) as Collider)?.name??"-"));
                var truckNormal=hall.transform.InverseTransformDirection(chassis.transform.up);
                Log($"UNDERFLOOR {Now:F3}, hall-local wheel top {hall.transform.InverseTransformPoint(hit.point):F4}, shell {hall.transform.InverseTransformPoint(hit.closest):F4}, actual gap {Vector3.Distance(hit.point,hit.closest):F3}, chassis {hall.transform.InverseTransformPoint(chassis.transform.position):F3}, pitch/roll normal {truckNormal:F4}, vertical {ship.verticalSpeed:F3}/{hall.vessel.verticalSpeed:F3}, ground {ground}");
                fitTime=Now+.035;
            }
            if(retreat && along>17){retreat=false;corridorChecked=false;}
            if(horizontal.magnitude<tolerance && velocity.magnitude<.15)break;
            double direction=retreat?-1:1;
            double look=retreat?3.0:Math.Max(.9,Math.Min(2.6,.65+along*.12));
            var pursuit=(forward*look+cross*direction).normalized;
            float error=Vector3.SignedAngle((Vector3)heading,(Vector3)pursuit,(Vector3)up);
            float yawRate=Vector3.Dot(ship.rootPart.rb.angularVelocity,(Vector3)up)*Mathf.Rad2Deg;
            steer=(float)direction*sign*Mathf.Clamp(-.065f*error+.14f*yawRate,-.84f,.84f);
            var angular=ship.ReferenceTransform.InverseTransformDirection((Vector3)(up*(Mathf.Clamp(error*.06f,-.2f,.2f)-yawRate*Mathf.Deg2Rad)));
            stick=new Vector3(-5*angular.x,-4*angular.y,-4*angular.z);
            double speed=retreat?-.65:Math.Min(along>5?.72:.34,Math.Max(-.2,along*.35));
            double rate=Vector3d.Dot(velocity,heading);
            drive=sign*Mathf.Clamp((float)(1.3*(speed-rate)),-.5f,.5f);
            ship.ActionGroups.SetGroup(KSPActionGroup.Brakes,velocity.magnitude>Math.Abs(speed)+.40);
            if(corridorChecked && along>.20 && along<3 && Math.Abs(rate)<.02 && Math.Abs(drive)>.15)
            {
                if(stoppedSince==0)stoppedSince=Now;
                if(Now-stoppedSince>14)
                {
                    Log($"Stationary against a physical obstruction at {along:F3} m; input {drive:F2}");
                    Save("transport-blocked");
                    throw new InvalidOperationException("The six powered wheels could not pass the obstruction");
                }
            }
            else stoppedSince=0;
            if(Now>=next){Log($"HAUL {Now-start:F1}s along {along:F3}, cross {cross.magnitude:F3}, rise {Vector3d.Dot(up,offset):F3}, speed {rate:F2}, input {drive:F2}, yaw {error:F1}/{yawRate:F1}, line {lineAngle:F1}, back {retreat}, steer {steer:F2}, angles {SteeredWheels(ship)}");next=Now+1.5;}
            Need(Now-start<380 && Math.Abs(Vector3d.Dot(up,offset))<12,"Stock wheel guidance did not reach the load");
            yield return Tick;
        }
        drive=steer=0;stick=Vector3.zero;
        source.part.vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        yield return new WaitForSeconds(.7f);
    }

    IEnumerator Lift(ModuleRoboticServoPiston piston,float extension)
    {
        var field=piston.Fields[nameof(piston.targetExtension)];
        float previous=piston.targetExtension;
        field.SetValue(extension,piston);
        field.uiControlFlight.onFieldChanged?.Invoke(field,previous);
        double start=Now;
        while(Math.Abs(piston.currentExtension-extension)>.015)
        {
            Need(Now-start<16,$"Loaded piston stopped at {piston.currentExtension:F3} instead of {extension:F3} m");
            yield return Tick;
        }
        Log($"LIFT {piston.currentExtension:F3}/{extension:F3} m under stock reaction forces");
    }

    IEnumerator Ground(bool pickupOnly)
    {
        foreach(var rover in FlightGlobals.VesselsLoaded.Where(v=>v.parts.Any(p=>Is(p,Works)||Is(p,Mover))))
            rover.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        yield return new WaitForSeconds(8);
        var works=VesselWith(Works);
        var junction=PartOf(works,Works);
        var baseHull=PartOf(VesselWith("famJamestown"),"famJamestown");
        var truck=VesselWith(Mover);
        var hall=VesselWith(Hall);
        var passage=PartOf(works,"famExpansionPassage");
        var worksPort=Dock(passage,"west");
        var original=baseHull.vessel.FindPartModulesImplementing<ModuleDockingNode>().Where(p=>p!=worksPort)
            .OrderBy(p=>Vector3.Distance(p.nodeTransform.position,worksPort.nodeTransform.position)).First();
        Log($"GEAR WORKS {works.parts.Count(p=>Is(p,"solarPanels5"))} stock panels, {works.parts.Count(p=>Is(p,"roverWheel1"))} M1s; truck {truck.parts.Count(p=>Is(p,"roverWheel1"))} M1s; hall {hall.parts.Count(p=>Is(p,Spark))} stock Sparks");
        Need(works.parts.Count(p=>Is(p,"solarPanels5"))==36 && (junction.vessel==baseHull.vessel || works.parts.Count(p=>Is(p,"roverWheel1"))==6) &&
             truck.parts.Count(p=>Is(p,"roverWheel1"))==6 && hall.parts.Count(p=>Is(p,Spark))==4,"Hardware count differs from the original assemblies");
        WheelReport(works);WheelReport(truck);
        foreach(var v in new[]{works,baseHull.vessel,truck,hall})
            Log($"SITE {v.vesselName} {v.latitude:F6}/{v.longitude:F6}, h {v.radarAltitude:F3}, {v.parts.Count} parts");
        Log($"PORTS works/original faces {Vector3.Dot(worksPort.nodeTransform.forward,original.nodeTransform.forward):F3}, forward navball {Vector3.Dot(works.ReferenceTransform.up,worksPort.nodeTransform.forward):F3}, gap {Vector3.Distance(worksPort.nodeTransform.position,original.nodeTransform.position):F3}");
        Save("works-before-dock");
        if(!pickupOnly)
        {
            if(junction.vessel!=baseHull.vessel){yield return SetPilot(works);yield return Approach(worksPort,original);}
            yield return new WaitForSeconds(2);
            Save("works-joined");
            if(junction.vessel.parts.Any(p=>Is(p,"roverWheel1")))junction.vessel.ActionGroups.ToggleGroup(KSPActionGroup.Custom08);
            yield return new WaitForSeconds(3);
            Need(!junction.vessel.parts.Any(p=>Is(p,"roverWheel1")),"The delivered temporary wheel bogies did not release on stock group 8");
            Save("works-parked");
        }
        var collar=Dock(PartOf(junction.vessel,"famExpansionCollar"),"east");
        yield return SetPilot(truck);
        var lift=PartOf(truck,Mover).FindModuleImplementing<ModuleRoboticServoPiston>();
        var moving=Dock(PartOf(truck,Mover),"top");
        var receiving=Dock(PartOf(hall,Frame),"pickup");
        var hallPart=PartOf(hall,Hall);
        var hallPort=Dock(hallPart,"west");
        var chassis=PartOf(truck,Mover);
        var lane=Vector3.ProjectOnPlane(hallPart.transform.forward,(Vector3)Up(ship)).normalized;
        if(Vector3.Dot(chassis.transform.position-receiving.nodeTransform.position,lane)<0)lane=-lane;
        foreach(var fitting in truck.parts)fitting.gameObject.AddComponent<ExpansionContactProbe>();
        if(moving.part.vessel!=receiving.part.vessel)
        {
            if(Vector3.ProjectOnPlane(chassis.transform.position-receiving.nodeTransform.position,(Vector3)Up(ship)).magnitude>4.5)
                yield return DriveWaypoint(chassis,()=>receiving.nodeTransform.position+lane*25,.38);
            Save("transporter-approach");
            yield return AlignOnGround(moving,receiving,-lane,.035);
            Save("transporter-under-frame");
            yield return Lift(lift,.21f);
            double until=Now+8;
            while(moving.part.vessel!=receiving.part.vessel&&Now<until)yield return Tick;
        }
        Need(moving.part.vessel==receiving.part.vessel,"Real upward and downward pickup Clamp-O-Trons failed to dock");
        yield return SetPilot(moving.part.vessel);
        var truckComputer=chassis.FindModuleImplementing<ModuleCommand>();
        truckComputer.SetControlPoint("forward");
        truckComputer.MakeReference();
        ship.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        yield return Tick;
        ship.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
        yield return Tick;
        ship.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        bool alreadyCarried=lift.currentExtension>.345f;
        var below=Vector3.Dot(hallPart.transform.position-chassis.transform.position,(Vector3)Up(ship));
        yield return Lift(lift,.37f);
        var rise=Vector3.Dot(hallPart.transform.position-chassis.transform.position,(Vector3)Up(ship))-below;
        Log($"PICKUP hall rose {rise:F3} m, six native wheel loads below the 9 t hall");
        WheelReport(ship);
        Need(alreadyCarried || rise>.06,"The lift completed its stroke without actually raising the hall");
        Save("hall-carried");
        if(pickupOnly)
        {
            Vector3d initial=bodyPosition(hallPart);
            ship.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
            double since=Now;
            while(Vector3d.Distance(initial,bodyPosition(hallPart))<3)
            {
                Need(Now-since<25,"The loaded wheels did not transport the hall");
                drive=.3f;yield return Tick;
            }
            drive=0;ship.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
            yield return new WaitForSeconds(2);
            Need(hallPart.vessel==moving.part.vessel,"The hall escaped the pickup during its drive");
            Save("hall-carried-three-metres");
            yield break;
        }
        var up=(Vector3)Up(ship);
        var targetFace=Vector3.ProjectOnPlane(-collar.nodeTransform.forward,up).normalized;
        var currentFace=Vector3.ProjectOnPlane(hallPort.nodeTransform.forward,up).normalized;
        var turn=Quaternion.AngleAxis(Vector3.SignedAngle(currentFace,targetFace,up),up);
        var finalChassis=collar.nodeTransform.position+turn*(chassis.transform.position-hallPort.nodeTransform.position);
        var finalDirection=Vector3.ProjectOnPlane(turn*ship.ReferenceTransform.up,up).normalized;
        if(Vector3.Dot(chassis.transform.position-finalChassis,finalDirection)<0)finalDirection=-finalDirection;
        var stagingPoint=finalChassis-collar.nodeTransform.position;
        yield return DriveWaypoint(chassis,()=>collar.nodeTransform.position+stagingPoint+finalDirection*24,.45);
        Save("hall-berth-approach");
        yield return AlignOnGround(hallPort,collar,-finalDirection,.08);
        yield return Lift(lift,.21f);
        double deadline=Now+9;
        while(hallPort.part.vessel!=collar.part.vessel&&Now<deadline)yield return Tick;
        Need(hallPort.part.vessel==collar.part.vessel,"The lowered hall did not make its genuine stock working berth");
        Save("hall-joined");
        var release=new[]{moving.Events["Undock"],receiving.Events["Undock"]}.FirstOrDefault(e=>e!=null&&e.active);
        Need(release!=null,"The captured pickup does not expose a stock Undock action");
        release.Invoke();yield return new WaitForSeconds(1);
        Need(moving.part.vessel!=hallPort.part.vessel && collar.part.vessel==baseHull.vessel,"The stock release lost a permanent field joint");
        yield return SetPilot(moving.part.vessel);
        yield return Lift(lift,0);
        yield return DriveWaypoint(chassis,()=>receiving.nodeTransform.position+finalDirection*8.5f,.3);
        yield return new WaitForSeconds(4);
        Need(baseHull.vessel==hallPart.vessel,"The power hall separated from the original habitat");
        Save("expansion-assembled");
        if(FlightGlobals.VesselsLoaded.Any(v=>v.parts.Any(p=>Is(p,"famAnnex"))))
        {
            yield return Staff(true);
            yield return new WaitForSeconds(3);
            var objective=FindObjectsOfType<ScenarioModule>().Single(m=>m.GetType().Name=="FAMScenarioObjectives");
            var record=new ConfigNode("SCENARIO");objective.OnSave(record);
            Need(record.GetValue("completed")=="5","The native expansion checklist did not commission the finished, staffed outpost");
            Save("expansion-commissioned");
        }
    }

    static Vector3d bodyPosition(Part part) =>
        part.vessel.mainBody.GetRelSurfacePosition(part.vessel.latitude,part.vessel.longitude,part.vessel.altitude);
}
