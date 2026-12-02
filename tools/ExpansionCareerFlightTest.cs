// Native CC acceptance and field construction checks in an isolated Career.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using ContractConfigurator;
using Contracts;
using Expansions.Serenity;
using FAMSeasons;
using KSP.UI.Screens;
using UnityEngine;

public sealed partial class CareerOfferSmoke
{
    const string ExpansionTemplate = "FAM S2.2 Jamestown Expansion.sfs";

    static ConfigNode ExpansionTemplateState() => ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath,
        "saves","scenarios",ExpansionTemplate)).GetNode("GAME").GetNode("FLIGHTSTATE");

    static void AddHistoricHabitat()
    {
        var source = ExpansionTemplateState().GetNodes("VESSEL").Single(v=>v.GetValue("name")=="Jamestown");
        if (Environment.GetEnvironmentVariable("FAM_CAREER_SORTIE")=="expansion-starters")
        {
            var pose=ConfigNode.ParseQuaternion(source.GetValue("rot"));
            source.SetValue("rot",KSPUtil.WriteQuaternion(pose*Quaternion.AngleAxis(-90,Vector3.up)));
        }
        var parts=source.GetNodes("PART");
        foreach (var part in parts) part.RemoveValues("crew");
        var cabin=parts.Single(p=>p.GetValue("name")=="famJamestown");
        var residents=HighLogic.CurrentGame.CrewRoster.Crew
            .Where(k=>k.rosterStatus==ProtoCrewMember.RosterStatus.Available)
            .OrderByDescending(k=>k.experienceTrait.TypeName=="Pilot").Take(2).ToArray();
        Need(residents.Length==2 && residents.Any(k=>k.experienceTrait.TypeName=="Pilot"),
            "The isolated Career needs two available residents including a local radio pilot");
        foreach (var member in residents)
        {
            cabin.AddValue("crew",member.name);
            member.rosterStatus=ProtoCrewMember.RosterStatus.Assigned;
        }
        var historic = new ProtoVessel(source,HighLogic.CurrentGame);
        Need(historic.protoPartSnapshots.Single(p=>p.partName=="famJamestown").protoCrewNames
            .SequenceEqual(residents.Select(k=>k.name)), "The historic habitat did not seat the Career roster");
        historic.Load(HighLogic.CurrentGame.flightState);
        Need(historic.vesselRef.Landed && historic.vesselRef.mainBody.name=="Mun", "Missing original surface habitat");
    }

    static float EditorCost(string directory, string craft)
    {
        string path=Path.Combine(KSPUtil.ApplicationRootPath,directory,craft+".craft");
        var build=ShipConstruction.LoadShip(path);
        Need(build!=null && build.parts.Count==ConfigNode.Load(path).GetNodes("PART").Length,
            "Stock editor could not price "+craft);
        float price=build.GetShipCosts(out float dry,out float fuel);
        Debug.Log(Tag+$"Stock editor price {craft}: {price:F0} funds ({dry:F0} dry, {fuel:F0} resources)");
        build.Clear();
        return price;
    }

    static IEnumerator CheckExpansion(bool startersOnly=false)
    {
        if(expansionFlight.Behaviours.OfType<FlightFixture>().Any(f=>f.YardRole!=null))
        {
            yield return CheckIndividualFreight(startersOnly);
            yield break;
        }
        float old=EditorCost("Ships/VAB","FAM S2 - Sea Dragon Delivery");
        float heavy=EditorCost("Ships/VAB","FAM S2 - Sea Dragon Heavy");
        float works=EditorCost("Ships/SPH","FAM S2 - Jamestown Utility Works");
        float mover=EditorCost("Ships/SPH","FAM S2 - Surface Transporter");
        float arrival=EditorCost("GameData/FAMSeasons/Season2/Contracts/Assets","PowerHallDelivery");
        var cfg=GameDatabase.Instance.GetConfigNodes("CONTRACT_TYPE").Single(n=>n.GetValue("name")=="FAMS2JamestownExpansion");
        float advance=float.Parse(cfg.GetValue("advanceFunds")), reward=float.Parse(cfg.GetValue("rewardFunds"));
        Need(advance>heavy+works+mover && reward>advance && heavy>old && arrival<heavy,"Career construction budget");
        Debug.Log(Tag+$"Whole-program replacement {heavy+works+mover:F0}, arrival and ground kit {arrival+works+mover:F0}, base advance {advance:F0}, base reward {reward:F0}, actual Normal Career {expansionFlight.FundsAdvance:F0}/{expansionFlight.FundsCompletion:F0}");
        // The general offer audit temporarily completes each predecessor. Restore this
        // final flight to the real ContractSystem active list so KSP owns every save/reload.
        ContractSystem.Instance.ContractsFinished.Remove(expansionFlight);
        SetContractState(expansionFlight,Contract.State.Active);
        ContractSystem.Instance.Contracts.Add(expansionFlight);
        expansionFlight.Register();
        var save=HighLogic.SaveFolder;
        var vehicles=expansionFlight.Behaviours.OfType<FlightFixture>().ToDictionary(f=>f.Key,
            f=>ContractVesselTracker.Instance.GetAssociatedVessel(f.Key).id);
        Guid hallId=vehicles[SeasonTwoFlightLog.HallFlight], worksId=vehicles[SeasonTwoFlightLog.WorksFlight];
        GamePersistence.SaveGame("construction-accepted",save,SaveMode.OVERWRITE);
        yield return Focus(GamePersistence.LoadGame("construction-accepted",save,true,false),hallId);
        var ledger=ActiveConstruction().Behaviours.OfType<SeasonTwoFlightLog>().Single();
        var delivery=FlightGlobals.ActiveVessel;
        Need(delivery.orbit.PeA>14900 && delivery.orbit.inclination>89 &&
            delivery.parts.Single(p=>p.partInfo.name=="famSeaUpperMotor").FindModuleImplementing<ModuleEngines>().EngineIgnited,
            "Heavy career arrival failed its physical stock orbit/stage check");
        Need(!ledger.Check("HallLanding") && !ledger.Check("DockWorks") && !ledger.Check("CarryHall") &&
            !ledger.Check("DockHall") && !ledger.Check("CommissionBase"),"Unassembled ships received construction credit");
        float timeout=Time.realtimeSinceStartup+9;
        while (!StageManager.CanSeparate && Time.realtimeSinceStartup<timeout) yield return new WaitForFixedUpdate();
        Need(StageManager.CanSeparate && StageManager.CurrentStage==2,"The heavy Mun arrival could not stage");
        StageManager.ActivateNextStage();
        yield return new WaitForSeconds(1);
        Need(delivery.parts.Any(p=>p.partInfo.name=="famLandingRadar") && delivery.parts.All(p=>p.partInfo.name!="famSeaHeavyCradle") &&
            delivery.parts.Count(p=>p.partInfo.name.Replace('.','_')=="liquidEngineMini_v2")==4,"Heavy cradle failed to release the complete deck");
        GamePersistence.SaveGame("construction-cradle-released",save,SaveMode.OVERWRITE);
        yield return Focus(GamePersistence.LoadGame("construction-accepted",save,true,false),worksId);
        ledger=ActiveConstruction().Behaviours.OfType<SeasonTwoFlightLog>().Single();
        yield return new WaitForSeconds(2);
        var train=FlightGlobals.ActiveVessel;
        var truck=FlightGlobals.FindVessel(vehicles[SeasonTwoFlightLog.MoverFlight]);
        var historic=FlightGlobals.Vessels.Single(v=>v.vesselName=="Jamestown");
        var console=train.parts.Single(p=>p.partInfo.name=="famExpansionJunction");
        Need(console.protoModuleCrew.Any(k=>k.trait=="Pilot"),"The delivered control room needs a seated duty pilot");
        foreach (var ground in new[]{train,truck,historic})
        {
            double tilt=Vector3d.Angle(ground.rootPart.transform.up,ground.GetWorldPos3D()-ground.mainBody.position);
            Debug.Log(Tag+$"Construction ground starter {ground.vesselName}, {ground.situation}, {ground.parts.Count} parts, tilt {tilt:F1}°, height {ground.radarAltitude:F2}, speed {ground.srfSpeed:F2}");
            Need(ground.Landed && tilt<15 && ground.srfSpeed<1,"Unstable surface starter "+ground.vesselName);
        }
        var face=YardPort(YardPart("famExpansionPassage"),"west");
        var original=YardPart("famJamestown");
        var berthDirection=new[]{"west","east"}.Select(side=>HullPort(original,side))
            .OrderBy(d=>Vector3.Distance(d.nodeTransform.position,face.nodeTransform.position)).First().nodeTransform.forward;
        var offset=(train.GetWorldPos3D()-historic.GetWorldPos3D()).normalized;
        double approach=Vector3d.Dot(offset,berthDirection);
        Debug.Log(Tag+$"Yard approach direction {approach:F3}; opposing docking faces {Vector3.Dot(face.nodeTransform.forward,berthDirection):F3}");
        Need(approach>.45 && Vector3.Dot(face.nodeTransform.forward,berthDirection)<-.90 &&
            train.ActionGroups[KSPActionGroup.Brakes] && truck.ActionGroups[KSPActionGroup.Brakes],
            "The work train was not staged facing the historic berth or a ground vehicle was left unbraked");
        Need(!ledger.Check("DockWorks") && !ledger.Check("CommissionBase"),"Separate wheels on the same Mun site counted as a stock dock");
        var snapshot=new ConfigNode();ledger.Save(snapshot);
        Need(snapshot.GetNode("CONSTRUCTION").GetValues("yardWheel").Length==6,"Original temporary wheel identities were not saved");
        var restored=(SeasonTwoFlightLog)ContractBehaviour.LoadBehaviour(snapshot,expansionFlight);
        Need(!restored.Check("DockWorks") && !restored.Check("CarryHall"),"Loading an untouched site granted construction progress");
        Debug.Log(Tag+"Accepted and loaded the three independent construction craft with six original works wheel IDs and the historic base");
        if (startersOnly) yield break;
        var yard=ConstructionYard(save,hallId,worksId);
        yield return Focus(yard,worksId);
        ledger=ActiveConstruction().Behaviours.OfType<SeasonTwoFlightLog>().Single();
        yield return new WaitForSeconds(2);
        Need(ledger.Check("HallLanding"),"The landed released power hall did not bind to Jamestown");
        var passage=YardPart("famExpansionPassage");
        var hull=YardPart("famJamestown");
        var gate=YardPort(passage,"west");
        var rear=HullPort(hull,"rear");
        // Put the precise two faces into capture position. KSP alone creates the actual joint.
        yield return DockTo(gate,rear,SurfaceRoll(gate,rear));
        Need(!ledger.Check("DockWorks"),"A true stock capture at the wrong historic port received credit");
        Debug.Log(Tag+"A stock dock at the historic rear-facing port was correctly refused");
        yield return Focus(GamePersistence.LoadGame("construction-yard",save,true,false),worksId);
        var active=ActiveConstruction();
        ledger=active.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        yield return new WaitForSeconds(2);
        passage=YardPart("famExpansionPassage");
        hull=YardPart("famJamestown");
        gate=YardPort(passage,"west");
        var berth=new[]{"west","east"}.Select(side=>HullPort(hull,side))
            .OrderBy(d=>Vector3.Dot(d.nodeTransform.forward,gate.nodeTransform.forward)).First();
        yield return DockTo(gate,berth,SurfaceRoll(gate,berth));
        GamePersistence.SaveGame("construction-works-joined",save,SaveMode.OVERWRITE);
        Need(ledger.Check("DockWorks") && !ledger.Check("DockHall"),"Native passage–historic stock coupling did not register");
        yield return CheckHallHandling(ledger,save);
    }

    static IEnumerator CheckIndividualFreight(bool startersOnly)
    {
        var source=GameDatabase.Instance.GetConfigNodes("CONTRACT_TYPE").Single(n=>n.GetValue("name")=="FAMS2JamestownExpansion");
        Need(source.GetNodes("PARAMETER").Select(p=>p.GetValue("phase")).SequenceEqual(YardProgress.Phases) &&
            float.Parse(source.GetValue("rewardFunds"))==475000 && float.Parse(source.GetValue("advanceFunds"))==180000,
            "Separate-freight Career checklist or payout");
        ContractSystem.Instance.ContractsFinished.Remove(expansionFlight);
        SetContractState(expansionFlight,Contract.State.Active);
        ContractSystem.Instance.Contracts.Add(expansionFlight);
        expansionFlight.Register();
        string folder=HighLogic.SaveFolder;
        var loads=expansionFlight.Behaviours.OfType<FlightFixture>().Where(f=>f.YardRole!=null).ToArray();
        Need(loads.Select(f=>f.YardRole).Distinct().Count()==8 &&
             loads.Select(f=>f.PartId("famYardFreightLander")).Where(id=>id!=0).Distinct().Count()==8,
             "All eight advance loads need their own landing hardware");
        var hall=ContractVesselTracker.Instance.GetAssociatedVessel(SeasonTwoFlightLog.HallFlight);
        Need(hall.situation==Vessel.Situations.ORBITING && hall.orbit.PeA>14900 && Math.Abs(hall.orbit.inclination-90)<1,
             "Missing heavy hall at polar handoff");
        var rover=loads.Single(f=>f.YardRole=="transporter");
        var initial=ContractVesselTracker.Instance.GetAssociatedVessel(rover.Key);
        GamePersistence.SaveGame("construction-accepted",folder,SaveMode.OVERWRITE);
        yield return Focus(GamePersistence.LoadGame("construction-accepted",folder,true,false),initial.id);
        yield return new WaitForSeconds(2);
        var active=ActiveConstruction();
        var ledger=active.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        loads=active.Behaviours.OfType<FlightFixture>().Where(f=>f.YardRole!=null).ToArray();
        Part Find(uint id) => FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).Single(p=>p.flightID==id);
        foreach(var freight in loads)
        {
            var cargo=Find(freight.CargoId);
            var carrier=Find(freight.PartId("famYardFreightLander"));
            Need(cargo.vessel==carrier.vessel && cargo.vessel.Landed && cargo.vessel.srfSpeed<1 &&
                cargo.vessel.parts.Count(p=>p.partInfo.name=="famYardFreightLander")==1,"Bad landed freight "+freight.Key);
            CheckFreightShoes(carrier);
            if(freight.YardRole=="transporter" || freight.YardRole=="hoist")
            {
                var piston=cargo.FindModuleImplementing<ModuleRoboticServoPiston>();
                var unlock=piston.Actions["ServoDisgageLockAction"];
                Need(!unlock.advancedTweakable && !piston.Fields[nameof(piston.servoIsLocked)].advancedTweakable &&
                     BaseAction.CreateActionList(cargo,KSPActionGroup.Custom08,0,false,true).Contains(unlock),
                     "The stock part menu and action group 8 must expose the shipping lock on "+freight.Key);
            }
            Need(loads.Where(f=>f!=freight).All(f=>Find(f.CargoId).vessel!=cargo.vessel),"Two cargoes arrived coupled");
            Need(ledger.Check("CommissionYard")==false && YardProgress.Phases.All(p=>!ledger.Check(p)),
                "Unopened landers completed the individual mission");
        }
        var pilot=Find(loads.Single(f=>f.YardRole=="junction").CargoId).protoModuleCrew.Single();
        Need(pilot.experienceTrait.TypeName=="Pilot","No duty pilot aboard the landed control room");
        Debug.Log(Tag+"All eight independent landers survived a Mission Control acceptance, save and ground unpack");
        if(startersOnly) yield break;
        bool fullField=Environment.GetEnvironmentVariable("FAM_TEST_YARD_ASSEMBLY")=="1";
        bool flyFrames=fullField || Environment.GetEnvironmentVariable("FAM_TEST_YARD_FLYAWAYS")=="1";
        if(fullField) yield return LandYardHall(folder,ledger);
        yield return UnloadYardFrames(folder,flyFrames);
        GamePersistence.SaveGame("construction-locks-open",folder,SaveMode.OVERWRITE);
        if(flyFrames)
        {
            GamePersistence.SaveGame("construction-frames-parked",folder,SaveMode.OVERWRITE);
            Debug.Log(Tag+"Eight empty freight frames landed at separate stands");
        }
        if(fullField)
        {
            yield return VacateYardJunction(folder);
            yield return RigAndBuildYard(folder,ActiveConstruction().Behaviours.OfType<SeasonTwoFlightLog>().Single());
            yield return CommissionFieldYard(folder,ActiveConstruction().Behaviours.OfType<SeasonTwoFlightLog>().Single());
        }
    }

    static IEnumerator UnloadYardFrames(string folder,bool flyFrames,string onlyRole=null)
    {
        var flight=ActiveConstruction();
        var ledger=flight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        var frames=flight.Behaviours.OfType<FlightFixture>()
            .Where(f=>f.YardRole!=null && (onlyRole==null || f.YardRole==onlyRole)).ToArray();
        Need(frames.Length==(onlyRole==null ? 8 : 1),"Unknown or missing independent freight frame "+onlyRole);
        foreach(var freight in frames)
        {
            var cargo=YardCrewPart(freight.CargoId);
            var carrier=YardCrewPart(freight.PartId("famYardFreightLander"));
            if(cargo.vessel!=carrier.vessel)
            {
                Need(flyFrames && carrier.vessel.Landed && SeasonTwoFlightLog.Distance(cargo.vessel,carrier.vessel.latitude,carrier.vessel.longitude)>=8,
                    "Detached frame is still in the approach lane: "+freight.Key);
                YardStand(freight.YardRole,out double lat,out double lon);
                if(SeasonTwoFlightLog.Distance(carrier.vessel,lat,lon)>2)
                    yield return ParkFreightFrame(folder,freight.YardRole,carrier,cargo);
                continue;
            }
            double focusBy=Planetarium.GetUniversalTime()+12,nextFocus=0;
            while(FlightGlobals.ActiveVessel!=cargo.vessel || cargo.vessel.packed || !cargo.vessel.IsControllable)
            {
                if(Planetarium.GetUniversalTime()>=nextFocus)
                {
                    FlightGlobals.SetActiveVessel(cargo.vessel);
                    nextFocus=Planetarium.GetUniversalTime()+1;
                }
                Need(Planetarium.GetUniversalTime()<focusBy,"Could not select the loaded "+freight.Key+" freight unit");
                yield return new WaitForFixedUpdate();
            }
            // Stock changes ActiveVessel before the input and ground-physics handoff finishes.
            double stationarySince=Planetarium.GetUniversalTime(),handoffBy=stationarySince+18;
            while(Planetarium.GetUniversalTime()-stationarySince<2)
            {
                yield return new WaitForFixedUpdate();
                Need(Planetarium.GetUniversalTime()<handoffBy,"Freight still moving before the stock release: "+freight.Key);
                if(FlightGlobals.ActiveVessel!=cargo.vessel || !FlightGlobals.ready || cargo.vessel.packed ||
                   !cargo.vessel.Landed || cargo.vessel.srfSpeed>.12)
                    stationarySince=Planetarium.GetUniversalTime();
            }
            FlightInputHandler.state.mainThrottle=0;
            if(flyFrames && freight.YardRole=="transporter")
            {
                var piston=cargo.FindModuleImplementing<ModuleRoboticServoPiston>();
                if(piston.servoIsLocked)
                {
                    cargo.vessel.ActionGroups.ToggleGroup(KSPActionGroup.Custom08);
                    double unlockBy=Planetarium.GetUniversalTime()+3;
                    while(piston.servoIsLocked && Planetarium.GetUniversalTime()<unlockBy) yield return new WaitForFixedUpdate();
                }
                var action=piston.Actions["ServoDisgageLockAction"];
                Need(!piston.servoIsLocked,$"Action group 8 did not unlock the tractor lift table: " +
                    $"group {action?.actionGroup}, enabled {action?.active}, group status {cargo.vessel.ActionGroups[KSPActionGroup.Custom08]}, " +
                    $"control {cargo.vessel.CurrentControlLevel}, packed {cargo.vessel.packed}, advanced {action?.advancedTweakable}/{GameSettings.ADVANCED_TWEAKABLES}, " +
                    $"servo {piston.isEnabled}, in list {BaseAction.CreateActionList(cargo.vessel.parts,KSPActionGroup.Custom08,0,false,true).Contains(action)}");
                SetLift(piston,.34f);
                var wheels=cargo.vessel.FindPartModulesImplementing<ModuleWheelBase>();
                double lowerBy=Planetarium.GetUniversalTime()+12;
                do { yield return new WaitForFixedUpdate(); }
                while((piston.currentExtension<.331f || wheels.Any(w=>!w.isGrounded)) && Planetarium.GetUniversalTime()<lowerBy);
                Need(wheels.Count==6 && wheels.All(w=>w.isGrounded),"Tractor freight lock is still supporting the wheels");
                yield return new WaitForSeconds(1);
            }
            cargo.vessel.ActionGroups.ToggleGroup(KSPActionGroup.Custom09);
            float until=Time.realtimeSinceStartup+8;
            while(cargo.vessel==carrier.vessel && Time.realtimeSinceStartup<until) yield return new WaitForFixedUpdate();
            Need(cargo.vessel!=carrier.vessel && carrier.vessel.FindPartModulesImplementing<ModuleEngines>().Count==4,
                "Stock cargo lock failed to release the complete payload from its four-engine yoke: "+freight.Key);
            if(flyFrames)
            {
                if(cargo.vessel.FindPartModulesImplementing<ModuleWheelBase>().Count>0)
                {
                    var upper=carrier.vessel.FindPartModulesImplementing<ModuleDockingNode>().Single();
                    var lower=cargo.vessel.FindPartModulesImplementing<ModuleDockingNode>()
                        .OrderBy(p=>Vector3.Distance(p.nodeTransform.position,upper.nodeTransform.position)).First();
                    double opened=Planetarium.GetUniversalTime();
                    foreach(double seconds in new[]{.5,2,5,10})
                    {
                        while(Planetarium.GetUniversalTime()-opened<seconds) yield return new WaitForFixedUpdate();
                        float gap=Vector3.Distance(lower.nodeTransform.position,upper.nodeTransform.position);
                        int wheels=cargo.vessel.FindPartModulesImplementing<ModuleWheelBase>().Count(w=>w.isGrounded);
                        Debug.Log(Tag+$"Freight at idle {freight.YardRole} {seconds:F1} s: port gap {gap:F3} m, " +
                            $"grounded wheels {wheels}, rigidbodies kinematic {cargo.rb.isKinematic}/{carrier.rb.isKinematic}, " +
                            $"brakes {cargo.vessel.ActionGroups[KSPActionGroup.Brakes]}, split {cargo.vessel!=carrier.vessel}");
                        if(freight.YardRole=="transporter" ? wheels==6 : gap>.20 && wheels==4) break;
                    }
                }
                yield return ParkFreightFrame(folder,freight.YardRole,carrier,cargo);
                GamePersistence.SaveGame("yard-parked-"+freight.YardRole,folder,SaveMode.OVERWRITE);
            }
            ledger=ActiveConstruction().Behaviours.OfType<SeasonTwoFlightLog>().Single();
            Need(YardProgress.Phases.Skip(1).All(p=>!ledger.Check(p)),"Releasing freight awarded a transport or permanent berth");
        }
    }

    static RaycastHit YardSoil(Vector3 point,Vector3 up,float depth)
    {
        // The local PQS quad is on layer 15. Layer 10 can be several metres
        // above it and gives a false penetration beside a tipped load.
        Need(Physics.Raycast(point+up*30,-up,out RaycastHit hit,depth+30,1<<15,QueryTriggerInteraction.Ignore),
            "No physical Mun terrain under "+point);
        return hit;
    }

    // Entry point for the isolated desktop runner. Restore stock save data and let
    // the same flight routines exercise the field without starting another game.
    public static IEnumerator RunYardSession(string checkpoint,string task)
    {
        string folder=Environment.GetEnvironmentVariable("FAM_YARD_SAVE") ?? "FAM Yard Unloading";
        if(task=="accept" || task=="field")
        {
            if(checkpoint.StartsWith("FAM Polar Test ",StringComparison.Ordinal) && checkpoint.All(c=>char.IsLetterOrDigit(c) || c==' '))
            {
                folder=checkpoint;
                Environment.SetEnvironmentVariable("FAM_YARD_SAVE",folder);
            }
            // Repeatable Mission Control acceptance in a separate disposable game.
            // Use the construction chapter's date so stock solar generation is observable.
            Need(folder.StartsWith("FAM Polar Test ",StringComparison.Ordinal) &&
                !File.Exists(Path.Combine(KSPUtil.ApplicationRootPath,"saves",folder,"persistent.sfs")),
                "A fresh field acceptance needs an unused isolated save");
            // The mission builder installs its menu-only scenario asynchronously.
            if(HighLogic.LoadedScene==GameScenes.MAINMENU) yield return new WaitForSecondsRealtime(6);
            var settings=GameParameters.GetDefaultParameters(Game.Modes.CAREER,GameParameters.Preset.Normal);
            settings.Difficulty.BypassEntryPurchaseAfterResearch=false;
            var fresh=GamePersistence.CreateNewGame(folder,Game.Modes.CAREER,settings,"Squad/Flags/default",GameScenes.SPACECENTER,EditorFacility.None);
            HighLogic.CurrentGame=fresh;
            GameEvents.onGameNewStart.Fire();
            fresh.Start();
            double deadline=Time.realtimeSinceStartup+80;
            while(HighLogic.LoadedScene!=GameScenes.SPACECENTER || !ContractSystem.loaded || ResearchAndDevelopment.Instance==null || SpaceCenter.Instance==null)
            {
                Need(Time.realtimeSinceStartup<deadline,"The test Career did not enter the space center");
                yield return null;
            }
            yield return new WaitForSecondsRealtime(1);
            Planetarium.SetUniversalTime(double.Parse(ExpansionTemplateState().GetValue("UT"),System.Globalization.CultureInfo.InvariantCulture));
            yield return new WaitForSecondsRealtime(2);
            var previousSortie=Environment.GetEnvironmentVariable("FAM_CAREER_SORTIE");
            try
            {
                Environment.SetEnvironmentVariable("FAM_CAREER_SORTIE","expansion");
                Check(true);
            }
            finally { Environment.SetEnvironmentVariable("FAM_CAREER_SORTIE",previousSortie); }
            var previousField=Environment.GetEnvironmentVariable("FAM_TEST_YARD_ASSEMBLY");
            try
            {
                if(task=="field") Environment.SetEnvironmentVariable("FAM_TEST_YARD_ASSEMBLY","1");
                yield return CheckIndividualFreight(task=="accept");
            }
            finally { Environment.SetEnvironmentVariable("FAM_TEST_YARD_ASSEMBLY",previousField); }
            yield break;
        }
        if(checkpoint=="current-flight" && task=="rig")
        {
            Need(HighLogic.LoadedSceneIsFlight && HighLogic.SaveFolder==folder,"No active field flight to inspect");
            yield return RigAndBuildYard(folder,ActiveConstruction().Behaviours.OfType<SeasonTwoFlightLog>().Single(),true);
            yield break;
        }
        var saved=GamePersistence.LoadGame(checkpoint,folder,true,false);
        Need(saved!=null,"Missing field checkpoint "+checkpoint);
        if(saved.Mode==Game.Modes.CAREER && (!HighLogic.LoadedSceneIsFlight || ContractSystem.Instance==null))
        {
            // Enter the Career through the Space Center, as Resume Saved does. Loading
            // straight from Main Menu into flight can drop the Career scenario modules.
            HighLogic.SaveFolder=folder;
            saved.startScene=GameScenes.SPACECENTER;
            HighLogic.CurrentGame=saved;
            saved.Start();
            float until=Time.realtimeSinceStartup+80;
            while(HighLogic.LoadedScene!=GameScenes.SPACECENTER || !ContractSystem.loaded || SpaceCenter.Instance==null)
            {
                Need(Time.realtimeSinceStartup<until,"Career Space Center failed to load "+checkpoint);
                yield return null;
            }
            saved=GamePersistence.LoadGame(checkpoint,folder,true,false);
        }
        else if(!HighLogic.LoadedSceneIsFlight)
        {
            HighLogic.SaveFolder=folder;
            HighLogic.CurrentGame=saved;
            GamePersistence.UpdateScenarioModules(saved);
            GameEvents.onGameStateCreated.Fire(saved);
        }
        string focus=task=="survey-falcon" ? "famLMAscent" :
            task=="survey-rescue" ? "famLSAMRescueCab" :
            task.StartsWith("survey-",StringComparison.Ordinal) || task=="s1-polar-landing" ? "famJamestown" :
            task=="hall" ? "famExpansionHall" : "famExpansionTransporter";
        var ship=saved.flightState.protoVessels.Single(v=>v.protoPartSnapshots.Any(p=>p.partName==focus));
        yield return Focus(saved,ship.vesselID);
        if(task=="s1-polar-landing")
        {
            yield return LandSeasonOneJamestown(folder);
            yield break;
        }
        if(task=="rover-demo")
        {
            yield return DrivePolarTractor(folder);
            yield break;
        }
        if(task=="hall-pickup")
        {
            yield return new WaitForSeconds(3);
            yield return DriveUnderLandedHall(folder);
            yield break;
        }
        if(task=="probe-panel")
        {
            yield return new WaitForSeconds(3);
            LogPolarPanel(FlightGlobals.ActiveVessel.FindPartModulesImplementing<ModuleDeployableSolarPanel>().Single());
            yield break;
        }
        if(task.StartsWith("survey-",StringComparison.Ordinal))
        {
            yield return SurveyJamestown(folder,task);
            yield break;
        }
        if(task=="field-hardware")
        {
            yield return new WaitForSeconds(12);
            var frames=FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts)
                .Where(p=>p.partInfo.name=="famYardFreightLander").ToArray();
            Need(frames.Length==8,"The packaged field did not unpack eight freight frames");
            int good=0;
            foreach(var frame in frames)
            {
                var v=frame.vessel;
                var up=v.GetWorldPos3D()-v.mainBody.position;
                double tilt=Vector3d.Angle(frame.transform.up,up);
                CheckFreightShoes(frame,false);
                var engines=v.FindPartModulesImplementing<ModuleEngines>().Where(e=>HallType(e.part,"liquidEngineMini_v2")).ToArray();
                Need(engines.Length==4,"Missing installed freight Sparks");
                foreach(var engine in engines) CheckFreightExhaust(engine);
                if(v.Landed && tilt<3 && v.srfSpeed<.2)good++;
                Debug.Log(Tag+$"Loaded field {v.vesselName}, tilt {tilt:F3}, speed {v.srfSpeed:F4}, four clear exhausts");
            }
            Need(good==frames.Length,$"Only {good} of {frames.Length} loaded freight frames settled upright");
            yield break;
        }
        if(task=="suspension")
        {
            double start=Planetarium.GetUniversalTime();
            foreach(double sample in new[]{0,.25,.5,1,2,4,8})
            {
                while(Planetarium.GetUniversalTime()-start<sample) yield return new WaitForFixedUpdate();
                foreach(var unit in ActiveConstruction().Behaviours.OfType<FlightFixture>()
                        .Where(f=>f.YardRole=="hoist" || f.YardRole=="transporter"))
                {
                    var frame=YardCrewPart(unit.PartId("famYardFreightLander"));
                    var cargo=YardCrewPart(unit.CargoId);
                    var wheels=cargo.vessel.FindPartModulesImplementing<ModuleWheelBase>();
                    var up=(Vector3)(cargo.vessel.GetWorldPos3D()-cargo.vessel.mainBody.position).normalized;
                    var piston=cargo.FindModuleImplementing<ModuleRoboticServoPiston>();
                    Debug.Log(Tag+$"Yard suspension {unit.YardRole} at {sample:F2}s, root tilt {Vector3.Angle(cargo.transform.up,up):F2}, "+
                        $"yoke local {cargo.transform.InverseTransformPoint(frame.transform.position).ToString("F3")}, piston {piston.currentExtension:F3}/{piston.targetExtension:F3}, "+
                        $"speed {cargo.vessel.srfSpeed:F2}, frame speed {(frame.rb.velocity-cargo.rb.velocity).magnitude:F2}, contact/compression "+
                        string.Join(", ",wheels.Select(w=>$"{w.isGrounded}/{w.part.FindModuleImplementing<ModuleWheels.ModuleWheelSuspension>()?.suspCompression:F2}")));
                    CheckFreightShoes(frame,false);
                }
            }
            yield break;
        }
        if(task=="inspect-hitch")
        {
            var tractor=YardPart("famExpansionTransporter");
            var jib=YardPart("famExpansionHoist");
            yield return new WaitForSeconds(5);
            YardHitchHeight(tractor,jib);
            YardFreightDiagnostics.Record(tractor,jib,false);
            yield break;
        }
        yield return new WaitForSeconds(3);
        var flight=ActiveConstruction();
        var ledger=flight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        if(task=="inspect")
        {
            foreach(var freight in flight.Behaviours.OfType<FlightFixture>().Where(f=>f.YardRole!=null))
            {
                var lander=YardCrewPart(freight.PartId("famYardFreightLander"));
                CheckFreightShoes(lander,false);
            }
            foreach(var panel in FlightGlobals.VesselsLoaded.SelectMany(v=>v.FindPartModulesImplementing<ModuleDeployableSolarPanel>())
                    .GroupBy(p=>p.part.partInfo.name))
            {
                var unit=panel.First();
                Debug.Log(Tag+$"Yard solar {panel.Key}, count {panel.Count()}, state {unit.deployState}, flow {unit.flowRate:F3}, "+
                    $"sun sensor {unit.part.FindModelTransform(unit.raycastTransformName)!=null}, animations "+
                    string.Join(", ",unit.GetComponentsInChildren<Animation>().Select(a=>a.name).Distinct().ToArray()));
            }
        }
        else if(task=="hall") yield return LandYardHall(folder,ledger);
        else if(task=="frames")
        {
            yield return UnloadYardFrames(folder,true);
            GamePersistence.SaveGame("construction-frames-parked",folder,SaveMode.OVERWRITE);
        }
        else if(task.StartsWith("frame-",StringComparison.Ordinal)) yield return UnloadYardFrames(folder,true,task.Substring(6));
        else if(task=="cargo-frames")
        {
            foreach(var role in YardProgress.Roles.Where(r=>r!="hall"))
                yield return UnloadYardFrames(folder,true,role);
        }
        else if(task=="crew") yield return VacateYardJunction(folder);
        else if(task=="rig" || task=="build" || task=="first-berth")
            yield return RigAndBuildYard(folder,ledger,task=="rig",task=="first-berth" ? "passage" : null);
        else if(task=="commission") yield return CommissionFieldYard(folder,ledger);
        else throw new ArgumentException("Unknown Jamestown field task "+task);
    }

    static void CheckFreightShoes(Part carrier,bool enforce=true)
    {
        var up=(Vector3)(carrier.vessel.GetWorldPos3D()-carrier.vessel.mainBody.position).normalized;
        var shoes=carrier.GetComponentsInChildren<BoxCollider>()
            .Where(s=>s.name.StartsWith("Landing shoe",StringComparison.Ordinal) && s.GetComponentInParent<Part>()==carrier).ToArray();
        Need(shoes.Length==4,"Freight lander must expose all four physical shoe colliders");
        float low=float.MaxValue,high=float.MinValue;
        string terrain="";
        foreach(var shoe in shoes)
        {
            foreach(float x in new[]{-.5f,.5f})
            foreach(float z in new[]{-.5f,.5f})
            {
                var foot=shoe.transform.TransformPoint(shoe.center+Vector3.Scale(shoe.size,new Vector3(x,-.5f,z)));
                var ground=YardSoil(foot,up,30);
                float gap=Vector3.Dot(foot-ground.point,up);
                low=Math.Min(low,gap); high=Math.Max(high,gap);
                terrain=ground.collider.name+" layer "+ground.collider.gameObject.layer;
            }
        }
        Debug.Log(Tag+$"{carrier.vessel.vesselName}: four ground shoes {low:F3} to {high:F3} m, terrain {terrain}, tilt {Vector3.Angle(carrier.transform.up,up):F1} degrees");
        if(enforce) Need(Math.Max(Math.Abs(low),Math.Abs(high))<.13f,"Freight frame floating or buried after unpacking "+carrier.vessel.vesselName);
    }

    // Sample the widening 20-degree exhaust at the outer 3-degree gimbal limit.
    // The exported mesh sweep also bounds the volume between these physics rays.
    static void CheckFreightExhaust(ModuleEngines engine)
    {
        var bell=engine.thrustTransforms.Single();
        for(int ring=0;ring<=3;ring++)
        {
            float band=ring/3f;
            for(int i=0;i<(ring==0?1:24);i++)
            {
                float phase=2*Mathf.PI*i/24;
                var outward=Mathf.Cos(phase)*bell.right+Mathf.Sin(phase)*bell.up;
                var axis=(bell.forward+outward*(band*Mathf.Tan(23*Mathf.Deg2Rad))).normalized;
                var origin=bell.position+outward*(band*.271f);
                foreach(var hit in Physics.RaycastAll(origin,axis,13.55f,~(1<<15),QueryTriggerInteraction.Ignore))
                {
                    var component=hit.collider.GetComponentInParent<Part>();
                    Need(component==null || component==engine.part || component.vessel!=engine.vessel,
                        $"Spark on {engine.vessel.vesselName} exhaust crosses {component?.partInfo.name} / {hit.collider.name} at {hit.distance:F3} m");
                }
            }
        }
    }

    static void YardStand(string role,out double lat,out double lon)
    {
        var stands=ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath,"GameData/FAMCampaignTest/YardStands.cfg"))
            .GetNode("FAM_YARD_TEST_STANDS").GetNodes("STAND");
        var stand=stands.Single(s=>s.GetValue("role")==role);
        var home=YardPart("famJamestown").vessel;
        double degree=180/Math.PI/home.mainBody.Radius;
        lat=home.latitude+double.Parse(stand.GetValue("north"),System.Globalization.CultureInfo.InvariantCulture)*degree;
        lon=home.longitude+double.Parse(stand.GetValue("east"),System.Globalization.CultureInfo.InvariantCulture)*degree/Math.Cos(home.latitude*Math.PI/180);
    }

    // Test pilot in the isolated Career only. All movement is from stock engine thrust
    // and attitude controls. The cargo and its original flight IDs stay in place.
    static IEnumerator ParkFreightFrame(string folder,string role,Part carrier,Part cargo)
    {
        var vessel=carrier.vessel;
        var body=vessel.mainBody;
        YardStand(role,out double lat,out double lon);
        int cargoParts=cargo.vessel.parts.Count,frameParts=vessel.parts.Count;
        double cargoLat=body.GetLatitude(cargo.transform.position),cargoLon=body.GetLongitude(cargo.transform.position);
        double launchLat=body.GetLatitude(carrier.transform.position),launchLon=body.GetLongitude(carrier.transform.position);
        var framePort=vessel.FindPartModulesImplementing<ModuleDockingNode>().Single();
        var cargoPort=cargo.vessel.FindPartModulesImplementing<ModuleDockingNode>()
            .OrderBy(p=>Vector3.Distance(p.nodeTransform.position,framePort.nodeTransform.position)).First();
        double cargoHeight() {
            var up=(Vector3)(cargo.transform.position-body.position).normalized;
            return Vector3.Dot(cargo.transform.position-YardSoil(cargo.transform.position,up,120).point,up);
        }
        double cargoDrift() => SeasonTwoFlightLog.SurfaceRange(body.Radius,cargoLat,cargoLon,
            body.GetLatitude(cargo.transform.position),body.GetLongitude(cargo.transform.position));
        double fuel=Total(vessel,"LiquidFuel");
        double ready=Planetarium.GetUniversalTime()+6, nextSwitch=0;
        do {
            if(FlightGlobals.ActiveVessel!=vessel && Planetarium.GetUniversalTime()>=nextSwitch)
            {
                FlightGlobals.SetActiveVessel(vessel);
                nextSwitch=Planetarium.GetUniversalTime()+1;
            }
            yield return new WaitForFixedUpdate();
        } while((FlightGlobals.ActiveVessel!=vessel || vessel.packed || !vessel.IsControllable) && Planetarium.GetUniversalTime()<ready);
        if(FlightGlobals.ActiveVessel!=vessel || vessel.packed)
        {
            // A nearby-vessel switch can remain locked after the previous frame lands.
            // Starting the saved flight from Tracking Station selects the same released parts.
            uint frameId=carrier.flightID,cargoId=cargo.flightID;
            string save="yard-switch-"+role;
            HallSnapshot(folder,save);
            yield return Focus(GamePersistence.LoadGame(save,folder,true,false),vessel.id);
            carrier=YardCrewPart(frameId);
            cargo=YardCrewPart(cargoId);
            vessel=carrier.vessel;
            body=vessel.mainBody;
            framePort=vessel.FindPartModulesImplementing<ModuleDockingNode>().Single();
            cargoPort=cargo.vessel.FindPartModulesImplementing<ModuleDockingNode>()
                .OrderBy(p=>Vector3.Distance(p.nodeTransform.position,framePort.nodeTransform.position)).First();
        }
        var engines=vessel.FindPartModulesImplementing<ModuleEngines>();
        carrier.FindModuleImplementing<ModuleCommand>().MakeReference();
        Need(FlightGlobals.ActiveVessel==vessel && !vessel.packed && vessel.IsControllable && engines.Count==4 && engines.All(e=>!e.EngineIgnited),
            $"Cold, controllable frame needed for {role}: active={FlightGlobals.ActiveVessel==vessel}, packed={vessel.packed}, "+
            $"control={vessel.IsControllable}/{vessel.CurrentControlLevel}, EC {Total(vessel,"ElectricCharge"):F2}, "+
            $"Sparks {engines.Count}/{engines.Count(e=>e.EngineIgnited)} ignited");
        vessel.Autopilot.Disable();
        vessel.ActionGroups.SetGroup(KSPActionGroup.SAS,false);
        FlightInputHandler.state.mainThrottle=0;
        float throttle=0;
        Vector3 stick=Vector3.zero;
        FlightInputCallback pilot=s=>{s.mainThrottle=throttle;s.pitch=stick.x;s.roll=stick.y;s.yaw=stick.z;};
        vessel.OnFlyByWire+=pilot;
        double start=Planetarium.GetUniversalTime(),lastDown=0,nextReading=start;
        bool clear=false,descending=false;
        var launchUp=(Vector3)(carrier.transform.position-body.position).normalized;
        float initialSeparation=Vector3.Dot(carrier.transform.position-cargo.transform.position,launchUp);
        double initialCargoHeight=cargoHeight(),maxCargoRise=0;
        try
        {
            vessel.ActionGroups.ToggleGroup(KSPActionGroup.Custom01);
            yield return new WaitForFixedUpdate();
            Need(engines.All(e=>e.EngineIgnited),"Action group 1 failed to light all four empty-frame Sparks");
            while(true)
            {
                Need(vessel.state!=Vessel.State.DEAD && Planetarium.GetUniversalTime()-start<150,"Flyaway timed out: "+role);
                var radial=(vessel.GetWorldPos3D()-body.position).normalized;
                var up=(Vector3)radial;
                var soil=YardSoil(carrier.transform.position,up,120);
                // The four feet lie 3.05 m below the yoke root. This centre reading
                // controls altitude; each actual shoe is checked after touchdown.
                double height=Vector3.Dot(carrier.transform.position-soil.point,up)-3.05;
                var rise=Vector3.Dot(carrier.transform.position-cargo.transform.position,up)-initialSeparation;
                var cargoRise=cargoHeight()-initialCargoHeight;
                maxCargoRise=Math.Max(maxCargoRise,cargoRise);
                if(rise>7) clear=true;
                var target=clear ? body.GetWorldSurfacePosition(lat,lon,vessel.altitude) :
                    body.GetWorldSurfacePosition(launchLat,launchLon,vessel.altitude);
                var offset=Vector3d.Exclude(radial,target-(Vector3d)carrier.transform.position);
                var horizontal=Vector3d.Exclude(radial,vessel.srf_velocity);
                if(clear && offset.magnitude<.85 && horizontal.magnitude<.45) descending=true;
                double desiredDown=descending ? -Math.Min(1.3,.25+.16*Math.Max(0,height)) :
                    Math.Max(-1.3,Math.Min(3.0,.62*(9-height)));
                if(descending && vessel.Landed) break;
                lastDown=vessel.verticalSpeed;
                double gravity=body.gravParameter/Math.Pow(body.Radius+vessel.altitude,2);
                var wanted=Vector3.ClampMagnitude((Vector3)offset*.3f,clear ? 1.8f : .6f);
                var lateral=Vector3.ClampMagnitude((wanted-(Vector3)horizontal)*.75f,clear ? .52f : .20f);
                if(descending && height<1.6) lateral*=Mathf.Clamp01((float)(height-.25)/1.35f);
                var force=radial*Math.Max(.3,gravity+(desiredDown-vessel.verticalSpeed)*1.1)+lateral;
                stick=FlightAttitude.Stick(vessel,force,false);
                double thrust=engines.Sum(e=>e.maxThrust*e.thrustPercentage/100.0*
                    Math.Max(.05,Vector3.Dot(-e.thrustTransforms[0].forward,carrier.transform.up)));
                throttle=Mathf.Clamp01((float)(force.magnitude*vessel.GetTotalMass()/thrust));
                if(Planetarium.GetUniversalTime()>=nextReading)
                {
                    if(nextReading<=start+6) YardFreightDiagnostics.Record(carrier,cargo,true);
                    Debug.Log(Tag+$"Yoke {role} at {Planetarium.GetUniversalTime()-start:F1}s / {vessel.CurrentControlLevel}: " +
                        $"AGL {height:F2}, rise {rise:F2}, range {offset.magnitude:F2}, clear {clear}, " +
                        $"speed {vessel.verticalSpeed:F2}/{horizontal.magnitude:F2}, throttle {throttle:F3}/{vessel.ctrlState.mainThrottle:F3}, " +
                        $"stock engine {engines.Sum(e=>e.finalThrust):F2} kN, LF {Total(vessel,"LiquidFuel"):F1}, " +
                        $"cargo {cargo.vessel.situation} +{cargoRise:F2} m/{cargoDrift():F2} m drift, " +
                        $"ports {framePort.state}/{cargoPort.state}, gap {Vector3.Distance(framePort.nodeTransform.position,cargoPort.nodeTransform.position):F2} m, " +
                        $"same ship {cargo.vessel==carrier.vessel}, frame mass {vessel.GetTotalMass():F2} t");
                    nextReading+=6;
                }
                yield return new WaitForFixedUpdate();
            }
        }
        finally
        {
            vessel.OnFlyByWire-=pilot;
            FlightInputHandler.state.mainThrottle=0;
            vessel.ctrlState.mainThrottle=0;
        }
        foreach (var engine in engines) engine.Shutdown();
        double settledBy=Planetarium.GetUniversalTime()+35, rest=0;
        do {
            double previous=Planetarium.GetUniversalTime();
            yield return new WaitForFixedUpdate();
            rest=vessel.Landed && vessel.srfSpeed<.10 && carrier.rb.angularVelocity.magnitude<.03 && cargo.vessel.Landed
                ? rest+Planetarium.GetUniversalTime()-previous : 0;
        } while(rest<3 && Planetarium.GetUniversalTime()<settledBy);
        double miss=SeasonTwoFlightLog.Distance(vessel,lat,lon);
        Need(clear && miss<2 && lastDown>=-1.6 && rest>=3 &&
             cargo.vessel!=vessel && cargo.vessel.Landed && cargo.vessel.parts.Count==cargoParts && vessel.parts.Count==frameParts &&
             cargoDrift()<.65 && maxCargoRise<.25 &&
             Total(vessel,"LiquidFuel")>0 && Total(vessel,"LiquidFuel")<fuel,
             $"Incomplete flyaway {role}: clear={clear}, stand miss={miss:F2} m, vertical speed={lastDown:F2}, " +
             $"frame={vessel.situation}/{vessel.srfSpeed:F2} m/s/{vessel.parts.Count} of {frameParts} parts, " +
             $"cargo={cargo.vessel.situation}/{cargo.vessel.parts.Count} of {cargoParts} parts/" +
             $"{cargoDrift():F2} m drift, {maxCargoRise:F2} m lifted, LF={Total(vessel,"LiquidFuel"):F1}/{fuel:F1}");
        CheckFreightShoes(carrier);
        Debug.Log(Tag+$"{role} flew clear and parked {miss:F2} m from its stand, touchdown {lastDown:F2} m/s; {Total(vessel,"LiquidFuel"):F2} LF left.");
    }

    static ConfiguredContract ActiveConstruction() => ContractSystem.Instance.Contracts.OfType<ConfiguredContract>()
        .Single(c=>c.subType=="FAMS2JamestownExpansion" && c.ContractState==Contract.State.Active);
    static Part YardPart(string kind) => FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).Single(p=>p.partInfo.name==kind);
    static ModuleDockingNode YardPort(Part host,string side) =>
        host.FindAttachNode(side).attachedPart.FindModuleImplementing<ModuleDockingNode>();
    static ModuleDockingNode HullPort(Part hull,string side) => YardPort(hull.FindAttachNode(side).attachedPart,"top");
    static float SurfaceRoll(ModuleDockingNode moving, ModuleDockingNode target)
    {
        var a=moving.nodeTransform; var b=target.nodeTransform;
        var global=(Vector3)(target.vessel.GetWorldPos3D()-target.vessel.mainBody.position).normalized;
        if (Math.Abs(Vector3.Dot(global,a.forward))>.8) global=target.vessel.rootPart.transform.forward;
        var horizontal=Quaternion.LookRotation(-b.forward,Vector3.ProjectOnPlane(global,b.forward)) *
                       Quaternion.Inverse(Quaternion.LookRotation(a.forward,Vector3.ProjectOnPlane(global,a.forward)));
        var closest=horizontal*a.up;
        return Vector3.SignedAngle(b.up,closest,b.forward);
    }

    // The flown descent is a separate native hardware test. This repeatable Career regression
    // moves only the genuinely separated vehicle to the same surface, preserving all CC flight IDs.
    static Game ConstructionYard(string save,Guid hallId,Guid worksId)
    {
        string folder=Path.Combine(KSPUtil.ApplicationRootPath,"saves",save);
        var saved=ConfigNode.Load(Path.Combine(folder,"construction-cradle-released.sfs"));
        var state=saved.GetNode("GAME").GetNode("FLIGHTSTATE");
        var vessels=state.GetNodes("VESSEL");
        var hall=vessels.Single(n=>Guid.Parse(n.GetValue("pid"))==hallId);
        var truck=vessels.Single(n=>n.GetNodes("PART").Any(p=>p.GetValue("name")=="famExpansionTransporter"));
        var works=FlightGlobals.FindVessel(worksId);
        var habitat=SeasonTwoFlightLog.HistoricOutpost(FlightGlobals.Vessels.SelectMany(CareerPart.On).ToList());
        Need(works!=null && works.loaded && works.Landed && works==FlightGlobals.ActiveVessel &&
             habitat!=null && habitat.Vessel.mainBody==works.mainBody,"Load the works beside the historic habitat before placing the regression rig");
        var mun=works.mainBody;
        ExpansionSite.SurfaceLocation(habitat,out double baseLat,out double baseLon);
        var chart=JamestownSite.Current.Near(mun.Radius,baseLat,baseLon);
        var pad=(chart ?? JamestownSite.Current).Pads["hall"];
        JamestownSite.Offset(mun.Radius,baseLat,baseLon,pad.East,pad.North,out double hallLat,out double hallLon);
        float heading=(float)(chart!=null ? chart.Heading-180 : ExpansionSite.YardHeading(habitat));
        var invariant=System.Globalization.CultureInfo.InvariantCulture;
        double ut=double.Parse(state.GetValue("UT"),invariant);

        double Place(ConfigNode vessel,double lat,double lon,double referenceHeight)
        {
            double pqs=mun.pqsController.GetSurfaceHeight(mun.GetRelSurfaceNVector(lat,lon))-mun.Radius;
            var point=mun.GetWorldSurfacePosition(lat,lon,pqs);
            var up=(Vector3)(point-mun.position).normalized;
            var soil=YardSoil((Vector3)point,up,60);
            var east=Vector3.Cross(up,mun.transform.up).normalized;
            var north=Vector3.Cross(east,up);
            var normal=new Vector3(Vector3.Dot(soil.normal,east),Vector3.Dot(soil.normal,up),Vector3.Dot(soil.normal,north));
            Need(normal.y>0,"The construction regression pickup needs an upward-facing terrain contact");
            double ground=mun.GetAltitude(soil.point),height=referenceHeight/normal.y,altitude=ground+height;
            var pose=ExpansionSite.SurfaceRotation(lat,lon,0)*Quaternion.FromToRotation(Vector3.up,normal)*
                     Quaternion.AngleAxis(heading,Vector3.up);
            vessel.SetValue("lat",lat.ToString("R",invariant));
            vessel.SetValue("lon",lon.ToString("R",invariant));
            vessel.SetValue("alt",altitude.ToString("R",invariant));
            vessel.SetValue("hgt",height.ToString("R",invariant));
            vessel.SetValue("rot",KSPUtil.WriteQuaternion(pose));
            vessel.SetValue("nrm","0,1,0");
            vessel.SetValue("sit","LANDED");
            vessel.SetValue("landed",true);
            vessel.SetValue("splashed",false);
            vessel.SetValue("skipGroundPositioning",false);
            vessel.SetValue("prst",false);
            double spinSinceSave=(Planetarium.GetUniversalTime()-ut)*360/mun.rotationPeriod;
            var centre=mun.GetWorldSurfacePosition(lat,lon-spinSinceSave,altitude);
            var orbit=new Orbit();
            orbit.UpdateFromStateVectors((centre-mun.position).xzy,mun.getRFrmVel(centre).xzy,mun,ut);
            vessel.RemoveNodes("ORBIT");
            new OrbitSnapshot(orbit).Save(vessel.AddNode("ORBIT"));
            Debug.Log(Tag+$"Regression {vessel.GetValue("name")}: {lat:F7}, {lon:F7}, ground {ground:F2} m, heading {heading:F1}°, slope {Vector3.Angle(normal,Vector3.up):F2}°");
            return ground;
        }

        double hallGround=Place(hall,hallLat,hallLon,1.85);
        // The hull has an open aisle along local Z. Stage outside its +Z end with
        // the tractor's forward control point (-Z) facing the underside pickup.
        double yaw=heading*Math.PI/180;
        JamestownSite.Offset(mun.Radius+hallGround,hallLat,hallLon,14*Math.Sin(yaw),14*Math.Cos(yaw),out double truckLat,out double truckLon);
        Place(truck,truckLat,truckLon,.63);
        saved.Save(Path.Combine(folder,"construction-yard.sfs"));
        return GamePersistence.LoadGame("construction-yard",save,true,false);
    }

    static void SetLift(ModuleRoboticServoPiston lift,float target)
    {
        lift.DisengageServoLock();
        var slider=lift.Fields["targetExtension"];
        var previous=slider.GetValue(lift);
        slider.SetValue(target,lift);
        slider.uiControlFlight.onFieldChanged?.Invoke(slider,previous);
    }

    static IEnumerator CheckHallHandling(SeasonTwoFlightLog ledger, string save)
    {
        var mover=YardPart("famExpansionTransporter");
        var hall=YardPart("famExpansionHall");
        var lift=mover.FindModuleImplementing<ModuleRoboticServoPiston>();
        var hook=YardPort(mover,"top");var socket=YardPort(YardPart("famExpansionFrame"),"pickup");
        FlightGlobals.SetActiveVessel(mover.vessel);
        yield return new WaitForSeconds(3);
        mover.vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        float timeout;
        if (hook.otherNode!=socket)
        {
            // Begin at the last 21 cm of the measured approach. Allow stock magnetic capture
            // and the live hydraulic piston to choose the final aligned pose under gravity.
            var up=(hall.vessel.GetWorldPos3D()-hall.vessel.mainBody.position).normalized;
            var align=(Vector3d)(socket.nodeTransform.position-hook.nodeTransform.position)-up*.21;
            mover.vessel.SetPosition(mover.vessel.GetWorldPos3D()+align,false);
            foreach (var piece in mover.vessel.parts) if (piece.rb!=null) {
                piece.rb.velocity=hall.rb.velocity;piece.rb.angularVelocity=hall.rb.angularVelocity;
            }
            Physics.SyncTransforms();
            yield return new WaitForSeconds(.4f);
            Debug.Log(Tag+$"Resting pickup gap {Vector3.Distance(hook.nodeTransform.position,socket.nodeTransform.position):F3} m, axis cosine {Vector3.Dot(hook.nodeTransform.forward,socket.nodeTransform.forward):F3}, {hook.state}/{socket.state}");
            SetLift(lift,.21f);
            timeout=Time.realtimeSinceStartup+26;
            while (hook.vessel!=socket.vessel && Time.realtimeSinceStartup<timeout) yield return new WaitForFixedUpdate();
            Need(hook.otherNode==socket && socket.otherNode==hook && hook.vessel==socket.vessel,
                $"The real stock pickup did not capture: {hook.state}/{socket.state}, stroke {lift.currentExtension:F3}, gap {Vector3.Distance(hook.nodeTransform.position,socket.nodeTransform.position):F3} m");
        }
        Need(!ledger.Check("CarryHall"),"Pickup alone counted as carrying the power hall");
        SetLift(lift,.37f);
        yield return new WaitForSeconds(9);
        Debug.Log(Tag+$"Loaded stock lift at {lift.currentExtension:F3} of {lift.targetExtension:F3} m; hall {hall.vessel.situation}, {hall.vessel.srfSpeed:F2} m/s; batteries {Total(mover.vessel,"ElectricCharge"):F2} EC");
        GamePersistence.SaveGame("construction-rig-raised",save,SaveMode.OVERWRITE);
        Need(lift.currentExtension>=.29f,"The stock lift failed to reach commanded loaded height");
        Need(!ledger.Check("CarryHall"),"A stationary or settling lift received hauling credit without a wheel command");
        var before=hall.vessel.mainBody.GetRelSurfaceNVector(hall.vessel.latitude,hall.vessel.longitude);
        Guid rig=mover.vessel.id;
        GamePersistence.SaveGame("construction-picked-up",save,SaveMode.OVERWRITE);
        yield return Focus(GamePersistence.LoadGame("construction-picked-up",save,true,false),rig);
        var flight=ActiveConstruction();
        ledger=flight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        mover=YardPart("famExpansionTransporter");hall=YardPart("famExpansionHall");
        lift=mover.FindModuleImplementing<ModuleRoboticServoPiston>();
        hook=YardPort(mover,"top");socket=YardPort(YardPart("famExpansionFrame"),"pickup");
        Need(hook.otherNode==socket && lift.currentExtension>=.27f && !ledger.Check("CarryHall"),"The loaded rig lost its joint, actual lift or carry origin");
        var command=mover.FindModuleImplementing<ModuleCommand>();
        command.SetControlPoint("forward");
        command.MakeReference();
        mover.vessel.Autopilot.Disable();
        mover.vessel.ActionGroups.SetGroup(KSPActionGroup.SAS,false);
        mover.vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        yield return new WaitForFixedUpdate();
        mover.vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
        var driven=mover.vessel;
        FlightInputCallback drive=controls=>{controls.wheelThrottle=Mathf.Clamp((.45f-(float)driven.srfSpeed)*1.4f,-.3f,.6f);controls.wheelSteer=0;};
        driven.OnFlyByWire+=drive;
        timeout=Time.realtimeSinceStartup+24;
        float sample=0;
        while (!ledger.Check("CarryHall") && Time.realtimeSinceStartup<timeout)
        {
            if (Time.realtimeSinceStartup>sample) {
                sample=Time.realtimeSinceStartup+4;
                var wheel=driven.FindPartModulesImplementing<ModuleWheels.ModuleWheelMotor>().First();
                var brake=wheel.part.FindModuleImplementing<ModuleWheels.ModuleWheelBrakes>();
                Debug.Log(Tag+$"Haul input {driven.ctrlState.wheelThrottle:F2}, stock brake {brake.brakeInput:F2}, motor {wheel.motorEnabled}, {driven.CurrentControlLevel}, speed {driven.srfSpeed:F2} m/s");
            }
            yield return new WaitForFixedUpdate();
        }
        driven.OnFlyByWire-=drive;
        driven.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        var after=hall.vessel.mainBody.GetRelSurfaceNVector(hall.vessel.latitude,hall.vessel.longitude);
        Debug.Log(Tag+$"Stock transporter and hall moved {Vector3d.Angle(before,after)*Math.PI/180*hall.vessel.mainBody.Radius:F1} m, lift {lift.currentExtension:F3} m, speed {driven.srfSpeed:F2} m/s, charge {Total(driven,"ElectricCharge"):F2}");
        Need(ledger.Check("CarryHall"),"The six-wheel truck did not move its captured, raised frame by three metres");
        GamePersistence.SaveGame("construction-hall-carried",save,SaveMode.OVERWRITE);
        yield return BerthAndCommission(save);
    }

    static IEnumerator BerthAndCommission(string save)
    {
        var flight=ActiveConstruction();
        var ledger=flight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        var mover=YardPart("famExpansionTransporter");var hall=YardPart("famExpansionHall");
        var hook=YardPort(mover,"top");var socket=YardPort(YardPart("famExpansionFrame"),"pickup");
        Need(hook.otherNode==socket && ledger.Check("CarryHall") && !ledger.Check("DockHall"),"The haul checkpoint lost its registered pickup");
        // Set the hall on its own frame before posing the remaining pressure-port approach;
        // moving a live wheel suspension between two different slopes can destroy its stock bogies.
        var lift=mover.FindModuleImplementing<ModuleRoboticServoPiston>();
        SetLift(lift,.21f);
        yield return new WaitForSeconds(6);
        var release=new[]{hook.Events["Undock"],socket.Events["Undock"]}.FirstOrDefault(e=>e!=null && e.active);
        Need(release!=null,"The settled frame and transporter have no stock Undock action");
        release.Invoke();
        SetLift(lift,0);
        yield return new WaitForSeconds(1);
        Need(mover.vessel!=hall.vessel,"Undocking did not free the transporter");
        var inner=YardPort(hall,"west"); var outer=YardPort(YardPart("famExpansionCollar"),"east");
        FlightGlobals.SetActiveVessel(hall.vessel);
        yield return new WaitForFixedUpdate();
        yield return DockTo(inner,outer,SurfaceRoll(inner,outer));
        float waiting=Time.realtimeSinceStartup+15;
        while (!ledger.Check("DockHall") && Time.realtimeSinceStartup<waiting) yield return new WaitForFixedUpdate();
        GamePersistence.SaveGame("construction-berth-arrival",save,SaveMode.OVERWRITE);
        Need(ledger.Check("DockHall") && !ledger.Check("CommissionBase"),"Hall berth or dispatch gate failed");
        GamePersistence.SaveGame("construction-both-joined",save,SaveMode.OVERWRITE);
        yield return FinishSite(save);
    }

    static IEnumerator FinishSite(string save)
    {
        var flight=ActiveConstruction();
        var ledger=flight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        var hall=YardPart("famExpansionHall");
        var inner=YardPort(hall,"west"); var outer=YardPort(YardPart("famExpansionCollar"),"east");
        Need(inner.otherNode==outer && ledger.Check("DockHall") && ledger.Check("CarryHall"),"The field-joined save lost a berth or its hauling receipt");
        var crew=YardPart("famJamestown");
        var staff=crew.protoModuleCrew.Take(2).ToArray();
        Need(staff.Length==2,"Historic habitat lost construction crew");
        foreach (var room in new[]{hall,YardPart("famExpansionLab")})
        {
            var member=crew.protoModuleCrew[0];
            crew.RemoveCrewmember(member);room.AddCrewmember(member);
        }
        Need(!ledger.Check("CommissionBase"),"Connected wheel assemblies counted as cleared construction equipment");
        var works=YardPart("famExpansionJunction").vessel;
        var brackets=works.FindPartModulesImplementing<ModuleAnchoredDecoupler>()
            .Where(d=>d.part.partInfo.name=="radialDecoupler").ToArray();
        Need(brackets.Length==6 && !ledger.Check("CommissionBase"),"Temporary bogie ledger lost its six brackets");
        works.ActionGroups.ToggleGroup(KSPActionGroup.Custom08);
        float timeout=Time.realtimeSinceStartup+20;
        while (!ledger.Check("CommissionBase") && Time.realtimeSinceStartup<timeout) yield return new WaitForFixedUpdate();
        Need(ledger.Check("CommissionBase"),"The staffed, pressurized and electrically powered base did not commission");
        timeout=Time.realtimeSinceStartup+9;
        while (flight.ContractState!=Contract.State.Completed && Time.realtimeSinceStartup<timeout) yield return new WaitForFixedUpdate();
        Need(flight.ContractState==Contract.State.Completed && flight.AllParameters.All(p=>p.State==ParameterState.Complete),
            "The live Contract System did not complete and pay out all five phases");
        GamePersistence.SaveGame("construction-commissioned",save,SaveMode.OVERWRITE);
        var release=new[]{inner.Events["Undock"],outer.Events["Undock"]}.First(e=>e!=null && e.active);
        release.Invoke();
        yield return new WaitForSeconds(.5f);
        Need(!ledger.Check("CommissionBase"),"A real hall undock left the final gate satisfied");
        Debug.Log(Tag+"Two new stock joints, saved haul, bogie removal, staffing, commissioning and actual dock dropout passed");
    }
}
