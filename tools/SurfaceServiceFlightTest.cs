using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using FAMSeasons;
using UnityEngine;

public sealed partial class CareerOfferSmoke
{
    static double Total(Vessel v, string resource) => v.parts.Sum(p => p.Resources.Get(resource)?.amount ?? 0);
    static double Capacity(Vessel v, string resource) => v.parts.Sum(p => p.Resources.Get(resource)?.maxAmount ?? 0);
    static void Near(double actual, double expected, string detail) => Need(Math.Abs(actual - expected) < .00001, $"{detail}: actual {actual:R}, expected {expected:R}");
    static void Burn(Vessel vessel, string resource, double amount)
    {
        foreach (var p in vessel.parts)
        {
            var tank = p.Resources.Get(resource);
            if (tank == null) continue;
            double used = Math.Min(amount, tank.amount);
            tank.amount -= used;
            amount -= used;
        }
    }

    static IEnumerator CheckDockedTransfer(Part donor, Part receiver, params string[] resources)
    {
        Need(donor.vessel == receiver.vessel, "Stock orbital transfer needs the real docking joint");
        var ui = UIPartActionController.Instance;
        // Pin the source window, then open the destination using the stock PAW.
        ui.SpawnPartActionWindow(donor);
        ui.GetItem(donor, false).OnPin(true);
        ui.SpawnPartActionWindow(receiver);
        yield return new WaitForSeconds(.7f);
        foreach (string resource in resources)
        {
            var from = donor.Resources.Get(resource);
            var to = receiver.Resources.Get(resource);
            to.amount = to.maxAmount - 4;
            double combined = from.amount + to.amount;
            Need(ui.ShowTransfers(from) && ui.ShowTransfers(to), $"Stock transfer controls unavailable for {resource}: windows {ui.GetItem(donor, false) != null}/{ui.GetItem(receiver, false) != null}, R&D {ScenarioUpgradeableFacilities.GetFacilityLevel(SpaceCenterFacility.ResearchAndDevelopment)}, crossfeed {HighLogic.CurrentGame.Parameters.CustomParams<GameParameters.AdvancedParams>().ResourceTransferObeyCrossfeed}");
            var left = ui.GetItem(donor, false).GetComponentsInChildren<UIPartActionResourceTransfer>(true).Single(r => r.Resource == from);
            var right = ui.GetItem(receiver, false).GetComponentsInChildren<UIPartActionResourceTransfer>(true).Single(r => r.Resource == to);
            typeof(UIPartActionResourceTransfer).GetMethod("OnBtnIn", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(right, null);
            float deadline = Time.realtimeSinceStartup + 12;
            while (to.maxAmount - to.amount > .00001 && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
            right.FlowStop(); left.FlowStop();
            Near(to.amount, to.maxAmount, "Stock orbital " + resource + " transfer");
            Near(from.amount + to.amount, combined, "Stock orbital " + resource + " conservation");
        }
        ui.GetItem(donor, false).OnPin(false);
        ui.Deselect(false);
        Debug.Log(Tag + $"Stock PAW transferred 4 units of {string.Join(" and ", resources)} from {donor.partInfo.name} to {receiver.partInfo.name} with conserved totals");
    }

    static void DockingPose(ModuleDockingNode moving, ModuleDockingNode target, float gap, float roll)
    {
        var guest = moving.nodeTransform;
        var host = target.nodeTransform;
        var up = Quaternion.AngleAxis(roll, host.forward) * host.up;
        moving.vessel.SetRotation(Quaternion.LookRotation(-host.forward, up) * Quaternion.Inverse(guest.rotation) * moving.vessel.transform.rotation, false);
        Physics.SyncTransforms();
        moving.vessel.Translate((Vector3d)(host.position + host.forward * gap - guest.position));
        Physics.SyncTransforms();
    }
    static IEnumerator DockTo(ModuleDockingNode moving, ModuleDockingNode target, float roll = 0)
    {
        float deadline = Time.realtimeSinceStartup + 12;
        while (moving.vessel != target.vessel && Time.realtimeSinceStartup < deadline)
        {
            if (moving.part.rb == null || target.part.rb == null)
            {
                yield return new WaitForFixedUpdate();
                continue;
            }
            DockingPose(moving, target, .045f, roll);
            foreach (var p in moving.vessel.parts)
            {
                if (p.rb == null) continue;
                p.rb.velocity = target.part.rb.velocity;
                p.rb.angularVelocity = target.part.rb.angularVelocity;
            }
            Physics.SyncTransforms();
            yield return new WaitForFixedUpdate();
        }
        yield return new WaitForSeconds(.5f);
        Need(moving.otherNode == target && target.otherNode == moving && moving.vessel == target.vessel,
            $"Docking to {target.nodeTransformName} failed: {moving.state}/{target.state}");
    }
    sealed class CargoFlight
    {
        public Part Orbiter, Payload;
        public ModuleDockingNode OrbiterPort;
        public Vessel Apollo;
    }
    static IEnumerator ReleaseCargo(string file, string hardware, CargoFlight result)
    {
        yield return LaunchPathfinder(file);
        var ship = FlightGlobals.ActiveVessel;
        var apollo = FlightGlobals.Vessels.FirstOrDefault(v => CareerPart.On(v).Any(p => p.Kind == "famJointAdapter"));
        Need(hardware != "famDepotPallet" || apollo != null, "Missing second visitor at the orbital fuel depot");
        var orbit = apollo?.orbit ?? new Orbit(0, 0, ship.mainBody.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), ship.mainBody);
        // A co-orbital checkpoint isolates bay release, both clear docking approaches and PAW fuel transfer.
        FlightGlobals.fetch.SetShipOrbit(ship.mainBody.flightGlobalsIndex, orbit.eccentricity, orbit.semiMajorAxis,
            orbit.inclination, orbit.LAN, orbit.meanAnomalyAtEpoch + 52 / orbit.semiMajorAxis, orbit.argumentOfPeriapsis, orbit.epoch);
        yield return new WaitForSeconds(1);
        float deadline = Time.realtimeSinceStartup + 20;
        while ((ship.packed || ship.orbit.PeA < 70000) && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(!ship.packed && ship.orbit.PeA > 70000, $"{file} did not reach the co-orbital fixture: packed={ship.packed}, {ship.situation}, Pe {ship.orbit.PeA:F0} m");
        var orbiter = ship.parts.Single(p => p.partInfo.name == "famPathfinder");
        var ownPort = ship.parts.Single(p => p.partInfo.name == "dockingPort2").FindModuleImplementing<ModuleDockingNode>();
        var depot = ship.parts.Single(p => p.partInfo.name == hardware);
        StockCells(depot,2);
        var rail = ship.FindPartModulesImplementing<FAMBayRelease>().Single();
        var doors = orbiter.FindModulesImplementing<ModuleAnimateGeneric>().Single(d => d.animationName == "bayDoors");
        ship.parts.Single(p => p.partInfo.name == "famCarrierPylon").FindModuleImplementing<ModuleDecouple>().Decouple();
        yield return new WaitForSeconds(.5f);
        orbiter.vessel.Translate((Vector3d)(orbiter.transform.right * 15));
        rail.Release();
        Need(orbiter.vessel == depot.vessel, "The payload released through closed bay doors");
        doors.Toggle();
        deadline = Time.realtimeSinceStartup + 9;
        while (doors.animTime < .995f && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(doors.animTime >= .995f, "The cargo bay did not open");
        rail.Release();
        yield return new WaitForSeconds(.6f);
        Need(orbiter.vessel != depot.vessel && depot.vessel.parts.Count == 3 &&
             depot.children.Count(p => p.partInfo.name == "solarPanels5") == 2, hardware + " did not separate with both stock panels");
        depot.vessel.Translate((Vector3d)(-orbiter.transform.forward * 18));
        yield return new WaitForSeconds(2);
        result.Orbiter = orbiter; result.Payload = depot; result.OrbiterPort = ownPort; result.Apollo = apollo;
    }
    static IEnumerator CheckDepotPallet()
    {
        var fixture = new CargoFlight();
        yield return ReleaseCargo("FAM S2 - Pathfinder Fuel Depot.craft", "famDepotPallet", fixture);
        Part orbiter = fixture.Orbiter, depot = fixture.Payload;
        var apollo = fixture.Apollo;
        var ownPort = fixture.OrbiterPort;
        var upper = depot.FindModulesImplementing<ModuleDockingNode>().Single(d => d.referenceAttachNode == "top");
        var lower = depot.FindModulesImplementing<ModuleDockingNode>().Single(d => d.referenceAttachNode == "bottom");
        float roll = ClearestRoll(upper, ownPort, out float depth, out string obstruction);
        Need(depth < .012f, $"The depot upper approach intersects {obstruction} by {depth:F3} m at roll {roll:F0}°");
        Debug.Log(Tag + $"Depot upper approach at roll {roll:F0}°, peak non-port penetration {depth:F3} m");
        yield return DockTo(upper, ownPort, roll);
        yield return CheckDockedTransfer(depot, orbiter, "LiquidFuel");
        yield return ApproachDepotVisitor(depot, apollo);
        var visiting = apollo.parts.Single(p => p.partInfo.name == "famJointAdapter").FindModuleImplementing<ModuleDockingNode>();
        var service = apollo.parts.Single(p => p.partInfo.name == "famApolloSMBus");
        roll = ClearestRoll(visiting, lower, out depth, out obstruction);
        Debug.Log(Tag + $"Apollo approach while the depot is in Pathfinder's bay: minimum penetration {depth:F3} m at roll {roll:F0}°, {obstruction}");
        Need(depth < .012f, $"The Apollo–depot approach intersects {obstruction} by {depth:F3} m");
        yield return DockTo(visiting, lower, roll);
        Need(upper.otherNode == ownPort && lower.otherNode == visiting && depot.vessel == service.vessel && depot.vessel == orbiter.vessel,
            "The depot did not retain both stock joints with Pathfinder and Apollo");
        yield return CheckDockedTransfer(depot, service, "LiquidFuel", "Oxidizer");
        Vector3d away = ownPort.nodeTransform.forward;
        var release = upper.Events["Undock"].active ? upper : ownPort;
        release.Undock();
        yield return new WaitForSeconds(.5f);
        Need(depot.vessel != orbiter.vessel, "The depot could not leave Pathfinder’s forward bay port");
        depot.vessel.Translate(away * 18);
        var soyuz = ContractConfigurator.ContractVesselTracker.Instance.GetAssociatedVessel("Joint Soyuz");
        yield return ApproachDepotVisitor(depot, soyuz);
        var collar = soyuz.parts.Single(p => p.partInfo.name == "famSoyuzOrbital").FindModuleImplementing<ModuleDockingNode>();
        var soyuzService = soyuz.parts.Single(p => p.partInfo.name == "famSoyuzService");
        roll = ClearestRoll(collar, upper, out depth, out obstruction);
        Need(depth < .012f, $"The Soyuz–depot approach intersects {obstruction} by {depth:F3} m at roll {roll:F0}°");
        yield return DockTo(collar, upper, roll);
        Need(upper.otherNode == collar && lower.otherNode == visiting && depot.vessel == service.vessel && depot.vessel == soyuzService.vessel,
            "The free-flying depot did not support both visitors at once");
        yield return CheckDockedTransfer(depot, soyuzService, "LiquidFuel", "Oxidizer");
        Debug.Log(Tag + "The 90 LF / 110 Ox depot served Pathfinder in its forward bay, then held Apollo and Soyuz on opposite stock ports in open orbit and supplied both ships");
    }

    static IEnumerator ApproachDepotVisitor(Part depot, Vessel guest)
    {
        FlightGlobals.ForceSetActiveVessel(depot.vessel);
        Vector3d separation = guest.GetWorldPos3D() - depot.vessel.GetWorldPos3D();
        if (separation.magnitude > 40) depot.vessel.Translate(separation.normalized * (separation.magnitude - 40));
        float deadline = Time.realtimeSinceStartup + 16;
        while ((!guest.loaded || guest.packed) && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(guest.loaded && !guest.packed, $"{guest.vesselName} did not unpack at the depot rendezvous, remaining range {Vector3d.Distance(guest.GetWorldPos3D(), depot.vessel.GetWorldPos3D()):F0} m");
    }

    static IEnumerator BringHoseTo(Part port, KerbalEVA eva)
    {
        var fitting = port.FindModelTransform("fuelCoupling") ?? port.airlock;
        var above = (port.transform.position - port.vessel.mainBody.transform.position).normalized;
        for (int i = 0; i < 6; i++)
        {
            eva.vessel.SetPosition(fitting.position + .45f * above, false);
            eva.part.rb.velocity = port.rb.velocity;
            Physics.SyncTransforms();
            yield return new WaitForFixedUpdate();
        }
    }
    static IEnumerator CheckSurfaceHose(string save, Guid annexId, Guid ferryId)
    {
        Vessel ferry = FlightGlobals.FindVessel(ferryId), annex = FlightGlobals.FindVessel(annexId);
        yield return new WaitForSeconds(3);
        Part cabin = ferry.parts.Single(p => p.partInfo.name == "famLSAMRescueCab");
        Part shelter = annex.parts.Single(p => p.partInfo.name == "famAnnex");
        var receive = cabin.FindModuleImplementing<FAMSurfaceService>();
        var supply = shelter.FindModuleImplementing<FAMSurfaceService>();
        Need(receive != null && supply != null, "Existing delivered annex and LSAM did not acquire the stock service patch");
        foreach (string kind in new[] {"LiquidFuel", "Oxidizer"}) Burn(ferry, kind, 74);
        double lf = Total(ferry, "LiquidFuel"), ox = Total(ferry, "Oxidizer");
        double stockLf = Total(annex, "LiquidFuel"), stockOx = Total(annex, "Oxidizer");
        var kerbal = cabin.protoModuleCrew.First();
        var eva = FlightEVA.fetch.spawnEVA(kerbal, cabin, cabin.airlock, true);
        yield return new WaitForSeconds(.7f);
        Need(eva != null && FlightGlobals.ActiveVessel == eva.vessel, "Missing live EVA hose carrier");
        yield return BringHoseTo(cabin, eva);
        receive.TakeHose();
        Need(receive.carrierName == kerbal.name && receive.donorFlightId == 0, "EVA did not take the receiving hose");
        var coupling = cabin.FindModelTransform("fuelCoupling") ?? cabin.airlock;
        Vector3 up = (coupling.position - ferry.mainBody.transform.position).normalized;
        Vector3 across = Vector3.Cross(up, Math.Abs(up.y) < .9 ? Vector3.up : Vector3.right).normalized;
        for (int i = 0; i < 6 && !string.IsNullOrEmpty(receive.carrierName); i++)
        {
            eva.vessel.SetPosition(coupling.position + 27 * across + up, false);
            eva.part.rb.velocity = cabin.rb.velocity;
            Physics.SyncTransforms();
            yield return new WaitForFixedUpdate();
        }
        Need(string.IsNullOrEmpty(receive.carrierName) && receive.donorFlightId == 0, "The carried 25 m hose reached 27 m");
        yield return BringHoseTo(cabin, eva);
        receive.TakeHose();
        supply.ConnectSupply();
        Need(receive.donorFlightId == 0, "Remote source connected without the Kerbal at its fitting");
        yield return BringHoseTo(shelter, eva);
        supply.ConnectSupply();
        yield return new WaitForSeconds(.5f);
        Need(receive.donorFlightId == shelter.flightID && !receive.pumping && receive.donorName == annex.vesselName, "Named donor connection did not bind both specific parts");
        Need(cabin.GetComponentsInChildren<LineRenderer>().Any(l => l.gameObject.name == "Surface refuelling hose" && l.positionCount == 13), "Connected hose was not drawn");
        double began = Planetarium.GetUniversalTime();
        supply.TogglePump();
        yield return new WaitForSeconds(1.1f);
        receive.TogglePump();
        double elapsed = Planetarium.GetUniversalTime() - began;
        double gainLf = Total(ferry, "LiquidFuel") - lf, gainOx = Total(ferry, "Oxidizer") - ox;
        Need(gainLf > 0 && gainOx > 0 && gainLf <= 9 * (elapsed + .04) && gainOx <= 11 * (elapsed + .04), "Hose flow exceeded its rate limit");
        Near(stockLf - Total(annex, "LiquidFuel"), gainLf, "Donor LF debit");
        Near(stockOx - Total(annex, "Oxidizer"), gainOx, "Donor Ox debit");
        receive.TogglePump();
        GamePersistence.SaveGame("connected-hose", save, SaveMode.OVERWRITE);
        yield return Focus(GamePersistence.LoadGame("connected-hose", save, true, false), ferryId);
        ferry = FlightGlobals.FindVessel(ferryId); annex = FlightGlobals.FindVessel(annexId);
        cabin = ferry.parts.Single(p => p.partInfo.name == "famLSAMRescueCab"); shelter = annex.parts.Single(p => p.partInfo.name == "famAnnex");
        receive = cabin.FindModuleImplementing<FAMSurfaceService>(); supply = shelter.FindModuleImplementing<FAMSurfaceService>();
        Need(receive.pumping && receive.donorFlightId == shelter.flightID, "Reload lost the chosen source or pump state");
        float deadline = Time.realtimeSinceStartup + 25;
        while (receive.pumping && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(!receive.pumping && receive.donorFlightId == shelter.flightID, "Full LSAM tanks did not stop the connected pump");
        Near(Total(ferry,"LiquidFuel"), Capacity(ferry,"LiquidFuel"), "Full LSAM LF");
        Near(Total(ferry,"Oxidizer"), Capacity(ferry,"Oxidizer"), "Full LSAM Ox");
        Near(Total(ferry,"LiquidFuel") + Total(annex,"LiquidFuel"), lf + stockLf, "LF after reload and fill");
        Near(Total(ferry,"Oxidizer") + Total(annex,"Oxidizer"), ox + stockOx, "Ox after reload and fill");
        Near(receive.deliveredFuel, Total(ferry,"LiquidFuel") - lf, "Metered LF");
        Near(receive.deliveredOxidizer, Total(ferry,"Oxidizer") - ox, "Metered Ox");
        Debug.Log(Tag + $"Stock surface hose transferred {receive.deliveredFuel:F2} LF / {receive.deliveredOxidizer:F2} Ox from {supply.vessel.vesselName} to {receive.vessel.vesselName}; debit, credit, limits and reload matched");
        Burn(ferry,"LiquidFuel",8); Burn(ferry,"Oxidizer",8);
        var locked = annex.parts.SelectMany(p => p.Resources.Cast<PartResource>())
            .Where(r => r.flowState && (r.resourceName == "LiquidFuel" || r.resourceName == "Oxidizer")).ToList();
        foreach (var tank in locked) tank.flowState = false;
        lf = Total(ferry,"LiquidFuel"); ox = Total(ferry,"Oxidizer");
        receive.TogglePump();
        yield return new WaitForSeconds(.5f);
        Need(!receive.pumping, "The hose kept pumping with the supply tanks locked");
        Near(Total(ferry,"LiquidFuel"),lf,"Locked supply LF"); Near(Total(ferry,"Oxidizer"),ox,"Locked supply Ox");
        foreach (var tank in locked) tank.flowState = true;
        Burn(annex,"LiquidFuel",Total(annex,"LiquidFuel")-2); Burn(annex,"Oxidizer",Total(annex,"Oxidizer")-3);
        lf=Total(ferry,"LiquidFuel"); ox=Total(ferry,"Oxidizer");
        receive.TogglePump();
        yield return new WaitForSeconds(1);
        Need(!receive.pumping, "Empty donor did not stop the pump");
        Near(Total(annex,"LiquidFuel"),0,"Empty donor LF"); Near(Total(annex,"Oxidizer"),0,"Empty donor Ox");
        Near(Total(ferry,"LiquidFuel")-lf,2,"Available donor LF only"); Near(Total(ferry,"Oxidizer")-ox,3,"Available donor Ox only");
        supply.Disconnect();
        Need(receive.donorFlightId == 0 && !receive.pumping, "Disconnect at the supplier left the receiving hose attached");
        var saved = GamePersistence.LoadGame("connected-hose", save, true, false);
        yield return Focus(saved, ferryId);
        ferry = FlightGlobals.FindVessel(ferryId);
        receive = ferry.parts.Single(p => p.partInfo.name == "famLSAMRescueCab").FindModuleImplementing<FAMSurfaceService>();
        yield return new WaitForSeconds(3);
        var motor = ferry.FindPartModulesImplementing<ModuleEngines>().First();
        motor.Activate(); ferry.OnFlyByWire += FullThrottle;
        deadline = Time.realtimeSinceStartup + 12;
        while ((ferry.Landed || receive.donorFlightId != 0) && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        ferry.OnFlyByWire -= FullThrottle;
        FlightInputHandler.state.mainThrottle = 0;
        Need(!ferry.Landed && receive.donorFlightId == 0 && !receive.pumping, "LSAM takeoff left the hose or pump connected");
        Debug.Log(Tag + "Stock surface hose stopped on empty tanks, disconnected at the supply fitting and automatically stowed on LSAM liftoff");
    }
}
