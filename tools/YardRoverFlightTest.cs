// Native test pilot for the individual Jamestown freight contract. Only stock flight inputs,
// PAW piston sliders, docking actions and saved checkpoints move the supplied flight parts.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Expansions.Serenity;
using FAMSeasons;
using UnityEngine;
using ModuleWheels;

public sealed partial class CareerOfferSmoke
{
    static readonly WaitForFixedUpdate YardTick = new WaitForFixedUpdate();

    static void LogPolarPanel(ModuleDeployableSolarPanel panel)
    {
        var sensor=panel.part.FindModelTransform(panel.raycastTransformName) ??
                   panel.part.FindModelTransform(panel.secondaryTransformName) ?? panel.part.FindModelTransform("suncatcher");
        Need(sensor!=null,"Missing native OX-STAT suncatcher");
        var towards=(Vector3)(Planetarium.fetch.Sun.position-(Vector3d)sensor.position).normalized;
        var blocks=Physics.RaycastAll(sensor.position+towards*.002f,towards,3000,~0,QueryTriggerInteraction.Ignore)
            .OrderBy(x=>x.distance).Where(x=>x.collider.GetComponentInParent<Part>()!=panel.part).Take(4);
        var fields=panel.Fields.Cast<BaseField>().Where(f=>f.guiActive).Select(f=>f.name+"="+f.GetValue(panel));
        Debug.Log(Tag+$"Polar OX-STAT: Sun dots R/U/F " +
            $"{Vector3.Dot(sensor.right,towards):F3}/{Vector3.Dot(sensor.up,towards):F3}/{Vector3.Dot(sensor.forward,towards):F3}, " +
            string.Join(", ",fields.ToArray())+", shadows "+string.Join(", ",blocks.Select(h=>
            $"{h.collider.GetComponentInParent<Part>()?.partInfo.name}/{h.collider.name} at {h.distance:F2} m").ToArray()));
    }

