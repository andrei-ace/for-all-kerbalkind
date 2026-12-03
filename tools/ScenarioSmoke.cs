using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FAMSeasons;

internal static class ScenarioSmoke
{
    private static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static double Value(ConfigNode node, string key) =>
        double.Parse(node.GetValue(key), CultureInfo.InvariantCulture);

    public static void Check(ConfigNode game, ConfigNode yardContract = null)
    {
        var guide = game.GetNodes("SCENARIO").Single();
        Need(guide.GetValue("name") == typeof(FAMScenarioObjectives).Name &&
            guide.GetValue("scene") == ((int)GameScenes.FLIGHT).ToString(), "Invalid scenario module");
        var operations = FAMScenarioObjectives.LoadOperations(guide);
        if (yardContract != null && operations[0].SeparateFreight)
        {
            var oldGuide = new ConfigNode("OPERATION");
            operations[0].Save(oldGuide);
            oldGuide.GetNodes("YARD_STEP")[3].SetValue("hint", "Set the jib near 1.09 m to capture and 1.26 m to carry.");
            oldGuide.SetValue("completed", 3, true);
            FAMScenarioObjectives.RefreshYardGuide(oldGuide, yardContract);
            var resumed = new ScenarioPlan(oldGuide);
            Need(resumed.Completed == 3 && resumed.Steps[3].Hint.Contains("Assembly computer") &&
                !resumed.Steps[3].Hint.Contains("1.09"), "The field guide must refresh its instructions when an older save resumes");
        }
        if (operations.Length > 1)
        {
            Need(operations.Select(op => op.Mission).SequenceEqual(new [] {
                "into-the-crater", "jamestown", "first-crew", "apollo-24"
            }), "Wrong order of Jamestown operations");
            Need(operations.Skip(1).Select(op => op.Assets.Single(a => a.Role == "habitat").PartId).Distinct().Count() == 1 &&
                operations.Skip(2).Select(op => op.Assets.Single(a => a.Role == "ferry").PartId).Distinct().Count() == 1,
                "The campaign must keep the same habitat and ferry");
        }
        else if (!game.GetValue("Title").StartsWith("FAM S2"))
            Need(operations[0].FromPad, "A lunar landing scenario must begin on the pad");
        var parts = CaptureStart(game);
        foreach (var operation in operations)
        {
            Need(ReferenceEquals(FAMScenarioObjectives.CurrentOperation(operations), operation), "Wrong active operation");
            Need(operation.Steps.All(step => operation.Assets.Any(asset => asset.Role == step.VesselRole)),
                "Every checklist step needs a tracked spacecraft");
            if(operation.SeparateFreight) CheckFreightPacking(game,operation);
            var frame = new ScenarioFrame { UniversalTime = Value(game.GetNode("FLIGHTSTATE"), "UT") };
            foreach (var asset in operation.Assets)
            {
                var part = parts[asset.PartId];
                bool transferred = operation.Mission == "apollo-24" && (asset.Role == "ferry" || asset.Role == "habitat");
                if (!operation.FromPad && !transferred)
                    Need(asset.Crew.SequenceEqual(part.Crew), "Guide crew does not match flight roster");
                frame.Parts.Add(asset.Role, part);
            }
            CheckOperation(operation, frame);
            var saved = new ConfigNode("SCENARIO");
            FAMScenarioObjectives.SaveOperations(saved, operations);
            var loaded = FAMScenarioObjectives.LoadOperations(saved);
            Need(loaded.Length == operations.Length && loaded.Zip(operations, (next, prior) => next.Completed == prior.Completed &&
                next.Assets.Length == prior.Assets.Length && next.SiteLatitude==prior.SiteLatitude &&
                next.SiteLongitude==prior.SiteLongitude).All(match => match), "Lost campaign progress or its survey marker on reload");
            Need(FAMScenarioObjectives.CurrentOperation(loaded).Mission ==
                FAMScenarioObjectives.CurrentOperation(operations).Mission, "Reload resumed the wrong chapter");
        }
    }

