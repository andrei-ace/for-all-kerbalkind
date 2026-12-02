using System.Linq;

namespace FAMSeasons
{
    public sealed class FAMBayRelease : PartModule
    {
        private ModuleDecouple separator;
        private ModuleAnimateGeneric doors;

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            separator=part.FindModuleImplementing<ModuleDecouple>();
            doors=part.parent?.FindModulesImplementing<ModuleAnimateGeneric>().FirstOrDefault(d=>d.animationName=="bayDoors");
            if (separator==null) return;
            separator.stagingEnabled=false;
            separator.Events["Decouple"].guiActive=false;
            separator.Actions["DecoupleAction"].active=false;
        }

        public void Update()
        {
            if (!HighLogic.LoadedSceneIsFlight || separator==null) return;
            Events[nameof(Release)].active=Ready();
        }

        private bool Ready() => separator!=null && !separator.isDecoupled && part.FindAttachNode("top")?.attachedPart!=null &&
            (doors==null || doors.animTime>=.995f);

        [KSPEvent(guiActive=true,guiName="Release payload")]
        public void Release()
        {
            if (Ready()) separator.Decouple();
        }

        [KSPAction("Release payload")]
        public void ReleaseAction(KSPActionParam _) { Release(); }
    }
}
