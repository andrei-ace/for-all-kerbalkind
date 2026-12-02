using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace FAMSeasons
{
    public sealed class FAMSurfaceService : PartModule
    {
        public const float HoseLength = 25f;
        private const float CouplingReach = 3.5f;
        private const double MaxGroundSpeed = .5;
        private static readonly List<FAMSurfaceService> ports = new List<FAMSurfaceService>();

        [KSPField(isPersistant = true)] public uint donorFlightId;
        [KSPField(isPersistant = true)] public string donorName = "";
        [KSPField(isPersistant = true)] public string carrierName = "";
        [KSPField(isPersistant = true)] public bool pumping;
        [KSPField(isPersistant = true)] public double deliveredFuel, deliveredOxidizer;
        [KSPField(guiActive = true, guiName = "Surface hose")] public string status = "Stowed";
        [KSPField(guiActive = true, guiName = "Delivered (LF / Ox)")] public string delivered = "";
        private Transform coupling;
        private LineRenderer hose;
        private Material hoseMaterial;
        private float nextDisplay, readyAfter;
        private bool restoringConnection;
        private float restoreStarted = -1f, stationarySince = -1f;
        private string stopped = "";
        private bool Carried => !string.IsNullOrEmpty(carrierName);
        private bool Connected => donorFlightId != 0;
        private Vector3 Position => (coupling != null ? coupling : part.airlock != null ? part.airlock : part.transform).position;
        private FAMSurfaceService Source => ports.FirstOrDefault(p => p != null && p.part != null && p.part.flightID == donorFlightId);
        private FAMSurfaceService Recipient => ports.FirstOrDefault(p => p != null && p.donorFlightId != 0 && p.donorFlightId == part.flightID);
        private static bool Stationary(Vessel v) => v != null && v.Landed && v.loaded && !v.packed && v.state != Vessel.State.DEAD && v.srfSpeed <= MaxGroundSpeed;
        private static string EvaName(Vessel v) => v != null && v.isEVA ? v.GetVesselCrew().FirstOrDefault()?.name : null;
        private static Vessel Kerbal(string name) => FlightGlobals.Vessels.FirstOrDefault(v => v != null && v.loaded && v.isEVA && EvaName(v) == name);
        private bool EvaAt(Vessel eva) => eva != null && eva.isEVA && eva.mainBody == vessel.mainBody &&
            Vector3.Distance(eva.transform.position, Position) <= CouplingReach;
        private bool CanJoin(FAMSurfaceService source) => source != null && source != this && source.vessel != vessel &&
            Stationary(vessel) && Stationary(source.vessel) && vessel.mainBody == source.vessel.mainBody &&
            Vector3.Distance(Position, source.Position) <= HoseLength;

        public override string GetInfo() => "A Kerbal can carry this 25 m hose from a parked receiver to a nearby supply fitting. " +
            "The pump transfers up to 9 LiquidFuel and 11 Oxidizer units per second.";

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            if (!HighLogic.LoadedSceneIsFlight) return;
            coupling = part.FindModelTransform("fuelCoupling");
            if (!ports.Contains(this)) ports.Add(this);
            restoringConnection = Connected || Carried;
            readyAfter = Time.unscaledTime + 2f;
            Refresh();
        }
        private void OnDestroy()
        {
            ports.Remove(this);
            ClearLine();
            if (hoseMaterial != null) Destroy(hoseMaterial);
        }

        [KSPEvent(guiName = "Take receiving hose", guiActiveUnfocused = true, externalToEVAOnly = true, unfocusedRange = 3.5f)]
        public void TakeHose()
        {
            var eva = FlightGlobals.ActiveVessel;
            string name = EvaName(eva);
            if (!Stationary(vessel) || !EvaAt(eva) || string.IsNullOrEmpty(name) || Connected || Carried || Recipient != null ||
                ports.Any(p => p != null && p.carrierName == name)) return;
            carrierName = name;
            stopped = "";
            deliveredFuel = deliveredOxidizer = 0;
            Refresh();
        }

        [KSPEvent(guiName = "Connect as fuel supply", guiActiveUnfocused = true, externalToEVAOnly = true, unfocusedRange = 3.5f)]
        public void ConnectSupply()
        {
            var eva = FlightGlobals.ActiveVessel;
            string name = EvaName(eva);
            if (string.IsNullOrEmpty(name) || !EvaAt(eva) || Carried || Connected || Recipient != null) return;
            var receiver = ports.FirstOrDefault(p => p != null && p.carrierName == name);
            if (receiver == null || !receiver.CanJoin(this)) return;
            receiver.donorFlightId = part.flightID;
            receiver.donorName = vessel.vesselName;
            receiver.carrierName = "";
            receiver.pumping = false;
            receiver.stopped = "";
            receiver.Refresh();
            Refresh();
        }

        [KSPEvent(guiName = "Start fuel pump", guiActive = true, guiActiveUnfocused = true, unfocusedRange = 3.5f)]
        public void TogglePump()
        {
            var receiver = Connected ? this : Recipient;
            if (receiver == null || !receiver.CanJoin(receiver.Source)) return;
            receiver.pumping = !receiver.pumping;
            receiver.stopped = receiver.pumping ? "" : "Paused";
            receiver.Refresh();
            Refresh();
        }

        [KSPEvent(guiName = "Stow hose", guiActive = true, guiActiveUnfocused = true, unfocusedRange = 3.5f)]
        public void Disconnect()
        {
            var owner = Carried || Connected ? this : Recipient;
            if (owner == null) return;
            owner.donorFlightId = 0;
            owner.donorName = owner.carrierName = "";
            owner.pumping = false;
            owner.restoringConnection = false;
            owner.stopped = "";
            owner.ClearLine();
            owner.Refresh();
            if (owner != this) Refresh();
        }
        private static IEnumerable<PartResource> Tanks(Vessel vessel, string resource)
        {
            foreach (var p in vessel.parts)
            {
                var tank = p.Resources.Get(resource);
                if (tank != null && tank.flowState) yield return tank;
            }
        }
        // KSP's own PAW uses Part.TransferResource for part-local addition and removal.
        // Both movements run on this physics tick. Restore any rejected remainder to its source tank.
        internal static double PumpResource(Vessel donor, Vessel receiver, string resource, double allowance)
        {
            double moved = 0;
            foreach (var output in Tanks(donor, resource))
            {
                if (output.amount <= 0) continue;
                foreach (var input in Tanks(receiver, resource))
                {
                    double amount = Math.Min(Math.Min(output.amount, input.maxAmount - input.amount), allowance - moved);
                    if (amount <= 1e-9) continue;
                    double before = output.amount;
                    output.part.TransferResource(output, -amount, input.part);
                    double withdrawn = before - output.amount;
                    if (withdrawn <= 0) continue;
                    before = input.amount;
                    input.part.TransferResource(input, withdrawn, output.part);
                    double accepted = input.amount - before;
                    if (accepted < withdrawn) output.amount += withdrawn - accepted;
                    moved += accepted;
                    if (allowance - moved <= 1e-8) return moved;
                }
            }
            return moved;
        }
        private bool WaitingForGroundContact(FAMSurfaceService source)
        {
            if (!restoringConnection) return false;
            // Stock can unpack two saved landed vessels on different ticks, then move them to
            // the PQS collider. Hold the existing binding without moving any fuel until both settle.
            if (Connected && source?.vessel != null && source.vessel.packed) return true;
            float now = Time.fixedTime;
            if (restoreStarted < 0f) restoreStarted = now;
            var carrier = Carried ? Kerbal(carrierName) : null;
            bool settled = Connected ? CanJoin(source) : Stationary(vessel) && carrier != null &&
                carrier.mainBody == vessel.mainBody && Vector3.Distance(Position, carrier.transform.position) <= HoseLength;
            if (!settled) stationarySince = -1f;
            else if (stationarySince < 0f) stationarySince = now;
            if (now - restoreStarted < 8f && (stationarySince < 0f || now - stationarySince < 1.5f)) return true;
            restoringConnection = false;
            return false;
        }

        private void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || vessel == null || part == null || vessel.packed ||
                Time.unscaledTime < readyAfter || (!Carried && !Connected)) return;
            var source = Connected ? Source : null;
            if (WaitingForGroundContact(source)) return;
            if (!Stationary(vessel)) { Disconnect(); return; }
            if (Carried)
            {
                var eva = Kerbal(carrierName);
                if (eva == null || eva.mainBody != vessel.mainBody || Vector3.Distance(Position, eva.transform.position) > HoseLength) Disconnect();
                return;
            }
            if (source == null || source.vessel == null || source.vessel.packed)
            {
                // Give both ends time to instantiate on reload. An intact packed source can reconnect on unpack.
                bool exists = FlightGlobals.Vessels.Any(v => v != null && v.state != Vessel.State.DEAD && v.mainBody == vessel.mainBody &&
                    v.Landed && v.protoVessel != null && v.protoVessel.protoPartSnapshots.Any(p => p.flightID == donorFlightId));
                if (!exists) Disconnect();
                return;
            }
            if (!CanJoin(source)) { Disconnect(); return; }
            if (!pumping) return;
            double dt = Math.Min(TimeWarp.fixedDeltaTime, .5);
            double fuel = PumpResource(source.vessel, vessel, "LiquidFuel", 9 * dt);
            double ox = PumpResource(source.vessel, vessel, "Oxidizer", 11 * dt);
            deliveredFuel += fuel;
            deliveredOxidizer += ox;
            if (fuel + ox < 1e-8)
            {
                pumping = false;
                stopped = "Supply empty or receiving tanks full or locked";
                Refresh();
            }
        }
        private void Update()
        {
            if (!HighLogic.LoadedSceneIsFlight || part == null || vessel == null || Time.unscaledTime < nextDisplay) return;
            nextDisplay = Time.unscaledTime + .35f;
            Refresh();
        }
        private void Refresh()
        {
            if (vessel == null || part == null || !HighLogic.LoadedSceneIsFlight) return;
            var eva = FlightGlobals.ActiveVessel;
            string name = EvaName(eva);
            var carried = string.IsNullOrEmpty(name) ? null : ports.FirstOrDefault(p => p != null && p.carrierName == name);
            var receiver = Connected ? this : Recipient;
            bool free = !Connected && !Carried && receiver == null;
            Events[nameof(TakeHose)].active = free && carried == null && Stationary(vessel) && EvaAt(eva);
            Events[nameof(ConnectSupply)].active = free && carried != null && EvaAt(eva) && carried.CanJoin(this);
            if (carried != null) Events[nameof(ConnectSupply)].guiName = "Supply " + carried.vessel.vesselName + " from " + vessel.vesselName;
            Events[nameof(Disconnect)].active = Carried || receiver != null;
            Events[nameof(Disconnect)].guiName = Carried ? "Stow carried hose" : "Disconnect hose";
            Events[nameof(TogglePump)].active = receiver != null;
            if (receiver != null)
            {
                var source = receiver.Source;
                if (source != null && source.vessel != null) receiver.donorName = source.vessel.vesselName;
                status = receiver.pumping ? "Pumping" : string.IsNullOrEmpty(receiver.stopped) ? "Connected" : receiver.stopped;
                status += ": " + receiver.donorName + " → " + receiver.vessel.vesselName;
                Events[nameof(TogglePump)].guiName = receiver.pumping ? "Pause fuel pump" : "Pump from " + receiver.donorName;
                delivered = receiver.deliveredFuel.ToString("F1") + " / " + receiver.deliveredOxidizer.ToString("F1");
            }
            else
            {
                status = Carried ? "Carried by " + carrierName + " (25 m)" : "Stowed";
                delivered = deliveredFuel.ToString("F1") + " / " + deliveredOxidizer.ToString("F1");
            }
        }
        private void LateUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || vessel == null || vessel.packed || (!Connected && !Carried)) { ClearLine(); return; }
            Transform end = null;
            Vector3 to = Vector3.zero;
            if (Connected)
            {
                var source = Source;
                if (source != null) { end = source.transform; to = source.Position; }
            }
            else
            {
                var eva = Kerbal(carrierName);
                if (eva != null) { end = eva.transform; to = end.position + end.up * .3f; }
            }
            if (end == null) { ClearLine(); return; }
            if (hose == null)
            {
                var line = new GameObject("Surface refuelling hose");
                line.transform.SetParent(part.transform, false);
                hose = line.AddComponent<LineRenderer>();
                if (hoseMaterial == null) hoseMaterial = new Material(Shader.Find("Sprites/Default"));
                hose.sharedMaterial = hoseMaterial;
                hose.useWorldSpace = true;
                hose.startWidth = hose.endWidth = .055f;
                hose.startColor = hose.endColor = new Color(.86f,.57f,.22f,1f);
                hose.positionCount = 13;
            }
            Vector3 from = Position;
            Vector3 down = (vessel.mainBody.transform.position - from).normalized;
            float sag = Mathf.Min(.45f, Vector3.Distance(from, to) * .06f);
            for (int i = 0; i < hose.positionCount; i++)
            {
                float t = (float)i / (hose.positionCount - 1);
                hose.SetPosition(i, Vector3.Lerp(from, to, t) + down * (4 * sag * t * (1 - t)));
            }
        }
        private void ClearLine()
        {
            if (hose == null) return;
            Destroy(hose.gameObject);
            hose = null;
        }
    }
}