    private static void CheckFreightPacking(ConfigNode game,ScenarioPlan plan)
    {
        var vessels=game.GetNode("FLIGHTSTATE").GetNodes("VESSEL");
        var ids=plan.Assets.ToDictionary(a=>a.Role,a=>a.PartId);
        var activeMotors=new List<uint>();
        foreach(string role in YardProgress.Roles.Where(r=>r!="hall").Concat(new[]{"transporter","hoist"}))
        {
            var source=vessels.Single(v=>v.GetNodes("PART")[0].GetValue("persistentId")==ids[role].ToString());
            var parts=source.GetNodes("PART");
            Need(source.GetValue("sit")=="LANDED" && parts.Single(p=>p.GetValue("name")=="famYardFreightLander")
                .GetValue("persistentId")==ids[role+"Lander"].ToString(),"Load bound to the wrong advance lander: "+role);
            int Seat(ConfigNode host,string which) => int.Parse(host.GetValues("attN").Single(n=>n.Split(',')[0]==which).Split(',')[1].Trim());
            int hook=Seat(parts[0],role=="transporter" ? "top" : "handling"),lockIndex=Seat(parts[hook],"top");
            var cargo=parts[hook];
            var upper=parts[lockIndex];
            Need(Seat(upper,"top")==hook && upper.GetValue("name")==cargo.GetValue("name") &&
                cargo.GetValue("name")==(role=="transporter"?"dockingPort2":"dockingPort3"),"Freight lock lost its opposing stock seats: "+role);
            foreach(var side in new[]{cargo,upper})
            {
                var port=side.GetNodes("MODULE").Single(m=>m.GetValue("name")=="ModuleDockingNode");
                Need(port.GetValues("state").SequenceEqual(new[]{"PreAttached"}) && port.GetValue("dockUId")=="0",
                    "Shipping lock is unavailable or pre-credited as field docking: "+role);
            }
            int drive=parts.Count(p=>p.GetNodes("MODULE").Any(m=>m.GetValue("name")=="ModuleWheelMotor" && m.GetValue("motorEnabled")!="False"));
            if(drive!=0) activeMotors.Add(ids[role]);
            Need(drive==(role=="transporter"?6:0),"Unpowered cargo can drive itself: "+role);
            if(role=="transporter" || role=="hoist")
                Need(source.GetNode("ACTIONGROUPS").GetValue("Brakes")=="True, 0" && parts.SelectMany(p=>p.GetNodes("MODULE"))
                    .Where(m=>m.GetValue("name")=="ModuleWheelBrakes").All(m=>m.GetValue("brakeInput")=="1"),
                    "The separately delivered tractor and passive jib must both be parked: "+role);
        }
        Need(activeMotors.SequenceEqual(new[]{ids["transporter"]}),"Handling credit must belong to one supplied powered rover");
    }

    private static void CheckOperation(ScenarioPlan plan, ScenarioFrame frame)
    {
        Need(plan.Completed == 0, "Scenario guide must start with no checkmarks");
        plan.Advance(frame);
        switch (plan.Mission)
        {
            case "red-mun":
            case "apollo-11":
            case "into-the-crater":
                LunarFlight(plan, frame);
                break;
            case "reentry":
                Expect(plan, 1);
                Reentry(plan, frame, false);
                break;
            case "jamestown":
                Jamestown(plan, frame);
                break;
            case "first-crew":
                FirstCrew(plan, frame);
                break;
            case "apollo-24":
                Rescue(plan, frame);
                break;
            default:
                SecondSeason(plan,frame);
                break;
        }
        Need(plan.Finished, plan.Mission + " did not pass");
    }

