// Isolated Career flight probe. All exits, boarding contacts, crew transfers, docking
// state and contract payout below belong to stock KSP or Contract Configurator.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ContractConfigurator;
using Contracts;
using FAMSeasons;
using HarmonyLib;
using UnityEngine;

public sealed partial class CareerOfferSmoke
{
    static readonly FieldInfo YardAirlock=typeof(KerbalEVA).GetField("currentAirlockPart",BindingFlags.Instance|BindingFlags.NonPublic);
    static readonly FieldInfo YardLadders=typeof(KerbalEVA).GetField("currentLadderTriggers",BindingFlags.Instance|BindingFlags.NonPublic);
    static readonly MethodInfo SelectCrewRoom=typeof(CrewTransfer).GetMethod("OnPartSelect",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
    static KeyBinding yardHeld,yardReleased;
    static int yardPressedFrame,yardReleasedFrame;

    static void PressYardKey(KeyBinding key)
    {
        if(yardHeld==key) return;
        yardReleased=yardHeld;
        yardReleasedFrame=Time.frameCount+1;
        yardHeld=key;
        yardPressedFrame=Time.frameCount+1;
    }

    static void YardKeyHeld(KeyBinding __instance,ref bool __result) { if(__instance==yardHeld) __result=true; }
    static void YardKeyDown(KeyBinding __instance,ref bool __result) { if(__instance==yardHeld && Time.frameCount==yardPressedFrame) __result=true; }
    static void YardKeyUp(KeyBinding __instance,ref bool __result) { if(__instance==yardReleased && Time.frameCount==yardReleasedFrame) __result=true; }

    static Part YardCrewPart(uint id) => FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).Single(p=>p.flightID==id);
    static FlightFixture YardLoadFixture(ConfiguredContract flight,string role) =>
        flight.Behaviours.OfType<FlightFixture>().Single(f=>f.YardRole==role);
    static string YardOperator(ConfiguredContract flight) => YardLoadFixture(flight,"junction").Crew.Single();