    static IEnumerator DrivePolarTractor(string folder)
    {
        yield return new WaitForSeconds(3);
        var tractor=FlightGlobals.ActiveVessel.rootPart;
        var habitat=FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).Single(p=>p.partInfo.name=="famJamestown");
        var truck=tractor.vessel;
        var panels=truck.FindPartModulesImplementing<ModuleDeployableSolarPanel>();
        Need(panels.Count==3 && panels.All(panel=>panel.part.partInfo.name=="solarPanels5") && truck.IsControllable,
            "The tractor needs three stock OX-STATs and local control");
        using(var rig=new YardDriver(tractor,habitat,folder))
        {
            double latitude=truck.latitude, longitude=truck.longitude;
            rig.Operation="freestanding-tractor";
            yield return rig.Drive(rig.HerePlus(rig.Nose*8),.6f,.68f);
            rig.Stop();
            double travelled=SeasonTwoFlightLog.Distance(truck,latitude,longitude);
            double before=Total(truck,"ElectricCharge");
            yield return new WaitForSeconds(25);
            double after=Total(truck,"ElectricCharge");
            foreach(var panel in panels) LogPolarPanel(panel);
            double flow=panels.Sum(panel=>panel.flowRate);
            Debug.Log(Tag+$"Polar tractor drove {travelled:F2} m with {truck.CurrentControlLevel}. " +
                $"Parked OX-STAT output {flow:F4} EC/s, batteries {before:F3} to {after:F3} EC.");
            Need(travelled>7 && flow>0 && after>before,"The polar tractor must drive and recharge while parked");
        }
    }
    static bool YardMated(ModuleDockingNode a, ModuleDockingNode b) => a.otherNode==b && b.otherNode==a && a.vessel==b.vessel;
    static void YardTrace(string text) => Debug.Log(Tag+"[yard rover] "+text);

    sealed class YardDriver : IDisposable
    {
        internal readonly Part Tractor, Habitat;
        readonly string folder;
        Vessel controlled;
        float throttle,steer;
        internal Func<bool> Capture;
        internal string Operation="setup";
        internal YardDriver(Part tractor,Part habitat,string save) { Tractor=tractor; Habitat=habitat; folder=save; }
        internal Vector3 Up => (Tractor.vessel.GetWorldPos3D()-Tractor.vessel.mainBody.position).normalized;
        internal Vector3 Flat(Vector3 v) => Vector3.ProjectOnPlane(v,Up);
        internal Vector3 Nose => Flat(-Tractor.transform.forward).normalized;
        Vector3 East => Flat(Habitat.transform.right).normalized;
        Vector3 North => Vector3.Cross(East,Up).normalized;
        Vector2 Map(Vector3 point) { var d=point-Habitat.transform.position;return new Vector2(Vector3.Dot(d,East),Vector3.Dot(d,North)); }
        Vector3 World(Vector2 point) => Habitat.transform.position+East*point.x+North*point.y;
        static double UT => Planetarium.GetUniversalTime();
        internal void Save(string key) { GamePersistence.SaveGame("yard-"+key,folder,SaveMode.OVERWRITE); YardTrace("Saved yard-"+key); }
        void Input(FlightCtrlState controls) { controls.wheelThrottle=throttle;controls.wheelSteer=steer;controls.mainThrottle=0; }
        internal void Stop()
        {
            throttle=steer=0;
            if(Tractor!=null && Tractor.vessel!=null) Tractor.vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        }
        public void Dispose() { Stop(); if(controlled!=null) controlled.OnFlyByWire-=Input; }
        internal IEnumerator Control()
        {
            double deadline=Time.realtimeSinceStartup+22,nextSwitch=0;
            // Stock can select the opposite vessel more than once while finishing an undock.
            // Re-read the owner of the actual tractor instead of retaining the retired vessel.
            Vessel v;
            while(true) {
                v=Tractor.vessel;
                if(controlled!=v) { if(controlled!=null) controlled.OnFlyByWire-=Input;controlled=v;controlled.OnFlyByWire+=Input; }
                if(FlightGlobals.ActiveVessel==v && !v.packed) break;
                if(Time.realtimeSinceStartup>=deadline) break;
                if(FlightGlobals.ActiveVessel!=v && Time.realtimeSinceStartup>=nextSwitch) {
                    FlightGlobals.SetActiveVessel(v);nextSwitch=Time.realtimeSinceStartup+1;
                }
                yield return YardTick;
            }
            var command=Tractor.FindModuleImplementing<ModuleCommand>();
            command.SetControlPoint("forward");command.MakeReference();
            v.Autopilot.Disable();v.ActionGroups.SetGroup(KSPActionGroup.SAS,false);
            // Docking selects a new vessel before CommNet finishes rebuilding its control path.
            while(!v.IsControllable && Time.realtimeSinceStartup<deadline) yield return YardTick;
            if(!v.IsControllable) YardFreightDiagnostics.Record(Tractor,Habitat,true);
            if(FlightGlobals.ActiveVessel!=v || v.packed || !v.IsControllable)
                Fail($"Could not select the tractor: active={FlightGlobals.ActiveVessel?.vesselName}, expected={v.vesselName}, packed={v.packed}, link={v.CurrentControlLevel}");
        }
        internal void Report(string context)
        {
            var v=Tractor.vessel;
            var motors=v.FindPartModulesImplementing<ModuleWheelMotor>();
            var wheels=v.FindPartModulesImplementing<ModuleWheelBase>();
            var lifts=string.Join(",",v.FindPartModulesImplementing<ModuleRoboticServoPiston>().Where(p=>p.part==Tractor || p.part.partInfo.name=="famExpansionHoist").Select(p=>$"{p.currentExtension:F3}/{p.targetExtension:F3}"));
            YardTrace($"{Operation} {context}, stock input {v.ctrlState.wheelThrottle:F2}/{v.ctrlState.wheelSteer:F2}, active motors {motors.Count(m=>m.motorEnabled)}, grounded {wheels.Count(w=>w.Wheel!=null && w.Wheel.IsGrounded)}/{wheels.Count}, brakes {v.ActionGroups[KSPActionGroup.Brakes]}, speed {v.srfSpeed:F2} m/s, {Total(v,"ElectricCharge"):F1} EC, pistons {lifts}");
            if(Operation=="hall-pickup" && v.parts.Any(p=>p.partInfo.name=="famExpansionHall"))
            {
                var hall=v.parts.First(p=>p.partInfo.name=="famExpansionHall");
                float height(Part p) => Vector3.Dot(p.transform.position-YardSoil(p.transform.position,Up,30).point,Up);
                var stock=wheels.Select(w=>{
                    var brake=w.part.FindModuleImplementing<ModuleWheelBrakes>();
                    var spring=w.part.FindModuleImplementing<ModuleWheelSuspension>();
                    var wheel=w.wheelColliderHost?.GetComponentInChildren<WheelCollider>();
                    string hit=wheel!=null && wheel.GetGroundHit(out WheelHit ground) ? ground.collider.name : "-";
                    return $"{brake.brakeInput:F1}/{spring.suspCompression:F2}/{hit}";
                });
                YardTrace($"Hall/tractor origins {height(hall):F3}/{height(Tractor):F3} m above soil; wheel brake/compression/hit {string.Join(", ",stock.ToArray())}");
            }
        }
        internal void Fail(string reason) { Report(reason);Stop();Save("stopped-"+Operation);throw new InvalidOperationException(reason); }
        // Body-relative coordinates keep waypoints valid as KSP shifts the floating origin.
        internal Func<Vector3> HerePlus(Vector3 offset)
        {
            var p=Map(Tractor.transform.position+offset);return ()=>World(p);
        }
        internal Vector3 TractorAt(Vector3 destination,Vector3 heading,Vector3 fitting)
        {
            var to=Flat(heading).normalized;
            var yaw=Quaternion.AngleAxis(Vector3.SignedAngle(Nose,to,Up),Up);
            return destination-yaw*Flat(fitting-Tractor.transform.position);
        }
        // Pursue a waypoint freely, or enter along a specified final heading. Negative gear backs
        // out of a mated load, where the boom has to clear before the next turn is possible.
        internal IEnumerator Drive(Func<Vector3> target,float tolerance,float speed,Func<Vector3> facing=null,int gear=1)
        {
            yield return Control();
            var v=Tractor.vessel;double start=UT, next=UT, moving=UT;
            Vector2 previous=Map(Tractor.transform.position);
            float original=Flat(target()-Tractor.transform.position).magnitude;
            int startingParts=v.parts.Count;
            bool reverseAlign=false,backToTurn=false;
            float turnRadius=v.parts.Any(p=>p.partInfo.name=="famExpansionHoist" || p.partInfo.name=="famExpansionHall") ? 10 : 5;
            YardTrace($"{Operation} driving from {previous:F1} to {Map(target()):F1} in habitat coordinates, " +
                      (facing==null ? "free heading" : $"final heading {Vector3.SignedAngle(Nose,Flat(facing()),Up):F1}° from the nose"));
            v.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
            try {
                while(Capture==null || !Capture()) {
                    if(v.parts.Count<startingParts) Fail("The rover lost a part on the approach");
                    var delta=Flat(target()-Tractor.transform.position);float distance=delta.magnitude;
                    if(distance<=tolerance && (facing==null || Vector3.Angle(Nose,Flat(facing()))<6)) break;
                    var nose=Nose;int sign=gear;
                    Vector3 course=delta.normalized;
                    if(facing==null) {
                        // When the waypoint lies inside the turn circle, reverse with
                        // opposite lock to face it, then finish the approach forward.
                        float bearing=Vector3.Angle(nose*gear,course);
                        if(!backToTurn && bearing>26 &&
                           distance<2*turnRadius*Mathf.Sin(Mathf.Min(bearing,90)*Mathf.Deg2Rad)) backToTurn=true;
                        if(backToTurn && (bearing<15 || distance>turnRadius*2.6f)) backToTurn=false;
                        if(backToTurn) { sign=-gear;course=-course; }
                    } else {
                        var lane=Flat(facing()).normalized*gear;
                        float along=Vector3.Dot(delta,lane);var cross=delta-along*lane;
                        float lineError=Vector3.Angle(nose,gear*lane);
                        if(!reverseAlign && along<1.6f && (cross.magnitude>.18f || lineError>8)) reverseAlign=true;
                        if(reverseAlign && (gear<0 ? along>6 :
                            along>23 || along>10 && cross.magnitude<.8f && lineError<11)) reverseAlign=false;
                        if(along<-.18f || reverseAlign) sign=-gear;
                        float look=Mathf.Clamp(Mathf.Abs(along)*.48f,.65f,3.8f);
                        course=(lane*look+Vector3.ClampMagnitude(cross*(reverseAlign?-1:1),look*.62f)).normalized;
                        if(sign!=gear) course=-course;
                    }
                    float angle=Vector3.SignedAngle(nose*sign,course,Up);
                    float yaw=Vector3.Dot(Tractor.rb.angularVelocity,Up)*Mathf.Rad2Deg;
                    steer=sign*Mathf.Clamp(-angle*.077f+yaw*.13f,-.95f,.95f);
                    float cruise=Mathf.Min(speed,Mathf.Max(.12f,distance*.4f));
                    if(Mathf.Abs(angle)>35 || reverseAlign || backToTurn) cruise=Mathf.Min(cruise,.68f);
                    // A loaded dock or wheel contact can leave stock surface velocity
                    // lagging the chassis. Use measured ground progress to detect a stall.
                    float actual=UT-moving>2.5 ? 0 : Vector3.Dot((Vector3)v.srf_velocity,nose);
                    throttle=Mathf.Clamp((sign*cruise-actual)*1.8f+sign*.085f,-.9f,.9f);
                    if(v.srfSpeed>cruise+.60f && v.srfSpeed>1) v.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
                    else v.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
                    if(UT>=next) {
                        Report($"range {distance:F2}, steering error {angle:F1}, reverse alignment {reverseAlign}");
                        if(Operation=="rig-hoist" && facing!=null && tolerance<.1f && distance<3)
                            YardHitchHeight(Tractor,YardPart("famExpansionHoist"));
                        next=UT+8;
                    }
                    var now=Map(Tractor.transform.position);
                    if((now-previous).magnitude>.20f) { previous=now;moving=UT; }
                    if(UT-moving>32 || UT-start>Math.Max(120,original/.35+90))
                    {
                        foreach(var neighbour in FlightGlobals.VesselsLoaded.Where(other=>other!=v && !other.packed &&
                                    Flat(other.rootPart.transform.position-Tractor.transform.position).magnitude<11))
                            YardFreightDiagnostics.CrossContacts(v,neighbour);
                        Fail("Stopped short of the driving waypoint");
                    }
                    yield return YardTick;
                    if(v!=Tractor.vessel) { if(Capture!=null && Capture()) break;Fail("Unexpected stock docking or separation during drive"); }
                }
            } finally { Stop(); }
            yield return new WaitForSeconds(.35f);
        }

        internal IEnumerator BackClear(float metres)
        {
            yield return Control();
            var vessel=Tractor.vessel;
            var start=Map(Tractor.transform.position);
            var heading=Nose;
            double deadline=UT+48;
            vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
            try
            {
                while((Map(Tractor.transform.position)-start).magnitude<metres)
                {
                    if(UT>deadline || Tractor.vessel!=vessel) Fail("The jib did not back away from the released berth");
                    float yaw=Vector3.Dot(Tractor.rb.angularVelocity,Up)*Mathf.Rad2Deg;
                    float error=Vector3.SignedAngle(Nose,heading,Up);
                    steer=Mathf.Clamp(.025f*error-.07f*yaw,-.45f,.45f);
                    float speed=Vector3.Dot((Vector3)vessel.srf_velocity,Nose);
                    throttle=Mathf.Clamp((-.55f-speed)*1.8f-.085f,-.9f,0f);
                    yield return YardTick;
                }
            }
            finally { Stop(); }
            yield return new WaitForSeconds(.35f);
        }
        struct Obstacle { internal Vector2 Position; internal float Radius; }
        static bool Clear(Vector2 a,Vector2 b,List<Obstacle> blocked)
        {
            var span=b-a;float length=span.sqrMagnitude;
            if(length<.0001f) return true;
            foreach(var o in blocked) {
                var d=o.Position-a;float t=Mathf.Clamp01(Vector2.Dot(d,span)/length);
                if((d-span*t).sqrMagnitude<o.Radius*o.Radius) return false;
            }
            return true;
        }
        internal IEnumerator Transit(Func<Vector3> target)
        {
            var from=Map(Tractor.transform.position);var to=Map(target());
            bool hasTool=Tractor.vessel.parts.Any(p=>p.partInfo.name=="famExpansionHoist" || p.partInfo.name=="famExpansionHall");
            var obstacles=new List<Obstacle>();
            foreach(var v in FlightGlobals.VesselsLoaded.Where(v=>v!=Tractor.vessel && v.Landed && !v.packed)) {
                foreach(var p in v.parts) {
                    string k=p.partInfo.name;
                    float radius=k=="famExpansionHall"||k=="famJamestown"||k=="famYardFreightLander"?4.7f:
                        k=="famExpansionHoist"?4.8f:k=="famExpansionLab"||k=="famExpansionJunction"?3f:
                        k=="famExpansionPassage"||k=="famExpansionElbow"||k=="famExpansionCollar"||k=="famExpansionCrown"?2.3f:
                        k=="famJamestownAnnex"||k.Contains("LSAM")&&p.CrewCapacity>0?4f:0;
                    if(radius==0) continue;
                    Vector2 pos=Map(p.transform.position);radius+=hasTool?6.0f:3.0f;
                    // Final approach and departure use a separately oriented lane inside these protection circles.
                    if((from-pos).magnitude<radius+.25f || (to-pos).magnitude<radius+.25f) continue;
                    obstacles.Add(new Obstacle{Position=pos,Radius=radius});
                }
            }
            if(!Clear(from,to,obstacles)) {
                var nodes=new List<Vector2>{from,to};
                foreach(var o in obstacles) for(int i=0;i<12;i++) {
                    float a=2*Mathf.PI*i/12;var p=o.Position+(o.Radius/Mathf.Cos(Mathf.PI/12)+1)*new Vector2(Mathf.Cos(a),Mathf.Sin(a));
                    if(obstacles.All(x=>(p-x.Position).magnitude>x.Radius+.05f)) nodes.Add(p);
                }
                var distance=Enumerable.Repeat(float.PositiveInfinity,nodes.Count).ToArray();var done=new bool[nodes.Count];
                var parent=Enumerable.Repeat(-1,nodes.Count).ToArray();distance[0]=0;
                for(int n=0;n<nodes.Count;n++) {
                    int best=-1;
                    for(int i=0;i<nodes.Count;i++) if(!done[i] && (best<0 || distance[i]<distance[best])) best=i;
                    if(best<0 || best==1 || float.IsInfinity(distance[best])) break;
                    done[best]=true;
                    for(int j=0;j<nodes.Count;j++) if(!done[j]) {
                        float cost=distance[best]+Vector2.Distance(nodes[best],nodes[j]);
                        if(cost<distance[j] && Clear(nodes[best],nodes[j],obstacles)) { distance[j]=cost;parent[j]=best; }
                    }
                }
                if(parent[1]<0) Fail("No unobstructed route between the parked flight hardware");
                var route=new Stack<Vector2>();for(int i=parent[1];i>0;i=parent[i]) route.Push(nodes[i]);
                foreach(var via in route) { Vector2 waypoint=via;yield return TransitLeg(()=>World(waypoint),1.2f,1.15f); }
            }
            yield return TransitLeg(target,1f,1.2f);
        }

        IEnumerator TransitLeg(Func<Vector3> target,float tolerance,float speed)
        {
            var course=Flat(target()-Tractor.transform.position);
            // Back down an open lane if a turn with the long jib would swing the load across it.
            bool reverse=Vector3.Dot(course.normalized,Nose)<-.5f;
            return Drive(target,tolerance,reverse?Mathf.Min(.9f,speed):speed,null,reverse?-1:1);
        }

        internal IEnumerator EnterLane(Func<Vector3> gate,Func<Vector3> heading)
        {
            var forward=Flat(heading()).normalized;
            var across=Vector3.Cross(Up,forward);
            var delta=Flat(Tractor.transform.position-gate());
            float along=Vector3.Dot(delta,forward);
            float lateral=Vector3.Dot(delta,across);
            // Give the loaded tractor a straight lead-in if it arrives at an angle.
            // A free-heading intercept at the gate leaves too little room to correct yaw.
            if(along>-13 || Math.Abs(lateral)>4 || Vector3.Angle(Nose,forward)>18) {
                var side=Vector3.Dot(delta,across)>=0 ? across : -across;
                if(along>-13) yield return Transit(()=>gate()-forward*29+side*10);
                yield return Transit(()=>gate()-forward*20);
            }
            yield return Drive(gate,.45f,.85f,heading);
        }
    }

    static IEnumerator YardStroke(YardDriver rig,ModuleRoboticServoPiston piston,float extension)
    {
        float target=Mathf.Clamp(extension,piston.softMinMaxExtension.x,piston.softMinMaxExtension.y);
        var distance=Math.Abs(piston.currentExtension-target);SetLift(piston,target);
        double until=Planetarium.GetUniversalTime()+12+distance/.035;
        while(Math.Abs(piston.currentExtension-target)>.025 && Planetarium.GetUniversalTime()<until) yield return YardTick;
        if(Math.Abs(piston.currentExtension-target)>.040) rig.Fail($"Stock piston stalled at {piston.currentExtension:F3} of {target:F3} m");
    }

    static IEnumerator YardSeparate(YardDriver rig,ModuleDockingNode a,ModuleDockingNode b,
                                    ModuleRoboticServoPiston piston,float clear)
    {
        Need(YardMated(a,b),"Expected original stock joint before release during "+rig.Operation);
        var action=new[]{a.Events["Undock"],b.Events["Undock"]}.FirstOrDefault(e=>e!=null && e.active);
        Need(action!=null,"Stock Undock event unavailable during "+rig.Operation);
        action.Invoke();SetLift(piston,clear);
        double stop=Planetarium.GetUniversalTime()+12;
        while(a.vessel==b.vessel && Planetarium.GetUniversalTime()<stop) yield return YardTick;
        if(a.vessel==b.vessel) rig.Fail("Stock Undock did not free the tractor");
        yield return rig.Control();yield return YardStroke(rig,piston,clear);
    }

    static IEnumerator YardAlign(YardDriver rig,ModuleDockingNode source,ModuleDockingNode target,
                                 Func<Vector3> heading,float standOff=0)
    {
        Func<Vector3> centre=()=>rig.TractorAt(target.nodeTransform.position+target.nodeTransform.forward*standOff,
                                                heading(),source.nodeTransform.position);
        var nose=rig.Flat(heading()).normalized;
        var offset=rig.Flat(centre()-rig.Tractor.transform.position);
        float along=Vector3.Dot(offset,nose);
        if(along<0 || along>6 || (offset-along*nose).magnitude>.20f || Vector3.Angle(rig.Nose,nose)>4) {
            yield return rig.EnterLane(()=>centre()-rig.Flat(heading()).normalized*14,heading);
            yield return rig.Drive(()=>centre()-rig.Flat(heading()).normalized*5,.32f,.68f,heading);
        }
        if(rig.Operation=="rig-hoist") rig.Save("jib-approach");
        yield return rig.Drive(centre,.072f,.32f,heading);
    }

    static void YardHitchHeight(Part tractor,Part jib)
    {
        var table=YardPort(tractor,"top").nodeTransform;
        var socket=YardPort(jib,"tractor").nodeTransform;
        var up=(Vector3)(tractor.transform.position-tractor.vessel.mainBody.position).normalized;
        float height(Vector3 point) => Vector3.Dot(point-YardSoil(point,up,120).point,up);
        var offset=jib.transform.InverseTransformVector(table.position-socket.position);
        YardTrace($"Hitch table/socket {height(table.position):F3}/{height(socket.position):F3} m above soil, " +
            $"origins {height(tractor.transform.position):F3}/{height(jib.transform.position):F3}, offset {offset.ToString("F3")}, " +
            $"brakes {tractor.vessel.ActionGroups[KSPActionGroup.Brakes]}/{jib.vessel.ActionGroups[KSPActionGroup.Brakes]}");
        YardFreightDiagnostics.CrossContacts(tractor.vessel,jib.vessel);
    }

    static IEnumerator YardCapture(YardDriver rig,ModuleRoboticServoPiston piston,ModuleDockingNode source,
                                   ModuleDockingNode target,Func<Vector3> heading,bool roofPickup,float nominal,
                                   bool inLane=false)
    {
        if(YardMated(source,target)) yield break;
        float approachHeight=roofPickup?nominal+.32f:0;
        yield return YardStroke(rig,piston,approachHeight);
        rig.Capture=()=>YardMated(source,target);
        try {
            if(inLane)
                yield return rig.Drive(()=>rig.TractorAt(target.nodeTransform.position,heading(),source.nodeTransform.position),
                    .072f,.32f,heading);
            else
            {
                float planar=rig.Flat(target.nodeTransform.position-source.nodeTransform.position).magnitude;
                if(roofPickup && planar>.13f && planar<1.6f) yield return rig.BackClear(8);
                yield return YardAlign(rig,source,target,heading);
            }
            for(int attempt=0;attempt<3 && !YardMated(source,target);attempt++) {
                var delta=target.nodeTransform.position-source.nodeTransform.position;
                float slide=Vector3.Dot(delta,piston.part.transform.up);
                float setting=Mathf.Clamp(piston.currentExtension+slide,piston.softMinMaxExtension.x,piston.softMinMaxExtension.y);
                YardTrace($"{rig.Operation} vertical capture: actual gap {delta.magnitude:F3}, planar {rig.Flat(delta).magnitude:F3}, servo {setting:F3} m, axes {Vector3.Dot(source.nodeTransform.forward,target.nodeTransform.forward):F3}");
                // Leave the servo powered and allow the native acquire spring to pull the two faces together.
                SetLift(piston,setting);double stop=Planetarium.GetUniversalTime()+10;
                while(!YardMated(source,target) && Planetarium.GetUniversalTime()<stop) yield return YardTick;
                if(!YardMated(source,target) && !roofPickup)
                    yield return rig.Drive(()=>rig.TractorAt(target.nodeTransform.position,heading(),source.nodeTransform.position),.045f,.20f,heading);
                if(!YardMated(source,target) && roofPickup &&
                   rig.Flat(target.nodeTransform.position-source.nodeTransform.position).magnitude>.14f)
                {
                    // Clear the roof before driving out of a partial magnetic capture.
                    yield return YardStroke(rig,piston,Mathf.Max(approachHeight,piston.currentExtension+.29f));
                    yield return rig.BackClear(8);
                    yield return YardAlign(rig,source,target,heading);
                }
            }
        } finally { rig.Capture=null; }
        if(!YardMated(source,target)) rig.Fail($"Capture failed: {source.state}/{target.state}, distance {Vector3.Distance(source.nodeTransform.position,target.nodeTransform.position):F3}");
        yield return rig.Control();yield return new WaitForSeconds(1.4f);
        rig.Report($"Native capture {source.part.flightID}/{target.part.flightID}");
    }

    static bool YardCarried(SeasonTwoFlightLog ledger,string role)
    {
        var saved=new ConfigNode();ledger.Save(saved);
        return saved.GetNode("YARD_ASSEMBLY")?.GetValues("carried").Contains(role)==true;
    }

    static IEnumerator YardBerth(YardDriver rig,ModuleRoboticServoPiston piston,ModuleDockingNode source,
                                 ModuleDockingNode target,ModuleDockingNode grip,string role,SeasonTwoFlightLog ledger)
    {
        bool vertical=role=="crown";
        var cargo=source.part;
        var axis=rig.Flat(source.nodeTransform.forward);
        float relativeYaw=vertical?0:Vector3.SignedAngle(axis,rig.Nose,rig.Up);
        // If the hall was entered on its north/south aisle its pressurized port faces sideways.
        // Along that tangential approach leave a small axial gap for stock magnetic capture.
        Func<Vector3> facing=()=>vertical ? rig.Flat(YardPart("famExpansionJunction").transform.forward).normalized :
            Quaternion.AngleAxis(relativeYaw,rig.Up)*rig.Flat(-target.nodeTransform.forward).normalized;
        bool setDown=role!="passage";
        float gap=vertical?.34f:setDown?.23f:.055f;
        Func<Vector3> releaseOffset=()=>vertical ? -facing()*gap : target.nodeTransform.forward*gap;
        Func<Vector3> centre=()=>rig.TractorAt(target.nodeTransform.position+releaseOffset(),
                                                facing(),source.nodeTransform.position);
        var approach=rig.Flat(centre()-rig.Tractor.transform.position);
        float lead=Vector3.Dot(approach,facing());
        bool linedUp=lead>=0 && lead<6 && (approach-lead*facing()).magnitude<.20f && Vector3.Angle(rig.Nose,facing())<5;
        if(!linedUp) yield return rig.EnterLane(()=>centre()-facing()*17,facing);
        Need(Vessel.GetDominantVessel(rig.Habitat.vessel,rig.Tractor.vessel)==rig.Habitat.vessel,
            $"Jamestown must keep stock docking priority over the handler ({rig.Habitat.vessel.vesselType}/{rig.Tractor.vessel.vesselType})");
        // The shipping grip proves a real drive. Read the persisted receipt while the load is still on the tool.
        string phase=YardProgress.Phases[2+Array.IndexOf(YardProgress.Roles,role)];
        ledger.Check(phase);
        if(!YardCarried(ledger,role)) {
            // Nearby pads or a resumed pickup can start near the usual approach lane.
            yield return rig.Drive(rig.HerePlus(-rig.Nose*5),.30f,.50f,()=>rig.Nose,-1);
            yield return rig.EnterLane(()=>centre()-facing()*17,facing);ledger.Check(phase);
        }
        if(!YardCarried(ledger,role)) rig.Fail("No driven haul receipt for the distinct cargo "+role);
        if(vertical) yield return YardStroke(rig,piston,piston.softMinMaxExtension.y);
        rig.Capture=()=>YardMated(source,target);
        try {
            if(!linedUp) yield return rig.Drive(()=>centre()-facing()*5,.30f,.62f,facing);
            if(!vertical) {
                float rise=Vector3.Dot(target.nodeTransform.position-source.nodeTransform.position,piston.part.transform.up);
                // Preserve foot clearance on the final five metres. Trim the last centimetres alongside the berth.
                yield return YardStroke(rig,piston,piston.currentExtension+rise+.055f);
            }
            rig.Save("approach-"+role);
            yield return rig.Drive(centre,.065f,.27f,facing);
            if(setDown && !YardMated(source,target))
            {
                var height=Vector3.Dot(target.nodeTransform.position-source.nodeTransform.position,piston.part.transform.up);
                // Stock capture can reposition the incoming vessel. Leave the grounded
                // crane free before the pressure ports pull the load the final few centimetres.
                if(!vertical) yield return YardStroke(rig,piston,piston.currentExtension+height-.035f);
                Need(!YardMated(source,target),"The pressure port latched before unloading "+role);
                var handle=grip.otherNode;
                float clear=role=="hall"?0:Mathf.Min(piston.softMinMaxExtension.y,piston.currentExtension+.29f);
                YardTrace($"{role} set-down: closing stock gap {Vector3.Distance(source.nodeTransform.position,target.nodeTransform.position):F3} m after releasing the handler");
                yield return YardSeparate(rig,grip,handle,piston,clear);
                double until=Planetarium.GetUniversalTime()+10;
                while(!YardMated(source,target) && Planetarium.GetUniversalTime()<until) yield return YardTick;
            }
            for(int attempt=0;!setDown && attempt<3 && !YardMated(source,target);attempt++) {
                var delta=target.nodeTransform.position-source.nodeTransform.position;
                var height=Vector3.Dot(delta,piston.part.transform.up);
                float trim=Mathf.Clamp(piston.currentExtension+height,piston.softMinMaxExtension.x,piston.softMinMaxExtension.y);
                YardTrace($"{role} berth gap {delta.magnitude:F3}, height offset {height:F3}, trim {trim:F3}, port axis cosine {Vector3.Dot(source.nodeTransform.forward,target.nodeTransform.forward):F3}");
                SetLift(piston,trim);double until=Planetarium.GetUniversalTime()+11;
                while(!YardMated(source,target) && Planetarium.GetUniversalTime()<until) yield return YardTick;
                if(!YardMated(source,target)) yield return rig.Drive(centre,.047f,.20f,facing);
            }
        } finally { rig.Capture=null; }
        if(!YardMated(source,target) || source.part!=cargo || (grip.vessel!=source.vessel)!=setDown)
            rig.Fail("Native pressure berth did not capture after the required handling sequence: "+role);
        Need(rig.Habitat.vessel.rootPart==rig.Habitat,"Stock berth moved the historic anchor instead of the incoming load: "+role);
        double checkUntil=Planetarium.GetUniversalTime()+6;
        while(!ledger.Check(phase) && Planetarium.GetUniversalTime()<checkUntil) yield return YardTick;
        Need(ledger.Check(phase),"Seven-berth contract did not recognize the original flight IDs for "+role);
        rig.Report($"{phase} credited stock ports {source.part.flightID}/{target.part.flightID}");
    }

    static double YardSunElevation(Vessel anchor)
    {
        var radial=anchor.mainBody.GetSurfaceNVector(anchor.latitude,anchor.longitude);
        return 90-Vector3d.Angle(radial,Planetarium.fetch.Sun.position-anchor.mainBody.position);
    }

    // At a polar site even local noon has a low Sun. An elevation alone cannot
    // detect a local crest or eclipse. Read the actual fixed, circumferential crown cells.
    static IEnumerator YardWaitForSun(YardDriver rig,Part crown)
    {
        var anchor=rig.Habitat.vessel;
        var panels=crown.vessel.FindPartModulesImplementing<ModuleDeployableSolarPanel>()
            .Where(p=>p.part.parent==crown).ToArray();
        Need(panels.Length==36,"Missing the 36 stock yard crown panels for the daylight reading");
        double flow() => panels.Sum(p=>p.flowRate);
        double workingSun=Math.Max(1,Math.Min(7,(90-Math.Abs(anchor.latitude))*.55));
        if(YardSunElevation(anchor)>=workingSun && flow()>.05) yield break;
        rig.Stop();
        if(FlightGlobals.ActiveVessel!=anchor) FlightGlobals.SetActiveVessel(anchor);
        float settled=Time.realtimeSinceStartup+20;
        while((anchor.packed || anchor.srfSpeed>.18 || rig.Tractor.vessel.srfSpeed>.22) &&
              Time.realtimeSinceStartup<settled) yield return null;
        Need(anchor.Landed && rig.Tractor.vessel.Landed && !anchor.packed && anchor.srfSpeed<=.18 &&
             rig.Tractor.vessel.srfSpeed<=.22 && rig.Tractor.vessel.ActionGroups[KSPActionGroup.Brakes],
             "Daylight wait requires a stationary ground-supported tractor and a landed habitat");
        double began=Planetarium.GetUniversalTime(),expiry=began+anchor.mainBody.rotationPeriod*1.12;
        float wall=Time.realtimeSinceStartup+150;
        double nextSample=began;
        while(YardSunElevation(anchor)<workingSun || flow()<=.05) {
            double ut=Planetarium.GetUniversalTime();
            Need(ut<expiry && Time.realtimeSinceStartup<wall,"No measured yard solar production during the next Mun day");
            YardTrace($"Braked on the ground, waiting for daylight at UT {ut:F0}; Sun {YardSunElevation(anchor):F1}°, crown {flow():F3} EC/s");
            if(YardSunElevation(anchor)>=workingSun) nextSample=ut+750; // Clear a possible eclipse or local shadow.
            try {
                while(YardSunElevation(anchor)<workingSun || Planetarium.GetUniversalTime()<nextSample) {
                    Need(Planetarium.GetUniversalTime()<expiry && Time.realtimeSinceStartup<wall,"Timed out during stock daylight warp");
                    if(TimeWarp.CurrentRateIndex!=6) TimeWarp.SetRate(6,true);
                    yield return null;
                }
            } finally { TimeWarp.SetRate(0,true); }
            while((anchor.packed || TimeWarp.CurrentRateIndex!=0) && Time.realtimeSinceStartup<wall) yield return null;
            Need(!anchor.packed && TimeWarp.CurrentRateIndex==0,"Ground physics failed to resume after daylight warp");
            yield return new WaitForSeconds(1.5f);
        }
        YardTrace($"Worklight at stock UT {Planetarium.GetUniversalTime():F0} after {Planetarium.GetUniversalTime()-began:F0} s, Sun {YardSunElevation(anchor):F1}°, crown {flow():F3} EC/s");
        yield return rig.Control();
    }

    static double YardBattery(Part part) => part.Resources.Get("ElectricCharge")?.amount??0;

    static IEnumerator YardRecharge(YardDriver rig,Part jib,Part crown,ModuleDockingNode cargo=null,ModuleDockingNode berth=null)
    {
        var bank=YardPortBank(rig.Tractor);
        bool coupled=jib.vessel==rig.Tractor.vessel;
        double onTractor() => YardBattery(rig.Tractor)+YardBattery(bank);
        double onRig() => onTractor()+(coupled?YardBattery(jib):0);
        // 6 x 2.5 EC/s x (2 x 152 m) / 0.75 m/s = 6,080 EC. Keep 520 EC for alignment and lifts.
        // The bare tractor has one outward leg before the heavy hall's independent stock Z-4K joins it.
        double required=coupled?6600:3500;
        bool charged() => onRig()>=required && onTractor()>=3500;
        if(charged()) yield break;
        bool supported() => cargo!=null ? YardMated(cargo,berth) :
            YardPort(jib,"hook").otherNode==null && (YardPort(rig.Tractor,"top").otherNode==null ||
                YardMated(YardPort(rig.Tractor,"top"),YardPort(jib,"tractor")));
        Need(supported(),"Charging requires an empty handler or a load supported on its permanent stock berth");
        rig.Stop();yield return YardWaitForSun(rig,crown);rig.Stop();
        var v=rig.Tractor.vessel;
        Need(v.Landed && supported() && (cargo==null || v==rig.Habitat.vessel),"Lost parked power connection before recharging");
        double started=Planetarium.GetUniversalTime(),previous=onRig(),vesselBefore=Total(v,"ElectricCharge");
        YardTrace($"Charging from {(cargo==null?"the rig's own panels":"the stock grid")} at {previous:F0} EC on the rig and {onTractor():F0} on the tractor; dispatch {required:F0}/3500 EC");
        while(!charged()) {
            double ut=Planetarium.GetUniversalTime();
            Need(ut-started<v.mainBody.rotationPeriod*1.12,"Stock surface charging did not reach dispatch reserve in a Mun day");
            try {
                // First observe the batteries at 1x. Subsequent 10x samples use only a
                // grounded empty handler or a completed permanent berth with the wheels braked.
                double sampleAt=ut+(ut-started<5?8:60);
                float deadline=Time.realtimeSinceStartup+100;
                while(Planetarium.GetUniversalTime()<sampleAt && !charged()) {
                    Need(Time.realtimeSinceStartup<deadline,"Stock charging clock stalled while parked");
                    if(ut-started>=5 && TimeWarp.CurrentRateIndex!=2) TimeWarp.SetRate(2,true);
                    yield return null;
                }
            } finally { TimeWarp.SetRate(0,true); }
            float settled=Time.realtimeSinceStartup+20;
            while((v.packed || TimeWarp.CurrentRateIndex!=0) && Time.realtimeSinceStartup<settled) yield return null;
            Need(!v.packed && TimeWarp.CurrentRateIndex==0 && supported(),"A ground support moved during the stock charging hold");
            yield return new WaitForSeconds(.4f);
            double now=onRig(),vesselNow=Total(v,"ElectricCharge");
            YardTrace($"{rig.Operation} rig {now:F1}, tractor {onTractor():F1}, grid {vesselNow:F1} EC after {Planetarium.GetUniversalTime()-ut:F1} s");
            if(!charged() && now<=previous+.05 && vesselNow<=vesselBefore+.05) {
                if(YardSunElevation(v)<Math.Min(6,(90-Math.Abs(v.latitude))*.5)) { yield return YardWaitForSun(rig,crown);rig.Stop(); }
                else rig.Fail("No net stock charge on the grounded handler or its connected grid; check solar exposure and loads");
            }
            previous=now;vesselBefore=vesselNow;
        }
    }

    static Part YardPortBank(Part tractor)
    {
        var pack=tractor.FindAttachNode("rack").attachedPart;
        return pack.partInfo.name=="famExpansionTractionPack" ? pack : pack.FindAttachNode("battery").attachedPart;
    }

    // Reproduce a player's first drive under the hall after touchdown. Start with the two
    // independent vessels on their own wheels and shoes, and use only stock flight controls.
    static IEnumerator DriveUnderLandedHall(string folder)
    {
        var tractor=YardPart("famExpansionTransporter");
        var hall=YardPart("famExpansionHall");
        var frame=hall.FindAttachNode("bottom").attachedPart;
        var table=tractor.FindModuleImplementing<ModuleRoboticServoPiston>();
        var hook=YardPort(tractor,"top");
        var socket=YardPort(frame,"pickup");
        var deck=tractor.vessel.parts.Concat(hall.vessel.parts).Select(p=>p.flightID).ToArray();
        Need(hall.vessel.Landed && tractor.vessel.Landed && hook.otherNode==null && socket.otherNode==null,
            "The field check needs the released tractor and an independently landed hall");
        var historic=YardPart("famJamestown");
        double tilt(Part p) => Vector3d.Angle(p.transform.up,p.vessel.GetWorldPos3D()-p.vessel.mainBody.position);
        YardTrace($"Before pickup: original habitat {tilt(historic):F3}° from horizontal, Power Hall {tilt(hall):F3}°");
        using(var rig=new YardDriver(tractor,historic,folder)) {
            rig.Operation="hall-pickup";
            yield return rig.Control();
            if(table.servoIsLocked) {
                tractor.vessel.ActionGroups.ToggleGroup(KSPActionGroup.Custom08);
                yield return YardTick;
            }
            Func<Vector3> heading=()=>rig.Flat(-frame.transform.forward).normalized;
            yield return YardStroke(rig,table,0);
            Func<Vector3> gate=()=>socket.nodeTransform.position-heading()*6;
            if(rig.Flat(tractor.transform.position-gate()).magnitude>.4f || Vector3.Angle(rig.Nose,heading())>5) {
                yield return rig.EnterLane(()=>socket.nodeTransform.position-heading()*12,heading);
                yield return rig.Drive(gate,.22f,.58f,heading);
            }
            rig.Stop();yield return new WaitForSeconds(2);rig.Save("hall-approach");
            yield return YardCapture(rig,table,hook,socket,heading,false,.21f,true);
            YardTrace($"Stock Power Hall capture at {table.currentExtension:F3} m");
            yield return YardStroke(rig,table,.37f);
            void checkBrakeIndicator() {
                var wheels=tractor.vessel.FindPartModulesImplementing<ModuleWheelBrakes>();
                YardTrace($"Stock brakes: vessel {tractor.vessel.ActionGroups[KSPActionGroup.Brakes]}, six wheel inputs " +
                    string.Join("/",wheels.Select(w=>w.brakeInput.ToString("F1")).ToArray()));
                Need(wheels.Count==6 && (tractor.vessel.ActionGroups[KSPActionGroup.Brakes] || wheels.All(w=>w.brakeInput<.01f)),
                    "The stock cockpit brake indicator disagrees with the six tractor parking brakes");
            }
            checkBrakeIndicator();
            var start=hall.vessel.mainBody.GetRelSurfaceNVector(hall.vessel.latitude,hall.vessel.longitude);
            yield return rig.Drive(rig.HerePlus(rig.Nose*5),.35f,.48f);
            rig.Stop();yield return new WaitForSeconds(3);
            var end=hall.vessel.mainBody.GetRelSurfaceNVector(hall.vessel.latitude,hall.vessel.longitude);
            double travelled=Vector3d.Angle(start,end)*Math.PI/180*hall.vessel.mainBody.Radius;
            Need(YardMated(hook,socket) && travelled>3.5 && deck.All(id=>tractor.vessel.parts.Any(p=>p.flightID==id)),
                "The laden drive lost a part or the stock underside joint");
            rig.Report($"Moved the landed Power Hall {travelled:F2} m with all {deck.Length} parts accounted for");
            rig.Save("hall-carried");
            yield return YardStroke(rig,table,.10f);
            yield return YardSeparate(rig,hook,socket,table,0);
            yield return new WaitForSeconds(1);
            checkBrakeIndicator();
            yield return YardWithdraw(rig,table,true);
            rig.Stop();yield return new WaitForSeconds(5);
            Need(hall.vessel!=tractor.vessel && hall.vessel.Landed && hall.vessel.srfSpeed<.25 &&
                deck.All(id=>tractor.vessel.parts.Concat(hall.vessel.parts).Any(p=>p.flightID==id)),
                "The hall did not settle on its own feet intact after the stock release");
            YardTrace($"Set the Power Hall down intact; tractor clear, hall speed {hall.vessel.srfSpeed:F3} m/s");
        }
    }

    static IEnumerator YardWithdraw(YardDriver rig,ModuleRoboticServoPiston piston,bool heavy)
    {
        yield return rig.BackClear(heavy?8:13);
        if(!heavy) yield return YardStroke(rig,piston,0);
    }

    static IEnumerator RigAndBuildYard(string folder,SeasonTwoFlightLog ledger,bool hitchOnly=false,string throughBerth=null)
    {
        var flight=ActiveConstruction();var cargo=flight.Behaviours.OfType<FlightFixture>().Where(f=>f.YardRole!=null)
            .ToDictionary(f=>f.YardRole,f=>FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).Single(p=>p.flightID==f.CargoId));
        var tractor=cargo["transporter"];var hoist=cargo["hoist"];var historic=YardPart("famJamestown");
        var hallFixture=flight.Behaviours.OfType<FlightFixture>().First(f=>f.Key==SeasonTwoFlightLog.HallFlight);
        cargo["hall"]=FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).Single(p=>p.flightID==hallFixture.PartId("famExpansionHall"));
        var frame=cargo["hall"].FindAttachNode("bottom").attachedPart;
        var table=tractor.FindModuleImplementing<ModuleRoboticServoPiston>();var mast=hoist.FindModuleImplementing<ModuleRoboticServoPiston>();
        foreach(var actuator in new[]{table,mast})
        {
            if(actuator.servoIsLocked)
            {
                actuator.part.vessel.ActionGroups.ToggleGroup(KSPActionGroup.Custom08);
                yield return new WaitForFixedUpdate();
                Need(!actuator.servoIsLocked,"Stock transit lock did not release on "+actuator.part.partInfo.title);
            }
        }
        var top=YardPort(tractor,"top");var hitch=YardPort(hoist,"tractor");var hook=YardPort(hoist,"hook");
        var baseLift=historic.FindModuleImplementing<FAMBaseLift>()??historic.vessel.FindPartModuleImplementing<FAMBaseLift>();
        Need(baseLift!=null,"Historic habitat lacks the boarding-height lift");
        var target=new Dictionary<string,ModuleDockingNode> {
            ["junction"]=YardPort(cargo["passage"],"east"),["crown"]=YardPort(cargo["junction"],"zenith"),
            ["elbow"]=YardPort(cargo["junction"],"north"),["lab"]=YardPort(cargo["elbow"],"west"),
            ["collar"]=YardPort(cargo["junction"],"east"),["hall"]=YardPort(cargo["collar"],"east") };
        var historicPorts=new[]{HullPort(historic,"east"),HullPort(historic,"west")};
        var passageEnd=YardPort(cargo["passage"],"west");
        target["passage"]=historicPorts.FirstOrDefault(p=>YardMated(p,passageEnd))??historicPorts.Where(p=>p.otherNode==null && p.part.FindAttachNode("top")?.attachedPart==null)
            .OrderBy(p=>Vector3.Dot(p.nodeTransform.forward,passageEnd.nodeTransform.forward)).First();
        string[] seats={"west","west","nadir","south","east","west","west"};
        float[] pickup={.45f,1.09f,.612f,.235f,1.17f,.45f,.21f};
        string[] roles=YardProgress.Roles;
        using(var rig=new YardDriver(tractor,historic,folder)) {
            Need(ledger.Check("LandYardHall"),"Native yard drive requires the released hall landed near its real predecessor");
            Need(tractor.vessel.FindPartModulesImplementing<ModuleWheelMotor>().Count(w=>w.motorEnabled)==6 &&
                 hoist.FindAttachNode("tractor").attachedPart.partInfo.name=="dockingPort2" &&
                 YardPortBank(tractor).Resources.Get("ElectricCharge")?.maxAmount==4000,
                 "Expected six stock wheel motors, passive jib and a 4,000 EC traction pack");
            // A resumed suspended load is driven straight to its berth on the finite battery.
            // On a fresh shift, an empty table (or only a parked jib) may wait through the lunar night.
            if(hook.otherNode==null && (top.otherNode==null || YardMated(top,hitch)))
                yield return YardWaitForSun(rig,cargo["crown"]);
            yield return rig.Control();
            baseLift.LowerToBoard();
            if(!ledger.Check("InstallCollar") && !YardMated(top,hitch)) {
                rig.Operation="rig-hoist";
                yield return YardCapture(rig,table,top,hitch,()=>rig.Flat(-hoist.transform.forward).normalized,false,.21f);
                Need(ledger.Check("RigYardHoist"),"Genuine stock tractor hitch did not register");rig.Save("jib-rigged");
            }
            if(hitchOnly) {
                Need(YardMated(top,hitch) && ledger.Check("RigYardHoist"),"The tractor and jib have no credited stock hitch");
                rig.Operation="coupled-rover";
                double lat=tractor.vessel.latitude,lon=tractor.vessel.longitude;
                yield return rig.Drive(rig.HerePlus(rig.Nose*3),.35f,.48f);
                double driven=SeasonTwoFlightLog.Distance(tractor.vessel,lat,lon);
                Need(driven>2 && YardMated(top,hitch),"The coupled tractor did not tow the jib");
                rig.Report($"Towed the docked jib {driven:F2} m");rig.Save("jib-rigged");
                yield break;
            }
            if(YardMated(top,hitch) && hook.otherNode==null)
                yield return YardRecharge(rig,hoist,cargo["crown"]);
            var fieldParts=FlightGlobals.VesselsLoaded.Where(v=>v.Landed).SelectMany(v=>v.parts)
                .ToDictionary(p=>p.flightID,p=>p.partInfo.name);
            double anchorLat=historic.vessel.latitude,anchorLon=historic.vessel.longitude;
            void CheckAnchor()
            {
                var ids=new HashSet<uint>(FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).Select(p=>p.flightID));
                var missing=fieldParts.Where(p=>!ids.Contains(p.Key)).Select(p=>p.Value).ToArray();
                if(historic.vessel.rootPart!=historic || missing.Length!=0)
                    rig.Fail("Docking displaced the historic habitat or damaged yard hardware during "+rig.Operation+": "+string.Join(", ",missing));
                double drift=SeasonTwoFlightLog.Distance(historic.vessel,anchorLat,anchorLon);
                float tilt=Vector3.Angle(historic.transform.up,rig.Up);
                if(drift>=.65 || tilt>=2) rig.Fail($"Historic Jamestown moved {drift:F2} m or tilted {tilt:F2}° during {rig.Operation}");
            }
            for(int i=0;i<roles.Length;i++) {
                string role=roles[i],phase=YardProgress.Phases[2+i];bool heavy=role=="hall";
                var load=cargo[role];var working=YardPort(load,seats[i]);var lift=heavy?table:mast;
                var grip=heavy?top:hook;var lifting=heavy?YardPort(frame,"pickup"):YardPort(load,"handling");
                rig.Operation=role;
                if(ledger.Check(phase) && !YardMated(grip,lifting)) {
                    Need(YardMated(working,target[role]),"Checkpoint credited a missing stock field berth");
                    // Stock retains the old node reference in Disengage until the crane backs out.
                    if((grip.otherNode==null || grip.otherNode==lifting) &&
                       rig.Flat(grip.nodeTransform.position-lifting.nodeTransform.position).magnitude<1.6f) {
                        // Resume after undocking but before backing the jib out of the doorway.
                        float gap=Vector3.Dot(grip.nodeTransform.position-lifting.nodeTransform.position,rig.Up);
                        float clear=heavy?0:Mathf.Min(lift.softMinMaxExtension.y,lift.currentExtension+Mathf.Max(0,.3f-gap));
                        yield return YardStroke(rig,lift,clear);
                        yield return YardWithdraw(rig,lift,heavy);
                        Need(YardMated(working,target[role]) && ledger.Check(phase),"The installed berth moved during withdrawal");
                        rig.Save("berth-"+role);
                    }
                    if(throughBerth==role) yield break;
                    continue;
                }
                if(heavy && YardMated(top,hitch)) {
                    rig.Operation="park-jib";yield return YardStroke(rig,mast,0);
                    yield return rig.Transit(()=>historic.transform.position+rig.Flat(historic.transform.forward).normalized*21+rig.Flat(historic.transform.right).normalized*23);
                    yield return YardSeparate(rig,top,hitch,table,0);
                    hoist.vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
                    var nose=rig.Nose;yield return rig.Drive(rig.HerePlus(-nose*7),.20f,.52f,()=>nose,-1);rig.Save("jib-parked");rig.Operation=role;
                }
                if(!YardMated(working,target[role])) {
                    if(heavy && top.otherNode==null) yield return YardRecharge(rig,hoist,cargo["crown"]);
                    Need(load.protoModuleCrew.Count==0,"Crew still aboard the independent lift cargo "+role);
                    Func<Vector3> approach=heavy ? (Func<Vector3>)(()=>rig.Flat(-load.transform.forward).normalized) :
                        role=="crown" ? (Func<Vector3>)(()=>rig.Flat(load.transform.forward).normalized) : ()=>rig.Flat(working.nodeTransform.forward).normalized;
                    if(!YardMated(grip,lifting)) yield return YardCapture(rig,lift,grip,lifting,approach,!heavy,pickup[i]);
                    ledger.Check(phase);yield return new WaitForSeconds(1);
                    if(!YardCarried(ledger,role))
                    {
                        float raised=heavy?.37f:Mathf.Min(lift.softMinMaxExtension.y,lift.currentExtension+.17f);
                        yield return YardStroke(rig,lift,raised);rig.Report("Raised load "+load.flightID);
                        if(heavy) rig.Save("hall-carried");
                    }
                    yield return YardBerth(rig,lift,working,target[role],grip,role,ledger);
                    CheckAnchor();
                }
                if(YardMated(grip,lifting))
                {
                    yield return YardRecharge(rig,hoist,cargo["crown"],working,target[role]);
                    float release=heavy?0:Mathf.Min(mast.softMinMaxExtension.y,mast.currentExtension+.31f);
                    yield return YardSeparate(rig,grip,lifting,lift,release);
                }
                yield return YardWithdraw(rig,lift,heavy);
                Need(YardMated(working,target[role]) && ledger.Check(phase),"Undocking the handler broke the pressure berth "+role);
                CheckAnchor();
                rig.Save("berth-"+role);
                if(throughBerth==role) yield break;
            }
            rig.Operation="park-tractor";
            yield return rig.Transit(()=>historic.transform.position+rig.Flat(historic.transform.right).normalized*19-rig.Flat(historic.transform.forward).normalized*18);
            for(int i=0;i<roles.Length;i++) Need(YardMated(YardPort(cargo[roles[i]],seats[i]),target[roles[i]]) && ledger.Check(YardProgress.Phases[2+i]),"Final field proof failed for "+roles[i]);
            Need(tractor.vessel!=historic.vessel && hoist.vessel!=historic.vessel && tractor.vessel!=hoist.vessel,"Handler parking did not leave both tools free");
            rig.Report("All seven native stock berths retained; one tractor parked");rig.Save("seven-berths");
        }
    }
}