    private static Dictionary<uint, ScenarioPart> CaptureStart(ConfigNode game)
    {
        var readings = new Dictionary<uint, ScenarioPart>();
        foreach (var start in game.GetNode("FLIGHTSTATE").GetNodes("VESSEL"))
        {
            var orbit = start.GetNode("ORBIT");
            int body = (int)Value(orbit, "REF");
            var vessel = new ScenarioVessel {
                Body = body,
                Radius = body == 1 ? 600000 : 200000,
                Atmosphere = body == 1 ? 70000 : 0,
                Altitude = Value(start, "alt"),
                Latitude = Value(start, "lat"),
                Longitude = Value(start, "lon"),
                Loaded = true,
                Landed = start.GetValue("sit") == "LANDED" || start.GetValue("sit") == "PRELAUNCH",
                Orbiting = start.GetValue("sit") == "ORBITING",
            };
            vessel.Periapsis = Value(orbit, "SMA") * (1 - Value(orbit, "ECC")) - vessel.Radius;
            vessel.Apoapsis = Value(orbit, "SMA") * (1 + Value(orbit, "ECC")) - vessel.Radius;
            foreach (var part in start.GetNodes("PART"))
            {
                var crew = part.GetValues("crew");
                var reading = new ScenarioPart { Vessel = vessel, Crew = crew, Upright = vessel.Landed };
                foreach (var tank in part.GetNodes("RESOURCE"))
                {
                    var amount = Value(tank, "amount");
                    switch (tank.GetValue("name"))
                    {
                        case "LiquidFuel": reading.LiquidFuel = amount; vessel.LiquidFuel += amount; break;
                        case "Oxidizer": reading.Oxidizer = amount; vessel.Oxidizer += amount; break;
                        case "ElectricCharge": reading.ElectricCharge = amount; break;
                    }
                }
                readings.Add(uint.Parse(part.GetValue("persistentId")), reading);
            }
        }
        return readings;
    }

