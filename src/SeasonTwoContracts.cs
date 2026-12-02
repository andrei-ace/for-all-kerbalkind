using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ContractConfigurator;
using ContractConfigurator.Behaviour;
using ContractConfigurator.Parameters;
using Contracts;
using UnityEngine;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CareerOfferSmoke")]

namespace FAMSeasons
{
    // CC assigns each supplied part a new KSP flight ID. That ID survives coupling,
    // undocking and vessel renames, and distinguishes two launches of the same .craft file.
    internal sealed class CareerPart
    {
        public readonly Vessel Vessel;
        public readonly Part Live;
        public readonly ProtoPartSnapshot Saved;
        public CareerPart(Vessel vessel, Part live, ProtoPartSnapshot saved) { Vessel = vessel; Live = live; Saved = saved; }
        public uint Id => Live != null ? Live.flightID : Saved.flightID;
        public string Kind => Live != null ? Live.partInfo.name : Saved.partName;
        public string[] Crew => Live != null ? Live.protoModuleCrew.Select(k => k.name).ToArray() : Saved.protoCrewNames.ToArray();
        public double Charge => Live != null ? Live.Resources.Get("ElectricCharge")?.amount ?? 0 :
            Saved.resources.Where(r => r.resourceName == "ElectricCharge").Sum(r => r.amount);
        public bool Upright => Live != null && HabitatCondition.IsUpright(Live, Vessel.mainBody);
        public ConfigNode SavedModule(string name) => Saved?.modules.FirstOrDefault(m => m.moduleName == name)?.moduleValues;
        public static IEnumerable<CareerPart> On(Vessel vessel)
        {
            if (vessel == null || vessel.state == Vessel.State.DEAD) yield break;
            if (vessel.loaded)
            {
                foreach (var part in vessel.parts)
                    if (part != null && part.vessel == vessel) yield return new CareerPart(vessel, part, null);
            }
            else if (vessel.protoVessel != null)
                foreach (var part in vessel.protoVessel.protoPartSnapshots) yield return new CareerPart(vessel, null, part);
        }
    }

    public sealed class FAMFlightFixtureFactory : SpawnVesselFactory
    {
        private string key, armedEngine, yardRole;
        private double surfaceEpoch, orbitSiteLatitude, orbitSiteLongitude;
        private double siteEast, siteNorth, siteHeight, siteGround, gradeEast, gradeNorth;
        public override bool Load(ConfigNode node)
        {
            bool valid = base.Load(node);
            var vessels = node.GetNodes("VESSEL");
            key = vessels.Length == 1 ? vessels[0].GetValue("name") : null;
            valid &= ConfigNodeUtil.ParseValue<string>(node, "armedEngine", x => armedEngine = x, this, (string)null);
            valid &= ConfigNodeUtil.ParseValue<double>(node, "surfaceEpoch", x => surfaceEpoch = x, this, -1d);
            valid &= ConfigNodeUtil.ParseValue<double>(node,"orbitSiteLatitude",x=>orbitSiteLatitude=x,this,-77.01d);
            valid &= ConfigNodeUtil.ParseValue<double>(node,"orbitSiteLongitude",x=>orbitSiteLongitude=x,this,11.2302d);
            valid &= ConfigNodeUtil.ParseValue<double>(node,"siteEast",x=>siteEast=x,this,double.NaN);
            valid &= ConfigNodeUtil.ParseValue<double>(node,"siteNorth",x=>siteNorth=x,this,double.NaN);
            valid &= ConfigNodeUtil.ParseValue<string>(node,"yardRole",x=>yardRole=x,this,(string)null);
            valid &= ConfigNodeUtil.ParseValue<double>(node,"siteHeight",x=>siteHeight=x,this,double.NaN);
            valid &= ConfigNodeUtil.ParseValue<double>(node,"siteGroundASL",x=>siteGround=x,this,double.NaN);
            valid &= ConfigNodeUtil.ParseValue<double>(node,"siteGradeEast",x=>gradeEast=x,this,0d);
            valid &= ConfigNodeUtil.ParseValue<double>(node,"siteGradeNorth",x=>gradeNorth=x,this,0d);
            return valid && !string.IsNullOrEmpty(key);
        }
        public override ContractBehaviour Generate(ConfiguredContract contract) => new FlightFixture(key, armedEngine, surfaceEpoch,
            siteEast, siteNorth, siteHeight, siteGround, gradeEast, gradeNorth, yardRole, orbitSiteLatitude, orbitSiteLongitude,
            new SpawnVessel(conditions, spawnVessel));
    }

    public sealed class FlightFixture : ContractBehaviour
    {
        public string Key { get; private set; }
        internal string YardRole { get; private set; }
        internal uint CargoId => cabin;
        private Guid vesselId;
        private string armedEngine;
        private SpawnVessel spawn;
        private double propellant, surfaceEpoch = -1;
        private double orbitSiteLatitude, orbitSiteLongitude;
        private double siteEast=double.NaN, siteNorth=double.NaN;
        private double siteHeight=double.NaN, siteGround=double.NaN;
        private double gradeEast, gradeNorth;
        private bool SiteStarter => !double.IsNaN(siteEast) && !double.IsNaN(siteNorth);
        private uint cabin;
        private readonly Dictionary<uint,string> parts = new Dictionary<uint,string>();
        private string[] crew = new string[0];
        private OrbitSnapshot startOrbit;
        private string body;
        private double latitude, longitude;
        private bool offshore;

