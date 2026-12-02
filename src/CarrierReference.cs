using System;
using KSP.Localization;

namespace FAMSeasons
{
    public sealed class FAMCarrierReference : PartModule
    {
        [KSPField(isPersistant = true)] public bool trackingNameResolved;
        string joinedName;

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            // Stock control surfaces have distinct fields for the moving blade and its
            // stationary lift frame. A rudder integrated into a horizontal hull needs both.
            foreach (var surface in part.FindModulesImplementing<ModuleControlSurface>())
                if (surface.transformName == "carrierRudder")
                    ((ModuleLiftingSurface)surface).transformName = "carrierFinFrame";
        }

        public void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || vessel == null || vessel.packed) return;
            var root = vessel.rootPart;
            if (root != null && root.partInfo.name == "famPathfinder" &&
                part.parent != null && part.parent.partInfo.name == "famCarrierPylon")
            {
                joinedName = vessel.vesselName;
                return;
            }
            // After the dorsal joint opens KSP roots the carrier at the vertical pylon.
            if (root == null || root.partInfo.name != "famCarrierPylon" || part.parent != root) return;
            var reference = vessel.GetReferenceTransformPart();
            if (reference == null || reference == root) vessel.SetReferenceTransform(part, true);
            if (trackingNameResolved || vessel.vesselType != VesselType.Debris) return;
            trackingNameResolved = true;
            if (VesselNaming.FindPriorityNamePart(vessel) != null) return;

            string name = vessel.vesselName;
            foreach (string source in new[] { joinedName, "FAM S2 - Pathfinder Air Launch",
                                              "FAM S2 - Pathfinder Fuel Depot", "FAM S2 - Pathfinder Station Builder" })
            {
                if (string.IsNullOrEmpty(source) || name != Vessel.AutoRename(vessel,source)) continue;
                name = source.StartsWith("FAM S2 - Pathfinder ",StringComparison.Ordinal) ? "Pathfinder Carrier" : source;
                break;
            }
            if (name == Localizer.Format("#autoLOC_900676")) name = "Pathfinder Carrier";
            part.vesselNaming = new VesselNaming { vesselName = name, vesselType = VesselType.Plane, namingPriority = 1 };
            GameEvents.onPartVesselNamingChanged.Fire(part);
        }
    }
}
