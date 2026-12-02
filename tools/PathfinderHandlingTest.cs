// Repeatable pilot-input measurements in the disposable KSP player.
using System;
using System.Collections;
using System.Linq;
using KSP.UI.Screens;
using UnityEngine;

public sealed partial class PathfinderFlightTest
{
    string handling;

    static Vector3 BodyRates(Vessel v)
    {
        // Positive values follow the stock positive pitch, roll and yaw inputs.
        return -v.ReferenceTransform.InverseTransformDirection(v.rootPart.rb.angularVelocity) * Mathf.Rad2Deg;
    }

    static void ZeroRates(Vessel v)
    {
        var centerVelocity = v.rootPart.rb.velocity;
        foreach (var part in v.parts)
            if (part.rb != null)
            {
                part.rb.velocity = centerVelocity;
                part.rb.angularVelocity = Vector3.zero;
            }
    }

    IEnumerator AtmosphericHandling(Vessel v)
    {
        partsExpected = v.parts.Count;
        runwayLat=v.latitude;
        runwayLon=v.longitude;
        runwayAltitude=v.altitude-v.radarAltitude;
        var wheels = v.FindPartModulesImplementing<ModuleWheels.ModuleWheelSteering>();
        Debug.Log(Tag+$"GROUND MASS {handling}: {v.GetTotalMass():F1} t, local center {v.rootPart.transform.InverseTransformPoint((Vector3)v.CoM).ToString("F2")}");
        if (handling=="carrier" || handling=="stack")
            Need(v.parts.Count==partsExpected && v.FindPartModulesImplementing<ModuleEngines>().Count(e=>e.part.partInfo.name=="famCarrierTurbofan")==4 &&
                 Grounded(v,"GearSmall")==5,"The C-5 requires four installed engines and five loaded struts");
        Debug.Log(Tag + $"GEAR {handling}: {wheels.Count(w => w.steeringEnabled && w.part.FindModuleImplementing<ModuleWheelBase>().isGrounded)} steering wheels on the pavement");
        foreach (var wheel in wheels)
        {
            var tire=wheel.part.FindModuleImplementing<ModuleWheelBase>();
            if (tire.isGrounded) Debug.Log(Tag + $"AXLE {handling} {wheel.part.partInfo.name}: " +
                v.rootPart.transform.InverseTransformPoint(tire.Wheel.WheelCenter).ToString("F2"));
        }
        if (handling=="orbiter")
        {
            var tank=v.rootPart.Resources.Get("LiquidFuel");
            double original=tank.amount;
            foreach (double fuel in new[] { 0d,original })
            {
                tank.amount=fuel;
                // Allow the suspension to settle after changing the propellant load.
                double start=Planetarium.GetUniversalTime(), groundedSince=start;
                do
                {
                    yield return new WaitForFixedUpdate();
                    if (Grounded(v,"SmallGearBay")!=3) groundedSince=Planetarium.GetUniversalTime();
                } while (Planetarium.GetUniversalTime()-start<18 &&
                         (Planetarium.GetUniversalTime()-start<3 || Planetarium.GetUniversalTime()-groundedSince<1));
                var root=v.rootPart.transform;
                var center=root.InverseTransformPoint((Vector3)v.CoM);
                float axle=wheels.Where(w=>!w.steeringEnabled).Average(w=>
                    root.InverseTransformPoint(w.part.FindModuleImplementing<ModuleWheelBase>().Wheel.WheelCenter).y);
                Debug.Log(Tag+$"GROUND BALANCE {fuel:F0} LF: CoM {center.y:F3} m, main axle {axle:F3} m, " +
                          $"margin {center.y-axle:F3} m, {Grounded(v,"SmallGearBay")} tires grounded, pitch {Pitch(v):F2}°");
                Need(center.y>axle && Grounded(v,"SmallGearBay")==3,"The fuel range must retain a positive nose-wheel load");
                VerifyOrbiterTireContact(v);
            }
        }
        v.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
        v.Autopilot.Disable();
        v.ActionGroups.SetGroup(KSPActionGroup.Brakes, false);
        throttle = FlightInputHandler.state.mainThrottle = 1;
        StageManager.ActivateNextStage();
        phase = "handling-takeoff";
        bool airborne=false;
        var runwayOrigin=v.mainBody.GetRelSurfacePosition(v.latitude,v.longitude,0);
        while (v.radarAltitude < 900)
        {
            Check(v, 190);
            if (!airborne && v.radarAltitude>8 && wheels.All(w=>!w.part.FindModuleImplementing<ModuleWheelBase>().Wheel.IsGrounded))
            {
                airborne=true;
                double distance=(v.mainBody.GetRelSurfacePosition(v.latitude,v.longitude,0)-runwayOrigin).magnitude;
                Debug.Log(Tag + $"ROTATION {handling} airborne at {v.srfSpeed:F1} m/s, {distance:F0} m from start");
                Need(distance<2100,"The aircraft must rotate with runway remaining");
            }
            if (v.radarAltitude > 40) v.ActionGroups.SetGroup(KSPActionGroup.Gear, false);
            PitchTo(v, v.srfSpeed < 58 ? .5 : v.radarAltitude < 40 ? 10 : 15, East(v));
            yield return new WaitForFixedUpdate();
        }
        // Identical entry speed and incidence for the neutral trace and each opposing input.
        // After each setup, attitude and velocity evolve under ordinary stock physics.
        throttle = FlightInputHandler.state.mainThrottle = 0;
        foreach (var engine in v.FindPartModulesImplementing<ModuleEngines>())
            if (engine.EngineIgnited) engine.Shutdown();
        phase="manual-input";
        foreach (var speed in new[] { 110f, 175f })
        {
            double neutralPitch=0, neutralHeading=0;
            var reactionWheels=v.FindPartModulesImplementing<ModuleReactionWheel>();
            var wheelLimits=reactionWheels.Select(w=>w.authorityLimiter).ToArray();
            foreach (var command in new[] { Vector3.zero, Vector3.right, Vector3.left,
                                            Vector3.up, Vector3.down, Vector3.forward, Vector3.back })
            {
                stick = Vector3.zero;
                double settle=Planetarium.GetUniversalTime();
                while (Planetarium.GetUniversalTime()-settle<2 || BodyRates(v).magnitude>10)
                {
                    PitchTo(v, 4, East(v));
                    if (Planetarium.GetUniversalTime()-settle>5) break;
                    yield return new WaitForFixedUpdate();
                }
                stick=Vector3.zero;
                yield return new WaitForSeconds(.8f);
                var up = Up(v);
                v.Translate(up*(1200-v.altitude));
                var east = East(v);
                var nose = Quaternion.AngleAxis(-4, (Vector3)Vector3d.Cross(up, east)) * (Vector3)east;
                var belly = Vector3.ProjectOnPlane((Vector3)(-up), nose);
                v.SetRotation(Quaternion.LookRotation(belly, nose) * Quaternion.Inverse(v.rootPart.orgRot));
                v.ChangeWorldVelocity(east * speed - v.srf_velocity);
                ZeroRates(v);
                for (int i=0;i<reactionWheels.Count;i++)
                    reactionWheels[i].authorityLimiter=command.z==0 ? wheelLimits[i] : 0;
                stick = command * .5f;
                double start = Planetarium.GetUniversalTime();
                while (Planetarium.GetUniversalTime() - start < 1)
                {
                    Check(v, 280);
                    yield return new WaitForFixedUpdate();
                }
                var rate = BodyRates(v);
                var actual = new Vector3(v.ctrlState.pitch, v.ctrlState.roll, v.ctrlState.yaw);
                Debug.Log(Tag + $"PULSE {handling} at {speed} m/s command {actual.ToString("F2")} rates {rate.ToString("F2")} deg/s; " +
                          $"pitch/bank/heading {Pitch(v):F1}/{Bank(v):F1}/{Heading(v):F1}");
                if (command==Vector3.zero) { neutralPitch=Pitch(v); neutralHeading=Heading(v); }
                if (command.x!=0)
                    Need((Pitch(v)-neutralPitch)*command.x>2,"Pitch input failed to move the nose in the commanded direction");
                if (command.y!=0)
                    Need(Bank(v)*command.y>5 && Math.Abs(Bank(v))<(handling=="orbiter" ? 65 : 35),
                         "A one-second half-stick pulse must produce a controllable bank in either direction");
                if (command.z!=0)
                {
                    var rudder=v.FindPartModulesImplementing<ModuleControlSurface>()
                        .FirstOrDefault(s=>s.transformName=="carrierRudder");
                    if (rudder!=null)
                    {
                        var blade=rudder.part.FindModelTransform("carrierRudder");
                        float angle=Quaternion.Angle(Quaternion.identity,blade.localRotation);
                        Debug.Log(Tag+$"RUDDER {handling} at {speed} m/s: {angle:F1} deg, reaction wheels off");
                        Need(angle>4,"The vertical rudder did not deflect on yaw");
                    }
                    Need(Mathf.DeltaAngle((float)neutralHeading,(float)Heading(v))*command.z>.15f,
                         "The rudder failed to yaw in the commanded direction");
                }
            }
            for (int i=0;i<reactionWheels.Count;i++) reactionWheels[i].authorityLimiter=wheelLimits[i];
        }
        stick = Vector3.zero;
        // Let the pilot bank into two real turns and roll out without resetting the aircraft.
        var cruise = v.FindPartModulesImplementing<ModuleEngines>().Where(e=>handling=="orbiter" ?
            e.engineID=="AirBreathing" : e.part.partInfo.name=="famCarrierTurbofan").ToArray();
        foreach (var engine in cruise) engine.Activate();
        float firstTurn=0;
        foreach (float bank in new[] { 25f,-25f,0f })
        {
            double start=Planetarium.GetUniversalTime();
            float initial=(float)Heading(v);
            float headingChange=0;
            do
            {
                Check(v, 500);
                var course=Vector3d.Exclude(Up(v),v.srf_velocity).normalized;
                throttle=Mathf.Clamp01(.20f+(155-(float)v.srfSpeed)*.015f);
                PitchTo(v, Mathf.Clamp(7+(1200-(float)v.altitude)*.024f,2,17),course,bank);
                yield return new WaitForFixedUpdate();
                headingChange=Mathf.DeltaAngle(initial,(float)Heading(v));
                Need(Planetarium.GetUniversalTime()-start<45 && v.radarAltitude>250,
                     "Unable to establish and recover the commanded bank");
            } while (Math.Abs(Bank(v)+bank)>4 || (bank!=0 && Math.Abs(headingChange)<10) ||
                     (bank==0 && Math.Abs(BodyRates(v).y)>4));
            if (bank>0) firstTurn=headingChange;
            if (bank<0) Need(firstTurn*headingChange<0,"Opposite banks must turn the aircraft in opposite directions");
            Debug.Log(Tag+$"TURN {handling} bank {Bank(v):F1} deg, heading change {headingChange:F1} deg, " +
                          $"speed {v.srfSpeed:F1} m/s, elapsed {Planetarium.GetUniversalTime()-start:F1}s");
        }
        stick=Vector3.zero;
        if (handling=="carrier")
        {
            var approach=PlaceApproach(v);
            while (approach.MoveNext()) yield return approach.Current;
            var landing=Land(v,true);
            while (landing.MoveNext()) yield return landing.Current;
        }
    }

