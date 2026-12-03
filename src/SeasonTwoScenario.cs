using System;
using System.Linq;

namespace FAMSeasons
{
    internal sealed partial class ScenarioPlan
    {
        private bool apolloSafe, soyuzSafe;
        private const string ApolloReturn = "Deorbit Apollo. Separate the docking adapter and service module so only the command " +
            "capsule returns. Use the final parachute stage when safe and land or splash down with the original Apollo crew.";
        private const string SoyuzReturn = "Fold both solar arrays and deorbit Soyuz. Separate the orbital compartment and service " +
            "section. Use the final parachute stage when safe and touch down with both original cosmonauts.";
        internal readonly SeaDragonEscort Escort = new SeaDragonEscort();
        internal bool NeedsFreighter;
        private readonly ExpansionProgress construction = new ExpansionProgress();
        private readonly YardProgress yard = new YardProgress();

        private static bool EscortMeeting(ScenarioFrame frame, string[] crew, bool lunar)
        {
            var plane = frame["pathfinder"];
            var tank = frame["upper"];
            if (plane == null || tank == null || !HasCrew(plane,crew) || !Joined(tank,frame["annex"]) ||
                Joined(plane,tank) || frame["annex"].Crew.Length != 0) return false;
            var a = plane.Vessel;
            var b = tank.Vessel;
            int body = lunar ? Mun : Kerbin;
            return a.Body == body && b.Body == body && a.Orbiting && b.Orbiting &&
                SeaDragonEscort.OrbitBounds(lunar,a.Periapsis,a.Apoapsis,a.Atmosphere) &&
                SeaDragonEscort.OrbitBounds(lunar,b.Periapsis,b.Apoapsis,b.Atmosphere) &&
                (a.Position - b.Position).magnitude <= (lunar ? SeaDragonEscort.MunRange : SeaDragonEscort.KerbinRange) &&
                (a.OrbitalVelocity - b.OrbitalVelocity).magnitude <= (lunar ? SeaDragonEscort.MunClosing : SeaDragonEscort.KerbinClosing);
        }

        private static bool ParkingOrbit(ScenarioPart part) => part?.Vessel.Body == Kerbin &&
            part.Vessel.Orbiting && part.Vessel.Periapsis >= part.Vessel.Atmosphere;

        private static bool ParkedAt(ScenarioPart vehicle, ScenarioPart destination) =>
            IsOnGround(vehicle, Mun) && IsOnGround(destination, Mun) &&
            Distance(vehicle.Vessel, destination.Vessel.Latitude, destination.Vessel.Longitude) <= ParkingRange;

        private static bool FlyingFrame(ScenarioPart part, Guid activeVessel) =>
            part?.Vessel.Id == activeVessel && part.Vessel.Flying;

        private static (string Role, string Title, string Hint, YardControl Control) ClearYardFrame(
            string role, string name, string direction) =>
            (role, "Park the empty " + name + " frame",
                "Arm the Sparks at zero throttle (X). Turn on SAS and tap Left Shift to lift straight up until the frame clears the load. " +
                "Tilt gently toward " + direction + ". Park clear of the cargo and the jib’s approach, then cut throttle with X.", YardControl.ArmFrame);

        private static string YardCargoName(string role) => role == "junction" ? "control room" : role == "crown" ? "solar crown" : role;

