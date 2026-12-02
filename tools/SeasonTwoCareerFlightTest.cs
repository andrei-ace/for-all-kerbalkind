// Flight checks in the disposable Career created by CareerOfferSmoke.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using ContractConfigurator;
using FAMSeasons;
using KSP.UI.Screens;
using UnityEngine;

public sealed partial class CareerOfferSmoke
{
    static IEnumerator Focus(Game game, Guid vesselId)
    {
        int index = game.flightState.protoVessels.FindIndex(v => v.vesselID == vesselId);
        Need(index >= 0, "Missing starter in the Career save " + vesselId);
        Vessel previous = FlightGlobals.ActiveVessel;
        FlightDriver.StartAndFocusVessel(game, index);
        float deadline = Time.realtimeSinceStartup + 60;
        while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel?.id != vesselId ||
            ReferenceEquals(FlightGlobals.ActiveVessel, previous) || FlightGlobals.ActiveVessel.packed)
        {
            Need(Time.realtimeSinceStartup < deadline, "Flight never unpacked " + vesselId);
            yield return null;
        }
        yield return new WaitForFixedUpdate();
    }

    static IEnumerator CheckInFlight()
    {
        Guid seaId = ContractVesselTracker.Instance.GetAssociatedVessel("Sea Dragon").id;
        Guid apolloId = ContractVesselTracker.Instance.GetAssociatedVessel("Joint Apollo").id;
        Guid ferryId = ContractVesselTracker.Instance.GetAssociatedVessel("Jamestown Rescue LSAM").id;
        var save = HighLogic.SaveFolder;
        GamePersistence.SaveGame("career-starters", save, SaveMode.OVERWRITE);
        yield return Focus(GamePersistence.LoadGame("career-starters", save, true, false), seaId);
        var sea = FlightGlobals.ActiveVessel;
        var seaLog = seaFlight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        Need(seaLog.Check("OceanStart"), $"The supplied ocean stack did not register in flight. Situation {sea.situation}, height {sea.altitude:F1} m");
        Need(StageManager.CurrentStage == 4, "Stock staged the ocean launcher incorrectly: " + StageManager.CurrentStage);
        var motor = sea.parts.Single(p => p.partInfo.name == "famSeaFirstMotor").FindModuleImplementing<ModuleEngines>();
        Need(!motor.EngineIgnited && !seaLog.Check("CargoOrbit"), "Early ignition or orbit credit");
        float deadline = Time.realtimeSinceStartup + 12;
        while (!StageManager.CanSeparate && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(StageManager.CanSeparate, "Offshore launch never became stageable");
        sea.OnFlyByWire += FullThrottle;
        FlightInputHandler.state.mainThrottle = 1;
        StageManager.ActivateNextStage();
        double start = sea.altitude;
        deadline = Time.realtimeSinceStartup + 20;
        while ((!motor.EngineIgnited || sea.altitude < start + 8) && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(motor.EngineIgnited && sea.altitude >= start + 8, "Stock stage 3 failed to lift the Career starter");
        sea.OnFlyByWire -= FullThrottle;
        FlightInputHandler.state.mainThrottle = 0;
        Debug.Log(Tag + $"Career ocean stage ignited and climbed {sea.altitude - start:F1} m in stock Flight");

        yield return Focus(GamePersistence.LoadGame("career-starters", save, true, false), apolloId);
        var apollo = FlightGlobals.ActiveVessel;
        var soyuz = ContractVesselTracker.Instance.GetAssociatedVessel("Joint Soyuz");
        Vector3d separation = soyuz.GetWorldPos3D() - apollo.GetWorldPos3D();
        Need(Math.Abs(separation.magnitude - 240) < 20, "Unexpected orbital start separation: " + separation.magnitude);
        apollo.Translate(separation.normalized * (separation.magnitude - 50));
        Debug.Log(Tag + $"Orbital starters {separation.magnitude:F1} m apart. Closing inside the stock unpack distance");
        deadline = Time.realtimeSinceStartup + 20;
        while ((!soyuz.loaded || soyuz.packed) && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(soyuz.loaded && !soyuz.packed, $"Soyuz never unpacked alongside Apollo: loaded={soyuz.loaded}, separation={Vector3d.Distance(apollo.GetWorldPos3D(), soyuz.GetWorldPos3D()):F1} m");
        Need(StageManager.CurrentStage == 2 && apollo.parts.Single(p => p.partInfo.name == "famApolloSMMotor").FindModuleImplementing<ModuleEngines>().EngineIgnited &&
            soyuz.parts.Single(p => p.partInfo.name == "famSoyuzService").FindModuleImplementing<ModuleEngines>().EngineIgnited, "Orbital starters lack the armed service engines");
        var log = jointFlight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        var adapter = apollo.parts.Single(p => p.partInfo.name == "famJointAdapter").FindModuleImplementing<ModuleDockingNode>();
        var descent = soyuz.parts.Single(p => p.partInfo.name == "famSoyuzCabin");
        var compartment = soyuz.parts.Single(p => p.partInfo.name == "famSoyuzOrbital");
        var collar = compartment.FindModuleImplementing<ModuleDockingNode>();
        var wings = soyuz.parts.Where(p => p.partInfo.name == "solarPanels1")
            .Select(p => p.FindModuleImplementing<ModuleDeployableSolarPanel>()).ToArray();
        Need(wings.Length == 2 && wings.All(p => p.deployState == ModuleDeployablePart.DeployState.EXTENDED &&
             p.isTracking && p.part.parent.partInfo.name == "famSoyuzService"), "Soyuz needs two extended stock SP-Ws on the service module");
        foreach (var wing in wings) wing.Retract();
        deadline = Time.realtimeSinceStartup + 20;
        while (wings.Any(p => p.deployState != ModuleDeployablePart.DeployState.RETRACTED) && Time.realtimeSinceStartup < deadline)
            yield return new WaitForFixedUpdate();
        Need(wings.All(p => p.deployState == ModuleDeployablePart.DeployState.RETRACTED), "Stock SP-Ws did not stow");
        foreach (var wing in wings) wing.Extend();
        deadline = Time.realtimeSinceStartup + 20;
        while (wings.Any(p => p.deployState != ModuleDeployablePart.DeployState.EXTENDED) && Time.realtimeSinceStartup < deadline)
            yield return new WaitForFixedUpdate();
        Need(wings.All(p => p.deployState == ModuleDeployablePart.DeployState.EXTENDED), "Stock SP-Ws did not reopen");
        Debug.Log(Tag + "Both service-mounted stock SP-W 3x2 wings stowed and redeployed before docking");
        var cm = apollo.parts.Single(p => p.partInfo.name == "famApolloCM");
        Need(!log.Check("JointDock") && !log.Check("VisitSoyuz"), "Close formation credited as a docking");
        yield return DockTo(adapter, collar);
        deadline = Time.realtimeSinceStartup + 7;
        while (!log.Check("JointDock") && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(log.Check("JointDock") && !log.Check("VisitSoyuz"), $"Stock docking did not register: {adapter.state}/{collar.state}, mate {adapter.otherNode == collar}, shared {cm.vessel == descent.vessel}, {adapter.vessel.situation}, Pe {adapter.vessel.orbit.PeA:F0} m");
        yield return CheckDockedTransfer(cm.vessel.parts.Single(p => p.partInfo.name == "famApolloSMBus"),
            descent.vessel.parts.Single(p => p.partInfo.name == "famSoyuzService"), "LiquidFuel", "Oxidizer");
        var visitor = cm.protoModuleCrew.First();
        cm.RemoveCrewmember(visitor);
        compartment.AddCrewmember(visitor);
        Need(log.Check("VisitSoyuz") && !log.Check("CrewsHome"), "Visitor seat did not register");
        compartment.RemoveCrewmember(visitor);
        cm.AddCrewmember(visitor);
        Need(log.Check("CrewsHome") && !log.Check("JointUndock"), "Original seats did not register");
        var undock = new[] { adapter.Events["Undock"], collar.Events["Undock"] }.FirstOrDefault(e => e.active && e.guiActive);
        Need(undock != null, "No stock Undock event");
        undock.Invoke();
        yield return new WaitForSeconds(1);
        Need(log.Check("JointUndock"), "Undocking the returned crews did not register");
        Debug.Log(Tag + "Stock port capture, original crew visit and return, and stock Undock passed in Flight");
        // Allow clear space for stock staging of each return cabin before the recovery checkpoint.
        descent.vessel.Translate((Vector3d)(collar.nodeTransform.forward * -35));
        foreach (var pod in new[] { cm, descent })
        {
            FlightGlobals.SetActiveVessel(pod.vessel);
            yield return new WaitForSeconds(1);
            var service = pod.vessel.parts.Single(p => p.partInfo.name == (pod == cm ? "famApolloSMBus" : "famSoyuzService"));
            Need(pod.vessel.parts.Where(p => p.partInfo.name == "parachuteRadial").All(p => p.inverseStage == 0), "Return chutes are not in the final stage");
            for (int n = 0; n < 3 && pod.vessel == service.vessel; n++)
            {
                deadline = Time.realtimeSinceStartup + 8;
                while (!StageManager.CanSeparate && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
                Need(StageManager.CanSeparate && StageManager.CurrentStage > 0, "Service separation never became ready");
                StageManager.ActivateNextStage();
                yield return new WaitForSeconds(1);
            }
            Need(pod.vessel != service.vessel && pod.vessel.parts.Count == 3 && pod.protoModuleCrew.Count == 2, "Service release did not leave just the two-person capsule and chutes: " + pod.partInfo.name);
        }
        GamePersistence.SaveGame("joint-undocked", save, SaveMode.OVERWRITE);
        Guid apolloReturn = cm.vessel.id, soyuzReturn = descent.vessel.id;
        Guid[] capsules = { apolloReturn, soyuzReturn };
        if (Environment.GetEnvironmentVariable("FAM_CAREER_SOYUZ_FIRST") == "1") Array.Reverse(capsules);
        yield return Focus(RecoveryCheckpoint(save, capsules), capsules[0]);
        SetContractState(jointFlight, Contracts.Contract.State.Active);
        log.Register();
        foreach (Guid id in capsules)
        {
            var landed = FlightGlobals.FindVessel(id);
            Need(landed != null && landed.LandedOrSplashed, "Missing return capsule at recovery checkpoint");
            // Let stock flight startup finish before its recovery transition takes away the active vessel.
            yield return new WaitForSeconds(2);
            GameEvents.OnVesselRecoveryRequested.Fire(landed);
            string phase = id == apolloReturn ? "RecoverApollo" : "RecoverSoyuz";
            deadline = Time.realtimeSinceStartup + 25;
            while (!log.Check(phase) && Time.realtimeSinceStartup < deadline) yield return null;
            Need(log.Check(phase), "Stock Recover Vessel did not credit " + phase);
            Debug.Log(Tag + "Stock recovery credited " + phase);
            deadline = Time.realtimeSinceStartup + 25;
            while (HighLogic.LoadedScene != GameScenes.SPACECENTER && Time.realtimeSinceStartup < deadline) yield return null;
            Need(HighLogic.LoadedScene == GameScenes.SPACECENTER, "Stock recovery did not return to the space center");
            yield return new WaitForSeconds(1);
            if (id == capsules[0])
                yield return Focus(GamePersistence.LoadGame("persistent", save, true, false), capsules[1]);
        }
        log.Unregister();
        Debug.Log(Tag + "Both actual service stages released, then stock Recover Vessel credited both crews from separate splashdown fixtures");
        yield return Focus(GamePersistence.LoadGame("career-starters", save, true, false), ferryId);
        var rescue = rescueFlight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        Need(rescue.Check("RescueOrbit"), "The actual orbital LSAM and its two-person crew did not register");
        yield return CheckRescuePanel();
        yield return Focus(SurfaceCheckpoint(save, seaId, ferryId), ferryId);
        yield return CheckSurfaceHose(save, seaId, ferryId);
        yield return Focus(SurfaceCheckpoint(save, seaId, ferryId), ferryId);
        yield return CheckSurface(rescue, seaLog, seaId);
    }
    static ModuleDeployableSolarPanel[] StockCells(Part parent, int count)
    {
        var cells=parent.children.Where(p => p.partInfo.name=="solarPanels5")
            .Select(p => p.FindModuleImplementing<ModuleDeployableSolarPanel>()).ToArray();
        Need(cells.Length==count && cells.All(p=>p!=null && !p.isTracking && p.part.FindModelTransform("suncatcher")!=null) &&
             parent.FindModuleImplementing<ModuleDeployableSolarPanel>()==null,"Incorrect stock OX-STAT array on "+parent.partInfo.name);
        return cells;
    }
    static IEnumerator CheckRescuePanel()
    {
        string save = HighLogic.SaveFolder;
        var id = ContractVesselTracker.Instance.GetAssociatedVessel("Jamestown Rescue LSAM").id;
        GamePersistence.SaveGame("career-solar-check", save, SaveMode.OVERWRITE);
        yield return Focus(GamePersistence.LoadGame("career-solar-check", save, true, false), id);
        var ship = FlightGlobals.ActiveVessel;
        var cabin = ship.parts.Single(p => p.partInfo.name == "famLSAMRescueCab");
        var panels = StockCells(cabin,2);
        var sun = Planetarium.fetch.Sun;
        // Coast along the supplied polar orbit. Moving the ferry without its orbital
        // velocity can send the panel test onto a suborbital trajectory.
        double lastOrbit = Planetarium.GetUniversalTime() + ship.orbit.period;
        while (Vector3d.Dot((ship.GetWorldPos3D() - ship.mainBody.position).normalized,
                            (sun.position - ship.mainBody.position).normalized) < -.02)
        {
            Need(Planetarium.GetUniversalTime() < lastOrbit, "Rescue ferry never reached daylight on its first orbit");
            if (TimeWarp.CurrentRateIndex == 0) TimeWarp.SetRate(3, true);
            yield return null;
        }
        TimeWarp.SetRate(0, true);
        while (ship.packed) yield return new WaitForFixedUpdate();
        Need(ship.situation == Vessel.Situations.ORBITING && ship.orbit.PeA > 12000, "Expected the intact LSAM in its original polar orbit");
        ship.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
        Vector3d towardSun = (sun.position - ship.GetWorldPos3D()).normalized;
        var cell = panels[0].part.FindModelTransform("suncatcher");
        ship.SetRotation(Quaternion.FromToRotation(cell.forward, (Vector3)towardSun) * ship.transform.rotation, false);
        var battery = cabin.Resources.Get("ElectricCharge");
        battery.amount = battery.maxAmount / 2;
        double start = battery.amount;
        float deadline = Time.realtimeSinceStartup + 14;
        while ((panels.Sum(p=>p.flowRate) < .45 || battery.amount < start + .4) && Time.realtimeSinceStartup < deadline)
            yield return new WaitForFixedUpdate();
        float sunlight=panels.Sum(p=>p.flowRate);
        Need(panels.All(p=>p.flowRate>.16) && battery.amount>=start+.4,
            $"Stock LSAM panels failed to charge in sunlight: {sunlight:F3}/s, {battery.amount-start:F3} EC");
        ship.SetRotation(Quaternion.FromToRotation(cell.forward,-(Vector3)towardSun)*ship.transform.rotation,false);
        deadline=Time.realtimeSinceStartup+8;
        while (panels.Any(p=>p.flowRate>.005) && Time.realtimeSinceStartup<deadline) yield return new WaitForFixedUpdate();
        Need(panels.All(p=>p.flowRate<=.005),"Rear-lit OX-STATs continued charging");
        Debug.Log(Tag+$"Two stock LSAM OX-STATs produced {sunlight:F2} EC/s in sunlight and stopped when turned away");
    }
    static Game RecoveryCheckpoint(string save, Guid[] pods)
    {
        string folder = Path.Combine(KSPUtil.ApplicationRootPath, "saves", save);
        var game = ConfigNode.Load(Path.Combine(folder, "joint-undocked.sfs"));
        var state = game.GetNode("GAME").GetNode("FLIGHTSTATE");
        var water = state.GetNodes("VESSEL").First(v => v.GetValue("sit") == "SPLASHED");
        for (int i = 0; i < pods.Length; i++)
        {
            var capsule = state.GetNodes("VESSEL").Single(v => Guid.Parse(v.GetValue("pid")) == pods[i]);
            foreach (string key in new[] { "sit", "landed", "splashed", "lat", "rot", "nrm" }) capsule.SetValue(key, water.GetValue(key));
            capsule.SetValue("lon", -71.80 + i * .06);
            capsule.SetValue("alt", .65);
            capsule.SetValue("hgt", .65);
            capsule.RemoveNode("ORBIT");
            capsule.AddNode(water.GetNode("ORBIT").CreateCopy());
        }
        game.Save(Path.Combine(folder, "capsules-splashed.sfs"));
        return GamePersistence.LoadGame("capsules-splashed", save, true, false);
    }

    // Use the packaged Shackleton terrain poses. Keep both Career vehicle and cabin IDs,
    // flight hardware, current breaker state and roster for the surface checks.
    static Game SurfaceCheckpoint(string save, Guid seaId, Guid ferryId)
    {
        string saves = Path.Combine(KSPUtil.ApplicationRootPath, "saves");
        var original = ConfigNode.Load(Path.Combine(saves, save, "career-starters.sfs"));
        var state = original.GetNode("GAME").GetNode("FLIGHTSTATE");
        var station = ConfigNode.Load(Path.Combine(saves, "scenarios", "FAM S2.5 Jamestown Blackout.sfs")).GetNode("GAME").GetNode("FLIGHTSTATE");
        var template = station.GetNodes("VESSEL").Single(n => n.GetNodes("PART").Any(p => p.GetValue("name") == "famAnnex"));
        var sea = state.GetNodes("VESSEL").Single(n => Guid.Parse(n.GetValue("pid")) == seaId);
        var ferry = state.GetNodes("VESSEL").Single(n => Guid.Parse(n.GetValue("pid")) == ferryId);
        var annex = template.CreateCopy();
        annex.SetValue("pid", sea.GetValue("pid"));
        annex.SetValue("persistentId", sea.GetValue("persistentId"));
        var originalParts = sea.GetNodes("PART").GroupBy(p => p.GetValue("name"))
            .ToDictionary(g => g.Key, g => new Queue<ConfigNode>(g));
        foreach (var part in annex.GetNodes("PART"))
        {
            // The shared deck assembly keeps its fitted hardware order in both craft, including four stock legs.
            var delivered = originalParts[part.GetValue("name")].Dequeue();
            foreach (var id in new[] { "uid", "persistentId", "mid", "launchID" }) part.SetValue(id, delivered.GetValue(id));
            if (part.GetValue("name") == "famAnnex")
            {
                var breaker = part.GetNodes("MODULE").Single(m => m.GetValue("name") == "FAMAnnexPower");
                part.RemoveNode(breaker);
                part.AddNode(delivered.GetNodes("MODULE").Single(m => m.GetValue("name") == "FAMAnnexPower").CreateCopy());
            }
        }
        annex.SetValue("ref", annex.GetNodes("PART")[0].GetValue("uid"));
        var landed = template.CreateCopy();
        foreach (var id in new[] { "name", "pid", "persistentId", "stg", "ref" }) landed.SetValue(id, ferry.GetValue(id));
        landed.RemoveNodes("PART");
        foreach (var p in ferry.GetNodes("PART"))
        {
            var piece = p.CreateCopy();
            foreach (var leg in piece.GetNodes("MODULE").Where(m => m.GetValue("name") == "ModuleWheelDeployment"))
            {
                leg.SetValue("position", 1, true);
                leg.SetValue("stateString", "Deployed", true);
            }
            landed.AddNode(piece);
        }
        (landed.GetNode("ACTIONGROUPS") ?? landed.AddNode("ACTIONGROUPS")).SetValue("Gear", "True, 0", true);
        var yard=ConfigNode.Load(Path.Combine(saves,"scenarios","FAM S2.2 Jamestown Expansion.sfs"));
        var parked=yard.GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL")
            .Single(v=>v.GetNodes("PART").Any(p=>p.GetValue("name")=="famLSAMRescueCab"));
        foreach(string field in new[]{"lat","lon","alt","hgt","rot","nrm"})
            landed.SetValue(field,parked.GetValue(field),true);
        landed.RemoveNodes("ORBIT");landed.AddNode(parked.GetNode("ORBIT").CreateCopy());
        state.RemoveNode(sea);
        state.RemoveNode(ferry);
        state.AddNode(annex);
        state.AddNode(landed);
        state.AddNode(station.GetNodes("VESSEL").Single(n => n.GetValue("name") == "Jamestown").CreateCopy());
        original.Save(Path.Combine(saves, save, "career-shackleton.sfs"));
        return GamePersistence.LoadGame("career-shackleton", save, true, false);
    }

    static IEnumerator CheckSurface(SeasonTwoFlightLog rescue, SeasonTwoFlightLog delivery, Guid annexId)
    {
        var ferry = FlightGlobals.ActiveVessel;
        var annex = FlightGlobals.FindVessel(annexId);
        float deadline = Time.realtimeSinceStartup + 20;
        while ((!annex.loaded || annex.packed || !ferry.Landed || !annex.Landed) && Time.realtimeSinceStartup < deadline)
            yield return new WaitForFixedUpdate();
        var cabin = ferry.parts.Single(p => p.partInfo.name == "famLSAMRescueCab");
        var shelter = annex.parts.Single(p => p.partInfo.name == "famAnnex");
        var breaker = shelter.FindModuleImplementing<FAMAnnexPower>();
        var annexCells = StockCells(shelter,4);
        Need(annexCells.All(p=>p.chargeRate==0),"The failed annex continued to feed power from its panels");
        Need(rescue.Check("RescueLanding") && breaker.tripped && !breaker.repaired && !rescue.Check("ResetPower"),
            $"Landed rescue did not bind the supplied LSAM and original failed annex. Ferry {ferry.situation}, annex {annex.situation}");
        var reset = breaker.Events["ResetBreaker"];
        Need(reset.active && reset.guiActiveUnfocused && reset.externalToEVAOnly, "Breaker is not an exterior EVA action");
        reset.Invoke();
        Need(breaker.tripped && !breaker.repaired, "The crew reset the breaker from inside the ferry");
        Need(!delivery.Check("AnnexDelivery"), "Commissioned a failed annex");
        foreach (var hatchPart in new[] {cabin, shelter}) Need(hatchPart.airlock != null &&
            !FlightEVA.HatchIsObstructedMore(hatchPart, hatchPart.airlock) && !FlightEVA.hatchInsideFairing(hatchPart),
            "Obstructed physical EVA hatch on " + hatchPart.partInfo.name);
        var crew = cabin.protoModuleCrew.ToArray();
        var airlock = typeof(KerbalEVA).GetField("currentAirlockPart", BindingFlags.Instance | BindingFlags.NonPublic);
        for (int i = 0; i < crew.Length; i++)
        {
            FlightGlobals.SetActiveVessel(ferry);
            yield return new WaitForSeconds(.5f);
            var eva = FlightEVA.fetch.spawnEVA(crew[i], cabin, cabin.airlock, true);
            yield return new WaitForSeconds(.5f);
            Need(eva != null && eva.vessel == FlightGlobals.ActiveVessel && !cabin.protoModuleCrew.Contains(crew[i]), "Stock LSAM EVA failed");
            var offset = cabin.airlock.InverseTransformPoint(eva.transform.position);
            var orientation = Quaternion.Inverse(cabin.airlock.rotation) * eva.transform.rotation;
            // Bring the EVA Kerbal to the second physical hatch. Let stock trigger contacts select its boarding part.
            for (int tick = 0; tick < 45 && (Part)airlock.GetValue(eva) != shelter; tick++)
            {
                eva.vessel.SetRotation(shelter.airlock.rotation * orientation, false);
                eva.vessel.SetPosition(shelter.airlock.TransformPoint(offset), false);
                eva.part.rb.velocity = shelter.rb.velocity;
                Physics.SyncTransforms();
                yield return new WaitForFixedUpdate();
            }
            Need((Part)airlock.GetValue(eva) == shelter, "The annex did not offer stock boarding at its hatch");
            if (i == 0)
            {
                reset.Invoke();
                Need(rescue.Check("ResetPower") && breaker.repaired && !breaker.tripped, "Nearby EVA breaker action did not restore the actual part");
                Need(annexCells.All(p=>Math.Abs(p.chargeRate-.35f)<.001f),"EVA repair did not reconnect all four stock panels");
                // The temporary base has no Season 1 contract key, just the released habitat and frame at Shackleton.
                double began = Planetarium.GetUniversalTime();
                while (!delivery.Check("AnnexDelivery") && Planetarium.GetUniversalTime() - began < 45)
                    yield return new WaitForSeconds(.4f);
                Need(delivery.Check("AnnexDelivery") && Planetarium.GetUniversalTime() - began >= 30,
                    "Replacement Jamestown could not commission the stable powered annex for 30 seconds");
            }
            eva.BoardPart(shelter);
            yield return new WaitForSeconds(1);
            Need(shelter.protoModuleCrew.Contains(crew[i]) && rescue.Check("ShelterCrew") == (i == 1), "Wrong stock boarding or shelter crew credit");
        }
        GamePersistence.SaveGame("annex-repaired", HighLogic.SaveFolder, SaveMode.OVERWRITE);
        var save = HighLogic.SaveFolder;
        yield return Focus(GamePersistence.LoadGame("annex-repaired", save, true, false), annexId);
        Need(rescue.Check("ResetPower") && rescue.Check("ShelterCrew"), "Real EVA repair or two-person shelter lost on quickload");
        Debug.Log(Tag + "Stock LSAM EVA, annex boarding triggers, outside-only reset, 30-second replacement-base commissioning, both original crew and save/reload passed");
    }
    static IEnumerator LaunchPathfinder(string file)
    {
        yield return new WaitForSecondsRealtime(1);
        var previous = FlightGlobals.ActiveVessel;
        string path = Path.Combine(KSPUtil.ApplicationRootPath, "Ships", "SPH", file);
        var manifest = VesselCrewManifest.FromConfigNode(ConfigNode.Load(path));
        var cockpit = manifest.GetCrewableParts().Single();
        var roster = HighLogic.CurrentGame.CrewRoster;
        var crew = roster.Crew.Where(k => k.rosterStatus == ProtoCrewMember.RosterStatus.Available).Take(2).ToList();
        while (crew.Count < 2) crew.Add(roster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew));
        for (int i = 0; i < crew.Count; i++) cockpit.AddCrewToSeat(crew[i], i);
        FlightDriver.StartWithNewLaunch(path, "Squad/Flags/default", "Runway", manifest);
        float deadline = Time.realtimeSinceStartup + 60;
        while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel == null ||
               FlightGlobals.ActiveVessel.packed || ReferenceEquals(FlightGlobals.ActiveVessel, previous))
        { Need(Time.realtimeSinceStartup < deadline, "Pathfinder never loaded on the runway"); yield return null; }
        yield return new WaitForSeconds(1);
    }
    static IEnumerator CheckPathfinderRollout()
    {
        yield return LaunchPathfinder("FAM S2 - Pathfinder Air Launch.craft");
        var plane = FlightGlobals.ActiveVessel;
        var flight = pathfinderFlight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        SetContractState(pathfinderFlight, Contracts.Contract.State.Active);
        flight.Register();
        Need(flight.Check("RunwayStart"), $"Stock SPH rollout did not bind the flight deck, carrier and pylon ({plane.launchedFrom}, {plane.situation})");
        Need(!flight.Check("AirRelease") && !flight.Check("PathfinderOrbit"), "The assembled, parked vehicle received release or orbit credit");
        var kerbin = plane.mainBody;
        Vector3d high = kerbin.GetWorldSurfacePosition(plane.latitude, plane.longitude + .4, 5200);
        Vector3d up = (high - kerbin.position).normalized;
        Vector3d east = Vector3d.Cross(kerbin.transform.up, up).normalized;
        var climb = new Orbit();
        climb.UpdateFromStateVectors((high - kerbin.position).xzy, (kerbin.getRFrmVel(high) + 185 * east + 15 * up).xzy, kerbin, Planetarium.GetUniversalTime());
        FlightGlobals.fetch.SetShipOrbit(kerbin.flightGlobalsIndex, climb.eccentricity, climb.semiMajorAxis, climb.inclination,
            climb.LAN, climb.meanAnomalyAtEpoch, climb.argumentOfPeriapsis, climb.epoch);
        yield return new WaitForSeconds(1);
        float deadline = Time.realtimeSinceStartup + 15;
        while ((plane.packed || !flight.Check("CarrierClimb")) && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(!plane.packed && flight.Check("CarrierClimb"), $"The complete carrier did not register in flight: {plane.situation}, {plane.altitude:F0} m");
        var pylon = plane.parts.Single(p => p.partInfo.name == "famCarrierPylon").FindModuleImplementing<ModuleDecouple>();
        pylon.Decouple();
        yield return new WaitForSeconds(1);
        Need(flight.Check("AirRelease") && !flight.Check("PathfinderOrbit"), "The actual atmospheric pylon separation did not register");
        FlightGlobals.fetch.SetShipOrbit(kerbin.flightGlobalsIndex, 0, kerbin.Radius + 90000, 0, 0, 0, 0, 0);
        deadline = Time.realtimeSinceStartup + 20;
        while (!flight.Check("PathfinderOrbit") && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(flight.Check("AirRelease") && flight.Check("PathfinderOrbit"), "The original orbiter did not retain its release and crew identity");
        Need(!flight.Check("KerbinEscort") && !flight.Check("MunEscort") && !flight.Check("RunwayReturn"),
            "An unrelated parking orbit received escort or runway credit");
        var save = HighLogic.SaveFolder;
        var flown = FlightGlobals.ActiveVessel;
        flown.ActionGroups.SetGroup(KSPActionGroup.Gear, true);
        yield return new WaitForSeconds(4);
        GamePersistence.SaveGame("career-pathfinder-orbit", save, SaveMode.OVERWRITE);
        string folder = Path.Combine(KSPUtil.ApplicationRootPath, "saves", save);
        var checkpoint = ConfigNode.Load(Path.Combine(folder, "career-pathfinder-orbit.sfs"));
        Guid freightId = ContractVesselTracker.Instance.GetAssociatedVessel(SeaDragonEscort.Freight).id;
        Guid planeId = flown.id;
        // These are objective-reader checkpoints with the original, separately spawned Career
        // ships. The continuous air-launch, intercept, injection and capture use the flight pilot.
        foreach (var body in new[] { kerbin, FlightGlobals.Bodies.Single(b => b.name == "Mun") })
        {
            bool lunar = body != kerbin;
            var pair = checkpoint.CreateCopy();
            var state = pair.GetNode("GAME").GetNode("FLIGHTSTATE");
            double epoch = double.Parse(state.GetValue("UT"), System.Globalization.CultureInfo.InvariantCulture);
            double radius = body.Radius + (lunar ? 35000 : 100000);
            foreach (var ship in state.GetNodes("VESSEL"))
            {
                Guid id = Guid.Parse(ship.GetValue("pid"));
                if (id != planeId && id != freightId) continue;
                ship.RemoveNode("ORBIT");
                var orbit = new Orbit(.05,.0001,radius,0,0,1.55 + (id == freightId ? (lunar ? 420 : 110) / radius : 0),epoch,body);
                new OrbitSnapshot(orbit).Save(ship.AddNode("ORBIT"));
                ship.SetValue("sit","ORBITING");
                ship.SetValue("landed",false);
                ship.SetValue("splashed",false);
            }
            string label = lunar ? "career-mun-escort" : "career-kerbin-rendezvous";
            pair.Save(Path.Combine(folder,label+".sfs"));
            yield return Focus(GamePersistence.LoadGame(label,save,true,false),planeId);
            deadline = Time.realtimeSinceStartup + 10;
            while (!flight.Check(lunar ? "MunEscort" : "KerbinEscort") && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
            Need(flight.Check(lunar ? "MunEscort" : "KerbinEscort"), "Independent escorted ships did not register at " + body.name);
            var cargo = FlightGlobals.FindVessel(freightId);
            var leader = FlightGlobals.ActiveVessel;
            Debug.Log(Tag + $"Escort encounter at {body.name}: {(cargo.GetWorldPos3D()-leader.GetWorldPos3D()).magnitude:F1} m, " +
                $"{(cargo.obt_velocity-leader.obt_velocity).magnitude:F2} m/s relative, separate flight IDs");
            Need(!flight.Check("RunwayReturn"), "Encounter received premature runway credit");
            if (!lunar)
            {
                deadline = Time.realtimeSinceStartup + 8;
                while (cargo.packed && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
                Need(!cargo.packed,"Close freighter did not enter stock physics");
                var tank = cargo.parts.Single(p => p.partInfo.name == "famSeaUpperTank");
                var engine = cargo.parts.Single(p => p.partInfo.name == "famSeaUpperMotor").FindModuleImplementing<ModuleEngines>();
                foreach (var rails in new[] { false,true })
                {
                    if (rails)
                    {
                        TimeWarp.SetRate(2,true);
                        deadline = Time.realtimeSinceStartup + 4;
                        while (!cargo.packed && Time.realtimeSinceStartup < deadline) yield return null;
                        Need(cargo.packed,"Freighter did not enter stock rails warp");
                    }
                    var prior = new ConfigNode(); flight.Save(prior);
                    double beforeDv = double.Parse(prior.GetValue("escortDeltaV"),System.Globalization.CultureInfo.InvariantCulture);
                    double lf = tank.Resources.Get("LiquidFuel").amount, ox = tank.Resources.Get("Oxidizer").amount, mass = cargo.GetTotalMass();
                    float until = Time.realtimeSinceStartup + 2;
                    while (Time.realtimeSinceStartup < until) { flight.Check("MunEscort"); yield return null; }
                    var after = new ConfigNode(); flight.Save(after);
                    double dv = double.Parse(after.GetValue("escortDeltaV"),System.Globalization.CultureInfo.InvariantCulture) - beforeDv;
                    double lfBurned = lf-tank.Resources.Get("LiquidFuel").amount, oxBurned = ox-tank.Resources.Get("Oxidizer").amount;
                    double fuelDv = 365 * 9.80665 * Math.Log(mass / (mass - .005*(lfBurned+oxBurned)));
                    Need(dv > .02 && Math.Abs(dv-fuelDv) < Math.Max(.025,dv*.01) && Math.Abs(lfBurned*11-oxBurned*9)<.01 &&
                        engine.EngineIgnited && engine.currentThrottle < .01, "Measured fuel debit or stock engine double thrust on " + (rails ? "rails" : "physics"));
                    Debug.Log(Tag+$"Escort {(rails ? "rails" : "physics")} used {lfBurned:F3} LF/{oxBurned:F3} Ox for {dv:F3} m/s, stock-mass propellant check {fuelDv:F3} m/s, throttle {engine.currentThrottle:F2}");
                }
                TimeWarp.SetRate(0,true);
                while (leader.packed) yield return null;
                var ledger = new ConfigNode(); flight.Save(ledger);
                Need(bool.Parse(ledger.GetValue("escortEngaged")) && !bool.Parse(ledger.GetValue("escortArrived")) &&
                    double.Parse(ledger.GetValue("escortDeltaV"), System.Globalization.CultureInfo.InvariantCulture) > 0,
                    "The independent resupply stage never executed a finite orbit-matching burn");
                flight = (SeasonTwoFlightLog)ContractBehaviour.LoadBehaviour(ledger,pathfinderFlight);
            }
        }
        var landed = checkpoint.GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL").Single(v => Guid.Parse(v.GetValue("pid")) == planeId);
        // The reference approach touched down 6 m off the centreline and rolled to this measured three-wheel stop.
        landed.SetValue("sit", "LANDED"); landed.SetValue("landed", true); landed.SetValue("splashed", false);
        landed.SetValue("landedAt", "KSC_Runway_Section_1", true); landed.SetValue("displaylandedAt", "#autoLOC_6002131", true);
        landed.SetValue("lat", "-0.05039002589626556"); landed.SetValue("lon", "-74.541182117947372");
        landed.SetValue("alt", "69.585232103592716"); landed.SetValue("hgt", "1.61274445");
        landed.SetValue("rot", "0.0757881999,-0.0911968872,-0.709492266,0.694665551"); landed.SetValue("nrm", "-0.0229933038,0.0318421721,-0.999228716");
        checkpoint.Save(Path.Combine(folder, "career-pathfinder-runway.sfs"));
        var persisted = new ConfigNode();
        flight.Save(persisted);
        var resumed = (SeasonTwoFlightLog)ContractBehaviour.LoadBehaviour(persisted, pathfinderFlight);
        yield return Focus(GamePersistence.LoadGame("career-pathfinder-runway", save, true, false), planeId);
        var deck = FlightGlobals.ActiveVessel.parts.Single(p => p.partInfo.name == "famPathfinder");
        deadline = Time.realtimeSinceStartup + 15;
        while (!resumed.Check("RunwayReturn") && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(resumed.Check("RunwayReturn"), $"The original flight deck and crew missed runway credit: {deck.vessel.situation}, {deck.vessel.srfSpeed:F1} m/s");
        var observer = deck.protoModuleCrew.First();
        deck.RemoveCrewmember(observer);
        Need(!resumed.Check("RunwayReturn"), "The Career runway accepted an incomplete launch crew");
        deck.AddCrewmember(observer);
        Need(resumed.Check("RunwayReturn"), "Reboarding the launch crew did not restore runway credit");
        CheckLegacyEscort(persisted,freightId);
        pathfinderFlight.Behaviours.OfType<SeasonTwoFlightLog>().Single().Unregister();
        Debug.Log(Tag + "Stock SPH rollout, atmospheric release, separate Kerbin and Mun encounters, persisted escort and the original crew's runway stop passed");
    }

    // A pre-escort accepted contract kept these IDs and the runway parameter, with no
    // freight behaviour. Use its original save schema so we also exercise lazy CC migration.
    static void CheckLegacyEscort(ConfigNode saved, Guid existingFreighter)
    {
        var prior = new ConfigNode();
        foreach (var item in saved.GetNodes("ASSET")) prior.AddNode(item.CreateCopy());
        foreach (string key in new[] { "crew","firstLaunch","released","releaseObserved" })
            foreach (string value in saved.GetValues(key)) prior.AddValue(key,value);
        var old = new ConfiguredContract { contractType = pathfinderFlight.contractType, subType = pathfinderFlight.subType };
        var log = new SeasonTwoFlightLog();
        old.AddBehaviour(log);
        log.Load(prior);
        SetContractState(old,Contracts.Contract.State.Cancelled);
        int count = FlightGlobals.Vessels.Count;
        Need(!log.Check("RunwayReturn") && FlightGlobals.Vessels.Count == count,"Cancelled legacy contract spawned a resupply flight");
        SetContractState(old,Contracts.Contract.State.Active);
        Need(!log.Check("RunwayReturn"),"Legacy runway parameter bypassed the escort");
        var supply = old.Behaviours.OfType<FlightFixture>().Single();
        var freight = ContractVesselTracker.Instance.GetAssociatedVessel(SeaDragonEscort.Freight);
        Need(freight != null && supply.PartId("famSeaUpperTank") != 0 && FlightGlobals.FindVessel(existingFreighter) != null &&
            log.LegacyEscortTitle.Contains("Rendezvous"),"Accepted legacy contract lost its rendezvous, existing ship or freight identity");
        int migrated = FlightGlobals.Vessels.Count;
        Need(!log.Check("RunwayReturn") && FlightGlobals.Vessels.Count == migrated && old.Behaviours.OfType<FlightFixture>().Count() == 1,
            "Legacy Career created a second resupply flight");
        Debug.Log(Tag + "Pre-escort Career retained its accepted runway parameter, displayed the new rendezvous and created one independent CC freighter; cancelled Career created none");
    }
    static void FullThrottle(FlightCtrlState state) { state.mainThrottle = 1; }

}
