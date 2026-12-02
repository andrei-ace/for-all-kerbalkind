using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Expansions.Serenity;
using UnityEngine;

namespace FAMSeasons
{
    // Both the standalone checklist and Mission Control read this same stock assembly.
    // Port IDs belong to the supplied hardware even after KSP re-roots a coupled vessel.
    internal sealed class ExpansionSite
    {
        internal const double LandingRange = 250, CarryDistance = 3, ParkingClearance = 6;
        internal bool Delivered, WorksBerth, HallBerth, CargoCaptured, CargoRaised, TransporterClear;
        internal bool Serviceable, Staffed, SurfaceReady, CargoHeightKnown, DriveRequested;
        internal int HallCrew, LabCrew;
        internal double Latitude, Longitude, Radius, BayRange;
        internal uint[] WorksWheels;
        internal readonly HashSet<uint> AttachedWheels = new HashSet<uint>();
        internal readonly Dictionary<string,YardLoad> Loads = new Dictionary<string,YardLoad>();
        internal bool RoverReleased, HoistRigged, HoistReleased, YardParked, ControlStaffed;

        private readonly Dictionary<uint,CareerPart> parts = new Dictionary<uint,CareerPart>();
        private readonly Dictionary<string,CareerPart> roles;

        internal ExpansionSite() { }
        private ExpansionSite(Dictionary<string,CareerPart> roles) { this.roles = roles; }
        private CareerPart Role(string name) => roles.TryGetValue(name,out var p) ? p : null;
        private CareerPart FlightId(uint id) => parts.TryGetValue(id,out var p) ? p : null;
        // The released horizontal rover has +Y up, +X east and +Z north at heading zero.
        internal static Quaternion SurfaceRotation(double latitude,double longitude,float heading) =>
            Quaternion.AngleAxis(-(float)longitude,Vector3.up) * Quaternion.AngleAxis((float)latitude,Vector3.forward) *
            new Quaternion(-.5f,-.5f,-.5f,.5f) * Quaternion.AngleAxis(heading,Vector3.up);

        private static double YardGrade(CelestialBody body,double lat,double lon,double footprint)
        {
            double degree=180/Math.PI/body.Radius;
            double dx=footprint*degree/Math.Max(.05,Math.Cos(lat*Math.PI/180)),dy=footprint*degree;
            double Height(double y,double x) => body.pqsController.GetSurfaceHeight(body.GetRelSurfaceNVector(y,x));
            double center=Height(lat,lon), east=Height(lat,lon+dx), west=Height(lat,lon-dx);
            double north=Height(lat+dy,lon),south=Height(lat-dy,lon);
            var normal=new Vector3((float)((west-east)/(2*footprint)),1,(float)((south-north)/(2*footprint))).normalized;
            double relief=Math.Max(Math.Max(Math.Abs(east-center),Math.Abs(west-center)),
                Math.Max(Math.Abs(north-center),Math.Abs(south-center)));
            return Math.Max(Vector3.Angle(normal,Vector3.up),Math.Atan2(relief,footprint)*180/Math.PI);
        }

        // Measured terrain collisions on a two-metre grid around the historic Shackleton
        // landing, in metres east and north. Each site keeps the entire works
        // footprint on ground under 11 degrees. The adjoining
        // 33-degree cliff is not visible in KSP's fine-grained, unloaded height samples.
        private static readonly Vector2[] ShackletonPads={
            new Vector2(30,0),new Vector2(48,16),new Vector2(18,14),new Vector2(24,16),
            new Vector2(-30,0),new Vector2(-48,0),new Vector2(0,-30),new Vector2(-20,-24),
            new Vector2(24,-24),new Vector2(48,-18),new Vector2(-46,-16),new Vector2(12,-52),
            new Vector2(-36,-44)
        };

