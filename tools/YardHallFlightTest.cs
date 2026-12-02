// A physical, isolated Career flight from the packaged polar handoff to the surveyed eastern pad.
// This pilot uses flight controls and normal staging. The model, fuel, vessel orbits and ground poses stay live.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ContractConfigurator;
using FAMSeasons;
using KSP.UI.Screens;
using UnityEngine;

public sealed partial class CareerOfferSmoke
{
    sealed class YardHallPilot
    {
        internal Vessel Ship;
        internal float Throttle;
        internal Vector3 Stick;

        internal void Drive(FlightCtrlState input)
        {
            input.mainThrottle = Throttle;
            input.pitch = Stick.x;
            input.roll = Stick.y;
            input.yaw = Stick.z;
        }

        internal void ThrustAlong(Vector3d vector, double fraction)
        {
            Stick = FlightAttitude.Stick(Ship, vector, false);
            double alignment = Math.Max(0, Vector3d.Dot(Ship.ReferenceTransform.up, vector.normalized));
            Throttle = Mathf.Clamp01((float)(fraction * alignment));
        }

        internal void Cut()
        {
            Stick = Vector3.zero;
            Throttle = 0;
            FlightInputHandler.state.mainThrottle = 0;
        }
    }

    static double HallUT => Planetarium.GetUniversalTime();
    static Vector3d HallUp(Vessel v) => (v.GetWorldPos3D() - v.mainBody.position).normalized;
    static bool HallType(Part p, string name) => p.partInfo.name.Replace('.', '_') == name;
    static double HallFuel(Part p) => (p.Resources.Get("LiquidFuel").amount + p.Resources.Get("Oxidizer").amount)*.005;

    // Signed great-circle distance along the present ground track, valid also on the far side of the Mun.
    static double HallDownrange(Vessel v, Vector3d target)
    {
        var up = HallUp(v);
        var tangent = Vector3d.Exclude(up, v.srf_velocity).normalized;
        var aim = (target - v.mainBody.position).normalized;
        return v.mainBody.Radius * Math.Atan2(Vector3d.Dot(tangent, aim), Vector3d.Dot(up, aim));
    }

    static void HallSnapshot(string folder, string name)
    {
        var save = HighLogic.CurrentGame.Updated(GameScenes.FLIGHT);
        save.startScene = GameScenes.FLIGHT;
        GamePersistence.SaveGame(save, name, folder, SaveMode.OVERWRITE);
    }

    static IEnumerator HallStage(int stage)
    {
        double until = HallUT + 15;
        while (!StageManager.CanSeparate)
        {
            Need(HallUT < until, "Power hall stock staging lock did not clear");
            yield return new WaitForFixedUpdate();
        }
        Need(StageManager.CurrentStage == stage, $"Power hall expected stage {stage}, found {StageManager.CurrentStage}");
        StageManager.ActivateNextStage();
        yield return new WaitForFixedUpdate();
    }

