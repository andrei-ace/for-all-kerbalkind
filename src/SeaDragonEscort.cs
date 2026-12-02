using System;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace FAMSeasons
{
    // Mission control flies only the separately identified, uncrewed resupply stage.
    // Both ships always retain their own conic, velocity and physical resource inventory.
    public sealed class SeaDragonEscort
    {
        public const string Freight = "Sea Dragon 17";
        public const double KerbinRange = 2000, KerbinClosing = 10, MunRange = 5000, MunClosing = 25;
        public const double MinimumMunPeriapsis = 12000, MaximumMunApoapsis = 250000;
        public bool Engaged { get; private set; }
        public bool Arrived { get; private set; }
        public double ExpendedDeltaV { get; private set; }
        private double offset, lastTime = -1;
        private double nextPatchRefresh;

        internal static bool OrbitBounds(bool lunar, double periapsis, double apoapsis, double atmosphere) =>
            lunar ? periapsis >= MinimumMunPeriapsis && apoapsis <= MaximumMunApoapsis && apoapsis >= periapsis :
                periapsis >= atmosphere;

        public static bool InRange(Vessel leader, Vessel freight, bool lunar)
        {
            if (leader?.orbit == null || freight?.orbit == null || freight == leader || leader.mainBody != freight.mainBody ||
                leader.mainBody.name != (lunar ? "Mun" : "Kerbin") ||
                leader.situation != Vessel.Situations.ORBITING || freight.situation != Vessel.Situations.ORBITING) return false;
            double ut = Planetarium.GetUniversalTime();
            return OrbitBounds(lunar, leader.orbit.PeA, leader.orbit.ApA, leader.mainBody.atmosphereDepth) &&
                OrbitBounds(lunar, freight.orbit.PeA, freight.orbit.ApA, freight.mainBody.atmosphereDepth) &&
                (Position(leader,ut) - Position(freight,ut)).magnitude <= (lunar ? MunRange : KerbinRange) &&
                (Velocity(leader,ut) - Velocity(freight,ut)).magnitude <= (lunar ? MunClosing : KerbinClosing);
        }

        // All guidance vectors are vessel-centered, KSP orbital coordinates (Z up).
        private static Vector3d Position(Vessel v, double ut) => v.packed ? v.orbit.getRelativePositionAtUT(ut) :
            (v.GetWorldPos3D() - v.mainBody.position).xzy;
        private static Vector3d Velocity(Vessel v, double ut) => v.packed ? v.orbit.getOrbitalVelocityAtUT(ut) : v.obt_velocity.xzy;

        public bool Begin(Vessel leader, Vessel freight)
        {
            if (Engaged || !InRange(leader, freight, false)) return Engaged;
            lastTime = Planetarium.GetUniversalTime();
            // Stay on the nearest side of Pathfinder's trajectory during initial acquisition.
            // A time separation automatically scales the physical formation with orbital speed.
            offset = Vector3d.Dot(Position(freight,lastTime)-Position(leader,lastTime), Velocity(leader,lastTime)) >= 0 ? .55 : -.55;
            Engaged = true;
            Debug.Log("[FAMSeasons] Sea Dragon 17 acquired Pathfinder in Kerbin orbit.");
            return true;
        }

        public void Guide(Vessel leader, Vessel freight)
        {
            if (!Engaged || Arrived || leader?.orbit == null || freight?.orbit == null) return;
            double now = Planetarium.GetUniversalTime();
            double dt = lastTime < 0 ? 0 : now - lastTime;
            lastTime = now;
            if (dt < .001 || leader == freight || freight == FlightGlobals.ActiveVessel ||
                leader.mainBody != freight.mainBody || leader.LandedOrSplashed || freight.LandedOrSplashed ||
                freight.GetCrewCount() != 0 || !HighLogic.LoadedSceneIsFlight) return;
            var parts = CareerPart.On(freight).ToArray();
            var tank = parts.FirstOrDefault(p => p.Kind == "famSeaUpperTank");
            var motor = parts.FirstOrDefault(p => p.Kind == "famSeaUpperMotor");
            if (tank == null || motor == null) return;
            var engine = (motor.Live ?? motor.Saved.partInfo.partPrefab).FindModuleImplementing<ModuleEngines>();
            if (engine == null || (motor.Live != null ? !engine.EngineIgnited :
                !bool.TryParse(motor.SavedModule(engine.moduleName)?.GetValue("EngineIgnited"), out bool lit) || !lit)) return;
            if (!freight.packed && (engine.currentThrottle > .01f || freight.ctrlState.mainThrottle > .01f)) return;
            var orbit = leader.orbit;
            var desiredPosition = orbit.getRelativePositionAtUT(now + offset);
            var desiredVelocity = orbit.getOrbitalVelocityAtUT(now + offset);
            // Damped rendezvous feedback. At high rails warp give the conics time to coast
            // between corrections. Never set the freighter's position to the leader's position.
            double horizon = Math.Max(35, dt * 2.5);
            var closeVelocity = (desiredPosition - Position(freight,now)) / horizon;
            if (closeVelocity.sqrMagnitude > 35 * 35) closeVelocity = closeVelocity.normalized * 35;
            Vector3d correction = desiredVelocity + closeVelocity - Velocity(freight,now);
            double requested = correction.magnitude;
            if (requested < .012 || double.IsNaN(requested) || double.IsInfinity(requested)) return;
            var lf = Resource(tank,"LiquidFuel");
            var ox = Resource(tank,"Oxidizer");
            if (lf == null || ox == null) return;
            // Stock GetTotalMass includes the packed vessel's own current resources and module mass.
            double mass = freight.GetTotalMass();
            double available = Math.Min(lf.Amount / .45, ox.Amount / .55) * .005;
            double exhaust = engine.atmosphereCurve.Evaluate(0) * 9.80665;
            if (mass <= available || available <= 0 || exhaust <= 0) return;
            double dv = Math.Min(requested, Math.Min(engine.maxThrust * dt / mass,
                exhaust * Math.Log(mass / (mass - available))));
            if (dv <= 0) return;
            var impulse = correction * (dv / requested);
            if (freight.packed)
            {
                Vector3d position = Position(freight,now);
                freight.orbit.UpdateFromStateVectors(position, Velocity(freight,now) + impulse, freight.mainBody, now);
                freight.orbitDriver.updateFromParameters();
                if (now >= nextPatchRefresh)
                {
                    freight.patchedConicSolver?.UpdateFlightPlan();
                    nextPatchRefresh = now + 2;
                }
            }
            else freight.ChangeWorldVelocity(impulse.xzy);
            double units = mass * (1 - Math.Exp(-dv / exhaust)) / .005;
            lf.Debit(units * .45);
            ox.Debit(units * .55);
            ExpendedDeltaV += dv;
        }

        public bool Finish(Vessel leader, Vessel freight)
        {
            if (!Engaged || Arrived || !InRange(leader,freight,true)) return Arrived;
            Arrived = true;
            Debug.Log($"[FAMSeasons] Sea Dragon 17 delivered to Mun orbit after {ExpendedDeltaV:F1} m/s of powered flight.");
            return true;
        }

        private sealed class Reservoir
        {
            public double Amount;
            public Action<double> Debit;
        }
        private static Reservoir Resource(CareerPart tank, string name)
        {
            if (tank.Live != null)
            {
                var r = tank.Live.Resources.Get(name);
                return r == null || !r.flowState ? null : new Reservoir { Amount = r.amount, Debit = d => r.amount = Math.Max(0,r.amount-d) };
            }
            var s = tank.Saved.resources.FirstOrDefault(r => r.resourceName == name);
            return s == null || !s.flowState ? null : new Reservoir { Amount = s.amount, Debit = d => s.amount = Math.Max(0,s.amount-d) };
        }

        internal void Save(ConfigNode node)
        {
            node.SetValue("escortEngaged",Engaged,true);
            node.SetValue("escortArrived",Arrived,true);
            node.SetValue("escortOffset",offset.ToString("R",CultureInfo.InvariantCulture),true);
            node.SetValue("escortDeltaV",ExpendedDeltaV.ToString("R",CultureInfo.InvariantCulture),true);
        }
        internal void Load(ConfigNode node)
        {
            Engaged = bool.TryParse(node.GetValue("escortEngaged"),out bool engaged) && engaged;
            Arrived = bool.TryParse(node.GetValue("escortArrived"),out bool arrived) && arrived;
            double.TryParse(node.GetValue("escortOffset"),NumberStyles.Float,CultureInfo.InvariantCulture,out offset);
            if (double.TryParse(node.GetValue("escortDeltaV"),NumberStyles.Float,CultureInfo.InvariantCulture,out double spent))
                ExpendedDeltaV = spent;
            lastTime = -1;
            nextPatchRefresh = 0;
        }

        // Only the in-progress Pathfinder scenario invokes this backfill. Its stable part
        // identities are exactly those in the shipped scenario. Fresh starts carry this vessel.
        internal static ConfigNode LegacyTemplate()
        {
            var folder = Path.Combine(KSPUtil.ApplicationRootPath,"saves","scenarios");
            var file = Path.Combine(folder,"FAM S2.3 Pathfinder.sfs");
            if (!File.Exists(file)) file = Path.Combine(folder,"FAM S2.2 Pathfinder.sfs");
            var game = ConfigNode.Load(file)?.GetNode("GAME");
            return game?.GetNode("FLIGHTSTATE")?.GetNodes("VESSEL").SingleOrDefault(n => n.GetValue("name") == Freight);
        }
    }
}
