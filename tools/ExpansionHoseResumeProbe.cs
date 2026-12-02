using System;
using System.Collections;
using System.IO;
using System.Linq;
using FAMSeasons;
using UnityEngine;

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public sealed class ExpansionHoseResumeProbe : MonoBehaviour
{
    const string Folder = "FAM Expansion Resume";
    string output;

    static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    void Write(string line)
    {
        File.AppendAllText(Path.Combine(output, "resume.txt"), line + "\n");
        Debug.Log("[Hose resume] " + line);
    }

    IEnumerator Start()
    {
        output = Environment.GetEnvironmentVariable("FAM_HALL_HOSE_RESUME");
        if (string.IsNullOrEmpty(output)) yield break;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground = true;
        var test = Run();
        while (true)
        {
            object next;
            try
            {
                if (!test.MoveNext()) break;
                next = test.Current;
            }
            catch (Exception error)
            {
                Write(error.ToString());
                File.WriteAllText(Path.Combine(output, "failure.txt"), error.ToString());
                Application.Quit(1);
                yield break;
            }
            yield return next;
        }
        File.WriteAllText(Path.Combine(output, "pass.txt"), "The saved power hall retained its donor and resumed pumping.\n");
        Application.Quit();
    }

    static double Amount(FAMSurfaceService port, string resource)
    {
        return port.vessel.parts.Sum(part => part.Resources.Get(resource)?.amount ?? 0);
    }

    IEnumerator Run()
    {
        while (FindObjectOfType<MainMenu>() == null) yield return null;
        yield return new WaitForSecondsRealtime(1);
        HighLogic.SaveFolder = Folder;
        var game = GamePersistence.LoadGame("Hose", Folder, true, false);
        HighLogic.CurrentGame = game;
        GamePersistence.UpdateScenarioModules(game);
        GameEvents.onGameStateCreated.Fire(game);
        GamePersistence.SaveGame(game, "persistent", Folder, SaveMode.OVERWRITE);
        game.Start();

        FAMSurfaceService hall = null, donor = null;
        while (hall == null || donor == null)
        {
            foreach (var port in FindObjectsOfType<FAMSurfaceService>())
            {
                if (port.part?.partInfo?.name == "famExpansionHall") hall = port;
                if (port.part?.partInfo?.name == "famAnnex") donor = port;
            }
            yield return null;
        }
        var hoseEnd = hall.part.FindModelTransform("fuelCoupling");
        var supplyEnd = donor.part.FindModelTransform("fuelCoupling");
        Check(hoseEnd != null && supplyEnd != null, "Missing physical hose end on the saved vessels");
        double start = Time.fixedTime, nextSample = 0;
        uint lastId = hall.donorFlightId;
        double initialFuel = hall.deliveredFuel, initialOxidizer = hall.deliveredOxidizer;
        double supplyFuel = Amount(donor, "LiquidFuel"), supplyOxidizer = Amount(donor, "Oxidizer");
        double receiveFuel = Amount(hall, "LiquidFuel"), receiveOxidizer = Amount(hall, "Oxidizer");
        while (Time.fixedTime < start + 11)
        {
            if (Time.fixedTime >= nextSample || lastId != hall.donorFlightId)
            {
                float distance = Vector3.Distance(hoseEnd.position, supplyEnd.position);
                Write($"t {Time.fixedTime - start:F2}, hall {hall.vessel.situation}/{hall.vessel.srfSpeed:F3} packed {hall.vessel.packed}, " +
                    $"donor {donor.vessel.situation}/{donor.vessel.srfSpeed:F3} packed {donor.vessel.packed}, " +
                    $"couplings {distance:F2} m, key {hall.donorFlightId} actual {donor.part.flightID}, " +
                    $"pumping {hall.pumping}, delivered {hall.deliveredFuel:F2}/{hall.deliveredOxidizer:F2}");
                lastId = hall.donorFlightId;
                nextSample = Time.fixedTime + .25f;
            }
            yield return new WaitForFixedUpdate();
        }
        Check(FlightGlobals.ActiveVessel == hall.vessel, "The saved power hall must be the active vehicle");
        Check(hall.donorFlightId == donor.part.flightID, "The saved hose lost its source fitting");
        double fuel = hall.deliveredFuel - initialFuel, oxidizer = hall.deliveredOxidizer - initialOxidizer;
        Check(fuel > .1 && oxidizer > .1, "The saved hose failed to resume its pump");
        Check(Math.Abs(supplyFuel - Amount(donor, "LiquidFuel") - fuel) < .05 &&
            Math.Abs(supplyOxidizer - Amount(donor, "Oxidizer") - oxidizer) < .05,
            "The resumed pump debited a different amount from its source");
        Check(Math.Abs(Amount(hall, "LiquidFuel") - receiveFuel - fuel) < .05 &&
            Math.Abs(Amount(hall, "Oxidizer") - receiveOxidizer - oxidizer) < .05,
            "The saved power hall did not receive the recorded fuel");
        Check(hall.GetComponentsInChildren<LineRenderer>().Any(line =>
            line.gameObject.name == "Surface refuelling hose" && line.positionCount == 13), "The restored hose line is missing");
        Write($"Restored the original donor and visible hose; both live tanks account for {fuel:F2} LF/{oxidizer:F2} oxidizer after load.");
    }
}
