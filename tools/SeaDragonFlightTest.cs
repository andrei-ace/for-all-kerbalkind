// Disposable KSP fixture. All powered phases use the stock stage button, throttle, and pilot inputs.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using KSP.UI.Screens;
using ModuleWheels;
using UnityEngine;

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public sealed class SeaDragonFlightTest : MonoBehaviour
{
    const string Tag = "[Sea Dragon] ";
    string Scenario { get { return rescue ? "FAM S2.5 Jamestown Blackout" : "FAM S2.1 Sea Dragon"; } }
    string Folder { get { return "scenarios/" + Scenario; } }
    string LanderMotor { get { return rescue ? "famLSAMDriveMotor" : Deck; } }
    string LanderTank { get { return rescue ? "famLSAMDriveTank" : Deck; } }
    const string Booster = "famSeaFirstMotor", Upper = "famSeaUpperMotor", Deck = "famAnnexDeck";
    const double Parking = 84000;
    static readonly WaitForFixedUpdate Tick = new WaitForFixedUpdate();
    Vessel ship;
    bool fullMission, rescue, resumedApproach, resumedLanding;
    float throttle;
    Vector3 stick;

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void Log(string message) { Debug.Log(Tag + message); }
    static double Now { get { return Planetarium.GetUniversalTime(); } }

    IEnumerator Start()
    {
        var phase = Environment.GetEnvironmentVariable("FAM_SEA_DRAGON_TEST");
        if (string.IsNullOrEmpty(phase)) yield break;
        fullMission = phase == "both";
        rescue = phase.StartsWith("rescue",StringComparison.Ordinal);
        resumedApproach = phase == "rescue-final";
        resumedLanding = phase.EndsWith("-sensor",StringComparison.Ordinal) || phase=="rescue-walk";
        DontDestroyOnLoad(gameObject);
        Application.runInBackground = true;
        var actions = new Stack<IEnumerator>();
        actions.Push(Fly(phase));
        while (actions.Count != 0)
        {
            object next;
            try
            {
                if (!actions.Peek().MoveNext()) { actions.Pop(); continue; }
                next = actions.Peek().Current;
                if (next is IEnumerator) { actions.Push((IEnumerator)next); continue; }
            }
            catch (Exception e)
            {
                Debug.LogError(Tag + "FAIL " + phase + " " + e);
                Application.Quit(1);
                yield break;
            }
            yield return next;
        }
        Log("PASS " + phase);
        Application.Quit();
    }

    Part PartNamed(string name) { return ship.parts.Single(p => p.partInfo.name == name); }
    ModuleEngines Engine(string name) { return PartNamed(name).FindModuleImplementing<ModuleEngines>(); }
    ModuleWheelBase[] Struts()
    {
        return ship.parts.Where(p => p.partInfo.name == "miniLandingLeg")
            .Select(p => p.FindModuleImplementing<ModuleWheelBase>()).ToArray();
    }
    bool LanderIntact()
    {
        return ship.rootPart.partInfo.name == (rescue ? "famLSAMRescueCab" : "famAnnex") &&
            ship.parts.Any(p => p.partInfo.name == LanderMotor) && ship.parts.Any(p => p.partInfo.name == "famLandingRadar") &&
            Struts().Length == 4 && !ship.parts.Any(p => p.partInfo.name == "famSeaCradle");
    }
    Vector3d Up { get { return (ship.GetWorldPos3D() - ship.mainBody.position).normalized; } }

    void Pilot(FlightCtrlState input)
    {
        input.mainThrottle = throttle;
        input.pitch = stick.x;
        input.roll = stick.y;
        input.yaw = stick.z;
    }

    void Throttle(double fraction) { throttle = FlightInputHandler.state.mainThrottle = Mathf.Clamp01((float)fraction); }

    void Steer(Vector3d target, bool coast = false)
    {
        if (target.sqrMagnitude < 0.0001) { stick = Vector3.zero; return; }
        var reference = ship.ReferenceTransform;
        var axis = Vector3.Cross(reference.up, (Vector3)target.normalized);
        float angle = Vector3.Angle(reference.up, (Vector3)target) * Mathf.Deg2Rad;
        float desired = Mathf.Min(.5f, .9f * angle);
        if (coast)
        {
            // A coasting upper stage has only the payload's reaction wheel. Cap angular speed
            // at what the wheel can arrest over the angle remaining, using the vessel's loaded inertia.
            double inertia = Math.Max(1, Math.Max(ship.MOI.x,ship.MOI.z));
            double torque = ship.FindPartModulesImplementing<ModuleReactionWheel>().Sum(w => w.PitchTorque);
            desired = (float)Math.Min(.12,.72*Math.Sqrt(2*torque*angle/inertia));
        }
        var rate = axis.normalized * desired;
        var error = reference.InverseTransformDirection(rate - ship.rootPart.rb.angularVelocity);
        stick = Vector3.ClampMagnitude((coast ? -55f : -4f) * error, 1);
    }

    int Checkpoint(string name)
    {
        var before = string.Join(", ",HighLogic.CurrentGame.scenarios.Select(m => m.moduleName));
        var game = HighLogic.CurrentGame.Updated(GameScenes.FLIGHT);
        Log("Saving modules " + before + " → " + string.Join(", ",game.scenarios.Select(m => m.moduleName)));
        game.startScene = GameScenes.FLIGHT;
        GamePersistence.SaveGame(game, name, Folder, SaveMode.OVERWRITE);
        var saved = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath,"saves",Folder,name+".sfs")).GetNode("GAME");
        var checklist = saved.GetNodes("SCENARIO").FirstOrDefault(m => m.GetValue("name") == "FAMScenarioObjectives");
        Check(checklist != null && checklist.GetValue("mission") == (rescue ? "jamestown-rescue" : "sea-dragon"),
              "The stock save lost the active mission checklist.");
        int completed = int.Parse(checklist.GetValue("completed"));
        if (resumedLanding)
            Check(completed >= (rescue ? 1 : 4), "The landed scenario lost its completed flight objectives on resume.");
        if (fullMission)
        {
            int required = name == "annex-touchdown" ? 4 : name == "sea-dragon-polar-capture" ? 2 : 1;
            Check(completed >= required,$"Stock save {name} has only {completed}/4 objectives, expected {required}.");
        }
        Log("Checklist step " + completed);
        Log("Saved " + name + ".sfs");
        return completed;
    }

    IEnumerator Stage(int expected)
    {
        double deadline = Now + 8;
        while (!StageManager.CanSeparate && Now < deadline) yield return Tick;
        Check(StageManager.CanSeparate && StageManager.CurrentStage == expected,
              $"Expected stage {expected}, have {StageManager.CurrentStage}, ready {StageManager.CanSeparate}");
        StageManager.ActivateNextStage();
        yield return Tick;
    }

    IEnumerator Fly(string phase)
    {
        while (HighLogic.LoadedScene != GameScenes.MAINMENU || FindObjectOfType<MainMenu>() == null) yield return null;
        // MainMenu's own deferred scenario registration must finish before the user can select a scenario.
        yield return new WaitForSecondsRealtime(4);
        Log("Main menu modules " + string.Join(", ",ScenarioRunner.GetUpdatedProtoModules().Select(m => m.moduleName)));
        var path = Path.Combine(KSPUtil.ApplicationRootPath, "saves", "scenarios", Scenario + ".sfs");
        var menu = FindObjectOfType<MainMenu>();
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var open = typeof(MainMenu).GetMethod("OnScenarioLoadPipelineFinished",flags);
        var saveType = open.GetParameters()[1].ParameterType;
        var selection = Activator.CreateInstance(saveType,true);
        saveType.GetField("name",flags).SetValue(selection,Scenario);
        saveType.GetField("savePath",flags).SetValue(selection,Folder);
        var progress = Path.Combine(KSPUtil.ApplicationRootPath,"saves",Folder);
        Check(!Directory.Exists(progress),"The offshore check requires a fresh clone without scenario progress.");
        saveType.GetField("resumeFolderFullPath",flags).SetValue(selection,progress);
        // Use the actual Scenarios menu's post-upgrade loader, including the game-state post-load event.
        open.Invoke(menu,new object[] {ConfigNode.Load(path),selection});
        Log("Menu scenario modules: " + string.Join(", ",HighLogic.CurrentGame.scenarios.Select(m => m.moduleName)));
        while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel == null ||
               FlightGlobals.ActiveVessel.packed || !rescue && !resumedLanding && StageManager.CurrentStage <= 0) yield return null;
        Log("Flight scenario modules: " + string.Join(", ",FindObjectsOfType<ScenarioModule>().Select(m => m.GetType().Name)));
        ship = FlightGlobals.ActiveVessel;
        ship.OnFlyByWire += Pilot;
        ship.Autopilot.Disable();
        ship.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
        Throttle(0);
        if (resumedLanding)
        {
            yield return new WaitForSeconds(3);
            Check(LanderIntact() && ship.Landed && Struts().All(w => w.isGrounded),
                  "The saved vehicle did not resume on all four stock struts.");
            Checkpoint("landed-resume");
            ship.OnFlyByWire -= Pilot;
            if (phase=="rescue-walk")
            {
                var shelter=FlightGlobals.VesselsLoaded.Single(v=>v.parts.Any(p=>p.partInfo.name=="famAnnex"));
                yield return FinishRescue(shelter);
            }
            else yield return CheckRadarHardware();
            yield break;
        }
        if (rescue)
        {
            var annex = FlightGlobals.Vessels.Single(v => v.protoVessel.protoPartSnapshots.Any(p => p.partName == "famAnnex"));
            var mun = ship.mainBody;
            double closest = double.PositiveInfinity, time = 0;
            for (int t=0; t<=230; t++)
            {
                var point = ship.orbit.getPositionAtUT(Now + t);
                double lon = mun.GetLongitude(point) - 360*t/mun.rotationPeriod;
                double range = Vector3d.Distance(mun.GetWorldSurfacePosition(annex.latitude,annex.longitude,0),
                    mun.GetWorldSurfacePosition(mun.GetLatitude(point),lon,0));
                if (range < closest) { closest=range; time=t; }
            }
            Log($"LSAM START {ship.latitude:F5}, {ship.longitude:F5}, UT {Now:F2}, ASL {ship.altitude:F0}, " +
                $"unpowered closest track {closest:F1} m in {time:F0} seconds; crew {ship.GetCrewCount()}.");
            Check(ship.GetCrewCount() == 2 && (resumedApproach || closest < 1500) && LanderIntact(),
                  "Check the rescue orbit and flight hardware.");
            yield return Touchdown(annex,annex.latitude,annex.longitude,annex.altitude,phase == "rescue-terminal");
            ship.OnFlyByWire -= Pilot;
            if (phase=="rescue") yield return FinishRescue(annex);
            else yield return CheckRadarHardware();
            yield break;
        }
        // Wait for actual water contact; the stored SPLASHED flag alone is insufficient.
        double deadline = Now + 8;
        while (!ship.Splashed && Now < deadline) yield return Tick;
        Log($"OFFSHORE {ship.latitude:F4},{ship.longitude:F4}, altitude {ship.altitude:F1}, " +
            $"bottom terrain {ship.terrainAltitude:F0}, pitch from vertical {Vector3.Angle(ship.ReferenceTransform.up, (Vector3)Up):F1}, " +
            $"state {ship.situation}, {ship.parts.Count} parts, stage {StageManager.CurrentStage}, {ship.GetTotalMass():F2} t");
        Check(ship.Splashed && ship.mainBody.bodyName == "Kerbin" && Math.Abs(ship.longitude + 72) < .1 &&
              ship.IsControllable && ship.rootPart.partInfo.name == "famAnnex" && StageManager.CurrentStage == 4,
              "Expected the controllable, intact Sea Dragon floating off the KSC.");
        if (phase != "arrival" && phase != "terminal")
        {
            double minimum = ship.altitude, maximum = ship.altitude, tilt = 0, holdStart = Now;
            const double holdTime = 30;
            while (Now - holdStart < holdTime)
            {
                minimum = Math.Min(minimum, ship.altitude);
                maximum = Math.Max(maximum, ship.altitude);
                tilt = Math.Max(tilt, Vector3.Angle(ship.ReferenceTransform.up, (Vector3)Up));
                yield return Tick;
            }
            Log($"FLOAT {holdTime:F0} seconds, altitude {minimum:F2}..{maximum:F2} m, maximum inclination {tilt:F2}°, " +
                $"final {ship.situation}, drift {ship.srfSpeed:F2} m/s");
            Check(ship.Splashed && tilt < 10 && Struts().Length == 4 &&
                  Struts().All(m => m.part.FindModuleImplementing<ModuleWheelDeployment>().Position < .01f),
                  "Sea Dragon failed its stationary offshore hold or its struts were not stowed.");
        }
        if (phase == "offshore")
        {
            Checkpoint("sea-dragon-offshore");
            ship.OnFlyByWire -= Pilot;
            yield break;
        }
        if (phase == "ascent" || phase == "both") yield return Ascent();
        if (phase == "both") yield return DepartKerbin();
        if (phase == "arrival" || phase == "terminal")
        {
            // Zero-throttle separation only prepares flight hardware for the controlled Mun arrival.
            yield return Stage(4);
            yield return Stage(3);
        }
        if (phase != "ascent") yield return Arrival(phase == "terminal");
        ship.OnFlyByWire -= Pilot;
    }

    IEnumerator Ascent()
    {
        double start = Now, nextLog = Now, handoff = -1, maxQ = 0, flex = 0;
        double annexFuel = PartNamed(Deck).GetResourceMass();
        var gimbal = Engine(Booster).part.FindModuleImplementing<ModuleGimbal>();
        Check(gimbal != null && gimbal.gimbalRange >= 3, "No usable sea-level thrust vector control");
        var visualGimbals = new Dictionary<string,Dictionary<Transform,Quaternion>>();
        var axisTravel = new Dictionary<string,double>{{Booster,0},{Upper,0}};
        var bellTravel = new Dictionary<string,double>{{Booster,0},{Upper,0}};
        foreach (var name in new[]{Booster,Upper})
        {
            var visual=PartNamed(name).FindModulesImplementing<ModuleGimbal>().Where(m=>m.gimbalTransformName!="famGimbal")
                .SelectMany(m=>m.gimbalTransforms).Distinct();
            visualGimbals[name]=visual.ToDictionary(t=>t,t=>t.localRotation);
            Check(visualGimbals[name].Count>0,"Missing the native Squad gimballed bell in "+name);
        }
        Throttle(1);
        yield return Stage(4);
        bool coast = false, burning = false;
        while (ship.orbit.PeA < 76000 || !coast)
        {
            Check(ship.state != Vessel.State.DEAD && Now - start < 800 &&
                  (Now - start < 15 || !ship.LandedOrSplashed), "Sea Dragon failed to climb into orbit.");
            Check(TimeWarp.CurrentRateIndex == 0, "Ascent physics must run at normal speed");
            var motor = Engine(handoff < 0 ? Booster : Upper);
            var activeMotor=motor.part.partInfo.name;
            axisTravel[activeMotor]=Math.Max(axisTravel[activeMotor],Vector3.Angle(motor.part.transform.up,-motor.thrustTransforms[0].forward));
            foreach (var visual in visualGimbals[activeMotor])
                bellTravel[activeMotor]=Math.Max(bellTravel[activeMotor],Quaternion.Angle(visual.Value,visual.Key.localRotation));
            // Stock can flame out with a fraction of a physics tick's propellant still present.
            // Use the combined tank reserve and the live engine state, as a pilot watching the stage would.
            if (handoff < 0 && (PartNamed("famSeaFirstTank").GetResourceMass()<.015 || throttle>.1f && motor.flameout))
            {
                Log($"HANDOFF t {Now-start:F1} s, {ship.altitude:F0} m, {ship.srfSpeed:F0} m/s, " +
                    $"first-stage reserve {PartNamed("famSeaFirstTank").GetResourceMass():F4} t, flameout {motor.flameout}.");
                yield return Stage(3);
                handoff = Now;
                continue;
            }
            var up = Up;
            var east = Vector3d.Cross(up, ship.mainBody.transform.up).normalized;
            float turn = Mathf.Clamp((float)(ship.srfSpeed - 55) * .072f, 0, 84);
            turn = Mathf.Lerp(turn, 90, Mathf.InverseLerp(29000, 52000, (float)ship.altitude));
            if (ship.altitude < 250) turn = 0;
            Vector3d target = up * Math.Cos(turn * Mathf.Deg2Rad) + east * Math.Sin(turn * Mathf.Deg2Rad);
            if (ship.srfSpeed > 80 && ship.altitude < 38000)
            {
                float lead = Mathf.Lerp(5, 35, Mathf.InverseLerp(20000, 38000, (float)ship.altitude));
                target = Vector3.RotateTowards((Vector3)ship.srf_velocity.normalized, (Vector3)target, lead * Mathf.Deg2Rad, 0);
            }
            if (ship.orbit.ApA >= Parking && ship.verticalSpeed > 0) coast = true;
            if (coast)
            {
                var horizontal = Vector3d.Exclude(up, ship.obt_velocity);
                target = horizontal.normalized;
                double deficit = Math.Sqrt(ship.mainBody.gravParameter / (ship.mainBody.Radius + Parking)) - horizontal.magnitude;
                double acceleration = motor.maxThrust / ship.GetTotalMass();
                if (ship.orbit.timeToAp < Math.Max(5, .52 * deficit / (.62 * acceleration) + 3) || ship.verticalSpeed < 0)
                    burning = true;
                if (!burning && ship.dynamicPressurekPa > .02) target = ship.srf_velocity.normalized;
                Throttle(burning ? Mathf.Clamp((float)(deficit / (1.4 * acceleration)), .04f, .72f) : 0);
            }
            Steer(target, coast && !burning);
            if (handoff>0)
            {
                // The upper stage normally lights within a fraction of a degree of horizontal.
                // A short, balanced stick input makes both the real bell and thrust vector observable.
                double sinceSeparation=Now-handoff;
                if (sinceSeparation>=.7 && sinceSeparation<1.9)
                    stick.x=sinceSeparation<1.3 ? .30f : -.30f;
            }
            maxQ = Math.Max(maxQ, ship.dynamicPressurekPa);
            flex = Math.Max(flex, Vector3.Angle(motor.part.transform.up, motor.part.parent.transform.up));
            if (handoff > 0 && Now - handoff > 3)
                Check(motor.EngineIgnited && !ship.parts.Any(p => p.partInfo.name == Booster),
                      "Upper stage handoff left the booster attached or its engine unlit");
            if (Now >= nextLog)
            {
                Log($"ASCENT t {Now-start:F0}, h {ship.altitude:F0}, v {ship.srfSpeed:F0}, " +
                    $"q {ship.dynamicPressurekPa:F2} kPa, steering error {Vector3.Angle(ship.ReferenceTransform.up,(Vector3)target):F1}, " +
                    $"Ap {ship.orbit.ApA:F0}, Pe {ship.orbit.PeA:F0}, throttle {throttle:F2}, thrust {motor.finalThrust:F1} kN");
                nextLog = Now + 12;
            }
            yield return Tick;
        }
        Throttle(0);
        Check(handoff > 0 && maxQ > 3 && ship.orbit.ApA < 120000, "Check the orbit, pressure and stage separation.");
        double remaining = VacuumDeltaV(Upper, PartNamed("famSeaUpperTank"));
        Check(Math.Abs(annexFuel - PartNamed(Deck).GetResourceMass()) < .001, "The launcher drew from the annex deck.");
        Log($"PARKING {ship.orbit.PeA:F0} x {ship.orbit.ApA:F0} m; {remaining:F0} m/s retained upper-stage dV, " +
            $"{annexFuel:F3} t annex propellant, peak q {maxQ:F1} kPa, maximum tank-engine joint flex {flex:F2} degrees.");
        foreach (var name in new[]{Booster,Upper})
        {
            Log($"GIMBAL {name} flight thrust axis {axisTravel[name]:F2}°, Squad bell travel {bellTravel[name]:F2}°.");
            Check(axisTravel[name]>.1 && bellTravel[name]>.1,"Stock thrust axis or visible engine failed to gimbal in "+name);
        }
        Check(remaining >= 860 + 310 + 400, "Insufficient measured parking-orbit reserve for direct polar delivery.");
        Checkpoint("sea-dragon-parking");
    }

    double VacuumDeltaV(string motor, Part tank)
    {
        double wet = ship.GetTotalMass();
        return Engine(motor).atmosphereCurve.Evaluate(0) * 9.80665 * Math.Log(wet / (wet - tank.GetResourceMass()));
    }

    IEnumerator DepartKerbin()
    {
        // The coast to the Mun is the controlled interval; the transfer injection itself uses the parked stock vessel.
        var tank = PartNamed("famSeaUpperTank");
        double before = VacuumDeltaV(Upper,tank), start = Now;
        while (before-VacuumDeltaV(Upper,tank) < 860)
        {
            Check(Now-start < 180 && ship.state != Vessel.State.DEAD, "Kerbin departure burn failed.");
            Steer(ship.obt_velocity.normalized);
            double angle = Vector3.Angle(ship.ReferenceTransform.up,(Vector3)ship.obt_velocity);
            double toGo = 860 - (before-VacuumDeltaV(Upper,tank));
            Throttle(angle > 6 ? 0 : Math.Min(.9,Math.Max(.025,toGo*ship.GetTotalMass()/Engine(Upper).maxThrust)));
            yield return Tick;
        }
        Throttle(0);
        Check(ship.orbit.ApA > 8500000, "The transfer injection did not reach Mun-transfer altitude.");
        Log($"KERBIN DEPARTURE {before-VacuumDeltaV(Upper,tank):F0} m/s expended, apoapsis {ship.orbit.ApA:F0} m, " +
            $"remaining upper-stage dV {VacuumDeltaV(Upper,tank):F0} m/s");
        Checkpoint("sea-dragon-outbound");
    }

    IEnumerator Arrival(bool terminalFixture)
    {
        // This is a controlled arrival with the delivered upper stage. The interbody coast is omitted.
        var mun = FlightGlobals.Bodies.Single(b => b.bodyName == "Mun");
        var habitat = FlightGlobals.Vessels.First(v => v.protoVessel != null &&
            v.protoVessel.protoPartSnapshots.Any(p => p.partName == "famJamestown") && v.mainBody == mun);
        double targetLat = habitat.latitude - .0100, targetLon = habitat.longitude + .0081;
        double ground = mun.pqsController.GetSurfaceHeight(mun.GetRelSurfaceNVector(targetLat,targetLon)) - mun.Radius;
        var position = mun.GetWorldSurfacePosition(targetLat + 10, targetLon, ground + 13500) - mun.position;
        var south = -Vector3d.Exclude(position.normalized, mun.transform.up).normalized;
        double circularSpeed = Math.Sqrt(mun.gravParameter / position.magnitude);
        var orbit = new Orbit();
        orbit.UpdateFromStateVectors(position.xzy, (south * (circularSpeed + 285)).xzy, mun, Now);
        FlightGlobals.fetch.SetShipOrbit(mun.flightGlobalsIndex, orbit.eccentricity, orbit.semiMajorAxis,
            orbit.inclination, orbit.LAN, orbit.meanAnomalyAtEpoch, orbit.argumentOfPeriapsis, orbit.epoch);
        yield return new WaitForSeconds(3);
        Check(ship.mainBody == mun && Math.Abs(ship.orbit.inclination-90) < 1, "Polar-arrival fixture failed");
        // Align the reference vehicle once at fixture entry. Every subsequent pitch and burn uses stock controls.
        Orient(-ship.obt_velocity);
        Log($"FIXTURE direct polar approach: {ship.altitude:F0} m ASL, {ship.srfSpeed:F0} m/s, " +
            $"inclination {ship.orbit.inclination:F2}, periapsis {ship.orbit.PeA:F0} m");
        Checkpoint("sea-dragon-controlled-arrival");
        double start = Now;
        while (ship.obt_speed > circularSpeed + 2)
        {
            var motor = Engine(Upper);
            Check(Now - start < 50 && motor.EngineIgnited && ship.state != Vessel.State.DEAD, "Polar capture failed.");
            Steer(-ship.obt_velocity);
            Throttle(Math.Min(.9, Math.Max(.025, (ship.obt_speed - circularSpeed) * ship.GetTotalMass() / motor.maxThrust)));
            yield return Tick;
        }
        Throttle(0);
        Check(ship.orbit.eccentricity < .15 && ship.orbit.PeA > ground, "Capture did not close a safe Mun orbit");
        Log($"POLAR CAPTURE {ship.orbit.PeA:F0} x {ship.orbit.ApA:F0} m; {VacuumDeltaV(Upper,PartNamed("famSeaUpperTank")):F0} m/s " +
            "upper-stage dV remaining at the end of this arrival fixture");
        Checkpoint("sea-dragon-polar-capture");
        var fairing = PartNamed("famSeaCradle");
        yield return Stage(2);
        yield return new WaitForSeconds(2);
        Check(fairing.vessel != ship && LanderIntact() && !ship.rootPart.ShieldedFromAirstream,
              "Annex or fairing failed to separate from the carrier.");
        yield return Stage(1);
        Check(Engine(Deck).EngineIgnited && Engine(Deck).thrustTransforms.Count == 4 && ship.IsControllable,
              "Annex requires all four thrust transforms and independent flight control.");
        yield return Touchdown(habitat, targetLat, targetLon, ground, terminalFixture);
        yield return CheckRadarHardware();
    }

    void Orient(Vector3d target)
    {
        var root = ship.rootPart;
        var turn = Quaternion.FromToRotation(ship.ReferenceTransform.up, (Vector3)target.normalized);
        ship.SetRotation(turn * root.transform.rotation * Quaternion.Inverse(root.orgRot));
        foreach (var part in ship.parts) if (part.rb != null) part.rb.angularVelocity = Vector3.zero;
    }

    IEnumerator Touchdown(Vessel habitat, double lat, double lon, double ground, bool terminalFixture)
    {
        var mun = ship.mainBody;
        Check(Struts().Length==4 && (resumedApproach || Struts().All(m=>m.part.FindModuleImplementing<ModuleWheelDeployment>().Position<.01f)),
              "The packaged flight should deliver the LT-05s retracted.");
        yield return Gear(true);
        if (terminalFixture)
        {
            yield return Gear(false);
            yield return Gear(true);
            Log("LT-05 GEAR all four stock struts deployed, retracted, and deployed again in flight.");
        }
        if (terminalFixture)
        {
            // Prepare a separate vertical terminal-approach checkpoint 1.2 km above the measured shelf.
            // From this point down, gravity, engine thrust, attitude, ground contact and settling are stock physics.
            var point = mun.GetWorldSurfacePosition(lat, lon, ground + (rescue ? 180 : 1200));
            var radial = (point - mun.position).normalized;
            var local = new Orbit();
            local.UpdateFromStateVectors((point-mun.position).xzy, (mun.getRFrmVel(point) - 13*radial).xzy, mun, Now);
            FlightGlobals.fetch.SetShipOrbit(mun.flightGlobalsIndex, local.eccentricity, local.semiMajorAxis, local.inclination,
                local.LAN, local.meanAnomalyAtEpoch, local.argumentOfPeriapsis, local.epoch);
            yield return new WaitForSeconds(1);
            Orient(Up);
            yield return Tick;
            Log($"FIXTURE terminal approach at {ship.latitude:F4}, {ship.longitude:F4}, radar {ship.radarAltitude:F0} m");
            Checkpoint(rescue ? "lsam-controlled-approach" : "annex-controlled-approach");
        }
        double start = Now, nextLog = Now, lowestFuel = PartNamed(LanderTank).GetResourceMass(), contactSpeed = 0;
        bool thrust = false, savedFinal = false, savedRadar = false;
        int shot = 0;
        int[] shotHeights = {650, 235, 205, 160, 120};
        // Open and read the same instrument as the player. Only the fixture's pilot writes flight inputs.
        var radar = FindObjectsOfType<MonoBehaviour>().Single(m => m.GetType().FullName == "FAMSeasons.MunLandingGuidance");
        var model = radar.GetType();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var head = PartNamed("famLandingRadar");
        var instrument = head.Modules.Cast<PartModule>().Single(m => m.moduleName == "FAMLandingRadar");
        var showRadar = instrument.Events["OpenRadar"];
        Check(showRadar != null && showRadar.guiActive, "The LR-2 is missing its in-flight part menu.");
        showRadar.Invoke();
        Check((Vessel)model.GetField("target",flags).GetValue(radar) == habitat, "The radar did not acquire Jamestown.");
        lat = (double)model.GetField("latitude",flags).GetValue(radar);
        lon = (double)model.GetField("longitude",flags).GetValue(radar);
        ground = mun.pqsController.GetSurfaceHeight(mun.GetRelSurfaceNVector(lat,lon)) - mun.Radius;
        double standOff = Vector3d.Distance(mun.GetWorldSurfacePosition(habitat.latitude,habitat.longitude,0),
                                             mun.GetWorldSurfacePosition(lat,lon,0));
        Check(standOff >= 49 && standOff <= 102, $"Unexpected radar aim point {standOff:F1} m from the installation");
        Log($"MANUAL APPROACH radar target {habitat.vesselName}, aim {lat:F5}, {lon:F5}, stand-off {standOff:F1} m");
        bool surveyed = false;
        while (!ship.Landed)
        {
            Check(Now - start < 550 && ship.state != Vessel.State.DEAD && LanderIntact(), "The powered lander lost hardware.");
            var up = Up;
            var fixLat=(double)model.GetField("latitude",flags).GetValue(radar);
            var fixLon=(double)model.GetField("longitude",flags).GetValue(radar);
            if (Math.Abs(fixLat-lat)+Math.Abs(fixLon-lon) > .00001)
            {
                lat=fixLat; lon=fixLon;
                ground=mun.pqsController.GetSurfaceHeight(mun.GetRelSurfaceNVector(lat,lon))-mun.Radius;
                standOff=Vector3d.Distance(mun.GetWorldSurfacePosition(habitat.latitude,habitat.longitude,0),
                                            mun.GetWorldSurfacePosition(lat,lon,0));
                Log($"RADAR REFINEMENT aim {lat:F5}, {lon:F5}, {standOff:F1} m from {habitat.vesselName}.");
            }
            double height = Math.Max(0, ship.radarAltitude - (rescue ? 3.16 : 2.05));
            if (!surveyed && height<680)
            {
                surveyed=true;
                object[] footprintArgs={0d};
                var support=model.GetMethod("Footprint",flags).Invoke(radar,footprintArgs);
                var grade=model.GetMethod("SiteSlope",flags);
                var pq=(double)grade.Invoke(radar,new object[]{lat,lon,support,false});
                var slope=(double)grade.Invoke(radar,new object[]{lat,lon,support,true});
                var old=(double)grade.Invoke(radar,new object[]{-76.99387,11.18878,support,true});
                Log($"LANDING SITE stock collision/PQS slope {slope:F2}°/{pq:F2}°, old rescue point {old:F2}°, " +
                    $"footprint radius {footprintArgs[0]:F2} m, area surveyed {lat:F5}, {lon:F5}.");
            }
            var horizontal = Vector3d.Exclude(up, ship.srf_velocity);
            var miss = Vector3d.Exclude(up, mun.GetWorldSurfacePosition(lat,lon,ground) - ship.GetWorldPos3D());
            double gravity = mun.gravParameter / Math.Pow(mun.Radius + ship.altitude, 2);
            double available = Engine(LanderMotor).maxThrust / ship.GetTotalMass();
            double desiredV = -Math.Min(60, Math.Sqrt(.55*.55 + 1.4*height));
            if (miss.magnitude > 1800 && height < 2200) desiredV = Math.Max(-8,desiredV);
            if (height<50 && (miss.magnitude>3 || horizontal.magnitude>1.5)) desiredV=Math.Max(-.4,desiredV);
            if (height < 5) desiredV = -.65;
            double verticalForce = Math.Max(.1,gravity - horizontal.sqrMagnitude/(mun.Radius + ship.altitude) +
                (desiredV-ship.verticalSpeed)*.85 + (desiredV > -59.9 && height > 5 ? .7 : 0));
            verticalForce = Math.Min(available,verticalForce);
            double speed = Math.Min(550,Math.Min(.22*miss.magnitude,Math.Sqrt(2*(rescue ? 4.8 : 5.5)*miss.magnitude)));
            var desiredHorizontal = miss.normalized*speed;
            var lateral = Vector3.ClampMagnitude((Vector3)((desiredHorizontal-horizontal)*.8),
                (float)Math.Sqrt(Math.Max(0,available*available-verticalForce*verticalForce)));
            var acceleration = up*verticalForce+(Vector3d)lateral;
            Steer(acceleration.normalized);
            double alignment = Vector3.Dot(ship.ReferenceTransform.up,(Vector3)acceleration.normalized);
            Throttle(acceleration.magnitude / available * Math.Max(0,alignment));
            thrust |= Engine(LanderMotor).finalThrust > 1;
            if (height < 4) contactSpeed = ship.srfSpeed;
            if (!savedFinal && height < 1400)
            {
                savedFinal = true;
                Checkpoint(rescue ? "lsam-manual-final" : "annex-manual-final");
            }
            if (rescue && !savedRadar && ship.radarAltitude<=210 && ship.radarAltitude>185)
            {
                savedRadar=true;
                Checkpoint("lsam-radar-final");
                Log($"FILM CHECKPOINT LR-2 {ship.radarAltitude:F1} m AGL, vertical {ship.verticalSpeed:F2} m/s.");
            }
            if (shot < shotHeights.Length && height < 1100 && !Application.isBatchMode)
            {
                var camera = FlightCamera.fetch;
                var away = Vector3d.Exclude(up,ship.CoM-habitat.CoM).normalized;
                var view = (up*.97 + Vector3d.Cross(up,away).normalized*.20-away*.07).normalized;
                camera.SetDistanceImmediate(18);
                camera.SetCamCoordsFromPosition((Vector3)(ship.CoM + view*18));
                if (height < shotHeights[shot])
                {
                    var file = (rescue ? "lsam" : "annex") + "-radar-" + shotHeights[shot++] + ".png";
                    ScreenCapture.CaptureScreenshot(Path.Combine(KSPUtil.ApplicationRootPath,"saves",Folder,file));
                }
            }
            if (Now >= nextLog)
            {
                Log($"DESCENT radar {ship.radarAltitude:F1}, vertical {ship.verticalSpeed:F2}, horizontal {horizontal.magnitude:F2}, " +
                    $"target miss {miss.magnitude:F1} m, fuel {PartNamed(LanderTank).GetResourceMass():F3} t");
                nextLog = Now + 10;
            }
            yield return Tick;
        }
        Throttle(0);
        stick = Vector3.zero;
        double touched = Now, stable = 0, last = Now;
        double nextSupport = Now;
        Log($"CONTACT speed {contactSpeed:F2}, tilt {Vector3.Angle(ship.ReferenceTransform.up,(Vector3)Up):F2}°, parts {ship.parts.Count}");
        while (stable < 30)
        {
            Check(Now-touched < 90 && ship.state != Vessel.State.DEAD && LanderIntact(),
                  $"Annex did not settle: {ship.situation}, {ship.srfSpeed:F2} m/s, " +
                  $"{Vector3.Angle(ship.ReferenceTransform.up,(Vector3)Up):F2}° from vertical.");
            bool resting = ship.Landed && ship.srfSpeed < .5 && Vector3.Angle(ship.ReferenceTransform.up, (Vector3)Up) < 15;
            if (Now >= nextSupport)
            {
                var up = Up;
                string supports = string.Join(" / ", Struts().Select(m =>
                    $"{m.part.flightID}:{m.isGrounded}:{m.part.FindModuleImplementing<ModuleWheelSuspension>().suspCompression:F2}:" +
                    $"{Clearance(m.Wheel.WheelCenter,up):F2}"));
                Log($"SETTLE {Now-touched:F1}s, {ship.situation}, {ship.srfSpeed:F2}m/s, " +
                    $"tilt {Vector3.Angle(ship.ReferenceTransform.up,(Vector3)up):F2}°, " +
                    $"root ground {Clearance(ship.rootPart.transform.position,up):F2}m, legs id:grounded:compression:hub clearance {supports}");
                nextSupport = Now + (Now-touched < 8 ? .5 : 5);
            }
            stable = resting ? stable + Now-last : 0;
            last = Now;
            yield return Tick;
        }
        var destination = mun.GetWorldSurfacePosition(habitat.latitude,habitat.longitude,ship.altitude);
        var struts = Struts();
        int contacts = struts.Count(m => m.isGrounded);
        var upLocal = Up;
        var clearance = Engine(LanderMotor).thrustTransforms.Select(t => Clearance(t.position,upLocal)).ToArray();
        Log($"STOCK STRUTS {contacts}/4 grounded, suspension compression " +
            string.Join(", ", struts.Select(m => m.part.FindModuleImplementing<ModuleWheelSuspension>().suspCompression.ToString("F3"))) +
            "; nozzle-to-ground " + string.Join(", ", clearance.Select(m => m.ToString("F2"))) +
            $" m; landed root radar height {ship.radarAltitude:F3} m.");
        Check(contacts == 4 && clearance.All(c => c > .12), "Check all four stock feet and bell ground clearances.");
        double distance = Vector3d.Distance(destination,ship.GetWorldPos3D());
        double fuel = PartNamed(LanderTank).GetResourceMass();
        Check(thrust && fuel > 0 && fuel < lowestFuel && Math.Abs(distance-standOff) < 8 && contactSpeed < 3,
              $"Check powered descent, reserve, contact speed and distance: {distance:F1} m, {contactSpeed:F2} m/s.");
        Log($"TOUCHDOWN {ship.latitude:F5}, {ship.longitude:F5}; {distance:F1} m from {habitat.vesselName}, " +
            $"{contactSpeed:F2} m/s before contact, {fuel:F3} t propellant, 30 seconds continuously LANDED.");
        // The checklist samples at 0.2 s intervals, independently of the physics contact tick.
        yield return new WaitForSeconds(1);
        Checkpoint(rescue ? "lsam-touchdown" : "annex-touchdown");
    }

    IEnumerator FinishRescue(Vessel annex)
    {
        var cabin=PartNamed("famLSAMRescueCab");
        var shelter=annex.parts.Single(p=>p.partInfo.name=="famAnnex");
        var breaker=shelter.Modules["FAMAnnexPower"];
        var reset=breaker.Events["ResetBreaker"];
        var crew=cabin.protoModuleCrew.ToArray();
        Check(crew.Length==2 && (bool)breaker.Fields["tripped"].GetValue(breaker) &&
              reset.active && reset.guiActiveUnfocused && reset.externalToEVAOnly,
              "Expected the original two rescuers and an exterior-only tripped breaker");
        reset.Invoke();
        Check((bool)breaker.Fields["tripped"].GetValue(breaker),"The breaker reset from inside the ferry");
        for (int i=0;i<crew.Length;i++)
        {
            Action repair = null;
            if (i==0) repair=()=>{
                Check(Checkpoint("blackout-at-breaker")==1,"Landing must register before the EVA repair");
                reset.Invoke();
                Check((bool)breaker.Fields["repaired"].GetValue(breaker) && !(bool)breaker.Fields["tripped"].GetValue(breaker),
                      "The exterior breaker did not respond at the annex hatch");
            };
            yield return LanderBoardingTest.WalkBetween(cabin,shelter,crew[i],repair,Log);
            yield return new WaitForSeconds(1);
            int step=Checkpoint(i==0 ? "blackout-first-rescuer" : "blackout-completed");
            Check(step==2+i && shelter.protoModuleCrew.Contains(crew[i]),"The checklist did not credit the original crew boarding");
        }
        string[] names=crew.Select(member=>member.name).OrderBy(name=>name).ToArray();
        var game=GamePersistence.LoadGame("blackout-completed",Folder,true,false);
        Check(game!=null,"Could not reload the completed rescue");
        var annexId=annex.id;
        int index=game.flightState.protoVessels.FindIndex(v=>v.vesselID==annexId);
        Check(index>=0,"The completed save lost the original annex");
        var previous=FlightGlobals.ActiveVessel;
        FlightDriver.StartAndFocusVessel(game,index);
        float deadline=Time.realtimeSinceStartup+80;
        while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel?.id!=annexId ||
               ReferenceEquals(FlightGlobals.ActiveVessel,previous) || FlightGlobals.ActiveVessel.packed)
        {
            Check(Time.realtimeSinceStartup<deadline,"The completed rescue did not return to Flight");
            yield return null;
        }
        var resumed=FlightGlobals.ActiveVessel.parts.Single(p=>p.partInfo.name=="famAnnex");
        Check(resumed.protoModuleCrew.Select(member=>member.name).OrderBy(name=>name).SequenceEqual(names) &&
              Checkpoint("blackout-reloaded")==3,"Reload lost a rescued crew member or a completed objective");
        Log("Blackout 3/3: powered landing, exterior breaker, both ladder transfers, and completed save reload");
    }

    IEnumerator CheckRadarHardware()
    {
        var head=PartNamed("famLandingRadar");
        var showRadar=head.Modules.Cast<PartModule>().Single(m=>m.moduleName=="FAMLandingRadar").Events["OpenRadar"];
        var radar=FindObjectsOfType<MonoBehaviour>().Single(m=>m.GetType().FullName=="FAMSeasons.MunLandingGuidance");
        var model=radar.GetType();
        var flags=BindingFlags.NonPublic | BindingFlags.Instance;
        // Use the same landed ship to isolate the active instrument's electrical demand.
        var close = model.GetMethod("Close",flags);
        close.Invoke(radar,null);
        // Leave room for sunlight to recharge the same battery during both samples.
        // The intact landed save above retains the mission's actual fuel and charge.
        foreach (var part in ship.parts)
            if (part.Resources.Contains("ElectricCharge"))
                part.Resources.Get("ElectricCharge").amount *= .5;
        double startCharge = Charge(), since = Now;
        while (Now-since < 5) yield return Tick;
        double idleDraw = (startCharge-Charge())/(Now-since);
        showRadar.Invoke();
        Check((bool)model.GetField("expanded",flags).GetValue(radar), "The part menu failed to reopen the LR-2.");
        startCharge = Charge(); since = Now;
        while (Now-since < 5) yield return Tick;
        double radarDraw = (startCharge-Charge())/(Now-since) - idleDraw;
        Check(Math.Abs(radarDraw-.12) < .025, $"Expected 0.12 EC/s LR-2 draw, measured {radarDraw:F3}.");
        // Discard the sensor after the intact touchdown checkpoint to test part removal on this vessel.
        head.decouple(0);
        yield return new WaitForSeconds(3);
        Check(head.vessel != ship && !(bool)model.GetProperty("Eligible",flags).GetValue(radar,null) &&
              model.GetField("button",flags).GetValue(radar) == null, "Radar stayed available after removing its hardware.");
        Log($"LR-2 opened from the part menu, drew {radarDraw:F3} EC/s above idle; removing the head removed the toolbar.");
    }

    double Charge()
    {
        return ship.parts.Sum(p => p.Resources.Contains("ElectricCharge") ? p.Resources.Get("ElectricCharge").amount : 0);
    }

    IEnumerator Gear(bool extended)
    {
        ship.ActionGroups.SetGroup(KSPActionGroup.Gear,extended);
        double stop=Now+10;
        var struts=Struts().Select(m=>m.part.FindModuleImplementing<ModuleWheelDeployment>()).ToArray();
        while (struts.Any(m=>Math.Abs(m.Position-(extended ? 1 : 0))>.01f) && Now<stop) yield return Tick;
        Check(struts.Length==4 && struts.All(m=>Math.Abs(m.Position-(extended ? 1 : 0))<.011f),
              "The stock Gear group left one or more LT-05s short of their commanded stop.");
    }

    static float Clearance(Vector3 point, Vector3d up)
    {
        RaycastHit hit;
        return Physics.Raycast(point+(Vector3)up*3, -(Vector3)up,out hit,30,1<<15) ? hit.distance-3 : -100;
    }
}