        internal static void YardParking(CelestialBody body,double baseLat,double baseLon,double east,double north,
                                         double footprint,Vessel[] neighbours,out double latitude,out double longitude)
        {
            double degree=180/Math.PI/body.Radius, eastDegree=degree/Math.Max(.05,Math.Cos(baseLat*Math.PI/180));
            double desired=Math.Atan2(north,east), distance=Math.Sqrt(east*east+north*north);
            double best=double.MaxValue;
            latitude=baseLat; longitude=baseLon;
            var old=JamestownSite.Legacy;
            if (SeasonTwoFlightLog.SurfaceRange(body.Radius,baseLat,baseLon,old.Latitude,old.Longitude)<=75)
            {
                foreach (var pad in ShackletonPads)
                {
                    JamestownSite.Offset(body.Radius,old.Latitude,old.Longitude,pad.x,pad.y,out double y,out double x);
                    double ex=(x-baseLon)/eastDegree,ny=(y-baseLat)/degree,range=Math.Sqrt(ex*ex+ny*ny);
                    if(range<20 || range>90 || neighbours.Any(v=>v.Landed && SeasonTwoFlightLog.Distance(v,y,x)<16))continue;
                    double error=(ex-east)*(ex-east)+(ny-north)*(ny-north);
                    if(error>=best)continue;
                    best=error; latitude=y; longitude=x;
                }
                if(best<double.MaxValue)return;
            }
            // Work outward from the intended approach. A historic hull can face an escarpment
            // or an existing vessel, especially at Shackleton. Keep both new vehicles near it.
            for(int ring=0;ring<5 || best==double.MaxValue;ring++)
            {
                foreach(int deflection in new[]{0,12,-12,24,-24,36,-36,48,-48,66,-66,90,-90})
                {
                    double angle=desired+deflection*Math.PI/180;
                    double y=baseLat+(distance+ring*8)*Math.Sin(angle)*degree;
                    double x=baseLon+(distance+ring*8)*Math.Cos(angle)*eastDegree;
                    if(neighbours.Any(v=>v.Landed && SeasonTwoFlightLog.Distance(v,y,x)<16))continue;
                    double grade=Math.Max(YardGrade(body,y,x,footprint),YardGrade(body,y,x,footprint+12));
                    if (grade<10 && ring==0 && deflection==0) {latitude=y;longitude=x;return;}
                    double score=grade+.055*Math.Abs(deflection)+.6*ring;
                    if(score>=best)continue;
                    best=score;latitude=y;longitude=x;
                }
            }
        }

        internal static double YardHeading(CareerPart historic)
        {
            if (historic==null) return 0;
            var site=new ExpansionSite();
            foreach(var p in CareerPart.On(historic.Vessel)) site.parts[p.Id]=p;
            var left=site.Seat(site.Seat(historic,"west"),"top");
            var right=site.Seat(site.Seat(historic,"east"),"top");
            bool westFree=left!=null && Mate(left)==0 && site.Seat(left,"top")==null;
            bool eastFree=right!=null && Mate(right)==0 && site.Seat(right,"top")==null;
            var outward=westFree || !eastFree ? Vector3.left : Vector3.right;
            var vessel=historic.Vessel;
            Quaternion local=historic.Live==null ? historic.Saved.rotation :
                Quaternion.Inverse(vessel.rootPart.transform.rotation)*historic.Live.transform.rotation;
            Quaternion bodyRotation=historic.Live==null ? vessel.protoVessel.rotation : vessel.srfRelRotation;
            var horizon=Quaternion.Inverse(SurfaceRotation(vessel.latitude,vessel.longitude,0)) *
                bodyRotation * local * outward;
            return Math.Atan2(-horizon.z,horizon.x)*180/Math.PI;
        }

