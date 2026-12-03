using System;
using System.Globalization;
using System.Linq;
using Contracts;
using ContractConfigurator;
using ContractConfigurator.Parameters;
using HarmonyLib;
using UnityEngine;

namespace FAMSeasons
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class FAMLunarCareer : MonoBehaviour
    {
        private const string BriefingPatch = "fam.seasons.career.briefing";
        private ConfiguredContract flight;
        private uint ascentCabin;
        private float nextCheck;
        private Guid recoveredFlight;
        private Harmony briefingLoader;

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            GameEvents.onGameStateLoad.Add(ReadRecovery);
            var load = AccessTools.Method(typeof(Contract), nameof(Contract.Load), new[] {typeof(Contract), typeof(ConfigNode)});
            briefingLoader = new Harmony(BriefingPatch);
            briefingLoader.Patch(load, prefix: new HarmonyMethod(typeof(FAMLunarCareer), nameof(ReadBriefing)));
        }

        private void OnDestroy()
        {
            GameEvents.onGameStateLoad.Remove(ReadRecovery);
            briefingLoader?.UnpatchAll(BriefingPatch);
        }

        private void ReadRecovery(ConfigNode state)
        {
            flight = null;
            recoveredFlight = Guid.Empty;
            // CC can discard per-vessel results for craft which have already been recovered.
            // Read their saved evidence while the original ConfigNode is still available.
            var system = (state.GetNode("GAME") ?? state).GetNodes("SCENARIO")
                .FirstOrDefault(n => n.GetValue("name") == "ContractSystem");
            foreach (var contract in system?.GetNode("CONTRACTS")?.GetNodes("CONTRACT") ?? Array.Empty<ConfigNode>())
            {
                if (!IsLunar(contract.GetValue("subtype")) || contract.GetValue("state") != "Active" ||
                    !Guid.TryParse(contract.GetValue("guid"), out Guid id)) continue;
                var land = Child(contract, "LandCrew");
                var ascend = Child(contract, "Ascend");
                var park = Child(contract, "ParkOrbiter");
                var home = Child(contract, "BringThemHome");
                if (!IsComplete(Child(contract, "Launch")) || !IsComplete(park) || !IsComplete(land) ||
                    !Guid.TryParse(land.GetValue("trackedVessel"), out Guid lander)) continue;
                double touchdown = Completion(Child(land, "Landed"), lander);
                double orbit = Completion(Child(ascend, "Orbiting"), lander);
                if (touchdown >= 0 && orbit > touchdown && RecordedRecovery(Child(park, "Orbiting"),
                    Child(home, "Crew"), Child(home, "KerbinSurface"), Child(home, "RecoverCabin"), orbit))
                {
                    recoveredFlight = id;
                    break;
                }
            }
        }

        // KSP reads contracts before the game-state load event. Set the text before stock deserializes the objectives.
        private static void ReadBriefing(ConfigNode __1) => RefreshBriefing(__1);

        internal static void RefreshBriefing(ConfigNode contract, ConfigNode[] definitions = null)
        {
            if (contract?.GetValue("state") != "Active") return;
            string kind = contract.GetValue("subtype");
            if (!IsLunar(kind) && kind != "FAMS1JamestownCampaign" &&
                kind?.StartsWith("FAMS2", StringComparison.Ordinal) != true) return;
            if ((kind == "FAMS2JamestownExpansion" && Child(contract, "RigYardHoist") == null) ||
                (kind == "FAMS2Pathfinder" && Child(contract, "MunEscort") == null)) return;
            var definition = (definitions ?? GameDatabase.Instance?.GetConfigNodes("CONTRACT_TYPE"))?
                .FirstOrDefault(n => n.GetValue("name") == kind);
            if (definition == null) return;
            CopyBriefingValue(contract, definition, "description");
            CopyBriefingValue(contract, definition, "synopsis");
            RefreshParameters(contract, definition);
        }

        private static void RefreshParameters(ConfigNode saved, ConfigNode definition)
        {
            foreach (var parameter in definition.GetNodes("PARAMETER"))
            {
                var match = Child(saved, parameter.GetValue("name"));
                if (match == null) continue;
                CopyBriefingValue(match, parameter, "title");
                CopyBriefingValue(match, parameter, "notes");
                CopyBriefingValue(match, parameter, "hideChildren");
                RefreshParameters(match, parameter);
            }
        }

        private static void CopyBriefingValue(ConfigNode saved, ConfigNode definition, string key)
        {
            if (definition.HasValue(key)) saved.SetValue(key, definition.GetValue(key), true);
        }

        private void Update()
        {
            if (!(HighLogic.LoadedSceneIsFlight || HighLogic.LoadedScene == GameScenes.SPACECENTER) ||
                HighLogic.CurrentGame?.Mode != Game.Modes.CAREER || !ContractSystem.loaded ||
                ContractSystem.Instance == null || ContractVesselTracker.Instance == null || Time.unscaledTime < nextCheck)
                return;
            nextCheck = Time.unscaledTime + 0.25f;

            var active = ContractSystem.Instance.Contracts.OfType<ConfiguredContract>().FirstOrDefault(c =>
                c.ContractState == Contract.State.Active && IsLunar(c.subType));
            if (active != flight)
            {
                flight = active;
                ascentCabin = 0;
            }
            if (flight != null) CheckFlight();
        }

        private void CheckFlight()
        {
            var landing = Parameter("LandCrew");
            var ascent = Parameter("Ascend");
            var transfer = Parameter("Reunite");
            var recovery = Parameter("BringThemHome");
            if (landing?.State != ParameterState.Complete || ascent == null || transfer == null || recovery == null)
                return;

            if (recoveredFlight != Guid.Empty && recoveredFlight == flight.ContractGuid)
            {
                Complete(ascent);
                Complete(transfer);
                Complete(recovery);
                if (flight.ContractState == Contract.State.Completed)
                    Debug.Log($"[FAMSeasons] Credited recorded lunar recovery for {flight.subType}.");
                return;
            }

            bool redMun = flight.subType == "FAMS1RedMun";
            string orbiterKey = redMun ? "FAMS1LOK" : "FAMS1Columbia";
            string landerKey = orbiterKey + "Lander";
            string landerPart = redMun ? "famLK" : "famLMAscent";
            string orbiterPart = redMun ? "famLOK" : "famApolloCM";
            var tracker = ContractVesselTracker.Instance;
            Guid landedId = TrackedVessel(landing);
            var lander = FindCabin(landerPart, landedId, tracker.GetAssociatedVessel(landerKey));
            if (lander != null && tracker.GetAssociatedVessel(landerKey) != lander.Vessel)
                tracker.AssociateVessel(landerKey, lander.Vessel);

            // CC retains the per-vessel result even if the group followed the discarded deck.
            var ascentLog = Snapshot(Parameter("Orbiting", "Ascend"));
            double touchdown = Completion(Snapshot(Parameter("Landed", "LandCrew")), landedId);
            double reachedOrbit = Math.Max(Completion(ascentLog, landedId),
                Completion(ascentLog, lander?.Vessel.id ?? Guid.Empty));
            bool flownAscent = touchdown >= 0 && reachedOrbit > touchdown;
            if (flownAscent) Complete(ascent);
            if (ascent.State != ParameterState.Complete) return;

            var orbiter = FindPart(tracker.GetAssociatedVessel(orbiterKey), orbiterPart);
            if (transfer.State != ParameterState.Complete && InMunOrbit(lander) && InMunOrbit(orbiter) &&
                lander.Crew.Length == 0 && orbiter.Crew.Length == (redMun ? 2 : 3))
                Complete(transfer);

            if (!flownAscent) return;
            // The original orbiter may already be recovered. Match its recorded parking, crew,
            // touchdown and recovery results by vessel ID before finishing an older flight.
            var parked = Snapshot(Parameter("Orbiting", "ParkOrbiter"));
            var seated = Snapshot(Parameter("Crew", "BringThemHome"));
            var surface = Snapshot(Parameter("KerbinSurface", "BringThemHome"));
            var recovered = Snapshot(Parameter("RecoverCabin", "BringThemHome"));
            if (RecordedRecovery(parked, seated, surface, recovered, reachedOrbit))
            {
                Complete(transfer);
                Complete(recovery);
            }
        }

        private static bool IsLunar(string name) => name == "FAMS1RedMun" || name == "FAMS1Apollo11";

        private static bool IsComplete(ConfigNode parameter) => parameter?.GetValue("state") == "Complete";

        private static ConfigNode Child(ConfigNode parent, string id) => parent?.GetNodes("PARAM")
            .FirstOrDefault(p => p.GetValue("id") == id);

        private static bool RecordedRecovery(ConfigNode parked, ConfigNode seated, ConfigNode surface, ConfigNode recovered,
            double reachedOrbit)
        {
            foreach (var entry in recovered?.GetNodes("VESSEL_STATS") ?? Array.Empty<ConfigNode>())
            {
                if (!Guid.TryParse(entry.GetValue("vessel"), out Guid id) || Completion(parked, id) < 0) continue;
                double aboard = Completion(seated, id);
                double returned = Completion(surface, id);
                if (aboard > reachedOrbit && returned >= aboard && Completion(recovered, id) >= returned) return true;
            }
            return false;
        }

        private CareerPart FindCabin(string kind, Guid landedId, Vessel associated)
        {
            if (ascentCabin != 0)
                return FlightGlobals.Vessels.Where(v => v != null && v.state != Vessel.State.DEAD)
                    .SelectMany(CareerPart.On).FirstOrDefault(p => p.Kind == kind && p.Id == ascentCabin);

            var cabin = FindPart(FlightGlobals.FindVessel(landedId), kind) ?? FindPart(associated, kind);
            if (cabin == null && associated != null)
            {
                // A saved flight can already have the binding on the deck. Both halves
                // of a staged lander retain their stock launch and mission IDs.
                var origins = CareerPart.On(associated).Select(Origin).Where(id => id.Item1 != 0).ToArray();
                var matches = FlightGlobals.Vessels.Where(v => v != null && v.state != Vessel.State.DEAD)
                    .SelectMany(CareerPart.On).Where(p => p.Kind == kind && origins.Contains(Origin(p))).Take(2).ToArray();
                if (matches.Length == 1) cabin = matches[0];
            }
            if (cabin != null) ascentCabin = cabin.Id;
            return cabin;
        }

        private static (uint, uint) Origin(CareerPart p) => p.Live != null
            ? (p.Live.launchID, p.Live.missionID) : (p.Saved.launchID, p.Saved.missionID);

        private static CareerPart FindPart(Vessel vessel, string kind) =>
            vessel == null || vessel.state == Vessel.State.DEAD ? null : CareerPart.On(vessel).FirstOrDefault(p => p.Kind == kind);

        private static bool InMunOrbit(CareerPart p) => p?.Vessel.mainBody?.name == "Mun" &&
            p.Vessel.situation == Vessel.Situations.ORBITING;

        private ContractConfiguratorParameter Parameter(string id, string parent = null) => flight.AllParameters
            .OfType<ContractConfiguratorParameter>().FirstOrDefault(p => p.ID == id &&
                (parent == null || (p.Parent as ContractParameter)?.ID == parent));

        private static ConfigNode Snapshot(ContractParameter parameter)
        {
            var node = new ConfigNode("PARAM");
            parameter?.Save(node);
            return node;
        }

        private static Guid TrackedVessel(ContractParameter parameter) =>
            Guid.TryParse(Snapshot(parameter).GetValue("trackedVessel"), out Guid id) ? id : Guid.Empty;

        private static double Completion(ConfigNode node, Guid id)
        {
            if (node == null || id == Guid.Empty) return -1;
            string vessel = id.ToString();
            foreach (var entry in node.GetNodes("VESSEL_STATS"))
                if (entry.GetValue("vessel") == vessel && entry.GetValue("state") == "Complete" &&
                    double.TryParse(entry.GetValue("completionTime"), NumberStyles.Float, CultureInfo.InvariantCulture, out double time))
                    return time;
            return -1;
        }

        private static void Complete(ContractConfiguratorParameter parameter)
        {
            if (parameter.State != ParameterState.Complete) parameter.SetState(ParameterState.Complete);
        }
    }
}
