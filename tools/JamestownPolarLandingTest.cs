// Isolated desktop test. The complete Season 1 orbital habitat is flown with stock pilot inputs.
using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using FAMSeasons;
using UnityEngine;

public sealed partial class CareerOfferSmoke
{
    static IEnumerator LandSeasonOneJamestown(string folder)
    {
        var ship=FlightGlobals.ActiveVessel;
        Need(ship!=null && ship.mainBody.bodyName=="Mun" && ship.situation==Vessel.Situations.ORBITING &&
             Math.Abs(ship.orbit.PeA-34000)<100 && Math.Abs(ship.orbit.ApA-34000)<100 && Math.Abs(ship.orbit.inclination-90)<.05,
             "Focus the packaged Season 1.3 Jamestown vessel in its 34 km polar orbit");
        var tick=new WaitForFixedUpdate();
        TimeWarp.SetRate(0,true);
        double ready=Time.realtimeSinceStartup+30;
        while(ship.packed || ship.rootPart==null || ship.rootPart.rb==null || !FlightGlobals.ready) {
            Need(Time.realtimeSinceStartup<ready,"The Season 1 habitat did not unpack");
            yield return null;
        }
        var body=ship.mainBody;
        var template=ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath,"saves","scenarios","FAM S1.3 - Jamestown Campaign.sfs")).GetNode("GAME");
        var packed=template.GetNode("FLIGHTSTATE").GetNodes("VESSEL").Single(v=>v.GetValue("name")=="Jamestown");
        var expected=packed.GetNodes("PART").Select(p=>uint.Parse(p.GetValue("persistentId"),CultureInfo.InvariantCulture)).OrderBy(n=>n).ToArray();
        bool Intact() => ship!=null && ship.state!=Vessel.State.DEAD && !ship.packed && ship.parts.Count==expected.Length &&
            expected.SequenceEqual(ship.parts.Select(p=>p.persistentId).OrderBy(n=>n));
        var hull=ship.rootPart;
        var pads=ship.parts.Where(p=>HallType(p,"famJamestownFootpad")).ToArray();
        var engines=ship.parts.Where(p=>HallType(p,"liquidEngineMini_v2")).Select(p=>p.FindModuleImplementing<ModuleEngines>()).ToArray();
        var tanks=ship.parts.Where(p=>HallType(p,"famJamestownDescentTank")).ToArray();
        double Fuel() => tanks.Sum(HallFuel);
        double Charge() => ship.parts.Select(p=>p.Resources.Get("ElectricCharge")).Where(r=>r!=null).Sum(r=>r.amount);
        Need(Intact() && HallType(hull,"famJamestown") && ship.GetCrewCount()==0 && pads.Length==4 && tanks.Length==4 &&
             engines.Length==4 && engines.All(e=>e!=null && e.EngineIgnited && Math.Abs(e.thrustPercentage-35)<.1) &&
             ship.parts.Any(p=>HallType(p,"famJamestownFrame")) && ship.parts.Any(p=>HallType(p,"famJamestownAirlock")) &&
             Math.Abs(Fuel()-1.76)<.015,"The 34 km checkpoint no longer contains the complete fueled Season 1 flight assembly");

        var guide=UnityEngine.Object.FindObjectOfType<FAMScenarioObjectives>();
        var savedPlan=new ConfigNode("SCENARIO");
        if(guide!=null) guide.OnSave(savedPlan);
        ConfigNode Plan(ConfigNode n) => n?.GetNodes("OPERATION").FirstOrDefault(p=>p.GetValue("mission")=="jamestown");
        var marker=Plan(savedPlan) ?? Plan(template.GetNodes("SCENARIO").Single(s=>s.GetValue("name")=="FAMScenarioObjectives"));
        double Number(ConfigNode n,string field) => double.Parse(n.GetValue(field),CultureInfo.InvariantCulture);
        double lat=Number(marker,"siteLatitude"), lon=Number(marker,"siteLongitude");
        var chartPath=Path.Combine(KSPUtil.ApplicationRootPath,"GameData","FAMSeasons","Season1","JamestownSite.cfg");
        double ground=body.pqsController.GetSurfaceHeight(body.GetRelSurfaceNVector(lat,lon))-body.Radius;
        double heading=180;
        if(File.Exists(chartPath)) {
            var chart=ConfigNode.Load(chartPath).GetNode("FAM_JAMESTOWN_SITE");
            Need(SeasonTwoFlightLog.SurfaceRange(body.Radius,lat,lon,Number(chart,"latitude"),Number(chart,"longitude"))<.1,
                 "The scenario waypoint and the installed habitat survey are different");
            ground=Number(chart.GetNodes("PAD").Single(p=>p.GetValue("role")=="habitat"),"ground");
            heading=Number(chart,"heading");
        }
        Vector3d Target() => body.GetWorldSurfacePosition(lat,lon,ground);
        double Miss() => SeasonTwoFlightLog.SurfaceRange(body.Radius,ship.latitude,ship.longitude,lat,lon);
        double Thrust() => engines.Sum(e=>e.maxThrust*e.thrustPercentage*.01);
        var pilot=new YardHallPilot{Ship=ship};
        var path=Path.Combine(KSPUtil.ApplicationRootPath,"saves",folder,"jamestown-s1-polar-descent.csv");
        using(var file=new StreamWriter(path,false)) {
            file.WriteLine("phase,ut_s,latitude,longitude,radar_m,miss_m,vertical_mps,horizontal_mps,fuel_t,ec,tilt_deg,throttle,parts");
            void Record(string phase) {
                var vertical=HallUp(ship);
                file.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1:F2},{2:F6},{3:F6},{4:F3},{5:F2},{6:F3},{7:F3},{8:F4},{9:F2},{10:F3},{11:F3},{12}",
                    phase,HallUT,ship.latitude,ship.longitude,ship.radarAltitude,Miss(),ship.verticalSpeed,
                    Vector3d.Exclude(vertical,ship.srf_velocity).magnitude,Fuel(),Charge(),
                    Vector3d.Angle(hull.transform.up,vertical),pilot.Throttle,ship.parts.Count));
                file.Flush();
            }
            ship.OnFlyByWire+=pilot.Drive;
            try {
                pilot.Cut(); ship.Autopilot.Disable(); ship.ActionGroups.SetGroup(KSPActionGroup.SAS,false);
                double downrange=HallDownrange(ship,Target());
                Need(downrange>45000 && downrange<130000,"The habitat is outside its original descending first-pass approach: "+downrange);
                double start=HallUT;
                double flightTime=Math.Max(260,Math.Min(380,148+downrange/ship.srfSpeed));
                HallSnapshot(folder,"jamestown-s1-polar-orbit");
                Record("34km-orbit");
                double nextSample=start, contactSpeed=0;
                bool terminal=false, thrust=false;
                while(!ship.Landed) {
                    Need(Intact() && FlightGlobals.ActiveVessel==ship && TimeWarp.CurrentRateIndex==0 &&
                         HallUT-start<flightTime+120 && engines.All(e=>e.EngineIgnited) && Fuel()>.002 && Charge()>0,
                         "The powered Season 1 habitat lost control, propellant or an original assembly part");
                    var up=HallUp(ship);
                    var site=Target();
                    var siteUp=(site-body.position).normalized;
                    var velocity=ship.srf_velocity;
                    var lateral=Vector3d.Exclude(up,velocity);
                    double gravity=body.gravParameter/Math.Pow(body.Radius+ship.altitude,2);
                    double maximum=Thrust()/ship.GetTotalMass();
                    double bottom=pads.Max(p=>Vector3d.Dot(ship.CoM-(Vector3d)p.transform.position,up))+.10;
                    double height=Math.Max(0,ship.radarAltitude-bottom);
                    double remaining=flightTime-(HallUT-start);
                    if(!terminal && (remaining<7 || height<90 && Miss()<120)) {
                        terminal=true; Record("terminal-entry");
                        HallSnapshot(folder,"jamestown-s1-polar-terminal");
                    }
                    Vector3d acceleration;
                    if(!terminal) {
                        // Cubic powered-descent guidance to 65 m above the surveyed site with 3 m/s downward.
                        // Recompute in the rotating body frame on every physics tick. Lunar curvature is included
                        // in the actual 3-D displacement to the aim point and in the local gravitational acceleration.
                        var offset=site+65*siteUp-ship.GetWorldPos3D();
                        acceleration=6*offset/(remaining*remaining)-(4*velocity-6*siteUp)/remaining+gravity*up;
                    } else {
                        var offset=Vector3d.Exclude(up,site-ship.GetWorldPos3D());
                        double down=-Math.Min(8,Math.Sqrt(.55*.55+.65*height));
                        if(height<30 && (offset.magnitude>5 || lateral.magnitude>1.5)) down=Math.Max(-.4,down);
                        if(height<3) down=-.55;
                        double lift=Math.Max(.15,Math.Min(maximum,gravity+.70*(down-ship.verticalSpeed)+
                            (down> -7.99 && height>3?.28:0)));
                        double speed=Math.Min(9,Math.Min(.23*offset.magnitude,Math.Sqrt(2*1.5*offset.magnitude)));
                        var correction=Vector3.ClampMagnitude((Vector3)((offset.normalized*speed-lateral)*.7),
                            (float)Math.Sqrt(Math.Max(0,maximum*maximum-lift*lift)));
                        acceleration=up*lift+(Vector3d)correction;
                    }
                    pilot.ThrustAlong(acceleration,Math.Min(1,acceleration.magnitude/maximum));
                    if(height<850 && Vector3d.Dot(up,acceleration.normalized)>.9) {
                        var east=(body.GetWorldSurfacePosition(lat,lon+.001,ground)-site).normalized;
                        var north=(body.GetWorldSurfacePosition(lat+.001,lon,ground)-site).normalized;
                        var sideways=east*Math.Cos(heading*Math.PI/180)-north*Math.Sin(heading*Math.PI/180);
                        float angle=Vector3.SignedAngle(Vector3.ProjectOnPlane(hull.transform.right,(Vector3)up),(Vector3)sideways,(Vector3)up);
                        float rate=Vector3.Dot(hull.rb.angularVelocity,ship.ReferenceTransform.up);
                        var stick=pilot.Stick; stick.y=Mathf.Clamp(-4*(Mathf.Clamp(angle*Mathf.Deg2Rad*.8f,-.35f,.35f)-rate),-1,1);
                        pilot.Stick=stick;
                    }
                    thrust|=engines.All(e=>e.finalThrust>.15);
                    if(height<4) contactSpeed=ship.srfSpeed;
                    if(HallUT>=nextSample) { Record(terminal?"terminal":"powered"); nextSample=HallUT+(terminal?.5:4); }
                    yield return tick;
                }
                pilot.Cut(); Record("touchdown");
                double touched=HallUT, stableSince=HallUT;
                while(HallUT-stableSince<30) {
                    Need(Intact() && HallUT-touched<100,"The original habitat did not settle on all its retained hardware");
                    if(!ship.Landed || ship.srfSpeed>=.5 || Vector3d.Angle(hull.transform.up,HallUp(ship))>=15 || Charge()<100)
                        stableSince=HallUT;
                    yield return tick;
                }
                Record("30s-stable");
                var vertical=(Vector3)HallUp(ship);
                double Clearance(Vector3 position) => Vector3.Dot(position-YardSoil(position,vertical,6).point,vertical);
                var footGaps=pads.Select(p=>p.GetComponentsInChildren<Collider>().Where(c=>c.enabled && !c.isTrigger &&
                    c.GetComponentInParent<Part>()==p).Min(c=>Clearance(c.ClosestPoint(c.bounds.center-vertical*4)))).ToArray();
                double lowestBell=engines.SelectMany(e=>e.thrustTransforms).Min(t=>Clearance(t.position));
                Debug.Log(Tag+" S1 JAMESTOWN four physical shoe clearances (m): "+
                    string.Join(", ",footGaps.Select(d=>d.ToString("F3",CultureInfo.InvariantCulture)))+
                    $"; lowest Spark exit {lowestBell:F3} m");
                Need(footGaps.All(gap=>Math.Abs(gap)<.12) && lowestBell>.08,
                     "A Jamestown foot or Spark exit did not clear the measured ground correctly");
                Need(thrust && contactSpeed>0 && contactSpeed<2.1 && Miss()<20 && Fuel()<1.74 && Fuel()>.002,
                     $"S1 touchdown outside the test targets: {Miss():F2} m miss, {contactSpeed:F2} m/s contact, {Fuel():F3} t remaining");
                HallSnapshot(folder,"jamestown-s1-polar-landed");
                Debug.Log(Tag+$" S1 JAMESTOWN TOUCHDOWN: {ship.latitude:F7}, {ship.longitude:F7}, {Miss():F2} m from the marker, "+
                    $"{contactSpeed:F2} m/s last airborne speed, {Fuel():F4} t propellant, {Charge():F0} EC, "+
                    $"{Vector3d.Angle(hull.transform.up,HallUp(ship)):F3} deg tilt after 30 s; all {expected.Length} original parts retained.");
            } finally {
                pilot.Cut();
                if(ship!=null) ship.OnFlyByWire-=pilot.Drive;
            }
        }
    }
}