        // The fixed standalone pad elevations come from KSP's loaded terrain mesh. Career
        // prefers the same physical spots at the historic site, but respects player hardware.
        internal static bool FreightParking(CelestialBody body,double baseLat,double baseLon,double east,double north,
                                            JamestownSite survey,Vessel[] neighbours,out double latitude,out double longitude)
        {
            double degree=180/Math.PI/body.Radius;
            double atLat=survey?.Latitude ?? baseLat, atLon=survey?.Longitude ?? baseLon;
            double dx=degree/Math.Max(.05,Math.Cos(atLat*Math.PI/180));
            double wantedLat=atLat+north*degree,wantedLon=atLon+east*dx;
            var nearby=neighbours.Where(v=>v.Landed && SeasonTwoFlightLog.Distance(v,baseLat,baseLon)<450).ToArray();
            var fittings=new List<Vector2d>();
            foreach(var vessel in nearby)
                foreach(var part in CareerPart.On(vessel))
                {
                    SurfaceLocation(part,out double lat,out double lon);
                    fittings.Add(new Vector2d(lat,lon));
                }
            bool Occupied(double y,double x) => nearby.Any(v=>SeasonTwoFlightLog.Distance(v,y,x)<20) ||
                fittings.Any(p=>SeasonTwoFlightLog.SurfaceRange(body.Radius,y,x,p.x,p.y)<10);
            if (survey!=null && !Occupied(wantedLat,wantedLon))
            {
                latitude=wantedLat; longitude=wantedLon;
                return true;
            }
            // A relocated habitat or an obstruction can move an otherwise valid pad.
            // Search nearby soil in all directions, allowing a full 12 m handling footprint.
            double best=double.MaxValue;
            latitude=wantedLat; longitude=wantedLon;
            for(int radius=0;radius<=132;radius+=12)
            {
                int count=Math.Max(1,radius/2);
                for(int i=0;i<count;i++)
                {
                    double theta=2*Math.PI*i/count;
                    double y=wantedLat+radius*Math.Cos(theta)*degree,x=wantedLon+radius*Math.Sin(theta)*dx;
                    if(Occupied(y,x) || SeasonTwoFlightLog.SurfaceRange(body.Radius,baseLat,baseLon,y,x)>220) continue;
                    double grade=Math.Max(YardGrade(body,y,x,6),YardGrade(body,y,x,9));
                    double score=Math.Max(0,grade-6)*20+radius+.1*grade;
                    if (score>=best) continue;
                    latitude=y; longitude=x; best=score;
                    if (radius==0 && grade<7) return false;
                }
                if(best<radius+12) break;
            }
            if(best==double.MaxValue) throw new InvalidOperationException("No clear Jamestown freight landing site within 220 m");
            return false;
        }
        private static bool Same(CareerPart a, CareerPart b) => a != null && b != null && a.Vessel == b.Vessel;
        private static bool Ground(CareerPart p) => p?.Vessel.mainBody?.name == "Mun" && p.Vessel.Landed;
        internal static void SurfaceLocation(CareerPart p,out double latitude,out double longitude)
        {
            var vessel=p.Vessel; var body=vessel.mainBody;
            if (p.Live!=null)
            {
                latitude=body.GetLatitude(p.Live.transform.position); longitude=body.GetLongitude(p.Live.transform.position);
                return;
            }
            // A joined base can be much wider than the required parking clearance.
            // Stock saves each part's offset from the same vessel-local origin.
            var proto=vessel.protoVessel;
            var root=proto.protoPartSnapshots[proto.rootIndex];
            var delta=proto.rotation*(Vector3)(p.Saved.position-root.position);
            var position=body.GetRelSurfaceNVector(vessel.latitude,vessel.longitude)*(body.Radius+vessel.altitude)+(Vector3d)delta;
            latitude=Math.Atan2(position.y,Math.Sqrt(position.x*position.x+position.z*position.z))*180/Math.PI;
            longitude=Math.Atan2(position.z,position.x)*180/Math.PI;
        }
        private static double Range(CareerPart a, CareerPart b)
        {
            if (!Ground(a) || !Ground(b)) return double.PositiveInfinity;
            SurfaceLocation(a,out double aLat,out double aLon);
            SurfaceLocation(b,out double bLat,out double bLon);
            return SeasonTwoFlightLog.SurfaceRange(a.Vessel.mainBody.Radius,aLat,aLon,bLat,bLon);
        }

        // Stock saves attach-node indices in vessel order, while docking modules save a flight ID.
        // Reading the named seat works on both sides of the tree and preserves an inverted docking root.
        private CareerPart Seat(CareerPart host, string seat)
        {
            if (host == null) return null;
            if (host.Live != null)
                return FlightId(host.Live.FindAttachNode(seat)?.attachedPart?.flightID ?? 0);
            var n = host.Saved.attachNodes?.FirstOrDefault(a => a.id == seat);
            var snapshots = host.Vessel.protoVessel.protoPartSnapshots;
            return n == null || n.partIdx < 0 || n.partIdx >= snapshots.Count ? null : FlightId(snapshots[n.partIdx].flightID);
        }