        public FlightFixture() { }
        internal FlightFixture(string key,string armedEngine,double surfaceEpoch,double siteEast,double siteNorth,
                               double siteHeight,double siteGround,double gradeEast,double gradeNorth,string yardRole,
                               double orbitSiteLatitude,double orbitSiteLongitude,SpawnVessel template)
        {
            Key=key; this.armedEngine=armedEngine; this.surfaceEpoch=surfaceEpoch;
            this.siteEast=siteEast; this.siteNorth=siteNorth; this.siteHeight=siteHeight; this.siteGround=siteGround;
            this.gradeEast=gradeEast; this.gradeNorth=gradeNorth;
            this.orbitSiteLatitude=orbitSiteLatitude; this.orbitSiteLongitude=orbitSiteLongitude;
            YardRole=yardRole; spawn=template;
        }
        public uint PartId(string kind) => parts.FirstOrDefault(p => p.Value == kind).Key;
        internal IEnumerable<uint> PartIds(string kind) => parts.Where(p=>p.Value==kind).Select(p=>p.Key);
        public string[] Crew => crew;
        private static Vessel LandedAnnex()
        {
            uint id = SeasonTwoFlightLog.HistoricalAnnex();
            if (id == 0) return null;
            return FlightGlobals.Vessels.Where(v => v != null && v.Landed && v.mainBody?.name == "Mun")
                .FirstOrDefault(v => CareerPart.On(v).Any(p => p.Id == id));
        }
        internal static double RescuePass(Vessel ferry, out double delay)
        {
            var shelter = LandedAnnex();
            JamestownSite.Current.Location(ferry.mainBody.Radius,"annex",out double lat,out double lon);
            return PolarPass(ferry,shelter?.latitude ?? lat,shelter?.longitude ?? lon,out delay);
        }
        private static double PolarPass(Vessel ferry, double targetLat, double targetLon, out double delay)
        {
            var body = ferry.mainBody;
            double now = Planetarium.GetUniversalTime();
            Func<double,double> range = t => {
                Vector3d position = ferry.orbit.getPositionAtUT(now + t);
                double lat = body.GetLatitude(position), lon = body.GetLongitude(position) - 360 * t / body.rotationPeriod;
                return SeasonTwoFlightLog.SurfaceRange(body.Radius, lat, lon, targetLat, targetLon);
            };
            delay = 0;
            double minimum = range(0);
            for (int t = 2; t <= 360; t += 2)
            {
                double d = range(t);
                if (d < minimum) { minimum = d; delay = t; }
            }
            double closest = delay;
            for (double t = Math.Max(0, closest - 2); t <= closest + 2; t += .1)
            {
                double d = range(t);
                if (d < minimum) { minimum = d; delay = t; }
            }
            return minimum;
        }
        private static double Propellant(Vessel v)
        {
            Func<string,bool> fuel = n => n == "LiquidFuel" || n == "Oxidizer" || n == "MonoPropellant";
            return v.loaded ? v.parts.SelectMany(p => p.Resources.Cast<PartResource>()).Where(r => fuel(r.resourceName)).Sum(r => r.amount) :
                v.protoVessel.protoPartSnapshots.SelectMany(p => p.resources).Where(r => fuel(r.resourceName)).Sum(r => r.amount);
        }
        private void PrepareNewStarter(Vessel v)
        {
            if(YardRole!=null) FreightRigUpgrade.PrepareNewFreight(v.protoVessel);
            if (Key == SeasonTwoFlightLog.WorksFlight || YardRole=="junction")
            {
                // Contract Configurator assigns a random profession to an unnamed new hire.
                // Only qualify the new yard operator, before handing the works to the player.
                var room = CareerPart.On(v).Single(p => p.Kind == "famExpansionJunction");
                foreach (string name in room.Crew)
                {
                    var pilot = HighLogic.CurrentGame.CrewRoster[name];
                    pilot.type = ProtoCrewMember.KerbalType.Crew;
                    KerbalRoster.SetExperienceTrait(pilot, "Pilot");
                }
            }
            // SpawnVessel loads the editor hardware but creates every vessel at stage zero with every engine off.
            var proto = v.protoVessel;
            int highest = proto.protoPartSnapshots.Max(p => p.inverseStageIndex);
            var engine = proto.protoPartSnapshots.FirstOrDefault(p => p.partName == armedEngine);
            if (!string.IsNullOrEmpty(armedEngine) && engine == null) throw new InvalidOperationException("Missing initial engine " + armedEngine + " on " + Key);
            proto.stage = Math.Max(0, engine != null && engine.inverseStageIndex == highest ? highest : highest + 1);
            v.currentStage = proto.stage;
            if (engine == null) return;
            foreach (var module in engine.modules.Where(m => m.moduleName == "ModuleEnginesFX" || m.moduleName == "ModuleEngines"))
            {
                module.moduleValues.SetValue("EngineIgnited", true, true);
                module.moduleValues.SetValue("staged", true, true);
                module.moduleValues.SetValue("currentThrottle", 0, true);
            }
        }

        private Vessel AtStart()
        {
            Vessel v = FlightGlobals.Vessels.FirstOrDefault(x => x != null && x.id == vesselId && x.state != Vessel.State.DEAD);
            if (v == null || v.mainBody?.name != body) return null;
            var aboard = CareerPart.On(v).ToArray();
            var actualIds=new HashSet<uint>(aboard.Select(p=>p.Id));
            if(Key==SeasonTwoFlightLog.MoverFlight && actualIds.Count==parts.Count+1)
            {
                var original=aboard.FirstOrDefault(p=>p.Kind=="famExpansionTransporter" && parts.ContainsKey(p.Id));
                var cells=aboard.Where(p=>FAMTractorPanelUpgrade.OnOriginalSeat(original,p)).ToArray();
                if(cells.Length==1 && !parts.ContainsKey(cells[0].Id)) actualIds.Remove(cells[0].Id);
            }
            if (!actualIds.SetEquals(parts.Keys) ||
                !new HashSet<string>(crew).SetEquals(aboard.SelectMany(p => p.Crew)) ||
                !new HashSet<string>(crew).SetEquals(aboard.Single(p => p.Id == cabin).Crew) || Math.Abs(Propellant(v) - propellant) > .1) return null;
            if (offshore)
                return v.Splashed && SeasonTwoFlightLog.Distance(v, latitude, longitude) < 150 ? v : null;
            if (SiteStarter)
                return v.Landed && SeasonTwoFlightLog.Distance(v,latitude,longitude)<3 ? v : null;
            if (v.situation != Vessel.Situations.ORBITING || v.orbit == null || startOrbit == null) return null;
            if (surfaceEpoch >= 0)
            {
                var target=Key==SeasonTwoFlightLog.HallFlight ?
                    SeasonTwoFlightLog.HistoricOutpost(FlightGlobals.Vessels.SelectMany(CareerPart.On).ToList())?.Vessel : LandedAnnex();
                if (PolarPass(v,target?.latitude ?? orbitSiteLatitude,target?.longitude ?? orbitSiteLongitude,out _)>650) return null;
            }
            double ut = Planetarium.GetUniversalTime();
            Orbit expected = startOrbit.Load();
            return Vector3d.Distance(v.orbit.getRelativePositionAtUT(ut), expected.getRelativePositionAtUT(ut)) < 500 ? v : null;
        }

        private void Remember(Vessel v)
        {
            if (v == null) return;
            vesselId = v.id;
            body = v.mainBody.name;
            latitude = v.latitude;
            longitude = v.longitude;
            offshore = v.Splashed;
            startOrbit = offshore || v.orbit == null ? null : new OrbitSnapshot(v.orbit);
            var aboard = CareerPart.On(v).ToArray();
            parts.Clear();
            cabin = aboard[0].Id;
            propellant = Propellant(v);
            foreach (var part in aboard) parts.Add(part.Id, part.Kind);
            crew = aboard.SelectMany(p => p.Crew).Distinct().ToArray();
            foreach (var kerbal in HighLogic.CurrentGame.CrewRoster.AllKerbals().Where(k => crew.Contains(k.name)))
                kerbal.type = ProtoCrewMember.KerbalType.Crew;
        }