    static void HallSample(StreamWriter file, string eventName, Vessel ship, Part frame, Part upper,
                           Vector3d target, double throttle)
    {
        var distance = Vector3d.Exclude(HallUp(ship), target - ship.GetWorldPos3D()).magnitude;
        file.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "{0},{1:F3},{2:F6},{3:F6},{4:F3},{5:F3},{6:F3},{7:F3},{8:F3},{9:F3},{10:F3},{11},{12}",
            eventName,HallUT,ship.latitude,ship.longitude,ship.radarAltitude,distance,ship.srfSpeed,ship.verticalSpeed,
            upper==null || upper.vessel!=ship ? 0 : HallFuel(upper),HallFuel(frame),throttle,ship.parts.Count,frame.flightID));
        file.Flush();
    }

    // Call before or after clearing the eight advance frames. Focus uses a real named save so even previously
    // unloaded cargo and all contract-assigned IDs survive switching from the yard into the orbital vessel.
    static IEnumerator LandYardHall(string folder, SeasonTwoFlightLog ledger)
    {
        var flight=ActiveConstruction();
        var fixture=flight.Behaviours.OfType<FlightFixture>().Single(f=>f.Key==SeasonTwoFlightLog.HallFlight);
        uint hallId=fixture.PartId("famExpansionHall"), frameId=fixture.PartId("famExpansionFrame");
        var orbital=ContractVesselTracker.Instance.GetAssociatedVessel(SeasonTwoFlightLog.HallFlight);
        Need(orbital!=null && orbital.mainBody.bodyName=="Mun" && orbital.situation==Vessel.Situations.ORBITING,
             "Power hall has no native orbital handoff");
        Need(Math.Abs(orbital.orbit.PeA-15000)<500 && Math.Abs(orbital.orbit.ApA-15000)<500 &&
             Math.Abs(orbital.orbit.inclination-90)<1 && !ledger.Check("LandYardHall"),
             "Power hall did not start in its uncredited 15 km polar orbit");
        if(FlightGlobals.ActiveVessel!=orbital || orbital.packed)
        {
            HallSnapshot(folder,"construction-hall-switch");
            yield return Focus(GamePersistence.LoadGame("construction-hall-switch",folder,true,false),orbital.id);
            ledger=ActiveConstruction().Behaviours.OfType<SeasonTwoFlightLog>().Single();
        }
        var ship=FlightGlobals.ActiveVessel;
        var hall=ship.parts.Single(p=>p.flightID==hallId && HallType(p,"famExpansionHall"));
        var frame=ship.parts.Single(p=>p.flightID==frameId && HallType(p,"famExpansionFrame"));
        var upper=ship.parts.Single(p=>HallType(p,"famSeaUpperTank"));
        var transfer=ship.parts.Single(p=>HallType(p,"famSeaUpperMotor")).FindModuleImplementing<ModuleEngines>();
        var cradle=ship.parts.Single(p=>HallType(p,"famSeaHeavyCradle"));
        var sparks=ship.parts.Where(p=>HallType(p,"liquidEngineMini_v2")).Select(p=>p.FindModuleImplementing<ModuleEngines>()).ToArray();
        var retained=ship.parts.Where(p=>p!=upper && p!=cradle && p!=transfer.part).Select(p=>p.flightID).OrderBy(n=>n).ToArray();
        Need(transfer.EngineIgnited && sparks.Length==4 && sparks.All(e=>!e.EngineIgnited) && StageManager.CurrentStage==2,
             "Handoff requires an armed transfer motor, an intact cradle and four cold Sparks above its final stage");
        double startFuel=HallFuel(frame), startUpper=HallFuel(upper);
        Need(Math.Abs(startFuel-2.8)<.009 && Math.Abs(startUpper-3)<.03,"Wrong independent tank loads in the polar start");
        var body=ship.mainBody;
        var habitat=FlightGlobals.Vessels.Single(v=>v.mainBody==body && v.Landed &&
            (v.loaded ? v.parts.Any(p=>HallType(p,"famJamestown")) : v.protoVessel.protoPartSnapshots.Any(p=>p.partName=="famJamestown")));
        // The old isolated desktop clone can still replay its original east approach.
        // New releases choose the measured hall pad of the habitat actually in this save.
        var survey=GameDatabase.Instance.GetConfigNodes("FAM_JAMESTOWN_SITE").SingleOrDefault();
        double eastOffset=64,northOffset=0,baseLat=habitat.latitude,baseLon=habitat.longitude;
        if(survey!=null) {
            double coordinate(ConfigNode n,string field) => double.Parse(n.GetValue(field),System.Globalization.CultureInfo.InvariantCulture);
            var nearest=new[]{survey,survey.GetNode("LEGACY_SITE")}.Where(n=>n!=null).OrderBy(n=>
                SeasonTwoFlightLog.SurfaceRange(body.Radius,baseLat,baseLon,coordinate(n,"latitude"),coordinate(n,"longitude"))).First();
            var pad=nearest.GetNodes("PAD").Single(n=>n.GetValue("role")=="hall");
            eastOffset=coordinate(pad,"east");northOffset=coordinate(pad,"north");
        }
        double latitude=baseLat+northOffset/body.Radius*180/Math.PI;
        double longitude=baseLon+eastOffset/body.Radius/Math.Cos(baseLat*Math.PI/180)*180/Math.PI;
        double terrain=body.pqsController.GetSurfaceHeight(body.GetRelSurfaceNVector(latitude,longitude))-body.Radius;
        Func<Vector3d> target=()=>body.GetWorldSurfacePosition(latitude,longitude,terrain);
        double originDistance=Vector3d.Distance(body.GetWorldSurfacePosition(habitat.latitude,habitat.longitude,terrain),target());
        double expected=Math.Sqrt(eastOffset*eastOffset+northOffset*northOffset)*(1+terrain/body.Radius);
        Need(Math.Abs(originDistance-expected)<.3 && originDistance>=20 && originDistance<=250,"Incorrect surveyed hall target");
        var parked=FlightGlobals.Vessels.Where(v=>v!=ship && v.mainBody==body && v.Landed).ToArray();
        double ClosestParked() => parked.Where(v=>v!=null).Select(v=>Vector3d.Distance(
            body.GetWorldSurfacePosition(v.latitude,v.longitude,0),body.GetWorldSurfacePosition(ship.latitude,ship.longitude,0))).DefaultIfEmpty(double.PositiveInfinity).Min();
        var pilot=new YardHallPilot{Ship=ship};
        var tick=new WaitForFixedUpdate();
        var tracePath=Path.Combine(KSPUtil.ApplicationRootPath,"saves",folder,"construction-hall-descent.csv");
        var file=new StreamWriter(tracePath,false);
        file.WriteLine("event,UT,latitude,longitude,radar_m,miss_m,surface_mps,vertical_mps,upper_prop_t,hall_prop_t,throttle,parts,frame_id");
        ship.OnFlyByWire+=pilot.Drive;
        try
        {
            ship.Autopilot.Disable();ship.ActionGroups.SetGroup(KSPActionGroup.SAS,false);
            pilot.Cut();HallSnapshot(folder,"construction-hall-orbit");
            HallSample(file,"polar-orbit",ship,frame,upper,target(),0);
            double limit=HallUT+1.25*ship.orbit.period;
            // Warp only during unpowered orbital coast, then turn at normal physics well before the brake.
            while(true)
            {
                Need(HallUT<limit && ship.state!=Vessel.State.DEAD,"No approach to the Shackleton latitude on this polar pass");
                double along=HallDownrange(ship,target());
                if(along>=0 && along<71000)break;
                double coast=along>=0 ? along-71000 : 2*Math.PI*body.Radius+along-71000;
                int rate=coast>180000?3:coast>65000?2:coast>12000?1:0;
                if(TimeWarp.CurrentRateIndex!=rate)TimeWarp.SetRate(rate,false);
                yield return null;
            }
            TimeWarp.SetRate(0,true);
            while(ship.packed || TimeWarp.CurrentRateIndex!=0)yield return null;
            // Prepare the actual retro-braking vector before the burn. The transfer tank alone supplies this phase.
            double startBrake=HallUT;
            while(true)
            {
                Need(HallUT-startBrake<170 && ship.radarAltitude>4300 && ship.state!=Vessel.State.DEAD,"Transfer brake missed the launch window");
                var up=HallUp(ship);
                var horizontal=Vector3d.Exclude(up,ship.srf_velocity);
                var remaining=Vector3d.Exclude(up,target()-ship.GetWorldPos3D());
                var desired=remaining.normalized*Math.Min(260,Math.Max(85,remaining.magnitude/175));
                var change=desired-horizontal;
                if(change.magnitude<5 || HallFuel(upper)<.70)break;
                double along=HallDownrange(ship,target());
                bool fire=along<41500;
                pilot.ThrustAlong(change,fire?Math.Min(1,change.magnitude/(.85*transfer.maxThrust/ship.GetTotalMass())):0);
                yield return tick;
            }
            pilot.Cut();yield return tick;
            double upperLeft=HallFuel(upper);
            Need(startUpper-upperLeft>.32 && Math.Abs(HallFuel(frame)-startFuel)<.008,
                 "Native upper-stage braking did not spend the independent transfer propellant");
            Debug.Log(Tag+$"HALL TRANSFER BRAKE used {startUpper-upperLeft:F3} t upper fuel, deck retained {HallFuel(frame):F3} t, {ship.srfSpeed:F1} m/s at {ship.radarAltitude:F0} m");
            HallSample(file,"upper-brake",ship,frame,upper,target(),0);HallSnapshot(folder,"construction-hall-upper-brake");
            yield return HallStage(2);
            double until=HallUT+6;
            while(HallUT<until && (cradle.vessel==hall.vessel || hall.ShieldedFromAirstream))yield return tick;
            Need(hall.vessel==ship && cradle.vessel!=ship && upper.vessel!=ship && !hall.ShieldedFromAirstream &&
                 retained.SequenceEqual(ship.parts.Select(p=>p.flightID).OrderBy(n=>n)) && sparks.All(e=>!e.EngineIgnited),
                 "The normal cradle stage did not clear shroud and transfer hardware while preserving every hall fitting");
            HallSample(file,"cradle-clear",ship,frame,upper,target(),0);HallSnapshot(folder,"construction-hall-cradle-away");
            yield return HallStage(1);
            Need(sparks.All(e=>e.EngineIgnited) && StageManager.CurrentStage==0,"The final stage did not arm exactly four real Spark engines");
            var radar=ship.parts.Single(p=>HallType(p,"famLandingRadar")).Modules.Cast<PartModule>().Single(m=>m.moduleName=="FAMLandingRadar");
            Need(radar.Events["OpenRadar"]!=null && radar.Events["OpenRadar"].guiActive,"Missing flight radar menu on the released hall");
            radar.Events["OpenRadar"].Invoke();
            double start=HallUT, nextSample=0, touchSpeed=0;
            bool approachSaved=false,finalSaved=false,usedSparks=false;
            while(!ship.Landed)
            {
                Need(HallUT-start<850 && ship.state!=Vessel.State.DEAD && !ship.packed && TimeWarp.CurrentRateIndex==0 &&
                     sparks.All(e=>e!=null && e.EngineIgnited) && HallFuel(frame)>.003,"The physical powered hall descent failed");
                var up=HallUp(ship);
                var velocity=Vector3d.Exclude(up,ship.srf_velocity);
                var offset=Vector3d.Exclude(up,target()-ship.GetWorldPos3D());
                double height=Math.Max(0,ship.radarAltitude-1.85);
                double gravity=body.gravParameter/Math.Pow(body.Radius+ship.altitude,2);
                double maximum=sparks.Sum(e=>e.maxThrust)/ship.GetTotalMass();
                double down=-Math.Min(45,Math.Sqrt(.65*.65+1.25*height));
                if(offset.magnitude>3000 && height<3000)down=Math.Max(-3,down);
                if(height<40 && offset.magnitude>3)down=Math.Max(-.35,down);
                if(height<4)down=-.55;
                double vertical=Math.Max(.08,Math.Min(maximum,gravity-velocity.sqrMagnitude/(body.Radius+ship.altitude)+
                    .75*(down-ship.verticalSpeed)+(down> -44.9 && height>4?.55:0)));
                // Above the flare, couple downrange velocity to remaining vertical flight time. This
                // keeps the four Sparks from re-accelerating to orbital speed after transfer braking.
                double flare=Math.Min(height,1620);
                double flightTime=Math.Max(1,(height-flare)/45+2*(Math.Sqrt(.65*.65+1.25*flare)-.65)/1.25);
                double speed=Math.Min(315,Math.Min(.19*offset.magnitude,Math.Sqrt(2*4.8*offset.magnitude)));
                if(height>1500)speed=Math.Min(speed,Math.Max(45,1.10*offset.magnitude/flightTime));
                var lateral=Vector3.ClampMagnitude((Vector3)((offset.normalized*speed-velocity)*.70),
                            (float)Math.Sqrt(Math.Max(0,maximum*maximum-vertical*vertical)));
                var force=up*vertical+(Vector3d)lateral;
                pilot.ThrustAlong(force,force.magnitude/maximum);
                if(height<1600 && Vector3d.Dot(up,force.normalized)>.85)
                {
                    var east=body.GetWorldSurfacePosition(latitude,longitude+.001,terrain)-target();
                    float angle=Vector3.SignedAngle(Vector3.ProjectOnPlane(hall.transform.right,(Vector3)up),(Vector3)east,(Vector3)up);
                    float rate=Vector3.Dot(hall.rb.angularVelocity,ship.ReferenceTransform.up);
                    var stick=pilot.Stick; stick.y=Mathf.Clamp(-4*(Mathf.Clamp(angle*Mathf.Deg2Rad*.8f,-.35f,.35f)-rate),-1,1);
                    pilot.Stick=stick;
                }
                usedSparks|=sparks.All(e=>e.finalThrust>.15);
                if(height<4)touchSpeed=ship.srfSpeed;
                if(!approachSaved && height<1200){approachSaved=true;HallSnapshot(folder,"construction-hall-approach");}
                if(!finalSaved && height<120){finalSaved=true;HallSnapshot(folder,"construction-hall-final");}
                if(HallUT>=nextSample)
                {
                    HallSample(file,"descent",ship,frame,upper,target(),pilot.Throttle);
                    Debug.Log(Tag+$"HALL DESCENT {height:F1} m AGL, {offset.magnitude:F0} m to eastern pad, {velocity.magnitude:F1} m/s horizontal, {ship.verticalSpeed:F1} m/s vertical, {HallFuel(frame):F3} t");
                    nextSample=HallUT+12;
                }
                yield return tick;
            }
            pilot.Cut();HallSample(file,"contact",ship,frame,upper,target(),0);
            double contact=HallUT, stable=0, previous=HallUT;
            while(stable<30)
            {
                Need(ship.state!=Vessel.State.DEAD && HallUT-contact<90,"Power hall never settled on the surveyed shelf");
                bool resting=ship.Landed && ship.srfSpeed<.5 && Vector3d.Angle(ship.ReferenceTransform.up,HallUp(ship))<15;
                stable=resting?stable+HallUT-previous:0;previous=HallUT;
                yield return tick;
            }
            double miss=Vector3d.Exclude(HallUp(ship),target()-ship.GetWorldPos3D()).magnitude;
            Need(retained.SequenceEqual(ship.parts.Select(p=>p.flightID).OrderBy(n=>n)) && hall.vessel==frame.vessel &&
                 usedSparks && startFuel-HallFuel(frame)>.12 && touchSpeed<2.1 && miss<6 && ClosestParked()>15 && ledger.Check("LandYardHall"),
                 $"Final hall ledger failed: {touchSpeed:F2} m/s contact, {miss:F2} m miss, {ClosestParked():F1} m from parked ship, objective={ledger.Check("LandYardHall")}");
            HallSample(file,"30-seconds-stable",ship,frame,upper,target(),0);
            HallSnapshot(folder,"construction-hall-landed");
            Debug.Log(Tag+$"HALL TOUCHDOWN {touchSpeed:F2} m/s, {ship.latitude:F6}/{ship.longitude:F6}, {miss:F2} m from eastern shelf centre, {HallFuel(frame):F3} t retained, native objective credited after 30 s; hull {hall.flightID}, frame {frame.flightID}");
        }
        finally
        {
            pilot.Cut();
            if(ship!=null)ship.OnFlyByWire-=pilot.Drive;
            file.Dispose();
        }
    }
}