        private static uint Mate(CareerPart port)
        {
            if (port == null || (port.Kind != "dockingPort2" && port.Kind != "dockingPort3")) return 0;
            if (port.Live != null) return DockedMate(port.Live.FindModuleImplementing<ModuleDockingNode>());
            var m = port.SavedModule("ModuleDockingNode");
            return m?.GetValue("state")?.StartsWith("Docked",StringComparison.Ordinal) == true &&
                uint.TryParse(m.GetValue("dockUId"),out uint id) ? id : 0;
        }
        internal static uint DockedMate(ModuleDockingNode port) =>
            port?.state?.StartsWith("Docked",StringComparison.Ordinal) == true ?
                port.otherNode?.part?.flightID ?? port.dockedPartUId : 0;
        private bool Linked(CareerPart first, CareerPart second, bool fieldAssembly)
        {
            if (!Same(first,second) || first.Kind != second.Kind ||
                (first.Kind != "dockingPort2" && first.Kind != "dockingPort3")) return false;
            if (Reciprocal(first.Id,Mate(first),second.Id,Mate(second))) return true;
            // Editor joints are valid only when explicitly checking factory-installed hardware.
            return !fieldAssembly && Seat(first,"top")?.Id == second.Id && Seat(second,"top")?.Id == first.Id;
        }
        private bool Link(string a, string aSeat, string b, string bSeat, bool fieldAssembly=false) =>
            Linked(Seat(Role(a),aSeat),Seat(Role(b),bSeat),fieldAssembly);
        internal static bool Reciprocal(uint first,uint firstMate,uint second,uint secondMate) =>
            first!=0 && second!=0 && first!=second && firstMate==second && secondMate==first;
        private static bool OperatingPanel(CareerPart panel, uint crown)
        {
            if (panel.Kind!="solarPanels5") return false;
            if (panel.Live!=null)
            {
                var cell=panel.Live.FindModuleImplementing<ModuleDeployableSolarPanel>();
                return panel.Live.parent?.flightID==crown && cell!=null && cell.isEnabled && cell.chargeRate>0 &&
                    cell.deployState!=ModuleDeployablePart.DeployState.BROKEN;
            }
            int parent=panel.Saved.parentIdx;
            var snapshots=panel.Vessel.protoVessel.protoPartSnapshots;
            var state=panel.SavedModule("ModuleDeployableSolarPanel");
            return parent>=0 && parent<snapshots.Count && snapshots[parent].flightID==crown && state!=null &&
                state.GetValue("deployState")!="BROKEN" && !string.Equals(state.GetValue("isEnabled"),"False",StringComparison.OrdinalIgnoreCase);
        }
        internal static ExpansionSite Read(Dictionary<string,CareerPart> roles, bool separateFreight=false)
        {
            var site = new ExpansionSite(roles);
            foreach (var vessel in roles.Values.Where(p => p != null).Select(p => p.Vessel).Distinct())
                foreach (var p in CareerPart.On(vessel)) site.parts[p.Id] = p;
            var anchor = site.Role("habitat");
            var hall = site.Role("hall");
            var deck = site.Role("hallFrame");
            var hub = site.Role("junction");
            var lab = site.Role("lab");
            var mover = site.Role("transporter");
            var crown = site.Role("crown");
            site.BayRange = Range(hall,anchor);
            site.Delivered = site.BayRange<=LandingRange && Same(hall,deck) &&
                site.Seat(hall,"bottom")?.Id==deck.Id && !Same(hall,site.Role("upper"));
            if (Ground(deck))
            {
                var mun = deck.Vessel.mainBody;
                site.Radius = mun.Radius;
                // A stock docking can move the combined vessel's reference point several metres.
                // Measure the deck itself so a stationary lift cannot earn transport credit.
                SurfaceLocation(deck,out site.Latitude,out site.Longitude);
            }
            bool stringIntact = site.Link("passage","east","junction","west") &&
                site.Link("junction","east","collar","west") && site.Link("junction","north","elbow","south") &&
                site.Link("elbow","west","lab","east") && site.Link("junction","zenith","crown","nadir");
            var passagePort = site.Seat(site.Role("passage"),"west");
            site.WorksBerth = Ground(anchor) && site.Seat(anchor,"bottom")?.Kind=="famJamestownFrame" &&
                stringIntact && new[] { "east","west" }.Any(side =>
                site.Linked(site.Seat(site.Seat(anchor,side),"top"),passagePort,true));
            site.HallBerth = site.Delivered && site.Link("collar","east","hall","west",true);
            site.CargoCaptured = Ground(deck) && site.Link("hallFrame","pickup","transporter","top",true);
            var lift = mover?.Live?.FindModuleImplementing<ModuleRoboticServoPiston>();
            site.CargoHeightKnown = lift!=null && !mover.Vessel.packed;
            site.CargoRaised = site.CargoCaptured && site.CargoHeightKnown && lift.currentExtension>=.27f;
            site.DriveRequested=site.CargoRaised && mover.Vessel==FlightGlobals.ActiveVessel &&
                Math.Abs(mover.Vessel.ctrlState.wheelThrottle+mover.Vessel.ctrlState.wheelThrottleTrim)>.05;
            site.TransporterClear = Ground(mover) && Ground(hall) && !Same(mover,hall) && Range(mover,hall)>=ParkingClearance;
            site.HallCrew=hall?.Crew.Length ?? 0;
            site.LabCrew=lab?.Crew.Length ?? 0;
            site.Staffed=site.HallCrew>0 && site.LabCrew>0;
            if (hub != null)
            {
                var wheels = site.parts.Values.Where(p => p.Vessel==hub.Vessel && p.Kind=="roverWheel1").Select(p => p.Id).ToArray();
                if (!Same(hub,anchor) && !Same(hub,mover)) site.WorksWheels = wheels;
                foreach (uint id in wheels) site.AttachedWheels.Add(id);
            }
            if (Same(anchor,crown) && Same(hall,crown))
            {
                var assembled = site.parts.Values.Where(p => p.Vessel==anchor.Vessel).ToArray();
                site.Serviceable = assembled.Sum(p => p.Charge)>=5 && assembled.Any(p=>OperatingPanel(p,crown.Id));
                site.SurfaceReady = Ground(anchor) && anchor.Vessel.srfSpeed<.5;
            }
            if (separateFreight) site.ReadFreight();
            return site;
        }