    private static void SecondSeason(ScenarioPlan p, ScenarioFrame f)
    {
        Expect(p,0);
        Action<int> step=n=>{p.Advance(f);Expect(p,n);};
        Func<int,ScenarioVessel> orbit=body=>new ScenarioVessel {Body=body,Orbiting=true,Periapsis=100000,Apoapsis=100000,
            Atmosphere=body==1?70000:0,Radius=body==1?600000:200000};
        if (p.Mission=="sea-dragon") {
            var a=f["annex"]; var h=f["habitat"];
            a.Vessel=f["upper"].Vessel=orbit(1); step(1);
            a.Vessel=f["upper"].Vessel=orbit(2); step(2);
            a.Vessel=new ScenarioVessel {Body=2,Landed=true,Radius=200000,Latitude=h.Vessel.Latitude,Longitude=h.Vessel.Longitude};
            a.Upright=true; a.ElectricCharge=30; step(3);
            f.UniversalTime+=25; step(3); a.Tripped=true; step(3); a.Tripped=false; step(3);
            f.UniversalTime+=30; step(4);
        } else if (p.Mission=="pathfinder") {
            var plane=f["pathfinder"];plane.Vessel.Flying=true;plane.Vessel.Altitude=300;step(1);
            string release=p.CurrentStep.Hint;
            Need(release.Contains("default X") && release.Contains("spool down") && release.Contains("default Space") &&
                 release.Contains("tail is clear"),"Carrier cutoff and unpowered release must be briefed while the cradle is attached");
            var freight=f["upper"];freight.Vessel.Position=new Vector3d(80000,0,0);
            f["carrier"].Vessel=new ScenarioVessel();step(2);plane.Vessel=orbit(1);step(3);
            freight.Vessel.Position=new Vector3d(1500,0,0);freight.Vessel.OrbitalVelocity=new Vector3d(11,0,0);step(3);
            freight.Vessel.OrbitalVelocity=Vector3d.zero;step(4);
            plane.Vessel=orbit(2);step(4);
            freight.Vessel=f["annex"].Vessel=orbit(2);freight.Vessel.Apoapsis=260000;step(4);
            freight.Vessel.Apoapsis=100000;freight.Vessel.Position=new Vector3d(6000,0,0);step(4);
            freight.Vessel.Position=new Vector3d(1500,0,0);step(5);
            plane.Vessel=orbit(1);plane.Vessel.Landed=true;step(5);plane.Vessel.Runway=true;step(6);
        } else if (p.Mission=="apollo-soyuz") {
            var apo=f["orbiter"];var soy=f["soyuz"];var visitor=f["visitor"];
            var crew=apo.Crew;var sv=soy.Vessel;
            sv.Id = Guid.NewGuid();
            soy.Vessel=visitor.Vessel=apo.Vessel;step(1);
            visitor.Crew=new[]{crew[0]};apo.Crew=crew.Skip(1).ToArray();step(2);
            visitor.Crew=new string[0];apo.Crew=crew;soy.Vessel=visitor.Vessel=sv;step(3);
            Need(p.FlightInstruction(f, sv.Id).Role == "soyuz", "The Soyuz pilot must get the Soyuz entry instructions");
            var beforeEntry = new ConfigNode("OPERATION");
            p.Save(beforeEntry);
            var apolloFirst = new ScenarioPlan(beforeEntry);
            var apolloOrbit = apo.Vessel;
            apo.Vessel = new ScenarioVessel {Body=1, Landed=true};
            apolloFirst.Advance(f);
            Need(apolloFirst.FlightInstruction(f, apo.Vessel.Id).Role == "soyuz",
                "After Apollo lands, the checklist must offer the Soyuz return");
            apo.Vessel = apolloOrbit;
            soy.Vessel=new ScenarioVessel {Body=1,Splashed=true};step(3);
            var saved=new ConfigNode("OPERATION");p.Save(saved);var resumed=new ScenarioPlan(saved);
            Need(resumed.FlightInstruction(f, soy.Vessel.Id).Role == "orbiter",
                "A resumed checklist must offer Apollo after Soyuz has landed");
            f.Parts.Remove("soyuz");apo.Vessel=new ScenarioVessel {Body=1,Landed=true};
            resumed.Advance(f);Need(resumed.Finished,"Lost first touchdown on resume");step(4);
        } else if (p.Mission=="jamestown-rescue") {
            var ferry=f["ferry"];var a=f["annex"];a.Tripped=true;
            ferry.Vessel=new ScenarioVessel {Body=2,Landed=true,Radius=200000,Latitude=a.Vessel.Latitude,Longitude=a.Vessel.Longitude};step(1);
            a.Repaired=true;step(1);a.Tripped=false;step(2);
            a.Crew=ferry.Crew;ferry.Crew=new string[0];step(3);
        } else if (p.Mission=="jamestown-expansion" && p.SeparateFreight) {
            CheckIndividualFreight(p,f);
        } else if (p.Mission=="jamestown-expansion") {
            var initial=new ConfigNode("OPERATION");p.Save(initial);
            uint[] ids=initial.GetNode("CONSTRUCTION").GetValues("yardWheel").Select(uint.Parse).ToArray();
            Need(ids.Length==6 && ids.Distinct().Count()==6,"Initial construction needs all six original works wheel IDs");
            var yard = f.Construction = new ExpansionSite {Radius=200000, Latitude=p.SiteLatitude, Longitude=p.SiteLongitude, CargoHeightKnown=true,
                WorksWheels=ids};
            step(0);
            yard.Delivered=true;step(1);
            yard.WorksBerth=true;step(2);
            yard.CargoCaptured=true;step(2);
            yard.CargoRaised=true;step(2);
            yard.Latitude+=.002;step(2);
            yard.DriveRequested=true;step(2);
            yard.Latitude+=.0002;step(2);
            yard.CargoCaptured=yard.CargoRaised=false;step(2);
            yard.Latitude+=.01;yard.CargoCaptured=yard.CargoRaised=true;step(2);
            var save=new ConfigNode("OPERATION");p.Save(save);
            var resumed=new ScenarioPlan(save);
            yard.CargoHeightKnown=yard.CargoRaised=false;resumed.Advance(f);Expect(resumed,2);
            yard.CargoHeightKnown=yard.CargoRaised=true;
            yard.Latitude+=.001;resumed.Advance(f);Expect(resumed,3);step(3);
            yard.WorksBerth=false;yard.HallBerth=true;step(3);
            yard.WorksBerth=true;step(4);
            yard.TransporterClear=yard.Staffed=yard.SurfaceReady=yard.Serviceable=true;
            yard.AttachedWheels.Add(ids[0]);step(4);
            yard.AttachedWheels.Clear();yard.HallBerth=false;step(4);
            yard.HallBerth=true;yard.WorksBerth=false;step(4);
            yard.WorksBerth=true;yard.Staffed=false;step(4);
            yard.Staffed=true;yard.Serviceable=false;step(4);
            yard.Serviceable=true;yard.TransporterClear=false;step(4);
            yard.TransporterClear=true;yard.SurfaceReady=false;step(4);
            var joined=new ConfigNode("OPERATION");p.Save(joined);
            var final=new ScenarioPlan(joined);
            yard.SurfaceReady=true;final.Advance(f);Expect(final,5);step(5);
        } else throw new InvalidDataException("Unknown Season 2 scenario "+p.Mission);
    }