        private void SpawnInClearSpace()
        {
            var settings = new ConfigNode();
            spawn.Save(settings);
            var detail = settings.GetNode("VESSEL_DETAIL");
            var target = FlightGlobals.Bodies.Single(b => b.name == detail.GetValue("body"));
            var others = FlightGlobals.Vessels.Where(v => v != null && v.state != Vessel.State.DEAD && v.mainBody == target).ToArray();
            var orbitNode = detail.GetNode("ORBIT");
            bool surveyedFreightPad=false;
            JamestownSite.Pad surveyedPad=null;
            if (orbitNode != null)
            {
                double ut = Planetarium.GetUniversalTime();
                if (Key == SeaDragonEscort.Freight)
                {
                    double anomaly = (5.88 + 2 * Math.PI * (ut % target.rotationPeriod) / target.rotationPeriod) % (2 * Math.PI);
                    orbitNode.SetValue("MNA",anomaly.ToString("R",CultureInfo.InvariantCulture));
                    orbitNode.SetValue("EPH",ut.ToString("R",CultureInfo.InvariantCulture));
                }
                if (surfaceEpoch >= 0)
                {
                    // Keep the supplied polar pass over the same Mun meridian on any Career date.
                    double surveyed = double.Parse(orbitNode.GetValue("LAN"), CultureInfo.InvariantCulture);
                    var shelter = LandedAnnex();
                    if (Key == SeasonTwoFlightLog.HallFlight)
                        shelter = SeasonTwoFlightLog.HistoricOutpost(FlightGlobals.Vessels.SelectMany(CareerPart.On).ToList())?.Vessel ?? shelter;
                    double meridian = shelter == null ? 0 : JamestownSite.Meridian(shelter.longitude-orbitSiteLongitude);
                    double lan = (surveyed + meridian + 360 * ((ut - surfaceEpoch) % target.rotationPeriod) / target.rotationPeriod + 720) % 360;
                    orbitNode.SetValue("LAN", lan.ToString("R", CultureInfo.InvariantCulture));
                    if(shelter!=null) {
                        double mna=double.Parse(orbitNode.GetValue("MNA"),CultureInfo.InvariantCulture);
                        mna+=(orbitSiteLatitude-shelter.latitude)*Math.PI/180;
                        orbitNode.SetValue("MNA",mna.ToString("R",CultureInfo.InvariantCulture));
                    }
                    orbitNode.SetValue("EPH", ut.ToString("R", CultureInfo.InvariantCulture));
                }
                var orbit = new OrbitSnapshot(orbitNode).Load();
                double initial = orbit.meanAnomalyAtEpoch;
                int slot = 0;
                while (others.Any(v => v.orbit != null && Vector3d.Distance(v.orbit.getRelativePositionAtUT(ut), orbit.getRelativePositionAtUT(ut)) < 150))
                {
                    orbit.meanAnomalyAtEpoch = initial + ++slot * 320 / orbit.semiMajorAxis;
                    orbit.Init();
                }
                if (slot > 0)
                {
                    detail.RemoveNode("ORBIT");
                    new OrbitSnapshot(orbit).Save(detail.AddNode("ORBIT"));
                }
            }
            else
            {
                double lat = double.Parse(detail.GetValue("lat"), CultureInfo.InvariantCulture);
                double lon = double.Parse(detail.GetValue("lon"), CultureInfo.InvariantCulture);
                if (SiteStarter)
                {
                    // Offset from the actual historic habitat in Career, including previously flown sites.
                    var anchor=SeasonTwoFlightLog.HistoricOutpost(FlightGlobals.Vessels.SelectMany(CareerPart.On).ToList());
                    double baseLat=JamestownSite.Current.Latitude, baseLon=JamestownSite.Current.Longitude;
                    if (anchor!=null) ExpansionSite.SurfaceLocation(anchor,out baseLat,out baseLon);
                    var chart=JamestownSite.Current.Near(target.Radius,baseLat,baseLon);
                    double yaw=ExpansionSite.YardHeading(anchor);
                    double angle=yaw*Math.PI/180, east=siteEast*Math.Cos(angle)+siteNorth*Math.Sin(angle),
                           north=siteNorth*Math.Cos(angle)-siteEast*Math.Sin(angle);
                    if(Key==SeasonTwoFlightLog.CrewFlight && chart!=null && chart.Pads.TryGetValue("ferry",out var ferryPad))
                    {
                        JamestownSite.Offset(target.Radius,chart.Latitude,chart.Longitude,ferryPad.East,ferryPad.North,out lat,out lon);
                        double ferryLat=lat,ferryLon=lon;
                        if(others.Any(v=>v.Landed && SeasonTwoFlightLog.Distance(v,ferryLat,ferryLon)<10))
                            ExpansionSite.YardParking(target,baseLat,baseLon,east,north,3,others,out lat,out lon);
                        else
                        {
                            surveyedFreightPad=true;
                            surveyedPad=ferryPad;
                            yaw=chart.Heading-180;
                        }
                    }
                    else if(YardRole==null)
                        ExpansionSite.YardParking(target,baseLat,baseLon,east,north,
                            Key==SeasonTwoFlightLog.WorksFlight ? 6 : 2,others,out lat,out lon);
                    else {
                        string role=YardRole=="transporter" ? "rover" : YardRole=="hoist" ? "jib" : YardRole;
                        if(chart!=null) {
                            surveyedPad=chart.Pads[role]; east=surveyedPad.East; north=surveyedPad.North;
                            yaw=chart.Heading-180;
                        }
                        surveyedFreightPad=ExpansionSite.FreightParking(target,baseLat,baseLon,east,north,chart,others,out lat,out lon);
                    }
                    double heading=double.Parse(detail.GetValue("heading"),CultureInfo.InvariantCulture)+yaw;
                    detail.SetValue("heading",heading.ToString("R",CultureInfo.InvariantCulture));
                    detail.SetValue("lat",lat.ToString("R",CultureInfo.InvariantCulture));
                }
                else
                    while (others.Any(v => (v.Splashed || v.Landed || v.altitude < 100) && SeasonTwoFlightLog.Distance(v, lat, lon) < 200))
                        lon += .04;
                detail.SetValue("lon", lon.ToString("R", CultureInfo.InvariantCulture));
            }
            spawn = new SpawnVessel { contract = contract };
            spawn.Load(settings);
            spawn.Accept();
            if (SiteStarter)
            {
                var newlyBuilt=ContractVesselTracker.Instance.GetAssociatedVessel(Key);
                if (newlyBuilt==null) throw new InvalidOperationException("Missing construction vehicle "+Key);
                float heading=float.Parse(detail.GetValue("heading"),CultureInfo.InvariantCulture);
                // These horizontal bodies use local +Y for the ground normal. CC's generic
                // SPH pose places local -Z upright, tipping a completed rover onto its side.
                var pose=ExpansionSite.SurfaceRotation(newlyBuilt.latitude,newlyBuilt.longitude,heading);
                var height=double.IsNaN(siteHeight) ? (Key==SeasonTwoFlightLog.WorksFlight ? 1.94f : .63f) : (float)siteHeight;
                if(YardRole=="transporter" || YardRole=="hoist")
                    height=FreightRigUpgrade.SpawnHeight(height,YardRole,newlyBuilt.protoVessel.protoPartSnapshots.Select(p=>p.partName));
                if(surveyedFreightPad && surveyedPad!=null)
                {
                    // The four shoes are coplanar. Rotate their plane before applying heading
                    // and convert its normal distance to the altitude above the radial ground point.
                    var normal=new Vector3(-(float)surveyedPad.GradeEast,1,-(float)surveyedPad.GradeNorth).normalized;
                    pose=ExpansionSite.SurfaceRotation(newlyBuilt.latitude,newlyBuilt.longitude,0) *
                         Quaternion.FromToRotation(Vector3.up,normal) * Quaternion.AngleAxis(heading,Vector3.up);
                    height/=normal.y;
                    newlyBuilt.protoVessel.altitude=surveyedPad.Ground+height;
                }
                newlyBuilt.protoVessel.rotation=newlyBuilt.srfRelRotation=pose;
                newlyBuilt.protoVessel.normal=Vector3.up;
                newlyBuilt.protoVessel.height=height;
                bool park=YardRole==null || YardRole=="transporter" || YardRole=="hoist";
                if(park)
                {
                    newlyBuilt.protoVessel.actionGroups.SetValue("Brakes","True, 0",true);
                    newlyBuilt.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
                    foreach(var part in newlyBuilt.protoVessel.protoPartSnapshots)
                        foreach(var brake in part.modules.Where(m=>m.moduleName=="ModuleWheelBrakes"))
                            brake.moduleValues.SetValue("brakeInput",1,true);
                }
            }
        }