    IEnumerator OrbitalHandling(Vessel v)
    {
        Need(v.altitude > 70000 && !v.packed && v.GetCrewCount() == 2, "An unpacked crewed orbiter in vacuum is required");
        v.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
        v.Autopilot.Disable();
        throttle = FlightInputHandler.state.mainThrottle = 0;
        foreach (var engaged in new[] { false, true })
        {
            v.ActionGroups.SetGroup(KSPActionGroup.RCS, engaged);
            foreach (var axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
            {
                stick = Vector3.zero;
                yield return new WaitForSeconds(.5f);
                ZeroRates(v);
                var from = v.ReferenceTransform.rotation;
                stick = axis;
                double start = Planetarium.GetUniversalTime();
                while (Quaternion.Angle(from, v.ReferenceTransform.rotation) < 45)
                {
                    Need(Planetarium.GetUniversalTime() - start < 40, "Orbiter cannot slew on " + axis);
                    yield return new WaitForFixedUpdate();
                }
                double accelerating = Planetarium.GetUniversalTime() - start;
                stick = -axis;
                while (Vector3.Dot(axis, BodyRates(v)) > .5f)
                {
                    Need(Planetarium.GetUniversalTime() - start < 75, "Orbiter cannot arrest its slew on " + axis);
                    yield return new WaitForFixedUpdate();
                }
                Debug.Log(Tag + $"SLEW RCS={engaged} axis {axis}: 45 deg in {accelerating:F2}s, stopped after " +
                          $"{Planetarium.GetUniversalTime()-start:F2}s at {Quaternion.Angle(from,v.ReferenceTransform.rotation):F1} deg");
            }
        }
        stick = Vector3.zero;
        // Integrate the forces KSP actually applies at each outlet for one second of physics.
        // Orbital gravity would dominate the same interval measured from raw world velocity.
        v.ActionGroups.SetGroup(KSPActionGroup.RCS,true);
        var system=v.rootPart.FindModuleImplementing<ModuleRCS>();
        var tank=v.rootPart.Resources.Get("MonoPropellant");
        var directions=new System.Collections.Generic.List<Vector3>();
        foreach (var axis in new[] { Vector3.right,Vector3.up,Vector3.forward })
        {
            var impulses=new Vector3[2];
            var propellant=new double[2];
            for (int i=0;i<2;i++)
            {
                ZeroRates(v);
                float sign=i==0 ? 1 : -1;
                FlightInputCallback translate=input=>{ input.X=sign*axis.x;input.Y=sign*axis.y;input.Z=sign*axis.z; };
                double previous=tank.amount;
                v.OnFlyByWire+=translate;
                int ticks=Mathf.RoundToInt(1f/Time.fixedDeltaTime);
                for (int tick=0;tick<ticks;tick++)
                {
                    yield return new WaitForFixedUpdate();
                    for (int j=0;j<system.thrusterTransforms.Count;j++)
                    {
                        var outlet=system.thrusterTransforms[j];
                        var exhaust=system.useZaxis ? outlet.forward : outlet.up;
                        impulses[i]-=v.ReferenceTransform.InverseTransformDirection(exhaust)*system.thrustForces[j]*Time.fixedDeltaTime;
                    }
                }
                v.OnFlyByWire-=translate;
                propellant[i]=previous-tank.amount;
                Need(propellant[i]>0,"The docking pulse drew no monopropellant");
                yield return new WaitForSeconds(.4f);
            }
            Debug.Log(Tag+$"TRANSLATE {axis}: {impulses[0].ToString("F2")} / {impulses[1].ToString("F2")} kN·s in 1 s; " +
                      $"monopropellant {propellant[0]:F3} / {propellant[1]:F3}");
            Need(impulses.All(d=>d.magnitude>1) && Vector3.Dot(impulses[0].normalized,impulses[1].normalized)<-.95f &&
                 directions.All(d=>Math.Abs(Vector3.Dot(d,impulses[0].normalized))<.10f),
                 "Opposite docking keys must produce opposite translations on "+axis);
            directions.Add(impulses[0].normalized);
        }
    }
}
