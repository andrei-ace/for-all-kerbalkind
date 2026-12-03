using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using CommNet;
using FAMSeasons;
using ModuleManager;
using ModuleManager.Logging;
using ModuleManager.Patches;
using ModuleManager.Progress;
using ModuleManager.Tags;

internal static class StockSmoke
{
    private static string[] searchDirectories;

    private static Assembly Resolve(object sender, ResolveEventArgs request)
    {
        var filename = new AssemblyName(request.Name).Name + ".dll";
        var path = searchDirectories.Select(d => Path.Combine(d, filename)).FirstOrDefault(File.Exists);
        return path == null ? null : Assembly.LoadFrom(path);
    }

    private static IEnumerable<ConfigNode> Descend(ConfigNode parent)
    {
        foreach (ConfigNode node in parent.nodes) {
            yield return node;
            foreach (var child in Descend(node)) yield return child;
        }
    }

    private static int Main(string[] args)
    {
        searchDirectories = new [] { args[0], Path.Combine(args[1], "ContractConfigurator"),
            Path.Combine(args[1], "000_Harmony"), Path.Combine(args[2], "GameData", "FAMSeasons", "Plugins") };
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Assembly.LoadFrom(Directory.GetFiles(args[1], "ModuleManager*.dll").Single());
        ApplyStockPatches(args[1], args[2]);
        return Examine(args[2]);
    }