        private bool FreeFromLander(string role)
        {
            var cargo=Role(role);
            if (Range(cargo,Role("habitat"))>LandingRange) return false;
            var lander=Role(role+"Lander");
            if (Same(cargo,lander)) return false;
            if (lander==null || lander.Vessel.mainBody!=cargo.Vessel.mainBody) return true;
            // A released yoke still standing over the load obstructs the crane. Horizontal
            // clearance also works while the player is flying it to its disposal stand.
            SurfaceLocation(cargo,out double cargoLat,out double cargoLon);
            SurfaceLocation(lander,out double landerLat,out double landerLon);
            return SeasonTwoFlightLog.SurfaceRange(cargo.Vessel.mainBody.Radius,cargoLat,cargoLon,landerLat,landerLon)>=8;
        }

        private void ReadFreight()
        {
            var habitat=Role("habitat");
            var rover=Role("transporter");
            var jib=Role("hoist");
            RoverReleased=FreeFromLander("transporter");
            HoistReleased=FreeFromLander("hoist");
            HoistRigged=RoverReleased && HoistReleased && Link("transporter","top","hoist","tractor",true);
            var jibServo=jib?.Live?.FindModuleImplementing<ModuleRoboticServoPiston>();
            var passage = Role("passage");
            var west = Seat(passage, "west");
            var east = Seat(passage, "east");
            bool westAtBase = false, eastAtBase = false;
            if (Ground(habitat) && Seat(habitat, "bottom")?.Kind == "famJamestownFrame")
            {
                var historicEast = Seat(Seat(habitat, "east"), "top");
                var historicWest = Seat(Seat(habitat, "west"), "top");
                bool OnHabitat(CareerPart end) => Linked(historicEast, end, true) || Linked(historicWest, end, true);
                westAtBase = OnHabitat(west);
                eastAtBase = OnHabitat(east);
            }
            var outward = westAtBase ? east : eastAtBase ? west : null;
            var pilot=Role("junction");
            ControlStaffed=pilot!=null && pilot.Crew.Any(name=>HighLogic.CurrentGame.CrewRoster[name]?.experienceTrait?.TypeName=="Pilot");
            foreach (var role in YardProgress.Roles)
            {
                var room=Role(role);
                var load=Loads[role]=new YardLoad {
                    Released=role=="hall" ? Delivered : FreeFromLander(role)
                };
                switch(role)
                {
                    case "passage": load.Berthed=westAtBase || eastAtBase; break;
                    case "junction": load.Berthed=Linked(outward,Seat(Role("junction"),"west"),true); break;
                    case "crown": load.Berthed=Link("junction","zenith","crown","nadir",true); break;
                    case "elbow": load.Berthed=Link("junction","north","elbow","south",true); break;
                    case "lab": load.Berthed=Link("elbow","west","lab","east",true); break;
                    case "collar": load.Berthed=Link("junction","east","collar","west",true); break;
                    case "hall": load.Berthed=HallBerth; break;
                }
                load.Berthed &= Same(room,habitat) && load.Released;
                // A captured prefabricated train, occupied cabin, editor attachment, dropped
                // load or moving vessel origin cannot earn a single-room handling credit.
                if (!load.Released || room.Crew.Length!=0 || Same(room,habitat) ||
                    YardProgress.Roles.Any(other=>other!=role && Same(room,Role(other)))) continue;
                load.Gripped=role=="hall" ? CargoCaptured : HoistRigged && Link(role,"handling","hoist","hook",true);
                if (!load.Gripped) continue;
                var piston=role=="hall" ? rover?.Live?.FindModuleImplementing<ModuleRoboticServoPiston>() : jibServo;
                load.Unpacked=piston!=null && !rover.Vessel.packed;
                if (!load.Unpacked) continue;
                load.Extension=piston.currentExtension;
                load.Controlled=rover.Vessel==FlightGlobals.ActiveVessel && Ground(rover) && (role!="hall" || CargoRaised);
                load.WheelInput=load.Controlled && Math.Abs(rover.Vessel.ctrlState.wheelThrottle+rover.Vessel.ctrlState.wheelThrottleTrim)>.05;
                SurfaceLocation(room,out load.Latitude,out load.Longitude);
                Radius=rover.Vessel.mainBody.Radius;
            }
            YardParked=Ground(rover) && Ground(jib) && !Same(jib,habitat) && !Same(rover,habitat) &&
                YardProgress.Roles.All(r=>Range(rover,Role(r))>=ParkingClearance) &&
                Range(rover,habitat)>=ParkingClearance;
        }
    }