        protected override void OnAccepted()
        {
            if (parts.Count > 0) return;
            // A retry can use the original, untouched starter. A crewed or modified
            // player vessel elsewhere keeps its current crew, orbit and attachments.
            var previous = ContractSystem.Instance.ContractsFinished.OfType<ConfiguredContract>()
                .Where(c => c.subType == contract.subType && c != contract)
                .SelectMany(c => c.Behaviours.OfType<FlightFixture>()).Where(f => f.Key == Key)
                .Select(f => f.AtStart()).FirstOrDefault(v => v != null);
            if (previous != null)
            {
                ContractVesselTracker.Instance.AssociateVessel(Key, previous);
                Remember(previous);
            }
            else
            {
                SpawnInClearSpace();
                var fresh = ContractVesselTracker.Instance.GetAssociatedVessel(Key);
                if (fresh == null) throw new InvalidOperationException("Missing supplied vessel " + Key);
                PrepareNewStarter(fresh);
                Remember(fresh);
                GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            }
        }

        internal void RestoreBinding()
        {
            // CC writes persistent.sfs from inside its spawn before control returns here.
            if (parts.Count != 0) return;
            var spawnState = new ConfigNode();
            spawn.Save(spawnState);
            if (!bool.Parse(spawnState.GetValue("vesselsCreated"))) { OnAccepted(); return; }
            var detail = spawnState.GetNode("VESSEL_DETAIL");
            if (detail == null || !Guid.TryParse(detail.GetValue("id"), out Guid original)) return;
            var starter = FlightGlobals.FindVessel(original);
            if (starter == null) return;
            PrepareNewStarter(starter);
            Remember(starter);
        }

        // The CC spawner is only invoked to supply a vessel. It never receives cancellation
        // or expiration callbacks: its original vessel GUID can now identify a player station.
        protected override void OnSave(ConfigNode node)
        {
            spawn.Save(node.AddNode("SPAWN"));
            node.AddValue("key", Key);
            if (!string.IsNullOrEmpty(armedEngine)) node.AddValue("armedEngine", armedEngine);
            node.AddValue("surfaceEpoch", surfaceEpoch.ToString("R", CultureInfo.InvariantCulture));
            if(surfaceEpoch>=0) {
                node.AddValue("orbitSiteLatitude",orbitSiteLatitude.ToString("R",CultureInfo.InvariantCulture));
                node.AddValue("orbitSiteLongitude",orbitSiteLongitude.ToString("R",CultureInfo.InvariantCulture));
            }
            if (SiteStarter)
            {
                node.AddValue("siteEast",siteEast.ToString("R",CultureInfo.InvariantCulture));
                node.AddValue("siteNorth",siteNorth.ToString("R",CultureInfo.InvariantCulture));
                if (!double.IsNaN(siteHeight))
                    node.AddValue("siteHeight",siteHeight.ToString("R",CultureInfo.InvariantCulture));
                if(YardRole!=null)
                {
                    node.AddValue("yardRole",YardRole);
                    node.AddValue("siteGroundASL",siteGround.ToString("R",CultureInfo.InvariantCulture));
                    node.AddValue("siteGradeEast",gradeEast.ToString("R",CultureInfo.InvariantCulture));
                    node.AddValue("siteGradeNorth",gradeNorth.ToString("R",CultureInfo.InvariantCulture));
                }
            }
            node.AddValue("cabin", cabin);
            node.AddValue("propellant", propellant.ToString("R", CultureInfo.InvariantCulture));
            node.AddValue("source", vesselId);
            node.AddValue("startBody", body ?? "");
            node.AddValue("offshore", offshore);
            node.AddValue("startLat", latitude.ToString("R", CultureInfo.InvariantCulture));
            node.AddValue("startLon", longitude.ToString("R", CultureInfo.InvariantCulture));
            if (startOrbit != null) startOrbit.Save(node.AddNode("START_ORBIT"));
            foreach (var p in parts)
            {
                var part = node.AddNode("FLIGHT_PART");
                part.AddValue("id", p.Key);
                part.AddValue("kind", p.Value);
            }
            foreach (var name in crew) node.AddValue("flightCrew", name);
        }

        protected override void OnLoad(ConfigNode node)
        {
            spawn = new SpawnVessel { contract = contract };
            spawn.Load(node.GetNode("SPAWN"));
            Key = node.GetValue("key");
            armedEngine = node.GetValue("armedEngine");
            if (!double.TryParse(node.GetValue("surfaceEpoch"), NumberStyles.Float, CultureInfo.InvariantCulture, out surfaceEpoch)) surfaceEpoch = -1;
            // Before the site migration every supplied polar pass targeted the former annex.
            if (!double.TryParse(node.GetValue("orbitSiteLatitude"),NumberStyles.Float,CultureInfo.InvariantCulture,out orbitSiteLatitude)) orbitSiteLatitude=-77.01;
            if (!double.TryParse(node.GetValue("orbitSiteLongitude"),NumberStyles.Float,CultureInfo.InvariantCulture,out orbitSiteLongitude)) orbitSiteLongitude=11.2302;
            if (!double.TryParse(node.GetValue("siteEast"),NumberStyles.Float,CultureInfo.InvariantCulture,out siteEast)) siteEast=double.NaN;
            if (!double.TryParse(node.GetValue("siteNorth"),NumberStyles.Float,CultureInfo.InvariantCulture,out siteNorth)) siteNorth=double.NaN;
            YardRole=node.GetValue("yardRole");
            if (!double.TryParse(node.GetValue("siteHeight"),NumberStyles.Float,CultureInfo.InvariantCulture,out siteHeight)) siteHeight=double.NaN;
            if (!double.TryParse(node.GetValue("siteGroundASL"),NumberStyles.Float,CultureInfo.InvariantCulture,out siteGround)) siteGround=double.NaN;
            double.TryParse(node.GetValue("siteGradeEast"),NumberStyles.Float,CultureInfo.InvariantCulture,out gradeEast);
            double.TryParse(node.GetValue("siteGradeNorth"),NumberStyles.Float,CultureInfo.InvariantCulture,out gradeNorth);
            uint.TryParse(node.GetValue("cabin"), out cabin);
            double.TryParse(node.GetValue("propellant"), NumberStyles.Float, CultureInfo.InvariantCulture, out propellant);
            Guid.TryParse(node.GetValue("source"), out vesselId);
            body = node.GetValue("startBody");
            bool.TryParse(node.GetValue("offshore"), out offshore);
            double.TryParse(node.GetValue("startLat"), NumberStyles.Float, CultureInfo.InvariantCulture, out latitude);
            double.TryParse(node.GetValue("startLon"), NumberStyles.Float, CultureInfo.InvariantCulture, out longitude);
            startOrbit = node.HasNode("START_ORBIT") ? new OrbitSnapshot(node.GetNode("START_ORBIT")) : null;
            parts.Clear();
            foreach (var part in node.GetNodes("FLIGHT_PART")) parts[uint.Parse(part.GetValue("id"))] = part.GetValue("kind");
            crew = node.GetValues("flightCrew");
        }
    }

