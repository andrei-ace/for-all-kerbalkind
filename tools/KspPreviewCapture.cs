using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Expansions.Serenity;
using KSP.UI;
using KSP.UI.Screens;
using ModuleWheels;
using UnityEngine;

// The capture launcher supplies this manifest only in its disposable copy of the game.
[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public sealed class KspPreviewCapture : MonoBehaviour
{
    private const string ManifestVariable = "FAM_PREVIEW_MANIFEST";
    private static readonly WaitForEndOfFrame EndOfFrame = new WaitForEndOfFrame();

    private IEnumerator Start()
    {
        var manifest = Environment.GetEnvironmentVariable(ManifestVariable);
        if (string.IsNullOrEmpty(manifest))
            yield break;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground = true;
        GameSettings.INFLIGHT_HIGHLIGHT = false;
        GameSettings.HIGHLIGHT_FX = false;
        var output = Path.GetDirectoryName(manifest);
        var recording = Record(manifest, output);
        while (true)
        {
            object next;
            try
            {
                if (!recording.MoveNext())
                    break;
                next = recording.Current;
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(output, "capture-error.txt"), error.ToString());
                Debug.LogException(error);
                Application.Quit(1);
                yield break;
            }
            yield return next;
        }
        File.WriteAllText(Path.Combine(output, "capture-complete.txt"), "KSP captured every requested shot.\n");
        Application.Quit();
    }

    private static IEnumerator Record(string manifest, string output)
    {
        var plan = ConfigNode.Load(manifest).GetNode("CAPTURE");
        var saveFolder = plan.GetValue("saveFolder");
        bool expansion = plan.GetValue("season") == "2";
        int fps = int.Parse(plan.GetValue("fps"), CultureInfo.InvariantCulture);
        var failures = new List<Exception>();
        Camera.CameraCallback renderLens = null;
        foreach (var shot in plan.GetNodes("SHOT"))
        {
            var recording = RecordShot(shot);
            while (true)
            {
                object step;
                try
                {
                    if (!recording.MoveNext()) break;
                    step = recording.Current;
                }
                catch (Exception failure)
                {
                    var error = new InvalidOperationException("Capture failed for " + shot.GetValue("name"), failure);
                    failures.Add(error);
                    Debug.LogException(error);
                    break;
                }
                yield return step;
            }
            if (renderLens != null)
            {
                Camera.onPreCull -= renderLens;
                renderLens = null;
            }
        }
        if (failures.Count > 0) throw new AggregateException(failures);

        IEnumerator RecordShot(ConfigNode shot)
        {
            var name = shot.GetValue("name");
            var focusId = Guid.Parse(shot.GetValue("focusId"));
            var partnerName = shot.GetValue("partner");
            var action = shot.GetValue("action");
            int frames = int.Parse(shot.GetValue("frames"), CultureInfo.InvariantCulture);
            float distance = float.Parse(shot.GetValue("distance"), CultureInfo.InvariantCulture);
            float heading = float.Parse(shot.GetValue("heading"), CultureInfo.InvariantCulture);
            float elevation = float.Parse(shot.GetValue("elevation"), CultureInfo.InvariantCulture);
            bool sunlitSurface = bool.Parse(shot.GetValue("sunlitSurface"));
            var folder = Path.Combine(output, "frames", name);
            Directory.CreateDirectory(folder);

            Time.captureFramerate = 0;
            if (HighLogic.LoadedScene != GameScenes.MAINMENU)
            {
                HighLogic.LoadScene(GameScenes.MAINMENU);
                yield return new WaitUntil(() => HighLogic.LoadedScene == GameScenes.MAINMENU);
                yield return new WaitForSecondsRealtime(0.7f);
            }
            HighLogic.SaveFolder = saveFolder;
            var save = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath, "saves", saveFolder, name + ".sfs"));
            var game = GamePersistence.LoadGameCfg(save, saveFolder, true, false);
            if (game == null)
                throw new InvalidDataException("KSP could not read " + name);
            HighLogic.CurrentGame = game;
            GamePersistence.UpdateScenarioModules(game);
            GameEvents.onGameStateCreated.Fire(game);
            GamePersistence.SaveGame(game, "persistent", saveFolder, SaveMode.OVERWRITE);
            Debug.Log("[FAM Preview] Loading " + name);
            game.Start();

            float deadline = Time.realtimeSinceStartup + 45;
            while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightCamera.fetch == null ||
                   FlightGlobals.ActiveVessel == null || FlightGlobals.ActiveVessel.id != focusId ||
                   FlightGlobals.ActiveVessel.packed)
            {
                if (Time.realtimeSinceStartup > deadline)
                    throw new TimeoutException("Waiting for the loaded craft in " + name);
                yield return null;
            }

            var vessel = FlightGlobals.ActiveVessel;
            if (action == "repair")
            {
                if (!vessel.isEVA) throw new InvalidOperationException("The breaker shot must start on the flown EVA rescuer");
                Vessel annex = null;
                while (annex == null)
                {
                    annex = FlightGlobals.VesselsLoaded.SingleOrDefault(v => !v.packed && v.rootPart?.partInfo.name=="famAnnex");
                    if (Time.realtimeSinceStartup>deadline) throw new TimeoutException("Waiting for the rescuer's annex");
                    if (annex == null) yield return new WaitForFixedUpdate();
                }
                vessel = annex;
            }
            Vessel partner = null;
            if (action == "landed-ferry")
            {
                FlightDriver.SetPause(false,false);
                var feet = vessel.FindPartModulesImplementing<ModuleWheelBase>().Where(w => w.part.partInfo.name == "miniLandingLeg").ToArray();
                float settleDeadline = Time.realtimeSinceStartup + 20;
                while ((!vessel.Landed || vessel.srfSpeed > .2 || feet.Any(w => !w.Wheel.IsGrounded)) &&
                       Time.realtimeSinceStartup < settleDeadline) yield return new WaitForFixedUpdate();
                var radial = (Vector3)vessel.mainBody.GetSurfaceNVector(vessel.latitude,vessel.longitude);
                var north = Vector3.ProjectOnPlane(vessel.mainBody.transform.up, radial).normalized;
                var east = Vector3.Cross(north, radial).normalized;
                var hatch = Vector3.ProjectOnPlane(vessel.rootPart.airlock.position - vessel.rootPart.transform.position, radial).normalized;
                var bearing = new Vector2(Vector3.Dot(hatch,north),Vector3.Dot(hatch,east));
                float landingLight = HatchLighting(vessel,bearing,0);
                float best = landingLight;
                for (int angle=2; angle<360; angle+=2)
                    best = Mathf.Max(best,HatchLighting(vessel,bearing,angle));
                double landedUT = Planetarium.GetUniversalTime();
                if (best > landingLight + .12f)
                {
                    if (!vessel.Landed) throw new InvalidOperationException("The LSAM is not parked for its ground portrait");
                    float warpDeadline = Time.realtimeSinceStartup + 120;
                    float readAt = 0;
                    while (HatchLighting(vessel,bearing,0) < best - .075f)
                    {
                        if (Time.realtimeSinceStartup >= readAt)
                        {
                            if (TimeWarp.CurrentRateIndex == 0) TimeWarp.SetRate(6,true);
                            Debug.Log($"[FAM Preview] Surface coast UT {Planetarium.GetUniversalTime():F1}, rate {TimeWarp.CurrentRateIndex}, "+
                                      $"hatch {HatchLighting(vessel,bearing,0):F2}/{best:F2}, Sun {SurfaceSunElevation(vessel):F1} degrees");
                            readAt = Time.realtimeSinceStartup + 3;
                        }
                        if (Time.realtimeSinceStartup > warpDeadline ||
                            Planetarium.GetUniversalTime() > landedUT + vessel.mainBody.rotationPeriod * 1.15)
                            throw new TimeoutException("Waiting for daylight on the landed LSAM boarding side");
                        yield return null;
                    }
                    TimeWarp.SetRate(0,true);
                    while (vessel.packed || TimeWarp.CurrentRateIndex != 0) yield return null;
                    yield return new WaitForFixedUpdate();
                }
                Debug.Log($"[FAM Preview] LSAM boarding light {landingLight:F2} to {HatchLighting(vessel,bearing,0):F2}, "+
                          $"Sun {SurfaceSunElevation(vessel):F1} degrees; landed UT {landedUT:F1} to {Planetarium.GetUniversalTime():F1}");
            }
            if (action == "runway-recovery")
            {
                if (!vessel.Landed || vessel.GetCrewCount() != 2 ||
                    (vessel.landedAt ?? "").IndexOf("Runway", StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidOperationException("The escort return shot requires both pilots landed on the KSC runway");
                double landingUT = Planetarium.GetUniversalTime();
                float landingSun = SurfaceSunElevation(vessel);
                if (landingSun < 22)
                {
                    TimeWarp.SetRate(5, true);
                    float warpDeadline = Time.realtimeSinceStartup + 90;
                    while (SurfaceSunElevation(vessel) < 22)
                    {
                        if (Time.realtimeSinceStartup > warpDeadline ||
                            Planetarium.GetUniversalTime() > landingUT + vessel.mainBody.rotationPeriod * 1.05)
                            throw new TimeoutException("Waiting on the runway for daylight");
                        yield return null;
                    }
                    TimeWarp.SetRate(0, true);
                    while (vessel.packed || TimeWarp.CurrentRateIndex != 0) yield return null;
                    yield return new WaitForFixedUpdate();
                }
                if (!vessel.Landed || (vessel.landedAt ?? "").IndexOf("Runway",StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidOperationException("The recovered orbiter left the runway before photography");
                Debug.Log($"[FAM Preview] Runway UT {landingUT:F1} to {Planetarium.GetUniversalTime():F1}, " +
                          $"Sun {landingSun:F1} to {SurfaceSunElevation(vessel):F1} degrees; " +
                          $"{vessel.id}, {vessel.GetCrewCount()} crew, landed at {vessel.landedAt}");
            }
            if (!string.IsNullOrEmpty(partnerName))
            {
                while ((partner = FlightGlobals.Vessels.FirstOrDefault(v =>
                           v.vesselName == partnerName && v.loaded && !v.packed)) == null)
                {
                    if (Time.realtimeSinceStartup > deadline)
                        throw new TimeoutException("Waiting for " + partnerName);
                    yield return null;
                }
                if (action == "escort")
                {
                    double separation = (vessel.CoM-partner.CoM).magnitude;
                    if (vessel.mainBody.bodyName != "Mun" || partner.mainBody!=vessel.mainBody || partner==vessel ||
                        vessel.situation != Vessel.Situations.ORBITING || partner.situation != Vessel.Situations.ORBITING ||
                        partner.GetCrewCount()!=0 || !partner.parts.Any(p=>p.partInfo.name=="famSeaUpperTank") ||
                        !vessel.parts.Any(p=>p.partInfo.name=="famPathfinder"))
                        throw new InvalidOperationException("The Mun escort requires separate Pathfinder and uncrewed Sea Dragon 17 in orbit");
                    var sunlight=(Vector3)(Planetarium.fetch.Sun.position-vessel.GetWorldPos3D()).normalized;
                    float sunElevation=90-Vector3.Angle(Up(vessel),sunlight);
                    Debug.Log($"[FAM Preview] Mun escort UT {Planetarium.GetUniversalTime():F1}: " +
                              $"{vessel.id} with {vessel.GetCrewCount()} aboard, {partner.id} uncrewed, " +
                              $"{vessel.altitude:F0} m ASL, {separation:F1} m apart, relative speed " +
                              $"{(vessel.obt_velocity-partner.obt_velocity).magnitude:F2} m/s, Sun {sunElevation:F1} degrees");
                }
                else
                {
                    var axis = (Vector3)(partner.GetWorldPos3D() - vessel.GetWorldPos3D()).normalized;
                    if (action == "soft-dock")
                    {
                        // For the filmed terminal approach, light the shared adapter in profile.
                        // Both ports have the same roll, with transverse motion along this axis.
                        var daylight = (Vector3)(Planetarium.fetch.Sun.position - vessel.GetWorldPos3D()).normalized;
                        axis = Vector3.Cross(Up(vessel), daylight).normalized;
                        var solarElevation = 90f - Vector3.Angle(Up(vessel), daylight);
                        Debug.Log($"[FAM Preview] Docking daylight elevation {solarElevation:F1} degrees");
                    }
                    var portUp = Vector3.ProjectOnPlane(Up(vessel), axis).normalized;
                    FaceDockingPort(vessel, axis, portUp);
                    FaceDockingPort(partner, -axis, portUp);
                    yield return new WaitForFixedUpdate();
                    yield return null;
                    var offset = DockingPort(vessel).position + (action=="soft-dock"?1.65f:2.5f) * axis - DockingPort(partner).position;
                    partner.SetPosition((Vector3d)partner.transform.position + (Vector3d)offset, false);
                }
            }

            Debug.Log($"[FAM Preview] {name} loaded {vessel.parts.Count} parts" +
                      (partner == null ? "" : $" and {partner.parts.Count} on {partner.vesselName}"));
            if (expansion && (name == "annex-on-station" || action == "landed-ferry" ||
                              action == "repair" || action == "settlement"))
            {
                var cabins = action == "settlement"
                    ? FlightGlobals.Vessels.Where(v => v.loaded && !v.packed && v.Landed)
                        .SelectMany(v => v.parts).Where(p => p.partInfo.name == "famJamestown" ||
                            p.partInfo.name == "famAnnex" || p.partInfo.name == "famLSAMRescueCab").ToArray()
                    : new[] { vessel.rootPart };
                if (action == "settlement" && cabins.Length != 3)
                    throw new InvalidOperationException("The Shackleton view needs Jamestown, the annex and the rescue LSAM on the ground");
                foreach (var cabin in cabins)
                {
                    var ladder = cabin.FindModuleImplementing<RetractableLadder>();
                    if (ladder == null) throw new InvalidOperationException("Missing stock boarding ladder on " + cabin.partInfo.name);
                    ladder.Extend();
                    float ladderDeadline = Time.time + 12;
                    while (ladder.StateName != "Extended" && Time.time < ladderDeadline) yield return null;
                    var grip = cabin.FindModelTransform(ladder.ladderColliderName)?.GetComponent<Collider>();
                    if (ladder.StateName != "Extended" || grip == null || !grip.enabled || !grip.gameObject.activeInHierarchy)
                        throw new InvalidOperationException("Stock boarding ladder did not fully deploy on " + cabin.partInfo.name);
                    Debug.Log($"[FAM Preview] {name}: {cabin.partInfo.name} boarding ladder {ladder.StateName}, live grip {grip.name}");
                }
            }
            Part following = null;
            FlightInputCallback airLaunchPilot = null;
            bool released = false;
            Part portA=null, portB=null;
            if (action=="soft-dock")
            {
                portA=vessel.parts.Single(p=>p.partInfo.name=="famJointAdapter");
                portB=partner.parts.Single(p=>p.partInfo.name=="famSoyuzOrbital");
            }
            if (action=="airborne" || action=="release-pylon")
            {
                following=action=="release-pylon" ? vessel.parts.Single(p=>p.partInfo.name=="famCarrier") : null;
            }
            if (action=="release-pylon")
            {
                vessel.ActionGroups.SetGroup(KSPActionGroup.SAS,false);
                airLaunchPilot = controls =>
                {
                    var up = Up(vessel);
                    var east = Vector3.Cross(up,vessel.mainBody.transform.up).normalized;
                    float pitch = (released ? 5f : 12f) * Mathf.Deg2Rad;
                    var stick = FlightAttitude.Stick(vessel,east*Mathf.Cos(pitch)+up*Mathf.Sin(pitch),true);
                    controls.mainThrottle=0;
                    controls.pitch=released ? Mathf.Clamp(stick.x,-.18f,.18f) : stick.x;
                    controls.roll=stick.y;
                    controls.yaw=stick.z;
                };
                vessel.OnFlyByWire+=airLaunchPilot;
                FlightInputHandler.state.mainThrottle=0;
            }
            if (action=="deploy-depot") OrientStack(vessel);
            if (action=="settlement")
                following=FlightGlobals.Vessels.Single(v=>v.vesselName=="LSAM").rootPart;
            Part depot=null;
            PartModule rail=null;
            ModuleEngines running=null;
            FlightInputCallback poweredPilot=null;
            if (action=="deploy-depot")
            {
                depot=vessel.parts.Single(p=>p.partInfo.name=="famDepotPallet");
                rail=vessel.parts.Single(p=>p.partInfo.name=="famPathfinderRail").Modules["FAMBayRelease"];
                following=depot;
            }
            if (action=="jet-burn" || action=="nuclear-burn")
            {
                string wanted=action=="jet-burn" ? "AirBreathing" : "Orbital";
                running=vessel.FindPartModulesImplementing<ModuleEngines>().Single(e=>e.engineID==wanted);
                if (action=="nuclear-burn" && vessel.altitude <= vessel.mainBody.atmosphereDepth)
                    throw new InvalidOperationException("The circularization shot requires a vacuum flight checkpoint");
                if (!running.EngineIgnited) throw new InvalidOperationException("Powered shot requires an active "+wanted+" engine");
                poweredPilot=LaunchThrottle;
                if (action=="nuclear-burn")
                {
                    // Continue the powered insertion from its real suborbital checkpoint.
                    // The flight pilot holds the local orbital horizontal at full throttle.
                    vessel.ActionGroups.SetGroup(KSPActionGroup.SAS,false);
                    poweredPilot=controls=>
                    {
                        var horizontal=Vector3d.Exclude(Up(vessel),vessel.obt_velocity);
                        var stick=FlightAttitude.Stick(vessel,horizontal.normalized,false);
                        controls.pitch=stick.x; controls.roll=stick.y; controls.yaw=stick.z;
                        controls.mainThrottle=1;
                    };
                }
                vessel.OnFlyByWire+=poweredPilot;
                FlightInputHandler.state.mainThrottle=1;
            }
            Part breaker=null;
            if (action=="repair")
            {
                breaker=vessel.rootPart;
                var rescuer=FlightGlobals.ActiveVessel;
                following=rescuer.rootPart;
                var panel=breaker.Modules["FAMAnnexPower"];
                float range=Vector3.Distance(rescuer.transform.position,breaker.transform.position);
                if (!panel.Events["ResetBreaker"].active || range>3.6f)
                    throw new InvalidOperationException($"The prior EVA needs a tripped breaker within reach, range {range:F2} m");
                panel.Events["ResetBreaker"].Invoke();
                Debug.Log($"[FAM Preview] {rescuer.vesselName} reset the annex breaker on EVA at {range:F2} m");
            }
            if (action == "separate" || action == "unpack")
            {
                var component = action == "unpack" ? "famJamestownCargoAdapter" : "famApolloSMBus";
                following = vessel.parts.Single(part => part.partInfo.name == component);
                if (action == "separate")
                {
                    var motor = vessel.parts.Single(part => part.partInfo.name == "famApolloSMMotor");
                    if (!motor.FindModuleImplementing<ModuleJettison>().isJettisoned)
                        throw new InvalidOperationException(name + " has a covered service engine");
                }
                OrientStack(vessel);
                FlightInputHandler.state.mainThrottle = 0;
            }
            FlightDriver.SetPause(false, false);
            ModuleDecouple roofSeparator = null;
            if (action == "roof-release")
            {
                // The preceding shot shows the S-IVB and fairing release. Start this close-up on the free payload.
                following = vessel.parts.Single(p => p.partInfo.name == "famJamestownAirlock");
                var roofPort = vessel.rootPart.FindAttachNode("top").attachedPart;
                roofSeparator = roofPort.FindAttachNode("top").attachedPart.FindModuleImplementing<ModuleDecouple>();
                OrientStack(vessel);
                FlightInputHandler.state.mainThrottle = 0;
            }
            var ui = FindObjectOfType<UIMasterController>();
            var radarApproach = action == "radar-display";
            var yardConsole = action == "yard-console";
            ModuleRoboticServoPiston yardHook = null;
            Part yardLoad = null;
            ModuleWheelBase[] yardDrive = null;
            Action raiseHook = null;
            float initialHook = 0;
            if (yardConsole)
            {
                if (!vessel.Landed || !vessel.IsControllable || SurfaceSunElevation(vessel) < 3)
                    throw new InvalidOperationException("Yard Control needs its crewed rig parked on the sunlit construction shelf");
                ui?.HideUI();
                vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes, true);
                var tractor = vessel.parts.Single(p => p.partInfo.name == "famExpansionTransporter");
                var jib = vessel.parts.Single(p => p.partInfo.name == "famExpansionHoist");
                yardLoad = vessel.parts.Single(p => p.partInfo.name == "famExpansionJunction");
                yardHook = jib.FindModuleImplementing<ModuleRoboticServoPiston>();
                initialHook = yardHook.currentExtension;
                var controls = tractor.Modules["FAMYardLiftControls"];
                controls.Events["OpenAssemblyComputer"].Invoke();
                var module = controls.GetType().Assembly;
                var console = module.GetType("FAMSeasons.YardAssemblyComputer", true);
                var window = FindObjectOfType(console);
                const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
                console.GetMethod("Show", privateInstance).Invoke(window, null);
                var checklist = module.GetType("FAMSeasons.FAMScenarioObjectives", true);
                checklist.GetMethod("HideUi", privateInstance).Invoke(FindObjectOfType(checklist), null);
                var set = console.GetMethod("SetServo", privateInstance);
                var table = tractor.FindModuleImplementing<ModuleRoboticServoPiston>();
                var wheels = vessel.FindPartModulesImplementing<ModuleWheelBase>();
                yardDrive = wheels.Where(wheel => wheel.part.parent == tractor).ToArray();
                for (int attempt = 0; attempt < 3 && wheels.Any(wheel => !wheel.isGrounded); attempt++)
                {
                    float extension = Mathf.Max(table.softMinMaxExtension.x, table.currentExtension - .018f);
                    set.Invoke(window, new object[] { table, extension });
                    yield return new WaitForSeconds(1.2f);
                }
                // Use the same callback as the console's hook slider.
                const float trim = .24f;
                float target = Mathf.Min(initialHook + trim, yardHook.softMinMaxExtension.y);
                raiseHook = () => set.Invoke(window, new object[] { yardHook, target });
            }
            FlightInputCallback holdApproachThrottle = null;
            if (radarApproach || action=="hall-descent")
            {
                if (radarApproach)
                {
                    if (ui != null) ui.ShowUI();
                    var head = vessel.parts.Single(p => p.partInfo.name == "famLandingRadar");
                    head.Modules["FAMLandingRadar"].Events["OpenRadar"].Invoke();
                }
                else
                {
                    if (ui != null) ui.HideUI();
                    if (vessel.mainBody.bodyName!="Mun" || vessel.Landed || vessel.FindPartModulesImplementing<ModuleEngines>()
                        .Count(e=>e.part.partInfo.name=="liquidEngineMini.v2" && e.EngineIgnited)!=4)
                        throw new InvalidOperationException("The descent shot requires the flown hall on its four active Sparks");
                }
                var flight = save.GetNode("GAME").GetNode("FLIGHTSTATE");
                var original = flight.GetNodes("VESSEL").Single(v => Guid.Parse(v.GetValue("pid")) == focusId);
                var throttle = float.Parse(original.GetNode("CTRLSTATE").GetValue("mainThrottle"),CultureInfo.InvariantCulture);
                holdApproachThrottle = controls => controls.mainThrottle = throttle;
                vessel.OnFlyByWire += holdApproachThrottle;
            }
            else if (ui != null && !yardConsole) ui.HideUI();
            var camera = FlightCamera.fetch;
            var focus = new GameObject("FAM preview camera target").transform;
            focus.position = Center(vessel, partner);
            camera.setModeImmediate(FlightCamera.Modes.FREE);
            camera.SetTarget(focus, false, FlightCamera.TargetMode.Transform);
            camera.SetDistanceImmediate(distance);
            camera.SetFoV(45);
            var front = CameraSide(vessel, partner);
            var sunDirection = (Vector3)(Planetarium.fetch.Sun.position - vessel.GetWorldPos3D());
            float engineCameraSide = Vector3.Dot(vessel.rootPart.transform.right, sunDirection) >= 0 ? 1f : -1f;
            if (action=="escort") front=EscortCameraSide(vessel,partner,out elevation);
            if (action == "settlement")
                front = CameraSide(vessel,following.vessel);
            Vector3 shotDirection = front;
            float shotDistance = distance;
            Camera.CameraCallback lens = draw =>
            {
                var position=focus.position + shotDistance * shotDirection;
                var orientation=Quaternion.LookRotation(-shotDirection,Up(vessel));
                var sky=ScaledCamera.Instance;
                if ((action=="soft-dock" || action=="escort") && sky!=null && (draw==sky.cam || draw==sky.galaxyCamera))
                {
                    // Docking switches KSP's stock camera target. Render the scaled planet
                    // and star field from the same pose as both local flight cameras.
                    if (draw==sky.cam) draw.transform.position=(Vector3)ScaledSpace.LocalToScaledSpace((Vector3d)position);
                    draw.transform.rotation=orientation;
                }
                else if (draw==camera.mainCamera || camera.cameras.Contains(draw))
                    draw.transform.SetPositionAndRotation(position,orientation);
                else return;
                draw.fieldOfView=45;
            };
            if (expansion)
            {
                renderLens = lens;
                Camera.onPreCull += renderLens;
            }

            int samples = action=="nuclear-burn" ? 4 : 1;
            // Film release at double speed for slow-motion playback of the first two seconds of clearance.
            Time.captureFramerate = action=="release-pylon" ? fps*2 : fps*samples;
            // Let the camera and terrain settle before counting frames.
            for (int n = 0; n < 12; n++)
            {
                Aim(camera, focus, vessel, partner, front, distance, heading, elevation, 0, expansion ? name : null, engineCameraSide,
                    out shotDirection, out shotDistance);
                yield return EndOfFrame;
            }
            if (partner != null && action != "escort")
                CheckDockingPorts(vessel, partner);
            if (sunlitSurface)
                CheckLandingSite(vessel);
            if (action == "landed-ferry")
            {
                var legs = vessel.FindPartModulesImplementing<ModuleWheelBase>().Where(w => w.part.partInfo.name == "miniLandingLeg").ToArray();
                var settleBy = Planetarium.GetUniversalTime() + 8;
                while ((!vessel.Landed || legs.Any(w => !w.Wheel.IsGrounded)) && Planetarium.GetUniversalTime() < settleBy)
                    yield return new WaitForFixedUpdate();
                if (!vessel.Landed || legs.Length != 4 || !legs.All(w => w.Wheel.IsGrounded))
                    throw new InvalidOperationException("The rescue LSAM needs positive ground contact on all four stock struts");
            }
            if (action == "separate" || action == "unpack" || action=="release-pylon" || action=="launch")
            {
                float stageDeadline = Time.realtimeSinceStartup + 15;
                while (!StageManager.CanSeparate && Time.realtimeSinceStartup < stageDeadline)
                    yield return new WaitForFixedUpdate();
                Debug.Log($"[FAM Preview] {name} staging {StageManager.CurrentStage}, ready {StageManager.CanSeparate}, command {vessel.IsControllable}");
                if (!StageManager.CanSeparate)
                    throw new InvalidOperationException(name + " did not acquire staging control");
            }
            if (airLaunchPilot!=null)
            {
                double setupDeadline=Planetarium.GetUniversalTime()+35;
                while (!ReadyToRelease(vessel))
                {
                    if (Planetarium.GetUniversalTime()>setupDeadline)
                        throw new InvalidOperationException("The carrier did not regain its flown release attitude");
                    yield return new WaitForFixedUpdate();
                }
            }
            if (ui != null && !radarApproach && !yardConsole)
                ui.HideUI();
            FlightInputCallback wheelDriver=null;
            uint[] haulPartIds=null;
            double startLatitude=vessel.latitude, startLongitude=vessel.longitude;
            if (action=="yard-haul")
            {
                var truck=vessel.parts.Single(p=>p.partInfo.name=="famExpansionTransporter");
                var room = vessel.parts.Single(p => p.partInfo.name == "famExpansionJunction");
                var hook = room.FindAttachNode("handling").attachedPart.FindModuleImplementing<ModuleDockingNode>();
                if (!vessel.Landed || SurfaceSunElevation(vessel) < 3 || hook.otherNode == null ||
                    !hook.state.StartsWith("Docked", StringComparison.Ordinal))
                    throw new InvalidOperationException("The sunlit tractor needs its control room attached to the stock hook");
                haulPartIds=vessel.parts.Select(p=>p.flightID).OrderBy(id=>id).ToArray();
                var command=truck.FindModuleImplementing<ModuleCommand>();
                command.SetControlPoint("forward");
                command.MakeReference();
                vessel.ActionGroups.SetGroup(KSPActionGroup.SAS,false);
                vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
                yield return new WaitForFixedUpdate();
                vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
                wheelDriver=controls=>{
                    controls.wheelThrottle=Mathf.Clamp((.4f-(float)vessel.srfSpeed)*1.4f,-.3f,.6f);
                    controls.wheelSteer=0;
                };
                vessel.OnFlyByWire+=wheelDriver;
            }
            Debug.Log("[FAM Preview] Recording " + name);
            double startAltitude = vessel.altitude;
            if (action == "lights")
                vessel.ActionGroups.SetGroup(KSPActionGroup.Light, false);
            int stepsPerPicture = action == "separate" ? 4 :
                action == "unpack" || action == "roof-release" || action=="deploy-depot" || action=="soft-dock" ? 2 : samples;
            for (int frame = 0; frame < frames; frame++)
            {
                if (frame == 2 * fps) raiseHook?.Invoke();
                if (action=="soft-dock" && frame==0) {
                    var axis=(DockingPort(vessel).position-DockingPort(partner).position).normalized;
                    partner.ChangeWorldVelocity((Vector3d)(.26f*axis)+vessel.obt_velocity-partner.obt_velocity);
                }
                if (airLaunchPilot!=null && !released && frame>=fps && ReadyToRelease(vessel))
                {
                    StageManager.ActivateNextStage();
                    released=true;
                }
                if (action=="deploy-depot" && frame==fps/4)
                    vessel.ActionGroups.ToggleGroup(KSPActionGroup.Custom01);
                if (action=="deploy-depot" && frame==fps*3)
                {
                    if (!rail.Events["Release"].active) throw new InvalidOperationException("Open cargo bay interlock blocked the orbital depot");
                    rail.Events["Release"].Invoke();
                }
                if (frame == fps / 2 && action == "launch")
                {
                    vessel.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
                    vessel.OnFlyByWire += LaunchThrottle;
                    FlightInputHandler.state.mainThrottle = 1;
                    StageManager.ActivateNextStage();
                }
                else if ((frame == fps / 2 && action == "separate") || (frame == fps && action == "unpack"))
                {
                    StageManager.ActivateNextStage();
                }
                else if (action == "lights" && frame == fps / 2)
                {
                    vessel.ActionGroups.SetGroup(KSPActionGroup.Light, true);
                }
                else if (action == "roof-release" && frame == fps / 2)
                {
                    roofSeparator.Events["Decouple"].Invoke();
                }
                // Let physically separating modules travel far enough for their mating surfaces to read.
                for (var exposure = 0; exposure < stepsPerPicture; exposure++)
                {
                    var other = following != null && following.vessel != vessel ? following.vessel : partner;
                    if (portB!=null && portA.vessel==portB.vessel) { vessel=portA.vessel; other=null; }
                    Aim(camera, focus, vessel, other, front, distance, heading, elevation, (float)frame / (frames - 1),
                        expansion ? name : null, engineCameraSide, out shotDirection, out shotDistance);
                    yield return EndOfFrame;
                }
                var picture = ScreenCapture.CaptureScreenshotAsTexture();
                if (picture == null)
                    throw new InvalidOperationException("Unity had no frame to capture for " + name);
                try
                {
                    File.WriteAllBytes(Path.Combine(folder, frame.ToString("D4") + ".png"), picture.EncodeToPNG());
                }
                finally
                {
                    Destroy(picture);
                }
            }
            if (expansion)
            {
                Camera.onPreCull -= renderLens;
                renderLens = null;
            }
            Time.captureFramerate = 0;
            if (holdApproachThrottle != null) vessel.OnFlyByWire -= holdApproachThrottle;
            if (yardConsole)
            {
                float travel = yardHook.currentExtension - initialHook;
                if (travel < .12f || !vessel.Landed || yardLoad.vessel != vessel ||
                    !vessel.ActionGroups[KSPActionGroup.Brakes] || yardDrive.Length != 6 ||
                    yardDrive.Any(wheel => !wheel.isGrounded))
                    throw new InvalidOperationException("Yard Control did not raise the loaded hook with the tractor parked");
                int contacts = vessel.FindPartModulesImplementing<ModuleWheelBase>().Count(wheel => wheel.isGrounded);
                Debug.Log($"[FAM Preview] Yard Control raised the hooked control room {travel:F2} m " +
                          $"with {contacts}/10 wheels planted including all six driven wheels, " +
                          $"Sun {SurfaceSunElevation(vessel):F1} degrees");
            }
            if (radarApproach)
            {
                if (vessel.Landed || startAltitude-vessel.altitude < 10 || vessel.radarAltitude < 10)
                    throw new InvalidOperationException("LSAM did not make a controlled approach while recording the LR-2");
                Debug.Log($"[FAM Preview] LR-2 approach descended {startAltitude-vessel.altitude:F1} m, ending {vessel.radarAltitude:F1} m above terrain");
            }
            if (wheelDriver!=null)
            {
                vessel.OnFlyByWire-=wheelDriver;
                vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
                double travelled=(vessel.mainBody.GetRelSurfacePosition(vessel.latitude,vessel.longitude,0)-
                                  vessel.mainBody.GetRelSurfacePosition(startLatitude,startLongitude,0)).magnitude;
                if (travelled<.45 || !vessel.Landed || !haulPartIds.SequenceEqual(vessel.parts.Select(p=>p.flightID).OrderBy(id=>id)))
                    throw new InvalidOperationException($"The jib rig moved {travelled:F2} m without retaining the required landed assembly");
                Debug.Log($"[FAM Preview] Stock wheels carried the {haulPartIds.Length}-part rig {travelled:F2} m during the shot");
            }
            if (depot!=null && (depot.vessel==vessel || !depot.vessel.IsControllable))
                throw new InvalidOperationException("Cargo demonstration did not release an independent depot");
            if (running!=null)
            {
                vessel.OnFlyByWire-=poweredPilot;
                bool otherEngineLit = running.part.FindModulesImplementing<ModuleEngines>()
                    .Any(engine => engine!=running && (engine.EngineIgnited || engine.finalThrust>1));
                if (running.finalThrust<=1 || otherEngineLit)
                    throw new InvalidOperationException("Unexpected active nozzle group on "+name);
                Debug.Log($"[FAM Preview] {running.engineID} delivered {running.finalThrust:F1} kN at {vessel.altitude:F0} m");
                if (action=="nuclear-burn")
                {
                    var emitter=running.part.GetComponentsInChildren<ParticleSystem>().Single(system=>system.particleCount>0);
                    float gap=Vector3.Distance(running.thrustTransforms[0].position,emitter.transform.position);
                    if (gap>.18f) throw new InvalidOperationException($"NERVA flame starts {gap:F3} m away from its nozzle");
                    Debug.Log($"[FAM Preview] NERVA emitter {gap:F3} m from its centerline nozzle exit");
                }
            }
            if (action=="release-pylon")
            {
                vessel.OnFlyByWire-=airLaunchPilot;
                var carrier = following.vessel;
                if (!released || carrier==vessel || vessel.parts.Count!=20 || carrier.parts.Count!=13 ||
                    carrier.parts.Count(p=>p.partInfo.name=="famCarrierTurbofan")!=4 ||
                    carrier.FindPartModulesImplementing<ModuleWheelBase>().Count!=5)
                    throw new InvalidOperationException($"Incomplete separation, orbiter {vessel.parts.Count}, carrier {carrier.parts.Count}");
                Debug.Log($"[FAM Preview] Both vehicles clear with {vessel.parts.Count} orbiter parts and {carrier.parts.Count} carrier parts");
            }
            if (action=="soft-dock" && portA.vessel!=portB.vessel) throw new InvalidOperationException("Joint transfer adapter did not capture");
            if (action=="repair" && !(bool)breaker.Modules["FAMAnnexPower"].Fields["repaired"].GetValue(breaker.Modules["FAMAnnexPower"]))
                throw new InvalidOperationException("Exterior breaker did not reset on EVA");
            if (action == "launch")
            {
                vessel.OnFlyByWire -= LaunchThrottle;
                FlightInputHandler.state.mainThrottle = 0;
                if (vessel.altitude <= startAltitude + 1)
                    throw new InvalidOperationException(name + " did not lift off");
                Debug.Log($"[FAM Preview] {name} rose {vessel.altitude - startAltitude:0.0} m");
            }
            else if (action == "separate" && vessel.parts.Exists(part => part.partInfo.name == "famApolloSMBus"))
            {
                throw new InvalidOperationException(name + " kept the service module attached");
            }
            else if (action == "unpack" && (vessel.rootPart.ShieldedFromAirstream ||
                     vessel.parts.Exists(part => part.partInfo.name == "famJamestownCargoAdapter")))
            {
                throw new InvalidOperationException($"{name} release left stage {StageManager.CurrentStage}, shielded {vessel.rootPart.ShieldedFromAirstream}, carrier attached {following.vessel == vessel}");
            }
            else if (action == "roof-release")
            {
                if (following.vessel == vessel || roofSeparator.vessel == vessel || roofSeparator.vessel == following.vessel)
                    throw new InvalidOperationException("The roof release kept its airlock or transport ring attached");
                var roof = vessel.rootPart.FindAttachNode("top").attachedPart.FindModuleImplementing<ModuleDockingNode>();
                var airlockPort = following.vessel.FindPartModulesImplementing<ModuleDockingNode>().Single();
                float clearance = Vector3.Distance(roof.nodeTransform.position, airlockPort.nodeTransform.position);
                if (clearance < 0.75f)
                    throw new InvalidOperationException("The two docking faces are still within magnetic capture range");
                Debug.Log($"[FAM Preview] Roof airlock clear, mating faces {clearance:0.00} m apart");
            }
            else if (action == "lights")
            {
                var lit = vessel.parts.Where(p => p.FindModulesImplementing<ModuleLight>().Any(lamp => lamp.isOn))
                                      .Select(p => p.partInfo.name).ToArray();
                if (!lit.Contains("famJamestownAirlock") || !lit.Any(p => p == "famJamestown" || p == "famJamestownFrame"))
                    throw new InvalidOperationException("The Lights action group must illuminate the airlock and base");
                Debug.Log("[FAM Preview] Lights illuminated " + string.Join(", ", lit));
            }
            camera.SetTargetVessel(vessel);
            Destroy(focus.gameObject);
            Debug.Log("[FAM Preview] Captured " + name);
            yield return null;
        }
    }

    private static void LaunchThrottle(FlightCtrlState state)
    {
        state.mainThrottle = 1;
    }

    private static void OrientStack(Vessel vessel)
    {
        var up = Up(vessel);
        var front = CameraSide(vessel, null);
        var along = (Vector3.Cross(up, front) - 0.45f * front - 0.12f * up).normalized;
        var root = vessel.rootPart;
        var turn = Quaternion.FromToRotation(root.transform.up, along);
        vessel.SetRotation(turn * root.transform.rotation * Quaternion.Inverse(root.orgRot));
        foreach (var part in vessel.parts)
            if (part.rb != null)
                part.rb.angularVelocity = Vector3.zero;
    }

    private static Vector3 HullCenter(Vessel vessel)
    {
        var bounds = new Bounds(vessel.rootPart.transform.position, Vector3.zero);
        foreach (var part in vessel.parts)
            bounds.Encapsulate(part.transform.position);
        return bounds.center;
    }

    private static Vector3 Center(Vessel vessel, Vessel partner)
    {
        if (vessel.LandedOrSplashed || vessel.situation == Vessel.Situations.PRELAUNCH ||
            (vessel.mainBody.atmosphere && vessel.altitude < vessel.mainBody.atmosphereDepth))
            return partner==null ? (Vector3)vessel.GetWorldPos3D() : (HullCenter(vessel)+HullCenter(partner))/2;
        var center = HullCenter(vessel);
        return partner == null ? center : (center + HullCenter(partner)) / 2;
    }

    private static Vector3 Up(Vessel vessel) =>
        (Vector3)(vessel.GetWorldPos3D() - vessel.mainBody.position).normalized;

    private static float SurfaceSunElevation(Vessel vessel)
    {
        var up = vessel.mainBody.GetSurfaceNVector(vessel.latitude, vessel.longitude);
        var sun = Planetarium.fetch.Sun.position - vessel.mainBody.position;
        return 90 - (float)Vector3d.Angle(up, sun);
    }

    private static float HatchLighting(Vessel vessel,Vector2 bearing,float phase)
    {
        var pole = vessel.mainBody.transform.up;
        var radial = Quaternion.AngleAxis(phase,pole) * (Vector3)vessel.mainBody.GetSurfaceNVector(vessel.latitude,vessel.longitude);
        var north = Vector3.ProjectOnPlane(pole,radial).normalized;
        var hatch = bearing.x*north + bearing.y*Vector3.Cross(north,radial).normalized;
        var sunlight = (Vector3)(Planetarium.fetch.Sun.position-vessel.mainBody.position).normalized;
        float horizon = Vector3.Dot(radial,sunlight);
        float usableSun=Mathf.Min(6.5f,(90f-Mathf.Abs((float)vessel.latitude))*.55f);
        return horizon < Mathf.Sin(usableSun*Mathf.Deg2Rad) ? -3 : Vector3.Dot(hatch,sunlight) + .4f*horizon;
    }

    private static bool ReadyToRelease(Vessel vessel)
    {
        float pitch=90-Vector3.Angle(Up(vessel),vessel.ReferenceTransform.up);
        double path=Math.Asin(vessel.verticalSpeed/Math.Max(1,vessel.srfSpeed))*Mathf.Rad2Deg;
        return pitch>=3 && pitch-path>=3.5 && StageManager.CanSeparate;
    }

    private static void CheckLandingSite(Vessel vessel)
    {
        var body = vessel.mainBody;
        var up = body.GetSurfaceNVector(vessel.latitude, vessel.longitude);
        var sun = (Planetarium.fetch.Sun.position - body.position).normalized;
        double solarElevation = Math.Asin(Vector3d.Dot(up, sun)) * Mathf.Rad2Deg;
        double longitudeStep = 0.003 / Math.Cos(vessel.latitude * Mathf.Deg2Rad);
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int north = -1; north <= 1; north++)
        for (int east = -1; east <= 1; east++)
        {
            var normal = body.GetRelSurfaceNVector(vessel.latitude + north * 0.003, vessel.longitude + east * longitudeStep);
            double height = body.pqsController.GetSurfaceHeight(normal);
            min = Math.Min(min, height);
            max = Math.Max(max, height);
        }
        if (!vessel.Landed || solarElevation < Math.Min(6,(90-Math.Abs(vessel.latitude))*.55) || max - min > 1.25)
            throw new InvalidOperationException($"{vessel.vesselName} needs a level daylight site ({solarElevation:0.0}° Sun, {max - min:0.00} m relief)");
        Debug.Log($"[FAM Preview] {vessel.vesselName} landed with {solarElevation:0.0}° Sun elevation and {max - min:0.00} m terrain relief");
    }

    private static void FaceDockingPort(Vessel vessel, Vector3 axis, Vector3 up)
    {
        var port = DockingPort(vessel);
        var turn = Quaternion.LookRotation(axis, up) * Quaternion.Inverse(port.rotation);
        var root = vessel.rootPart;
        vessel.SetRotation(turn * root.transform.rotation * Quaternion.Inverse(root.orgRot));
        foreach (var part in vessel.parts)
            if (part.rb != null)
                part.rb.angularVelocity = Vector3.zero;
    }

    private static Transform DockingPort(Vessel vessel)
    {
        var port=vessel.parts.FirstOrDefault(p=>p.partInfo.name=="famJointAdapter" || p.partInfo.name=="famSoyuzOrbital");
        return (port!=null ? port.FindModuleImplementing<ModuleDockingNode>() :
            vessel.parts.SelectMany(p=>p.Modules.OfType<ModuleDockingNode>()).Single()).GetTransform();
    }

    private static void CheckDockingPorts(Vessel vessel, Vessel partner)
    {
        var first = DockingPort(vessel);
        var second = DockingPort(partner);
        var gap = second.position - first.position;
        float angle = Vector3.Angle(gap, first.forward);
        float approach = Vector3.Angle(first.forward, -second.forward);
        if (angle > 3 || approach > 3 || gap.magnitude < 1.5f || gap.magnitude > 3.5f)
            throw new InvalidOperationException($"{vessel.vesselName} ports are misaligned ({angle:0.0}°, {approach:0.0}°, {gap.magnitude:0.0} m)");
        Debug.Log($"[FAM Preview] {vessel.vesselName} ports align within {Math.Max(angle, approach):0.0}° at {gap.magnitude:0.00} m");
    }

    private static Vector3 CameraSide(Vessel vessel, Vessel partner)
    {
        Vector3 up = Up(vessel);
        Vector3 sunlight = (Vector3)(Planetarium.fetch.Sun.position - vessel.GetWorldPos3D());
        Vector3 front = Vector3.ProjectOnPlane(sunlight, up);
        if (partner != null)
        {
            front = Vector3.Cross((Vector3)(partner.GetWorldPos3D() - vessel.GetWorldPos3D()), up);
            if (Vector3.Dot(front, sunlight) < 0)
                front = -front;
        }
        if (front.sqrMagnitude < 0.01f)
            front = Vector3.Cross(up, Vector3.forward);
        return front.normalized;
    }

    private static Vector3 EscortCameraSide(Vessel orbiter,Vessel freight,out float elevation)
    {
        var up=Up(orbiter);
        var sun=(Vector3)(Planetarium.fetch.Sun.position-orbiter.GetWorldPos3D()).normalized;
        var line=(HullCenter(freight)-HullCenter(orbiter)).normalized;
        var dorsal=-orbiter.rootPart.transform.forward;
        var side=orbiter.rootPart.transform.right;
        var nose=orbiter.rootPart.transform.up;
        var rocketAxis=freight.rootPart.transform.up;
        var litTank=Vector3.ProjectOnPlane(sun,rocketAxis).normalized;
        var across=CameraSide(orbiter,freight);
        float radius=(float)orbiter.mainBody.Radius;
        float limb=Mathf.Acos(radius/(radius+(float)Math.Max(orbiter.altitude,0)))*Mathf.Rad2Deg;
        float best=float.NegativeInfinity;
        var selected=across;
        elevation=limb;
        // Compare real viewing directions around the local limb. The white upper
        // wing and fuselage, sunlit cheek and cylindrical tank can face different ways.
        float minimumOffset=Vector3.Dot(up,sun)>.2f ? -2f : -8f;
        foreach (float offset in new[]{minimumOffset,5f,12f})
        for (int azimuth=0; azimuth<360; azimuth+=10)
        {
            float angle=Mathf.Clamp(limb+offset,10,78);
            var horizontal=Quaternion.AngleAxis(azimuth,up)*across;
            var view=(Mathf.Cos(angle*Mathf.Deg2Rad)*horizontal+Mathf.Sin(angle*Mathf.Deg2Rad)*up).normalized;
            float spread=Vector3.ProjectOnPlane(line,view).magnitude;
            if (spread<.55f) continue;
            var screenRight=Vector3.Cross(up,view).normalized;
            float horizontalSpacing=Mathf.Abs(Vector3.Dot(line,screenRight));
            float verticalSpacing=Mathf.Abs(Vector3.Dot(line,Vector3.Cross(view,screenRight)));
            float top=Vector3.Dot(dorsal,view);
            float wingLight=(.16f+Mathf.Max(0,Vector3.Dot(dorsal,sun)))*Mathf.Max(0,top);
            float cheeks=0;
            for (int sign=-1; sign<=1; sign+=2)
            {
                var normal=(dorsal*.52f+side*sign).normalized;
                cheeks+=Mathf.Max(0,Vector3.Dot(normal,sun))*Mathf.Max(0,Vector3.Dot(normal,view));
            }
            float score=2.2f*wingLight+2.5f*cheeks+.8f*Vector3.Dot(sun,view)
                +.6f*Vector3.Dot(litTank,view)+.56f*spread-.66f*Mathf.Abs(Vector3.Dot(nose,view))
                -.32f*Mathf.Abs(Vector3.Dot(rocketAxis,view))
                +2.45f*horizontalSpacing-1.45f*verticalSpacing;
            if (score>best) { best=score; selected=horizontal; elevation=angle; }
        }
        Debug.Log($"[FAM Preview] Formation camera elevation {elevation:F1} degrees, lunar horizon {limb:F1}");
        return selected;
    }

    private static void Aim(FlightCamera camera, Transform focus, Vessel vessel, Vessel partner,
        Vector3 front, float distance, float heading, float elevation, float time, string scene, float engineCameraSide,
        out Vector3 shotDirection, out float radius)
    {
        Vector3 up = Up(vessel);
        // Keep the lit side selected for the whole shot as the vessels move.
        front = Vector3.ProjectOnPlane(front, up).normalized;
        float progress = Mathf.SmoothStep(0, 1, time);
        var direction = Quaternion.AngleAxis(heading - 12 + 24 * progress, up) * front;
        radius = distance * Mathf.Lerp(1.05f, 0.96f, progress);
        var center = scene == null ? Center(vessel, partner) : partner == null ? HullCenter(vessel) : (HullCenter(vessel) + HullCenter(partner))/2;
        if (scene == "after-jamestown") center += Vector3.Cross(up, direction).normalized * (radius * .20f);
        shotDirection = (direction + Mathf.Tan(elevation * Mathf.Deg2Rad) * up).normalized;
        if (scene == "annex-on-station" || scene == "lsam-on-surface" || scene == "blackout-breaker")
        {
            var cabin = vessel.rootPart;
            var hatch = Vector3.ProjectOnPlane(cabin.airlock.position - cabin.transform.position, up).normalized;
            var sunlight = (Vector3)(Planetarium.fetch.Sun.position - vessel.GetWorldPos3D());
            float sunward = Vector3.SignedAngle(hatch, Vector3.ProjectOnPlane(sunlight, up), up);
            float limit = scene == "lsam-on-surface" ? 54 : 32;
            float azimuth = Mathf.Clamp(sunward, -limit, limit) + Mathf.Lerp(-4, 4, progress);
            var face = Quaternion.AngleAxis(azimuth, up) * hatch;
            shotDirection = (face + Mathf.Tan(elevation * Mathf.Deg2Rad) * up).normalized;
        }
        if (scene=="carrier-flight")
        {
            var deck=vessel.rootPart.transform;
            var side=Vector3.Dot(deck.right,front)>=0 ? deck.right : -deck.right;
            shotDirection=(Mathf.Lerp(.73f,.48f,progress)*deck.up+.82f*side-.17f*deck.forward).normalized;
        }
        if (scene == "jet-ascent" || scene == "nuclear-ascent")
        {
            // Photograph the operating nozzle group from its sunward rear quarter.
            var body = vessel.rootPart.transform;
            var aft = -body.up;
            var litSide = engineCameraSide * body.right;
            shotDirection = (.72f*aft + Mathf.Lerp(.76f,.59f,progress)*litSide - .32f*body.forward).normalized;
            if (scene=="nuclear-ascent")
            {
                var azimuth=Vector3.ProjectOnPlane(.88f*aft+.68f*litSide,up).normalized;
                shotDirection=(azimuth+.52f*up).normalized;
            }
            center += aft * 1.15f;
        }
        if (scene=="sea-dragon-17-escort" && partner!=null)
        {
            // The loaded ships keep their flown attitudes, separation and relative velocities.
            // Leave a clear lunar background and enough screen space for the wider freighter.
            var horizontal=Quaternion.AngleAxis(Mathf.Lerp(-3,3,progress),up)*front;
            float tilt=elevation*Mathf.Deg2Rad;
            shotDirection=(Mathf.Cos(tilt)*horizontal+Mathf.Sin(tilt)*up).normalized;
            var sightRight=Vector3.Cross(up,shotDirection).normalized;
            var sightUp=Vector3.Cross(shotDirection,sightRight).normalized;
            var gap=HullCenter(partner)-HullCenter(vessel);
            float depth=.52f*Mathf.Abs(Vector3.Dot(gap,shotDirection));
            float wide=(.5f*Mathf.Abs(Vector3.Dot(gap,sightRight))+20)/.66f;
            float high=(.5f*Mathf.Abs(Vector3.Dot(gap,sightUp))+16)/.37f;
            radius=Mathf.Max(distance,depth+Mathf.Max(wide,high))*Mathf.Lerp(1.02f,.96f,progress);
        }
        if (scene=="runway-return")
        {
            var hull=vessel.rootPart.transform;
            var side=Vector3.Dot(hull.right,front)>=0 ? hull.right : -hull.right;
            shotDirection=(Mathf.Lerp(.52f,.36f,progress)*hull.up+.88f*side+.19f*up).normalized;
        }
        if (scene=="air-release" && partner!=null)
        {
            // Keep the departing carrier's tail and both aircraft in the widening frame.
            float separation=Vector3.Distance(HullCenter(vessel),HullCenter(partner));
            radius=Mathf.Max(radius,22+separation*1.35f);
        }
        if (scene=="surface-refueling")
        {
            var hall = vessel.parts.Single(p=>p.partInfo.name=="famExpansionHall");
            var donorId = Convert.ToUInt32(hall.Modules["FAMSurfaceService"].Fields.GetValue("donorFlightId"));
            var fittings = FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).Where(p=>p.Modules.Contains("FAMSurfaceService")).ToArray();
            var donor = fittings.SingleOrDefault(p=>p.flightID==donorId);
            if (donor==null)
                throw new InvalidOperationException($"The power hall hose refers to {donorId}. Loaded fittings are " +
                    string.Join(", ",fittings.Select(p=>$"{p.partInfo.name} {p.flightID} ({p.vessel.situation}, {p.vessel.srfSpeed:F2} m/s)").ToArray()));
            var a=(hall.FindModelTransform("fuelCoupling") ?? hall.airlock ?? hall.transform).position;
            var b=(donor.FindModelTransform("fuelCoupling") ?? donor.airlock ?? donor.transform).position;
            var side=Vector3.Cross(up,Vector3.ProjectOnPlane(b-a,up)).normalized;
            if (Vector3.Dot(side,front)<0) side=-side;
            center=(a+b)/2+up*.40f;
            shotDirection=(Quaternion.AngleAxis(Mathf.Lerp(-6,4,progress),up)*side+
                           Mathf.Tan(elevation*Mathf.Deg2Rad)*up).normalized;
            radius=Mathf.Max(distance,Vector3.Distance(a,b)*1.25f+3)*Mathf.Lerp(1.05f,.98f,progress);
        }
        if (scene == "works-berth")
        {
            var passage = vessel.parts.Single(p => p.partInfo.name == "famExpansionPassage");
            var home = vessel.parts.Single(p => p.partInfo.name == "famJamestown");
            // Stock can make the incoming port the passage's parent when it joins the base.
            var port = passage.FindAttachNode("west")?.attachedPart?.FindModuleImplementing<ModuleDockingNode>();
            if (port == null || port.otherNode == null || port.otherNode.vessel != vessel ||
                !port.state.StartsWith("Docked", StringComparison.Ordinal))
                throw new InvalidOperationException("The long passage requires its live stock dock at Jamestown");
            var lateral = Vector3.ProjectOnPlane(passage.transform.position - home.transform.position,up).normalized;
            var side = Vector3.Cross(up,lateral);
            if (Vector3.Dot(side,front)<0) side=-side;
            center = Vector3.Lerp(port.nodeTransform.position,passage.transform.position,.3f) + .36f*up;
            shotDirection = (Quaternion.AngleAxis(Mathf.Lerp(-5,5,progress),up)*(side-.55f*lateral).normalized +
                             Mathf.Tan(elevation*Mathf.Deg2Rad)*up).normalized;
            radius = Mathf.Lerp(distance+4,distance,progress);
        }
        if (scene == "yard-assembly-computer" || scene == "yard-haul")
        {
            var jib = vessel.parts.Single(p => p.partInfo.name == "famExpansionHoist").transform;
            var room = vessel.parts.Single(p => p.partInfo.name == "famExpansionJunction").transform;
            center = Vector3.Lerp(jib.position, room.position, .55f) + .75f * up;
            if (scene == "yard-assembly-computer")
                center -= Vector3.Cross(up, -shotDirection).normalized * (.25f * radius);
        }
        if (scene == "commissioned-outpost")
        {
            var oldHab = vessel.parts.Single(p => p.partInfo.name == "famJamestown");
            var newHall = vessel.parts.Single(p => p.partInfo.name == "famExpansionHall");
            var axis = Vector3.ProjectOnPlane(newHall.transform.position - oldHab.transform.position,up).normalized;
            var side = Vector3.Cross(up, axis);
            if (Vector3.Dot(side, front) < 0) side = -side;
            var face = Quaternion.AngleAxis(Mathf.Lerp(-8,6,progress),up) * side;
            shotDirection = (face + Mathf.Tan(elevation*Mathf.Deg2Rad)*up).normalized;
            center = Vector3.Lerp(oldHab.transform.position,newHall.transform.position,.53f) + up*1.1f;
        }
        if (scene == "shackleton-return")
        {
            var settlement = FlightGlobals.Vessels.Where(v => v.loaded && !v.packed && v.Landed &&
                (v.vesselName=="Jamestown" || v.vesselName=="LSAM" || v.id==vessel.id)).ToArray();
            if (settlement.Length == 3)
            {
                center = (HullCenter(settlement[0])+HullCenter(settlement[1])+HullCenter(settlement[2]))/3;
                var right = Vector3.Cross(up,-shotDirection).normalized;
                var vertical = Vector3.Cross(-shotDirection,right).normalized;
                float tan = Mathf.Tan(22.5f*Mathf.Deg2Rad);
                float extent = 24;
                foreach (var ship in settlement)
                    foreach (var part in ship.parts)
                    {
                        var offset = part.transform.position-center;
                        float width = (Mathf.Abs(Vector3.Dot(offset,right))+2.5f)/(tan*16/9*.84f);
                        float height = (Mathf.Abs(Vector3.Dot(offset,vertical))+2.5f)/(tan*.72f);
                        extent = Mathf.Max(extent,Vector3.Dot(offset,shotDirection)+Mathf.Max(width,height));
                    }
                radius = extent*Mathf.Lerp(1.12f,1.02f,progress);
            }
        }
        focus.position = center;
        camera.SetDistanceImmediate(radius);
        camera.SetCamCoordsFromPosition(focus.position + radius * shotDirection);
    }
}
