// Plan from predicted orbits and fly the Pathfinder escort with the stock throttle and attitude controls.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;

public sealed partial class PathfinderFlightTest
{
    string escortMode;
    object sandboxGuide;
    MethodInfo guideTick;
    Vessel sandboxLeader,sandboxFreighter;
    double nextGuide;

    static int CheckEscortSave(string name)
    {
        var file=Path.Combine(KSPUtil.ApplicationRootPath,"saves",HighLogic.SaveFolder,name+".sfs");
        var game=ConfigNode.Load(file)?.GetNode("GAME");
        var plan=game?.GetNodes("SCENARIO").FirstOrDefault(n=>n.GetValue("name")=="FAMScenarioObjectives");
        int completed=-1;
        Need(plan!=null && plan.GetValue("mission")=="pathfinder" && int.TryParse(plan.GetValue("completed"),out completed),
             "The saved original scenario is missing its real objective module: "+name);
        if(name=="pf-runway-landing")
            Need(completed==6,"The original crew's flown mission did not complete every objective");
        Debug.Log(Tag+"ESCORT CHECKPOINT "+name+": "+plan.GetValue("completed")+"/6 scenario objectives");
        return completed;
    }

    // In a scenario the player-facing mission runs the courier. A resumed Sandbox engineering
    // branch invokes the same production guidance API on its own uncrewed cargo vessel.
    void LateUpdate()
    {
        if(sandboxGuide==null || !HighLogic.LoadedSceneIsFlight || FlightUT<nextGuide)return;
        nextGuide=FlightUT+.2;
        guideTick.Invoke(sandboxGuide,new object[]{sandboxLeader,sandboxFreighter});
    }

