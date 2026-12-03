using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using FAMSeasons;
using KSP.UI.Screens;
using KSP.UI.Screens.Flight.Dialogs;
using UnityEngine;

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public sealed class ScenarioMenuProbe : MonoBehaviour
{
    private const BindingFlags Nonpublic = BindingFlags.Instance | BindingFlags.NonPublic;
    private string output;
    private IEnumerator Start()
    {
        output = Environment.GetEnvironmentVariable("FAM_SCENARIO_TEST_DIR");
        if (string.IsNullOrWhiteSpace(output))
            yield break;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground = true;
        var probe = Test();
        while (true)
        {
            object step;
            try
            {
                if (!probe.MoveNext())
                    break;
                step = probe.Current;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                File.WriteAllText(Path.Combine(output, "error.txt"), error.ToString());
                Application.Quit(1);
                yield break;
            }
            yield return step;
        }
        string result=Environment.GetEnvironmentVariable("FAM_SCENARIO_TEST_ONLY")=="expansion"
            ? "Jamestown expansion menu start and resume passed."
            : "All eight menu entries and both Jamestown resumes passed.";
        Debug.Log("[FAM Scenario Probe] "+result);
        File.WriteAllText(Path.Combine(output, "passed.txt"),result+"\n");
        Application.Quit();
    }

    private IEnumerator Test()
    {
        string[] titles = { "FAM S1.1 - Red Mun", "FAM S1.2 - Apollo 11", "FAM S1.3 - Jamestown Campaign", "FAM S1.3 - Jamestown Campaign",
            "FAM S2.1 Sea Dragon", "FAM S2.3 Pathfinder", "FAM S2.4 Apollo-Soyuz","FAM S2.5 Jamestown Blackout",
            "FAM S2.2 Jamestown Expansion", "FAM S2.2 Jamestown Expansion" };
        string[] vessels = { "Red Mun", "Apollo 11", "Falcon", "Falcon", "FAM S2 - Sea Dragon Delivery","FAM S2 - Pathfinder Air Launch","FAM S2 - Apollo","LSAM","FAM S2 - Power Hall Delivery","FAM S2 - Power Hall Delivery" };
        string[] engines = { "famN1AMotor", "famSaturnICMotor" };
        int first=Environment.GetEnvironmentVariable("FAM_SCENARIO_TEST_ONLY")=="expansion" ? 8 : 0;
        for (int i = first; i < titles.Length; i++)
        {
            if (i != first)
                HighLogic.LoadScene(GameScenes.MAINMENU);
            float deadline = Time.realtimeSinceStartup + 30;
            MainMenu menu = null;
            while (HighLogic.LoadedScene != GameScenes.MAINMENU || (menu = FindObjectOfType<MainMenu>()) == null)
            {
                Need(Time.realtimeSinceStartup < deadline, "Timed out loading the main menu");
                yield return null;
            }
            yield return new WaitForSecondsRealtime(4.0f);
            Method(menu, "StartScenario");
            ScenarioLoadDialog dialog = null;
            while ((dialog = FindObjectOfType<ScenarioLoadDialog>()) == null ||
                !((IEnumerable)Field(dialog, "saves").GetValue(dialog)).Cast<object>().Any())
            {
                Need(Time.realtimeSinceStartup < deadline, "Timed out opening the stock scenario dialog");
                yield return null;
            }
            var selected = ((IEnumerable)Field(dialog, "saves").GetValue(dialog)).Cast<object>()
                .Single(save => (string)Field(save, "name").GetValue(save) == titles[i]);
            Need((bool)Method(selected, "CanRestart") == (i == 3 || i==9), titles[i] + " selected an unexpected start or resume");
            var selectedPath = (string)Method(selected, "LoadPath");
            Debug.Log("[FAM Scenario Probe] Menu loads " + selectedPath);
            if (i < 2)
            {
                var authored = ConfigNode.Load(selectedPath).GetNode("GAME").GetNode("FLIGHTSTATE").GetNode("VESSEL");
                Need(authored.GetValue("sit") == "PRELAUNCH" && authored.GetValue("landedAt") == "LaunchPad",
                    titles[i] + " must start prelaunch at the launchpad");
            }
            yield return new WaitForSecondsRealtime(0.5f);
            Field(dialog, "selectedGame").SetValue(dialog, selected);
            Method(dialog, "OnButtonLoad");

            if (i == 3 || i==9)
            {
                yield return new WaitForSecondsRealtime(3f);
                if (HighLogic.LoadedScene == GameScenes.SPACECENTER)
                    FlightDriver.StartAndFocusVessel(HighLogic.CurrentGame, 0);
            }
            deadline = Time.realtimeSinceStartup + 45;
            while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel == null ||
                FlightGlobals.ActiveVessel.packed)
            {
                Need(Time.realtimeSinceStartup < deadline, "Timed out entering flight for " + titles[i]);
                yield return null;
            }
            yield return new WaitForSecondsRealtime(1.5f);
            var vessel = FlightGlobals.ActiveVessel;
            Need(HighLogic.CurrentGame.Mode == Game.Modes.SCENARIO && Contracts.ContractSystem.Instance == null,
                "Standalone scenarios should have a checklist without Career offers");
            var guide = FindObjectOfType<FAMScenarioObjectives>();
            Need(vessel.vesselName == vessels[i] && guide != null, "Wrong vessel or missing checklist on " + titles[i]);
            Debug.Log($"[FAM Scenario Probe] {vessel.vesselName} {vessel.situation}, {vessel.parts.Count} parts, crew {vessel.GetVesselCrew().Count}, stage {StageManager.CurrentStage}");
            if (i>=4)
            {
                if (i==9)
                {
                    Need(Progress(guide)==1 && vessel.Landed && vessel.parts.All(p=>p.partInfo.name!="famSeaHeavyCradle"),"The Scenarios menu lost the parked hall or began the construction checklist again");
                    Debug.Log("[FAM Scenario Probe] The menu resumed the expansion after landing the hall with the individual cargo still awaiting assembly.");
                    continue;
                }
                Need(Progress(guide)==0 && vessel.GetVesselCrew().Count==(i==4 || i==8 ? 0 : 2),"Fresh Season 2 checklist and crew");
                if (i==4) Need(vessel.Splashed && StageManager.CurrentStage==4,"Sea Dragon offshore stage");
                if (i==5) Need(vessel.Landed && Math.Abs(vessel.latitude+.0486)<.002 && StageManager.CurrentStage==3,"Carrier on runway");
                if (i==6) Need(vessel.orbit.PeA>99000 && FlightGlobals.Vessels.Any(v=>v.vesselName=="FAM S2 - Soyuz"),"Joint orbit");
                if (i==7)
                {
                    Need(vessel.mainBody.flightGlobalsIndex==2 && vessel.orbit.PeA>6000,"Polar rescue start");
                    var completed = FlightGlobals.Vessels.Single(v=>v.vesselName=="Jamestown");
                    var wing = completed.protoVessel.protoPartSnapshots;
                    Need(completed.Landed && completed.GetVesselCrew().Count == 4 &&
                         wing.SelectMany(p=>p.modules).Count(m=>m.moduleName=="ModuleDockingNode" &&
                             (m.moduleValues.GetValue("state") ?? "").StartsWith("Docked ("))==14,
                         "The Blackout finale must show the staffed, docked outpost from Expansion");
                }
                if (i==8)
                {
                    Need(vessel.mainBody.flightGlobalsIndex==2 && Math.Abs(vessel.orbit.PeA-15000)<10 &&
                        StageManager.CurrentStage==2, "Polar power hall with armed transfer stage");
                    var yard = FlightGlobals.Vessels.Where(v=>v!=vessel && v.Landed && v.mainBody==vessel.mainBody).ToArray();
                    var loads = yard.Where(v=>v.protoVessel.protoPartSnapshots.Any(p=>p.partName=="famYardFreightLander")).ToArray();
                    var cargo = new[]{"famExpansionTransporter","famExpansionHoist","famExpansionPassage","famExpansionJunction",
                                      "famExpansionCollar","famExpansionElbow","famExpansionLab","famExpansionCrown"};
                    Need(loads.Length==cargo.Length && cargo.All(kind=>loads.Count(v=>v.protoVessel.protoPartSnapshots.Any(p=>p.partName==kind))==1)
                         && loads.All(v=>v.protoVessel.protoPartSnapshots.Count(p=>cargo.Contains(p.partName))==1),
                         "The eight advance loads must each be secured on their own landed freight unit");
                    Need(yard.Any(v=>v.vesselName=="Jamestown") &&
                         yard.Any(v=>v.protoVessel.protoPartSnapshots.Any(p=>p.partName=="famLSAMRescueCab") && v.GetVesselCrew().Count==2),
                         "Construction must start at the original habitat with an independent crew ferry");
                    var shelter = yard.Single(v=>v.vesselName.EndsWith("Annex"));
                    var breaker = shelter.protoVessel.protoPartSnapshots[0].modules.Single(m=>m.moduleName=="FAMAnnexPower").moduleValues;
                    Need(!bool.Parse(breaker.GetValue("tripped")) && !bool.Parse(breaker.GetValue("repaired")) &&
                         shelter.GetVesselCrew().Count==0,"Expansion needs the working annex before the blackout");
                    deadline=Time.realtimeSinceStartup+9;
                    while (!StageManager.CanSeparate && Time.realtimeSinceStartup<deadline) yield return new WaitForFixedUpdate();
                    Need(StageManager.CanSeparate,"Heavy shroud cannot stage");
                    StageManager.ActivateNextStage();
                    yield return new WaitForSeconds(1);
                    Need(vessel.parts.All(p=>p.partInfo.name!="famSeaHeavyCradle") && Progress(guide)==0,"Releasing the shroud should leave the landing objective open");
                    var folder=HighLogic.SaveFolder;
                    GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(GameScenes.FLIGHT),"expansion-shroud",folder,SaveMode.OVERWRITE);
                    var path=Path.Combine(KSPUtil.ApplicationRootPath,"saves",folder,"expansion-shroud.sfs");
                    var checkpoint=ConfigNode.Load(path);
                    var state=checkpoint.GetNode("GAME").GetNode("FLIGHTSTATE");
                    var bay=state.GetNodes("VESSEL").Single(n=>n.GetValue("name")=="Jamestown");
                    var deck=state.GetNodes("VESSEL").Single(n=>Guid.Parse(n.GetValue("pid"))==vessel.id);
                    foreach (string key in new[]{"lat","alt","rot","nrm","landed","sit","skipGroundPositioning","prst"})
                        deck.SetValue(key,bay.GetValue(key),true);
                    var site=GameDatabase.Instance.GetConfigNodes("FAM_JAMESTOWN_SITE").Single();
                    var aim=site.GetNodes("PAD").Single(p=>p.GetValue("role")=="hall");
                    var culture=System.Globalization.CultureInfo.InvariantCulture;
                    double r=FlightGlobals.Bodies.Single(b=>b.name=="Mun").Radius,lat=double.Parse(bay.GetValue("lat"),culture);
                    double lon=double.Parse(bay.GetValue("lon"),culture);
                    deck.SetValue("lat",lat+double.Parse(aim.GetValue("north"),culture)*180/Math.PI/r);
                    deck.SetValue("lon",lon+double.Parse(aim.GetValue("east"),culture)*180/Math.PI/r/Math.Cos(lat*Math.PI/180));
                    deck.SetValue("alt",double.Parse(aim.GetValue("ground"),culture)+1.86);
                    deck.SetValue("hgt",1.86);
                    deck.RemoveNodes("ORBIT");
                    deck.AddNode(bay.GetNode("ORBIT").CreateCopy());
                    var staged=GamePersistence.LoadGameCfg(checkpoint,folder,true,false);
                    int index=staged.flightState.protoVessels.FindIndex(v=>v.vesselID==vessel.id);
                    FlightDriver.StartAndFocusVessel(staged,index);
                    deadline=Time.realtimeSinceStartup+45;
                    while (Time.realtimeSinceStartup<deadline && (!FlightGlobals.ready || !HighLogic.LoadedSceneIsFlight ||
                           FlightGlobals.ActiveVessel==vessel || FlightGlobals.ActiveVessel?.Landed!=true ||
                           (guide=FindObjectOfType<FAMScenarioObjectives>())==null || Progress(guide)!=1)) yield return null;
                    Need(guide!=null && Progress(guide)==1,"The released hall at the historic base did not advance the construction checklist");
                    GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(GameScenes.FLIGHT),"persistent",folder,SaveMode.OVERWRITE);
                }
                continue;
            }
            if (i < 2)
            {
                // KSP can change PRELAUNCH to LANDED as the stack settles on the pad.
                bool onPad = vessel.Landed && vessel.mainBody.bodyName == "Kerbin" &&
                             Math.Abs(vessel.latitude + 0.0972078) < 0.001 && Math.Abs(vessel.longitude + 74.5576741) < 0.001;
                Need(onPad && StageManager.CurrentStage == 8 - i,
                    titles[i] + " needs the correct pad stage");
                Need(vessel.GetVesselCrew().Count == i + 2, titles[i] + " has wrong crew count");
                var engine = vessel.parts.Single(part => part.partInfo.name == engines[i]).Modules.OfType<ModuleEnginesFX>().Single();
                Need(!engine.EngineIgnited && vessel.Landed, "The first engine must start shut down on the pad");
                yield return new WaitForEndOfFrame();
                Capture(i == 0 ? "red-mun-menu" : "apollo-menu");

                double initial = vessel.altitude;
                vessel.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
                vessel.OnFlyByWire += Throttle;
                FlightInputHandler.state.mainThrottle = 1;
                StageManager.ActivateNextStage();
                deadline = Time.realtimeSinceStartup + 15f;
                while ((vessel.Landed || vessel.altitude <= initial + 1) && Time.realtimeSinceStartup < deadline)
                    yield return new WaitForFixedUpdate();
                Need(engine.EngineIgnited && !vessel.Landed && vessel.altitude > initial + 1, "No liftoff for " + titles[i]);
                Debug.Log($"[FAM Scenario Probe] {vessel.vesselName} lifted off and climbed {vessel.altitude - initial:0.0} m.");
                vessel.OnFlyByWire -= Throttle;
                FlightInputHandler.state.mainThrottle = 0;
            }
            if (i == 2)
            {
                Need(vessel.Landed && Progress(guide) == 0, "Falcon needs a fresh checklist on the Mun");
                var corer = vessel.parts.Single(part => part.partInfo.name == "famIceCorer").Modules.OfType<ModuleScienceExperiment>().Single();
                yield return new WaitForEndOfFrame();
                var camera = FlightCamera.fetch;
                var surface = (vessel.GetWorldPos3D() - vessel.mainBody.position).normalized;
                var sunlight = (Planetarium.fetch.Sun.position - vessel.mainBody.position).normalized;
                double sun = Math.Asin(Vector3d.Dot(surface, sunlight)) * Mathf.Rad2Deg;
                // The current polar shelf sees the Sun at 6.7°, above a 1.0° local skyline.
                Need(sun >= 5, $"Falcon needs a daylight start (Sun elevation {sun:0.0}°)");
                var front = (Vector3)Vector3d.Exclude(surface, sunlight).normalized;
                var view = Quaternion.AngleAxis(20, (Vector3)surface) * front + 0.12f * (Vector3)surface;
                camera.setModeImmediate(FlightCamera.Modes.FREE);
                camera.SetDistanceImmediate(12);
                camera.SetCamCoordsFromPosition((Vector3)vessel.GetWorldPos3D() + 12 * view.normalized);
                yield return new WaitForSecondsRealtime(1.0f);
                yield return new WaitForEndOfFrame();
                Capture("jamestown-daylight");
                Debug.Log($"[FAM Scenario Probe] Falcon day start: {sun:0.0}° Sun elevation.");

                var run = corer.Events["DeployExperiment"];
                Need(run.active && run.guiName == "Drill a regolith core", "The sampler action must be available on Falcon");
                run.Invoke();
                ExperimentsResultDialog results = null;
                while ((results = FindObjectOfType<ExperimentsResultDialog>()) == null)
                {
                    Need(Time.realtimeSinceStartup < deadline, "The sampler did not open its science results");
                    yield return null;
                }
                yield return new WaitForSecondsRealtime(0.7f);
                Need(Progress(guide) == 0, "The checklist advanced before the experiment was kept");
                Method(results, "onBtnDiscard");
                yield return new WaitForSecondsRealtime(0.7f);
                Need(Progress(guide) == 0 && !corer.GetData().Any(), "Discarding the sample must leave the first step open");
                run.Invoke();
                while ((results = FindObjectOfType<ExperimentsResultDialog>()) == null)
                {
                    Need(Time.realtimeSinceStartup < deadline, "A discarded sample could not be collected again");
                    yield return null;
                }
                Method(results, "onBtnKeep");
                yield return new WaitForSecondsRealtime(0.7f);
                Need(Progress(guide) == 1, "Keeping the core did not advance the checklist");
                yield return new WaitForEndOfFrame();
                Capture("jamestown-next-step");
                GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(GameScenes.FLIGHT), "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                Debug.Log("[FAM Scenario Probe] Kept Falcon's core and saved step 2.");
            }
            if (i == 3)
            {
                Need(Progress(guide) == 1, "Resuming Jamestown lost the core objective");
                Need(vessel.parts.Single(part => part.partInfo.name == "famIceCorer").Modules.OfType<ModuleScienceExperiment>()
                    .Single().GetData().Any(data => data.subjectID.StartsWith("famPolarCore@MunSrfLanded")),
                    "Resuming Jamestown lost the sample");
                Debug.Log("[FAM Scenario Probe] The menu resumed Falcon with its core and checklist progress.");
            }
        }
    }


    private static int Progress(FAMScenarioObjectives guide)
    {
        var plan = Field(guide, "plan").GetValue(guide);
        return (int)plan.GetType().GetProperty("Completed").GetValue(plan);
    }

    private static void Throttle(FlightCtrlState state) { state.mainThrottle = 1; }
    private static FieldInfo Field(object obj, string field) => obj.GetType().GetField(field, Nonpublic | BindingFlags.Public);
    private static object Method(object obj, string method) => obj.GetType().GetMethod(method, Nonpublic | BindingFlags.Public).Invoke(obj, null);
    private static void Need(bool okay, string message)
    {
        if (!okay)
            throw new InvalidOperationException(message);
    }

    private void Capture(string name)
    {
        var shot = ScreenCapture.CaptureScreenshotAsTexture();
        File.WriteAllBytes(Path.Combine(output, name + ".png"), shot.EncodeToPNG());
        Destroy(shot);
    }
}
