// Disposable KSP flight fixture. FlyByWire supplies the same axes and throttle as the pilot.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KSP.UI;
using KSP.UI.Screens;
using UnityEngine;

public sealed class PathfinderContactReporter : MonoBehaviour
{
    public Part part;
    public bool onCarrier;
    public static double releaseTime;
    public static double lastContact;
    public static bool airframesTouched;

    void OnCollisionEnter(Collision hit)
    {
        var other = hit.collider.GetComponentInParent<Part>();
        if (part == null || other == null || other.vessel == part.vessel || part.flightID > other.flightID) return;
        var otherContact = other.GetComponent<PathfinderContactReporter>();
        if (otherContact == null || onCarrier == otherContact.onCarrier) return;
        var contact = hit.contacts.FirstOrDefault();
        lastContact = Planetarium.GetUniversalTime();
        if (part.partInfo.name != "famCarrierPylon" && other.partInfo.name != "famCarrierPylon") airframesTouched = true;
        Debug.Log($"[Pathfinder test] CONTACT t={lastContact-releaseTime:F2} {part.partInfo.name}/{contact.thisCollider?.name} - " +
                  $"{other.partInfo.name}/{contact.otherCollider?.name}, {hit.relativeVelocity.magnitude:F2} m/s, " +
                  $"local point {part.transform.InverseTransformPoint(contact.point).ToString("F2")}");
    }
}

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public sealed partial class PathfinderFlightTest : MonoBehaviour
{
    const string Tag = "[Pathfinder test] ";
    const string SaveName = "FAM Pathfinder Flight";
    const double OrbitHeight = 85000;
    string output, phase, stopAfter;
    bool payloadDemo;
    StreamWriter telemetry;
    Vector3 stick;
    float throttle, wheelSteer;
    double started, nextLog;
    int partsExpected;
    Vector3d runwayStart;
    double runwayLat, runwayLon, runwayAltitude;

    static void Need(bool test, string error)
    {
        if (!test) throw new InvalidOperationException(error);
    }

    IEnumerator Start()
    {
        output = Environment.GetEnvironmentVariable("FAM_PATHFINDER_TEST");
        if (string.IsNullOrEmpty(output)) yield break;
        stopAfter = Environment.GetEnvironmentVariable("FAM_PATHFINDER_UNTIL") ?? "landing";
        payloadDemo = Environment.GetEnvironmentVariable("FAM_PATHFINDER_PAYLOAD") == "1";
        DontDestroyOnLoad(gameObject);
        Application.runInBackground = true;
        var flight = Fly();
        while (true)
        {
            object step;
            try
            {
                if (!flight.MoveNext()) break;
                step = flight.Current;
            }
            catch (Exception error)
            {
                Debug.LogError(Tag + error);
                if (telemetry != null) telemetry.Dispose();
                File.WriteAllText(Path.Combine(output, "failure.txt"), error.ToString());
                Application.Quit(1);
                yield break;
            }
            yield return step;
        }
        if (telemetry != null) telemetry.Dispose();
        string resumed = Environment.GetEnvironmentVariable("FAM_PATHFINDER_RESUME");
        string completed = escortMode=="sunlight" ? "sunlit Mun formation" :
                           resumed == "carrier-reference" || resumed == "steering-check" ? resumed :
                           resumed == "approach-fixture" || (resumed != null && resumed.StartsWith("pf-fixture-")) ?
                           "independent runway landing" : stopAfter;
        Debug.Log(Tag + "PASS " + (string.IsNullOrEmpty(handling) ? completed : "handling " + handling));
        Application.Quit();
    }

    static Part FindPart(Vessel v, string name) { return v.parts.Single(p => p.partInfo.name == name); }
    static Vector3d Up(Vessel v) { return (v.GetWorldPos3D() - v.mainBody.position).normalized; }
    static Vector3d East(Vessel v) { return Vector3d.Cross(Up(v), v.mainBody.transform.up).normalized; }
    static double Pitch(Vessel v) { return 90 - Vector3d.Angle(Up(v), v.ReferenceTransform.up); }
    static double Heading(Vessel v)
    {
        var east = East(v);
        var north = Vector3d.Cross(east, Up(v)).normalized;
        return (Math.Atan2(Vector3d.Dot(v.ReferenceTransform.up, east), Vector3d.Dot(v.ReferenceTransform.up, north)) * 180 / Math.PI + 360) % 360;
    }
    static double Bank(Vessel v) { return Vector3.SignedAngle(v.ReferenceTransform.forward, Vector3.ProjectOnPlane((Vector3)(-Up(v)), v.ReferenceTransform.up), v.ReferenceTransform.up); }
    static bool IsWheel(Part p, string wheel)
    {
        return p.partInfo.name==wheel || (wheel=="GearSmall" && (p.partInfo.name=="famCarrierNoseGear" || p.partInfo.name=="famCarrierMainGear")) || (wheel=="SmallGearBay" && p.partInfo.name=="famPathfinderGear");
    }

    static int Grounded(Vessel v, string wheel)
    {
        return v.parts.Where(p => IsWheel(p,wheel)).Count(p => p.FindModuleImplementing<ModuleWheelBase>().Wheel.IsGrounded);
    }

    static void VerifyLandingGear(Vessel v)
    {
        var wheels = v.FindPartModulesImplementing<ModuleWheelBase>().Where(w=>IsWheel(w.part,"SmallGearBay")).ToArray();
        Need(wheels.Length==3,"Pathfinder requires its three stock LY-10 wheels");
        int steeringWheels = 0;
        foreach (var wheel in wheels)
        {
            var steering = wheel.part.FindModuleImplementing<ModuleWheels.ModuleWheelSteering>();
            var brakes = wheel.part.FindModuleImplementing<ModuleWheels.ModuleWheelBrakes>();
            bool nose = steering.steeringEnabled;
            if (nose) steeringWheels++;
            Need(!wheel.autoFriction && Math.Abs(wheel.frictionMultiplier-(nose ? .35 : 1.5))<.01 &&
                 Math.Abs(brakes.brakeTweakable-(nose ? 0 : 75))<.1 &&
                 (!nose || Math.Abs(steering.angleTweakable-15)<.1),
                 "Stock steering, tire friction or brake settings differ from the runway-tested orbiter");
        }
        Need(steeringWheels==1,"Only the nose gear should steer");
    }

    static void VerifyOrbiterTireContact(Vessel v)
    {
        var up = (Vector3)Up(v);
        foreach (var wheel in v.FindPartModulesImplementing<ModuleWheelBase>().Where(w => IsWheel(w.part, "SmallGearBay")))
        {
            var tire = wheel.part.FindModelTransform("wheel")?.GetComponent<MeshFilter>();
            Need(tire != null && tire.sharedMesh != null && tire.sharedMesh.isReadable, "Pathfinder's tire mesh is unavailable");
            var tread = tire.sharedMesh.vertices.Select(tire.transform.TransformPoint)
                .OrderBy(point => Vector3.Dot(point, up)).First();
            var runway = Physics.RaycastAll(tread + 2 * up, -up, 4, ~0, QueryTriggerInteraction.Ignore)
                .FirstOrDefault(hit => hit.collider.name == "runway_collider");
            Need(runway.collider != null, "The KSC pavement must be under each Pathfinder tire");
            float gap = runway.distance - 2;
            Need(Math.Abs(gap) < .10f, $"Pathfinder tire tread at {wheel.part.orgPos} is {gap:F3} m from the pavement");
            Debug.Log(Tag + $"TIRE at {wheel.part.orgPos}: tread to pavement {gap:F3} m");
        }
    }

    static void InspectRunway(Vessel v)
    {
        const double latitude = -.0486, longitude = -74.61;
        var body = v.mainBody;
        foreach (var point in new[] { Vector2.zero, new Vector2(-1300,0), new Vector2(-1250,0),
            new Vector2(-1200,0), new Vector2(1200,0), new Vector2(1250,0), new Vector2(1300,0),
            new Vector2(0,-55),new Vector2(0,-45),new Vector2(0,45),new Vector2(0,55) })
        {
            double degrees = 180/(Math.PI*body.Radius);
            var origin = body.GetWorldSurfacePosition(latitude+point.y*degrees,longitude+point.x*degrees,145);
            var ray = ((Vector3)(body.position-origin)).normalized;
            var hits = Physics.RaycastAll((Vector3)origin,ray,115,~0,QueryTriggerInteraction.Ignore);
            foreach (var hit in hits.OrderBy(h=>h.distance))
            {
                if (hit.collider.GetComponentInParent<Part>()!=null) continue;
                var path = hit.collider.name;
                var parent = hit.collider.transform.parent;
                for (int i=0;i<3 && parent!=null;i++,parent=parent.parent) path=parent.name+"/"+path;
                Debug.Log(Tag+$"PAVEMENT center offset east/north {point.x:F0}/{point.y:F0} m, " +
                    $"elevation {body.GetAltitude(hit.point):F2} m, slope {Vector3.Angle(-ray,hit.normal):F1} degrees, collider {path}");
                if (point==Vector2.zero && hit.collider is MeshCollider)
                {
                    var surface = (MeshCollider)hit.collider;
                    var mesh = surface.sharedMesh;
                    if (mesh!=null && mesh.isReadable)
                    {
                        var vertices = mesh.vertices.Select(surface.transform.TransformPoint).ToArray();
                        var triangles = mesh.triangles;
                        var footprint = new List<Vector3>();
                        for (int i=0; i<triangles.Length; i+=3)
                        {
                            var a=vertices[triangles[i]];
                            var b=vertices[triangles[i+1]];
                            var c=vertices[triangles[i+2]];
                            if (Vector3.Angle(Vector3.Cross(b-a,c-a),-ray)<1)
                                footprint.AddRange(new[]{a,b,c});
                        }
                        if (footprint.Count>0)
                        {
                            var lats=footprint.Select(p=>body.GetLatitude(p)).ToArray();
                            var lons=footprint.Select(p=>body.GetLongitude(p)).ToArray();
                            Debug.Log(Tag+$"FLAT RUNWAY native collider bounds: lat {lats.Min():F6} to {lats.Max():F6}, " +
                                $"lon {lons.Min():F6} to {lons.Max():F6}, {footprint.Count/3} top triangles");
                        }
                    }
                }
                break;
            }
        }
    }

    IEnumerator PhotographNoseGear(Vessel v)
    {
        var nose = Vector3.ProjectOnPlane(v.ReferenceTransform.up, (Vector3)Up(v)).normalized;
        var gears=v.FindPartModulesImplementing<ModuleWheelBase>().Where(w=>IsWheel(w.part,"GearSmall")).ToArray();
        var gear=gears.Single(w=>w.part.partInfo.name=="famCarrierNoseGear");
        var sun = (Vector3)(Planetarium.fetch.Sun.position - v.GetWorldPos3D());
        var side = v.ReferenceTransform.right * (Vector3.Dot(v.ReferenceTransform.right, sun) < 0 ? -1 : 1);
        var ui = FindObjectOfType<UIMasterController>();
        if (ui != null) ui.HideUI();
        foreach (var part in v.parts)
        {
            part.SetHighlightType(Part.HighlightType.Disabled);
            part.SetHighlight(false, false);
        }
        var camera = FlightCamera.fetch;
        var focus = new GameObject("C-5 nose truck inspection target").transform;
        focus.position = gear.Wheel.WheelCenter + .63f * (Vector3)Up(v);
        camera.setModeImmediate(FlightCamera.Modes.FREE);
        camera.SetTarget(focus, false, FlightCamera.TargetMode.Transform);
        var fill = new GameObject("Stock undercarriage inspection lamp").AddComponent<Light>();
        fill.type = LightType.Point;
        fill.range = 8;
        fill.intensity = 1.1f;
        var mains=gears.Where(w=>w.part.partInfo.name=="famCarrierMainGear" &&
            Vector3.Dot(w.part.transform.position-gear.part.transform.position,side)>0).ToArray();
        Need(mains.Length==2,"The sunward main bogies must both be present");
        foreach (var filename in new[] {"gear-front-quarter.png","gear-profile.png","gear-main-bogies.png","gear-runway.png"})
        {
            bool main=filename=="gear-main-bogies.png", quarter=filename=="gear-front-quarter.png";
            bool whole=filename=="gear-runway.png";
            float distance = whole ? 105 : main ? 13 : quarter ? 8.3f : 6.2f;
            var up=(Vector3)Up(v);
            var direction = whole ? (side + .74f*nose + .34f*up).normalized :
                            main ? (.54f*side - nose + .06f*up).normalized :
                            (side + (quarter ? 1.04f : .06f)*nose + .04f*up).normalized;
            Camera.CameraCallback aim = draw =>
            {
                if (!camera.cameras.Contains(draw) && draw != camera.mainCamera) return;
                var hub=main ? (mains[0].Wheel.WheelCenter+mains[1].Wheel.WheelCenter)*.5f : gear.Wheel.WheelCenter;
                focus.position = whole ? (Vector3)v.CoM + up*3 : hub + up*(main ? .35f : .60f);
                draw.transform.position = focus.position + distance * direction;
                draw.transform.rotation = Quaternion.LookRotation(-direction, (Vector3)Up(v));
                draw.fieldOfView = 38;
                fill.transform.position = focus.position + direction * 2.6f + .60f * (Vector3)Up(v);
            };
            Camera.onPreCull += aim;
            for (int i = 0; i < 6; ++i)
            {
                camera.SetDistanceImmediate(distance);
                camera.SetCamCoordsFromPosition(focus.position + distance * direction);
                yield return new WaitForEndOfFrame();
            }
            var picture = ScreenCapture.CaptureScreenshotAsTexture();
            Camera.onPreCull -= aim;
            Need(picture != null, "The rendered C-5 nose truck inspection frame is unavailable");
            File.WriteAllBytes(Path.Combine(output, filename), picture.EncodeToPNG());
            Destroy(picture);
            Debug.Log(Tag + "Recorded " + filename);
        }
        camera.SetTarget(v.transform, false, FlightCamera.TargetMode.Transform);
        Destroy(fill.gameObject);
        Destroy(focus.gameObject);
        if (ui != null) ui.ShowUI();
    }

    static void DisableTransferPlanner()
    {
        // The transfer planner tries to refresh an unopened UI pane every frame in automated flights.
        foreach (var window in FindObjectsOfType<ManeuverTool>()) window.enabled = false;
    }

    void Pilot(FlightCtrlState input)
    {
        input.pitch = stick.x;
        input.roll = stick.y;
        input.yaw = stick.z;
        input.wheelSteer = wheelSteer;
        input.mainThrottle = throttle;
    }

    void Point(Vessel v, Vector3d direction, bool wingsLevel, float bankDegrees = 0)
    {
        stick = FlightAttitude.Stick(v, direction, wingsLevel, bankDegrees);
        FlightInputHandler.state.mainThrottle = throttle;
    }

    void PitchTo(Vessel v, double degrees, Vector3d horizontal, float bankDegrees = 0)
    {
        double angle = degrees * Math.PI / 180;
        Point(v, horizontal.normalized * Math.Cos(angle) + Up(v) * Math.Sin(angle), true, bankDegrees);
    }

    void Save(string name, Vessel v)
    {
        var game = HighLogic.CurrentGame.Updated(GameScenes.FLIGHT);
        game.startScene = GameScenes.FLIGHT;
        GamePersistence.SaveGame(game, name, HighLogic.SaveFolder, SaveMode.OVERWRITE);
        if (escortMode=="mission" && game.Mode==Game.Modes.SCENARIO)
            CheckEscortSave(name);
        Debug.Log(Tag + $"saved {name} at {v.altitude:F0} m, {v.srfSpeed:F1} m/s");
    }

    static void VerifyPods(Vessel v, ModuleEngines[] engines)
    {
        Need(engines.All(m => Math.Abs(m.maxThrust - 1620) < .01f && m.part.FindModuleImplementing<ModuleResourceIntake>() != null),
             "Each carrier pod must have its rated 1620 kN engine and an integral intake");
        double runwayRadius = v.altitude - v.radarAltitude;
        foreach (var engine in engines)
        {
            double minimum = double.PositiveInfinity;
            var meshes = engine.part.GetComponentsInChildren<MeshFilter>();
            foreach (var filter in meshes)
            {
                var renderer = filter.GetComponent<Renderer>();
                var mesh = filter.sharedMesh;
                if (renderer == null || !renderer.enabled || mesh == null || !mesh.isReadable) continue;
                foreach (var vertex in mesh.vertices)
                    minimum = Math.Min(minimum, v.mainBody.GetAltitude(filter.transform.TransformPoint(vertex)) - runwayRadius);
            }
            bool measuredMesh = !double.IsInfinity(minimum);
            if (!measuredMesh)
            {
                foreach (var collider in engine.part.GetComponentsInChildren<Collider>())
                {
                    if (!collider.enabled || collider.isTrigger || (collider is MeshCollider mesh && !mesh.convex)) continue;
                    var low = collider.ClosestPoint(collider.bounds.center - (Vector3)Up(v) * 200);
                    minimum = Math.Min(minimum, v.mainBody.GetAltitude(low) - runwayRadius);
                }
            }
            Need(!double.IsInfinity(minimum) && minimum > .35, $"A mounted carrier pod clears the stock runway by only {minimum:F2} m");
            Debug.Log(Tag + $"POD {engine.part.flightID}: {engine.maxThrust:F0} kN, lowest {(measuredMesh ? "mesh" : "collider")} {minimum:F2} m above runway");
        }
    }

    static void VerifyDrive(Vessel v, MultiModeEngine selector)
    {
        Need(selector != null && selector.runningPrimary, "The unopened drive must select its atmospheric engine");
        var air = selector.PrimaryEngine;
        var orbital = selector.SecondaryEngine;
        Need(air.engineID == "AirBreathing" && air.propellants.Count == 2 &&
             air.propellants.Any(p => p.name == "IntakeAir") && air.propellants.Any(p => p.name == "LiquidFuel") &&
             air.useAtmCurve && air.atmCurve.Evaluate(0) < .001f && air.velCurve.Evaluate(2.15f) > 4,
             "The shoulder engines require liquid fuel, atmospheric intake air and the stock high-speed jet curves");
        Need(orbital.engineID == "Orbital" && orbital.propellants.Count == 1 && orbital.propellants[0].name == "LiquidFuel" &&
             Math.Abs(orbital.atmosphereCurve.Evaluate(0) - 780) < .1 && Math.Abs(orbital.atmosphereCurve.Evaluate(1) - 365) < .1 &&
             Math.Abs(orbital.maxThrust - 2268) < .1 && Math.Abs(v.rootPart.Resources.Get("LiquidFuel").amount - 18900) < .1 &&
             v.rootPart.Resources.Get("Oxidizer") == null, "Check the NERVA curve and LF-only inventory");
        var shoulders = air.thrustTransforms.Select(t => t.position).Select(v.ReferenceTransform.InverseTransformPoint).ToArray();
        var center = orbital.thrustTransforms.Select(t => t.position).Select(v.ReferenceTransform.InverseTransformPoint).ToArray();
        Need(shoulders.Length == 2 && shoulders[0].x * shoulders[1].x < -.06 && center.Length == 1 && Math.Abs(center[0].x) < .12,
             "The atmospheric and nuclear modes must use their own two shoulder and one centerline exhausts");
        Need(air.thrustTransforms.Concat(orbital.thrustTransforms).All(t => Vector3.Dot(-t.forward, v.ReferenceTransform.up) > .96),
             "Each exhaust must point aft of the flight deck");
        Debug.Log(Tag + $"DRIVE {air.engineID}: {air.maxThrust:F0} kN, shoulder exits {shoulders[0]} / {shoulders[1]}; " +
                  $"{orbital.engineID}: {orbital.maxThrust:F0} kN, 780/365 s, center exit {center[0]}; 18900 LF");
    }

    IEnumerator AtmosphericAscent(Vessel v, MultiModeEngine selector)
    {
        phase = "airbreathing-ascent";
        var air = selector.PrimaryEngine;
        var orbital = selector.SecondaryEngine;
        var inlet = v.FindPartModulesImplementing<ModuleResourceIntake>();
        var propellant = air.propellants.Single(p => p.name == "IntakeAir");
        Need(inlet.Count > 0 && inlet.All(m => m.checkForOxygen), "The released vehicle needs its own oxygen intakes");
        double t0 = Planetarium.GetUniversalTime();
        double fuel = v.rootPart.Resources.Get("LiquidFuel").amount;
        double peakAir = 0, peakThrust = 0, peakDemand = 0;
        bool saved = false;
        double nextBalance = t0 + 2;
        float requested = (float)Pitch(v);
        // At the transonic drag rise, hand over once the climb starts losing rate.
        while (v.altitude < 13500 && !(v.altitude > 5500 && v.srfSpeed > 300 && v.verticalSpeed < 18 && saved))
        {
            Check(v, 1050);
            Need(Planetarium.GetUniversalTime() - t0 < 400, "Shoulder jets could not climb to their engine handoff");
            if (Planetarium.GetUniversalTime() - t0 > 6)
                Need(air.EngineIgnited && !orbital.EngineIgnited, "The first detached engine stage must ignite the shoulder jets");
            peakAir = Math.Max(peakAir, inlet.Sum(i => i.airFlow));
            peakThrust = Math.Max(peakThrust, air.finalThrust);
            peakDemand = Math.Max(peakDemand, propellant.currentRequirement);
            if (nextBalance <= Planetarium.GetUniversalTime() && nextBalance < t0 + 110)
            {
                nextBalance += nextBalance < t0 + 11 ? 3 : 30;
                LogAerodynamicBalance(v, air);
            }
            if (!saved && air.finalThrust > 40 && propellant.currentRequirement > 0 && v.verticalSpeed > 3 &&
                Planetarium.GetUniversalTime() - t0 > 8)
            {
                Save("pf-airbreathing", v);
                saved = true;
            }
            float pitch = Mathf.Lerp(8, 25, Mathf.InverseLerp(180, 450, (float)v.srfSpeed));
            requested = Mathf.MoveTowards(requested, pitch, 1.8f * Time.fixedDeltaTime);
            PitchTo(v, requested, East(v));
            yield return new WaitForFixedUpdate();
        }
        double used = fuel - v.rootPart.Resources.Get("LiquidFuel").amount;
        Need(peakAir > 0 && peakDemand > 0 && peakThrust > 40 && used > 0, "Verify real inlet flow, fuel use and shoulder thrust aloft");
        Need(!PathfinderContactReporter.airframesTouched && (PathfinderContactReporter.releaseTime == 0 ||
             PathfinderContactReporter.lastContact < PathfinderContactReporter.releaseTime + .15),
             "The orbiter touched the carrier again after leaving the saddle");
        VerifyDepotReserves(v);
        Debug.Log(Tag + $"AIRBREATHING {peakThrust:F1} kN peak; {peakAir:F2} intake flow, {peakDemand:F3} demand, " +
                  $"{used:F1} LF used; switching at {v.altitude:F0} m and {v.srfSpeed:F1} m/s");
        Save("pf-mode-switch", v);
        Need((selector.Actions["ModeAction"].actionGroup & KSPActionGroup.Custom02) != 0, "The flight craft must bind engine mode to action group 2");
        v.ActionGroups.ToggleGroup(KSPActionGroup.Custom02);
        double switching = Planetarium.GetUniversalTime();
        while (selector.runningPrimary || orbital.finalThrust < 4)
        {
            Need(Planetarium.GetUniversalTime() - switching < 8, "Action group 2 failed to transfer thrust to the centerline engine");
            yield return new WaitForFixedUpdate();
        }
        Need(air.finalThrust < .1f, "The shoulder engines continued producing thrust after switching to the NERVA");
        Save("pf-nuclear-ascent", v);
    }

    static void VerifyDepotReserves(Vessel v)
    {
        var depot = v.parts.FirstOrDefault(p => p.partInfo.name == "famDepotPallet");
        if (depot == null) return;
        var tank = depot.Resources.Get("LiquidFuel");
        var oxidizer = depot.Resources.Get("Oxidizer");
        Debug.Log(Tag + $"DEPOT reserves {tank.amount:F2} LF and {oxidizer.amount:F2} oxidizer");
        Need(tank.amount > tank.maxAmount-.01 && oxidizer.amount > oxidizer.maxAmount-.01,
             "The ascent engines drained the orbital depot's transfer reserves");
    }

    static void LogAerodynamicBalance(Vessel v, ModuleEngines jets)
    {
        var reference = v.rootPart.transform;
        var center = (Vector3)v.CoM;
        var thrust = Vector3.zero;
        foreach (var nozzle in jets.thrustTransforms)
            thrust += Vector3.Cross(nozzle.position-center, -nozzle.forward * jets.finalThrust / jets.thrustTransforms.Count);
        Debug.Log(Tag + $"BALANCE CoM {reference.InverseTransformPoint(center).ToString("F3")}, pitch {Pitch(v):F1}, " +
                  $"jet pitch moment {reference.InverseTransformDirection(thrust).x:F1} kNm");
        foreach (var surface in v.FindPartModulesImplementing<ModuleLiftingSurface>())
        {
            var pos = surface.part.transform.TransformPoint(surface.part.CoLOffset);
            var lift = reference.InverseTransformDirection(surface.liftForce);
            var moment = reference.InverseTransformDirection(Vector3.Cross(pos-center,surface.liftForce));
            Debug.Log(Tag + $"SURFACE {surface.part.partInfo.name} local center {reference.InverseTransformPoint(pos).ToString("F2")}, " +
                      $"lift {lift.ToString("F1")}, pitch moment {moment.x:F1} kNm");
        }
        var drag = v.parts.Select(p => new { part=p, body=p.dragScalar,
                            surface=p.FindModulesImplementing<ModuleLiftingSurface>().Sum(s => s.dragForce.magnitude) })
                          .OrderByDescending(p => p.body+p.surface).Take(5);
        Debug.Log(Tag + "DRAG body/surface kN: " + string.Join(", ",drag.Select(p =>
                  $"{p.part.partInfo.name} {p.body:F1}/{p.surface:F1}").ToArray()));
    }

    IEnumerator VacuumJetCheck(Vessel v, MultiModeEngine selector)
    {
        var toggle = selector.Events["ModeEvent"];
        Need(toggle != null && toggle.active && toggle.guiActive, "Stock engine mode must be available on the part menu");
        toggle.Invoke();
        throttle = FlightInputHandler.state.mainThrottle = .45f;
        yield return new WaitForSeconds(4);
        Need(selector.runningPrimary && selector.PrimaryEngine.finalThrust < .01f &&
             v.FindPartModulesImplementing<ModuleResourceIntake>().All(i => i.airFlow < .001f),
             "Air-breathing jets and intakes must produce zero thrust and flow in vacuum");
        throttle = FlightInputHandler.state.mainThrottle = 0;
        toggle.Invoke();
        yield return new WaitForFixedUpdate();
        Need(!selector.runningPrimary, "Stock part menu did not restore orbital mode for return");
        Debug.Log(Tag + "VACUUM shoulder thrust and inlet flow zero; centerline engine reselected via the stock part menu");
    }

    void Record(Vessel v)
    {
        double now = Planetarium.GetUniversalTime();
        if (now < nextLog) return;
        nextLog = now + 1;
        var modes = v.parts.FirstOrDefault(p => p.partInfo.name == "famPathfinderDrive")?.FindModuleImplementing<MultiModeEngine>();
        string row = string.Join("\t", new object[] { (now-started).ToString("F1"), phase,
            v.altitude.ToString("F1"), v.radarAltitude.ToString("F1"), v.srfSpeed.ToString("F1"), v.verticalSpeed.ToString("F1"),
            Pitch(v).ToString("F1"), Bank(v).ToString("F1"), Heading(v).ToString("F1"), v.parts.Count, StageManager.CurrentStage,
            Grounded(v, "GearSmall"), Grounded(v, "SmallGearBay"), v.latitude.ToString("F5"), v.longitude.ToString("F5"),
            v.orbit.ApA.ToString("F0"), v.orbit.PeA.ToString("F0"), v.GetTotalMass().ToString("F2"), throttle,
            v.parts.SelectMany(p => p.FindModulesImplementing<ModuleEngines>()).Sum(m => m.finalThrust).ToString("F1"),
            stick.x.ToString("F2"), v.ctrlState.pitch.ToString("F2"),
            v.FindPartModulesImplementing<ModuleLiftingSurface>().Sum(m => Vector3.Dot(m.liftForce, (Vector3)Up(v))).ToString("F1"),
            modes?.PrimaryEngine.finalThrust.ToString("F2"), modes?.SecondaryEngine.finalThrust.ToString("F2"),
            v.rootPart.Resources.Get("LiquidFuel")?.amount.ToString("F1") });
        telemetry.WriteLine(row);
        telemetry.Flush();
        if (Math.Floor(now - started) % 5 < 1) Debug.Log(Tag + row);
    }

    void Check(Vessel v, double timeout)
    {
        Need(v != null && v.state != Vessel.State.DEAD && v.parts.Count == partsExpected,
             phase + " lost aircraft parts");
        Need(Planetarium.GetUniversalTime() - started < timeout, "Timed out during " + phase);
        Need(TimeWarp.CurrentRateIndex == 0, phase + " requires normal flight physics");
        Record(v);
    }

    double EastwardDistance(Vessel v)
    {
        double longitude = (runwayLon - v.longitude + 540) % 360 - 180;
        return longitude * Math.PI * v.mainBody.Radius / 180;
    }

    void OpenTelemetry(string name)
    {
        telemetry = new StreamWriter(Path.Combine(output, name), false);
        telemetry.WriteLine("t\tphase\tasl\tradar\tspeed\tvertical\tpitch\tbank\theading\tparts\tstage\tcarrier_wheels\torbiter_wheels\tlat\tlon\tapoapsis\tperiapsis\tmass\tthrottle\tthrust\tpitch_input\tactual_pitch\tlift_up\tjet_thrust\tnuclear_thrust\tfuselage_lf");
        started = Planetarium.GetUniversalTime();
        nextLog = started;
    }

    IEnumerator DeployRelay(Vessel v)
    {
        var relay = FindPart(v, "famPathfinderRelay");
        var panels = relay.children.Where(p=>p.partInfo.name=="solarPanels5").ToArray();
        var rail = FindPart(v, "famPathfinderRail").FindModuleImplementing<ModuleDecouple>();
        var bay = v.rootPart.FindModulesImplementing<ModuleAnimateGeneric>().Single(m => m.animationName == "bayDoors");
        var release = rail.part.Modules.Cast<PartModule>().Single(m => m.moduleName == "FAMBayRelease").Events["Release"];
        Need(panels.Length == 2 && panels.All(p=>p.FindModuleImplementing<ModuleDeployableSolarPanel>()!=null) &&
             !rail.stagingEnabled && relay.ShieldedFromAirstream && bay.animTime < .02f,
             "The closed bay must retain the two-panel relay on its non-staging rail");
        var startingVessel = relay.vessel;
        release.Invoke();
        yield return new WaitForFixedUpdate();
        Need(relay.vessel == startingVessel && relay.vessel == v, "The bay interlock allowed release through shut doors");
        int stage = StageManager.CurrentStage;
        var toggle = bay.Events["Toggle"];
        Need(toggle != null && toggle.active && toggle.guiActive, "The stock bay door PAW is unavailable");
        toggle.Invoke();
        double opened = Planetarium.GetUniversalTime();
        while (bay.animTime < .999f || relay.ShieldedFromAirstream || !release.active)
        {
            Need(Planetarium.GetUniversalTime() - opened < 12, $"Bay opening timed out: doors {bay.animTime:F3}, shielded {relay.ShieldedFromAirstream}, release {release.active}");
            yield return new WaitForFixedUpdate();
        }
        Save("pf-open-bay", v);
        Need(release != null && release.active && release.guiActive, "The open rail cannot release the payload via its part menu");
        var from = v.rootPart.transform.InverseTransformPoint(relay.transform.position);
        release.Invoke();
        yield return new WaitForSeconds(4);
        Need(relay.vessel != v && rail.part.vessel == v && relay.vessel.parts.Count == 1+panels.Length &&
             panels.All(p=>p.parent==relay && p.vessel==relay.vessel) &&
             v.parts.Count == partsExpected - relay.vessel.parts.Count && StageManager.CurrentStage == stage,
             "Both stock solar panels must leave on their relay while the rail stays aboard");
        var delta = v.rootPart.transform.InverseTransformPoint(relay.transform.position) - from;
        Debug.Log(Tag + $"RELAY local displacement {delta.ToString("F2")} m after four seconds");
        double driftStart = Planetarium.GetUniversalTime();
        while (-delta.z < 1.2f)
        {
            Need(Planetarium.GetUniversalTime()-driftStart < 32 && relay.vessel.IsControllable &&
                 panels.All(p=>p.parent==relay),"The three-part relay did not clear the dorsal bay intact");
            yield return new WaitForSeconds(.5f);
            delta = v.rootPart.transform.InverseTransformPoint(relay.transform.position)-from;
        }
        Debug.Log(Tag+$"RELAY cleared the bay by {-delta.z:F2} m after {4+Planetarium.GetUniversalTime()-driftStart:F1} s with both stock panels and independent control");
        partsExpected = v.parts.Count;
        Save("pf-relay-release", v);
        toggle.Invoke();
        double closed = Planetarium.GetUniversalTime();
        while (bay.animTime > .01f)
        {
            Need(Planetarium.GetUniversalTime() - closed < 9, "The cargo bay failed to close for entry");
            yield return new WaitForFixedUpdate();
        }
    }

    IEnumerator Deorbit(Vessel v)
    {
        // The descent starts from this flight's measured parking orbit. Coast on rails until the deorbit window.
        phase = "orbital-coast";
        double burnLongitude = string.IsNullOrEmpty(escortMode) ? 119 : EscortDeorbitLongitude(v);
        double lastLongitude = v.longitude;
        double degreesToCoast = (runwayLon - v.longitude - burnLongitude + 720) % 360;
        if (degreesToCoast > 7) TimeWarp.SetRate(4, true);
        while (degreesToCoast > 1)
        {
            yield return null;
            degreesToCoast -= Mathf.DeltaAngle((float)lastLongitude, (float)v.longitude);
            lastLongitude = v.longitude;
            if (degreesToCoast < 6 && TimeWarp.CurrentRateIndex > 0) TimeWarp.SetRate(0, true);
        }
        TimeWarp.SetRate(0, true);
        while (v.packed || TimeWarp.CurrentRateIndex != 0) yield return null;
        phase = "deorbit";
        if (!string.IsNullOrEmpty(escortMode)) Stores(v,"at deorbit burn");
        double burnStart = Planetarium.GetUniversalTime();
        while (v.orbit.PeA > -8000)
        {
            Need(Planetarium.GetUniversalTime() - burnStart < 100, "Unable to complete the deorbit burn");
            Need(v.parts.Count == partsExpected, "Deorbit lost an orbiter part");
            Point(v, -v.obt_velocity.normalized, false);
            throttle = Vector3d.Angle(v.ReferenceTransform.up, -v.obt_velocity.normalized) < 8 ? .45f : 0;
            Record(v);
            yield return new WaitForFixedUpdate();
        }
        throttle = FlightInputHandler.state.mainThrottle = 0;
        Debug.Log(Tag + $"DEORBIT periapsis {v.orbit.PeA:F0} m, {EastwardDistance(v)/1000:F0} km west of runway");
        Save("pf-deorbit", v);
    }

    IEnumerator Land(Vessel v, bool approachFixture = false)
    {
        phase = approachFixture ? "approach-fixture" : "entry";
        const double runwayLength = 2400;
        bool westbound = Vector3d.Dot(v.srf_velocity,East(v)) < 0 &&
                         (EastwardDistance(v) < -runwayLength || v.altitude-runwayAltitude < 3000);
        bool reversing = false;
        float turnSign = 1;
        string checkpoint = Environment.GetEnvironmentVariable("FAM_PATHFINDER_RESUME") ?? "";
        bool savedFlare = checkpoint=="pf-flare" || checkpoint=="pf-fixture-flare";
        bool finalSaved = savedFlare || checkpoint=="pf-runway-approach" || checkpoint=="pf-fixture-final";
        bool savedEntry = v.altitude < 32000;
        bool gear = false, flaring = false;
        // A resumed orbiter can inherit the carrier's old Gear group state after release.
        if (v.ActionGroups[KSPActionGroup.Gear] && v.FindPartModulesImplementing<ModuleWheels.ModuleWheelDeployment>()
            .All(w => w.position < .02f)) v.ActionGroups.SetGroup(KSPActionGroup.Gear, false);
        if (v.ActionGroups[KSPActionGroup.Gear] && v.altitude-runwayAltitude>3000)
            v.ActionGroups.SetGroup(KSPActionGroup.Gear,false);
        var selector = v.FindPartModulesImplementing<MultiModeEngine>().FirstOrDefault();
        bool carrier = handling == "carrier";
        string wheelPart = carrier ? "GearSmall" : "SmallGearBay";
        var bodyLift = v.rootPart.FindModuleImplementing<ModuleLiftingSurface>();
        double referenceMass = carrier ? 198 : bodyLift != null && bodyLift.deflectionLiftCoeff >= 27 ? 94.5 : 72;
        float commandPitch = (float)Pitch(v);
        // Seed the trim from measured light and heavy sorties while stock physics unpacks the save.
        float trimAt100 = carrier ? 5 : Mathf.Clamp((float)(3.55*v.GetTotalMass()/referenceMass-1.22),.4f,7);
        float verticalAcceleration = 0;
        float approachTrim = 0, flareTrim = 0;
        double previousVertical = v.verticalSpeed;
        double entryStart = Planetarium.GetUniversalTime();
        double nextEntryBalance=entryStart;
        while (!v.Landed)
        {
            Need(v != null && v.state != Vessel.State.DEAD && v.parts.Count == partsExpected &&
                 Planetarium.GetUniversalTime() - entryStart < 3000, "Reentry or approach lost the orbiter");
            if (!approachFixture && !savedEntry && v.altitude < 32000)
            {
                Save("pf-entry", v);
                savedEntry = true;
            }
            double eastward = EastwardDistance(v);
            double north = (v.latitude - runwayLat) * Math.PI * v.mainBody.Radius / 180;
            var up = Up(v);
            var east = East(v);
            var northAxis = Vector3d.Cross(east, up).normalized;
            double height = v.altitude - runwayAltitude;
            if(selector!=null && v.altitude<50000 && v.altitude>23000 && FlightUT>=nextEntryBalance)
            {
                nextEntryBalance=FlightUT+12;
                LogAerodynamicBalance(v,selector.PrimaryEngine);
            }
            bool downwind = !westbound && eastward < -runwayLength && v.altitude < 19500 && v.srfSpeed < 620;
            double turnDistance = Math.Max(14000,Math.Min(65000,4.5*height+8*v.srfSpeed));
            if (downwind && -eastward-runwayLength >= turnDistance)
            {
                westbound = true;
                downwind = false;
                reversing = true;
                turnSign = north > 0 ? 1 : -1;
                Debug.Log(Tag + $"RETURN TURN {(-eastward-runwayLength)/1000:F1} km east of KSC, {v.altitude:F0} m, {v.srfSpeed:F0} m/s");
            }
            double along = westbound ? -eastward-runwayLength : eastward;
            // Carry excess height east over the sea until the return leg has room to descend.
            if (downwind) along = Math.Max(25000,Math.Min(60000,4*height));
            var crossCorrection = Math.Max(-.75, Math.Min(.75,
                -north / Math.Max(200, 4 * v.srfSpeed) - .65 * Vector3d.Dot(northAxis, v.srf_velocity) / Math.Max(40, v.srfSpeed)));
            var course = ((westbound ? -east : east) + crossCorrection * northAxis).normalized;
            double flightPath = Math.Asin(Math.Max(-1, Math.Min(1, v.verticalSpeed / Math.Max(1, v.srfSpeed)))) * 180 / Math.PI;
            verticalAcceleration = Mathf.Lerp(verticalAcceleration,
                Mathf.Clamp((float)((v.verticalSpeed-previousVertical) / Time.fixedDeltaTime), -20, 20), Time.fixedDeltaTime * 2);
            previousVertical = v.verticalSpeed;
            double pitch;
            float bank = 0;
            if (reversing)
            {
                var groundTrack = Vector3d.Exclude(up,v.srf_velocity).normalized;
                if (Vector3d.Dot(groundTrack,-east) > .89) reversing = false;
                course = Quaternion.AngleAxis(-turnSign*14,(Vector3)up) * (Vector3)groundTrack;
                bank = turnSign * 52;
                pitch = Math.Max(-12,Math.Min(18,flightPath+14));
                throttle = 0;
            }
            else if (v.altitude > 19000 || (along > 20000 && v.srfSpeed > 340))
            {
                double energyHeight = height + (v.srfSpeed * v.srfSpeed - 80*80) / 19.6;
                float dragDemand = Mathf.InverseLerp(.19f, 1.25f, (float)(energyHeight / Math.Max(1000, along)));
                double attack = v.altitude > 54000 ? 12 : Mathf.Lerp(8, 34, dragDemand);
                pitch = Mathf.Clamp((float)(flightPath + attack), -12, 42);
                throttle = 0;
            }
            else
            {
                phase = downwind ? "downwind" : "approach";
                if (selector != null && !selector.runningPrimary && v.altitude < 16500 && v.srfSpeed < 360)
                {
                    selector.Events["ModeEvent"].Invoke();
                    Debug.Log(Tag + $"APPROACH selected the shoulder jets at {v.altitude:F0} m and {v.srfSpeed:F0} m/s");
                }
                // The westbound approach crosses the sea wall just before the pavement.
                // Aim short to cross the threshold low enough to finish the flare over the first third.
                double runwayRemaining = along + (westbound && !carrier ? -550 : 220);
                double slopeHeight = Math.Max(1.6, runwayRemaining * .075);
                double vertical = Math.Max(-40, Math.Min(10, (slopeHeight - height) * .05 - v.srfSpeed * .075));
                // The western ridge crosses the extended centerline 55 km from KSC.
                // Stay at 6.5 km across the peaks, then descend toward the ordinary final.
                if (!westbound && eastward > 20000)
                {
                    double ridgeFloor = Math.Min(6500, 1500 + .25 * (eastward - 20000));
                    double ridgeSink = eastward > 40000 ? 0 : .25 * v.srfSpeed;
                    vertical = Math.Max(vertical, Math.Min(20, .06 * (ridgeFloor - v.altitude) - ridgeSink));
                }
                if (along > 18000 && v.radarAltitude < 800)
                    vertical = Math.Max(vertical,Math.Min(16,(700-v.radarAltitude)*.05));
                // Stay above the low-speed delta-wing stall throughout the turn onto final.
                double loading = Math.Sqrt(v.GetTotalMass() / referenceMass);
                double speed = Math.Min(155, 91 * loading + Math.Max(0, runwayRemaining) * .0015);
                var groundTrack = Vector3d.Exclude(up, v.srf_velocity).normalized;
                float trackError = Vector3.SignedAngle((Vector3)groundTrack,(Vector3)course,(Vector3)up);
                bank = -Mathf.Clamp(1.35f*trackError,-30,30);
                if (v.radarAltitude < 35) bank *= Mathf.Clamp01((float)(v.radarAltitude-3)/32);
                if (!flaring && FlightUT-entryStart>2.5 && v.srfSpeed < 145 && Math.Abs(Bank(v)) < 10)
                {
                    float measured = (float)((Pitch(v)-flightPath) * Math.Pow(v.srfSpeed / 100, 2));
                    trimAt100 = Mathf.Lerp(trimAt100, Mathf.Clamp(measured, .4f, 10), .4f * Time.fixedDeltaTime);
                }
                double trim = trimAt100 * Math.Pow(100 / Math.Max(65,v.srfSpeed),2);
                if (!flaring && along < 18000 && along > 0)
                    approachTrim = Mathf.Clamp(approachTrim + .09f * (float)(vertical-v.verticalSpeed) * Time.fixedDeltaTime, -6, 6);
                double correction = .19 * (vertical - v.verticalSpeed) - .05 * verticalAcceleration;
                pitch = Math.Asin(Math.Max(-.45, Math.Min(.25, vertical / Math.Max(50, v.srfSpeed)))) * 180 / Math.PI + trim + correction + approachTrim;
                pitch = Mathf.Clamp((float)pitch, -13, 15);
                double flareHeight = v.radarAltitude;
                if (westbound && along < 900 && Math.Abs(north) < 75)
                    flareHeight = Math.Min(flareHeight,Math.Max(1.6,height+4));
                if (flaring || (flareHeight < 32 && along < 600))
                {
                    if (!flaring) { commandPitch = (float)Pitch(v); flareTrim = approachTrim; }
                    flaring = true;
                    double sink = -Math.Max(1.4, Math.Min(4.1, .18 * (flareHeight - 1) + .6));
                    // Integrate the measured sink error so a light returning orbiter does not float down the runway.
                    flareTrim = Mathf.Clamp(flareTrim+.28f*(float)(sink-v.verticalSpeed)*Time.fixedDeltaTime,-5f,6f);
                    var flarePitch = (float)(flareTrim + trimAt100 * Math.Pow(100 / Math.Max(65, v.srfSpeed), 2) +
                        Math.Atan2(sink, v.srfSpeed) * 180 / Math.PI + .23 * (sink-v.verticalSpeed) - .29 * verticalAcceleration);
                    if (flareHeight < 10) flarePitch = Mathf.Min(flarePitch,1.8f + approachTrim);
                    commandPitch = Mathf.MoveTowards(commandPitch, Mathf.Clamp(flarePitch,-3,8), 2.2f * Time.fixedDeltaTime);
                }
                else commandPitch = Mathf.MoveTowards(commandPitch, (float)pitch, 3.5f * Time.fixedDeltaTime);
                pitch = commandPitch;
                throttle = Mathf.Clamp((float)(.095 + (speed - v.srfSpeed) * .012), 0, .60f);
                if (selector != null && !selector.runningPrimary) throttle = 0;
                if (flaring || (v.radarAltitude < 75 && along < 950)) throttle = 0;
                if (!gear && !downwind && height<3000 &&
                    ((along<14000 && along> -1000) || v.radarAltitude<1500))
                {
                    v.ActionGroups.SetGroup(KSPActionGroup.Gear, true);
                    gear = true;
                }
                if (!finalSaved && !downwind && height<1800 && along < 10000 && along > 0 && Math.Abs(north) < 450)
                {
                    var wheels = v.FindPartModulesImplementing<ModuleWheels.ModuleWheelDeployment>();
                    Need(wheels.All(w => w.position > .99f), "All three Pathfinder gears must deploy from a shut flight bay on final");
                    Save(approachFixture ? "pf-fixture-final" : "pf-runway-approach", v);
                    finalSaved = true;
                }
                if (!savedFlare && v.radarAltitude < 50 && along < 650 && along > -1350 && Math.Abs(north) < 45)
                {
                    Save(approachFixture ? "pf-fixture-flare" : "pf-flare", v);
                    savedFlare = true;
                }
            }
            PitchTo(v, pitch, course, bank);
            Record(v);
            yield return new WaitForFixedUpdate();
        }
        throttle = FlightInputHandler.state.mainThrottle = 0;
        foreach (var engine in v.FindPartModulesImplementing<ModuleEngines>())
            if (engine.EngineIgnited) engine.Shutdown();
        double crossedThreshold = westbound ? EastwardDistance(v)+runwayLength : -EastwardDistance(v);
        double cross = (v.latitude-runwayLat) * Math.PI * v.mainBody.Radius / 180;
        Debug.Log(Tag + $"TOUCHDOWN {v.srfSpeed:F1} m/s; {crossedThreshold:F0} m along runway, {cross:F0} m from centerline");
        Need(crossedThreshold >= -80 && crossedThreshold < 2450 && Math.Abs(cross) < 48,
             "Touchdown missed the KSC runway");
        phase = "rollout";
        bool braking = false;
        double planted = 0;
        double touchdown = Planetarium.GetUniversalTime();
        double nextWheelLog = touchdown;
        while (v.srfSpeed > .15)
        {
            Need(v.state != Vessel.State.DEAD && v.parts.Count == partsExpected &&
                 Planetarium.GetUniversalTime() - touchdown < 100, "Orbiter failed to stop intact");
            int contacts = Grounded(v,wheelPart);
            bool wheelsDown = contacts == (carrier ? 5 : 3);
            planted = wheelsDown ? planted + Time.fixedDeltaTime : 0;
            double north = (v.latitude-runwayLat) * Math.PI * v.mainBody.Radius / 180;
            var northAxis = Vector3d.Cross(East(v),Up(v)).normalized;
            double desired = (westbound ? 270 : 90) + (westbound ? -1 : 1) *
                             Math.Max(-9,Math.Min(9,.20*north+.80*Vector3d.Dot(v.srf_velocity,northAxis)));
            float headingError = Mathf.DeltaAngle((float)Heading(v),(float)desired);
            float yawRate = Vector3.Dot(v.rootPart.rb.angularVelocity,(Vector3)Up(v)) * Mathf.Rad2Deg;
            double seconds = Planetarium.GetUniversalTime()-touchdown;
            bool fast = v.srfSpeed > 85;
            bool stable = Math.Abs(yawRate) < (fast ? 4 : 12) && Math.Abs(Bank(v)) < (fast ? 4 : 7);
            bool brake = planted > .55 && stable && (!fast || seconds%1.2 < .5);
            if (brake != braking)
            {
                v.ActionGroups.SetGroup(KSPActionGroup.Brakes, brake);
                braking = brake;
            }
            double rolloutPitch = contacts > 0 || v.radarAltitude < 3 ? .45 :
                                  Mathf.Clamp((float)(trimAt100 - 1.1 - .35 * v.verticalSpeed), -3, 7);
            double headingRadians = desired * Math.PI / 180;
            var line = East(v)*Math.Sin(headingRadians) + northAxis*Math.Cos(headingRadians);
            PitchTo(v, rolloutPitch,line);
            // Keep the nose centered while fast, then ease into steering. Positive LY-10 input turns left.
            float steeringLimit = .70f * Mathf.InverseLerp(78,42,(float)v.srfSpeed);
            wheelSteer = Mathf.Clamp(-.075f*headingError+.065f*yawRate,-steeringLimit,steeringLimit);
            if (Planetarium.GetUniversalTime() >= nextWheelLog && seconds < 12)
            {
                nextWheelLog += .4;
                var loads = v.FindPartModulesImplementing<ModuleWheelBase>().Select(w =>
                    $"{w.part.orgPos.x:F1}/{w.Wheel.IsGrounded}/{w.Wheel.LegacyWheelLoad:F1}/{w.frictionMultiplier:F2}");
                Debug.Log(Tag+$"WHEELS t={seconds:F1} heading={Heading(v):F1}, rate={yawRate:F1}, steer={wheelSteer:F2}, " +
                          $"brakes={brake}, leg/ground/load/friction " + string.Join(", ",loads.ToArray()));
            }
            Record(v);
            yield return new WaitForFixedUpdate();
        }
        v.ActionGroups.SetGroup(KSPActionGroup.Brakes, true);
        Need(v.Landed && (v.landedAt ?? "").IndexOf("Runway",StringComparison.OrdinalIgnoreCase)>=0 &&
             v.GetCrewCount()==(carrier ? 0 : 2) && Grounded(v,wheelPart)==(carrier ? 5 : 3),
             "Recovery requires the intact aircraft on every landing strut on the stock KSC runway");
        Need(-EastwardDistance(v) >= -80 && -EastwardDistance(v) < 2450 &&
             Math.Abs((v.latitude-runwayLat) * Math.PI * v.mainBody.Radius / 180) < 48,
             "Pathfinder rolled outside the runway before stopping");
        if (escortMode=="mission" && HighLogic.CurrentGame.Mode==Game.Modes.SCENARIO)
            yield return new WaitForSeconds(3);
        else if (!carrier)
            yield return new WaitForSeconds(1);
        if (!carrier) VerifyOrbiterTireContact(v);
        if (!string.IsNullOrEmpty(escortMode)) Stores(v,"parked at KSC");
        Save(carrier ? "carrier-landed" : approachFixture ? "pf-fixture-landed" : "pf-runway-landing", v);
    }

    IEnumerator PlaceApproach(Vessel v)
    {
        // A labeled, independent final-approach fixture, initialized from an actually flown orbiter.
        // Only initial location, attitude and velocity are set. The approach, wheels, brakes and touchdown are physical.
        var body = v.mainBody;
        double longitude = runwayLon - 1.15;
        var pos = body.GetWorldSurfacePosition(runwayLat, longitude, runwayAltitude + 1130) - body.position;
        var radial = pos.normalized;
        var east = Vector3d.Cross(radial, body.transform.up).normalized;
        var surfaceVelocity = east * 118 - radial * 7;
        var orbit = new Orbit();
        orbit.UpdateFromStateVectors(pos.xzy, (surfaceVelocity + body.getRFrmVel(body.position + pos)).xzy,
                                     body, Planetarium.GetUniversalTime());
        FlightGlobals.fetch.SetShipOrbit(body.flightGlobalsIndex, orbit.eccentricity, orbit.semiMajorAxis,
            orbit.inclination, orbit.LAN, orbit.meanAnomalyAtEpoch, orbit.argumentOfPeriapsis, orbit.epoch);
        yield return new WaitForSeconds(3);
        while (v.packed || !FlightGlobals.ready) yield return null;
        radial = Up(v);
        east = East(v);
        var nose = east * Math.Cos(.10) + radial * Math.Sin(.10);
        var belly = Vector3.ProjectOnPlane((Vector3)(-radial), (Vector3)nose);
        v.SetRotation(Quaternion.LookRotation(belly, (Vector3)nose) * Quaternion.Inverse(v.rootPart.orgRot));
        foreach (var part in v.parts) if (part.rb != null) part.rb.angularVelocity = Vector3.zero;
        v.ChangeWorldVelocity(east * 118 - radial * 7 - v.srf_velocity);
        yield return new WaitForFixedUpdate();
        Debug.Log(Tag + $"APPROACH FIXTURE {v.altitude:F0} m ASL, {v.srfSpeed:F1} m/s, {EastwardDistance(v):F0} m west of runway");
        Save("pf-approach-fixture", v);
    }

    IEnumerator CheckWheelSteering(Vessel v)
    {
        var legs = v.FindPartModulesImplementing<ModuleWheels.ModuleWheelSteering>();
        var nose = legs.Single(w => w.steeringEnabled);
        Need(Grounded(v,"SmallGearBay") == 3 && legs.Count == 3 && Math.Abs(nose.angleTweakable-15) < .1,
             "Ground steering check requires the landed orbiter with its stock fixed mains and 15-degree nose gear");
        v.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
        v.ActionGroups.SetGroup(KSPActionGroup.Brakes, false);
        var selector = FindPart(v,"famPathfinderDrive").FindModuleImplementing<MultiModeEngine>();
        if (!selector.runningPrimary) selector.Events["ModeEvent"].Invoke();
        selector.PrimaryEngine.Activate();
        phase = "taxi-steering";
        foreach (float command in new[] { .5f,-.5f })
        {
            v.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
            throttle = .08f;
            double start = Planetarium.GetUniversalTime();
            while (v.srfSpeed < 3.5)
            {
                Need(Planetarium.GetUniversalTime()-start < 30 && v.parts.Count == partsExpected,
                     "The orbiter did not reach its low-speed steering test");
                Record(v);
                yield return new WaitForFixedUpdate();
            }
            throttle = .012f;
            float initialHeading = (float)Heading(v);
            wheelSteer = command;
            start = Planetarium.GetUniversalTime();
            while (Planetarium.GetUniversalTime()-start < 2.4)
            {
                Record(v);
                Need(v.parts.Count == partsExpected && Grounded(v,"SmallGearBay")==3 &&
                    Math.Abs(Bank(v)) < 4,"The taxi test requires three grounded tires on flat pavement");
                yield return new WaitForFixedUpdate();
            }
            float change = Mathf.DeltaAngle(initialHeading,(float)Heading(v));
            var tire = nose.part.FindModuleImplementing<ModuleWheelBase>().Wheel;
            Debug.Log(Tag+$"TAXI nose-wheel input {command:F2}, native steering {tire.steerState:F2}, heading change {change:F2} degrees, speed {v.srfSpeed:F1} m/s");
            Need(change*command < -.5f,"The LY-10 wheel steering did not turn to its measured side");
            wheelSteer = 0;
            throttle = 0;
            v.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
            while (v.srfSpeed > .15) yield return new WaitForFixedUpdate();
            yield return new WaitForSeconds(.6f);
        }
        throttle = 0;
        selector.PrimaryEngine.Shutdown();
        v.ActionGroups.SetGroup(KSPActionGroup.Brakes, true);
    }

    static void VerifyCarrierReference(Part carrier, string name = "Pathfinder Carrier")
    {
        var v = carrier.vessel;
        var selected = v.GetReferenceTransformPart();
        var error = Vector3.Angle(carrier.transform.up, v.ReferenceTransform.up);
        Need(v.rootPart.partInfo.name == "famCarrierPylon" && selected == carrier && error < .2,
             $"Carrier reference points away from its fuselage: selected {selected?.partInfo.name}, angle {error:F2}");
        Need(v.vesselName == name && v.vesselType == VesselType.Plane && VesselNaming.FindPriorityNamePart(v) == carrier,
             $"Carrier tracking has stock name {v.vesselName}, type {v.vesselType}, expected {name} as a Plane");
        Debug.Log(Tag + $"CARRIER REFERENCE {selected.partInfo.name}, nose error {error:F3} degrees, navball pitch {Pitch(v):F1}, " +
                  $"stock tracking '{v.vesselName}' ({v.vesselType})");
    }

    IEnumerator CheckCarrierReference(Vessel joined)
    {
        var carrier = FindPart(joined,"famCarrier");
        uint id = carrier.flightID;
        while (!StageManager.CanSeparate) yield return new WaitForFixedUpdate();
        Need(StageManager.CurrentStage == 2, "The reference fixture requires an attached air-launch pylon");
        StageManager.ActivateNextStage();
        yield return new WaitForSeconds(1);
        Need(carrier.vessel != joined, "The stock pylon failed to release");
        VerifyCarrierReference(carrier);
        joined.OnFlyByWire -= Pilot;
        FlightGlobals.ForceSetActiveVessel(carrier.vessel);
        yield return new WaitForFixedUpdate();
        VerifyCarrierReference(carrier);
        var reload = ReloadReference(carrier, id, "pf-reference-check", "Pathfinder Carrier");
        while (reload.MoveNext()) yield return reload.Current;
        carrier = FindPart(FlightGlobals.ActiveVessel,"famCarrier");
        carrier.vesselNaming.vesselName = "Test pilot's carrier";
        GameEvents.onPartVesselNamingChanged.Fire(carrier);
        yield return new WaitForFixedUpdate();
        var custom = ReloadReference(carrier, id, "pf-custom-carrier", "Test pilot's carrier");
        while (custom.MoveNext()) yield return custom.Current;
    }

    IEnumerator ReloadReference(Part carrier, uint id, string file, string name)
    {
        Save(file, carrier.vessel);
        HighLogic.LoadScene(GameScenes.MAINMENU);
        while (HighLogic.LoadedScene != GameScenes.MAINMENU) yield return null;
        yield return new WaitForSecondsRealtime(.7f);
        HighLogic.SaveFolder = SaveName;
        var game = GamePersistence.LoadGame(file, SaveName, true, false);
        HighLogic.CurrentGame = game;
        GamePersistence.UpdateScenarioModules(game);
        GameEvents.onGameStateCreated.Fire(game);
        game.Start();
        float deadline = Time.realtimeSinceStartup + 50;
        while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel == null || FlightGlobals.ActiveVessel.packed)
        {
            Need(Time.realtimeSinceStartup < deadline,"The separated carrier failed to reload");
            if (HighLogic.LoadedSceneIsFlight) DisableTransferPlanner();
            yield return null;
        }
        var reloaded = FindPart(FlightGlobals.ActiveVessel,"famCarrier");
        Need(reloaded.flightID == id, "The carrier reload selected a different vehicle");
        VerifyCarrierReference(reloaded,name);
        Debug.Log(Tag + $"CARRIER RELOAD retained the stock fuselage reference and tracking name '{name}'");
    }

    IEnumerator CarrierClimb(Vessel v, bool savedClimb)
    {
        v.ActionGroups.SetGroup(KSPActionGroup.Gear, false);
        phase = "carrier-climb";
        while (v.altitude < 4200)
        {
            Check(v, 560);
            if (!savedClimb && v.altitude >= 1000)
            {
                Need(v.FindPartModulesImplementing<ModuleWheels.ModuleWheelDeployment>().All(w => w.position < .02f),
                     "The carrier gear failed to retract after liftoff");
                Save("pf-carrier-climb", v);
                savedClimb = true;
                if (stopAfter == "climb")
                {
                    yield break;
                }
            }
            throttle = Mathf.Clamp((float)(.74 + (189 - v.srfSpeed) * .006), .42f, .98f);
            PitchTo(v, v.srfSpeed < 110 ? 9 : 15, East(v));
            yield return new WaitForFixedUpdate();
        }
    }

    IEnumerator ReleaseToLanding(Vessel v, int orbiterParts)
    {
        var carrier = FindPart(v, "famCarrier");
        var selector = FindPart(v, "famPathfinderDrive").FindModuleImplementing<MultiModeEngine>();
        var drive = selector.SecondaryEngine;
        phase = "release-setup";
        double leveling = Planetarium.GetUniversalTime();
        // Keep a few degrees of positive incidence so the detached delta continues carrying its own weight.
        while (v.srfSpeed < 155 || Pitch(v) < 4 || Pitch(v) > 11 || v.verticalSpeed > 18)
        {
            Check(v, 650);
            Need(Planetarium.GetUniversalTime() - leveling < 80, "The carrier could not establish level air launch");
            throttle = Mathf.Clamp((float)(.62 + (182-v.srfSpeed)*.007),.40f,.90f);
            PitchTo(v, 7.5, East(v));
            yield return new WaitForFixedUpdate();
        }
        var jets = v.FindPartModulesImplementing<ModuleEngines>().Where(m => m.part.partInfo.name == "famCarrierTurbofan").ToArray();
        throttle = FlightInputHandler.state.mainThrottle = 0;
        while (jets.Sum(e => e.finalThrust) > 60)
        {
            Check(v, 650);
            PitchTo(v, 8, East(v));
            yield return new WaitForFixedUpdate();
        }
        double attack;
        do
        {
            Check(v, 650);
            Need(Planetarium.GetUniversalTime() - leveling < 105, "The combined aircraft did not reach its release incidence");
            double flightPath = Math.Asin(v.verticalSpeed / Math.Max(1,v.srfSpeed)) * 180 / Math.PI;
            // Raise the nose gently on the idle coast so the orbiter can lift clear before the stack slows.
            double releasePitch = v.srfSpeed > 195 ? 8 : Math.Max(8,Math.Min(14,flightPath+8));
            PitchTo(v, releasePitch, East(v));
            yield return new WaitForFixedUpdate();
            attack = Pitch(v) - Math.Asin(v.verticalSpeed / Math.Max(1,v.srfSpeed)) * 180 / Math.PI;
        } while (attack < 3.5 || Pitch(v) < 3);
        Need(!drive.EngineIgnited && StageManager.CanSeparate && StageManager.CurrentStage == 2 &&
             Math.Abs(Bank(v)) < 12, "The mounted orbiter must reach a stable, powered air-launch condition");
        Save("pf-pre-release", v);
        phase = "release";
        var mast = FindPart(v, "famCarrierPylon");
        var mastTop = mast.FindAttachNode("top");
        var belly = v.rootPart.FindAttachNode("belly");
        var separator = mast.FindModuleImplementing<ModuleDecouple>();
        foreach (var piece in v.parts)
        {
            var reporter = piece.gameObject.AddComponent<PathfinderContactReporter>();
            reporter.part = piece;
            var ancestor = piece;
            while (ancestor != null && ancestor != mast) ancestor = ancestor.parent;
            reporter.onCarrier = ancestor == mast;
        }
        var ejection = v.rootPart.transform.InverseTransformDirection(-mast.partTransform.TransformDirection(separator.explosiveDir));
        Debug.Log(Tag + $"PYLON rated {separator.ejectionForce:F0}, {separator.ejectionForcePercent:F0}%, direction {separator.explosiveDir}, " +
                  $"orbiter-local impulse {ejection.ToString("F2")}, initial mount distance " +
                  $"{Vector3.Distance(v.rootPart.transform.TransformPoint(belly.position), mast.transform.TransformPoint(mastTop.position)):F3} m");
        PathfinderContactReporter.releaseTime = Planetarium.GetUniversalTime();
        StageManager.ActivateNextStage();
        yield return new WaitForFixedUpdate();
        double release = Planetarium.GetUniversalTime();
        partsExpected = orbiterParts;
        double nextGap = release;
        double clearance = 0;
        double forward = 0;
        do
        {
            Check(v, 580);
            if (Planetarium.GetUniversalTime() >= nextGap)
            {
                nextGap += Planetarium.GetUniversalTime() - release < 1 ? .1 : .5;
                var offset = v.rootPart.transform.InverseTransformDirection(v.rootPart.transform.TransformPoint(belly.position) -
                                                                           mast.transform.TransformPoint(mastTop.position));
                var normal = mast.transform.TransformDirection(mastTop.orientation);
                clearance = Vector3.Dot(v.rootPart.transform.TransformDirection(offset), normal);
                forward = offset.y;
                var speed = v.rootPart.transform.InverseTransformDirection((Vector3)(v.srf_velocity - carrier.vessel.srf_velocity));
                Debug.Log(Tag + $"MOUNT t={Planetarium.GetUniversalTime()-release:F1} xyz {offset.ToString("F2")}, relative m/s {speed.ToString("F2")}," +
                          $" carrier {carrier.vessel.parts.Count} parts, pitch {Pitch(carrier.vessel):F1}");
            }
            // A hard pull immediately after release drives both large elevons upward.
            // Limit their downforce until the orbiter has risen clear of the saddle.
            PitchTo(v, 5, East(v));
            stick.x = Mathf.Clamp(stick.x, -.18f, .18f);
            yield return new WaitForFixedUpdate();
        } while (Planetarium.GetUniversalTime() - release < 1 || !StageManager.CanSeparate ||
                 ((clearance < .85 || (forward < -.25 && clearance < 2.5)) && Planetarium.GetUniversalTime() - release < 5));
        double gap = Vector3d.Distance(v.CoM, carrier.vessel.CoM);
        Need(!PathfinderContactReporter.airframesTouched, "The airframes touched during stock pylon separation");
        var direction = mast.transform.TransformDirection(mastTop.orientation);
        clearance = Vector3.Dot(v.rootPart.transform.TransformPoint(belly.position) -
                                mast.transform.TransformPoint(mastTop.position), direction);
        Debug.Log(Tag + $"RELEASE: two vessels, centers {gap:F1} m apart, {clearance:F2} m between mounting planes " +
                  $"after {Planetarium.GetUniversalTime() - release:F1} s");
        Need(carrier.vessel != v && mast.vessel == carrier.vessel && clearance > .65 && (forward > -.4 || clearance > 2.5) &&
             !drive.EngineIgnited && StageManager.CurrentStage == 1,
             "The pylon mounting planes did not physically clear before igniting the shoulder jets");
        Save("pf-separated", v);
        var flight = FlyDetached(v, false);
        while (flight.MoveNext()) yield return flight.Current;
    }

    IEnumerator FlyDetached(Vessel v, bool jetBurn)
    {
        var selector = FindPart(v,"famPathfinderDrive").FindModuleImplementing<MultiModeEngine>();
        if (!jetBurn)
        {
            while (!StageManager.CanSeparate) yield return new WaitForFixedUpdate();
            Need(StageManager.CurrentStage == 1, "The detached Pathfinder must retain a separate engine ignition stage");
            StageManager.ActivateNextStage();
        }
        else Need(selector.runningPrimary && selector.PrimaryEngine.EngineIgnited,
                  "An atmospheric checkpoint requires both shoulder engines running");
        throttle = FlightInputHandler.state.mainThrottle = 1;
        var atmospheric = AtmosphericAscent(v, selector);
        while (atmospheric.MoveNext()) yield return atmospheric.Current;
        var orbital = NuclearToLanding(v);
        while (orbital.MoveNext()) yield return orbital.Current;
    }

    IEnumerator NuclearToLanding(Vessel v)
    {
        var selector = FindPart(v,"famPathfinderDrive").FindModuleImplementing<MultiModeEngine>();
        var drive = selector.SecondaryEngine;
        phase = "orbiter-ascent";
        throttle = FlightInputHandler.state.mainThrottle = 1;
        double engineStart = Planetarium.GetUniversalTime();
        while (v.orbit.ApA < OrbitHeight)
        {
            Check(v, 900);
            if (Planetarium.GetUniversalTime() - engineStart > 2) Need(drive.EngineIgnited, "Orbiter drive failed to ignite");
            double target = v.altitude < 17000 ? 37 : Mathf.Lerp(37, 13, Mathf.InverseLerp(17000, 50000, (float)v.altitude));
            PitchTo(v, target, East(v));
            yield return new WaitForFixedUpdate();
        }
        phase = "circularize";
        bool savedBurn = false;
        while (v.orbit.PeA < v.mainBody.atmosphereDepth + 500)
        {
            Check(v, 1400);
            if (!savedBurn && v.altitude > v.mainBody.atmosphereDepth && drive.finalThrust > 30)
            {
                Save("pf-vacuum-burn", v);
                savedBurn = true;
            }
            double speed = Math.Sqrt(v.mainBody.gravParameter / (v.mainBody.Radius + OrbitHeight));
            var horizontal = Vector3d.Exclude(Up(v), v.obt_velocity);
            double deficit = speed - horizontal.magnitude;
            double acceleration = drive.maxThrust / v.GetTotalMass();
            bool burn = v.orbit.timeToAp <= Math.Max(4, .59 * deficit / acceleration + 3) || v.verticalSpeed < 0;
            throttle = burn ? Mathf.Clamp((float)(deficit / (1.5 * acceleration)), .05f, 1) : 0;
            Point(v, horizontal.normalized, false);
            yield return new WaitForFixedUpdate();
        }
        throttle = FlightInputHandler.state.mainThrottle = 0;
        Debug.Log(Tag + $"ORBIT {v.orbit.PeA:F0} x {v.orbit.ApA:F0} m; " +
                  $"{v.rootPart.Resources.Get("LiquidFuel").amount:F1} LiquidFuel");
        VerifyDepotReserves(v);
        Save("pf-orbit", v);
        var vacuumCheck = VacuumJetCheck(v, selector);
        while (vacuumCheck.MoveNext()) yield return vacuumCheck.Current;
        if (stopAfter == "orbit") yield break;
        if (payloadDemo)
        {
            var deployment = DeployRelay(v);
            while (deployment.MoveNext()) yield return deployment.Current;
        }
        if(!string.IsNullOrEmpty(escortMode))
        {
            var escort=EscortNavigation(v,"pf-orbit");
            while(escort.MoveNext())yield return escort.Current;
            yield break;
        }
        var departure = Deorbit(v);
        while (departure.MoveNext()) yield return departure.Current;
        var landing = Land(v);
        while (landing.MoveNext()) yield return landing.Current;
    }

    IEnumerator Fly()
    {
        while (FindObjectOfType<MainMenu>() == null) yield return null;
        // The stock menu populates its scenario list after it first appears.
        // Starting a game earlier lets that deferred setup overwrite the loaded mission's modules.
        yield return new WaitForSecondsRealtime(4);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string resume = Environment.GetEnvironmentVariable("FAM_PATHFINDER_RESUME");
        escortMode = Environment.GetEnvironmentVariable("FAM_PATHFINDER_ESCORT");
        if (escortMode=="mission" && string.IsNullOrEmpty(resume)) resume="escort-scenario";
        handling = Environment.GetEnvironmentVariable("FAM_PATHFINDER_HANDLING");
        if (handling == "orbit") resume = "handling-orbit";
        bool steeringCheck = resume == "steering-check";
        if (!string.IsNullOrEmpty(resume) && !steeringCheck)
        {
            HighLogic.SaveFolder = SaveName;
            bool fixture = resume == "approach-fixture";
            bool referenceCheck = resume == "carrier-reference";
            var saved = GamePersistence.LoadGame(fixture ? "pf-orbit" : referenceCheck ? "pf-mid-climb" : resume, SaveName, true, false);
            Need(saved != null, "The requested local flight checkpoint is missing");
            HighLogic.CurrentGame = saved;
            GamePersistence.UpdateScenarioModules(saved);
            GameEvents.onGameStateCreated.Fire(saved);
            GamePersistence.SaveGame(saved, "persistent", SaveName, SaveMode.OVERWRITE);
            saved.Start();
            while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel == null || FlightGlobals.ActiveVessel.packed)
            {
                if (HighLogic.LoadedSceneIsFlight) DisableTransferPlanner();
                yield return null;
            }
            var orbiter = FlightGlobals.ActiveVessel;
            DisableTransferPlanner();
            Need(orbiter.rootPart.partInfo.name == "famPathfinder" && ((resume != "pf-orbit" && !fixture) || orbiter.orbit.PeA > 70000),
                 "The requested checkpoint does not contain its expected Pathfinder flight state");
            partsExpected = orbiter.parts.Count;
            runwayLat = -.0486; runwayLon = -74.72447; runwayAltitude = 70;
            if (resume=="escort-scenario")
            {
                Need(FlightGlobals.Vessels.Any(ship=>ship.vesselName=="Sea Dragon 17"),
                     "The packaged escort scenario must contain the independent Sea Dragon 17");
                int orbiterCount=ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath,"Ships","SPH","FAM S2 - Pathfinder Orbiter.craft")).GetNodes("PART").Length;
                var scenarioSortie=FlyLaunchedStack(orbiter,orbiterCount,false);
                while(scenarioSortie.MoveNext())yield return scenarioSortie.Current;
                yield break;
            }
            OpenTelemetry("return-" + resume + ".tsv");
            orbiter.OnFlyByWire += Pilot;
            if (handling == "orbit")
            {
                var measured = OrbitalHandling(orbiter);
                while (measured.MoveNext()) yield return measured.Current;
                orbiter.OnFlyByWire -= Pilot;
                yield break;
            }
            if (referenceCheck)
            {
                var reference = CheckCarrierReference(orbiter);
                while (reference.MoveNext()) yield return reference.Current;
                yield break;
            }
            if (resume == "pf-separated" || resume == "pf-airbreathing")
            {
                var continuation = FlyDetached(orbiter, resume == "pf-airbreathing");
                while (continuation.MoveNext()) yield return continuation.Current;
                orbiter.OnFlyByWire -= Pilot;
                yield break;
            }
            if (resume == "pf-nuclear-ascent")
            {
                var continuation = NuclearToLanding(orbiter);
                while (continuation.MoveNext()) yield return continuation.Current;
                orbiter.OnFlyByWire -= Pilot;
                yield break;
            }
            if (resume == "pf-pre-release" || resume == "pf-carrier-climb" || resume == "pf-mid-climb")
            {
                if (resume != "pf-pre-release")
                {
                    var continuing = CarrierClimb(orbiter, true);
                    while (continuing.MoveNext()) yield return continuing.Current;
                }
                var ship = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath, "Ships", "SPH", "FAM S2 - Pathfinder Orbiter.craft"));
                var resumedFlight = ReleaseToLanding(orbiter, ship.GetNodes("PART").Length);
                while (resumedFlight.MoveNext()) yield return resumedFlight.Current;
                orbiter.OnFlyByWire -= Pilot;
                yield break;
            }
            if (payloadDemo && resume == "pf-orbit")
            {
                var resumedDeployment = DeployRelay(orbiter);
                while (resumedDeployment.MoveNext()) yield return resumedDeployment.Current;
                if (stopAfter=="payload-release")
                {
                    orbiter.OnFlyByWire -= Pilot;
                    yield break;
                }
            }
            if (fixture || resume == "pf-orbit")
            {
                if(!string.IsNullOrEmpty(escortMode) && !fixture)
                {
                    var escort=EscortNavigation(orbiter,resume);
                    while(escort.MoveNext())yield return escort.Current;
                    orbiter.OnFlyByWire-=Pilot;
                    yield break;
                }
                var startup = fixture ? PlaceApproach(orbiter) : Deorbit(orbiter);
                while (startup.MoveNext()) yield return startup.Current;
            }
            if(!string.IsNullOrEmpty(escortMode) && (resume=="pf-escort-contact" || resume.StartsWith("pf-mun-") || resume.StartsWith("pf-kerbin-")))
            {
                var escort=EscortNavigation(orbiter,resume);
                while(escort.MoveNext())yield return escort.Current;
                orbiter.OnFlyByWire-=Pilot;
                yield break;
            }
            var approach = Land(orbiter, fixture || resume == "pf-fixture-final" || resume == "pf-fixture-flare");
            while (approach.MoveNext()) yield return approach.Current;
            orbiter.OnFlyByWire -= Pilot;
            yield break;
        }
        var stockSettings = GameParameters.GetDefaultParameters(Game.Modes.SANDBOX, GameParameters.Preset.Normal);
        var game = GamePersistence.CreateNewGame(SaveName, Game.Modes.SANDBOX, stockSettings,
            "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.None);
        HighLogic.CurrentGame = game;
        GameEvents.onGameNewStart.Fire();
        game.Start();
        while (HighLogic.LoadedScene != GameScenes.SPACECENTER || SpaceCenter.Instance == null) yield return null;
        yield return new WaitForSecondsRealtime(1);
        string folder = Path.Combine(KSPUtil.ApplicationRootPath, "Ships", "SPH");
        string variant = Environment.GetEnvironmentVariable("FAM_PATHFINDER_CRAFT") ?? "Air Launch";
        string composite = Path.Combine(folder, "FAM S2 - Pathfinder " + variant + ".craft");
        string orbiterFile = Path.Combine(folder, "FAM S2 - Pathfinder Orbiter.craft");
        int orbiterParts = 0;
        foreach (string file in (steeringCheck ? new[] { orbiterFile } : new[] { orbiterFile, composite }).Distinct())
        {
            if (file == orbiterFile) EditorDriver.StartAndLoadVessel(file, EditorFacility.SPH);
            else EditorLogic.LoadShipFromFile(file);
            string expected = Path.GetFileNameWithoutExtension(file);
            float deadline = Time.realtimeSinceStartup + 75;
            while (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null || EditorLogic.fetch.ship == null ||
                   EditorLogic.fetch.ship.shipName != expected || EditorLogic.fetch.ship.parts.Count == 0)
            {
                Need(Time.realtimeSinceStartup < deadline, "The stock SPH failed to open " + file);
                yield return null;
            }
            var craft = EditorLogic.fetch.ship;
            Need(EditorDriver.editorFacility == EditorFacility.SPH && craft.parts.Count >= 8 &&
                 craft.parts[0].partInfo.name == (file == composite && handling == "carrier" ? "famCarrier" : "famPathfinder"),
                 "Unexpected SPH assembly for " + file);
            if (file == composite) partsExpected = craft.parts.Count; else orbiterParts = craft.parts.Count;
            Debug.Log(Tag + $"SPH loaded {craft.shipName} as {craft.parts.Count} parts");
            yield return null;
        }
        var launchFile = steeringCheck ? orbiterFile : composite;
        var manifest = VesselCrewManifest.FromConfigNode(ConfigNode.Load(launchFile));
        if (handling != "carrier")
        {
            var flightDeck = manifest.GetCrewableParts().Single();
            var pilots = game.CrewRoster.Crew.Take(2).ToArray();
            Need(pilots.Length == 2, "The flight requires two available crew");
            for (int seat = 0; seat < pilots.Length; seat++) flightDeck.AddCrewToSeat(pilots[seat], seat);
        }
        FlightDriver.StartWithNewLaunch(launchFile, "Squad/Flags/default", "Runway", manifest);
        while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel == null ||
               FlightGlobals.ActiveVessel.packed || StageManager.CurrentStage <= 0) yield return null;
        var v = FlightGlobals.ActiveVessel;
        var sortie=FlyLaunchedStack(v,orbiterParts,steeringCheck);
        while(sortie.MoveNext())yield return sortie.Current;
    }

    IEnumerator FlyLaunchedStack(Vessel v,int orbiterParts,bool steeringCheck)
    {
        DisableTransferPlanner();
        Debug.Log(Tag+$"INITIAL RUNWAY {v.parts.Count} parts, pitch {Pitch(v):F2}, bank {Bank(v):F2}, heading {Heading(v):F2}, " +
                  $"surface speed {v.srfSpeed:F2}, radar height {v.radarAltitude:F2}, root ASL {v.mainBody.GetAltitude(v.rootPart.transform.position):F2}");
        foreach (var tire in v.FindPartModulesImplementing<ModuleWheelBase>().Where(w=>IsWheel(w.part,"GearSmall")))
        {
            var geometry=tire.Wheel;
            if (geometry!=null)
                Debug.Log(Tag+$"INITIAL STRUT {tire.part.partInfo.name} up {Vector3.Angle(geometry.transform.up,(Vector3)Up(v)):F1} deg, " +
                          $"wheel center {v.mainBody.GetAltitude(geometry.WheelCenter):F2} m ASL");
        }
        v.ActionGroups.SetGroup(KSPActionGroup.Brakes, true);
        yield return new WaitForSeconds(7);
        if (!string.IsNullOrEmpty(handling))
        {
            OpenTelemetry("handling.tsv");
            v.OnFlyByWire += Pilot;
            var measured = AtmosphericHandling(v);
            while (measured.MoveNext()) yield return measured.Current;
            v.OnFlyByWire -= Pilot;
            yield break;
        }
        VerifyLandingGear(v);
        InspectRunway(v);
        if (steeringCheck)
        {
            partsExpected = orbiterParts;
            OpenTelemetry("steering-check.tsv");
            v.OnFlyByWire += Pilot;
            var steering = CheckWheelSteering(v);
            while (steering.MoveNext()) yield return steering.Current;
            v.OnFlyByWire -= Pilot;
            yield break;
        }
        OpenTelemetry("flight.tsv");
        phase = "runway";
        started = Planetarium.GetUniversalTime();
        Check(v, 30);
        Debug.Log(Tag + $"RUNWAY {v.landedAt} {v.situation} at {v.latitude:F5}, {v.longitude:F5}; " +
                  $"pitch {Pitch(v):F2}, bank {Bank(v):F2}, heading {Heading(v):F2}; wheels {Grounded(v, "GearSmall")}; " +
                  $"crew {v.GetCrewCount()}, stage {StageManager.CurrentStage}");
        foreach (var wheel in v.FindPartModulesImplementing<ModuleWheelBase>())
        {
            var deploy = wheel.part.FindModuleImplementing<ModuleWheels.ModuleWheelDeployment>();
            var hub = wheel.Wheel.WheelCenter;
            Debug.Log(Tag + $"wheel {wheel.part.partInfo.name} height {v.mainBody.GetAltitude(hub)-v.terrainAltitude:F2}, " +
                      $"grounded {wheel.isGrounded}/{wheel.Wheel.IsGrounded}, deployment {deploy.position} {deploy.stateString}, " +
                      $"collider {wheel.Wheel.isActiveAndEnabled}, root-local hub {v.rootPart.transform.InverseTransformPoint(hub).ToString("F2")}");
        }
        Debug.Log(Tag + "ground contacts: " + string.Join(", ", v.GroundContacts.Where(p => p != null).Select(p => p.partInfo.name).ToArray()));
        Need(v.IsControllable && v.GetCrewCount() == 2 && Math.Abs(Mathf.DeltaAngle((float)Heading(v), 90)) < 8 &&
             Math.Abs(Pitch(v)) < 12 && Math.Abs(Bank(v)) < 10 && Grounded(v, "GearSmall") == 5,
             "The complete carrier must sit upright facing east on its deployed runway wheels");
        runwayLat = v.latitude; runwayLon = v.longitude; runwayAltitude = v.altitude - v.radarAltitude;
        runwayStart = v.mainBody.GetRelSurfacePosition(runwayLat, runwayLon, 0);
        Save("pf-runway", v);
        if (Environment.GetEnvironmentVariable("FAM_PATHFINDER_WHEEL_CAPTURE") == "1")
        {
            var photos = PhotographNoseGear(v);
            while (photos.MoveNext()) yield return photos.Current;
        }
        if (stopAfter == "runway") yield break;
        v.OnFlyByWire += Pilot;
        v.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
        v.Autopilot.Disable();
        var selector = FindPart(v, "famPathfinderDrive").FindModuleImplementing<MultiModeEngine>();
        VerifyDrive(v, selector);
        var drive = selector.SecondaryEngine;
        var jets = v.FindPartModulesImplementing<ModuleEngines>().Where(m => m.part.partInfo.name == "famCarrierTurbofan").ToArray();
        Need(jets.Length == 4 && !drive.EngineIgnited && StageManager.CurrentStage == 3, "Check the three SPH stages and four 1620 kN carrier engines");
        VerifyPods(v, jets);
        throttle = FlightInputHandler.state.mainThrottle = 1;
        StageManager.ActivateNextStage();
        v.ActionGroups.SetGroup(KSPActionGroup.Brakes, false);
        bool sawCarrierWheels = Grounded(v, "GearSmall") >= 2;
        phase = "takeoff";
        while (v.altitude < runwayAltitude + 35)
        {
            Check(v, 170);
            if (Grounded(v, "GearSmall") >= 2) sawCarrierWheels = true;
            PitchTo(v, v.srfSpeed < 58 ? .5 : 10, East(v));
            yield return new WaitForFixedUpdate();
        }
        Need(sawCarrierWheels && jets.All(j => j.EngineIgnited) && Grounded(v, "GearSmall") == 0 && v.verticalSpeed > 0,
             "Carrier did not take off under jet thrust");
        Debug.Log(Tag + $"LIFTOFF {v.srfSpeed:F1} m/s, climb {v.verticalSpeed:F1} m/s, runway ground range " +
                  $"{(v.mainBody.GetRelSurfacePosition(v.latitude, v.longitude, 0) - runwayStart).magnitude:F0} m");
        Save("pf-carrier-takeoff", v);
        var climbing = CarrierClimb(v, false);
        while (climbing.MoveNext()) yield return climbing.Current;
        if (stopAfter == "climb")
        {
            v.OnFlyByWire -= Pilot;
            yield break;
        }
        var remainder = ReleaseToLanding(v, orbiterParts);
        while (remainder.MoveNext()) yield return remainder.Current;
        v.OnFlyByWire -= Pilot;
    }
}