    private static void CheckIndividualFreight(ScenarioPlan plan,ScenarioFrame frame)
    {
        var site=frame.Construction=new ExpansionSite {Radius=200000};
        foreach(string role in YardProgress.Roles) site.Loads[role]=new YardLoad();
        Need(ExpansionSite.Reciprocal(11,12,12,11) && !ExpansionSite.Reciprocal(11,13,12,11) &&
             !ExpansionSite.Reciprocal(11,12,12,0) && !ExpansionSite.Reciprocal(11,0,12,0),
             "Wrong mate, one-sided capture or an untouched editor connection was accepted as a field docking");
        void Step(int count) { plan.Advance(frame); Expect(plan,count); }
        Step(0);
        site.Delivered=true; Step(1);
        var savedRigging = new ConfigNode("OPERATION");
        plan.Save(savedRigging);
        savedRigging.GetNodes("YARD_STEP")[1].SetValue("hint", "Unlock the lifting hook on the detached jib.");
        savedRigging.GetNodes("YARD_STEP")[3].SetValue("hint", "Align the junction’s west port with the straight passage’s east end.");
        var resumedRigging = new ScenarioPlan(savedRigging);
        Need(resumedRigging.Steps[3].Hint.Contains("free end"), "An old save must guide the junction to the open port of a reversed passage");
        var cue = resumedRigging.FlightInstruction(frame, Guid.Empty);
        Need(cue.Role == "transporter" && cue.Control == YardControl.LowerTractor,
            "An attached tractor in an existing save must use the named checklist controls");
        var tractorFrame = frame["transporterLander"];
        tractorFrame.Vessel = new ScenarioVessel { Id = Guid.NewGuid(), Landed = true };
        cue = resumedRigging.FlightInstruction(frame, tractorFrame.Vessel.Id);
        Need(cue.Role == "transporterLander" && cue.Control == YardControl.ArmFrame && cue.Hint.Contains("Left Shift"),
            "The released tractor must hand off to the empty frame and explain throttle");
        tractorFrame.Vessel.Flying = true;
        site.RoverReleased = true;
        Need(resumedRigging.FlightInstruction(frame, tractorFrame.Vessel.Id).Role == "transporterLander",
            "The active empty frame must retain the parking cue during flight");
        tractorFrame.Vessel.Flying = false;
        cue = resumedRigging.FlightInstruction(frame, tractorFrame.Vessel.Id);
        Need(cue.Role == "hoist" && cue.Control == YardControl.ReleaseFreight, "The next cue must release the attached jib");
        var hoistFrame = frame["hoistLander"];
        hoistFrame.Vessel = new ScenarioVessel { Id = Guid.NewGuid(), Landed = true };
        Need(resumedRigging.FlightInstruction(frame, Guid.Empty).Role == "hoistLander", "The jib frame still needs to clear its load");
        site.HoistReleased = true;
        cue = resumedRigging.FlightInstruction(frame, Guid.Empty);
        Need(cue.Role == "transporter" && cue.Control == YardControl.Hitch && cue.Hint.Contains("shipping lock releases when the tractor docks"),
            "Both frames clear must lead to hitching the tractor before releasing the passive jib's lock, including on resume");
        site.RoverReleased=true; site.HoistReleased=true; Step(1);
        site.HoistRigged=true; Step(2);
        Need(plan.FlightInstruction(frame, Guid.Empty).Control == YardControl.ReleaseFreight,
            "The first room must have a release button while still attached to its frame");
        int completed=2;
        foreach(string role in YardProgress.Roles)
        {
            var load=site.Loads[role];
            // Matching hardware on the same vessel, or a load docked without its own
            // loaded drive, must not advance any permanent berth.
            load.Released=load.Berthed=true; load.Controlled=load.WheelInput=true;
            load.Latitude=plan.SiteLatitude; load.Longitude=plan.SiteLongitude;
            Step(completed); load.Latitude+=.002;
            Step(completed);
            load.Berthed=false;
            load.Gripped=load.Unpacked=true; load.Latitude=plan.SiteLatitude; load.Longitude=plan.SiteLongitude;
            load.WheelInput=true; load.Extension=.21; Step(completed);
            load.Latitude+=.002; Step(completed);  // dragging, no lift
            load.Extension+=.12; load.WheelInput=false; Step(completed);
            load.Latitude+=.002; Step(completed);  // moving, no powered start
            load.WheelInput=true; Step(completed);
            load.Latitude+=.0002; Step(completed);
            load.WheelInput=false;               // short coast after powered travel
            var node=new ConfigNode("OPERATION"); plan.Save(node);
            var restored=new ScenarioPlan(node);
            load.Unpacked=false; restored.Advance(frame); Expect(restored,completed);
            load.Unpacked=true; load.Latitude+=.001; restored.Advance(frame);
            load.Berthed=true; restored.Advance(frame); Expect(restored,completed+1);
            Step(++completed);
            load.Gripped=load.WheelInput=false;
        }
        site.Staffed=site.SurfaceReady=site.Serviceable=site.YardParked=site.ControlStaffed=true;
        foreach(string role in YardProgress.Roles)
        {
            site.Loads[role].Berthed=false; Step(completed); site.Loads[role].Berthed=true;
        }
        site.ControlStaffed=false; Step(completed); site.ControlStaffed=true;
        site.YardParked=false; Step(completed); site.YardParked=true;
        site.Staffed=false; Step(completed); site.Staffed=true;
        site.Serviceable=false; Step(completed); site.Serviceable=true;
        site.SurfaceReady=false; Step(completed); site.SurfaceReady=true;
        Step(++completed);
    }