    private sealed class TestLogger : IBasicLogger
    {
        public void Log(ILogMessage message)
        {
            if (message.LogType != UnityEngine.LogType.Log)
                throw new InvalidDataException(message.ToLogString());
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplyStockPatches(string gameData, string release)
    {
        var stockPath = Path.Combine(gameData, "Squad", "Resources", "TechTree.cfg");
        var patchPath = Path.Combine(release, "GameData", "FAMSeasons", "Season1", "Research", "TechTree.cfg");
        var root = new UrlDir(new UrlDir.ConfigDirectory[0], new UrlDir.ConfigFileType[0]);
        var stock = ConfigNode.Load(stockPath).GetNode("TechTree");
        var db = new LinkedList<IProtoUrlConfig>();
        db.AddLast(new ProtoUrlConfig(new UrlDir.UrlFile(root, new FileInfo(stockPath)), stock));
        var logger = new TestLogger();
        var progress = new PatchProgress(logger);
        var needs = new NeedsChecker(new [] {"Squad", "FAMSeasons"}, root, progress, logger);
        var extractor = new PatchExtractor(progress, logger, needs, new TagListParser(progress),
            new ProtoPatchBuilder(progress), new PatchCompiler());
        foreach (var path in new[]{patchPath,patchPath.Replace("Season1","Season2")}) {
            var file = new UrlDir.UrlFile(root,new FileInfo(path));
            var compiled = extractor.ExtractPatch(new UrlDir.UrlConfig(file,ConfigNode.Load(path).nodes[0]));
            if (compiled==null || !compiled.PassSpecifier.CheckNeeds(needs,progress))
                throw new InvalidDataException("Missing research pass at "+path);
            compiled.Apply(db,progress,logger);
        }
        var stockIds = stock.GetNodes("RDNode").Select(n => n.GetValue("id")).ToArray();
        var ids = db.First.Value.Node.GetNodes("RDNode").Select(n => n.GetValue("id")).ToArray();
        if (ids.Distinct().Count() != ids.Length || ids.Length != stockIds.Length + 9 ||
            stockIds.Except(ids).Any() || !ids.Contains("famMunLogistics") || !ids.Contains("famJointFlight"))
            throw new InvalidDataException("Campaign research patches did not extend the stock tree");
        Console.WriteLine("ModuleManager extended the {0}-node stock tree with nine research nodes.", stockIds.Length);
        string pack=Path.Combine(release,"GameData","FAMSeasons");
        foreach (string relative in new[]{"Season1/Parts/famJamestown.cfg","Season2/Parts/famAnnex.cfg",
                                          "Season2/Parts/famExpansionJunction.cfg"})
        {
            string path=Path.Combine(pack,relative);
            db.AddLast(new ProtoUrlConfig(new UrlDir.UrlFile(root,new FileInfo(path)),ConfigNode.Load(path).GetNode("PART")));
        }
        string yard=Path.Combine(pack,"Season2","Patches","YardControl.cfg");
        var yardFile=new UrlDir.UrlFile(root,new FileInfo(yard));
        foreach (ConfigNode rule in ConfigNode.Load(yard).nodes)
        {
            var change=extractor.ExtractPatch(new UrlDir.UrlConfig(yardFile,rule));
            if(change==null || !change.PassSpecifier.CheckNeeds(needs,progress)) throw new InvalidDataException(yard);
            change.Apply(db,progress,logger);
        }
        foreach(var station in db.Select(entry=>entry.Node).Where(node=>node.name=="PART"))
        {
            var modules=station.GetNodes("MODULE");
            var control=modules.Single(m=>m.GetValue("name")=="ModuleProbeControlPoint");
            if (control.GetValue("minimumCrew")!="1" || !bool.Parse(control.GetValue("multiHop")) ||
                modules.Single(m=>m.GetValue("name")=="ModuleDataTransmitter").GetValue("antennaType")!="RELAY")
                throw new InvalidDataException("Local rover control unavailable on "+station.GetValue("name"));
        }
        CheckLocalRadio(false);
        CheckLocalRadio(true);
        Console.WriteLine("Stock CommNet routed rover control directly and through a Mun relay without a Kerbin node.");
    }

    private sealed class YardNetwork : CommNetwork
    {
        // Supply line-of-sight links to exercise the stock routing code without a Unity flight scene.
        public void AddRadioLink(CommNode from, CommNode to, bool fromCanRelay)
        {
            var link=Connect(from,to,1);
            link.bCanRelay=true;
            link.aCanRelay=link.bothRelay=fromCanRelay;
            link.strengthAR=1;
            link.strengthBR=link.strengthRR=fromCanRelay?1:0;
            isDirty=false;
        }
    }

    private static void CheckLocalRadio(bool throughRelay)
    {
        var graph=new YardNetwork();
        var rover=graph.Add(new CommNode {name="Surface Transporter"});
        var station=graph.Add(new CommNode {name="Jamestown",isControlSource=true,isControlSourceMultiHop=true});
        if (throughRelay)
        {
            var relay=graph.Add(new CommNode {name="Mun relay"});
            graph.AddRadioLink(rover,relay,false);
            graph.AddRadioLink(relay,station,true);
        }
        else graph.AddRadioLink(rover,station,false);
        var path=new CommPath();
        if (!graph.FindClosestControlSource(rover,path) || path.Count!=(throughRelay?2:1) ||
            graph.FindHome(rover,new CommPath())) throw new InvalidDataException("Invalid Mun rover control route");
        station.isControlSource=false;
        if (graph.FindClosestControlSource(rover,new CommPath())) throw new InvalidDataException("Unstaffed yard supplied control");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Examine(string root)
    {
        var data = Path.Combine(root, "GameData", "FAMSeasons");
        var contracts = Assembly.LoadFrom(Path.Combine(searchDirectories[1], "ContractConfigurator.dll"));
        var plugin = Assembly.LoadFrom(Path.Combine(searchDirectories[3], "FAMSeasons.dll"));
        var types = contracts.GetTypes().Concat(plugin.GetTypes()).ToList();
        var nodes = new List<ConfigNode>();
        var configs = Directory.GetFiles(data, "*.cfg", SearchOption.AllDirectories);
        var craft = Directory.GetFiles(Path.Combine(root, "Ships"), "FAM S* - *.craft",SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(data, "*.craft", SearchOption.AllDirectories)).ToArray();
        foreach (var file in configs.Concat(craft)) {
            var contents = ConfigNode.Load(file);
            if (contents == null || contents.nodes.Count == 0) throw new InvalidDataException(file);
            nodes.AddRange(contents.nodes.Cast<ConfigNode>());
        }
        var survey=nodes.SingleOrDefault(n=>n.name=="FAM_JAMESTOWN_SITE");
        if(survey!=null) CheckSavedJamestownLocations(survey);
        var definitions = nodes.Where(n => n.name == "CONTRACT_TYPE").ToArray();
        CheckSeasonOneBriefings(definitions);
        CheckSeasonTwoBriefings(definitions);
        var objectives = definitions.SelectMany(Descend).ToList();
        var categories = new Dictionary<string, string> {
            { "PARAMETER", "ContractConfigurator.ParameterFactory" },
            { "REQUIREMENT", "ContractConfigurator.ContractRequirement" },
            { "BEHAVIOUR", "ContractConfigurator.BehaviourFactory" }
        };
        foreach (var category in categories) {
            var baseType = contracts.GetType(category.Value, true);
            var names = new HashSet<string>(types.Where(baseType.IsAssignableFrom).Select(t => t.Name));
            var suffix = category.Key == "REQUIREMENT" ? "Requirement" : "Factory";
            foreach (var node in objectives.Where(n => n.name == category.Key)) {
                string expected = node.GetValue("type") + suffix;
                if (!names.Contains(expected)) throw new InvalidDataException("Missing provider " + expected);
            }
        }
        var partTypes = new HashSet<string>(typeof(PartModule).Assembly.GetTypes().Concat(plugin.GetTypes())
            .Where(typeof(PartModule).IsAssignableFrom).Select(t => t.Name));
        var modules = nodes.Where(n => n.name == "PART").SelectMany(n => n.GetNodes("MODULE"))
            .Select(n => n.GetValue("name")).Distinct().ToList();
        foreach (var name in modules)
            if (!partTypes.Contains(name)) throw new InvalidDataException("Missing part module " + name);
        Console.WriteLine("KSP ConfigNode.Load parsed {0} configs and {1} craft. Resolved {2} mission objectives and {3} part module types.",
            configs.Length, craft.Length, objectives.Count(n => n.name == "PARAMETER"), modules.Count);
        var partConfigs = nodes.Where(n => n.name == "PART" && n.HasValue("name"))
            .ToDictionary(n => n.GetValue("name"));
        if (partConfigs.TryGetValue("famExpansionTransporter", out var tractor) &&
            !tractor.GetNodes("MODULE").Any(m => m.GetValue("name") == "ModuleDeployableSolarPanel"))
            CheckTractorPanelUpgrade(plugin, root);
        if (partConfigs.ContainsKey("famYardSlingTractorRaised")) {
            var liftControls = partConfigs.Values.Where(p => p.GetNodes("MODULE").Any(m =>
                m.GetValue("name") == "FAMYardLiftControls")).ToArray();
            var jibModules = partConfigs["famExpansionHoist"].GetNodes("MODULE");
            if (!new HashSet<string>(liftControls.Select(p => p.GetValue("name"))).SetEquals(
                    new[]{"famExpansionTransporter", "famExpansionHoist"}) ||
                tractor.GetNodes("MODULE").Last().GetValue("name") != "FAMYardLiftControls" ||
                !jibModules.Select(m=>m.GetValue("name")).SequenceEqual(new[]{
                    "ModuleRoboticServoPiston", "FAMYardLiftControls", "ModuleAnimateGeneric" }) ||
                jibModules.Last().GetValue("animationName") != "FAMYardCounterweight")
                throw new InvalidDataException("The counterweight must follow both original saved jib modules");
            FreightUpgradeSmoke.Run(plugin,root);
        }
        CheckLegacyStaging(plugin);
        foreach (var part in partConfigs.Values)
            CheckAutomaticStaging(part, null);
        foreach (var part in nodes.Where(n => n.name == "PART" && n.HasValue("part"))) {
            var id = part.GetValue("part");
            var separator = id.LastIndexOf('_');
            ConfigNode prefab;
            if (separator >= 0 && partConfigs.TryGetValue(id.Substring(0, separator), out prefab))
                CheckAutomaticStaging(prefab, part);
        }
        var scenarios = Directory.GetFiles(Path.Combine(root, "saves", "scenarios"), "FAM S*.sfs");
        var yardContract = nodes.FirstOrDefault(n=>n.name=="CONTRACT_TYPE" && n.GetValue("name")=="FAMS2JamestownExpansion");
        if (scenarios.Length != 8) throw new InvalidDataException("Expected eight independent scenario starts");
        int starts = 0;
        foreach (var file in scenarios) {
            var game = ConfigNode.Load(file).GetNode("GAME");
            if (game == null || game.GetValue("Mode") != Game.Modes.SCENARIO.ToString() ||
                game.GetValue("scene") != ((int)GameScenes.FLIGHT).ToString())
                throw new InvalidDataException("Invalid scenario flight header " + file);
            var vessels = game.GetNode("FLIGHTSTATE").GetNodes("VESSEL");
            var seats = vessels.SelectMany(n => n.GetNodes("PART")).SelectMany(n => n.GetValues("crew"));
            var kerbals = game.GetNode("ROSTER").GetNodes("KERBAL")
                .Where(n => n.GetValue("state") == "Assigned").Select(n => n.GetValue("name"));
            if (vessels.Length == 0 || !seats.OrderBy(n => n).SequenceEqual(kerbals.OrderBy(n => n)))
                throw new InvalidDataException("Invalid scenario vessel or crew data " + file);
            foreach (var vessel in vessels) {
                foreach (var field in new [] { "ACTIONGROUPS", "DISCOVERY", "FLIGHTPLAN", "CTRLSTATE", "VESSELMODULES" })
                    if (!vessel.HasNode(field)) throw new InvalidDataException("Missing " + field + " in " + file);
                foreach (var part in vessel.GetNodes("PART")) {
                    ConfigNode prefab;
                    if (partConfigs.TryGetValue(part.GetValue("name"), out prefab))
                        CheckAutomaticStaging(prefab, part);
                }
            }
            ScenarioSmoke.Check(game,yardContract);
            starts += vessels.Length;
        }
        Console.WriteLine("KSP ConfigNode.Load parsed {0} scenario saves with {1} vessels.", scenarios.Length, starts);
        Console.WriteLine("The shipped scenario checklists passed successful flights, rejected unmet objectives, and restored saved progress.");
        Console.WriteLine("Stock KSP staging predicates verified shrouds and abort motors. Legacy repair preserved ignition and restored a service burn stage before separation.");
        return 0;
    }

    private static void CheckSeasonOneBriefings(ConfigNode[] definitions)
    {
        ConfigNode SavedContract(string mission, string state)
        {
            var contract = new ConfigNode("CONTRACT");
            contract.AddValue("subtype", mission);
            contract.AddValue("state", state);
            var parking = contract.AddNode("PARAM");
            parking.AddValue("id", "ParkOrbiter");
            parking.AddValue("state", "Complete");
            parking.AddValue("trackedVessel", "6d57efaa-cbbc-4a14-8d76-5bec4a8f69b3");
            parking.AddValue("title", "Park the crewed orbiter independently in Mun orbit");
            var separation = parking.AddNode("PARAM");
            separation.AddValue("id", mission == "FAMS1RedMun" ? "famLKAbsent" : "famLMAscentAbsent");
            separation.AddValue("state", "Complete");
            separation.AddValue("maxCount", 0);
            return contract;
        }

        var flown = SavedContract("FAMS1RedMun", "Active");
        var apollo = SavedContract("FAMS1Apollo11", "Active");
        var archive = SavedContract("FAMS1RedMun", "Completed");
        var originalArchive = archive.ToString();
        foreach (var contract in new[] {flown, apollo, archive})
            FAMLunarCareer.RefreshBriefing(contract, definitions);
        var parked = flown.GetNode("PARAM");
        var separated = parked.GetNode("PARAM");
        if (parked.GetValue("title") != "Park LOK in Mun orbit with one Kerbal aboard" ||
            parked.GetValue("notes")?.Contains("docking or EVA") != true ||
            parked.GetValue("state") != "Complete" || parked.GetValue("trackedVessel") != "6d57efaa-cbbc-4a14-8d76-5bec4a8f69b3" ||
            separated.GetValue("title") != "Separate LK from LOK" || separated.GetValue("hideChildren") != "true" ||
            separated.GetValue("state") != "Complete" || separated.GetValue("maxCount") != "0" ||
            apollo.GetNode("PARAM").GetValue("title") != "Park Columbia in Mun orbit with one Kerbal aboard" ||
            archive.ToString() != originalArchive)
            throw new InvalidDataException("Refreshing Season 1 guidance changed flight progress or left stale instructions");
        Console.WriteLine("Season 1 briefing updates preserved contract states, vessel bindings and archived missions.");
    }

    private static void CheckSeasonTwoBriefings(ConfigNode[] definitions)
    {
        var joint = new ConfigNode("CONTRACT");
        joint.AddValue("subtype", "FAMS2ApolloSoyuz");
        joint.AddValue("state", "Active");
        var recovery = joint.AddNode("PARAM");
        recovery.AddValue("id", "RecoverApollo");
        recovery.AddValue("state", "Incomplete");
        recovery.AddValue("notes", "Discard the service hardware.");
        FAMLunarCareer.RefreshBriefing(joint, definitions);
        if (recovery.GetValue("notes")?.Contains("docking adapter") != true ||
            recovery.GetValue("notes")?.Contains("Recover Vessel") != true || recovery.GetValue("state") != "Incomplete")
            throw new InvalidDataException("Active Apollo–Soyuz must explain which capsule to recover");

        var legacy = new ConfigNode("CONTRACT");
        legacy.AddValue("subtype", "FAMS2JamestownExpansion");
        legacy.AddValue("state", "Active");
        legacy.AddValue("description", "Deliver the preassembled works.");
        string old = legacy.ToString();
        FAMLunarCareer.RefreshBriefing(legacy, definitions);
        if (legacy.ToString() != old)
            throw new InvalidDataException("The legacy mobile works must retain its own briefing");
    }

    private static void CheckSavedJamestownLocations(ConfigNode survey)
    {
        const double radius=200000;
        var current=new JamestownSite(survey);
        var old=new JamestownSite(survey.GetNode("LEGACY_SITE"));
        var oldBase=current.Near(radius,old.Latitude,old.Longitude);
        current.Location(radius,"falcon",out double falconLat,out double falconLon);
        var clearance=SeasonTwoFlightLog.SurfaceRange(radius,current.MarkerLatitude,current.MarkerLongitude,falconLat,falconLon);
        if(current.MarkerLatitude!=current.Latitude || current.MarkerLongitude!=current.Longitude ||
            current.Near(radius,current.Latitude,current.Longitude)!=current || oldBase==null || oldBase==current ||
            oldBase.MarkerLatitude!=old.MarkerLatitude || oldBase.MarkerLongitude!=old.MarkerLongitude ||
            current.Near(radius,current.Latitude+.1,current.Longitude)!=null || clearance<=80 || clearance>=1200)
            throw new InvalidDataException("A fresh, legacy or relocated Jamestown base selected an incorrect survey chart");
        oldBase.Location(radius,"hall",out double oldLat,out double oldLon);
        current.Location(radius,"hall",out double newLat,out double newLon);
        if(current.Near(radius,oldLat,oldLon)!=oldBase || current.Near(radius,newLat,newLon)!=current)
            throw new InvalidDataException("An archived hall approach resolves to the wrong habitat");
        Console.WriteLine("The flight plugin resolved fresh and archived polar yards and preserved a relocated player base.");
    }

    private static T CreateModuleForStagingTest<T>() where T : PartModule
    {
        // These stock predicates read module flags. The test can run without a Unity scene.
        return (T)FormatterServices.GetUninitializedObject(typeof(T));
    }

    private static bool ReadFlag(ConfigNode prefab, ConfigNode snapshot, string key, bool fallback)
    {
        string value = snapshot?.GetValue(key) ?? prefab.GetValue(key);
        return value == null ? fallback : bool.Parse(value);
    }

    private static void ReadStageFlags(PartModule module, ConfigNode prefab, ConfigNode snapshot)
    {
        module.stagingEnabled = ReadFlag(prefab, snapshot, "stagingEnabled", true);
        module.stagingToggleEnabledEditor = ReadFlag(prefab, snapshot, "stagingToggleEnabledEditor", false);
        module.stagingToggleEnabledFlight = ReadFlag(prefab, snapshot, "stagingToggleEnabledFlight", false);
    }

    private static void CheckAutomaticStaging(ConfigNode part, ConfigNode snapshot)
    {
        var policy = part.GetNodes("MODULE").FirstOrDefault(m => m.GetValue("name") == "FAMStagePolicy");
        if (policy == null) return;
        foreach (var prefab in part.GetNodes("MODULE")) {
            string name = prefab.GetValue("name");
            PartModule module;
            if (name == "ModuleJettison")
                module = CreateModuleForStagingTest<ModuleJettison>();
            else if (name == "ModuleEnginesFX" && policy.GetValue("manualIgnition") == "True")
                module = CreateModuleForStagingTest<ModuleEnginesFX>();
            else
                continue;
            var saved = snapshot?.GetNodes("MODULE").FirstOrDefault(m => m.GetValue("name") == name);
            ReadStageFlags(module, prefab, saved);
            if (!StagingDisabled(module))
                throw new InvalidDataException(part.GetValue("name") + " exposes " + name + " in staging");
        }
    }

    private static bool StagingDisabled(PartModule module)
    {
        // Part.UpdateStageability requires both predicates. Engines remain stage-capable even when disabled.
        return !(module.IsStageable() && module.StagingEnabled()) &&
            !module.stagingToggleEnabledEditor && !module.stagingToggleEnabledFlight;
    }

    private static void CheckTractorPanelUpgrade(Assembly plugin, string root)
    {
        var upgrade = plugin.GetType("FAMSeasons.FAMTractorPanelUpgrade", true)
            .GetMethod("Upgrade", BindingFlags.Static | BindingFlags.NonPublic);
        uint id = 0;
        Func<uint> reserve = () => id++;
        int Apply(ConfigNode node, bool editorFile) =>
            (int)upgrade.Invoke(null, new object[]{node, editorFile, reserve, reserve});
        ConfigNode Solar(ConfigNode p) => p.GetNodes("MODULE").FirstOrDefault(n => n.GetValue("name") == "ModuleDeployableSolarPanel");

        var source = ConfigNode.Load(Path.Combine(root, "saves/scenarios/FAM S2.2 Jamestown Expansion.sfs"))
            .GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL")
            .Single(v => v.GetNodes("PART").Any(p => p.GetValue("name") == "famExpansionTransporter"));
        var tractor = source.GetNodes("PART").Single(p => p.GetValue("name") == "famExpansionTransporter").CreateCopy();
        var saved = new ConfigNode("VESSEL");
        var yoke = saved.AddNode("PART");
        yoke.AddValue("name","famYardFreightLander");
        yoke.AddValue("uid",1);
        saved.AddNode(tractor);
        tractor.SetValue("position", "6,3,-4");
        tractor.SetValue("rotation", "0,0.7071068,0,0.7071068");
        var old = tractor.AddNode("MODULE");
        old.AddValue("name","ModuleDeployableSolarPanel");
        old.AddValue("deployState","BROKEN");
        string hullId = tractor.GetValue("uid");
        if (Apply(saved, false) != 1) throw new InvalidDataException("A legacy tractor lost its solar panel");
        var cell = saved.GetNodes("PART").Last();
        var seat = ConfigNode.ParseVector3(cell.GetValue("position"));
        if (tractor.GetValue("uid") != hullId || Solar(tractor) != null ||
            cell.GetValue("uid") == yoke.GetValue("uid") || cell.GetValue("name") != "solarPanels5" ||
            cell.GetValue("parent") != "1" || cell.GetValue("srfN") != "srfAttach, 1" ||
            (seat-new UnityEngine.Vector3(4.81f,3.208f,-4)).sqrMagnitude > .000001f ||
            Solar(cell)?.GetValue("deployState") != "BROKEN" || Apply(saved,false) != 0)
            throw new InvalidDataException("The migrated OX-STAT changed identity, mounting position or damage state");
        saved.RemoveNode(cell);
        if (Apply(saved,false) != 0) throw new InvalidDataException("A removed solar panel grew back");

        var craft = ConfigNode.Load(Path.Combine(root, "Ships/SPH/FAM S2 - Surface Transporter.craft"));
        if (Apply(craft,true) != 0) throw new InvalidDataException("A fresh tractor acquired another OX-STAT");
        var body = craft.GetNodes("PART").Single(p => p.GetValue("part").StartsWith("famExpansionTransporter_"));
        var cells = craft.GetNodes("PART").Where(p => p.GetValue("part").StartsWith("solarPanels5_")).ToArray();
        if (cells.Length != 3) throw new InvalidDataException("The supplied tractor needs three stock solar panels");
        var fitted = cells.Single(p => p.GetValue("srfN") == "srfAttach," + body.GetValue("part"));
        body.GetNodes("MODULE").Single(n => n.GetValue("name") == "ModuleCommand").RemoveValue("isEnabled");
        foreach (var link in body.values.Cast<ConfigNode.Value>().Where(v => v.name == "link" && v.value == fitted.GetValue("part")).ToArray())
            body.values.Remove(link);
        craft.RemoveNode(fitted);
        if (Apply(craft,true) != 1) throw new InvalidDataException("An older SPH blueprint lost its OX-STAT");
        var replacement = craft.GetNodes("PART").Last();
        if (!body.GetValues("link").Contains(replacement.GetValue("part")) ||
            replacement.GetValue("srfN") != "srfAttach," + body.GetValue("part") || Apply(craft,true) != 0)
            throw new InvalidDataException("A restored editor panel has no surface attachment or was duplicated");
        Console.WriteLine("Stock OX-STAT migration preserved a rotated in-flight tractor, damage and an old editor blueprint.");
    }

    private static void CheckLegacyStaging(Assembly plugin)
    {
        var policy = plugin.GetType("FAMSeasons.FAMStagePolicy", true)
            .GetMethod("DisableStageAction", BindingFlags.Static | BindingFlags.NonPublic);
        var shroud = CreateModuleForStagingTest<ModuleJettison>();
        shroud.stagingEnabled = true;
        shroud.isJettisoned = true;
        if (StagingDisabled(shroud)) throw new InvalidDataException("Failed to reproduce the legacy shroud stage");
        policy.Invoke(null, new object[] { shroud, false });
        if (shroud.IsStageable() || !shroud.isJettisoned)
            throw new InvalidDataException("Legacy shroud staging repair failed");

        var engine = CreateModuleForStagingTest<ModuleEnginesFX>();
        engine.stagingEnabled = true;
        engine.stagingToggleEnabledEditor = true;
        engine.stagingToggleEnabledFlight = true;
        engine.EngineIgnited = true;
        policy.Invoke(null, new object[] { engine, false });
        if (!engine.StagingEnabled()) throw new InvalidDataException("Legacy repair changed a normal staged engine");
        policy.Invoke(null, new object[] { engine, true });
        if (!StagingDisabled(engine) || !engine.EngineIgnited)
            throw new InvalidDataException("Legacy abort motor staging repair failed");

        int engineStage = 1;
        if (!FAMStagePolicy.RestoreServiceEngineStage(engine, 1, -1, ref engineStage) ||
            engineStage != 2 || !(engine.IsStageable() && engine.StagingEnabled()) ||
            !engine.EngineIgnited || engine.staged)
            throw new InvalidDataException("Legacy service engine needs a burn stage with its ignition state preserved");
        if (FAMStagePolicy.RestoreServiceEngineStage(engine, 1, -1, ref engineStage))
            throw new InvalidDataException("Reloading a repaired service engine must keep its stage");

        engine.stagingEnabled = false;
        engine.EngineIgnited = false;
        engineStage = -1;
        if (!FAMStagePolicy.RestoreServiceEngineStage(engine, 1, 3, ref engineStage) ||
            engineStage != 3 || engine.EngineIgnited)
            throw new InvalidDataException("A legacy lunar train must arm its service engine at payload release");
    }
}
