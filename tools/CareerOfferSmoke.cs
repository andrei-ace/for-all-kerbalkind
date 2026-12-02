// Run only in a disposable Career game. The stock R&D and contract history are test fixtures.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using ContractConfigurator;
using Contracts;
using FAMSeasons;
using KSP.UI.Screens;
using UnityEngine;

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public sealed partial class CareerOfferSmoke : MonoBehaviour
{
    const string Tag = "[FAM Career] ";
    static readonly string[] Names = { "FAMS1RedMun", "FAMS1Apollo11", "FAMS1JamestownCampaign",
        "FAMS2SeaDragon", "FAMS2JamestownExpansion", "FAMS2Pathfinder", "FAMS2ApolloSoyuz", "FAMS2JamestownRescue" };

    static ConfiguredContract seaFlight, pathfinderFlight, jointFlight, rescueFlight, expansionFlight;

    IEnumerator Start()
    {
        string folder = Environment.GetEnvironmentVariable("FAM_CAREER_TEST_SAVE");
        if (string.IsNullOrEmpty(folder)) yield break;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground = true;
        while (FindObjectOfType<MainMenu>() == null) yield return null;
        // KSP finishes installing its menu-only MissionSystem asynchronously. Starting a
        // Career during that operation replaces the new game's scenario list on its next save.
        yield return new WaitForSecondsRealtime(4);
        string sortie = Environment.GetEnvironmentVariable("FAM_CAREER_SORTIE") ?? "missions";
        if (sortie=="expansion-lift" || sortie=="expansion-rig" || sortie=="expansion-berth" || sortie=="expansion-finish")
        {
            string checkpoint=sortie=="expansion-finish" ? "construction-ready-commission" : sortie=="expansion-rig" ? "construction-ready-to-haul" :
                sortie=="expansion-berth" ? "construction-hall-carried" : "construction-works-joined";
            var stored=GamePersistence.LoadGame(checkpoint,folder,true,false);
            if (stored==null) { Debug.LogError(Tag+"Missing isolated works docking checkpoint"); Application.Quit(1); yield break; }
            HighLogic.SaveFolder=folder;
            HighLogic.CurrentGame=stored;
            GamePersistence.UpdateScenarioModules(stored);
            GameEvents.onGameStateCreated.Fire(stored);
            stored.startScene=GameScenes.FLIGHT;
            stored.Start();
            float loadedBy=Time.realtimeSinceStartup+65;
            while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel?.packed!=false)
            {
                if (Time.realtimeSinceStartup>=loadedBy) { Debug.LogError(Tag+"Construction checkpoint did not enter Flight"); Application.Quit(1); yield break; }
                yield return null;
            }
            yield return RunSortie(sortie,sortie=="expansion-finish" ? FinishSite(folder) : sortie=="expansion-berth" ? BerthAndCommission(folder) :
                CheckHallHandling(ActiveConstruction().Behaviours.OfType<SeasonTwoFlightLog>().Single(),folder));
            yield break;
        }
        var settings = GameParameters.GetDefaultParameters(Game.Modes.CAREER, GameParameters.Preset.Normal);
        settings.Difficulty.BypassEntryPurchaseAfterResearch = false;
        var game = GamePersistence.CreateNewGame(folder, Game.Modes.CAREER, settings, "Squad/Flags/default",
                                                  GameScenes.SPACECENTER, EditorFacility.None);
        HighLogic.CurrentGame = game;
        GameEvents.onGameNewStart.Fire();
        game.Start();
        var deadline = Time.realtimeSinceStartup + 70;
        while (HighLogic.LoadedScene != GameScenes.SPACECENTER || ContractSystem.Instance == null ||
               ResearchAndDevelopment.Instance == null || !ContractSystem.loaded || SpaceCenter.Instance == null)
        {
            if (Time.realtimeSinceStartup > deadline) { Debug.LogError(Tag + $"Career did not load: scene {HighLogic.LoadedScene}, RD {ResearchAndDevelopment.Instance}, contracts {ContractSystem.Instance}, loaded {ContractSystem.loaded}"); Application.Quit(1); yield break; }
            yield return null;
        }
        yield return new WaitForSecondsRealtime(1);
        try { Check(sortie=="expansion" || sortie=="expansion-starters"); }
        catch (Exception error) { Debug.LogError(Tag + error); Application.Quit(1); yield break; }
        IEnumerator flight;
        switch (sortie)
        {
            case "missions": flight=CheckInFlight(); break;
            case "pathfinder": flight=CheckPathfinderRollout(); break;
            case "depot": flight=CheckDepotPallet(); break;
            case "station": flight=CheckStationBuilder(); break;
            case "station-ports": flight=CheckStationPorts(); break;
            case "fixed-panel": flight=CheckRescuePanel(); break;
            case "expansion": flight=CheckExpansion(); break;
            case "expansion-starters": flight=CheckExpansion(true); break;
            default: Debug.LogError(Tag + "Unknown flight check " + sortie); Application.Quit(1); yield break;
        }
        yield return RunSortie(sortie,flight);
    }

    static IEnumerator RunSortie(string sortie,IEnumerator flight)
    {
        var stack = new System.Collections.Generic.Stack<IEnumerator>();
        stack.Push(flight);
        while (stack.Count > 0)
        {
            object item;
            try
            {
                if (!stack.Peek().MoveNext()) { stack.Pop(); continue; }
                item = stack.Peek().Current;
            }
            catch (Exception error) { Debug.LogError(Tag + error); Application.Quit(1); yield break; }
            if (item is IEnumerator nested) stack.Push(nested);
            else yield return item;
        }
        Debug.Log(Tag + "PASS " + sortie);
        Application.Quit();
    }

    static void Need(bool ok, string message) { if (!ok) throw new InvalidDataException(message); }

    static void Check(bool constructionOnly)
    {
        Need(HighLogic.CurrentGame.Mode == Game.Modes.CAREER, "Expected Career");
        var names = constructionOnly ? new[]{"FAMS2JamestownExpansion"} : Names;
        var types = names.Select(ContractType.GetContractType).ToArray();
        Need(types.All(t => t != null && t.enabled), "A campaign contract failed to load");
        var candidates = types.Select(t => new ConfiguredContract { contractType = t, subType = t.name }).ToArray();
        Func<int,bool> offered = i => types[i].MeetRequirements(candidates[i], types[i]);
        Need(!Enumerable.Range(0, types.Length).Any(offered), "Mission offered with starting research");
        foreach (var facility in FindObjectsOfType<Upgradeables.UpgradeableFacility>())
            facility.SetLevel(2);
        var definitions = GameDatabase.Instance.GetConfigNodes("CONTRACT_TYPE").Where(n => names.Contains(n.GetValue("name")))
            .ToDictionary(n => n.GetValue("name"), n => n.GetNodes("REQUIREMENT"));
        var hardware = definitions.ToDictionary(pair => pair.Key, pair => pair.Value.Single(r => r.GetValue("type") == "PartUnlocked")
                .GetValues("part").Select(id => PartLoader.getPartInfoByName(id.Replace('_','.'))).ToArray());
        var all = hardware.Values.SelectMany(x => x).Distinct().ToList();
        Need(all.All(p => p != null), "Missing flight part");
        foreach (string fitting in new[] {"famLSAMCab", "famLSAMRescueCab", "famAnnex", "famJamestown", "famDepotPallet"})
        {
            var prefab = PartLoader.getPartInfoByName(fitting)?.partPrefab;
            Need(prefab != null && prefab.FindModulesImplementing<FAMSurfaceService>().Count == 1,
                "Expected one surface service fitting on " + fitting);
        }
        foreach (var group in all.GroupBy(p => p.TechRequired))
        {
            var tech = new ProtoTechNode { techID = group.Key, state = RDTech.State.Available, partsPurchased = group.ToList() };
            ResearchAndDevelopment.Instance.SetTechState(group.Key, tech);
        }
        foreach (string id in definitions.Values.SelectMany(nodes => nodes).Where(n => n.GetValue("type") == "TechResearched").SelectMany(n => n.GetValues("tech")).Distinct())
            if (ResearchAndDevelopment.Instance.GetTechState(id) == null)
                ResearchAndDevelopment.Instance.SetTechState(id, new ProtoTechNode { techID = id, state = RDTech.State.Available });
        if (constructionOnly)
        {
            var history=NewFlight(ContractType.GetContractType("FAMS2SeaDragon"));
            ContractSystem.Instance.ContractsFinished.Add(history);
            foreach (var state in new[] {Contract.State.Offered,Contract.State.Active,Contract.State.Failed,Contract.State.Cancelled,Contract.State.Completed})
            {
                SetContractState(history,state);
                typeof(ConfiguredContract).GetField("_completedContractsByName",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,null);
                Need(offered(0)==(state==Contract.State.Completed),"Construction predecessor admitted "+state);
            }
        }
        for (int i = 0; i < types.Length; i++)
        {
            Debug.Log(Tag + types[i].name + " gates " + string.Join(", ", types[i].Requirements.Select(r =>
                r.GetType().Name + "=" + r.RequirementMet(candidates[i]))));
            for (int j = 0; j < types.Length; j++)
                Need(offered(j) == (j == i), "Unexpected offer at step " + i + " for " + types[j].name);
            foreach (var gate in definitions[names[i]].Where(n => n.GetValue("type") == "Facility"))
            {
                string name = gate.GetValue("facility");
                var matches = FindObjectsOfType<Upgradeables.UpgradeableFacility>().Where(f =>
                    f.id.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)).ToArray();
                Need(matches.Length > 0, "Missing stock facility " + name + ". IDs in scene: " + string.Join(", ", FindObjectsOfType<Upgradeables.UpgradeableFacility>().Select(f => f.id)));
                foreach (var site in matches) site.SetLevel(0);
                Need(!offered(i), "Offered with downgraded " + name);
                foreach (var site in matches) site.SetLevel(2);
                Need(offered(i), "Unable to restore " + name);
            }
            foreach (var techId in hardware[names[i]].Select(p => p.TechRequired).Concat(definitions[names[i]]
                .Where(n => n.GetValue("type") == "TechResearched").SelectMany(n => n.GetValues("tech"))).Distinct())
            {
                var tech = ResearchAndDevelopment.Instance.GetTechState(techId);
                tech.state = RDTech.State.Unavailable;
                Need(!offered(i), "Offered without research " + techId);
                tech.state = RDTech.State.Available;
            }
            foreach (var part in hardware[names[i]])
            {
                var node = ResearchAndDevelopment.Instance.GetTechState(part.TechRequired);
                node.partsPurchased.Remove(part);
                Need(!ResearchAndDevelopment.PartModelPurchased(part) && !offered(i), "Offered without " + part.name);
                node.partsPurchased.Add(part);
            }
            Debug.Log(Tag + types[i].name + " only offer; individually withheld " + hardware[names[i]].Length + " parts");
            var state = typeof(Contract).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic);
            if (types[i].name=="FAMS2JamestownExpansion" &&
                (Environment.GetEnvironmentVariable("FAM_CAREER_SORTIE") ?? "").StartsWith("expansion",StringComparison.Ordinal))
                AddHistoricHabitat();
            var history = constructionOnly || i >= 3 ? CheckFlight(types[i]) : NewFlight(types[i]);
            // KSP restores this same state field from the career save.
            var records = ContractSystem.Instance.ContractsFinished;
            records.Add(history);
            foreach (Contract.State finished in new[] {Contract.State.Offered, Contract.State.Active, Contract.State.Failed, Contract.State.Cancelled, Contract.State.Completed})
            {
                state.SetValue(history, finished);
                typeof(ConfiguredContract).GetField("_completedContractsByName", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, null);
                if (i + 1 < types.Length)
                    Need(offered(i+1) == (finished == Contract.State.Completed), finished + " progression at " + names[i]);
            }
        }
        Need(!Enumerable.Range(0, types.Length).Any(offered), "Season repeated after completion");
    }
    static ConfiguredContract NewFlight(ContractType type)
    {
        var c = new ConfiguredContract();
        Need(c.Initialize(type),"Contract Configurator did not initialize " + type.name);
        return c;
    }

    static ConfiguredContract StartFlight(ContractType type)
    {
        var c = NewFlight(type);
        SetContractState(c, Contract.State.Active);
        foreach (var behaviour in c.Behaviours) behaviour.Accept();
        return c;
    }

    static void SetContractState(ConfiguredContract c, Contract.State state) =>
        typeof(Contract).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(c, state);

    static ConfiguredContract CheckFlight(ContractType type)
    {
        var flight = StartFlight(type);
        var fixtures = flight.Behaviours.OfType<FlightFixture>().ToArray();
        foreach (var fixture in fixtures)
        {
            var v = ContractVesselTracker.Instance.GetAssociatedVessel(fixture.Key);
            Need(v != null && v.state != Vessel.State.DEAD, "Starter not created: " + fixture.Key);
            var saved = new ConfigNode();
            fixture.Save(saved);
            var restored = (FlightFixture)ContractBehaviour.LoadBehaviour(saved, flight);
            var parts = v.protoVessel.protoPartSnapshots;
            Need(parts.Count == saved.GetNodes("FLIGHT_PART").Length && parts.All(p => p.flightID != 0), "Missing supplied part IDs");
            Need(parts.All(p => restored.PartId(p.partName) == fixture.PartId(p.partName)), "Lost part binding after reload");
            Need(restored.Crew.SequenceEqual(fixture.Crew), "Lost crew binding after reload");
            string root = parts[0].partName;
            string armed = saved.GetValue("armedEngine");
            bool groundKit = fixture.Key==SeasonTwoFlightLog.WorksFlight || fixture.Key==SeasonTwoFlightLog.MoverFlight;
            bool individual=fixture.YardRole!=null;
            bool hall = fixture.Key==SeasonTwoFlightLog.HallFlight;
            bool rotation = fixture.Key==SeasonTwoFlightLog.CrewFlight;
            int expectedStage = individual || rotation ? Math.Max(0,parts.Max(p=>p.inverseStageIndex)+1) :
                fixture.Key == "Sea Dragon" ? 4 : fixture.Key == "Jamestown Rescue LSAM" || groundKit ? 0 : 2;
            Need(v.protoVessel.stage == expectedStage, "Wrong first stage on " + fixture.Key + ": " + v.protoVessel.stage);
            foreach (var part in parts)
                foreach (var motor in part.modules.Where(m => m.moduleName == "ModuleEnginesFX" || m.moduleName == "ModuleEngines"))
                    Need(bool.Parse(motor.moduleValues.GetValue("EngineIgnited")) == (part.partName == armed), "Wrong initial ignition " + part.partName);
            int count = fixture.YardRole=="junction" || fixture.Key==SeasonTwoFlightLog.WorksFlight ? 1 :
                fixture.Key=="Sea Dragon" || fixture.Key==SeaDragonEscort.Freight || individual || groundKit || hall ? 0 : 2;
            Need(fixture.Crew.Length == count && fixture.Crew.Distinct().Count() == count &&
                fixture.Crew.All(n => HighLogic.CurrentGame.CrewRoster[n].type == ProtoCrewMember.KerbalType.Crew),
                "Incorrect crew manifest for " + fixture.Key + ": " + string.Join(",", fixture.Crew));
            if (fixture.Key == "Sea Dragon")
                Need(v.Splashed && root == "famAnnex" && v.mainBody.name == "Kerbin" &&
                    fixture.PartId("famSeaFirstMotor") != 0 && fixture.PartId("famAnnexDeck") != 0, "Bad offshore start");
            else if (individual)
            {
                Need(v.Landed && v.mainBody.name=="Mun" && restored.YardRole==fixture.YardRole &&
                    restored.CargoId==parts[0].flightID && parts.Count(p=>p.partName=="famYardFreightLander")==1 &&
                    parts.Count(p=>p.partName.Replace('.','_')=="liquidEngineMini_v2")==4,"Wrong individual freight on "+fixture.Key);
                if(fixture.YardRole=="junction")
                    Need(root=="famExpansionJunction" && HighLogic.CurrentGame.CrewRoster[fixture.Crew.Single()].experienceTrait.TypeName=="Pilot",
                        "The landed control room needs its own qualified duty pilot");
            }
            else if (rotation)
                Need(v.Landed && v.mainBody.name=="Mun" && root=="famLSAMRescueCab" && fixture.Crew.Length==2,
                    "The construction crew must arrive in its own parked ferry");
            else if (groundKit)
            {
                var anchor=SeasonTwoFlightLog.HistoricOutpost(FlightGlobals.Vessels.SelectMany(CareerPart.On).ToList());
                Need(v.Landed && v.mainBody.name=="Mun" && anchor!=null &&
                    SeasonTwoFlightLog.Distance(v,anchor.Vessel.latitude,anchor.Vessel.longitude)<=250 &&
                    parts.Count(p=>p.partName=="roverWheel1")==6,"Incorrect rolling construction kit "+fixture.Key);
            }
            else
                Need(v.situation == Vessel.Situations.ORBITING && v.orbit.PeA > v.mainBody.atmosphereDepth &&
                    (fixture.Key != "Jamestown Rescue LSAM" && !hall || v.mainBody.name == "Mun" && Math.Abs(v.orbit.inclination - 90) < 1 && v.orbit.ApA < 50000), "Incorrect starter orbit for " + fixture.Key);
            if (hall) Need(root=="famExpansionHall" && parts.Any(p=>p.partName=="famSeaHeavyCradle") &&
                parts.Count(p=>p.partName.Replace('.','_')=="liquidEngineMini_v2")==4,"Heavy delivery deck/cradle manifest");
            if (fixture.Key == "Jamestown Rescue LSAM")
            {
                double miss = FlightFixture.RescuePass(v, out double delay);
                Need(miss < 400 && delay > 100 && delay < 145, $"Rescue pass missed the target by {miss:F1} m at {delay:F1} s");
                Debug.Log(Tag + $"Career rescue polar pass at UT {Planetarium.GetUniversalTime():F1}: {miss:F1} m closest approach after {delay:F1} s");
            }
            if (fixture.Key == SeaDragonEscort.Freight)
                Need(v.mainBody.name == "Kerbin" && Math.Abs(v.orbit.ApA-100000) < 1 && root == "famAnnex" &&
                    fixture.PartId("famSeaUpperTank") != 0 && fixture.PartId("famSeaUpperMotor") != 0 &&
                    fixture.PartId("famSeaFirstTank") == 0, "Incorrect independent resupply flight");
            Debug.Log(Tag + fixture.Key + " loaded " + v.mainBody.name + " " + v.situation + ", " + parts.Count +
                " parts, cabin " + root + " #" + fixture.PartId(root) + ", crew " + string.Join(", ", fixture.Crew));
        }
        if (fixtures.Length > 0)
        {
            var initial = fixtures.Select(f => ContractVesselTracker.Instance.GetAssociatedVessel(f.Key)).ToArray();
            foreach (var v in initial) v.vesselName += " (renamed)";
            foreach (var behaviour in flight.Behaviours) behaviour.Cancel();
            Need(initial.All(v => v.state != Vessel.State.DEAD), "Cancellation destroyed a player vessel");
            SetContractState(flight, Contract.State.Cancelled);
            ContractSystem.Instance.ContractsFinished.Add(flight);
            var retry = StartFlight(type);
            for (int i = 0; i < fixtures.Length; i++)
            {
                var repeated = retry.Behaviours.OfType<FlightFixture>().Single(f => f.Key == fixtures[i].Key);
                Need(ContractVesselTracker.Instance.GetAssociatedVessel(repeated.Key) == initial[i] &&
                    repeated.Crew.SequenceEqual(fixtures[i].Crew), "Retry duplicated or replaced untouched starter " + repeated.Key +
                    $" at UT {Planetarium.GetUniversalTime():F1}, original {initial[i].id}, assigned {ContractVesselTracker.Instance.GetAssociatedVessel(repeated.Key)?.id}");
            }
            ContractSystem.Instance.ContractsFinished.Remove(flight);
            flight = retry;
            if (type.name == "FAMS2SeaDragon")
            {
                // A previously staged rocket now has different hardware from the supplied stack.
                // Its renamed remaining vessel must survive; a fresh attempt gets new flight IDs.
                var sea = initial[0];
                var data = sea.protoVessel.protoPartSnapshots;
                uint previousAnnex = data[0].flightID;
                data.RemoveAt(data.Count - 1);
                foreach (var behaviour in flight.Behaviours) behaviour.Cancel();
                SetContractState(flight, Contract.State.Cancelled);
                ContractSystem.Instance.ContractsFinished.Add(flight);
                var fresh = StartFlight(type);
                var replacement = ContractVesselTracker.Instance.GetAssociatedVessel(fixtures[0].Key);
                Need(replacement != sea && replacement.protoVessel.protoPartSnapshots[0].flightID != previousAnnex &&
                    sea.state != Vessel.State.DEAD && data[0].flightID == previousAnnex, "Retry lost the staged player vehicle or reused its identity");
                ContractSystem.Instance.ContractsFinished.Remove(flight);
                flight = fresh;
            }
        }
        if (type.name == "FAMS2SeaDragon") seaFlight = flight;
        if (type.name == "FAMS2Pathfinder") pathfinderFlight = flight;
        if (type.name == "FAMS2JamestownExpansion") expansionFlight = flight;
        if (type.name == "FAMS2ApolloSoyuz") { CheckRecoveries(flight); jointFlight = flight; }
        if (type.name == "FAMS2JamestownRescue")
        {
            rescueFlight = flight;
            var sea = ContractVesselTracker.Instance.GetAssociatedVessel("Sea Dragon");
            var power = sea.protoVessel.protoPartSnapshots.Single(p => p.partName == "famAnnex").modules.Single(m => m.moduleName == "FAMAnnexPower").moduleValues;
            Need(bool.Parse(power.GetValue("tripped")) && !bool.Parse(power.GetValue("repaired")), "Fault did not reach the exact earlier annex");
            foreach (var other in FlightGlobals.Vessels.Where(v => v != sea && v?.protoVessel != null))
                foreach (var module in other.protoVessel.protoPartSnapshots.Where(p => p.partName == "famAnnex")
                    .SelectMany(p => p.modules).Where(m => m.moduleName == "FAMAnnexPower"))
                    Need(!bool.Parse(module.moduleValues.GetValue("tripped")), "Another player's identical annex was faulted");
        }
        return flight;
    }

    static void CheckRecoveries(ConfiguredContract flight)
    {
        var apollo = ContractVesselTracker.Instance.GetAssociatedVessel("Joint Apollo").protoVessel;
        var soyuz = ContractVesselTracker.Instance.GetAssociatedVessel("Joint Soyuz").protoVessel;
        var record = flight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        apollo.landed = soyuz.landed = true;
        record.Register();
        GameEvents.onVesselRecovered.Fire(soyuz, true);
        Need(!record.Check("RecoverSoyuz"), "Credited recovery before the joint excursion");
        // Provide completed earlier phases, then exercise the real stock recovery event in either order.
        var state = typeof(ContractParameter).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic);
        state.SetValue(flight.AllParameters.Single(p => p.ID == "JointUndock"), ParameterState.Complete);
        GameEvents.onVesselRecovered.Fire(apollo, true);
        Need(!record.Check("RecoverApollo"), "Credited the whole ship before service separation");
        var allApollo = apollo.protoPartSnapshots.ToArray();
        var allSoyuz = soyuz.protoPartSnapshots.ToArray();
        apollo.protoPartSnapshots.RemoveAll(p => p.partName != "famApolloCM" && p.partName != "parachuteRadial");
        soyuz.protoPartSnapshots.RemoveAll(p => p.partName != "famSoyuzCabin" && p.partName != "parachuteRadial");
        var empty = new ConfigNode();
        record.Save(empty);
        foreach (bool sovietFirst in new[] {true, false})
        {
            record.Load(empty);
            GameEvents.onVesselRecovered.Fire(sovietFirst ? soyuz : apollo, true);
            Need(record.Check("RecoverSoyuz") == sovietFirst && record.Check("RecoverApollo") != sovietFirst, "Wrong first recovery credit");
            var checkpoint = new ConfigNode();
            record.Save(checkpoint);
            record.Load(checkpoint);
            GameEvents.onVesselRecovered.Fire(sovietFirst ? apollo : soyuz, true);
            Need(record.Check("RecoverSoyuz") && record.Check("RecoverApollo"), "Lost independent recovery credit after reload");
        }
        record.Load(empty);
        record.Unregister();
        apollo.protoPartSnapshots.Clear();
        apollo.protoPartSnapshots.AddRange(allApollo);
        soyuz.protoPartSnapshots.Clear();
        soyuz.protoPartSnapshots.AddRange(allSoyuz);
        apollo.landed = soyuz.landed = false;
    }
}
