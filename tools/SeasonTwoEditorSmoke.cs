// Run in a fresh isolated game against the package installed by test_campaign.py.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using KSP.UI.Screens;
using UnityEngine;

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public sealed class SeasonTwoEditorSmoke : MonoBehaviour
{
    private const string Folder="For All Kerbalkind Sandbox";
    private string output;

    private IEnumerator Start()
    {
        output=Environment.GetEnvironmentVariable("FAM_EDITOR_TEST_DIR");
        if (String.IsNullOrEmpty(output)) yield break;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground=true;
        var checks=new Stack<IEnumerator>();
        var previousFerry = Environment.GetEnvironmentVariable("FAM_LSAM_LEGACY_SAVE");
        var practice = Environment.GetEnvironmentVariable("FAM_REFUEL_DEMO_SAVE");
        string passed;
        if (!String.IsNullOrEmpty(practice))
        {
            checks.Push(OpenRefuelingDemo(practice));
            passed = "Landed LSAM and annex refueling practice";
        }
        else if (!String.IsNullOrEmpty(previousFerry))
        {
            checks.Push(CheckPreviousFerry(ConfigNode.Load(previousFerry)));
            passed = "Previous rescue ferry";
        }
        else
        {
            checks.Push(CheckEditor());
            passed = "Sandbox catalogue, VAB, SPH, optional flight demos and previous rescue ferry";
        }
        while (checks.Count>0)
        {
            object item;
            try
            {
                var current=checks.Peek();
                if (!current.MoveNext()) { checks.Pop(); continue; }
                item=current.Current;
            }
            catch (Exception e)
            {
                Debug.LogError("[FAM Editor] "+e);
                File.WriteAllText(Path.Combine(output,"editor-error.txt"),e.ToString());
                Application.Quit(1); yield break;
            }
            if (item is IEnumerator nested) checks.Push(nested);
            else yield return item;
        }
        Debug.Log("[FAM Editor] PASS " + passed);
        File.WriteAllText(Path.Combine(output,"editor-passed.txt"), passed + " passed.\n");
        Application.Quit();
    }

    private static IEnumerator Await(Func<bool> condition,string label)
    {
        float expires=Time.realtimeSinceStartup+70f;
        while (!condition())
        {
            if (Time.realtimeSinceStartup>expires) throw new TimeoutException(label);
            yield return null;
        }
    }

    private IEnumerator CheckEditor()
    {
        yield return Await(()=>FindObjectOfType<MainMenu>()!=null,"Main menu");
        string gameRoot=KSPUtil.ApplicationRootPath;
        string folder=Path.Combine(gameRoot,"saves",Folder);
        if (File.Exists(Path.Combine(folder,"persistent.sfs"))) throw new IOException("A fresh isolated Sandbox is required.");
        var settings=GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,GameParameters.Preset.Normal);
        var game=GamePersistence.CreateNewGame(Folder,Game.Modes.SANDBOX,settings,"Squad/Flags/default",GameScenes.SPACECENTER,EditorFacility.None);
        HighLogic.SaveFolder=Folder;
        HighLogic.CurrentGame=game;
        GameEvents.onGameNewStart.Fire(); game.Start();
        yield return Await(()=>HighLogic.LoadedScene==GameScenes.SPACECENTER && SpaceCenter.Instance!=null,"Sandbox Space Center");
        GamePersistence.SaveGame("persistent",Folder,SaveMode.OVERWRITE);
        File.Copy(Path.Combine(folder,"persistent.sfs"),Path.Combine(output,"clean-sandbox.sfs"),true);
        var craftFiles=Directory.GetFiles(Path.Combine(gameRoot,"Ships"),"FAM S* - *.craft",SearchOption.AllDirectories);
        foreach (var facility in new[]{EditorFacility.VAB,EditorFacility.SPH})
        {
            var files=craftFiles.Where(p=>new DirectoryInfo(Path.GetDirectoryName(p)).Name==facility.ToString())
                                .OrderBy(p=>p).ToArray();
            if (files.Length==0) throw new InvalidDataException("Empty "+facility);
            bool first=true;
            foreach (var path in files)
            {
                var design=ConfigNode.Load(path);
                string name=design.GetValue("ship");
                if (first) EditorDriver.StartAndLoadVessel(path,facility);
                else EditorLogic.LoadShipFromFile(path);
                yield return Await(()=>EditorLogic.fetch!=null && EditorLogic.fetch.ship!=null &&
                    EditorLogic.fetch.ship.shipName==name && EditorLogic.fetch.ship.parts.Count==design.GetNodes("PART").Length,name);
                Debug.Log("[FAM Editor] Loaded "+facility+" "+name+" ("+EditorLogic.fetch.ship.parts.Count+" parts)");
                if (first && facility==EditorFacility.VAB) yield return Catalogue(gameRoot);
                // Stock writes the editor thumbnail asynchronously after loading each craft.
                // Give the renderer the next frames before replacing its ship or its camera.
                yield return new WaitForSecondsRealtime(2.5f);
                first=false;
            }
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return Await(()=>HighLogic.LoadedScene==GameScenes.SPACECENTER && SpaceCenter.Instance!=null,"Return from "+facility);
            yield return new WaitForSecondsRealtime(1.0f);
        }
        foreach (var source in Directory.GetFiles(Path.Combine(output,"sandbox-demos"),"*.sfs").OrderBy(p=>p))
        {
            var state=ConfigNode.Load(source);
            var snapshot=GamePersistence.LoadGameCfg(state,Folder,true,false);
            if (snapshot==null || snapshot.Mode!=Game.Modes.SANDBOX) throw new InvalidDataException(source);
            HighLogic.CurrentGame=snapshot;
            HighLogic.SaveFolder=Folder;
            GamePersistence.UpdateScenarioModules(snapshot);GameEvents.onGameStateCreated.Fire(snapshot);
            snapshot.Start();
            var flight=state.GetNode("GAME").GetNode("FLIGHTSTATE");
            var active=flight.GetNodes("VESSEL")[int.Parse(flight.GetValue("activeVessel") ?? "0")];
            var activeId=Guid.Parse(active.GetValue("pid"));
            yield return Await(()=>HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel!=null &&
                !FlightGlobals.ActiveVessel.packed && FlightGlobals.ActiveVessel.id==activeId,active.GetValue("name"));
            if (Path.GetFileNameWithoutExtension(source) == "Jamestown - Surface Refueling")
            {
                yield return CheckRefuelingDemo();
                continue;
            }
            if (!active.GetNodes("PART").Any(p=>p.GetValue("name")=="famPathfinder"))
            {
                Debug.Log("[FAM Editor] Loaded practice vessel "+active.GetValue("name")+" from "+Path.GetFileName(source));
                continue;
            }
            string payload=Path.GetFileName(source).Contains("Depot") ? "famDepotPallet" :
                           Path.GetFileName(source).Contains("Junction") ? "famStationNode" : "famPathfinderRelay";
            yield return Await(()=>HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel!=null &&
                !FlightGlobals.ActiveVessel.packed && FlightGlobals.ActiveVessel.parts.Any(p=>p.partInfo.name==payload),payload);
            var vessel=FlightGlobals.ActiveVessel;
            if(vessel.orbit.PeA<99000 || vessel.GetVesselCrew().Count!=2) throw new InvalidDataException("Invalid demo orbit or crew");
            var bus=vessel.parts.Single(p=>p.partInfo.name==payload);
            if(bus.children.Count(p=>p.partInfo.name=="solarPanels5" && p.FindModuleImplementing<ModuleDeployableSolarPanel>()!=null)!=2 ||
                bus.FindModuleImplementing<ModuleDeployableSolarPanel>()!=null)
                throw new InvalidDataException("The payload must carry two independent stock OX-STATs: "+payload);
            Debug.Log("[FAM Editor] Loaded optional orbit "+payload+" at "+vessel.orbit.PeA+" m");
        }
        var previous = ConfigNode.Load(Path.Combine(gameRoot,"saves","scenarios","FAM S2.5 Jamestown Blackout.sfs"));
        var ferry = previous.GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL").Single(v => v.GetValue("name")=="LSAM");
        var parts = ferry.GetNodes("PART");
        var cab = parts.Single(p => p.GetValue("name")=="famLSAMRescueCab");
        cab.SetValue("name","famLSAMCab");
        // The original preview cabin supplied its own solar module. Remove the two newer
        // roof fittings and keep all later parent indices valid in that old flight record.
        var retained=parts.Where(p=>p.GetValue("name")!="solarPanels5").ToArray();
        foreach (var part in retained)
        {
            int parent=int.Parse(part.GetValue("parent"));
            if(parent>=0 && parent<parts.Length)
                part.SetValue("parent",Array.IndexOf(retained,parts[parent]));
        }
        foreach (var cell in parts.Where(p=>p.GetValue("name")=="solarPanels5")) ferry.RemoveNode(cell);
        parts.Single(p => p.GetValue("name")=="famLSAMRescueFrame").SetValue("name","famLSAMDriveFrame");
        var center = ConfigNode.ParseVector3(parts.Single(p => p.GetValue("name")=="famLSAMDriveTank").GetValue("position"));
        foreach (var leg in parts.Where(p => p.GetValue("name")=="miniLandingLeg"))
        {
            var point = ConfigNode.ParseVector3(leg.GetValue("position"));
            var offset = point-center;
            leg.SetValue("position",ConfigNode.WriteVector(point-.055f*new Vector3(offset.x,0,offset.z).normalized-.09f*Vector3.up));
        }
        yield return CheckPreviousFerry(previous);
    }

    private static IEnumerator OpenRefuelingDemo(string path)
    {
        yield return Await(() => FindObjectOfType<MainMenu>() != null, "Main menu");
        Directory.CreateDirectory(Path.Combine(KSPUtil.ApplicationRootPath, "saves", Folder));
        var game = GamePersistence.LoadGameCfg(ConfigNode.Load(path), Folder, true, false);
        if (game == null || game.Mode != Game.Modes.SANDBOX) throw new InvalidDataException(path);
        HighLogic.CurrentGame = game;
        HighLogic.SaveFolder = Folder;
        GamePersistence.UpdateScenarioModules(game);
        GameEvents.onGameStateCreated.Fire(game);
        game.Start();
        yield return CheckRefuelingDemo();
    }

    private static IEnumerator CheckRefuelingDemo()
    {
        yield return Await(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready &&
            FlightGlobals.ActiveVessel != null && FlightGlobals.ActiveVessel.Landed &&
            FlightGlobals.ActiveVessel.parts.Any(p => p.partInfo.name == "famLSAMRescueCab") &&
            FlightGlobals.Vessels.Any(v => v.loaded && !v.packed && v.Landed &&
                v.parts.Any(p => p.partInfo.name == "famAnnex")), "Parked ferry and annex at Shackleton");
        var ferry = FlightGlobals.ActiveVessel;
        var annex = FlightGlobals.Vessels.Single(v => v.loaded && v.parts.Any(p => p.partInfo.name == "famAnnex"));
        yield return Await(() => !ferry.packed && ferry.srfSpeed < .5 && annex.srfSpeed < .5, "Landed fittings settle");
        var receive = ferry.parts.Single(p => p.partInfo.name == "famLSAMRescueCab");
        var supply = annex.parts.Single(p => p.partInfo.name == "famAnnex");
        var distance = Vector3.Distance((receive.FindModelTransform("fuelCoupling") ?? receive.airlock).position,
                                       (supply.FindModelTransform("fuelCoupling") ?? supply.airlock).position);
        if (ferry.GetVesselCrew().Count != 2 || distance < 6 || distance > 25 ||
            receive.Modules["FAMSurfaceService"] == null || supply.Modules["FAMSurfaceService"] == null)
            throw new InvalidDataException("Surface practice must open with two accessible parked fittings and two crew");
        foreach (string resource in new[]{"LiquidFuel", "Oxidizer"})
        {
            double free = ferry.parts.Sum(p => (p.Resources.Get(resource)?.maxAmount ?? 0) - (p.Resources.Get(resource)?.amount ?? 0));
            double stock = annex.parts.Sum(p => p.Resources.Get(resource)?.amount ?? 0);
            if (free < 1 || stock < free) throw new InvalidDataException("Surface practice lacks tank capacity or supply for " + resource);
        }
        Debug.Log("[FAM Editor] Loaded surface refueling demo, fittings " + distance.ToString("F1") + " m apart");
    }

    private IEnumerator CheckPreviousFerry(ConfigNode save)
    {
        var ferry = save.GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL").Single(v => v.GetValue("name")=="LSAM");
        var parts = ferry.GetNodes("PART");
        var frameId = uint.Parse(parts.Single(p => p.GetValue("name")=="famLSAMDriveFrame").GetValue("uid"));
        var crew = parts.SelectMany(p => p.GetValues("crew")).OrderBy(n => n).ToArray();
        var state = GamePersistence.LoadGameCfg(save,Folder,true,false);
        HighLogic.CurrentGame=state; HighLogic.SaveFolder=Folder;
        GamePersistence.UpdateScenarioModules(state); GameEvents.onGameStateCreated.Fire(state); state.Start();
        yield return Await(()=>HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel!=null &&
            FlightGlobals.ActiveVessel.vesselName=="LSAM" && !FlightGlobals.ActiveVessel.packed,"Previous rescue save");
        var vessel=FlightGlobals.ActiveVessel;
        if(vessel.rootPart.partInfo.name!="famLSAMCab" || vessel.rootPart.FindModuleImplementing<ModuleDeployableSolarPanel>()==null)
            throw new InvalidDataException("The existing flight lost its original solar-equipped cabin");
        var frame=vessel.parts.Single(p=>p.flightID==frameId);
        var tank=vessel.parts.Single(p=>p.partInfo.name=="famLSAMDriveTank");
        var legs=vessel.parts.Where(p=>p.partInfo.name=="miniLandingLeg").ToArray();
        if (frame.partInfo.name!="famLSAMRescueFrame" || legs.Length!=4 || legs.Any(p=>p.parent!=tank) ||
            !crew.SequenceEqual(vessel.GetVesselCrew().Select(c=>c.name).OrderBy(n=>n))) throw new InvalidDataException("Legacy rescue identity or stock gear changed");
        foreach (var leg in legs)
        {
            var point=tank.transform.InverseTransformPoint(leg.transform.position);
            if (Mathf.Abs(new Vector2(point.x,point.z).magnitude-1.313678f)>.02f || Mathf.Abs(point.y+.151441f)>.02f)
                throw new InvalidDataException("Legacy LT-05 mount "+point);
        }
        Debug.Log("[FAM Editor] Existing ferry retained its crew and frame flight ID, with four LT-05s on the corrected mounting planes");
    }

    private IEnumerator Catalogue(string gameRoot)
    {
        yield return Await(()=>PartCategorizer.Ready && EditorPartList.Instance!=null,"Stock catalogue");
        var ids=Directory.GetFiles(Path.Combine(gameRoot,"GameData","FAMSeasons","Season2","Parts"),"*.cfg")
            .Select(p=>ConfigNode.Load(p).GetNode("PART").GetValue("name")).ToList();
        ids.Add("famCarrierTurbofan");
        var parts=ids.Select(PartLoader.getPartInfoByName).ToArray();
        if (parts.Any(p=>p==null)) throw new InvalidDataException("A Season 2 part prefab is missing.");
        foreach (var group in parts.GroupBy(p=>p.category.ToString()))
        {
            var select=typeof(PartCategorizer).GetMethod("SetPanel_Function"+group.Key,BindingFlags.Public|BindingFlags.Static);
            if (select==null) throw new MissingMethodException("Stock category "+group.Key);
            select.Invoke(null,null);
            foreach(var part in group)
                yield return Await(()=>FindObjectsOfType<EditorPartIcon>().Any(icon=>icon.AvailPart==part && !icon.isGrey),
                                   "Selectable "+group.Key+" catalogue icon for "+part.name);
            Debug.Log("[FAM Editor] Selectable "+group.Key+" icons: "+string.Join(", ",group.Select(p=>p.name).ToArray()));
        }
    }
}
