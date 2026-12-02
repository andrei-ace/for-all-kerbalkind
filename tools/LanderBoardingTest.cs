// Only the disposable test game loads this pilot. The Kerbal moves using KSP's real EVA keybindings.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ModuleWheels;
using UnityEngine;

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public sealed class LanderBoardingTest : MonoBehaviour
{
    const string Folder = "FAM Boarding Test";
    static KeyBinding held, released;
    static int pressed, lifted;
    string directory;
    StreamWriter trace;
    static readonly FieldInfo Airlock = AccessTools.Field(typeof(KerbalEVA), "currentAirlockPart");
    static readonly FieldInfo Nearby = AccessTools.Field(typeof(KerbalEVA), "currentLadderTriggers");
    static readonly FieldInfo Grip = AccessTools.Field(typeof(KerbalEVA), "currentLadder");

    static void Key(KeyBinding key)
    {
        if (held==key) return;
        released=held; lifted=Time.frameCount+1;
        held=key; pressed=Time.frameCount+1;
    }
    static void Held(KeyBinding __instance, ref bool __result) { if (held != null && __instance == held) __result = true; }
    static void Down(KeyBinding __instance, ref bool __result) { if (held != null && __instance == held && pressed == Time.frameCount) __result = true; }
    static void Up(KeyBinding __instance, ref bool __result) { if (released!=null && __instance==released && lifted==Time.frameCount) __result=true; }
    static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    void Note(string line) { trace.WriteLine(line); Debug.Log("[Boarding] " + line); }

    static Harmony PatchKeys()
    {
        var keys = new Harmony("fam.tests.boarding.input");
        keys.Patch(AccessTools.Method(typeof(KeyBinding),"GetKey"), postfix:new HarmonyMethod(typeof(LanderBoardingTest),"Held"));
        keys.Patch(AccessTools.Method(typeof(KeyBinding),"GetKeyDown"), postfix:new HarmonyMethod(typeof(LanderBoardingTest),"Down"));
        keys.Patch(AccessTools.Method(typeof(KeyBinding),"GetKeyUp"), postfix:new HarmonyMethod(typeof(LanderBoardingTest),"Up"));
        return keys;
    }

    IEnumerator Start()
    {
        directory=Environment.GetEnvironmentVariable("FAM_BOARDING_TEST");
        if (string.IsNullOrEmpty(directory)) yield break;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground=true;
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        PatchKeys();
        trace=new StreamWriter(Path.Combine(directory,"eva.tsv")) { AutoFlush=true };
        var work=new Stack<IEnumerator>();
        work.Push(Run());
        while (work.Count>0)
        {
            object step;
            try
            {
                var r=work.Peek();
                if (!r.MoveNext()) { work.Pop(); continue; }
                step=r.Current;
                if (step is IEnumerator child) { work.Push(child); continue; }
            }
            catch (Exception error)
            {
                Key(null);
                Note(error.ToString());
                File.WriteAllText(Path.Combine(directory,"failure.txt"),error.ToString());
                trace.Close();
                Application.Quit(1);
                yield break;
            }
            yield return step;
        }
        trace.Close();
        File.WriteAllText(Path.Combine(directory,"pass.txt"),"Stock EVA round trips passed: "+Environment.GetEnvironmentVariable("FAM_BOARDING_SHIPS")+"\n");
        Application.Quit();
    }

    IEnumerator Run()
    {
        var failures=new List<string>();
        foreach (string name in Environment.GetEnvironmentVariable("FAM_BOARDING_SHIPS").Split(','))
        {
            while (FindObjectOfType<MainMenu>() == null) yield return null;
            yield return new WaitForSecondsRealtime(.5f);
            HighLogic.SaveFolder=Folder;
            var game=GamePersistence.LoadGame(name,Folder,true,false);
            Need(game!=null,"Missing save "+name);
            HighLogic.CurrentGame=game;
            GamePersistence.UpdateScenarioModules(game);
            GameEvents.onGameStateCreated.Fire(game);
            GamePersistence.SaveGame(game,"persistent",Folder,SaveMode.OVERWRITE);
            game.Start();
            float wait=Time.realtimeSinceStartup+110;
            while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel==null || FlightGlobals.ActiveVessel.packed)
            {
                Need(Time.realtimeSinceStartup<wait,"Physics failed to start for "+name);
                yield return null;
            }
            var ship=FlightGlobals.ActiveVessel;
            var cabin=ship.rootPart;
            if (name=="Rescue") ship.ActionGroups.SetGroup(KSPActionGroup.Gear,true);
            yield return new WaitForSeconds(4);
            Need(ship.Landed && !ship.packed,"Need a landed "+name);
            var legs=ship.FindPartModulesImplementing<ModuleWheelDeployment>();
            Need(legs.All(leg=>leg.position>.98f),name+" has a stowed landing leg");
            if (name.EndsWith("Stairs",StringComparison.Ordinal) || name=="ExpansionHall")
            {
                if (name!="ExpansionHall") cabin=ship.parts.Single(p=>p.partInfo.name=="famJamestownAirlock");
                var stairs=cabin.FindModuleImplementing<ModuleAnimateGeneric>();
                if (stairs.animTime<.5f) stairs.Toggle();
                if (name=="RaisedStairs")
                {
                    var lift=ship.parts.Single(p=>p.partInfo.name=="famJamestownFrame").Modules["FAMBaseLift"];
                    lift.Events["RaiseToDock"].Invoke();
                    yield return new WaitForSeconds(20);
                }
                yield return new WaitForSeconds(3);
                Need(stairs.animTime>.99f,"Stairs must be unfolded");
            }
            else
            {
                var ladder=cabin.FindModuleImplementing<RetractableLadder>();
                Need(ladder!=null,name+" missing the stock ladder");
                ladder.Extend();
                var grip=cabin.FindModelTransform("ladderCollider").GetComponent<Collider>();
                float ladderDeadline=Time.time+12;
                while (grip!=null && !grip.enabled && Time.time<ladderDeadline) yield return null;
                Need(grip!=null && grip.enabled && grip.gameObject.activeInHierarchy,name+" deployed stock trigger is inactive: "+ladder.StateName);
            }
            Note($"{name}\t{cabin.partInfo.name}\tfoot height {ship.heightFromTerrain:F2}");
            var trip=Trip(name,cabin,ship);
            for (;;)
            {
                object step;
                try
                {
                    if (!trip.MoveNext()) break;
                    step=trip.Current;
                }
                catch (Exception error)
                {
                    Note(name+" FAILED "+error.Message);
                    failures.Add(name+": "+error.Message);
                    break;
                }
                yield return step;
            }
            Key(null);
            HighLogic.LoadScene(GameScenes.MAINMENU);
            yield return null;
        }
        Need(failures.Count==0,string.Join("\n",failures.ToArray()));
    }

    IEnumerator Trip(string name, Part cabin, Vessel ship)
    {
        ProtoCrewMember pilot=cabin.protoModuleCrew.FirstOrDefault();
        if (pilot==null)
        {
            pilot=HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
            Need(cabin.AddCrewmember(pilot),"Vacant seat for "+name);
            ship.SpawnCrew();
        }
        return Trip(name, cabin, cabin, pilot, null, Note);
    }

    public static IEnumerator WalkBetween(Part origin, Part destination, ProtoCrewMember member,
                                          Action beforeBoarding, Action<string> log)
    {
        var keys = PatchKeys();
        try
        {
            FlightGlobals.SetActiveVessel(origin.vessel);
            foreach (var cabin in new[] { origin, destination })
            {
                Need(cabin.airlock != null && !FlightEVA.HatchIsObstructedMore(cabin, cabin.airlock),
                     "The rescue route needs both crew hatches clear");
                cabin.FindModuleImplementing<RetractableLadder>().Extend();
            }
            yield return new WaitForSeconds(5);
            yield return Trip(member.name, origin, destination, member, beforeBoarding, log);
        }
        finally { Key(null); keys.UnpatchAll(keys.Id); }
    }

    static IEnumerator Trip(string name, Part cabin, Part destination, ProtoCrewMember pilot,
                            Action beforeBoarding, Action<string> note)
    {
        var ship=cabin.vessel;
        var hatch=cabin.airlock;
        Need(hatch!=null && !FlightEVA.HatchIsObstructedMore(cabin,hatch) && !FlightEVA.hatchInsideFairing(cabin),name+" hatch is obstructed");
        var eva=FlightEVA.fetch.spawnEVA(pilot,cabin,hatch,true);
        Need(eva!=null,"Stock EVA failed on "+name);
        yield return new WaitForSeconds(1);
        float start=Height(eva,cabin);
        note($"{name}\texit {pilot.name}\t{State(eva,cabin)}");
        Need(eva.OnALadder && Airlock.GetValue(eva) as Part == cabin,name+" failed to acquire its hatch on EVA");
        Key(GameSettings.EVA_back);
        float deadline=Time.time+15, next=Time.time, lastMovement=Time.time;
        float low=start;
        bool inspected=false;
        while (Time.time<deadline)
        {
            if (Height(eva,cabin)<low-.015f) { low=Height(eva,cabin); lastMovement=Time.time; }
            if (Time.time>=next) { next+=.6f;note($"{name}\tdown\t{State(eva,cabin)}"); }
            if (!inspected && Time.time-lastMovement>1.3f && start-low<=.6f)
            {
                var hits=Physics.OverlapSphere(eva.transform.position,.6f);
                foreach (var hit in hits.Where(c=>!c.isTrigger && c.GetComponentInParent<Part>()?.vessel==ship))
                    note($"{name} nearby solid {hit.name} at {Vector3.Distance(eva.transform.position,hit.ClosestPoint(eva.transform.position)):F3} m");
                inspected=true;
            }
            if (eva.vessel.Landed && !eva.OnALadder && start-low>.60f) break;
            // A held ladder need not release itself when the last rung reaches the ground.
            if (eva.OnALadder && start-low>.60f && low+ship.heightFromTerrain<.58f && Time.time-lastMovement>.7f) {
                Key(GameSettings.EVA_Jump); yield return new WaitForSeconds(.15f); Key(null); break;
            }
            yield return null;
        }
        Key(null);
        // Space releases the ladder with stock push-off velocity. Let the Mun's
        // gravity bring the Kerbal down, then walk back to the foot of the ladder.
        yield return new WaitForSeconds(1);
        deadline=Time.time+14;
        while ((!eva.vessel.Landed || eva.fsm.CurrentState.name.IndexOf("Ragdoll",StringComparison.OrdinalIgnoreCase)>=0)
               && Time.time<deadline)
            yield return null;
        Need(!eva.OnALadder && eva.vessel.Landed && start-low>.60f,name+" failed to reach the ground: "+State(eva,cabin));
        note($"{name}\tground\t{State(eva,cabin)}");
        if (destination != cabin)
            yield return Traverse(eva, cabin, destination);
        float ground=destination==cabin ? low : Height(eva,destination);
        var target = destination.FindModelTransform("ladderCollider");
        if (target==null) target=destination.FindModelTransform(name=="RaisedStairs"?"Extension shoe":"Ground shoe");
        deadline=Time.time+25; next=Time.time;
        float retry=Time.time;
        while (!eva.OnALadder && Time.time<deadline)
        {
            var up=destination.vessel.rootPart.transform.up;
            Vector3 delta=Vector3.ProjectOnPlane(target.position-eva.transform.position,up);
            if (Time.time>=next) { next+=1;note($"{name}\twalk {delta.magnitude:F2}\t{State(eva,destination)}"); }
            if (delta.sqrMagnitude>.005f)
                FlightCamera.fetch.SetCamCoordsFromPosition(eva.transform.position-delta.normalized*6+up*2);
            int nearby=(Nearby.GetValue(eva) as ICollection)?.Count ?? 0;
            if (nearby>0 && Time.time>=retry)
            {
                Key(GameSettings.EVA_Use);
                yield return new WaitForSeconds(.15f);
                Key(null);
                retry=Time.time+.45f;
            }
            else if (held!=GameSettings.EVA_forward) Key(GameSettings.EVA_forward);
            Need(!eva.JetpackIsThrusting,name+" unexpected EVAPack use on ground");
            yield return null;
        }
        Key(null);
        yield return new WaitForSeconds(.8f);
        Need(eva.OnALadder,name+" no reachable stock grab at the foot: "+State(eva,destination));
        Key(GameSettings.EVA_forward);
        deadline=Time.time+15; next=Time.time;
        while (Time.time<deadline && Airlock.GetValue(eva) as Part != destination)
        {
            if (Time.time>=next) { next+=.6f;note($"{name}\tup\t{State(eva,destination)}"); }
            Need(!eva.JetpackIsThrusting,name+" unexpected jetpack use");
            yield return null;
        }
        Key(null);
        Need(Airlock.GetValue(eva) as Part == destination && Height(eva,destination)-ground>.55f,name+" no stock Board prompt after climbing");
        note($"{name}\thatch\t{State(eva,destination)}");
        beforeBoarding?.Invoke();
        Key(GameSettings.EVA_Board);
        yield return new WaitForSeconds(.15f);
        Key(null);
        yield return new WaitForSeconds(1);
        Need(destination.protoModuleCrew.Contains(pilot),name+" B did not board the same Kerbal into the destination cabin");
        note($"{name}\tboarded\t{pilot.name}");
    }

    static IEnumerator Traverse(KerbalEVA eva, Part origin, Part destination)
    {
        var up = origin.vessel.rootPart.transform.up;
        Vector3 Flat(Vector3 v) => Vector3.ProjectOnPlane(v,up).normalized;
        var course = Flat(destination.transform.position-origin.transform.position);
        var departure = Flat(origin.airlock.position-origin.transform.position);
        var arrival = Flat(destination.airlock.position-destination.transform.position);
        const float safeDistance=7;
        yield return WalkTo(eva,up,()=>origin.transform.position+departure*safeDistance);
        yield return Around(eva,up,origin,departure,course,safeDistance);
        yield return WalkTo(eva,up,()=>destination.transform.position-course*safeDistance);
        yield return Around(eva,up,destination,-course,arrival,safeDistance);
    }

    static IEnumerator Around(KerbalEVA eva, Vector3 up, Part cabin, Vector3 from, Vector3 to, float radius)
    {
        float angle = Vector3.SignedAngle(from,to,up);
        int steps = Mathf.CeilToInt(Mathf.Abs(angle)/40);
        for (int step=1;step<=steps;step++)
        {
            var offset = Quaternion.AngleAxis(angle*step/steps,up)*from*radius;
            yield return WalkTo(eva,up,()=>cabin.transform.position+offset);
        }
    }

    static IEnumerator WalkTo(KerbalEVA eva, Vector3 up, Func<Vector3> waypoint)
    {
        float deadline=Time.time+120;
        var delta=Vector3.ProjectOnPlane(waypoint()-eva.transform.position,up);
        while (delta.magnitude>1)
        {
            Need(Time.time<deadline && !eva.JetpackIsThrusting,$"The rescuer did not walk to the waypoint ({delta.magnitude:F1} m remain)");
            FlightCamera.fetch.SetCamCoordsFromPosition(eva.transform.position-delta.normalized*6+up*2);
            Key(GameSettings.EVA_forward);
            yield return null;
            delta=Vector3.ProjectOnPlane(waypoint()-eva.transform.position,up);
        }
        Key(null);
    }

    static float Height(KerbalEVA eva,Part cabin) { return cabin.vessel.rootPart.transform.InverseTransformPoint(eva.transform.position).y; }
    static string State(KerbalEVA eva,Part cabin)
    {
        var hits=Nearby.GetValue(eva) as ICollection;
        Vector3 p=cabin.transform.InverseTransformPoint(eva.transform.position);
        return $"local ({p.x:F2},{p.y:F2},{p.z:F2})\t{eva.fsm.CurrentState.name}\tgrip={(Grip.GetValue(eva) as Collider)?.name} nearby={hits?.Count} landed={eva.vessel.Landed} board={Airlock.GetValue(eva) as Part == cabin}";
    }
}
