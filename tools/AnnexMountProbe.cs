// Real KSP editor prefab and flight renderer check for the four Spark fittings on one legacy part.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using KSP.UI.Screens;
using UnityEngine;

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public class AnnexMountProbe : MonoBehaviour
{
    const string Folder="FAM Annex Mounts";
    string output;
    static bool IsVisible(Transform bell,Transform model)
    {
        if (!bell.GetComponent<Renderer>().enabled) return false;
        for (var t=bell;t!=null && t!=model;t=t.parent)
            if (!t.gameObject.activeSelf) return false;
        return true;
    }
    private void Verify(Part deck,string source)
    {
        var root=deck.transform.Find("model");
        var fittings=root.GetComponentsInChildren<Transform>(true);
        var bells=fittings.Where(t=>t.name=="Bell" && t.GetComponent<Renderer>()!=null).ToArray();
        int visible=bells.Count(t=>IsVisible(t,root));
        foreach (var name in new[]{"BoatTail","LgMount","Shroud"}) {
            var matching=fittings.Where(t=>t.name==name).ToArray();
            if (matching.Length!=4 || matching.Any(t=>t.gameObject.activeSelf))
                throw new InvalidOperationException($"{source}: {name} visible {matching.Count(t=>t.gameObject.activeSelf)}/{matching.Length}");
        }
        var engine=deck.FindModuleImplementing<ModuleEngines>();
        int thrust=fittings.Count(t=>t.name==engine.thrustVectorTransformName);
        if(visible!=4 || thrust!=4 || engine.maxThrust!=32 || deck.FindAttachNode("top")==null || deck.FindAttachNode("bottom")==null)
            throw new InvalidOperationException($"{source}: {visible} visible bells, {thrust} thrust axes, {engine.maxThrust} kN");
        if(!deck.gameObject.activeInHierarchy && source!="catalogue")throw new InvalidOperationException("Inactive vessel deck");
        string info=$"{source}: {visible} visible bells; 12/12 shroud, boat-tail and large-mount meshes hidden; {thrust} thrust axes, {engine.maxThrust} kN; LF {deck.Resources.Get("LiquidFuel").amount:F3}, {deck.vessel?.situation}\n";
        File.AppendAllText(Path.Combine(output,"annex.txt"),info);
        Debug.Log("[Annex mount test] "+info);
    }
    IEnumerator Start()
    {
        output=Environment.GetEnvironmentVariable("FAM_ANNEX_MOUNTS_TEST");
        if(string.IsNullOrEmpty(output))yield break;
        DontDestroyOnLoad(gameObject);Application.runInBackground=true;
        var routine=Run();
        for(;;) {
            object step;
            try{if(!routine.MoveNext())break;step=routine.Current;}
            catch(Exception e){File.WriteAllText(Path.Combine(output,"failure.txt"),e.ToString());Debug.LogException(e);Application.Quit(1);yield break;}
            yield return step;
        }
        File.WriteAllText(Path.Combine(output,"pass.txt"),"Four matching bare stock bells in both native flights.\n");
        Application.Quit();
    }
    IEnumerator Run()
    {
        foreach (var checkpoint in new[]{"Fresh","Legacy"}) {
            while (FindObjectOfType<MainMenu>()==null) yield return null;
            yield return new WaitForSecondsRealtime(1);
            HighLogic.SaveFolder=Folder;
            var game=GamePersistence.LoadGame(checkpoint,Folder,true,false);
            HighLogic.CurrentGame=game;
            GamePersistence.UpdateScenarioModules(game);
            GameEvents.onGameStateCreated.Fire(game);
            GamePersistence.SaveGame(game,"persistent",Folder,SaveMode.OVERWRITE);
            game.Start();
            while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel==null || FlightGlobals.ActiveVessel.packed) yield return null;
            yield return new WaitForSeconds(2);
            var deck=FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).Single(p=>p.partInfo.name=="famAnnexDeck");
            Verify(deck,checkpoint);
            if(checkpoint=="Fresh") {
                Verify(PartLoader.getPartInfoByName("famAnnexDeck").partPrefab,"catalogue");
                HighLogic.LoadScene(GameScenes.MAINMENU);yield return null;
            }
        }
    }
}