    internal sealed class YardLoad
    {
        internal bool Released, Gripped, Unpacked, Controlled, WheelInput, Berthed;
        internal double Latitude, Longitude, Extension;
    }

    // The scenario and Career use the same physical proof, including rechecks at commissioning.
    internal sealed class YardProgress
    {
        internal static readonly string[] Roles={"passage","junction","crown","elbow","lab","collar","hall"};
        // The IDs are saved with the Contract Configurator parameters and the scenario guide.
        internal static readonly string[] Phases={"LandYardHall","RigYardHoist","InstallPassage","InstallJunction",
            "InstallCrown","InstallElbow","InstallLab","InstallCollar","InstallHall","CommissionYard"};
        internal readonly HashSet<string> Carried=new HashSet<string>();
        private readonly Dictionary<string,Vector2d> pickups=new Dictionary<string,Vector2d>();
        private readonly Dictionary<string,double> gripHeight=new Dictionary<string,double>();
        private const double LiftClearance=.05;
        private bool rigged;

        internal void Observe(ExpansionSite site)
        {
            if (site==null) return;
            rigged|=site.HoistRigged;
            foreach (var entry in site.Loads)
            {
                var load=entry.Value;
                if (Carried.Contains(entry.Key)) continue;
                if (!load.Gripped) { pickups.Remove(entry.Key); gripHeight.Remove(entry.Key); continue; }
                if (!load.Unpacked) continue;
                if(!gripHeight.TryGetValue(entry.Key,out double low) || load.Extension<low)
                    gripHeight[entry.Key]=low=load.Extension;
                if(load.Extension-low<LiftClearance) { pickups.Remove(entry.Key); continue; }
                if (!load.Controlled) continue;
                if (!pickups.TryGetValue(entry.Key,out var start))
                {
                    if(load.WheelInput) pickups[entry.Key]=new Vector2d(load.Latitude,load.Longitude);
                }
                else if (SeasonTwoFlightLog.SurfaceRange(site.Radius,start.x,start.y,load.Latitude,load.Longitude)>=ExpansionSite.CarryDistance)
                {
                    Carried.Add(entry.Key);
                    pickups.Remove(entry.Key);
                    gripHeight.Remove(entry.Key);
                }
            }
        }

