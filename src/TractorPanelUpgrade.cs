using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace FAMSeasons
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class FAMTractorPanelUpgrade : MonoBehaviour
    {
        const string Tractor = "famExpansionTransporter";
        const string Panel = "solarPanels5";
        const string Collector = "ModuleDeployableSolarPanel";
        const string PatchId = "fam.seasons.tractor.stockpanel";
        static readonly Vector3 Seat = new Vector3(0, .208f, -1.19f);
        static readonly Quaternion Attitude = new Quaternion(-.5f, .5f, .5f, .5f);
        Harmony editor;

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            GameEvents.onProtoVesselLoad.Add(LoadVessel);
            // All editor, launch and CC craft loads pass through this overload before creating parts.
            var read = AccessTools.Method(typeof(ShipConstruct), "LoadShip",
                new[] {typeof(ConfigNode), typeof(uint), typeof(bool), typeof(string).MakeByRefType()});
            editor = new Harmony(PatchId);
            editor.Patch(read, prefix: new HarmonyMethod(typeof(FAMTractorPanelUpgrade), nameof(LoadCraft)));
        }

        private void OnDestroy()
        {
            GameEvents.onProtoVesselLoad.Remove(LoadVessel);
            editor?.UnpatchAll(PatchId);
        }

        static void LoadCraft(ConfigNode __0) => LoadHardware(__0,true);
        private void LoadVessel(GameEvents.FromToAction<ProtoVessel, ConfigNode> loaded)
        {
            LoadHardware(loaded.to,false);
            FreightRigUpgrade.PrepareSavedFreight(loaded.to);
        }
        static void LoadHardware(ConfigNode ship,bool craft)
        {
            FreightRigUpgrade.Upgrade(ship,craft);
            Upgrade(ship, craft, FlightId, FlightGlobals.GetUniquepersistentId);
        }
        static uint FlightId() => ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame?.flightState);

        static ConfigNode Module(ConfigNode part, string name) =>
            part.GetNodes("MODULE").FirstOrDefault(n => n.GetValue("name") == name);

        static bool Is(ConfigNode part, string kind, bool craft) => craft
            ? part.GetValue("part")?.StartsWith(kind + "_", StringComparison.Ordinal) == true
            : part.GetValue("name") == kind;

        // A cancelled pre-panel contract remembers every original ID. Its upgraded original
        // tractor gains one physical panel and is still the same supplied vehicle on a retry.
        internal static bool OnOriginalSeat(CareerPart body,CareerPart cell)
        {
            if(body==null || cell.Kind!=Panel || body.Vessel!=cell.Vessel) return false;
            Vector3 local;
            if(cell.Live!=null)
            {
                if(cell.Live.parent!=body.Live) return false;
                local=body.Live.transform.InverseTransformPoint(cell.Live.transform.position);
            }
            else
            {
                var parts=cell.Vessel.protoVessel.protoPartSnapshots;
                int parent=cell.Saved.parentIdx;
                if(parent<0 || parent>=parts.Count || parts[parent]!=body.Saved) return false;
                local=Quaternion.Inverse(body.Saved.rotation)*(Vector3)(cell.Saved.position-body.Saved.position);
            }
            return (local-Seat).sqrMagnitude<.0001f;
        }

        // Shipped editor files saved selected settings only. Player-saved editor craft serialize
        // every module, including the former stock collector. A newly built bare chassis has neither signature.
        static bool LegacyBlueprint(ConfigNode tractor, ConfigNode[] parts)
        {
            var command = Module(tractor, "ModuleCommand");
            if (command?.GetValue("activeControlPointName") != "forward" || command.HasValue("isEnabled")) return false;
            var wheels = new HashSet<string>(tractor.GetValues("link"));
            return parts.Count(p => Is(p, "roverWheel1", true) && wheels.Contains(p.GetValue("part"))) == 6;
        }

        static uint Next(HashSet<uint> used, Func<uint> create)
        {
            uint id;
            do { id = create(); } while (id == 0 || !used.Add(id));
            return id;
        }

        internal static int Upgrade(ConfigNode vessel, bool craft, Func<uint> flightId, Func<uint> persistentId)
        {
            if (vessel == null) return 0;
            var parts = vessel.GetNodes("PART");
            var tractors = parts.Where(p => Is(p, Tractor, craft)).ToArray();
            if (tractors.Length == 0) return 0;
            HashSet<uint> used = null;
            int added = 0;
            foreach (var tractor in tractors)
            {
                var legacy = Module(tractor, Collector);
                if (legacy == null && !(craft && LegacyBlueprint(tractor, parts))) continue;
                string parent = craft ? tractor.GetValue("part") : Array.IndexOf(parts, tractor).ToString();
                string pos = craft ? "pos" : "position", rot = craft ? "rot" : "rotation";
                var turn = ConfigNode.ParseQuaternion(tractor.GetValue(rot));
                var delta = turn * Seat;
                var seat = ConfigNode.ParseVector3(tractor.GetValue(pos)) + delta;
                var existing = parts.FirstOrDefault(p => Is(p, Panel, craft) &&
                    (craft ? p.GetValue("srfN")?.Split(',').Last().Trim() : p.GetValue("parent")) == parent &&
                    (ConfigNode.ParseVector3(p.GetValue(pos)) - seat).sqrMagnitude < .0001f);
                if (existing == null)
                {
                    if (used == null)
                    {
                        used = new HashSet<uint>();
                        foreach (var part in parts)
                            foreach (string value in new[]{part.GetValue("uid"), part.GetValue("cid"), part.GetValue("persistentId"),
                                                         part.GetValue("part")?.Split('_').Last()})
                                if (uint.TryParse(value, out var id)) used.Add(id);
                    }
                    var panel = new ConfigNode("PART");
                    uint uid = Next(used, flightId);
                    panel.AddValue("persistentId", Next(used, persistentId));
                    panel.AddValue(pos, ConfigNode.WriteVector(seat));
                    panel.AddValue(rot, ConfigNode.WriteQuaternion(turn * Attitude));
                    panel.AddValue("srfN", (craft ? "srfAttach," : "srfAttach, ") + parent);
                    panel.AddValue("attm", 1);
                    panel.AddValue("istg", -1);
                    panel.AddValue("sidx", -1);
                    panel.AddValue("sqor", -1);
                    panel.AddValue("sepI", -1);
                    panel.AddValue("rigidAttachment", true);
                    if (craft)
                    {
                        string name = Panel + "_" + uid;
                        tractor.AddValue("link", name);
                        panel.AddValue("part", name);
                        panel.AddValue("partName", "Part");
                        panel.AddValue("attPos", "0,0,0");
                        panel.AddValue("attPos0", ConfigNode.WriteVector(delta));
                        panel.AddValue("attRot", "0,0,0,1");
                        panel.AddValue("attRot0", ConfigNode.WriteQuaternion(turn * Attitude));
                        panel.AddValue("mir", "1,1,1");
                        panel.AddValue("symMethod", "Radial");
                        panel.AddNode("EVENTS");
                        panel.AddNode("ACTIONS");
                        panel.AddNode("PARTDATA");
                    }
                    else
                    {
                        panel.AddValue("name", Panel);
                        panel.AddValue("uid", uid);
                        panel.AddValue("cid", uid);
                        panel.AddValue("parent", parent);
                        foreach (var key in new[]{"mid","launchID","temp","tempExt","tempExtUnexp","staticPressureAtm","flag"})
                            if (tractor.HasValue(key)) panel.AddValue(key, tractor.GetValue(key));
                        panel.AddValue("mirror", "1,1,1");
                        panel.AddValue("mass", .005f);
                        panel.AddValue("state", 0);
                        panel.AddValue("attached", true);
                        panel.AddValue("rTrf", Panel);
                    }
                    if (legacy != null) panel.AddNode(legacy.CreateCopy());
                    else panel.AddNode("MODULE").AddValue("name", Collector);
                    panel.AddNode("MODULE").AddValue("name", "ModuleCargoPart");
                    vessel.AddNode(panel); // Append so every existing index, docking record and crew seat survives.
                    ++added;
                }
                if (legacy != null) tractor.RemoveNode(legacy);
                var command = craft ? Module(tractor, "ModuleCommand") : null;
                if (command != null && !command.HasValue("isEnabled")) command.AddValue("isEnabled", true);
            }
            return added;
        }
    }
}
