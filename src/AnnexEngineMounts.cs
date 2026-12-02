namespace FAMSeasons
{
    // ModulePartVariants can address only one matching GameObject in a compound part.
    // The Annex has four complete stock Spark models on a single historical engine module.
    public sealed class FAMAnnexEngineMounts : PartModule
    {
        private void FitBareBells()
        {
            if (part == null) return;
            var model = part.transform.Find("model");
            if (model == null) return;
            foreach (var transform in model.GetComponentsInChildren<UnityEngine.Transform>(true))
            {
                if (transform.name == "BoatTail" || transform.name == "LgMount" || transform.name == "Shroud")
                    transform.gameObject.SetActive(false);
            }
        }

        public override void OnAwake() { base.OnAwake(); FitBareBells(); }
        public override void OnIconCreate() { base.OnIconCreate(); FitBareBells(); }
        public override void OnStartFinished(StartState state) { base.OnStartFinished(state); FitBareBells(); }
    }
}
