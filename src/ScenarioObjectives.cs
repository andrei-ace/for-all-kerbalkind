using System;
using System.Collections.Generic;
using System.Linq;
using Expansions.Serenity;
using ModuleWheels;
using UnityEngine;

namespace FAMSeasons
{
    public sealed class FAMScenarioObjectives : ScenarioModule
    {
        private ScenarioPlan plan;
        private ScenarioPlan[] operations;
        private Dictionary<uint, ScenarioAsset> assets;
        private ScenarioFrame latest;
        private bool keptCore;
        private float nextCheck;
        private Rect window;
        private bool collapsed, hideUi;
        private Vessel pendingSwitch;
        private Action pendingYardControl;
        private GUIStyle heading;

        public override void OnAwake()
        {
            base.OnAwake();
            GameEvents.OnExperimentStored.Add(OnExperimentStored);
            GameEvents.onHideUI.Add(HideUi);
            GameEvents.onShowUI.Add(ShowUi);
        }

        private void OnDestroy()
        {
            GameEvents.OnExperimentStored.Remove(OnExperimentStored);
            GameEvents.onHideUI.Remove(HideUi);
            GameEvents.onShowUI.Remove(ShowUi);
        }

        private void OnExperimentStored(ScienceData data)
        {
            if (data == null || !IsCore(data.subjectID) || plan?.Mission != "into-the-crater" || plan.Completed != 0)
                return;
            var sampler = plan.Assets.Single(asset => asset.Role == "corer");
            keptCore = FlightGlobals.ActiveVessel.parts.Any(part => part.persistentId == sampler.PartId &&
                part.Modules.OfType<IScienceDataContainer>().Any(container => container.GetData().Contains(data)));
        }

        private void HideUi() => hideUi = true;
        private void ShowUi() => hideUi = false;

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            bool.TryParse(node.GetValue("keptCore"), out keptCore);
            foreach (var operation in node.HasNode("OPERATION") ? node.GetNodes("OPERATION") : new[] { node })
            {
                UpgradePathfinder(operation);
                if (operation.GetValue("yardLayout") == "individual")
                {
                    var contract = GameDatabase.Instance?.GetConfigNodes("CONTRACT_TYPE").FirstOrDefault(
                        cfg => cfg.GetValue("name") == "FAMS2JamestownExpansion");
                    RefreshYardGuide(operation, contract);
                }
            }
            operations = LoadOperations(node);
            SelectOperation();
        }

        internal static void RefreshYardGuide(ConfigNode operation, ConfigNode contract)
        {
            if (contract == null) return;
            var parameters = contract.GetNodes("PARAMETER");
            foreach (var step in operation.GetNodes("YARD_STEP"))
            {
                var match = parameters.FirstOrDefault(p => p.GetValue("name") == step.GetValue("phase"));
                if (match == null) continue;
                step.SetValue("title", match.GetValue("title"), true);
                step.SetValue("hint", match.GetValue("notes"), true);
            }
        }

        internal static ScenarioPlan[] LoadOperations(ConfigNode node)
        {
            var children = node.GetNodes("OPERATION");
            return (children.Length == 0 ? new [] { node } : children)
                .Select(operation => new ScenarioPlan(operation)).ToArray();
        }

        internal static ScenarioPlan CurrentOperation(ScenarioPlan[] operations) =>
            operations.FirstOrDefault(operation => !operation.Finished) ?? operations.Last();

        internal ScenarioPlan SavedJamestownSite => operations?.FirstOrDefault(p=>p.Mission=="jamestown" ||
            p.Mission=="sea-dragon" || p.Mission=="jamestown-rescue" || p.Mission=="jamestown-expansion");

        internal YardComputerReading ReadYardComputer(uint tractorId)
        {
            if (plan?.SeparateFreight != true || !plan.Assets.Any(a => a.Role == "transporter" && a.PartId == tractorId))
                return null;
            var frame = latest;
            if (plan.Finished)
                return new YardComputerReading(ReadFlight().Construction, plan.Completed, "Wing commissioned", "All assignment steps are complete.");
            var cue = plan.FlightInstruction(frame, FlightGlobals.ActiveVessel?.id ?? Guid.Empty);
            string status = plan.Status(frame);
            return new YardComputerReading(frame?.Construction, plan.Completed, cue.Title,
                string.IsNullOrEmpty(status) ? cue.Hint : cue.Hint + "\n" + status);
        }

