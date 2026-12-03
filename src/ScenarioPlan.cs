using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace FAMSeasons
{
    internal sealed class ScenarioVessel
    {
        public Guid Id;
        public int Body;
        public bool Landed, Splashed, Orbiting, Flying, Runway, Loaded;
        public double Altitude, Periapsis, Apoapsis, Atmosphere, Radius, Latitude, Longitude, SurfaceSpeed;
        public double LiquidFuel, Oxidizer;
        public Vector3d Position, OrbitalVelocity;
    }

    internal sealed class ScenarioPart
    {
        public ScenarioVessel Vessel;
        public string[] Crew = Array.Empty<string>();
        public double LiquidFuel, Oxidizer, ElectricCharge;
        public bool Upright, Core, Tripped, Repaired;
    }

    internal sealed class ScenarioAsset
    {
        public string Role;
        public uint PartId;
        public string[] Crew;
    }

    internal sealed class ScenarioStep
    {
        public readonly string VesselRole, Title, Hint;
        public readonly Func<ScenarioFrame, bool> Check;
        public readonly Func<ScenarioFrame, string> Status;

        public ScenarioStep(string vesselRole, string title, string hint, Func<ScenarioFrame, bool> check,
            Func<ScenarioFrame, string> status = null)
        {
            VesselRole = vesselRole;
            Title = title;
            Hint = hint;
            Check = check;
            Status = status;
        }
    }

    internal enum YardControl { None, LowerTractor, ReleaseFreight, ArmFrame, Hitch }

    internal sealed class ScenarioFrame
    {
        public double UniversalTime;
        public ExpansionSite Construction;
        public readonly Dictionary<string, ScenarioPart> Parts = new Dictionary<string, ScenarioPart>();

        public ScenarioPart this[string role]
        {
            get
            {
                Parts.TryGetValue(role, out var part);
                return part;
            }
        }
    }

    internal sealed partial class ScenarioPlan
    {
        private const int Kerbin = 1, Mun = 2;
        private const double SiteRange = 1200, ParkingRange = 200;

        public readonly string Mission;
        public readonly string Focus, Milestone;
        public readonly bool FromPad;
        public readonly ScenarioAsset[] Assets;
        public readonly List<ScenarioStep> Steps = new List<ScenarioStep>();
        public int Completed { get; private set; }
        public bool Finished => Completed == Steps.Count;
        public ScenarioStep CurrentStep => Finished ? null : Steps[Completed];
        public bool ReturnsToKerbin { get; private set; }
        internal readonly bool SeparateFreight;
        private readonly double latitude, longitude;
        internal double SiteLatitude => latitude;
        internal double SiteLongitude => longitude;
        private double steadySince;

        public ScenarioPlan(ConfigNode node)
        {
            Mission = node.GetValue("mission");
            SeparateFreight = Mission=="jamestown-expansion" && node.GetValue("yardLayout")=="individual";
            Focus = node.GetValue("focus") ?? "";
            Milestone = node.GetValue("milestone") ?? "";
            FromPad = node.GetValue("fromPad") == "True";
            latitude = double.Parse(node.GetValue("siteLatitude"), CultureInfo.InvariantCulture);
            longitude = double.Parse(node.GetValue("siteLongitude"), CultureInfo.InvariantCulture);
            Assets = node.GetNodes("ASSET").Select(asset => new ScenarioAsset {
                Role = asset.GetValue("role"),
                PartId = uint.Parse(asset.GetValue("partId"), CultureInfo.InvariantCulture),
                Crew = asset.GetValues("crew")
            }).ToArray();
            if (Assets.Select(asset => asset.PartId).Distinct().Count() != Assets.Length ||
                Assets.Select(asset => asset.Role).Distinct().Count() != Assets.Length)
                throw new InvalidDataException("Duplicate spacecraft in scenario " + Mission);
            switch (Mission)
            {
                case "red-mun":
                case "apollo-11":
                case "into-the-crater":
                    AddLunarFlight(Mission == "into-the-crater");
                    break;
                case "reentry":
                    AddReentry(Crew("orbiter"), false);
                    break;
                case "jamestown":
                    AddJamestown();
                    break;
                case "first-crew":
                    AddFirstCrew();
                    break;
                case "apollo-24":
                    AddRescue();
                    break;
                case "sea-dragon":
                case "pathfinder":
                case "apollo-soyuz":
                case "jamestown-rescue":
                case "jamestown-expansion":
                    AddSeasonTwo(node);
                    break;
                default:
                    throw new InvalidDataException("Unknown scenario mission " + Mission);
            }
            if (int.TryParse(node.GetValue("completed"), out var completed))
                Completed = Math.Max(0, Math.Min(completed, Steps.Count));
            if (Mission == "pathfinder")
            {
                Escort.Load(node);
                bool.TryParse(node.GetValue("needsFreighter"),out NeedsFreighter);
            }
            if (SeparateFreight) yard.Load(node);
            else if (Mission=="jamestown-expansion") construction.Load(node);
            if (!double.TryParse(node.GetValue("steadySince"), NumberStyles.Float, CultureInfo.InvariantCulture,
                out steadySince))
                steadySince = -1;
        }

        public void Save(ConfigNode node)
        {
            node.SetValue("mission", Mission, true);
            node.SetValue("focus", Focus, true);
            node.SetValue("milestone", Milestone, true);
            node.SetValue("fromPad", FromPad ? "True" : "False", true);
            node.SetValue("siteLatitude", latitude.ToString("R", CultureInfo.InvariantCulture), true);
            node.SetValue("siteLongitude", longitude.ToString("R", CultureInfo.InvariantCulture), true);
            node.SetValue("completed", Completed, true);
            node.SetValue("steadySince", steadySince.ToString("R", CultureInfo.InvariantCulture), true);
            if (Mission == "apollo-soyuz")
            {
                node.SetValue("apolloSafe", apolloSafe.ToString(), true);
                node.SetValue("soyuzSafe", soyuzSafe.ToString(), true);
            }
            if (SeparateFreight)
            {
                node.SetValue("yardLayout","individual",true);
                node.RemoveNodes("YARD_STEP");
                for(int i=0;i<Steps.Count;i++)
                {
                    var step=node.AddNode("YARD_STEP");
                    step.AddValue("phase",YardProgress.Phases[i]);
                    step.AddValue("role",Steps[i].VesselRole);
                    step.AddValue("title",Steps[i].Title);
                    step.AddValue("hint",Steps[i].Hint);
                }
                yard.Save(node);
            }
            else if (Mission=="jamestown-expansion")
            {
                node.RemoveNodes("CONSTRUCTION");
                construction.Save(node);
            }
            if (Mission == "pathfinder")
            {
                Escort.Save(node);
                node.SetValue("needsFreighter",NeedsFreighter,true);
            }
            node.RemoveNodes("ASSET");
            foreach (var asset in Assets)
            {
                var saved = node.AddNode("ASSET");
                saved.AddValue("role", asset.Role);
                saved.AddValue("partId", asset.PartId);
                foreach (var name in asset.Crew)
                    saved.AddValue("crew", name);
            }
        }

        public void Advance(ScenarioFrame frame)
        {
            if (SeparateFreight) yard.Observe(frame.Construction);
            else if (Mission=="jamestown-expansion") construction.Observe(frame.Construction);
            while (!Finished && Steps[Completed].Check(frame))
                Completed++;
        }

        public string Status(ScenarioFrame frame)
        {
            if (frame == null || Finished)
                return "";
            if (CurrentStep.Status != null)
                return CurrentStep.Status(frame);
            var habitat = frame["habitat"];
            var ferry = frame["ferry"];
            if (Mission=="jamestown-expansion" && frame.Construction is ExpansionSite site)
            {
                if (SeparateFreight) return yard.Status(YardProgress.Phases[Completed],site);
                if (Completed==0 && !double.IsInfinity(site.BayRange)) return $"Historic outpost   {site.BayRange:0} m";
                if (Completed==2 && site.CargoCaptured) return site.CargoRaised ? "Frame captured and raised. Drive at least 3 m." : "Frame captured. Raise the lift to carry height.";
                if (Completed==4) return construction.CommissioningStatus(site);
            }
            if (Mission == "jamestown" && habitat?.Vessel.Body == Mun)
            {
                if (Completed == 0)
                    return $"Survey site range {Distance(habitat.Vessel, latitude, longitude):N0} m";
                if (!IsOnGround(habitat, Mun) || habitat.Vessel.SurfaceSpeed >= 0.5)
                    return "Cut throttle and let all four feet settle.";
                if (!AtSurveySite(habitat)) return "Bring the habitat inside the Shackleton survey area.";
                if (!habitat.Upright) return "Level the habitat to start the stability hold.";
                if (habitat.Crew.Length > 0) return "Keep the habitat empty until the landing checks off.";
                if (habitat.ElectricCharge < 100) return $"Restore power   Charge {habitat.ElectricCharge:0}/100";
                double held = steadySince < 0 ? 0 : frame.UniversalTime - steadySince;
                return $"Steady {held:0}/30 s   Charge {habitat.ElectricCharge:0}/100";
            }
            if (Mission == "first-crew" && IsOnGround(ferry, Mun) && IsOnGround(habitat, Mun))
                return $"Range {Distance(ferry.Vessel, habitat.Vessel.Latitude, habitat.Vessel.Longitude):0} m   " +
                    $"LF {ferry.Vessel.LiquidFuel:0.0}/180   Ox {ferry.Vessel.Oxidizer:0.0}/220";
            if (Mission == "apollo-24" && Completed == 2 && frame["service"] is ScenarioPart service)
                return $"Osprey tanks   LF {service.LiquidFuel:0.0}/18   Ox {service.Oxidizer:0.0}/22";
            if (Mission == "pathfinder" && (Completed == 3 || Completed == 4) &&
                frame["pathfinder"] is ScenarioPart plane && frame["upper"] is ScenarioPart freight &&
                plane.Vessel.Body == freight.Vessel.Body)
                return $"Sea Dragon 17   {(plane.Vessel.Position - freight.Vessel.Position).magnitude / 1000:0.0} km   " +
                    $"{(plane.Vessel.OrbitalVelocity - freight.Vessel.OrbitalVelocity).magnitude:0.0} m/s relative";
            return "";
        }

        internal (string Role, string Title, string Hint, YardControl Control) FlightInstruction(ScenarioFrame frame, Guid activeVessel)
        {
            var step = CurrentStep;
            if (Mission == "apollo-soyuz" && Completed == Steps.Count - 1)
            {
                bool returnSoyuz = apolloSafe || (!soyuzSafe && frame?["soyuz"]?.Vessel.Id == activeVessel);
                return returnSoyuz ? ("soyuz", "Return the Soyuz crew", SoyuzReturn, YardControl.None) :
                    ("orbiter", "Return the Apollo crew", ApolloReturn, YardControl.None);
            }
            if (!SeparateFreight) return (step.VesselRole, step.Title, step.Hint, YardControl.None);
            var site = frame?.Construction;
            if (Completed == 1)
                return site == null ? (step.VesselRole, step.Title, "Locating the tractor and lifting jib.", YardControl.None) :
                    YardRiggingInstruction(frame, site, activeVessel);
            int index = Completed - 2;
            if (site != null && index >= 0 && index < YardProgress.Roles.Length)
            {
                string role = YardProgress.Roles[index];
                if (role != "hall" && site.Loads.TryGetValue(role, out var cargo))
                {
                    var unloading = YardCargoInstruction(frame, role, cargo, activeVessel);
                    if (unloading.HasValue) return unloading.Value;
                    if (!yard.Carried.Contains(role)) return YardPickupInstruction(role, cargo.Gripped);
                    if (role == "junction")
                        return ("transporter", "Dock the control room to the passage",
                            "Match the room’s west port to the passage’s open end. Brake with a small gap between the level port faces. " +
                            "Set the room on its feet. Choose Undock on the small hook and raise it clear. Wait for the large ports to show Docked.",
                            YardControl.None);
                }
            }
            return (step.VesselRole, step.Title, step.Hint, YardControl.None);
        }

        private string[] Crew(string role) => Assets.Single(asset => asset.Role == role).Crew;

        private void Add(string vesselRole, string title, string hint, Func<ScenarioFrame, bool> check,
            Func<ScenarioFrame, string> status = null)
        {
            Steps.Add(new ScenarioStep(vesselRole, title, hint, check, status));
        }

        private void AddLunarFlight(bool survey)
        {
            var landerCrew = Crew("lander");
            var orbitCrew = Crew("orbiter");
            var returnCrew = landerCrew.Concat(orbitCrew).ToArray();
            string command = survey ? "Endeavour" : Mission == "red-mun" ? "the LOK" : "Columbia";
            string lander = survey ? "Falcon" : Mission == "red-mun" ? "the LK" : "Eagle";
            string landingCrew = string.Join(" and ", landerCrew);
            if (FromPad)
            {
                string firstStage = Mission == "red-mun" ? "Block A" : "the S-IC";
                string transfer = Mission == "red-mun" ? "Block G" : "the S-IVB";
                Add("orbiter", "Launch into Kerbin orbit",
                    $"Raise throttle and stage {firstStage}. Turn east during ascent and stage as each booster burns out. " +
                    $"Keep the crew aboard {command} and raise periapsis above the atmosphere.",
                    f => HasCrew(f["orbiter"], returnCrew) &&
                        (InMunOrbit(f["orbiter"]) || (f["orbiter"].Vessel.Body == Kerbin &&
                            f["orbiter"].Vessel.Orbiting &&
                            f["orbiter"].Vessel.Periapsis >= f["orbiter"].Vessel.Atmosphere)));
                Add("orbiter", $"Separate and crew {lander} in Mun orbit",
                    $"Use {transfer} for the Mun transfer and capture. Cut throttle and stage to release both spacecraft. " +
                    $"Move {landingCrew} into {lander} by docking or EVA. Leave {string.Join(" and ", orbitCrew)} aboard " +
                    $"{command} and leave the spacecraft separate in orbit.",
                    f => InMunOrbit(f["orbiter"]) && InMunOrbit(f["lander"]) &&
                        !Joined(f["orbiter"], f["lander"]) && HasCrew(f["orbiter"], orbitCrew) &&
                        HasCrew(f["lander"], landerCrew),
                    f => RendezvousReading(f["orbiter"], f["lander"]));
            }
            if (survey)
                Add("lander", "Drill a polar core",
                    "Right-click the Shackleton Polar Core Sampler on the side of Falcon's landing deck. " +
                    "Choose Drill a regolith core, then Keep Experiment in the results window.",
                    f => IsOnGround(f["lander"], Mun) && AtSurveySite(f["lander"]) && f["corer"]?.Core == true);
            else
                Add("lander", $"Land {lander} on the Mun",
                    $"Touch down with {landingCrew} aboard {lander}. Leave {command} in Mun orbit. " +
                    "Wait for the touchdown check before releasing the landing platform.",
                    f => IsOnGround(f["lander"], Mun) && HasCrew(f["lander"], landerCrew) &&
                        InMunOrbit(f["orbiter"]) && !Joined(f["lander"], f["orbiter"]) &&
                        HasCrew(f["orbiter"], orbitCrew));
            Add("lander", "Return the ascent cabin to Mun orbit",
                survey ? "Send one Kerbal on EVA. Right-click the sampler, choose Take the core, then board Falcon " +
                    "with the sample before cutting throttle and staging away the deck. Throttle up once clear and circularize." :
                    $"Cut throttle and stage away {lander}'s landing platform. Wait until it clears the engine, " +
                    "then throttle up, climb and circularize in Mun orbit.",
                f => InMunOrbit(f["lander"]) && HasCrew(f["lander"], landerCrew) && !Joined(f["lander"], f["descent"]));
            Add("lander", $"Rendezvous with {command}",
                $"Target {command} in map view and match its orbit. Switch the navball to Target and brake your " +
                "relative speed. Approach the nose port for docking or stop nearby for EVA.",
                f => InMunOrbit(f["lander"]) && InMunOrbit(f["orbiter"]) &&
                    (CloseInOrbit(f["lander"], f["orbiter"]) || HasCrew(f["orbiter"], returnCrew)),
                f => RendezvousReading(f["lander"], f["orbiter"]));
            Add("orbiter", survey ? "Move the crew and core into Endeavour" : $"Bring the landing crew into {command}",
                survey ? "Move both Falcon crew into Endeavour. Have the Kerbal carrying the core use Store samples on " +
                    "Endeavour's command module while on EVA. Confirm it under Review samples." :
                    $"Bring {landingCrew} aboard {command}. Use Transfer Crew while docked, or fly from {lander} on " +
                    $"EVA and press B at {command}'s hatch. This checks off with everyone in the return cabin.",
                f => InMunOrbit(f["orbiter"]) && CabinReady(f["orbiter"], returnCrew, survey),
                f => RendezvousReading(f["lander"], f["orbiter"]));
            Add("orbiter", $"Leave {lander} in Mun orbit",
                $"Use Undock at the port if the cabins are joined. In {command}, keep the service section for the Kerbin return burn.",
                f => InMunOrbit(f["orbiter"]) && !Joined(f["orbiter"], f["lander"]) &&
                    CabinReady(f["orbiter"], returnCrew, survey));
            AddReentry(returnCrew, survey);
        }

        private void AddReentry(string[] crew, bool survey)
        {
            ReturnsToKerbin = true;
            Add("orbiter", "Set up the Kerbin entry approach",
                "Use the service engine to leave the Mun. In Kerbin's sphere of influence, aim for a 36 km periapsis " +
                "and save while the capsule is still above the atmosphere.",
                f => OutsideKerbinAtmosphere(f["orbiter"]) && f["orbiter"].Vessel.Periapsis >= 0 &&
                    f["orbiter"].Vessel.Periapsis < f["orbiter"].Vessel.Atmosphere);
            Add("orbiter", "Separate the service section before entry",
                "Above 70 km, cut throttle and stage the ring below the cabin. Switch the navball to Surface and point retrograde.",
                f => OutsideKerbinAtmosphere(f["orbiter"]) && !Joined(f["orbiter"], f["service"]) &&
                    !Joined(f["orbiter"], f["lander"]) && CabinReady(f["orbiter"], crew, survey));
            Add("orbiter", survey ? "Touch down with the crew and core" : "Bring the crew safely home",
                "Hold the heat shield into the airflow. Stage both chutes when their indicators show safe deployment. " +
                (survey ? "After touchdown, use the checklist to switch to Jamestown." :
                    "After landing or splashdown, choose Recover Vessel."),
                f => f["orbiter"]?.Vessel.Body == Kerbin && (f["orbiter"].Vessel.Landed || f["orbiter"].Vessel.Splashed) &&
                    CabinReady(f["orbiter"], crew, survey) && !Joined(f["orbiter"], f["service"]));
        }

        private void AddJamestown()
        {
            Add("habitat", "Land at the Shackleton site",
                "Switch to the empty Jamestown habitat. Use its four landing engines to set the feet on level ground " +
                "within 1.2 km of the Shackleton survey marker (" +
                Math.Abs(latitude).ToString("0.####",CultureInfo.InvariantCulture)+"° "+(latitude<0?"S":"N")+", "+
                Math.Abs(longitude).ToString("0.####",CultureInfo.InvariantCulture)+"° "+(longitude<0?"W":"E")+"). Keep the side stairs attached " +
                "and leave space at both end ports.",
                f => IsOnGround(f["habitat"], Mun) && AtSurveySite(f["habitat"]) && f["habitat"].Crew.Length == 0);
            Add("habitat", "Hold the habitat upright and powered",
                "Cut throttle and leave the habitat empty. Keep it upright, powered and under 0.5 m/s for 30 seconds. " +
                "The hold restarts if the base tips or moves.",
                f =>
                {
                    var basePart = f["habitat"];
                    if (!IsOnGround(basePart, Mun) || !AtSurveySite(basePart) || !basePart.Upright ||
                        basePart.Crew.Length != 0 || basePart.ElectricCharge < 100 || basePart.Vessel.SurfaceSpeed >= 0.5)
                    {
                        steadySince = -1;
                        return false;
                    }
                    if (steadySince < 0 || steadySince > f.UniversalTime)
                        steadySince = f.UniversalTime;
                    return f.UniversalTime - steadySince >= 30;
                });
        }

        private void AddFirstCrew()
        {
            var crew = Crew("ferry");
            Add("ferry", "Park the LSAM with rescue reserves",
                "Set the landed Jamestown habitat as target in map view. Land the LSAM within 200 m " +
                "with both Kerbals aboard and at least 180 LiquidFuel and 220 Oxidizer.",
                f => FerryParked(f) && HasCrew(f["ferry"], crew));
            if (string.IsNullOrEmpty(Milestone))
                Add("ferry", "Move one Kerbal into the main habitat",
                    "Lower Jamestown's frame to boarding height, lock the cylinders and deploy the airlock stairs. Go EVA from the parked " +
                    "LSAM, board the airlock and use Transfer Crew to enter the main habitat.",
                    f => FerryParked(f) && f["habitat"].Upright && f["habitat"].Crew.Any(crew.Contains));
            else
                Add("ferry", "Staff the main Jamestown habitat",
                    $"Lower Jamestown's frame to boarding height, lock the cylinders and deploy the airlock stairs. Send " +
                    $"{crew[1]} on EVA to board the side airlock. " +
                    $"Use Transfer Crew to move them into the main habitat. Leave {crew[0]} in the LSAM.",
                    f => FerryParked(f) && f["habitat"].Upright && f["habitat"].Crew.Contains(crew[1]) &&
                        f["ferry"].Crew.Contains(crew[0]));
        }

        private void AddRescue()
        {
            var survivor = Crew("orbiter");
            Add("ferry", "Intercept Osprey in Mun orbit",
                "Take off from Jamestown in the same LSAM. In map view, target Apollo 24 Osprey, " +
                "match its orbital plane and close within 150 m.",
                f => InMunOrbit(f["ferry"]) && InMunOrbit(f["orbiter"]) && CloseInOrbit(f["ferry"], f["orbiter"]),
                f => RendezvousReading(f["ferry"], f["orbiter"]));
            Add("ferry", "Dock the LSAM to Osprey's nose port",
                "Choose Control From Here on the LSAM port and Set as Target on Osprey's port. " +
                "Hold attitude with SAS and translate slowly with RCS until the ports capture.",
                f => InMunOrbit(f["ferry"]) && Joined(f["ferry"], f["orbiter"]),
                f => RendezvousReading(f["ferry"], f["orbiter"]));
            Add("ferry", "Refuel Osprey and take the survivor aboard the LSAM",
                $"Move {survivor[0]} into the empty LSAM seat. While docked, transfer at least 18 LiquidFuel and " +
                "22 Oxidizer into Osprey's service module, then choose Undock at the port.",
                f => InMunOrbit(f["orbiter"]) && Joined(f["service"], f["orbiter"]) &&
                    f["service"].LiquidFuel >= 18 && f["service"].Oxidizer >= 22 &&
                    InMunOrbit(f["ferry"]) && !Joined(f["orbiter"], f["ferry"]) && HasCrew(f["ferry"], survivor));
            Add("ferry", "Land the survivor by Jamestown", "Return the LSAM to the Mun and park within 200 m of the habitat.",
                f => BesideHabitat(f) && HasCrew(f["ferry"], survivor));
            Add("ferry", "Bring the survivor into the main habitat",
                $"Send {survivor[0]} on EVA from the landed LSAM. Board Jamestown and transfer them from the airlock " +
                "into the main habitat to finish the rescue.",
                f => BesideHabitat(f) && f["habitat"].Upright && HasCrew(f["habitat"], survivor));
        }

        private bool AtSurveySite(ScenarioPart part) => Distance(part.Vessel, latitude, longitude) <= SiteRange;

        private static bool IsOnGround(ScenarioPart part, int body) =>
            part?.Vessel.Body == body && part.Vessel.Landed;

        private static bool InMunOrbit(ScenarioPart part) =>
            part?.Vessel.Body == Mun && part.Vessel.Orbiting && part.Vessel.Periapsis > 0;

        private static bool OutsideKerbinAtmosphere(ScenarioPart part) =>
            part?.Vessel.Body == Kerbin && part.Vessel.Altitude >= part.Vessel.Atmosphere;

        private static bool HasCrew(ScenarioPart part, string[] names) =>
            part != null && names.All(part.Crew.Contains);

        private static bool CabinReady(ScenarioPart part, string[] crew, bool core) =>
            HasCrew(part, crew) && (!core || part.Core);

        private static bool Joined(ScenarioPart first, ScenarioPart second) =>
            first != null && second != null && first.Vessel == second.Vessel;

        private static bool CloseInOrbit(ScenarioPart ferry, ScenarioPart target) =>
            Joined(ferry, target) || (ferry.Vessel.Loaded && target.Vessel.Loaded &&
                Vector3d.Distance(ferry.Vessel.Position, target.Vessel.Position) <= 150);

        private static string RendezvousReading(ScenarioPart ship, ScenarioPart target)
        {
            if (!InMunOrbit(ship) || !InMunOrbit(target) || Joined(ship, target)) return "";
            double range = Vector3d.Distance(ship.Vessel.Position, target.Vessel.Position);
            double speed = (ship.Vessel.OrbitalVelocity - target.Vessel.OrbitalVelocity).magnitude;
            string distance = range >= 1000 ? $"{range / 1000:0.00} km" : $"{range:0} m";
            return $"Range {distance}   Relative speed {speed:0.0} m/s";
        }

        private static bool BesideHabitat(ScenarioFrame f) =>
            IsOnGround(f["ferry"], Mun) && IsOnGround(f["habitat"], Mun) && !Joined(f["ferry"], f["habitat"]) &&
            Distance(f["ferry"].Vessel, f["habitat"].Vessel.Latitude, f["habitat"].Vessel.Longitude) <= ParkingRange;

        private static bool FerryParked(ScenarioFrame f) =>
            BesideHabitat(f) && Joined(f["ferry"], f["drive"]) &&
            f["ferry"].Vessel.LiquidFuel >= 180 && f["ferry"].Vessel.Oxidizer >= 220;

        private static double Distance(ScenarioVessel vessel, double latitude, double longitude)
        {
            const double radians = Math.PI / 180;
            double a = vessel.Latitude * radians, b = latitude * radians;
            double angle = Math.Sin(a) * Math.Sin(b) + Math.Cos(a) * Math.Cos(b) *
                Math.Cos((vessel.Longitude - longitude) * radians);
            return vessel.Radius * Math.Acos(Math.Max(-1, Math.Min(1, angle)));
        }
    }
}