    private static void Expect(ScenarioPlan plan, int count) =>
        Need(plan.Completed == count, $"{plan.Mission} expected {count} objectives, observed {plan.Completed}");

    private static void LunarFlight(ScenarioPlan plan, ScenarioFrame frame)
    {
        Expect(plan, 0);
        var lander = frame["lander"];
        var orbiter = frame["orbiter"];
        if (plan.FromPad)
            Launch(plan, frame);
        var independentLander = lander.Vessel;
        int prefix = plan.Completed;
        bool survey = plan.Mission == "into-the-crater";
        if (survey)
        {
            Need(plan.CurrentStep.VesselRole == "lander" && plan.CurrentStep.Hint.Contains("Drill a regolith core") &&
                plan.CurrentStep.Hint.Contains("Keep Experiment"), "Jamestown must tell players how to collect the core");
            frame["corer"].Core = true;
        }
        lander.Vessel.Landed = true;
        lander.Vessel.Orbiting = false;
        plan.Advance(frame);
        Expect(plan, prefix + 1);
        lander.Vessel.Landed = false;
        lander.Vessel.Orbiting = true;
        lander.Vessel.Periapsis = 30000;
        independentLander.Position = orbiter.Vessel.Position + new Vector3d(300, 0, 0);
        plan.Advance(frame);
        Expect(plan, prefix + 1);
        frame.Parts.Remove("descent");
        plan.Advance(frame);
        Expect(plan, prefix + 2);
        Need(plan.Status(frame).Contains("300 m") && plan.Status(frame).Contains("Relative speed"),
            "The rendezvous checklist should show separation and relative motion");
        bool eva = plan.Mission == "red-mun";
        if (eva)
        {
            independentLander.Loaded = orbiter.Vessel.Loaded = true;
            independentLander.Position = orbiter.Vessel.Position + new Vector3d(25, 0, 0);
        }
        else lander.Vessel = orbiter.Vessel;
        plan.Advance(frame);
        Expect(plan, prefix + 3);
        orbiter.Crew = orbiter.Crew.Concat(lander.Crew).ToArray();
        lander.Crew = Array.Empty<string>();
        if (survey)
        {
            plan.Advance(frame);
            Expect(plan, prefix + 3);
            orbiter.Core = true;
        }
        plan.Advance(frame);
        Expect(plan, prefix + (eva ? 5 : 4));
        lander.Vessel = independentLander;
        plan.Advance(frame);
        Expect(plan, prefix + 5);
        orbiter.Vessel.Body = 1;
        orbiter.Vessel.Atmosphere = 70000;
        orbiter.Vessel.Altitude = 150000;
        orbiter.Vessel.Periapsis = 36000;
        plan.Advance(frame);
        Expect(plan, prefix + 6);
        Reentry(plan, frame, survey);
    }