    static string[] OriginalYardResidents(string folder,Part hull)
    {
        var saved=ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath,"saves",folder,"construction-accepted.sfs"));
        var part=saved.GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL").SelectMany(v=>v.GetNodes("PART"))
            .Single(p=>p.GetValue("name")=="famJamestown" && p.GetValue("uid")==hull.flightID.ToString());
        var crew=part.GetValues("crew");
        Need(crew.Distinct().Count()==2,"The original isolated Career base must contain two identifiable residents");
        return crew;
    }

    static void YardSeat(string name,Part expected)
    {
        var member=HighLogic.CurrentGame.CrewRoster[name];
        var seats=FlightGlobals.Vessels.SelectMany(CareerPart.On).Where(p=>p.Crew.Contains(name)).ToArray();
        Need(member!=null && member.rosterStatus==ProtoCrewMember.RosterStatus.Assigned && seats.Length==1 &&
             seats[0].Id==expected.flightID && expected.protoModuleCrew.Contains(member),"Incorrect roster or duplicate seat for "+name);
    }

    static IEnumerator YardTransfer(string name,Part origin,Part destination)
    {
        var member=HighLogic.CurrentGame.CrewRoster[name];
        Need(origin.vessel==destination.vessel && origin.protoModuleCrew.Contains(member) &&
             destination.protoModuleCrew.Count<destination.CrewCapacity,"No pressurized transfer route or seat for "+name);
        FlightGlobals.SetActiveVessel(origin.vessel);
        yield return new WaitForFixedUpdate();
        var menu=CrewTransfer.Create(origin,member,(action,target)=>{});
        Need(menu!=null && SelectCrewRoom!=null,"Stock CrewTransfer menu unavailable");
        SelectCrewRoom.Invoke(menu,new object[]{destination});
        float until=Time.realtimeSinceStartup+9;
        while(!destination.protoModuleCrew.Contains(member) && Time.realtimeSinceStartup<until) yield return null;
        YardSeat(name,destination);
        Debug.Log(Tag+$"Stock transfer {name}: {origin.partInfo.name} #{origin.flightID} to {destination.partInfo.name} #{destination.flightID}");
    }

    static Vector3 YardHorizon(KerbalEVA eva) =>
        (Vector3)(eva.vessel.GetWorldPos3D()-eva.vessel.mainBody.position).normalized;

    static void WalkYardDirection(KerbalEVA eva,Vector3 direction)
    {
        var up=YardHorizon(eva);
        var forward=Vector3.ProjectOnPlane(direction,up);
        if(forward.sqrMagnitude>.015f)
            FlightCamera.fetch.SetCamCoordsFromPosition(eva.transform.position-forward.normalized*6+up*2);
        PressYardKey(GameSettings.EVA_forward);
    }

    static IEnumerator WalkYardWaypoint(KerbalEVA eva,Func<Vector3> position,string label,float timeout)
    {
        var until=Time.realtimeSinceStartup+timeout;
        float latest=0;
        while(true)
        {
            var delta=Vector3.ProjectOnPlane(position()-eva.transform.position,YardHorizon(eva));
            if(delta.magnitude<1.3f) break;
            Need(Time.realtimeSinceStartup<until,"EVA stopped on the route to "+label+", range "+delta.magnitude.ToString("0.0")+" m");
            Need(!eva.JetpackIsThrusting,"Unexpected jetpack use during the yard walk");
            WalkYardDirection(eva,delta);
            if(Time.realtimeSinceStartup>latest)
            {
                Debug.Log(Tag+$"Yard EVA to {label}: {delta.magnitude:F1} m");
                latest=Time.realtimeSinceStartup+8;
            }
            yield return null;
        }
        PressYardKey(null);
    }

    static IEnumerator WalkAroundYardRoom(KerbalEVA eva,Part room,Vector3 departure,float radius)
    {
        var up=YardHorizon(eva);
        var current=Vector3.ProjectOnPlane(eva.transform.position-room.transform.position,up).normalized;
        var wanted=Vector3.ProjectOnPlane(departure,up).normalized;
        float turn=Vector3.SignedAngle(current,wanted,up);
        int arcs=Mathf.Max(1,Mathf.CeilToInt(Mathf.Abs(turn)/40));
        for(int i=1;i<=arcs;i++)
        {
            var direction=Quaternion.AngleAxis(turn*i/arcs,up)*current;
            yield return WalkYardWaypoint(eva,()=>room.transform.position+direction*radius,
                "outside of "+room.partInfo.title,35);
        }
    }

    static IEnumerator WalkDutyPilot(Part cabin,Part home,Part airlock,string name)
    {
        FlightGlobals.SetActiveVessel(cabin.vessel);
        yield return new WaitForSeconds(.4f);
        var member=HighLogic.CurrentGame.CrewRoster[name];
        var hatch=cabin.airlock;
        Need(hatch!=null && !FlightEVA.HatchIsObstructedMore(cabin,hatch) && !FlightEVA.hatchInsideFairing(cabin),
             "The control junction's southwest crew hatch is blocked");
        var eva=FlightEVA.fetch.spawnEVA(member,cabin,hatch,true);
        Need(eva!=null,"Stock EVA declined the actual control-room duty pilot");
        yield return new WaitForSeconds(.65f);
        Need(eva.vessel==FlightGlobals.ActiveVessel && !cabin.protoModuleCrew.Contains(member) &&
             (Part)YardAirlock.GetValue(eva)==cabin,"The southwest hatch did not produce the pilot at its own stock boarding trigger");
        PressYardKey(GameSettings.EVA_back);
        var until=Time.realtimeSinceStartup+16;
        var startHeight=Vector3.Dot(eva.transform.position-cabin.transform.position,YardHorizon(eva));
        float low=startHeight,lastMove=Time.realtimeSinceStartup;
        while(eva.OnALadder && Time.realtimeSinceStartup<until)
        {
            float height=Vector3.Dot(eva.transform.position-cabin.transform.position,YardHorizon(eva));
            if(height<low-.015f) { low=height; lastMove=Time.realtimeSinceStartup; }
            if((startHeight-low>.55f && Time.realtimeSinceStartup-lastMove>.8f) || Time.realtimeSinceStartup>until-2)
            {
                PressYardKey(GameSettings.EVA_Jump);
                yield return new WaitForSeconds(.16f);
                PressYardKey(null);
                yield return new WaitForSeconds(.4f);
            }
            else yield return null;
        }
        PressYardKey(null);
        until=Time.realtimeSinceStartup+15;
        while(!eva.vessel.Landed && Time.realtimeSinceStartup<until) yield return null;
        Need(eva.vessel.Landed && !eva.OnALadder,"The crew member did not reach physical ground from the control-room ladder");
        // Walk between the surveyed cargo pads and around the exterior of the historic hull.
        // Position follows the actual outpost and KSP's changing local scene origin.
        var body=home.vessel.mainBody;
        double lat=body.GetLatitude(home.transform.position),lon=body.GetLongitude(home.transform.position);
        var east=(Vector3)(body.GetWorldSurfacePosition(lat,lon+.001,0)-body.GetWorldSurfacePosition(lat,lon-.001,0)).normalized;
        var north=(Vector3)(body.GetWorldSurfacePosition(lat+.001,lon,0)-body.GetWorldSurfacePosition(lat-.001,lon,0)).normalized;
        var outboard=Vector3.ProjectOnPlane(hatch.position-cabin.transform.position,YardHorizon(eva)).normalized;
        yield return WalkYardWaypoint(eva,()=>hatch.position+outboard*4,"junction ladder clearance",20);
        // The hatch opens southwest. The historic base lies northeast; a direct turn
        // here would walk back into the pressure vessel just vacated by this Kerbal.
        yield return WalkAroundYardRoom(eva,cabin,home.transform.position-east*36-north*26-cabin.transform.position,7);
        yield return WalkYardWaypoint(eva,()=>home.transform.position-east*36-north*26,"cross-yard lane",55);
        yield return WalkYardWaypoint(eva,()=>home.transform.position-east*10-north*23,"habitat access lane",70);
        var toe=airlock.FindModelTransform("stairs")?.Find("Ground shoe");
        Need(toe!=null && airlock.airlock!=null && !FlightEVA.HatchIsObstructedMore(airlock,airlock.airlock),"Historic boarding stair or hatch unavailable");
        var outward=Vector3.ProjectOnPlane(toe.position-home.transform.position,YardHorizon(eva)).normalized;
        // Approach from outside the foot of the stairs, leaving the central hull out of the walking line.
        yield return WalkAroundYardRoom(eva,home,outward,11);
        yield return WalkYardWaypoint(eva,()=>toe.position+outward*1.7f,"foot of historic stairs",35);
        float retry=0;
        until=Time.realtimeSinceStartup+35;
        while((Part)YardAirlock.GetValue(eva)!=airlock && Time.realtimeSinceStartup<until)
        {
            if(eva.OnALadder) PressYardKey(GameSettings.EVA_forward);
            else if(((YardLadders.GetValue(eva) as ICollection)?.Count??0)>0 && Time.realtimeSinceStartup>retry)
            {
                PressYardKey(GameSettings.EVA_Use);
                yield return new WaitForSeconds(.15f);
                PressYardKey(null); retry=Time.realtimeSinceStartup+.45f;
            }
            else WalkYardDirection(eva,airlock.airlock.position-eva.transform.position);
            yield return null;
        }
        PressYardKey(null);
        Need((Part)YardAirlock.GetValue(eva)==airlock,"The historical stairs did not lead to their stock boarding trigger");
        eva.BoardPart(airlock);
        yield return new WaitForSeconds(1);
        YardSeat(name,airlock);
        Debug.Log(Tag+$"Duty pilot {name} walked from stock EVA at control-room hatch to the original Jamestown airlock and boarded");
    }

    static IEnumerator VacateYardJunction(string folder)
    {
        var flight=ActiveConstruction();
        var junction=YardCrewPart(YardLoadFixture(flight,"junction").CargoId);
        var home=YardPart("famJamestown");
        var name=YardOperator(flight);
        var residents=OriginalYardResidents(folder,home);
        Need(!residents.Contains(name) && junction.vessel!=home.vessel &&
             HighLogic.CurrentGame.CrewRoster[name].experienceTrait.TypeName=="Pilot","The separate control room needs the arriving duty pilot");
        foreach(var resident in residents) YardSeat(resident,home);
        // A replay of this named checkpoint keeps the real operator in their transfer seat.
        if(home.protoModuleCrew.Any(k=>k.name==name)) { YardSeat(name,home); yield break; }
        YardSeat(name,junction);
        var airlock=home.vessel.parts.Single(p=>p.partInfo.name=="famJamestownAirlock");
        var stairs=airlock.FindModuleImplementing<ModuleAnimateGeneric>();
        home.vessel.FindPartModuleImplementing<FAMBaseLift>().LowerToBoard();
        if(stairs.animTime<.5f) { stairs.Toggle(); yield return new WaitForSeconds(4); }
        var keys=new Harmony("fam.seasons.career.yard.crew");
        foreach(var method in new[]{new[]{"GetKey","YardKeyHeld"},new[]{"GetKeyDown","YardKeyDown"},new[]{"GetKeyUp","YardKeyUp"}})
            keys.Patch(AccessTools.Method(typeof(KeyBinding),method[0]),postfix:new HarmonyMethod(typeof(CareerOfferSmoke),method[1]));
        try { yield return WalkDutyPilot(junction,home,airlock,name); }
        finally { PressYardKey(null); keys.UnpatchAll(keys.Id); }
        yield return YardTransfer(name,airlock,home);
        Need(junction.protoModuleCrew.Count==0 && home.protoModuleCrew.Any(k=>k.experienceTrait.TypeName=="Pilot"),
             "Vacating the cargo must leave a staffed local control station");
        foreach(var resident in residents) YardSeat(resident,home);
        GamePersistence.SaveGame("yard-duty-pilot-ashore",folder,SaveMode.OVERWRITE);
    }

    static bool ActualYardDock(ModuleDockingNode a,ModuleDockingNode b) =>
        a!=null && b!=null && a.part.vessel==b.part.vessel && a.otherNode==b && b.otherNode==a &&
        a.state.StartsWith("Docked",StringComparison.Ordinal) && b.state.StartsWith("Docked",StringComparison.Ordinal);

    static ModuleDockingNode InspectFieldBerths(ConfiguredContract flight,Part hull)
    {
        Part Member(string role) => YardCrewPart(YardLoadFixture(flight,role).CargoId);
        var passage=Member("passage"); var junction=Member("junction"); var crown=Member("crown");
        var collar=Member("collar"); var elbow=Member("elbow"); var lab=Member("lab");
        var heavy=flight.Behaviours.OfType<FlightFixture>().Single(f=>f.Key==SeasonTwoFlightLog.HallFlight);
        var hall=YardCrewPart(heavy.PartId("famExpansionHall"));
        var pressure=YardPort(passage,"west");
        Need(new[]{"east","west"}.Count(side=>ActualYardDock(HullPort(hull,side),pressure))==1,"Missing or wrong historic pressure berth");
        void Berth(Part a,string one,Part b,string two) =>
            Need(ActualYardDock(YardPort(a,one),YardPort(b,two)),"Lost field joint "+a.partInfo.name+" "+one+" / "+b.partInfo.name+" "+two);
        Berth(passage,"east",junction,"west"); Berth(junction,"zenith",crown,"nadir");
        Berth(junction,"north",elbow,"south"); Berth(elbow,"west",lab,"east");
        Berth(junction,"east",collar,"west"); Berth(collar,"east",hall,"west");
        var mover=Member("transporter"); var jib=Member("hoist");
        Need(hull.vessel.Landed && mover.vessel.Landed && jib.vessel.Landed && mover.vessel!=hull.vessel && jib.vessel!=hull.vessel,
             "Rover or hoist still attached to the pressure base");
        foreach(var freight in flight.Behaviours.OfType<FlightFixture>().Where(f=>f.YardRole!=null))
            Need(hull.vessel.parts.All(p=>p.flightID!=freight.PartId("famYardFreightLander")),"A freight lander remains attached to the finished base");
        var cells=crown.vessel.FindPartModulesImplementing<ModuleDeployableSolarPanel>().Where(s=>s.part.parent==crown).ToArray();
        Need(cells.Length==36 && cells.Any(s=>s.isEnabled && s.chargeRate>0 && s.deployState!=ModuleDeployablePart.DeployState.BROKEN) &&
             Total(hull.vessel,"ElectricCharge")>=5,"The physically joined crown or electrical bus is inoperative");
        return YardPort(crown,"nadir");
    }

    static IEnumerator CommissionFieldYard(string folder,SeasonTwoFlightLog ledger)
    {
        var flight=ActiveConstruction();
        var hull=YardPart("famJamestown");
        var hall=YardCrewPart(flight.Behaviours.OfType<FlightFixture>().Single(f=>f.Key==SeasonTwoFlightLog.HallFlight).PartId("famExpansionHall"));
        var lab=YardCrewPart(YardLoadFixture(flight,"lab").CargoId);
        var control=YardCrewPart(YardLoadFixture(flight,"junction").CargoId);
        var duty=YardOperator(flight);
        var residents=OriginalYardResidents(folder,hull);
        var roof=InspectFieldBerths(flight,hull);
        Need(ledger.Check("InstallHall") && !ledger.Check("CommissionYard") && control.protoModuleCrew.Count==0,
             "The duty pilot must still be ashore before commissioning");
        foreach(var name in residents.Concat(new[]{duty})) YardSeat(name,hull);
        yield return YardTransfer(residents[0],hull,hall);
        yield return YardTransfer(residents[1],hull,lab);
        Need(!ledger.Check("CommissionYard") && flight.ContractState==Contract.State.Active,"Commissioned an unstaffed control room");
        var homeId=hull.flightID; var hallId=hall.flightID; var labId=lab.flightID; var roomId=control.flightID;
        var vesselId=hull.vessel.id;
        float until=Time.realtimeSinceStartup+15;
        while(flight.AllParameters.Any(p=>p.ID!="CommissionYard" && p.State!=ParameterState.Complete) && Time.realtimeSinceStartup<until)
            yield return null;
        Need(flight.AllParameters.Where(p=>p.ID!="CommissionYard").All(p=>p.State==ParameterState.Complete),"Prior field objectives have not registered");
        GamePersistence.SaveGame("yard-ready-for-commission",folder,SaveMode.OVERWRITE);
        // This negative branch uses the real PAW; reloading the saved seven-berth base
        // also exercises the rover's preserved carry records before the final transfer.
        var release=new[]{roof.Events["Undock"],roof.otherNode.Events["Undock"]}.FirstOrDefault(e=>e!=null && e.active);
        Need(release!=null,"The field-installed crown has no stock Undock event");
        release.Invoke();
        until=Time.realtimeSinceStartup+7;
        while(ledger.Check("InstallCrown") && Time.realtimeSinceStartup<until) yield return new WaitForFixedUpdate();
        Need(!ledger.Check("InstallCrown") && !ledger.Check("CommissionYard"),"An undocked crown still qualifies as a working field berth");
        yield return Focus(GamePersistence.LoadGame("yard-ready-for-commission",folder,true,false),vesselId);
        flight=ActiveConstruction();
        ledger=flight.Behaviours.OfType<SeasonTwoFlightLog>().Single();
        hull=YardCrewPart(homeId); control=YardCrewPart(roomId);
        InspectFieldBerths(flight,hull);
        YardSeat(residents[0],YardCrewPart(hallId)); YardSeat(residents[1],YardCrewPart(labId)); YardSeat(duty,hull);
        Need(ledger.Check("InstallCrown") && !ledger.Check("CommissionYard"),"The resume lost real roof capture or advanced the empty control room");
        double before=Funding.Instance.Funds,expected=flight.FundsCompletion;
        yield return YardTransfer(duty,hull,control);
        until=Time.realtimeSinceStartup+15;
        while(flight.ContractState!=Contract.State.Completed && Time.realtimeSinceStartup<until) yield return null;
        Need(flight.ContractState==Contract.State.Completed && flight.AllParameters.Count()==YardProgress.Phases.Length &&
             flight.AllParameters.All(p=>p.State==ParameterState.Complete) && ContractSystem.Instance.ContractsFinished.Contains(flight),
             "Contract Configurator did not complete all ten field phases");
        Need(expected>0 && Math.Abs(Funding.Instance.Funds-before-expected)<1,"Incorrect construction completion payment");
        GamePersistence.SaveGame("yard-field-commissioned",folder,SaveMode.OVERWRITE);
        yield return Focus(GamePersistence.LoadGame("yard-field-commissioned",folder,true,false),vesselId);
        var history=ContractSystem.Instance.ContractsFinished.OfType<ConfiguredContract>().Single(c=>c.subType=="FAMS2JamestownExpansion" &&
            c.ContractState==Contract.State.Completed && c.Behaviours.OfType<FlightFixture>().Any(f=>f.YardRole=="junction" && f.CargoId==roomId));
        InspectFieldBerths(history,YardCrewPart(homeId));
        YardSeat(duty,YardCrewPart(roomId)); YardSeat(residents[0],YardCrewPart(hallId)); YardSeat(residents[1],YardCrewPart(labId));
        Need(history.AllParameters.All(p=>p.State==ParameterState.Complete) && Math.Abs(Funding.Instance.Funds-before-expected)<1,
             "Completed construction or payment changed across reload");
        Debug.Log(Tag+$"Seven field docks and parked handling equipment, 36 stock crown cells, {duty} on control watch, {residents[0]} in the hall, "+
                      $"{residents[1]} in the lab. Actual Career payout {expected:F0} and completed contract survived reload.");
    }
}