        internal bool Check(string phase, ExpansionSite site)
        {
            if (site==null) return false;
            if (phase=="LandYardHall") return site.Delivered;
            if (phase=="RigYardHoist") return rigged;
            if (phase=="CommissionYard")
                return rigged && site.SurfaceReady && site.Serviceable && site.Staffed && site.ControlStaffed &&
                    site.YardParked && Roles.All(r=>Placed(r,site));
            var index=Array.IndexOf(Phases,phase)-2;
            return index>=0 && index<Roles.Length && Placed(Roles[index],site);
        }
        private bool Placed(string role, ExpansionSite site) => Carried.Contains(role) &&
            site.Loads.TryGetValue(role,out var load) && load.Berthed;
        internal string Status(string phase,ExpansionSite site)
        {
            if (phase=="LandYardHall") return double.IsInfinity(site.BayRange) ? "" : $"Historic outpost   {site.BayRange:0} m";
            if (phase=="CommissionYard")
                return $"Berths {Roles.Count(r=>Placed(r,site))}/7   Rover parked {(site.YardParked?"yes":"no")}   Control pilot {(site.ControlStaffed?"on duty":"needed")}\n"+
                       $"Hall crew {site.HallCrew}   Laboratory crew {site.LabCrew}   Solar power {(site.Serviceable?"ready":"pending")}";
            var index=Array.IndexOf(Phases,phase)-2;
            if(index<0 || index>=Roles.Length || !site.Loads.TryGetValue(Roles[index],out var load)) return "";
            string role=Roles[index];
            if (Carried.Contains(role)) return "Transport logged. Align the two pressure ports and wait for Docked.";
            if (load.Gripped)
                return gripHeight.TryGetValue(role,out double low) && load.Extension-low>=LiftClearance ?
                    "Load raised. Drive with the load suspended until Transport logged." : "Handling port captured. Lift the load clear of the ground before driving.";
            return load.Released ? "Freight lock clear. Pick up the individual load with the rover." : "Freight still on its lander.";
        }
        internal void Save(ConfigNode node)
        {
            node.RemoveNodes("YARD_ASSEMBLY");
            var record=node.AddNode("YARD_ASSEMBLY");
            record.AddValue("rigged",rigged);
            foreach (string role in Roles)
            {
                if (Carried.Contains(role)) record.AddValue("carried",role);
                else if (gripHeight.TryGetValue(role,out double low))
                {
                    var position=record.AddNode("PICKUP");
                    position.AddValue("role",role);
                    position.AddValue("lowestExtension",low.ToString("R",CultureInfo.InvariantCulture));
                    if(pickups.TryGetValue(role,out var start))
                    {
                        position.AddValue("latitude",start.x.ToString("R",CultureInfo.InvariantCulture));
                        position.AddValue("longitude",start.y.ToString("R",CultureInfo.InvariantCulture));
                    }
                }
            }
        }
        internal void Load(ConfigNode node)
        {
            var record=node.GetNode("YARD_ASSEMBLY");
            if(record==null) return;
            bool.TryParse(record.GetValue("rigged"),out rigged);
            Carried.Clear(); pickups.Clear(); gripHeight.Clear();
            foreach(string role in record.GetValues("carried").Where(Roles.Contains)) Carried.Add(role);
            foreach(var position in record.GetNodes("PICKUP"))
            {
                var role=position.GetValue("role");
                if(!Roles.Contains(role) || Carried.Contains(role) ||
                    !double.TryParse(position.GetValue("lowestExtension"),NumberStyles.Float,CultureInfo.InvariantCulture,out double low)) continue;
                gripHeight[role]=low;
                if(double.TryParse(position.GetValue("latitude"),NumberStyles.Float,CultureInfo.InvariantCulture,out double lat) &&
                    double.TryParse(position.GetValue("longitude"),NumberStyles.Float,CultureInfo.InvariantCulture,out double lon))
                    pickups[role]=new Vector2d(lat,lon);
            }
        }
    }