        private static (string Role, string Title, string Hint, YardControl Control) YardRiggingInstruction(
            ScenarioFrame frame, ExpansionSite site, Guid activeVessel)
        {
            var tractorFrame = frame["transporterLander"];
            var jibFrame = frame["hoistLander"];
            const string parking = "clear ground northwest of the load";

            // Clearance can register during flight. Keep the active pilot on the parking cue through touchdown.
            if (FlyingFrame(tractorFrame, activeVessel) && !Joined(tractorFrame, frame["transporter"]))
                return ClearYardFrame("transporterLander", "tractor", parking);
            if (FlyingFrame(jibFrame, activeVessel) && !Joined(jibFrame, frame["hoist"]))
                return ClearYardFrame("hoistLander", "jib", parking);
            if (Joined(tractorFrame, frame["transporter"]))
                return ("transporter", "Set the tractor on its wheels",
                    "Cut throttle with X and leave Brakes on. Select Unlock tractor table, then Lower onto wheels. " +
                    "When all six wheels touch down, select Release tractor.", YardControl.LowerTractor);
            if (tractorFrame != null && !site.RoverReleased)
                return ClearYardFrame("transporterLander", "tractor", parking);
            if (Joined(jibFrame, frame["hoist"]))
                return ("hoist", "Release the lifting jib",
                    "Cut throttle with X and keep Brakes on. Select Release freight. Let all four wheels settle before switching to the empty frame.",
                    YardControl.ReleaseFreight);
            if (jibFrame != null && !site.HoistReleased)
                return ClearYardFrame("hoistLander", "jib", parking);
            return ("transporter", "Dock the tractor to the jib",
                "Retract the lift table before driving in. Open Assembly computer on the tractor, choose Use tractor control and release its brakes. " +
                "Approach from the north, facing south. Centre the tractor in the lane before driving under the hitch. " +
                "Stop directly below the port and use Lift table to raise it until Docked. " +
                "The shipping lock releases when the tractor docks.",
                YardControl.Hitch);
        }

        private static (string Role, string Title, string Hint, YardControl Control)? YardCargoInstruction(
            ScenarioFrame frame, string role, YardLoad cargo, Guid activeVessel)
        {
            var load = frame[role];
            string frameRole = role + "Lander";
            var lander = frame[frameRole];
            if (lander == null) return null;
            string name = YardCargoName(role);
            if (Joined(load, lander))
            {
                if (role == "junction" && load.Crew.Length > 0)
                    return (role, "Move the duty pilot to Jamestown",
                        "Click EVA on the pilot’s portrait, climb down the southwest ladder and board historic Jamestown. " +
                        "The room must be empty for the lift. Then switch back to the control room to release it.",
                        YardControl.None);
                return (role, "Release the " + name,
                    "Cut throttle with X and select Release freight. When the load is resting on its feet, switch to the empty frame.",
                    YardControl.ReleaseFreight);
            }
            bool flying = FlyingFrame(lander, activeVessel);
            if (!cargo.Released || flying)
                return ClearYardFrame(frameRole, name, "open ground away from the work lanes");
            return null;
        }

        private static (string Role, string Title, string Hint, YardControl Control) YardPickupInstruction(string role, bool gripped)
        {
            string name = YardCargoName(role);
            if (!gripped)
                return ("transporter", "Pick up the " + name,
                    "Drive the jib’s small port over the roof pickup ring. Brake with the two ports centred. " +
                    "Open Assembly computer on the tractor and lower the Jib hook until the small ports show Docked.", YardControl.None);
            return ("transporter", "Carry the " + name,
                "Open Assembly computer on the tractor. Extend the counterweight for heavy cargo and raise the hook until the feet clear the ground. " +
                "Adjust the table until the tractor wheels are down. Use tractor control, release the parking brake and drive until Transport logged.", YardControl.None);
        }

