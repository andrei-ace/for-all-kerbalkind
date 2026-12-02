using System.Linq;
using UnityEngine;

namespace FAMSeasons
{
    public sealed class FAMAnnexPower : PartModule
    {
        [KSPField(isPersistant = true)] public bool tripped;
        [KSPField(isPersistant = true)] public bool repaired;
        [KSPField(guiActive = true, guiName = "Annex power bus")] public string readout;

        public void Trip()
        {
            tripped = true;
            repaired = false;
            Display();
        }

        [KSPEvent(guiName = "Reset annex breaker", guiActiveUnfocused = true,
                  externalToEVAOnly = true, unfocusedRange = 3f)]
        public void ResetBreaker()
        {
            var kerbal = FlightGlobals.ActiveVessel;
            if (!tripped || kerbal == null || !kerbal.isEVA ||
                Vector3.Distance(kerbal.transform.position, part.transform.position) > 3.6f)
                return;
            tripped = false;
            repaired = true;
            Display();
            ScreenMessages.PostScreenMessage("Jamestown annex power restored", 4f, ScreenMessageStyle.UPPER_CENTER);
        }

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            if (HighLogic.LoadedSceneIsFlight) GameEvents.onVesselWasModified.Add(RefreshBus);
            Display();
        }

        private void OnDestroy() => GameEvents.onVesselWasModified.Remove(RefreshBus);

        private void RefreshBus(Vessel changed)
        {
            if (changed != vessel || vessel == null) return;
            foreach (var panel in part.children.SelectMany(p => p.FindModulesImplementing<ModuleDeployableSolarPanel>()))
            {
                var stock = panel.part.partInfo.partPrefab.FindModuleImplementing<ModuleDeployableSolarPanel>();
                if (stock != null) panel.chargeRate = tripped ? 0f : stock.chargeRate;
            }
        }

        private void Display()
        {
            readout = tripped ? "Breaker tripped" : repaired ? "Restored" : "Online";
            Events[nameof(ResetBreaker)].active = tripped;
            if (HighLogic.LoadedSceneIsFlight) RefreshBus(vessel);
        }
    }
}