    internal sealed class ExpansionProgress
    {
        internal bool Carried { get; private set; }
        private double pickupLat, pickupLon;
        private bool pickupStarted;
        private uint[] bogies;

        internal void RememberBogies(IEnumerable<uint> wheels)
        {
            if (bogies!=null || wheels==null) return;
            var ids=wheels.Distinct().ToArray();
            if (ids.Length>0) bogies=ids;
        }
        internal void Observe(ExpansionSite site)
        {
            if (site == null) return;
            RememberBogies(site.WorksWheels);
            // Stock saves the servo transform, but computes its physical extension on unpack.
            if (Carried || site.CargoCaptured && !site.CargoHeightKnown) return;
            if (!site.CargoRaised) { pickupStarted=false; return; }
            if (!pickupStarted)
            {
                if (!site.DriveRequested) return;
                pickupLat=site.Latitude; pickupLon=site.Longitude; pickupStarted=true;
            }
            Carried = SeasonTwoFlightLog.SurfaceRange(site.Radius,pickupLat,pickupLon,site.Latitude,site.Longitude)>=ExpansionSite.CarryDistance;
        }
        internal bool Commissioned(ExpansionSite site) => site != null && Carried && site.Delivered && site.WorksBerth &&
            site.HallBerth && site.TransporterClear && site.Serviceable && site.Staffed && site.SurfaceReady &&
            bogies != null && !bogies.Any(site.AttachedWheels.Contains);
        internal string CommissioningStatus(ExpansionSite site)
        {
            int berths=(site.WorksBerth ? 1 : 0)+(site.HallBerth ? 1 : 0);
            int wheels=bogies?.Count(site.AttachedWheels.Contains) ?? 0;
            return $"Field berths {berths}/2   Temporary wheels attached {wheels}   Transporter parked {(site.TransporterClear?"yes":"no")}\n"+
                   $"Hall crew {site.HallCrew}   Laboratory crew {site.LabCrew}   Power {(site.Serviceable?"ready":"pending")}";
        }
        internal void Save(ConfigNode node)
        {
            var record=node.AddNode("CONSTRUCTION");
            record.AddValue("carried",Carried);
            record.AddValue("pickupStarted",pickupStarted);
            record.AddValue("pickupLatitude",pickupLat.ToString("R",CultureInfo.InvariantCulture));
            record.AddValue("pickupLongitude",pickupLon.ToString("R",CultureInfo.InvariantCulture));
            if (bogies != null) foreach (var id in bogies) record.AddValue("yardWheel",id);
        }
        internal void Load(ConfigNode node)
        {
            var record=node.GetNode("CONSTRUCTION");
            if (record==null) return;
            Carried=bool.TryParse(record.GetValue("carried"),out bool carried) && carried;
            bool.TryParse(record.GetValue("pickupStarted"),out pickupStarted);
            double.TryParse(record.GetValue("pickupLatitude"),NumberStyles.Float,CultureInfo.InvariantCulture,out pickupLat);
            double.TryParse(record.GetValue("pickupLongitude"),NumberStyles.Float,CultureInfo.InvariantCulture,out pickupLon);
            var wheels=record.GetValues("yardWheel");
            if(wheels.Length>0) bogies=wheels.Select(uint.Parse).ToArray();
        }
    }
}