    void BeginSandboxGuide(Vessel leader,Vessel freight)
    {
        if(HighLogic.CurrentGame.Mode!=Game.Modes.SANDBOX)return;
        var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("FAMSeasons.SeaDragonEscort")).FirstOrDefault(t=>t!=null);
        Need(type!=null,"The release does not contain the production Sea Dragon 17 guidance");
        sandboxGuide=Activator.CreateInstance(type);
        sandboxLeader=leader;sandboxFreighter=freight;
        Need((bool)type.GetMethod("Begin").Invoke(sandboxGuide,new object[]{leader,freight}),"The production escort did not acquire Sea Dragon 17");
        guideTick=type.GetMethod("Guide");
    }

    sealed class FlightBurn
    {
        public double Departure, Arrival;
        public Func<Vector3d> Aim;
        public Vector3d LocalDelta;
        public bool LunarTransfer;
        public double Cost, Periapsis, Inclination;
    }

    static double FlightUT { get { return Planetarium.GetUniversalTime(); } }
    static double Propellant(Vessel v) { return v.rootPart.Resources.Get("LiquidFuel").amount; }
    static double Amount(Vessel v,string name) {return v.parts.SelectMany(p=>p.Resources.Cast<PartResource>()).Where(r=>r.resourceName==name).Sum(r=>r.amount);}
    static void Stores(Vessel v,string phase)
    { Debug.Log(Tag+$"ESCORT STORES {phase}: {Propellant(v):F1} LF, {Amount(v,"ElectricCharge"):F1} EC and {Amount(v,"MonoPropellant"):F2} mono"); }

    static ModuleCommand RelayComputer(Vessel v) => v.parts.Where(p=>p.partInfo.name=="famPathfinderRelay")
        .Select(p=>p.FindModuleImplementing<ModuleCommand>()).SingleOrDefault();

    static void ConfigureCoastPower(Vessel v)
    {
        var probe=RelayComputer(v);
        if(probe==null)return;
        Need(probe.hasHibernation,"The installed relay must offer the stock hibernation control");
        var doors=v.rootPart.FindModulesImplementing<ModuleAnimateGeneric>().Single(m=>m.animationName=="bayDoors");
        Need(doors.animTime<.02 && probe.part.ShieldedFromAirstream,
             "The closed-bay escort must retain its shielded stock-powered payload");
        if(!probe.hibernateOnWarp) probe.Fields["hibernateOnWarp"].SetValue(true,probe);
        Need(probe.hibernateOnWarp,"The relay did not accept its stock Hibernate in Warp setting");
    }

    static double EscortDeorbitLongitude(Vessel v)
    {
        // Aim for atmospheric entry 98 degrees west of KSC. A higher return parking orbit
        // spends a longer arc above 70 km after lowering periapsis to 8 km below sea level.
        var body=v.mainBody;
        double apoapsis=v.orbit.semiMajorAxis,periapsis=body.Radius-8000;
        double semimajor=(apoapsis+periapsis)/2,eccentricity=(apoapsis-periapsis)/(apoapsis+periapsis);
        double entry=body.Radius+body.atmosphereDepth;
        double eccentricAnomaly=2*Math.PI-Math.Acos(Math.Max(-1,Math.Min(1,(1-entry/semimajor)/eccentricity)));
        double elapsed=(eccentricAnomaly-eccentricity*Math.Sin(eccentricAnomaly)-Math.PI)*
                       Math.Sqrt(Math.Pow(semimajor,3)/body.gravParameter);
        double trueAnomaly=Math.Acos(Math.Max(-1,Math.Min(1,(semimajor*(1-eccentricity*eccentricity)/entry-1)/eccentricity)));
        double longitude=98+(Math.PI-trueAnomaly)*180/Math.PI-360*elapsed/body.rotationPeriod;
        Debug.Log(Tag+$"ESCORT DEORBIT WINDOW {longitude:F1} degrees west of KSC from {(apoapsis-body.Radius)/1000:F1} km");
        return longitude;
    }

    static Vector3d WorldBurn(Vessel v,Vector3d impulse)
    {
        var r=v.orbit.getRelativePositionAtUT(FlightUT).normalized;
        var t=Vector3d.Exclude(r,v.orbit.getOrbitalVelocityAtUT(FlightUT)).normalized;
        var wr=Up(v);var wt=Vector3d.Exclude(wr,v.obt_velocity).normalized;
        return wr*Vector3d.Dot(impulse,r)+wt*Vector3d.Dot(impulse,t)-
               Vector3d.Cross(wr,wt)*Vector3d.Dot(impulse,Vector3d.Cross(r,t));
    }

    static Orbit Prediction(Vector3d position,Vector3d velocity,CelestialBody body,double time)
    {
        var prediction = new Orbit();
        prediction.UpdateFromStateVectors(position,velocity,body,time);
        return prediction;
    }

    // Universal-variable Lambert solution in the same Z-up reference frame as KSP's Orbit API.
    static bool Lambert(Vector3d r1,Vector3d r2,Vector3d normal,double seconds,double mu,
                        out Vector3d start,out Vector3d finish)
    {
        start=finish=Vector3d.zero;
        double a=r1.magnitude,b=r2.magnitude;
        double cosine=Math.Max(-1,Math.Min(1,Vector3d.Dot(r1,r2)/(a*b)));
        double sine=Math.Sqrt(Math.Max(0,1-cosine*cosine))*Math.Sign(Vector3d.Dot(Vector3d.Cross(r1,r2),normal));
        if(seconds<1 || Math.Abs(sine)<1e-7) return false;
        double transfer=sine*Math.Sqrt(a*b/(1-cosine));
        double low=-16,high=4*Math.PI*Math.PI-.001,y=0;
        for(int i=0;i<54;i++)
        {
            double z=(low+high)*.5,root=Math.Sqrt(Math.Abs(z));
            double c=.5-z/24,s=1d/6-z/120;
            if(z>1e-5) {c=(1-Math.Cos(root))/z;s=(root-Math.Sin(root))/(root*root*root);}
            if(z< -1e-5) {c=(Math.Cosh(root)-1)/(-z);s=(Math.Sinh(root)-root)/(root*root*root);}
            y=a+b+transfer*(z*s-1)/Math.Sqrt(c);
            if(y<=0) {low=z;continue;}
            double x=Math.Sqrt(y/c);
            double time=(x*x*x*s+transfer*Math.Sqrt(y))/Math.Sqrt(mu);
            if(time>seconds) high=z; else low=z;
        }
        if(y<=0) return false;
        double f=1-y/a,g=transfer*Math.Sqrt(y/mu),gd=1-y/b;
        start=(r2-r1*f)/g;
        finish=(gd*r2-r1)/g;
        return !double.IsNaN(start.sqrMagnitude) && !double.IsInfinity(start.sqrMagnitude);
    }

    sealed class Boundary
    {
        public double UT;
        public Orbit Path;
    }

    static Boundary EnterMun(Orbit path,CelestialBody mun,double start,double end)
    {
        double edge=mun.sphereOfInfluence;
        Func<double,double> outside=t=>(path.getRelativePositionAtUT(t)-mun.orbit.getRelativePositionAtUT(t)).magnitude-edge;
        double last=start;
        for(int i=1;i<=84;i++)
        {
            double next=start+(end-start)*i/84;
            if(outside(next)>0) {last=next;continue;}
            for(int j=0;j<28;j++)
            {
                double mid=(last+next)*.5;
                if(outside(mid)>0) last=mid;else next=mid;
            }
            var pos=path.getRelativePositionAtUT(next)-mun.orbit.getRelativePositionAtUT(next);
            var vel=path.getOrbitalVelocityAtUT(next)-mun.orbit.getOrbitalVelocityAtUT(next);
            return new Boundary {UT=next,Path=Prediction(pos,vel,mun,next)};
        }
        return null;
    }

    static Boundary ExitMun(Orbit path,CelestialBody mun,double time)
    {
        if(path.eccentricity<=1) return null;
        double left=time,right=time+24000;
        if(path.getRelativePositionAtUT(right).magnitude<mun.sphereOfInfluence) return null;
        for(int j=0;j<26;j++)
        {
            double mid=(left+right)*.5;
            if(path.getRelativePositionAtUT(mid).magnitude>mun.sphereOfInfluence) right=mid; else left=mid;
        }
        var position=mun.orbit.getRelativePositionAtUT(right)+path.getRelativePositionAtUT(right);
        var velocity=mun.orbit.getOrbitalVelocityAtUT(right)+path.getOrbitalVelocityAtUT(right);
        return new Boundary{UT=right,Path=Prediction(position,velocity,mun.referenceBody,right)};
    }

    static FlightBurn TransferToMun(Vessel v,CelestialBody mun)
    {
        var orbit=v.orbit;var kerbin=v.mainBody;
        double mean=(orbit.semiMajorAxis+mun.orbit.semiMajorAxis)/2;
        double travel=Math.PI*Math.Sqrt(mean*mean*mean/kerbin.gravParameter);
        FlightBurn best=null;
        double bestCost=double.PositiveInfinity;
        for(int n=0;n<=90;n++)
        {
            double depart=FlightUT+115+orbit.period*n/90;
            var p=orbit.getRelativePositionAtUT(depart);var velocity=orbit.getOrbitalVelocityAtUT(depart);
            var normal=Vector3d.Cross(p,velocity);
            for(int duration=0;duration<5;duration++)
            for(int lateral=0;lateral<5;lateral++)
            {
                double arrive=depart+travel*(.74+.065*duration);
                var moon=mun.orbit.getRelativePositionAtUT(arrive);
                // Approach the near side of the Mun for a prograde, low-inclination capture.
                double offset=620000+lateral*105000;
                var target=moon-moon.normalized*offset;
                Vector3d first,last;
                if(!Lambert(p,target,normal,arrive-depart,kerbin.gravParameter,out first,out last)) continue;
                double dv=(first-velocity).magnitude;
                if(dv>bestCost+120 || dv>1550) continue;
                var planned=Prediction(p,first,kerbin,depart);
                var impulse=first-velocity;
                var radial=p.normalized;var tangent=Vector3d.Exclude(radial,velocity).normalized;
                var local=new Vector3d(Vector3d.Dot(impulse,radial),Vector3d.Dot(impulse,tangent),Vector3d.Dot(impulse,normal.normalized));
                if(planned.PeA<kerbin.atmosphereDepth || local.x < -45 || dv>1150) continue;
                var encounter=EnterMun(planned,mun,depart,arrive+900);
                if(encounter==null) continue;
                double pe=encounter.Path.PeA,inc=Math.Min(encounter.Path.inclination,180-encounter.Path.inclination);
                if(pe<25000 || pe>170000)continue;
                double score=dv+Math.Abs(pe-85000)*.00012+inc*1.5;
                if(score>=bestCost) continue;
                bestCost=score;
                best=new FlightBurn {Departure=depart,Arrival=arrive,Cost=dv,Periapsis=pe,Inclination=inc,
                    LunarTransfer=true,LocalDelta=local};
            }
        }
        Need(best!=null,"Unable to find a prograde Kerbin–Mun transfer window");
        return best;
    }

    static FlightBurn RendezvousWindow(Vessel v,Vessel freight,bool sunlitPhoto=false)
    {
        var orbit=v.orbit;
        double best=double.PositiveInfinity;
        FlightBurn window=null;
        double now=FlightUT;
        var sun=(Planetarium.fetch.Sun.position-v.mainBody.position).normalized;
        double spacing=sunlitPhoto ? 110 : 65;
        for(int i=0;i<220;i++)
        {
            double departure=now+80+orbit.period*i/14;
            var position=orbit.getRelativePositionAtUT(departure);
            var velocity=orbit.getOrbitalVelocityAtUT(departure);
            var normal=Vector3d.Cross(position,velocity);
            for(int j=0;j<5;j++)
            {
                double time=orbit.period*(.19+.07*j),arrival=departure+time;
                var targetV=freight.orbit.getOrbitalVelocityAtUT(arrival);
                var target=freight.orbit.getRelativePositionAtUT(arrival);
                if(sunlitPhoto && Vector3d.Dot(target.xzy.normalized,sun)<.77)continue;
                var aim=target-targetV.normalized*spacing;
                Vector3d first,last;
                if(!Lambert(position,aim,normal,time,v.mainBody.gravParameter,out first,out last))continue;
                double cost=(first-velocity).magnitude+(last-targetV).magnitude;
                double score=cost+.0012*(departure-now);
                if(score>=best || (last-targetV).magnitude>(sunlitPhoto?30:105))continue;
                var coast=Prediction(position,first,v.mainBody,departure);
                if(coast.PeA<Math.Max(12000,v.mainBody.atmosphereDepth))continue;
                best=score;
                window=new FlightBurn{Departure=departure,Arrival=arrival,Cost=(first-velocity).magnitude,
                    Aim=()=>freight.orbit.getRelativePositionAtUT(arrival)-spacing*freight.orbit.getOrbitalVelocityAtUT(arrival).normalized};
            }
        }
        Need(window!=null,"Cannot find a safe phasing orbit to Sea Dragon 17");
        return window;
    }

    static Vessel Freight()
    {
        var vessel=FlightGlobals.Vessels.SingleOrDefault(f=>f!=null && f.vesselName=="Sea Dragon 17");
        Need(vessel!=null,"The supplied flight must contain its original Sea Dragon 17");
        return vessel;
    }

    static void Separation(Vessel v,Vessel freight,out double range,out double relative)
    {
        range=(v.orbit.getRelativePositionAtUT(FlightUT)-freight.orbit.getRelativePositionAtUT(FlightUT)).magnitude;
        relative=(v.orbit.getOrbitalVelocityAtUT(FlightUT)-freight.orbit.getOrbitalVelocityAtUT(FlightUT)).magnitude;
    }

    IEnumerator MeetFreight(Vessel v)
    {
        var freight=Freight();
        Need(freight.mainBody==v.mainBody && freight.GetCrewCount()==0,"Sea Dragon 17 must be independently uncrewed in Kerbin orbit");
        FlightGlobals.fetch.SetVesselTarget(freight);
        phase="freighter-rendezvous";
        var plan=RendezvousWindow(v,freight);
        Debug.Log(Tag+$"ESCORT RENDEZVOUS planning departure in {plan.Departure-FlightUT:F0}s, approach in {plan.Arrival-FlightUT:F0}s, departure {plan.Cost:F1} m/s");
        var injection=LambertDeparture(v,plan);while(injection.MoveNext())yield return injection.Current;
        var coast=Coast(v,plan.Arrival-80);while(coast.MoveNext())yield return coast.Current;
        var approach=FlyToFreight(v,freight,false);while(approach.MoveNext())yield return approach.Current;
        double range,relative;
        Separation(v,freight,out range,out relative);
        BeginSandboxGuide(v,freight);
        Debug.Log(Tag+$"ESCORT CONTACT Kerbin: Sea Dragon 17 at {range:F1} m, {relative:F2} m/s, {Propellant(v):F1} LF");
        Stores(v,"Kerbin rendezvous");
        yield return new WaitForSeconds(.6f);
        Save("pf-escort-contact",v);
        yield return new WaitForSeconds(2);
    }

    IEnumerator FlyToFreight(Vessel v,Vessel freight,bool lunar,bool photograph=false)
    {
        phase=lunar?"mun-close-formation":"freighter-final";
        double start=FlightUT;
        var engine=FindPart(v,"famPathfinderDrive").FindModuleImplementing<MultiModeEngine>().SecondaryEngine;
        double range,relative;
        while(true)
        {
            Separation(v,freight,out range,out relative);
            if(lunar ? range<(photograph?115:1500) && relative<(photograph?.24:5) : range<=2000 && relative<=9.95 &&
               v.orbit.PeA>=v.mainBody.atmosphereDepth && freight.orbit.PeA>=v.mainBody.atmosphereDepth)break;
            Need(v.parts.Count==partsExpected && range>32 && FlightUT-start<600,
                 $"Sea Dragon 17 approach lost clearance or timed out at {range:F1} m and {relative:F2} m/s");
            var freightV=freight.orbit.getOrbitalVelocityAtUT(FlightUT);
            var line=freight.orbit.getRelativePositionAtUT(FlightUT)-v.orbit.getRelativePositionAtUT(FlightUT);
            // Cancel high closure before approaching. Hold on the near side
            // of the freighter even when insertion leaves Pathfinder ahead.
            double hold=photograph?95:lunar?650:400;
            double closing=Math.Max(-5,Math.Min(18,(range-hold)*.020));
            if(range<1800 && relative>12)closing=0;
            var desired=freightV+line.normalized*closing;
            var delta=desired-v.orbit.getOrbitalVelocityAtUT(FlightUT);
            if(delta.magnitude>.06)
            {
                var direction=WorldBurn(v,delta).normalized;
                Point(v,direction,false);
                throttle=Vector3d.Angle(v.ReferenceTransform.up,direction)<6?
                    Mathf.Clamp01((float)(delta.magnitude*v.GetTotalMass()/engine.maxThrust)) : 0;
            }
            else throttle=0;
            Record(v);
            yield return new WaitForFixedUpdate();
        }
        throttle=FlightInputHandler.state.mainThrottle=0;
        Debug.Log(Tag+$"ESCORT FORMATION {v.mainBody.bodyName}: {range:F1} m, {relative:F2} m/s; sun elevation {90-Vector3d.Angle(Up(v),Planetarium.fetch.Sun.position-v.GetWorldPos3D()):F1} degrees");
    }

    IEnumerator ConfirmMunarEscort(Vessel v)
    {
        var freight=Freight();
        // Once Mission Control accepts the bound orbits, the courier holds its own
        // orbit. Match its final insertion velocity before closing for the camera.
        bool delivered=HighLogic.CurrentGame.Mode==Game.Modes.SCENARIO && CheckEscortSave("pf-mun-orbit")>=5;
        if(delivered)
        {
            var match=FlyToFreight(v,freight,true);while(match.MoveNext())yield return match.Current;
        }
        double start=FlightUT,range=double.PositiveInfinity,relative=double.PositiveInfinity;
        while(FlightUT-start<70)
        {
            if(freight.mainBody==v.mainBody)
            {
                Separation(v,freight,out range,out relative);
                if(range<5000 && relative<25 && freight.orbit.PeA>=12000 && freight.orbit.ApA<=250000)break;
            }
            yield return new WaitForFixedUpdate();
        }
        Need(freight.mainBody==v.mainBody && freight.orbit.PeA>=12000 && freight.orbit.ApA<=250000 &&
            range<5000 && relative<25,"The original freight has not settled into close Mun escort");
        if(sandboxGuide!=null)
        {
            var type=sandboxGuide.GetType();
            Need((bool)type.GetMethod("Finish").Invoke(sandboxGuide,new object[]{v,freight}),
                 "The production guidance could not complete the lunar escort");
            Debug.Log(Tag+$"ESCORT FREIGHT budget: {type.GetProperty("ExpendedDeltaV").GetValue(sandboxGuide,null)} m/s");
            sandboxGuide=null;
        }
        Debug.Log(Tag+$"ESCORT CONTACT Mun: {range:F1} m, {relative:F2} m/s, freight {freight.orbit.PeA:F0} x {freight.orbit.ApA:F0} m, Pathfinder {Propellant(v):F1} LF");
        Stores(v,"Mun rendezvous");
        if(!delivered)
        {
            var close=FlyToFreight(v,freight,true);while(close.MoveNext())yield return close.Current;
        }
        Save("pf-mun-escort",v);
        Save("pf-mun-formation",v);
    }

    IEnumerator Coast(Vessel v,double until)
    {
        throttle=FlightInputHandler.state.mainThrottle=0;stick=Vector3.zero;
        var probe=RelayComputer(v);
        double start=FlightUT,startCharge=Amount(v,"ElectricCharge");
        bool hibernated=false;
        int last=-1;
        while(FlightUT<until)
        {
            Need(v!=null && v.state!=Vessel.State.DEAD && v.parts.Count==partsExpected,phase+" lost flight hardware during coast");
            double remaining=until-FlightUT;
            if(probe!=null && probe.IsHibernating)hibernated=true;
            int wanted=remaining>30000 ? 6 : remaining>3500 ? 5 : remaining>500 ? 4 : remaining>80 ? 3 : remaining>22 ? 2 : remaining>7 ? 1 : 0;
            if(wanted!=last || (wanted>0 && TimeWarp.CurrentRateIndex==0))
            {
                TimeWarp.SetRate(wanted,false);
                last=wanted;
            }
            yield return null;
        }
        TimeWarp.SetRate(0,true);
        while(v.packed || TimeWarp.CurrentRateIndex!=0) yield return null;
        if(FlightUT-start>900)
        {
            Debug.Log(Tag+$"ESCORT COAST {phase}: {(FlightUT-start)/3600:F2} h, closed-bay charge {startCharge:F2} to {Amount(v,"ElectricCharge"):F2} EC; stock relay hibernated {hibernated}");
            Need(probe==null || hibernated,"The stowed relay did not enter stock hibernation during the long coast");
        }
    }

    IEnumerator CrossSphere(Vessel v,CelestialBody destination,CelestialBody moon,double analyticUT)
    {
        var path=v.orbit;
        double crossing=analyticUT;
        if(path.nextPatch!=null && path.nextPatch.referenceBody==destination && path.EndUT>FlightUT)
            crossing=path.EndUT;
        Debug.Log(Tag+$"ESCORT SOI {v.mainBody.bodyName} to {destination.bodyName}: analytic {analyticUT:F1}, " +
                  $"stock {path.patchEndTransition} at {path.EndUT:F1}, next {path.nextPatch?.referenceBody?.bodyName}");
        var approach=Coast(v,crossing-90);
        while(approach.MoveNext())yield return approach.Current;
        // Stock applies the transition on its own orbit update. Measure the live
        // range and coast through that event, with time left before periapsis.
        while(v.mainBody!=destination)
        {
            double distance=Vector3d.Distance(v.GetWorldPos3D(),moon.position);
            Debug.Log(Tag+$"ESCORT SOI range {distance:F0} m, boundary {moon.sphereOfInfluence:F0} m, " +
                      $"time from prediction {FlightUT-analyticUT:F1} s");
            Need(FlightUT<crossing+1800,"The flight did not enter the predicted sphere of influence");
            var step=Coast(v,FlightUT+75);while(step.MoveNext())yield return step.Current;
        }
    }

    IEnumerator Burn(Vessel v,Func<Vector3d> delta,double tolerance,double deadline)
    {
        var motor=FindPart(v,"famPathfinderDrive").FindModuleImplementing<MultiModeEngine>();
        if(motor.runningPrimary) motor.Events["ModeEvent"].Invoke();
        if(!motor.SecondaryEngine.EngineIgnited) motor.SecondaryEngine.Activate();
        double fuel=Propellant(v),initial=delta().magnitude,start=FlightUT;
        double nextStatus=start+8;
        var frameR=v.orbit.getRelativePositionAtUT(start);
        var frameV=v.orbit.getOrbitalVelocityAtUT(start);
        Debug.Log(Tag+$"ESCORT START {phase}: {initial:F1} m/s, radial {Vector3d.Dot(frameR.normalized,delta()):F1}, frame radial error {Vector3d.Angle(Up(v),frameR.xzy):F2}, velocity error {(v.obt_velocity-frameV.xzy).magnitude:F2}");
        Vector3d last=Vector3d.zero;
        while(true)
        {
            Need(FlightUT-start<deadline && v.parts.Count==partsExpected && v.GetCrewCount()==2 && Propellant(v)>0,
                phase+" could not complete the maneuver");
            var needed=delta();
            if(needed.magnitude<tolerance || (needed.magnitude<tolerance*2 && Vector3d.Dot(needed,last)<0)) break;
            last=needed;
            var aim=WorldBurn(v,needed).normalized;
            Point(v,aim,false);
            var error=Vector3d.Angle(v.ReferenceTransform.up,aim);
            if(FlightUT>nextStatus){Debug.Log(Tag+$"ESCORT ENGINE {phase}: residual {needed.magnitude:F2} m/s, attitude {error:F1} deg, {Propellant(v):F1} LF");nextStatus+=14;}
            double acceleration=motor.SecondaryEngine.maxThrust/v.GetTotalMass();
            throttle=error<6 ? Mathf.Clamp01((float)(needed.magnitude/(acceleration*1.0))) : 0;
            Record(v);
            yield return new WaitForFixedUpdate();
        }
        throttle=FlightInputHandler.state.mainThrottle=0;
        Debug.Log(Tag+$"ESCORT BURN {phase}: planned {initial:F1} m/s, residual {delta().magnitude:F2}, {fuel-Propellant(v):F1} LF used, {Propellant(v):F1} LF remains");
        Stores(v,phase);
        yield return new WaitForFixedUpdate();
    }

    IEnumerator LambertDeparture(Vessel v,FlightBurn plan)
    {
        var burnAt=plan.Departure;
        var engine=FindPart(v,"famPathfinderDrive").FindModuleImplementing<MultiModeEngine>().SecondaryEngine;
        double duration=plan.Cost*v.GetTotalMass()/engine.maxThrust;
        var coast=Coast(v,burnAt-duration/2-23);
        while(coast.MoveNext()) yield return coast.Current;
        if(plan.LunarTransfer)
        {
            var p=v.orbit.getRelativePositionAtUT(burnAt);var vel=v.orbit.getOrbitalVelocityAtUT(burnAt);
            var r=p.normalized;var t=Vector3d.Exclude(r,vel).normalized;var n=Vector3d.Cross(r,t);
            var impulse=r*plan.LocalDelta.x+t*plan.LocalDelta.y+n*plan.LocalDelta.z;
            var target=Prediction(p,vel+impulse,v.mainBody,burnAt);
            Debug.Log(Tag+$"ESCORT LVLH outbound radial/prograde/normal {plan.LocalDelta.ToString("F2")} m/s; target Kerbin Pe {target.PeA:F0} m");
            Func<Vector3d> steering=()=>target.getOrbitalVelocityAtUT(FlightUT)-v.orbit.getOrbitalVelocityAtUT(FlightUT);
            while(FlightUT<burnAt-duration/2)
            {
                Point(v,WorldBurn(v,steering()).normalized,false);yield return new WaitForFixedUpdate();
            }
            var main=Burn(v,steering,1.2,150);while(main.MoveNext())yield return main.Current;
            yield break;
        }
        Vector3d normal=Vector3d.Cross(v.orbit.getRelativePositionAtUT(FlightUT),v.orbit.getOrbitalVelocityAtUT(FlightUT));
        Func<Vector3d> correction=()=>{
            Vector3d departure,arrival;
            Need(Lambert(v.orbit.getRelativePositionAtUT(FlightUT),plan.Aim(),normal,plan.Arrival-FlightUT,
                         v.mainBody.gravParameter,out departure,out arrival),"The current transfer geometry has no Lambert solution");
            return departure-v.orbit.getOrbitalVelocityAtUT(FlightUT);
        };
        while(FlightUT<burnAt-duration/2)
        {
            Point(v,WorldBurn(v,correction()).normalized,false);
            yield return new WaitForFixedUpdate();
        }
        // The transfer correction targets periapsis independently after the main injection.
        var burn=Burn(v,correction,plan.Cost>180 ? 2.5 : .55,180);
        while(burn.MoveNext()) yield return burn.Current;
    }

    IEnumerator PeriapsisCorrection(Vessel v,Func<Orbit,Boundary> crossing,double aimPe)
    {
        for(int i=0;i<8;i++)
        {
            double now=FlightUT;
            var p=v.orbit.getRelativePositionAtUT(now);var vel=v.orbit.getOrbitalVelocityAtUT(now);
            var crossingNow=crossing(v.orbit);
            Need(crossingNow!=null,"Physical maneuver missed the destination sphere of influence");
            double actual=crossingNow.Path.PeA;
            Debug.Log(Tag+$"ESCORT B-PLANE {phase}: predicted periapsis {actual:F0} m, target {aimPe:F0} m");
            if(Math.Abs(actual-aimPe)<9000) yield break;
            var basis=new[]{p.normalized,Vector3d.Exclude(p,vel).normalized,Vector3d.Cross(p,vel).normalized};
            var gradient=Vector3d.zero;
            foreach(var axis in basis)
            {
                var plus=crossing(Prediction(p,vel+.4*axis,v.mainBody,now));
                var minus=crossing(Prediction(p,vel-.4*axis,v.mainBody,now));
                if(plus!=null && minus!=null) gradient+=axis*((plus.Path.PeA-minus.Path.PeA)/.8);
            }
            Need(gradient.sqrMagnitude>1,"Cannot resolve a safe correction to the encounter periapsis");
            var change=gradient.normalized*Math.Min(35,Math.Abs(aimPe-actual)/gradient.magnitude)*Math.Sign(aimPe-actual);
            if(change.magnitude<=.11 && Math.Abs(aimPe-actual)<16000)yield break;
            var planned=Prediction(p,vel+change,v.mainBody,now);
            var burn=Burn(v,()=>planned.getOrbitalVelocityAtUT(FlightUT)-v.orbit.getOrbitalVelocityAtUT(FlightUT),.11,80);
            while(burn.MoveNext()) yield return burn.Current;
        }
        var final=crossing(v.orbit);
        Need(final!=null && Math.Abs(final.Path.PeA-aimPe)<16000,"The final encounter corridor is unsafe");
    }

    IEnumerator CircularizeAtPeriapsis(Vessel v,double minimum)
    {
        double when=FlightUT+v.orbit.timeToPe;
        var p=v.orbit.getRelativePositionAtUT(when);var velocity=v.orbit.getOrbitalVelocityAtUT(when);
        var target=Vector3d.Exclude(p,velocity).normalized*Math.Sqrt(v.mainBody.gravParameter/p.magnitude);
        double dv=(target-velocity).magnitude,duration=dv*v.GetTotalMass()/v.FindPartModulesImplementing<MultiModeEngine>().Single().SecondaryEngine.maxThrust;
        var coast=Coast(v,when-duration/2-22);while(coast.MoveNext()) yield return coast.Current;
        p=v.orbit.getRelativePositionAtUT(when);velocity=v.orbit.getOrbitalVelocityAtUT(when);
        target=Vector3d.Exclude(p,velocity).normalized*Math.Sqrt(v.mainBody.gravParameter/p.magnitude);
        var circular=Prediction(p,target,v.mainBody,when);
        while(FlightUT<when-duration/2)
        {
            Point(v,WorldBurn(v,circular.getOrbitalVelocityAtUT(FlightUT)-v.orbit.getOrbitalVelocityAtUT(FlightUT)).normalized,false);
            yield return new WaitForFixedUpdate();
        }
        var burn=Burn(v,()=>circular.getOrbitalVelocityAtUT(FlightUT)-v.orbit.getOrbitalVelocityAtUT(FlightUT),.3,175);
        while(burn.MoveNext()) yield return burn.Current;
        Need(v.orbit.eccentricity<1 && v.orbit.PeA>minimum,"The capture burn did not establish a safe bound orbit");
        Debug.Log(Tag+$"ESCORT CAPTURE {v.mainBody.bodyName}: {v.orbit.PeA:F0} x {v.orbit.ApA:F0} m, inclination {v.orbit.inclination:F2}, {Propellant(v):F1} LF");
    }

    static FlightBurn ReturnWindow(Vessel v)
    {
        var orbit=v.orbit;var mun=v.mainBody;
        double best=double.PositiveInfinity,center=FlightUT+130,impulse=300,dt=orbit.period/70,ds=10;
        FlightBurn result=null;
        for(int level=0;level<4;level++)
        {
            double currentCenter=center,currentImpulse=impulse;
            int first=level==0?0:-5,last=level==0?70:5;
            int magnitude=level==0?12:5;
            for(int j=first;j<=last;j++)
            for(int k=-magnitude;k<=magnitude;k++)
            {
                var time=currentCenter+j*dt;var kick=currentImpulse+k*ds;
                if(time<FlightUT+60 || kick<160)continue;
                var p=orbit.getRelativePositionAtUT(time);var velocity=orbit.getOrbitalVelocityAtUT(time);
                var target=velocity+Vector3d.Exclude(p,velocity).normalized*kick;
                var boundary=ExitMun(Prediction(p,target,mun,time),mun,time);
                if(boundary==null || boundary.Path.eccentricity>=1 || boundary.Path.PeA>4000000)continue;
                var atExit=boundary.Path.getRelativePositionAtUT(boundary.UT);
                var atExitV=boundary.Path.getOrbitalVelocityAtUT(boundary.UT);
                if(Vector3d.Dot(atExit,atExitV)>0 && boundary.Path.timeToPe>60000)continue;
                double score=Math.Abs(boundary.Path.PeA-93000)+1100*Math.Min(boundary.Path.inclination,180-boundary.Path.inclination)+kick*.3;
                if(score>=best)continue;
                best=score;center=time;impulse=kick;
                result=new FlightBurn{Departure=time,Cost=kick,Periapsis=boundary.Path.PeA,Inclination=boundary.Path.inclination};
            }
            dt*=.23;ds*=.24;
        }
        Need(result!=null,"No Mun escape window returns Pathfinder to the Kerbin parking corridor");
        return result;
    }

    IEnumerator ReturnBurn(Vessel v,FlightBurn plan)
    {
        double duration=plan.Cost*v.GetTotalMass()/v.FindPartModulesImplementing<MultiModeEngine>().Single().SecondaryEngine.maxThrust;
        var coast=Coast(v,plan.Departure-duration/2-22);while(coast.MoveNext())yield return coast.Current;
        var p=v.orbit.getRelativePositionAtUT(plan.Departure);
        var vel=v.orbit.getOrbitalVelocityAtUT(plan.Departure);
        var trajectory=Prediction(p,vel+Vector3d.Exclude(p,vel).normalized*plan.Cost,v.mainBody,plan.Departure);
        while(FlightUT<plan.Departure-duration/2)
        {
            Point(v,WorldBurn(v,trajectory.getOrbitalVelocityAtUT(FlightUT)-v.orbit.getOrbitalVelocityAtUT(FlightUT)).normalized,false);
            yield return new WaitForFixedUpdate();
        }
        var burn=Burn(v,()=>trajectory.getOrbitalVelocityAtUT(FlightUT)-v.orbit.getOrbitalVelocityAtUT(FlightUT),.22,120);
        while(burn.MoveNext())yield return burn.Current;
    }

    IEnumerator EquatorialReturn(Vessel v)
    {
        if(v.orbit.inclination<.25)yield break;
        var orbit=v.orbit;double when=FlightUT+65,period=orbit.period,best=double.PositiveInfinity;
        for(int i=0;i<180;i++)
        {
            double t=FlightUT+65+period*i/180;
            double latitude=Math.Abs(orbit.getRelativePositionAtUT(t).z);
            if(latitude<best){when=t;best=latitude;}
        }
        double step=period/180;
        for(int i=0;i<16;i++)
        {
            double a=when-step,b=when+step;
            double left=Math.Abs(orbit.getRelativePositionAtUT(a).z),right=Math.Abs(orbit.getRelativePositionAtUT(b).z);
            if(left<best){when=a;best=left;}else if(right<best){when=b;best=right;}
            step*=.52;
        }
        var coast=Coast(v,when-16);while(coast.MoveNext())yield return coast.Current;
        var p=orbit.getRelativePositionAtUT(when);var vel=orbit.getOrbitalVelocityAtUT(when);
        var tangent=Vector3d.Cross(new Vector3d(0,0,1),p).normalized;
        var target=Prediction(p,tangent*vel.magnitude,v.mainBody,when);
        var burn=Burn(v,()=>target.getOrbitalVelocityAtUT(FlightUT)-v.orbit.getOrbitalVelocityAtUT(FlightUT),.20,150);
        while(burn.MoveNext())yield return burn.Current;
        Need(v.orbit.inclination<1.5,"The return parking orbit misses KSC's latitude");
    }

    IEnumerator EscortNavigation(Vessel v,string resume)
    {
        ConfigureCoastPower(v);
        if(escortMode=="sunlight")
        {
            var photograph=SunlitEscort(v,resume);while(photograph.MoveNext())yield return photograph.Current;
            yield break;
        }
        var mun=FlightGlobals.Bodies.Single(b=>b.bodyName=="Mun");
        var kerbin=mun.referenceBody;
        bool outbound=resume=="pf-orbit" || resume=="pf-escort-contact";
        if(escortMode=="mission" && resume=="pf-orbit")
        {
            var meet=MeetFreight(v);while(meet.MoveNext())yield return meet.Current;
        }
        if(escortMode=="mission" && resume=="pf-escort-contact" && HighLogic.CurrentGame.Mode==Game.Modes.SANDBOX)
            BeginSandboxGuide(v,Freight());
        if(outbound)
        {
            phase="trans-munar-injection";
            var plan=TransferToMun(v,mun);
            Debug.Log(Tag+$"ESCORT PLAN outbound in {plan.Departure-FlightUT:F0}s, flight {(plan.Arrival-plan.Departure)/3600:F2}h, {plan.Cost:F1} m/s, predicted Mun Pe {plan.Periapsis:F0} m");
            var maneuver=LambertDeparture(v,plan);while(maneuver.MoveNext())yield return maneuver.Current;
            phase="mun-targeting";
            var correction=PeriapsisCorrection(v,path=>EnterMun(path,mun,FlightUT,plan.Arrival+1400),85000);
            while(correction.MoveNext())yield return correction.Current;
            Save("pf-mun-transfer",v);
        }
        if(outbound || resume=="pf-mun-transfer")
        {
            phase="mun-encounter";
            var entry=EnterMun(v.orbit,mun,FlightUT,FlightUT+55000);
            Need(entry!=null,"Transfer has no Mun encounter");
            var coast=CrossSphere(v,mun,mun,entry.UT);while(coast.MoveNext())yield return coast.Current;
            Save("pf-mun-approach",v);
        }
        if(outbound || resume=="pf-mun-transfer" || resume=="pf-mun-approach")
        {
            phase="mun-orbit-insertion";
            var capture=CircularizeAtPeriapsis(v,12000);while(capture.MoveNext())yield return capture.Current;
            Need(v.orbit.ApA<250000,"The Mun capture exceeds the escort altitude");
            Save("pf-mun-orbit",v);
        }
        if(escortMode=="mission" && v.mainBody==mun && v.orbit.eccentricity<1 && resume!="pf-mun-escort" && resume!="pf-mun-formation")
        {
            var escort=ConfirmMunarEscort(v);while(escort.MoveNext())yield return escort.Current;
        }
        if(resume!="pf-kerbin-return" && resume!="pf-kerbin-capture")
        {
            phase="trans-kerbin-injection";
            Stores(v,"before trans-Kerbin injection");
            var departure=ReturnWindow(v);
            Debug.Log(Tag+$"ESCORT PLAN return in {departure.Departure-FlightUT:F0}s, {departure.Cost:F1} m/s, Kerbin Pe {departure.Periapsis:F0} m, inclination {departure.Inclination:F2}");
            var leave=ReturnBurn(v,departure);while(leave.MoveNext())yield return leave.Current;
            phase="kerbin-targeting";
            var correction=PeriapsisCorrection(v,path=>ExitMun(path,mun,FlightUT),93000);
            while(correction.MoveNext())yield return correction.Current;
            Save("pf-kerbin-return",v);
        }
        if(resume!="pf-kerbin-capture")
        {
            phase="kerbin-encounter";
            var exit=ExitMun(v.orbit,mun,FlightUT);Need(exit!=null,"Return has no Mun escape");
            var coast=CrossSphere(v,kerbin,mun,exit.UT);while(coast.MoveNext())yield return coast.Current;
            if(v.orbit.PeA<81000 || v.orbit.PeA>120000)
            {
                phase="kerbin-periapsis-trim";
                var localCorrection=PeriapsisCorrection(v,path=>new Boundary{Path=path},93000);
                while(localCorrection.MoveNext())yield return localCorrection.Current;
            }
            phase="kerbin-orbit-insertion";
            var capture=CircularizeAtPeriapsis(v,71000);while(capture.MoveNext())yield return capture.Current;
            phase="return-plane-alignment";
            var plane=EquatorialReturn(v);while(plane.MoveNext())yield return plane.Current;
            Save("pf-kerbin-capture",v);
        }
        Stores(v,"before deorbit");
        var descent=Deorbit(v);while(descent.MoveNext())yield return descent.Current;
        var land=Land(v);while(land.MoveNext())yield return land.Current;
    }

    IEnumerator SunlitEscort(Vessel v,string source)
    {
        Need(source=="pf-mun-formation" && CheckEscortSave(source)==5 && v.mainBody.bodyName=="Mun",
             "The sunlit photo needs the original flown 5/6 Mun formation");
        var freight=Freight();
        // Different orbital periods can take the two ships kilometres apart before sunrise.
        // Rendezvous at the lit point on the freighter's own orbit.
        phase="sunward-photo-rendezvous";
        var plan=RendezvousWindow(v,freight,true);
        var transfer=LambertDeparture(v,plan);while(transfer.MoveNext())yield return transfer.Current;
        var coast=Coast(v,plan.Arrival-80);while(coast.MoveNext())yield return coast.Current;
        var approach=FlyToFreight(v,freight,true,true);while(approach.MoveNext())yield return approach.Current;
        phase="sunward-photo-attitude";
        double started=FlightUT,light=0,aimError=180;
        while(FlightUT-started<28)
        {
            var sun=(Planetarium.fetch.Sun.position-v.GetWorldPos3D()).normalized;
            var course=v.obt_velocity.normalized;
            var nose=(course-.75*Vector3d.Dot(course,sun)*sun).normalized;
            var axis=v.ReferenceTransform.up;
            var level=Vector3.ProjectOnPlane((Vector3)(-Up(v)),axis);
            var dark=Vector3.ProjectOnPlane((Vector3)(-sun),axis);
            Point(v,nose,true,Vector3.SignedAngle(level,dark,axis));
            aimError=Vector3d.Angle(axis,nose);
            light=Vector3d.Dot(-v.ReferenceTransform.forward,sun);
            if(aimError<2 && light>.87 && v.rootPart.rb.angularVelocity.magnitude<.04)break;
            Record(v);yield return new WaitForFixedUpdate();
        }
        double range,speed;
        Separation(v,freight,out range,out speed);
        double elevation=90-Vector3d.Angle(Up(v),Planetarium.fetch.Sun.position-v.GetWorldPos3D());
        Debug.Log(Tag+$"ESCORT SUNWARD PHOTO: {elevation:F1} deg Sun, upper wing light cosine {light:F3}, attitude error {aimError:F2} deg, spacing {range:F1} m at {speed:F2} m/s");
        // Allow the small orbital drift during the attitude slew after the 95 m photo approach.
        Need(elevation>=25 && light>.75 && range>=70 && range<=125 && speed<1.2 &&
             v.parts.Count==20 && freight.parts.Count==14 && v.GetCrewCount()==2,
             "The sunward physical formation does not meet the two-ship photo conditions");
        Save("pf-mun-sunward-formation",v);
        Need(CheckEscortSave("pf-mun-sunward-formation")==5,"The sunward photo lost the original escort progress");
    }
}