        private static void UpgradePathfinder(ConfigNode operation)
        {
            if (operation.GetValue("mission") != "pathfinder" || operation.GetNodes("ASSET").Any(n => n.GetValue("role") == "upper")) return;
            if (int.TryParse(operation.GetValue("completed"),out int completed) && completed >= 4)
            {
                // The original four-item chapter has already been flown to a runway stop.
                operation.SetValue("completed",6,true);
                return;
            }
            var vessel = SeaDragonEscort.LegacyTemplate();
            if (vessel == null) return;
            foreach (var kind in new[] { "famAnnex", "famSeaUpperTank" })
            {
                var asset = operation.AddNode("ASSET");
                asset.AddValue("role",kind == "famAnnex" ? "annex" : "upper");
                asset.AddValue("partId",vessel.GetNodes("PART").Single(p => p.GetValue("name") == kind).GetValue("persistentId"));
            }
            operation.SetValue("needsFreighter",true,true);
        }

        private void SelectOperation()
        {
            plan = CurrentOperation(operations);
            assets = plan.Assets.ToDictionary(asset => asset.PartId);
            latest = null;
            nextCheck = 0;
            Debug.Log($"[FAMSeasons] Loaded {plan.Mission} objectives ({plan.Completed}/{plan.Steps.Count}).");
        }

        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            node.SetValue("keptCore", keptCore, true);
            node.SetValue("fleet", "modular", true);
            if (operations == null)
                return;
            SaveOperations(node, operations);
        }

        internal static void SaveOperations(ConfigNode node, ScenarioPlan[] operations)
        {
            if (operations.Length == 1)
                operations[0].Save(node);
            else
            {
                node.RemoveNodes("OPERATION");
                foreach (var operation in operations)
                    operation.Save(node.AddNode("OPERATION"));
            }
        }

        private void Update()
        {
            if (plan == null || plan.Finished || !FlightGlobals.ready)
                return;
            if (pendingSwitch != null)
            {
                var vessel = pendingSwitch;
                pendingSwitch = null;
                if (FlightGlobals.ClearToSave() == ClearToSaveStatus.CLEAR)
                    FlightGlobals.SetActiveVessel(vessel);
                return;
            }
            if (pendingYardControl != null)
            {
                var action = pendingYardControl;
                pendingYardControl = null;
                action();
            }
            if (Time.unscaledTime < nextCheck)
                return;
            nextCheck = Time.unscaledTime + 0.2f;
            if (plan.NeedsFreighter && HighLogic.LoadedSceneIsFlight && FlightGlobals.ActiveVessel != null)
            {
                var template = SeaDragonEscort.LegacyTemplate();
                if (template != null)
                {
                    Guid id = Guid.Parse(template.GetValue("pid"));
                    if (FlightGlobals.FindVessel(id) == null)
                        new ProtoVessel(template,HighLogic.CurrentGame).Load(HighLogic.CurrentGame.flightState);
                    plan.NeedsFreighter = false;
                }
            }
            latest = ReadFlight();
            if (plan.CurrentStep.VesselRole == "lander" && plan.Mission == "into-the-crater" &&
                plan.Completed == 0 && !keptCore)
                return;
            var previous = plan.Completed;
            plan.Advance(latest);
            if (plan.Mission == "pathfinder" && previous <= 4 && plan.Completed >= 4 &&
                latest["pathfinder"] is ScenarioPart plane && latest["upper"] is ScenarioPart freight &&
                latest["annex"]?.Vessel == freight.Vessel)
            {
                var aircraft = FlightGlobals.FindVessel(plane.Vessel.Id);
                var cargo = FlightGlobals.FindVessel(freight.Vessel.Id);
                if (!plan.Escort.Engaged) plan.Escort.Begin(aircraft,cargo);
                if (plan.Completed == 4 && plane.Crew.OrderBy(n => n).SequenceEqual(
                    plan.Assets.Single(a => a.Role == "pathfinder").Crew.OrderBy(n => n))) plan.Escort.Guide(aircraft,cargo);
                if (plan.Completed > 4) plan.Escort.Finish(aircraft,cargo);
            }
            if (plan.Completed != previous)
                Debug.Log($"[FAMSeasons] {plan.Mission} objectives {plan.Completed}/{plan.Steps.Count} complete.");
            if (plan.Finished)
            {
                SelectOperation();
                var message = plan.Finished ? "For All Kerbalkind mission complete" :
                    "Next in Mission Checklist: " + plan.CurrentStep.Title;
                ScreenMessages.PostScreenMessage(message, 4f, ScreenMessageStyle.UPPER_CENTER);
            }
        }

        private void OnGUI()
        {
            if (plan == null || hideUi || !HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready)
                return;
            if (heading == null)
                heading = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, wordWrap = true };
            if (window.width == 0)
                window = new Rect(Math.Max(12, Screen.width - 408), 115, 364, 20);
            window.x = Mathf.Clamp(window.x, 0, Math.Max(0, Screen.width - window.width));
            window.y = Mathf.Clamp(window.y, 0, Math.Max(0, Screen.height - window.height));
            window = GUILayout.Window(GetInstanceID(), window, DrawChecklist, "Mission Checklist", GUILayout.Width(364));
        }

        private void DrawChecklist(int id)
        {
            if (!collapsed)
            {
                if (operations.Length > 1)
                {
                    foreach (var group in operations.GroupBy(operation => operation.Milestone))
                        DrawMilestone(group.Key, group.All(operation => operation.Finished), group.Contains(plan));
                }
                else if (plan.FromPad)
                {
                    int returnStart = plan.Steps.Count - 3;
                    DrawMilestone("Launch and enter Mun orbit", plan.Completed >= 2, plan.Completed < 2);
                    DrawMilestone("Land and reunite the crew", plan.Completed >= returnStart, plan.Completed >= 2);
                    DrawMilestone("Return to Kerbin", plan.Finished, plan.Completed >= returnStart);
                }
                if (plan.Finished)
                    GUILayout.Label(plan.ReturnsToKerbin ? "Mission complete. Use Recover Vessel." : "Mission complete.");
                else
                {
                    GUILayout.Space(5);
                    var step = plan.FlightInstruction(latest, FlightGlobals.ActiveVessel?.id ?? Guid.Empty);
                    var part = latest?[step.Role];
                    var vessel = part == null ? null : FlightGlobals.FindVessel(part.Vessel.Id);
                    string stepCount = $"Step {plan.Completed + 1} of {plan.Steps.Count}";
                    GUILayout.Label(vessel == null ? stepCount : $"{stepCount}   |   {vessel.vesselName}");
                    GUILayout.Label(step.Title, heading);
                    GUILayout.Label(step.Hint);
                    string status = plan.Status(latest);
                    if (!string.IsNullOrEmpty(status))
                        GUILayout.Label(status);
                    if (vessel != null && vessel != FlightGlobals.ActiveVessel)
                    {
                        bool enabled = GUI.enabled;
                        GUI.enabled = enabled && FlightGlobals.ClearToSave() == ClearToSaveStatus.CLEAR;
                        if (GUILayout.Button("Switch to " + vessel.vesselName))
                            pendingSwitch = vessel;
                        GUI.enabled = enabled;
                    }
                    else if (vessel != null && step.Control != YardControl.None && !vessel.packed)
                        DrawYardControl(vessel, step.Control);
                }
            }
            if (GUILayout.Button(collapsed ? "Show mission guide" : "Hide mission guide"))
            {
                collapsed = !collapsed;
                window.height = 20;
            }
            GUI.DragWindow(new Rect(0, 0, window.width, 19));
        }

        private static bool YardControlReady(Vessel vessel, bool requireGround) => vessel == FlightGlobals.ActiveVessel && !vessel.packed &&
            (!requireGround || vessel.Landed) && vessel.IsControllable && vessel.ctrlState.mainThrottle <= 0.001f &&
            FlightInputHandler.state.mainThrottle <= 0.001f;

        private void DrawYardControl(Vessel vessel, YardControl control)
        {
            if (control == YardControl.Hitch)
            {
                DrawYardHitch(vessel);
                return;
            }
            var frame = vessel.parts.FirstOrDefault(part => part.partInfo.name == "famYardFreightLander");
            if (control == YardControl.ArmFrame)
            {
                var engines = vessel.FindPartModulesImplementing<ModuleEngines>();
                if (frame == null || engines.Count != 4) return;
                if (engines.All(engine => engine.EngineIgnited))
                    GUILayout.Label("Four Sparks armed");
                else
                    YardButton(vessel, "Arm four Sparks", () => {
                        frame.FindModuleImplementing<ModuleCommand>().MakeReference();
                        foreach (var engine in engines)
                            if (!engine.EngineIgnited) engine.Activate();
                    }, requireGround: false);
                return;
            }
            var release = FreightRelease(frame);
            if (control == YardControl.LowerTractor)
            {
                var table = vessel.FindPartModuleImplementing<ModuleRoboticServoPiston>();
                if (table == null) return;
                if (table.servoIsLocked)
                    YardButton(vessel, "Unlock tractor table", table.DisengageServoLock);
                else if (table.targetExtension < .33f)
                    YardButton(vessel, "Lower onto wheels", () => SetTableExtension(table, .34f));
                else
                {
                    int contacts = vessel.FindPartModulesImplementing<ModuleWheelBase>().Count(wheel => wheel.isGrounded);
                    GUILayout.Label($"Wheels on the ground   {contacts}/6");
                    if (release != null) YardButton(vessel, "Release tractor", release.Invoke, contacts == 6);
                }
                return;
            }
            if (release != null) YardButton(vessel, "Release freight", release.Invoke);
        }

        private void DrawYardHitch(Vessel vessel)
        {
            var tractor = vessel.parts.FirstOrDefault(p => p.partInfo.name == "famExpansionTransporter");
            var table = tractor?.FindModuleImplementing<ModuleRoboticServoPiston>();
            if (table == null) return;
            if (table.targetExtension > .01f)
                YardButton(vessel, "Retract lift table", () => SetTableExtension(table, 0));

            var jibAsset = plan.Assets.FirstOrDefault(asset => asset.Role == "hoist");
            var jibVesselId = latest?["hoist"]?.Vessel.Id;
            var jibVessel = jibVesselId.HasValue ? FlightGlobals.FindVessel(jibVesselId.Value) : null;
            if (jibAsset == null || jibVessel?.loaded != true) return;
            var jib = jibVessel.parts.FirstOrDefault(p => p.persistentId == jibAsset.PartId);
            var upper = jib?.FindAttachNode("tractor")?.attachedPart?.FindModuleImplementing<ModuleDockingNode>()?.nodeTransform;
            var lower = tractor.FindAttachNode("top")?.attachedPart?.FindModuleImplementing<ModuleDockingNode>()?.nodeTransform;
            if (upper == null || lower == null) return;
            var delta = upper.position - lower.position;
            float offset = Vector3.ProjectOnPlane(delta, tractor.transform.up).magnitude;
            if (offset > 10f) return;
            // The tractor noses along the jib's local -Z axis as it enters the lane.
            float crossTrack = Vector3.Dot(delta, jib.transform.right);
            float height = table.currentExtension + Vector3.Dot(delta, tractor.transform.up);
            GUILayout.Label(Mathf.Abs(crossTrack) < .02f ? "Lane centred" :
                $"Line up {(crossTrack > 0 ? "further right" : "further left")}");
            if (offset <= .20f)
                GUILayout.Label(height < -.02f || height > table.softMinMaxExtension.y + .02f ?
                    "Hitch outside lift travel. Try a flatter approach." : "Ports close. Stop and raise the table until docked.");
        }

        internal static void SetTableExtension(ModuleRoboticServoPiston table, float extension)
        {
            var slider = table.Fields[nameof(table.targetExtension)];
            var previous = slider.GetValue(table);
            slider.SetValue(extension, table);
            slider.uiControlFlight.onFieldChanged?.Invoke(slider, previous);
        }

        private static BaseEvent FreightRelease(Part frame)
        {
            var upper = frame?.FindAttachNode("cargo")?.attachedPart?.FindAttachNode("cargo")?.attachedPart;
            var lower = upper?.FindAttachNode("top")?.attachedPart;
            if (lower == null || lower.vessel != frame.vessel) return null;
            var lockPort = upper.FindModuleImplementing<ModuleDockingNode>();
            return new[] { lockPort?.Events["Undock"], lockPort?.Events["Decouple"] }
                .FirstOrDefault(action => action?.active == true);
        }

        private void YardButton(Vessel vessel, string label, Action action, bool available = true, bool requireGround = true)
        {
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && available && YardControlReady(vessel, requireGround);
            if (GUILayout.Button(label)) pendingYardControl = () => { if (YardControlReady(vessel, requireGround)) action(); };
            GUI.enabled = enabled;
        }

        private static void DrawMilestone(string title, bool done, bool current)
        {
            string mark = done ? "[x]" : current ? ">" : "[ ]";
            GUILayout.Label(mark + " " + title);
        }

        private ScenarioFrame ReadFlight()
        {
            var frame = new ScenarioFrame { UniversalTime = Planetarium.GetUniversalTime() };
            var construction = plan.Mission=="jamestown-expansion" ? new Dictionary<string,CareerPart>() : null;
            foreach (var vessel in FlightGlobals.Vessels)
            {
                if (vessel == null || vessel.mainBody == null || vessel.state == Vessel.State.DEAD)
                    continue;
                ScenarioVessel reading = null;
                if (vessel.loaded)
                {
                    foreach (var part in vessel.parts)
                    {
                        if (!assets.TryGetValue(part.persistentId, out var asset))
                            continue;
                        if (construction!=null) construction[asset.Role]=new CareerPart(vessel,part,null);
                        reading = reading ?? ReadVessel(vessel);
                        var observed = new ScenarioPart {
                            Vessel = reading,
                            Crew = part.protoModuleCrew.Select(crew => crew.name).ToArray(),
                            Upright = (asset.Role == "habitat" || asset.Role == "annex") &&
                                HabitatCondition.IsUpright(part, vessel.mainBody),
                            Repaired = part.FindModuleImplementing<FAMAnnexPower>()?.repaired == true,
                            Tripped = part.FindModuleImplementing<FAMAnnexPower>()?.tripped == true,
                            Core = ReadsCore(asset) && part.Modules.OfType<IScienceDataContainer>()
                                .SelectMany(container => container.GetData() ?? Array.Empty<ScienceData>())
                                .Any(data => IsCore(data.subjectID))
                        };
                        foreach (PartResource resource in part.Resources)
                            RecordResource(observed, resource.resourceName, resource.amount);
                        frame.Parts[asset.Role] = observed;
                    }
                }
                else if (vessel.protoVessel != null)
                {
                    foreach (var part in vessel.protoVessel.protoPartSnapshots)
                    {
                        if (!assets.TryGetValue(part.persistentId, out var asset))
                            continue;
                        if (construction!=null) construction[asset.Role]=new CareerPart(vessel,null,part);
                        reading = reading ?? ReadVessel(vessel);
                        var observed = new ScenarioPart {
                            Vessel = reading,
                            Crew = part.protoCrewNames.ToArray(),
                            Core = ReadsCore(asset) && part.modules
                                .SelectMany(module => module.moduleValues.GetNodes("ScienceData"))
                                .Any(data => IsCore(data.GetValue("subjectID")))
                        };
                        foreach (var resource in part.resources)
                            RecordResource(observed, resource.resourceName, resource.amount);
                        var power = part.modules.FirstOrDefault(module => module.moduleName == "FAMAnnexPower");
                        if (power != null)
                        {
                            bool.TryParse(power.moduleValues.GetValue("repaired"), out observed.Repaired);
                            bool.TryParse(power.moduleValues.GetValue("tripped"), out observed.Tripped);
                        }
                        frame.Parts[asset.Role] = observed;
                    }
                }
            }
            if (construction!=null) frame.Construction=ExpansionSite.Read(construction,plan.SeparateFreight);
            return frame;
        }

        private static ScenarioVessel ReadVessel(Vessel vessel)
        {
            return new ScenarioVessel {
                Id = vessel.id,
                Body = vessel.mainBody.flightGlobalsIndex,
                Landed = vessel.Landed,
                Splashed = vessel.Splashed,
                Orbiting = vessel.situation == Vessel.Situations.ORBITING,
                Flying = vessel.situation == Vessel.Situations.FLYING || vessel.situation == Vessel.Situations.SUB_ORBITAL,
                Runway = vessel.Landed && (vessel.landedAt == "Runway" ||
                    (Math.Abs(vessel.latitude + .0486) < .006 && vessel.longitude >= -74.73 && vessel.longitude <= -74.47)),
                Loaded = vessel.loaded,
                Altitude = vessel.altitude,
                Periapsis = vessel.orbit?.PeA ?? double.NaN,
                Apoapsis = vessel.orbit?.ApA ?? double.NaN,
                Atmosphere = vessel.mainBody.atmosphereDepth,
                Radius = vessel.mainBody.Radius,
                Latitude = vessel.latitude,
                Longitude = vessel.longitude,
                SurfaceSpeed = vessel.srfSpeed,
                Position = vessel.packed && vessel.orbit != null ? vessel.orbit.getPositionAtUT(Planetarium.GetUniversalTime()) : vessel.GetWorldPos3D(),
                OrbitalVelocity = vessel.packed && vessel.orbit != null ? vessel.orbit.getOrbitalVelocityAtUT(Planetarium.GetUniversalTime()).xzy : vessel.obt_velocity
            };
        }

        private static bool ReadsCore(ScenarioAsset asset) => asset.Role == "corer" || asset.Role == "orbiter";

        private static bool IsCore(string subject) =>
            subject?.StartsWith("famPolarCore@MunSrfLanded", StringComparison.Ordinal) == true;

        private static void RecordResource(ScenarioPart part, string name, double amount)
        {
            switch (name)
            {
                case "LiquidFuel":
                    part.LiquidFuel += amount;
                    part.Vessel.LiquidFuel += amount;
                    break;
                case "Oxidizer":
                    part.Oxidizer += amount;
                    part.Vessel.Oxidizer += amount;
                    break;
                case "ElectricCharge":
                    part.ElectricCharge += amount;
                    break;
            }
        }
    }
}