    private static void Launch(ScenarioPlan plan, ScenarioFrame frame)
    {
        var orbiter = frame["orbiter"];
        var lander = frame["lander"];
        var outbound = plan.Assets.Single(a => a.Role == "lander").Crew;
        var pilot = plan.Assets.Single(a => a.Role == "orbiter").Crew;
        Need(orbiter.Vessel.Body == 1 && orbiter.Vessel.Landed && orbiter.Vessel == lander.Vessel &&
            orbiter.Crew.SequenceEqual(pilot.Concat(outbound)) && lander.Crew.Length == 0,
            "Pad start needs the complete stack and crew in the command cabin");
        orbiter.Vessel.Landed = false;
        orbiter.Vessel.Orbiting = true;
        orbiter.Vessel.Periapsis = 80000;
        plan.Advance(frame);
        Expect(plan, 1);
        orbiter.Vessel.Body = 2;
        orbiter.Vessel.Periapsis = 35000;
        plan.Advance(frame);
        Expect(plan, 1);
        lander.Vessel = new ScenarioVessel { Body = 2, Orbiting = true, Periapsis = 35000 };
        frame["descent"].Vessel = lander.Vessel;
        lander.Crew = outbound;
        orbiter.Crew = pilot;
        plan.Advance(frame);
        Expect(plan, 2);
    }

    private static void Reentry(ScenarioPlan plan, ScenarioFrame frame, bool sample)
    {
        int approach = plan.Completed;
        var orbiter = frame["orbiter"];
        orbiter.Vessel.Altitude = 65000;
        frame.Parts.Remove("service");
        plan.Advance(frame);
        Expect(plan, approach);
        orbiter.Vessel.Altitude = 150000;
        plan.Advance(frame);
        Expect(plan, approach + 1);
        orbiter.Core = false;
        orbiter.Vessel.Landed = true;
        orbiter.Vessel.Altitude = 100;
        if (sample)
        {
            plan.Advance(frame);
            Expect(plan, approach + 1);
            orbiter.Core = true;
        }
        plan.Advance(frame);
        Expect(plan, approach + 2);
    }