        private void AddSeasonTwo(ConfigNode node)
        {
            switch (Mission)
            {
                case "sea-dragon":
                    Add("annex", "Launch Sea Dragon from the ocean", "Set full throttle and stage the sea-level engine. " +
                        "Climb east, then stage the empty ocean booster and establish a Kerbin parking orbit.",
                        f => ParkingOrbit(f["annex"]) && Joined(f["annex"], f["upper"]) && !Joined(f["annex"], f["booster"]));
                    Add("annex", "Capture into polar Mun orbit", "Keep the upper stage with the annex for the transfer. " +
                        "Target a polar arrival that passes over Jamestown and capture above the terrain.",
                        f => InMunOrbit(f["annex"]) && Joined(f["annex"], f["upper"]));
                    Add("annex", "Set the annex down beside Jamestown", "Stage the fairing and payload release, then arm the " +
                        "landing deck. Open the Mun Landing Radar, target Jamestown and land within 200 m.",
                        f => ParkedAt(f["annex"], f["habitat"]) && !Joined(f["annex"], f["upper"]));
                    Add("annex", "Commission the annex", "Cut throttle and let the annex settle on its feet. Keep the annex " +
                        "empty and upright, with its breaker closed and at least 1 ElectricCharge, for 30 continuous seconds.",
                        f => {
                            var annex = f["annex"];
                            if (!ParkedAt(annex,f["habitat"]) || !annex.Upright || annex.Tripped ||
                                annex.ElectricCharge < 1 || annex.Vessel.SurfaceSpeed > .6)
                            { steadySince = -1; return false; }
                            if (steadySince < 0 || f.UniversalTime < steadySince) steadySince = f.UniversalTime;
                            return f.UniversalTime - steadySince >= 30;
                        });
                    break;
                case "pathfinder":
                    var pilots = Crew("pathfinder");
                    Add("pathfinder", "Take the carrier airborne", "Release brakes, stage the four carrier turbofans and accelerate " +
                        "along the runway. Climb with Pathfinder still on the pylon.",
                        f => Joined(f["carrier"],f["pathfinder"]) && f["pathfinder"].Vessel.Flying &&
                            f["pathfinder"].Vessel.Altitude > 150 && HasCrew(f["pathfinder"],pilots));
                    Add("pathfinder", "Idle the carrier before releasing Pathfinder", "Above 4 km, level the wings. Cut carrier throttle (default X) " +
                        "and let the turbofans spool down. Stage once (default Space) to release the cradle. Keep Pathfinder's engines off until the gap is widening and the tail is clear.",
                        f => f["pathfinder"]?.Vessel.Flying == true && !Joined(f["carrier"],f["pathfinder"]));
                    Add("pathfinder", "Complete orbital insertion", "When Pathfinder is clear, stage again (default Space) for the shoulder jets and throttle up. " +
                        "Switch to the orbital NERVA with action group 2. Raise apoapsis above 70 km and circularize. " +
                        "Target Sea Dragon 17 in its 100 km equatorial parking orbit.", f => ParkingOrbit(f["pathfinder"]) && HasCrew(f["pathfinder"],pilots));
                    Add("pathfinder", "Rendezvous with Sea Dragon 17", "Target the uncrewed resupply flight. Use a phasing orbit, " +
                        "then match velocity within 2 km at 10 m/s relative speed or less.", f => EscortMeeting(f,pilots,false));
                    Add("pathfinder", "Escort Sea Dragon 17 into Mun orbit", "Fly Pathfinder's Mun transfer and capture. The resupply stage follows " +
                        "on its own engine. Bring both ships within 5 km and 25 m/s in a Mun orbit between 12 and 250 km.", f => EscortMeeting(f,pilots,true));
                    Add("pathfinder", "Return the escort crew to the runway", "Leave Sea Dragon 17 in Mun orbit. Return to Kerbin and enter from west of KSC. " +
                        "Select the shoulder jets in the lower atmosphere. Action group 2 changes modes. Extend gear, flare and brake to a stop on the runway.",
                        f => f["pathfinder"]?.Vessel.Runway == true && f["pathfinder"].Vessel.SurfaceSpeed < 2 && HasCrew(f["pathfinder"],pilots));
                    break;
                case "apollo-soyuz":
                    bool.TryParse(node.GetValue("apolloSafe"),out apolloSafe);
                    bool.TryParse(node.GetValue("soyuzSafe"),out soyuzSafe);
                    var apollo = Crew("orbiter");
                    var soyuz = Crew("soyuz");
                    Add("adapter", "Dock Apollo and Soyuz", "Choose Control From Here on your port and Set as Target on the other ship’s port. Align the two " +
                        "docking faces and close below 0.5 m/s.", f => ParkingOrbit(f["orbiter"]) &&
                            Joined(f["orbiter"],f["adapter"]) && Joined(f["adapter"],f["visitor"]) && Joined(f["visitor"],f["soyuz"]));
                    Add("visitor", "Make the crew visit", $"Transfer {apollo[0]} from Apollo into the Soyuz orbital compartment.",
                        f => Joined(f["adapter"],f["visitor"]) && HasCrew(f["visitor"],new[]{apollo[0]}));
                    Add("orbiter", "Return the visitor and undock", "Return the visitor to the Apollo command module. " +
                        "Undock the adapter from the orbital compartment before either ship leaves orbit.",
                        f => ParkingOrbit(f["orbiter"]) && ParkingOrbit(f["soyuz"]) && !Joined(f["orbiter"],f["soyuz"]) &&
                            HasCrew(f["orbiter"],apollo) && HasCrew(f["soyuz"],soyuz));
                    Add("orbiter", "Bring both crews home", ApolloReturn,
                        f => {
                            apolloSafe |= Home(f["orbiter"],apollo) && !Joined(f["orbiter"],f["service"]);
                            soyuzSafe |= Home(f["soyuz"],soyuz) && !Joined(f["soyuz"],f["soyuzService"]);
                            return apolloSafe && soyuzSafe;
                        });
                    break;
                case "jamestown-rescue":
                    var rescue = Crew("ferry");
                    Add("ferry","Land the repair crew beside the annex","Use the Mun Landing Radar to select the annex. " +
                        "Set the LSAM down within 200 m with both crewmembers.",
                        f => ParkedAt(f["ferry"],f["annex"]) && HasCrew(f["ferry"],rescue));
                    Add("annex","Reset the exterior breaker","Choose Extend Ladder on the LSAM cabin, then send one Kerbal on EVA. " +
                        "Walk to the yellow panel beside the annex hatch, right-click the annex and choose Reset annex breaker.",
                        f => f["annex"]?.Repaired == true && !f["annex"].Tripped);
                    Add("annex","Shelter both crewmembers","Extend the annex ladder and approach between the legs beneath the hatch. " +
                        "Board at the hatch with both original LSAM crewmembers.",
                        f => IsOnGround(f["annex"],Mun) && f["annex"].Repaired && !f["annex"].Tripped && HasCrew(f["annex"],rescue));
                    break;
                case "jamestown-expansion":
                    if (SeparateFreight)
                    {
                        var steps=node.GetNodes("YARD_STEP");
                        if(!steps.Select(step=>step.GetValue("phase")).SequenceEqual(YardProgress.Phases))
                            throw new System.IO.InvalidDataException("Missing individual freight steps in Jamestown mission");
                        foreach(var step in steps)
                        {
                            string phase=step.GetValue("phase");
                            string hint = step.GetValue("hint") ?? "";
                            // Resumed checklists can still contain the original fixed passage orientation.
                            if (phase == "InstallPassage") hint = hint.Replace("its west pressure port", "either pressure port");
                            if (phase == "InstallJunction") hint = hint.Replace("the straight passage’s east end", "the straight passage’s free end");
                            Add(step.GetValue("role"),step.GetValue("title"),hint,f=>yard.Check(phase,f.Construction));
                        }
                        break;
                    }
                    Add("hall","Land the power hall beside Jamestown",
                        "The cargo flight is approaching in low polar Mun orbit. Target Jamestown with the landing radar and choose a clear parking site. Brake with the transfer stage, release the wide shroud and land on four Sparks within 250 m, clear of the annex and the works’ docking lane.",
                        f=>f.Construction?.Delivered==true);
                    Add("junction","Dock the mobile works to the historic habitat",
                        "On Jamestown’s original frame choose ‘Lower to boarding height’ (1.85 m). Release the works’ brakes. Face the long passage toward a free east or west Clamp-O-Tron and close at about 0.4 m/s. When both ports read Docked, press 8 to release the wheel bogies.",
                        f=>f.Construction?.WorksBerth==true);
                    Add("transporter","Pick up and carry the landed power hall",
                        "Drive the six-wheel transporter beneath the hall. Raise its lift to dock with the frame’s downward port, raise it to carry height and drive at least 3 m.",
                        f=>construction.Carried);
                    Add("hall","Dock the hall to the outward collar",
                        "Align the hall’s west Clamp-O-Tron with the short outward collar. Lower the lift for alignment and let the two stock ports capture. Keep the works connected to the historic habitat.",
                        f=>f.Construction?.WorksBerth==true && f.Construction.HallBerth);
                    Add("lab","Staff and commission the extension",
                        "If the works’ wheel bogies are still attached, press 8 on the joined base. Lower and undock the transporter, then park it at least 6 m from the hall. Staff the hall and lab with one Kerbal each. Keep both berths joined, the base stationary, one crown panel working and at least 5 EC.",
                        f=>construction.Commissioned(f.Construction));
                    break;
            }
        }

        private static bool Home(ScenarioPart craft, string[] crew) => craft?.Vessel.Body == Kerbin &&
            (craft.Vessel.Landed || craft.Vessel.Splashed) && craft.Vessel.SurfaceSpeed < 2 && HasCrew(craft,crew);
    }
}
