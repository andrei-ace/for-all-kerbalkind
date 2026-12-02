// Stock AG1 drives both doors. The probe observes Unity's live colliders each physics tick.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public sealed class PathfinderBayTest : MonoBehaviour
{
    const string Folder = "FAM Bay Test";
    string output;
    StreamWriter telemetry;
    float deepest;
    string obstruction = "";

    static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    IEnumerator Start()
    {
        output = Environment.GetEnvironmentVariable("FAM_BAY_TEST");
        if (string.IsNullOrEmpty(output)) yield break;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground = true;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        telemetry = new StreamWriter(Path.Combine(output, "door-travel.tsv")) { AutoFlush = true };
        telemetry.WriteLine("payload\tdirection\tanimation\tport_degrees\tstarboard_degrees\tsolid_pairs\tpenetration_m\tobstruction");
        var checks = new Stack<IEnumerator>();
        checks.Push(All());
        while (checks.Count > 0)
        {
            object step = null;
            try
            {
                var routine = checks.Peek();
                if (!routine.MoveNext()) { checks.Pop(); continue; }
                step = routine.Current;
                if (step is IEnumerator inner) { checks.Push(inner); continue; }
            }
            catch (Exception error)
            {
                telemetry.Dispose();
                File.WriteAllText(Path.Combine(output, "failure.txt"), error.ToString());
                Debug.LogError("[Pathfinder bay test] " + error);
                Application.Quit(1);
                yield break;
            }
            yield return step;
        }
        telemetry.Dispose();
        File.WriteAllText(Path.Combine(output, "pass.txt"), "Three cargo fits opened and closed using stock AG1 at 1×.\n");
        Debug.Log("[Pathfinder bay test] PASS all cargo variants");
        Application.Quit();
    }

    IEnumerator All()
    {
        foreach (string variant in new[] { "Flight Relay", "Fuel Depot", "Station Junction" })
        {
            while (FindObjectOfType<MainMenu>() == null) yield return null;
            yield return new WaitForSecondsRealtime(.5f);
            HighLogic.SaveFolder = Folder;
            var game = GamePersistence.LoadGame(variant, Folder, true, false);
            Need(game != null, "Could not load " + variant);
            HighLogic.CurrentGame = game;
            GamePersistence.UpdateScenarioModules(game);
            GameEvents.onGameStateCreated.Fire(game);
            GamePersistence.SaveGame(game, "persistent", Folder, SaveMode.OVERWRITE);
            game.Start();
            float deadline = Time.realtimeSinceStartup + 100;
            while (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel == null || FlightGlobals.ActiveVessel.packed)
            {
                Need(Time.realtimeSinceStartup < deadline, "The orbital save failed to enter physics");
                yield return null;
            }
            yield return new WaitForSeconds(1);
            yield return Inspect(FlightGlobals.ActiveVessel, variant);
            HighLogic.LoadScene(GameScenes.MAINMENU);
            while (HighLogic.LoadedScene != GameScenes.MAINMENU) yield return null;
        }
        Need(deepest < .0002f, $"Penetration {deepest:F5} m: {obstruction}");
    }

    IEnumerator Inspect(Vessel vessel, string variant)
    {
        Part fuselage = vessel.parts.Single(p => p.partInfo.name == "famPathfinder");
        var bay = fuselage.FindModulesImplementing<ModuleAnimateGeneric>().Single(m => m.animationName == "bayDoors");
        var cargo = vessel.parts.Single(p => p.partInfo.name ==
            (variant == "Flight Relay" ? "famPathfinderRelay" : variant == "Fuel Depot" ? "famDepotPallet" : "famStationNode"));
        var hinges = new[] { fuselage.FindModelTransform("bayDoorPort"), fuselage.FindModelTransform("bayDoorStarboard") };
        Need(hinges.All(t => t != null), "Missing animated door hinges");
        var rest = hinges.Select(t => t.localRotation).ToArray();
        var all = vessel.parts.SelectMany(p => p.GetComponentsInChildren<Collider>())
            .Where(c => c.enabled && c.gameObject.activeInHierarchy && !c.isTrigger && !(c is WheelCollider)).Distinct().ToArray();
        var doors = hinges.Select(t => all.Where(c => c.transform.IsChildOf(t)).ToArray()).ToArray();
        Need(doors.All(s => s.Length >= 4), "Both doors need their physical moving panels");
        var fixedSolids = all.Except(doors[0]).Except(doors[1]).ToArray();
        Need(fixedSolids.Select(c => c.GetComponentInParent<Part>().partInfo.name).Distinct()
               .Intersect(new[] { "famPathfinder", "famDeltaPanel", "famDeltaPanelR", cargo.partInfo.name }).Count() == 4,
             "Missing fuselage, delta wing or payload colliders");
        var pairs = new List<KeyValuePair<Collider,Collider>>();
        foreach (var a in doors[0]) foreach (var b in doors[1]) pairs.Add(new KeyValuePair<Collider,Collider>(a,b));
        foreach (var moving in doors)
            foreach (var a in moving) foreach (var b in fixedSolids) pairs.Add(new KeyValuePair<Collider,Collider>(a,b));
        Need(!vessel.packed && TimeWarp.CurrentRateIndex == 0 && bay.animTime < .01 && cargo.ShieldedFromAirstream,
             "The orbital demo must start with the cargo held inside a closed bay at 1×");
        var toggle = bay.Actions["ToggleAction"];
        Need(toggle != null && (toggle.actionGroup & KSPActionGroup.Custom01) != 0, "The bay is not bound to AG1");
        // A third command reverses a partially open bay to test its return path.
        foreach (string direction in new[] { "open", "close", "half-open", "reverse" })
        {
            bool opening = direction == "open" || direction == "half-open";
            bool partial = direction == "half-open";
            int samples = 0;
            float previous = bay.animTime;
            bool half = false, turningBack = false, reissued = false;
            double reachedOpenAt = -1;
            float deadline = Time.realtimeSinceStartup + 35;
            while (true)
            {
                Physics.SyncTransforms();
                float max = 0;
                string hit = "";
                foreach (var pair in pairs)
                {
                    var a = pair.Key;
                    var b = pair.Value;
                    if (!a.bounds.Intersects(b.bounds)) continue;
                    if (Physics.ComputePenetration(a,a.transform.position,a.transform.rotation,b,b.transform.position,b.transform.rotation,
                        out Vector3 normal,out float depth) && depth > max)
                    {
                        max = depth;
                        hit = $"{a.transform.parent.name}/{a.name} with {b.GetComponentInParent<Part>().partInfo.name}/{b.name}";
                    }
                }
                if (max > deepest) { deepest = max; obstruction = variant+" "+direction+" "+bay.animTime.ToString("F3")+" "+hit; }
                var angles = hinges.Select((t,i) => Quaternion.Angle(rest[i],t.localRotation)).ToArray();
                telemetry.WriteLine($"{variant}\t{direction}\t{bay.animTime:F5}\t{angles[0]:F3}\t{angles[1]:F3}\t{pairs.Count}\t{max:F6}\t{hit}");
                Need(Math.Abs(angles[0]-angles[1]) < .1, "Door motion lost left/right symmetry");
                if (direction == "reverse")
                {
                    if (bay.animTime < previous-.001) turningBack = true;
                    if (turningBack) Need(bay.animTime <= previous+.001, "The returning doors changed direction");
                    if (!turningBack && !reissued && previous>=.999 && bay.animTime>=.999)
                    {
                        // Animation time can reach 1.0 one rendered frame before stock unlocks its event.
                        if (reachedOpenAt < 0) reachedOpenAt = Planetarium.GetUniversalTime();
                        if (Planetarium.GetUniversalTime()-reachedOpenAt>=.55)
                        {
                            vessel.ActionGroups.ToggleGroup(KSPActionGroup.Custom01);
                            reissued=true;
                            Debug.Log("[Pathfinder bay test] "+variant+" completed its opening throw before accepting reverse AG1");
                        }
                    }
                }
                else Need(opening ? bay.animTime >= previous-.001 : bay.animTime <= previous+.001, "Door travel reversed unexpectedly");
                previous = bay.animTime;
                half |= bay.animTime > .4 && bay.animTime < .6;
                if (samples > 0 && (opening ? bay.animTime >= (partial ? .52 : .999) : bay.animTime <= .001))
                {
                    Need(half && samples > 15 && (partial || (opening ? angles.Min() > 123 : angles.Max() < .1)), "Incomplete native animation sweep");
                    break;
                }
                if (samples++ == 0) vessel.ActionGroups.ToggleGroup(KSPActionGroup.Custom01);
                Need(Time.realtimeSinceStartup < deadline, $"AG1 {direction} stalled at {bay.animTime:F3}");
                yield return new WaitForFixedUpdate();
            }
            if (!partial)
            {
                yield return new WaitForSeconds(.5f);
                Need(cargo.ShieldedFromAirstream != opening, "Stock shielding disagrees with final door position");
            }
            Debug.Log($"[Pathfinder bay test] {variant} {direction}: {samples} physics samples, {pairs.Count} solid pairs, {doors[0].Length}+{doors[1].Length} panels");
        }
    }
}