    public sealed class FAMFlightLogFactory : BehaviourFactory
    {
        public override ContractBehaviour Generate(ConfiguredContract contract) => new SeasonTwoFlightLog();
    }

    public sealed class FAMFlightCheckFactory : ParameterFactory
    {
        private string phase;
        public override bool Load(ConfigNode node) => base.Load(node) & ConfigNodeUtil.ParseValue<string>(node, "phase", x => phase = x, this);
        public override ContractParameter Generate(Contract contract) => new SeasonTwoFlightCheck(title, phase);
    }

    public sealed class SeasonTwoFlightCheck : ContractConfiguratorParameter
    {
        private string phase;
        private float nextCheck;
        internal string Phase => phase;
        public SeasonTwoFlightCheck() { }
        internal SeasonTwoFlightCheck(string title, string phase) : base(title) { this.phase = phase; }
        protected override string GetParameterTitle()
        {
            if (phase == "AirRelease") return "Above 4 km, cut carrier throttle (default X), let the jets spool down, then stage the cradle";
            if (phase == "RunwayReturn" && Root is ConfiguredContract escort)
            {
                var log = escort.Behaviours.OfType<SeasonTwoFlightLog>().FirstOrDefault();
                if (log?.LegacyEscortTitle != null) return log.LegacyEscortTitle;
            }
            if (phase == "VisitSoyuz" && Root is ConfiguredContract flight)
            {
                string name = flight.Behaviours.OfType<SeasonTwoFlightLog>().FirstOrDefault()?.VisitorName;
                if (!string.IsNullOrEmpty(name)) return "Transfer " + name + " into the Soyuz orbital compartment";
            }
            return base.GetParameterTitle();
        }
        protected override void OnParameterLoad(ConfigNode node) { phase = node.GetValue("phase"); }
        protected override void OnParameterSave(ConfigNode node) { node.AddValue("phase", phase); }
        protected override void OnUpdate()
        {
            if (!(Root is ConfiguredContract flight) || flight.ContractState != Contract.State.Active || !ReadyToComplete() ||
                Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 0.4f;
            if (flight.Behaviours.OfType<SeasonTwoFlightLog>().Single().Check(phase)) SetState(ParameterState.Complete);
        }
    }

    public sealed class SeasonTwoFlightLog : ContractBehaviour
    {
        private readonly Dictionary<string,uint> assigned = new Dictionary<string,uint>();
        private string[] flightCrew = new string[0];
        private string visitor;
        private double steadySince = -1, lastStable = -1;
        private uint firstLaunch;
        private bool released, releaseObserved, faultRequested, apolloRecovered, soyuzRecovered;
        private readonly SeaDragonEscort escort = new SeaDragonEscort();
        private readonly ExpansionProgress construction = new ExpansionProgress();
        private readonly YardProgress yard = new YardProgress();
        private ExpansionSite yardSite;
        private bool legacyEscort;
        internal string LegacyEscortTitle => !legacyEscort || escort.Arrived ? null : !escort.Engaged ?
            "Rendezvous with Sea Dragon 17 in Kerbin orbit (2 km, 10 m/s)" :
            "Escort Sea Dragon 17 into Mun orbit (12–250 km altitude; close within 5 km and 25 m/s)";
        private const string Sea = "Sea Dragon", Apollo = "Joint Apollo", Soyuz = "Joint Soyuz", Rescue = "Jamestown Rescue LSAM";
        internal const string HallFlight="Jamestown Power Hall", WorksFlight="Jamestown Mobile Works", MoverFlight="Jamestown Lift Transporter";
        internal const string CrewFlight="Jamestown Crew Rotation LSAM";
        private FlightFixture Fixture(string name) => contract.Behaviours.OfType<FlightFixture>().FirstOrDefault(f => f.Key == name);
        private uint Assigned(string name) => assigned.TryGetValue(name, out uint id) ? id : 0;
        private uint Spawned(string key, string kind) => Fixture(key)?.PartId(kind) ?? 0;
        private string[] CrewOf(string key) => Fixture(key)?.Crew ?? new string[0];
        internal string VisitorName => CrewOf(Apollo).FirstOrDefault();