    private static void Jamestown(ScenarioPlan plan, ScenarioFrame frame)
    {
        var habitat = frame["habitat"];
        habitat.Vessel.Landed = true;
        habitat.Vessel.Orbiting = false;
        plan.Advance(frame);
        Expect(plan, 0);
        var marker=new ConfigNode();plan.Save(marker);
        habitat.Vessel.Latitude = Value(marker,"siteLatitude");
        habitat.Vessel.Longitude = Value(marker,"siteLongitude");
        habitat.Upright = true;
        plan.Advance(frame);
        Expect(plan, 1);
        frame.UniversalTime += 20;
        habitat.ElectricCharge = 0;
        plan.Advance(frame);
        habitat.ElectricCharge = 100;
        frame.UniversalTime += 20;
        plan.Advance(frame);
        Expect(plan, 1);
        var saved = new ConfigNode("SCENARIO");
        plan.Save(saved);
        var restored = new ScenarioPlan(saved);
        frame.UniversalTime += 30;
        restored.Advance(frame);
        Need(restored.Finished, "Jamestown hold did not survive a quickload");
        plan.Advance(frame);
    }

    private static void FirstCrew(ScenarioPlan plan, ScenarioFrame frame)
    {
        Expect(plan, 0);
        var ferry = frame["ferry"];
        var habitat = frame["habitat"];
        Need(habitat.Vessel.Landed && habitat.Upright, "Jamestown deployment did not carry forward");
        LandNearHabitat(ferry, habitat);
        ferry.Vessel.LiquidFuel = 179;
        ferry.Vessel.Oxidizer = 220;
        plan.Advance(frame);
        Expect(plan, 0);
        ferry.Vessel.LiquidFuel = 180;
        plan.Advance(frame);
        Expect(plan, 1);
        habitat.Crew = new [] { ferry.Crew[1] };
        ferry.Crew = new [] { ferry.Crew[0] };
        plan.Advance(frame);
    }

    private static void Rescue(ScenarioPlan plan, ScenarioFrame frame)
    {
        Expect(plan, 0);
        var ferry = frame["ferry"];
        var osprey = frame["orbiter"];
        var service = frame["service"];
        Need(ferry.Vessel.Landed && ferry.Crew.Length == 1 && frame["habitat"].Crew.Length == 1,
            "The parked LSAM and resident crew must carry into the rescue");
        var freeFerry = ferry.Vessel;
        freeFerry.Landed = false;
        freeFerry.Orbiting = true;
        freeFerry.Periapsis = 25000;
        freeFerry.Position = new Vector3d(151, 0, 0);
        plan.Advance(frame);
        Expect(plan, 0);
        freeFerry.Position = new Vector3d(150, 0, 0);
        plan.Advance(frame);
        Expect(plan, 1);
        ferry.Vessel = osprey.Vessel;
        plan.Advance(frame);
        Expect(plan, 2);
        var survivor = osprey.Crew.Single();
        ferry.Crew = ferry.Crew.Concat(osprey.Crew).ToArray();
        ferry.Vessel = freeFerry;
        service.LiquidFuel = 18;
        service.Oxidizer = 21.9;
        plan.Advance(frame);
        Expect(plan, 2);
        service.Oxidizer = 22;
        plan.Advance(frame);
        Expect(plan, 3);
        LandNearHabitat(ferry, frame["habitat"]);
        plan.Advance(frame);
        Expect(plan, 4);
        frame["habitat"].Crew = new [] { survivor };
        plan.Advance(frame);
    }

    private static void LandNearHabitat(ScenarioPart ferry, ScenarioPart habitat)
    {
        ferry.Vessel.Landed = true;
        ferry.Vessel.Orbiting = false;
        ferry.Vessel.Latitude = habitat.Vessel.Latitude + 0.022;
        ferry.Vessel.Longitude = habitat.Vessel.Longitude;
    }
}