        internal YardComputerReading ReadYardComputer(uint tractorId)
        {
            if (contract?.subType != "FAMS2JamestownExpansion" || yardSite == null || !contract.Behaviours.OfType<FlightFixture>()
                    .Any(f => f.YardRole == "transporter" && f.CargoId == tractorId)) return null;
            var pending = contract.AllParameters.OfType<SeasonTwoFlightCheck>().FirstOrDefault(p => p.State != ParameterState.Complete);
            if (pending == null)
                return new YardComputerReading(yardSite, YardProgress.Phases.Length, "Wing commissioned", "All assignment steps are complete.");
            int step = Array.IndexOf(YardProgress.Phases, pending.Phase);
            if (step < 0) return null;
            var guide = GameDatabase.Instance.GetConfigNodes("CONTRACT_TYPE").FirstOrDefault(c => c.GetValue("name") == contract.subType);
            var entry = guide?.GetNodes("PARAMETER").FirstOrDefault(p => p.GetValue("name") == pending.Phase);
            return new YardComputerReading(yardSite, step, entry?.GetValue("title") ?? "Jamestown expansion",
                entry?.GetValue("notes") ?? yard.Status(pending.Phase, yardSite));
        }
        private static bool ExactCrew(CareerPart p, string[] names) => p != null && names.Length > 0 &&
            new HashSet<string>(names).SetEquals(p.Crew);
        private static bool Together(CareerPart a, CareerPart b) => a != null && b != null && a.Vessel == b.Vessel;
        private static bool Orbiting(CareerPart p, string body) => p?.Vessel.mainBody?.name == body &&
            p.Vessel.situation == Vessel.Situations.ORBITING && p.Vessel.orbit.PeA > p.Vessel.mainBody.atmosphereDepth;
        private static bool Ground(CareerPart p) => p?.Vessel.mainBody?.name == "Mun" && p.Vessel.Landed;
        internal static double Distance(Vessel v, double latitude, double longitude) =>
            SurfaceRange(v.mainBody.Radius, v.latitude, v.longitude, latitude, longitude);
        internal static double SurfaceRange(double radius, double firstLat, double firstLon, double lat, double lon)
        {
            const double rad = Math.PI / 180;
            double dLat = (lat - firstLat) * rad, dLon = (lon - firstLon) * rad;
            double h = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(firstLat * rad) * Math.Cos(lat * rad) * Math.Pow(Math.Sin(dLon / 2), 2);
            return 2 * radius * Math.Asin(Math.Sqrt(Math.Max(0, Math.Min(1, h))));
        }
        private static bool Nearby(CareerPart a, CareerPart b) => Ground(a) && Ground(b) &&
            Distance(a.Vessel, b.Vessel.latitude, b.Vessel.longitude) <= 200;
        private static bool OnKscRunway(Vessel v)
        {
            if (v?.mainBody?.name != "Kerbin" || !(v.Landed || v.situation == Vessel.Situations.PRELAUNCH)) return false;
            if (Distance(v, -0.0486, -74.61) > 1700) return false;
            if ((v.landedAt ?? "").IndexOf("Runway", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            // Stock level 2/3 runway footprint. Smaller KSC buildings and nearby grass do not qualify.
            return Math.Abs(v.latitude + 0.0486) < 0.0032 && v.longitude >= -74.7246 && v.longitude <= -74.488;
        }
        private bool ArmCarrier()
        {
            Vessel v = FlightGlobals.ActiveVessel;
            if (!OnKscRunway(v) || v.launchedFrom != "Runway" || !FinePrint.Utilities.VesselUtilities.VesselLaunchedAfterID(firstLaunch, v)) return false;
            var craft = CareerPart.On(v).ToArray();
            var plane = craft.FirstOrDefault(p => p.Kind == "famPathfinder");
            var carrier = craft.FirstOrDefault(p => p.Kind == "famCarrier");
            var pylon = craft.FirstOrDefault(p => p.Kind == "famCarrierPylon");
            if (plane == null || carrier == null || pylon == null || plane.Crew.Length == 0 || plane.Live == null ||
                pylon.Live?.parent != plane.Live || carrier.Live?.parent != pylon.Live) return false;
            assigned["plane"] = plane.Id;
            assigned["carrier"] = carrier.Id;
            assigned["pylon"] = pylon.Id;
            flightCrew = plane.Crew;
            return true;
        }
        private static bool Docked(CareerPart adapter, CareerPart orbital)
        {
            if (!Together(adapter, orbital) || !Orbiting(adapter, "Kerbin")) return false;
            if (adapter.Live != null)
                return adapter.Live.FindModulesImplementing<ModuleDockingNode>().Any(d => d.otherNode?.part == orbital.Live &&
                    d.state != null && d.state.StartsWith("Docked", StringComparison.Ordinal));
            var a = adapter.SavedModule("ModuleDockingNode");
            return (a?.GetValue("state") ?? "").StartsWith("Docked", StringComparison.Ordinal) &&
                uint.TryParse(a.GetValue("dockUId"), out uint mate) && mate == orbital.Id;
        }

        internal static uint HistoricalAnnex()
        {
            var delivery = ConfiguredContract.CompletedContracts.FirstOrDefault(c => c.subType == "FAMS2SeaDragon");
            var fixture = delivery?.Behaviours.OfType<FlightFixture>().FirstOrDefault(f => f.Key == Sea);
            return fixture?.PartId("famAnnex") ?? 0;
        }
        internal static bool SavedSurveyMarker(out double lat,out double lon)
        {
            // CC persists the original Season 1 waypoint with the completed contract.
            // This also admits a replacement habitat landed at that same player's site.
            lat=lon=0;
            if(HighLogic.CurrentGame?.Mode!=Game.Modes.CAREER || ContractSystem.Instance==null) return false;
            var campaign=ConfiguredContract.CompletedContracts.FirstOrDefault(c=>c.subType=="FAMS1JamestownCampaign") ??
                ContractSystem.Instance.Contracts.OfType<ConfiguredContract>().FirstOrDefault(c=>
                    c.subType=="FAMS1JamestownCampaign" && c.ContractState==Contract.State.Active);
            var marker=campaign?.Behaviours.OfType<WaypointGenerator>().SelectMany(w=>w.Waypoints()).FirstOrDefault(w=>w!=null);
            if(marker==null) return false;
            lat=marker.latitude;lon=marker.longitude;return true;
        }
        private static double SurveyRange(Vessel vessel)
        {
            if(SavedSurveyMarker(out double lat,out double lon)) return Distance(vessel,lat,lon);
            var site=JamestownSite.Current; var old=JamestownSite.Legacy;
            return Math.Min(Distance(vessel,site.MarkerLatitude,site.MarkerLongitude),
                            Distance(vessel,old.MarkerLatitude,old.MarkerLongitude));
        }
        internal static CareerPart HistoricOutpost(List<CareerPart> all)
        {
            var history=ConfiguredContract.CompletedContracts.FirstOrDefault(c=>c.subType=="FAMS2SeaDragon");
            uint id=history?.Behaviours.OfType<SeasonTwoFlightLog>().FirstOrDefault()?.Assigned("outpost") ?? 0;
            uint annexId=HistoricalAnnex();
            var shelter=all.FirstOrDefault(p=>p.Id==annexId && Ground(p));
            return all.Where(p=>p.Kind=="famJamestown" && Ground(p) && (p.Id==id || SurveyRange(p.Vessel)<=1200) &&
                all.Any(frame=>frame.Kind=="famJamestownFrame" && Together(p,frame)))
                .OrderByDescending(p=>p.Id==id).ThenBy(p=>shelter==null ? SurveyRange(p.Vessel) :
                    Distance(p.Vessel,shelter.Vessel.latitude,shelter.Vessel.longitude)).FirstOrDefault();
        }
        private uint DeliveredAnnex()
        {
            if (Assigned("delivery") != 0) return Assigned("delivery");
            uint id = HistoricalAnnex();
            if (id != 0) assigned["delivery"] = id;
            return id;
        }
        private void TripAnnex(CareerPart annex)
        {
            if (annex == null || faultRequested) return;
            if (annex.Live != null)
            {
                var power = annex.Live.FindModuleImplementing<FAMAnnexPower>();
                if (power == null) return;
                power.Trip();
            }
            else
            {
                var power = annex.SavedModule("FAMAnnexPower");
                if (power == null) return;
                power.SetValue("tripped", true, true);
                power.SetValue("repaired", false, true);
            }
            faultRequested = true;
        }
        private static bool Repaired(CareerPart annex)
        {
            var power = annex?.Live?.FindModuleImplementing<FAMAnnexPower>();
            if (power != null) return power.repaired && !power.tripped;
            var module = annex?.SavedModule("FAMAnnexPower");
            return bool.TryParse(module?.GetValue("repaired"), out bool ok) && ok &&
                bool.TryParse(module.GetValue("tripped"), out bool fault) && !fault;
        }

        protected override void OnAccepted()
        {
            if (contract.subType == "FAMS2Pathfinder") firstLaunch = HighLogic.CurrentGame.launchID;
            if (contract.subType == "FAMS2JamestownRescue")
                TripAnnex(FlightGlobals.Vessels.SelectMany(CareerPart.On).FirstOrDefault(p => p.Id == DeliveredAnnex()));
            if (contract.subType == "FAMS2JamestownExpansion")
            {
                var existing=HistoricOutpost(FlightGlobals.Vessels.SelectMany(CareerPart.On).ToList());
                if (existing!=null) assigned["historicBase"]=existing.Id;
                construction.RememberBogies(Fixture(WorksFlight)?.PartIds("roverWheel1"));
            }
        }
        protected override void OnRegister()
        {
            GameEvents.onPartDeCouple.Add(OnDecouple);
            GameEvents.onVesselRecovered.Add(OnRecovered);
        }
        protected override void OnUnregister()
        {
            GameEvents.onPartDeCouple.Remove(OnDecouple);
            GameEvents.onVesselRecovered.Remove(OnRecovered);
        }
        private void OnDecouple(Part p)
        {
            if (!releaseObserved && contract.ContractState == Contract.State.Active && Assigned("pylon") != 0 &&
                (p?.flightID == Assigned("pylon") || p?.flightID == Assigned("plane")))
            {
                releaseObserved = true;
                released = Airborne(p.vessel);
            }
        }
        private static bool Airborne(Vessel v) => v?.mainBody?.name == "Kerbin" && !v.LandedOrSplashed &&
            v.situation == Vessel.Situations.FLYING && v.altitude < v.mainBody.atmosphereDepth;
        private void OnRecovered(ProtoVessel v, bool quick)
        {
            if (contract.ContractState != Contract.State.Active || contract.subType != "FAMS2ApolloSoyuz" ||
                !contract.AllParameters.Any(p => p.ID == "JointUndock" && p.State == ParameterState.Complete) ||
                (!v.landed && !v.splashed) || v.orbitSnapShot.ReferenceBodyIndex != 1) return;
            apolloRecovered |= Recovered(v, Spawned(Apollo, "famApolloCM"), CrewOf(Apollo)) &&
                !v.protoPartSnapshots.Any(p => p.flightID == Spawned(Apollo, "famApolloSMBus") || p.flightID == Spawned(Apollo, "famJointAdapter"));
            soyuzRecovered |= Recovered(v, Spawned(Soyuz, "famSoyuzCabin"), CrewOf(Soyuz)) &&
                !v.protoPartSnapshots.Any(p => p.flightID == Spawned(Soyuz, "famSoyuzService") || p.flightID == Spawned(Soyuz, "famSoyuzOrbital"));
        }
        internal static bool Recovered(ProtoVessel vessel, uint id, string[] crew) => id != 0 && crew.Length > 0 &&
            vessel.protoPartSnapshots.Any(p => p.flightID == id && new HashSet<string>(crew).SetEquals(p.protoCrewNames));

        internal bool Check(string phase)
        {
            if (phase == "RecoverApollo") return apolloRecovered;
            if (phase == "RecoverSoyuz") return soyuzRecovered;
            if (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready) return false;
            if (contract.subType == "FAMS2Pathfinder" && contract.ContractState == Contract.State.Active &&
                Fixture(SeaDragonEscort.Freight) == null)
            {
                // A previously accepted carrier contract has the original runway parameter.
                // Attach only its missing freighter, using the same CC factory as a new acceptance.
                var factory = contract.contractType?.BehaviourFactories.OfType<FAMFlightFixtureFactory>().SingleOrDefault();
                if (factory != null)
                {
                    legacyEscort = true;
                    var fixture = factory.Generate(contract);
                    contract.AddBehaviour(fixture);
                    fixture.Accept();
                }
            }
            foreach (var fixture in contract.Behaviours.OfType<FlightFixture>()) fixture.RestoreBinding();
            if (phase == "RunwayStart") return ArmCarrier();
            var all = FlightGlobals.Vessels.SelectMany(CareerPart.On).OrderByDescending(p => p.Live != null).ToList();
            Func<uint,CareerPart> find = id => id == 0 ? null : all.FirstOrDefault(p => p.Id == id);
            switch (contract.subType)
            {
                case "FAMS2SeaDragon":
                    var annex = find(Spawned(Sea, "famAnnex"));
                    var upper = find(Spawned(Sea, "famSeaUpperTank"));
                    var deck = find(Spawned(Sea, "famAnnexDeck"));
                    if (phase == "OceanStart") return annex != null && annex.Vessel == FlightGlobals.ActiveVessel &&
                        annex.Vessel.Splashed && annex.Vessel.mainBody.name == "Kerbin" && annex.Crew.Length == 0 &&
                        Together(annex, upper) && Together(annex, find(Spawned(Sea, "famSeaFirstTank")));
                    if (phase == "CargoOrbit") return Orbiting(annex, "Kerbin") && Together(annex, upper) &&
                        !Together(annex, find(Spawned(Sea, "famSeaFirstTank")));
                    if (phase == "MunRelease") return Orbiting(annex, "Mun") && Together(annex, deck) && !Together(annex, upper);
                    if (phase == "AnnexDelivery")
                    {
                        var outpost=all.FirstOrDefault(b=>b.Kind=="famJamestown" && Nearby(annex,b) && b.Upright &&
                            SurveyRange(b.Vessel)<=1200 && all.Any(f=>f.Kind=="famJamestownFrame" && Together(f,b)));
                        bool stable = Ground(annex) && Together(annex, deck) && !annex.Vessel.packed && annex.Upright && annex.Crew.Length == 0 &&
                            annex.Charge >= 1 && annex.Live.FindModuleImplementing<FAMAnnexPower>()?.tripped == false && annex.Vessel.srfSpeed < 0.5 && outpost!=null;
                        double now = Planetarium.GetUniversalTime();
                        if (!stable) steadySince = -1;
                        else if (steadySince < 0 || now < steadySince || now - lastStable > 3) steadySince = now;
                        lastStable = now;
                        if (!stable || now-steadySince<30) return false;
                        assigned["outpost"]=outpost.Id;
                        return true;
                    }
                    break;
                case "FAMS2Pathfinder":
                    var plane = find(Assigned("plane"));
                    var carrier = find(Assigned("carrier"));
                    var pylon = find(Assigned("pylon"));
                    if (!ExactCrew(plane, flightCrew)) return false;
                    if (phase == "CarrierClimb") return Together(plane, carrier) && Together(plane, pylon) &&
                        plane.Vessel.situation == Vessel.Situations.FLYING && plane.Vessel.altitude >= 1500;
                    if (phase == "AirRelease")
                    {
                        if (Together(plane, carrier) || Together(plane, pylon)) return false;
                        if (!releaseObserved && Airborne(plane.Vessel) && Airborne(carrier?.Vessel) &&
                            pylon?.Live?.FindModuleImplementing<ModuleDecouple>()?.isDecoupled == true) released = true;
                        return released;
                    }
                    if (phase == "PathfinderOrbit") return Orbiting(plane, "Kerbin");
                    if (phase == "KerbinEscort" || phase == "MunEscort" || phase == "RunwayReturn" && legacyEscort && !escort.Arrived)
                    {
                        var tank = find(Spawned(SeaDragonEscort.Freight,"famSeaUpperTank"));
                        var cargo = find(Spawned(SeaDragonEscort.Freight,"famAnnex"));
                        if (!Together(tank,cargo) || cargo.Crew.Length != 0 || Together(plane,cargo)) return false;
                        if (!escort.Engaged) escort.Begin(plane.Vessel,cargo.Vessel);
                        if (phase == "KerbinEscort") return escort.Engaged;
                        escort.Guide(plane.Vessel,cargo.Vessel);
                        if (phase == "MunEscort") return escort.Finish(plane.Vessel,cargo.Vessel);
                        escort.Finish(plane.Vessel,cargo.Vessel);
                    }
                    if (phase == "RunwayReturn") return escort.Arrived && plane.Vessel.Landed && !Together(plane, carrier) &&
                        !Together(plane, pylon) && plane.Vessel.srfSpeed <= 2 && OnKscRunway(plane.Vessel);
                    break;
                case "FAMS2ApolloSoyuz":
                    var apollo = find(Spawned(Apollo, "famApolloCM"));
                    var soyuz = find(Spawned(Soyuz, "famSoyuzCabin"));
                    var adapter = find(Spawned(Apollo, "famJointAdapter"));
                    var orbital = find(Spawned(Soyuz, "famSoyuzOrbital"));
                    bool docked = Docked(adapter, orbital) && Together(apollo, adapter) && Together(orbital, soyuz);
                    if (phase == "JointDock") return docked;
                    if (phase == "VisitSoyuz" && docked)
                    {
                        visitor = orbital.Crew.Contains(VisitorName) ? VisitorName : null;
                        return visitor != null;
                    }
                    bool seated = visitor != null && ExactCrew(apollo, CrewOf(Apollo)) && ExactCrew(soyuz, CrewOf(Soyuz));
                    if (phase == "CrewsHome") return docked && seated;
                    if (phase == "JointUndock") return seated && Orbiting(apollo, "Kerbin") && Orbiting(soyuz, "Kerbin") &&
                        !Together(apollo, soyuz) && !Together(adapter, orbital);
                    break;
                case "FAMS2JamestownRescue":
                    var shelter = find(DeliveredAnnex());
                    var cabinId = Spawned(Rescue, "famLSAMRescueCab");
                    var ferry = find(cabinId != 0 ? cabinId : Spawned(Rescue, "famLSAMCab"));
                    var rescuers = CrewOf(Rescue);
                    TripAnnex(shelter);
                    if (phase == "RescueOrbit") return Orbiting(ferry, "Mun") && ferry.Vessel == FlightGlobals.ActiveVessel &&
                        ferry.Vessel.orbit.ApA < 50000 && Math.Abs(ferry.Vessel.orbit.inclination - 90) < 5 &&
                        rescuers.Length == 2 && ExactCrew(ferry, rescuers);
                    if (phase == "RescueLanding") return Nearby(ferry, shelter) && ExactCrew(ferry, rescuers);
                    if (phase == "ResetPower") return Ground(shelter) && faultRequested && Repaired(shelter);
                    if (phase == "ShelterCrew") return Ground(shelter) && faultRequested && Repaired(shelter) &&
                        shelter.Charge > 0 && rescuers.Length == 2 && ExactCrew(shelter, rescuers);
                    break;
                case "FAMS2JamestownExpansion":
                    uint knownHistoric=Assigned("historicBase");
                    var basePart=knownHistoric==0 ? HistoricOutpost(all) : find(knownHistoric);
                    if (basePart!=null) assigned["historicBase"]=basePart.Id;
                    var loads=contract.Behaviours.OfType<FlightFixture>().Where(f=>f.YardRole!=null).ToArray();
                    if (loads.Length>0)
                    {
                        var roles=new Dictionary<string,CareerPart> {
                            {"habitat",basePart}, {"hall",find(Spawned(HallFlight,"famExpansionHall"))},
                            {"hallFrame",find(Spawned(HallFlight,"famExpansionFrame"))}, {"upper",find(Spawned(HallFlight,"famSeaUpperTank"))}
                        };
                        foreach(var freight in loads)
                        {
                            roles[freight.YardRole]=find(freight.CargoId);
                            roles[freight.YardRole+"Lander"]=find(freight.PartId("famYardFreightLander"));
                        }
                        yardSite=ExpansionSite.Read(roles,true);
                        yard.Observe(yardSite);
                        return yard.Check(phase,yardSite);
                    }
                    var site=ExpansionSite.Read(new Dictionary<string,CareerPart> {
                        {"habitat",basePart}, {"hall",find(Spawned(HallFlight,"famExpansionHall"))},
                        {"hallFrame",find(Spawned(HallFlight,"famExpansionFrame"))}, {"upper",find(Spawned(HallFlight,"famSeaUpperTank"))},
                        {"junction",find(Spawned(WorksFlight,"famExpansionJunction"))}, {"crown",find(Spawned(WorksFlight,"famExpansionCrown"))},
                        {"passage",find(Spawned(WorksFlight,"famExpansionPassage"))}, {"collar",find(Spawned(WorksFlight,"famExpansionCollar"))},
                        {"elbow",find(Spawned(WorksFlight,"famExpansionElbow"))}, {"lab",find(Spawned(WorksFlight,"famExpansionLab"))},
                        {"transporter",find(Spawned(MoverFlight,"famExpansionTransporter"))}
                    });
                    construction.Observe(site);
                    if (phase=="HallLanding") return site.Delivered;
                    if (phase=="DockWorks") return site.WorksBerth;
                    if (phase=="CarryHall") return construction.Carried;
                    if (phase=="DockHall") return site.HallBerth && site.WorksBerth;
                    if (phase=="CommissionBase") return construction.Commissioned(site);
                    break;
            }
            return false;
        }
        protected override void OnSave(ConfigNode node)
        {
            foreach (var identity in assigned)
            {
                var item = node.AddNode("ASSET");
                item.AddValue("role", identity.Key);
                item.AddValue("id", identity.Value);
            }
            foreach (var kerbal in flightCrew) node.AddValue("crew", kerbal);
            if (visitor != null) node.AddValue("visitor", visitor);
            node.AddValue("firstLaunch", firstLaunch);
            node.AddValue("lastStable", lastStable.ToString("R", CultureInfo.InvariantCulture));
            node.AddValue("steadySince", steadySince.ToString("R", CultureInfo.InvariantCulture));
            node.AddValue("released", released);
            node.AddValue("releaseObserved", releaseObserved);
            node.AddValue("faultRequested", faultRequested);
            node.AddValue("apolloRecovered", apolloRecovered);
            node.AddValue("soyuzRecovered", soyuzRecovered);
            if (contract?.subType == "FAMS2Pathfinder")
            {
                node.AddValue("legacyEscort",legacyEscort);
                escort.Save(node);
            }
            if (contract?.subType=="FAMS2JamestownExpansion")
            {
                if(contract.Behaviours.OfType<FlightFixture>().Any(f=>f.YardRole!=null)) yard.Save(node);
                else construction.Save(node);
            }
        }
        protected override void OnLoad(ConfigNode node)
        {
            assigned.Clear();
            foreach (var item in node.GetNodes("ASSET")) assigned[item.GetValue("role")] = uint.Parse(item.GetValue("id"));
            flightCrew = node.GetValues("crew");
            visitor = node.GetValue("visitor");
            uint.TryParse(node.GetValue("firstLaunch"), out firstLaunch);
            if (!double.TryParse(node.GetValue("lastStable"), NumberStyles.Float, CultureInfo.InvariantCulture, out lastStable)) lastStable = -1;
            if (!double.TryParse(node.GetValue("steadySince"), NumberStyles.Float, CultureInfo.InvariantCulture, out steadySince)) steadySince = -1;
            bool.TryParse(node.GetValue("released"), out released);
            bool.TryParse(node.GetValue("releaseObserved"), out releaseObserved);
            bool.TryParse(node.GetValue("faultRequested"), out faultRequested);
            bool.TryParse(node.GetValue("apolloRecovered"), out apolloRecovered);
            bool.TryParse(node.GetValue("soyuzRecovered"), out soyuzRecovered);
            bool.TryParse(node.GetValue("legacyEscort"),out legacyEscort);
            escort.Load(node);
            construction.Load(node);
            yard.Load(node);
        }
    }
}
