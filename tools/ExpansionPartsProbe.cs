// Install only in the isolated catalogue and flight test game.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Expansions.Serenity;
using FAMSeasons;
using KSP.UI.Screens;
using ModuleWheels;
using UnityEngine;

[KSPAddon(KSPAddon.Startup.MainMenu, true)]
public class ExpansionPartsProbe : MonoBehaviour
{
    const string Folder = "FAM Expansion Hardware";
    string output;
    float driveInput;
    void Check(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    void Write(string line) { File.AppendAllText(Path.Combine(output,"hardware.txt"),line+"\n"); Debug.Log("[Expansion parts] "+line); }
    IEnumerator Start()
    {
        output=Environment.GetEnvironmentVariable("FAM_EXPANSION_PARTS");
        if (string.IsNullOrEmpty(output)) yield break;
        DontDestroyOnLoad(gameObject);
        Application.runInBackground=true;
        var sequence=new Stack<IEnumerator>();
        sequence.Push(Run());
        while(sequence.Count>0)
        {
            object step;
            try {
                var action=sequence.Peek();
                if (!action.MoveNext()) { sequence.Pop(); continue; }
                step=action.Current;
                if (step is IEnumerator child) { sequence.Push(child); continue; }
            } catch (Exception ex) {
                Write(ex.ToString()); File.WriteAllText(Path.Combine(output,"failure.txt"),ex.ToString());
                Application.Quit(1); yield break;
            }
            yield return step;
        }
        string passed="Stock solar and light output, lift travel, four Spark mounts, EVA and service-hose transfer passed.";
        if(Environment.GetEnvironmentVariable("FAM_EXPANSION_EDITOR")=="1")passed="All ten real Sandbox VAB part icons are selectable.";
        if(Environment.GetEnvironmentVariable("FAM_EXPANSION_PICKUP")=="1")passed="Stock capture, loaded surface drive, braking and hall set-down passed.";
        File.WriteAllText(Path.Combine(output,"pass.txt"),passed+"\n");
        Application.Quit();
    }

    IEnumerator Run()
    {
        while (FindObjectOfType<MainMenu>()==null) yield return null;
        yield return new WaitForSecondsRealtime(2);
        string[] ids={"famExpansionHall","famExpansionFrame","famExpansionJunction","famExpansionCrown","famExpansionPassage","famExpansionCollar","famExpansionElbow","famExpansionLab","famExpansionTransporter","famSeaHeavyCradle"};
        foreach (var id in ids) {
            var info=PartLoader.getPartInfoByName(id);
            Check(info!=null && !info.TechHidden && info.category!=PartCategories.none,"Missing visible stock catalogue part "+id);
            var prefab=info.partPrefab;
            var renderers=prefab.FindModelComponents<MeshRenderer>();
            Check(renderers.Any(r=>r.sharedMaterial!=null && r.sharedMaterial.name.StartsWith("Jamestown ") && r.sharedMaterial.mainTexture!=null),"Missing authored materials for "+id);
            Check(prefab.FindModelComponents<Collider>().Any(c=>!c.isTrigger),"Missing physical part colliders for "+id);
            Write($"{id} in Sandbox {info.category}, {renderers.Count()} renderers");
        }
        if(Environment.GetEnvironmentVariable("FAM_EXPANSION_EDITOR")=="1") {
            yield return Catalogue(ids);yield break;
        }
        HighLogic.SaveFolder=Folder;
        var game=GamePersistence.LoadGame("Hardware",Folder,true,false);
        Check(game!=null,"Missing native hardware save");
        HighLogic.CurrentGame=game;
        GamePersistence.UpdateScenarioModules(game);
        GameEvents.onGameStateCreated.Fire(game);
        GamePersistence.SaveGame(game,"persistent",Folder,SaveMode.OVERWRITE);
        game.Start();
        while(!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || FlightGlobals.ActiveVessel==null || FlightGlobals.ActiveVessel.packed) yield return null;
        yield return new WaitForSeconds(5);
        var loaded=FlightGlobals.VesselsLoaded.SelectMany(v=>v.parts).ToList();
        var hall=loaded.Single(p=>p.partInfo.name=="famExpansionHall");
        var rover=loaded.Single(p=>p.partInfo.name=="famExpansionTransporter");
        if(Environment.GetEnvironmentVariable("FAM_EXPANSION_PICKUP")=="1") {
            yield return Pickup(hall,rover);yield break;
        }
        var works=loaded.Single(p=>p.partInfo.name=="famExpansionCrown");
        var lab=loaded.Single(p=>p.partInfo.name=="famExpansionLab");
        var donor=loaded.Single(p=>p.partInfo.name=="famAnnex");
        double settle=Time.time+25;
        while(new[]{hall,rover,works}.Any(p=>!p.vessel.Landed || p.vessel.packed) && Time.time<settle) yield return null;
        Check(new[]{hall,rover,works}.All(p=>p.vessel.Landed && !p.vessel.packed),"Construction hardware did not land intact");
        var panels=works.vessel.FindPartModulesImplementing<ModuleDeployableSolarPanel>();
        float charge=panels.Sum(p=>p.flowRate);
        Check(panels.Count==36 && charge>.1f,"Crown did not harvest sunlight through the 36 stock facets");
        Write($"Crown {panels.Count} real OX-STAT, {panels.Count(p=>p.flowRate>0)} illuminated, {charge:F3} EC/s");
        var sparks=hall.vessel.FindPartModulesImplementing<ModuleEngines>();
        Check(sparks.Count==4 && sparks.All(m=>m.part.partInfo.name=="liquidEngineMini.v2" && m.part.parent.partInfo.name=="famExpansionFrame" && m.thrustTransforms.Count>0 && Vector3.Dot(-m.thrustTransforms[0].forward,hall.transform.up)>.99f),"Missing bare stock Spark on its downward seat");
        Write($"Power hall {hall.vessel.parts.Count} parts, 4 separate stock Sparks, {hall.vessel.GetTotalMass():F3} t");
        yield return CheckLights(hall,1);
        yield return CheckLights(rover,2);
        Check(rover.vessel.FindPartModulesImplementing<ModuleWheelBase>().Count==6,"Expected six real stock wheel assemblies");
        FlightGlobals.SetActiveVessel(rover.vessel);
        yield return new WaitForSeconds(2);
        var piston=rover.FindModuleImplementing<ModuleRoboticServoPiston>();
        var dock=rover.vessel.FindPartModulesImplementing<ModuleDockingNode>().Single();
        var initial=rover.transform.InverseTransformPoint(dock.nodeTransform.position);
        foreach(float target in new[]{.21f,.37f,0f}) {
            var request=piston.Fields[nameof(piston.targetExtension)];
            float previous=piston.targetExtension;
            request.SetValue(target,piston);
            request.uiControlFlight.onFieldChanged?.Invoke(request,previous);
            yield return new WaitForSeconds(7);
            var motion=rover.transform.InverseTransformPoint(dock.nodeTransform.position)-initial;
            Check(Mathf.Abs(motion.y-target)<.018f && Mathf.Abs(piston.currentExtension-target)<.012f,"Table and attached native port must move together");
            Write($"Stock lift {piston.currentExtension:F3} m; real Clamp-O-Tron moved {motion.y:F3} m");
        }
        FlightGlobals.SetActiveVessel(hall.vessel);
        yield return new WaitForSeconds(2);
        var stairs=hall.FindModuleImplementing<ModuleAnimateGeneric>();
        var hinge=hall.FindModelTransform("BoardingStair");
        Check(stairs!=null && hinge!=null,"Missing folding stair");
        var stowed=hinge.localRotation;
        if (stairs.animTime<.5f) stairs.Toggle();
        yield return new WaitForSeconds(4);
        int treads=hinge.GetComponentsInChildren<Collider>().Count(c=>c.name.StartsWith("Perforated tread") && !c.isTrigger);
        float angle=Quaternion.Angle(stowed,hinge.localRotation);
        Check(treads==7 && Mathf.Abs(angle-125)<1,"Seven articulated stock treads must fold 125 degrees");
        Write($"{treads} physical steps unfolded {angle:F2} degrees");
        var hatch=hall.airlock;
        Check(hatch!=null,"Hall did not register a stock airlock");
        bool shield=FlightEVA.hatchInsideFairing(hall);
        bool blocked=FlightEVA.HatchIsObstructedMore(hall,hatch);
        Write($"EVA hatch {hatch.name} registered. Fairing {shield} obstruction {blocked}");
        if(blocked) DescribeHatch(hall,hatch);
        Check(!shield && !blocked,"Blocked power-hall EVA");
        var pilot=hall.protoModuleCrew.FirstOrDefault();
        if(pilot==null) {
            pilot=HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
            Check(hall.AddCrewmember(pilot),"Need an empty hall berth");
            hall.vessel.SpawnCrew();
        }
        var eva=FlightEVA.fetch.spawnEVA(pilot,hall,hatch,true);
        Check(eva!=null,"Stock EVA declined power hall exit");
        yield return new WaitForSeconds(1);
        Write("Stock EVA exited the power hall");
        yield return CheckFuelHose(hall,donor,eva);
        FlightGlobals.SetActiveVessel(lab.vessel);
        yield return new WaitForSeconds(1);
        Check(lab.airlock!=null && !FlightEVA.HatchIsObstructedMore(lab,lab.airlock),"Blocked emergency laboratory hatch");
        var scientist=HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
        Check(lab.AddCrewmember(scientist),"No lab seat available");
        lab.vessel.SpawnCrew();
        var visitor=FlightEVA.fetch.spawnEVA(scientist,lab,lab.airlock,true);
        yield return new WaitForSeconds(1);
        var entry=typeof(KerbalEVA).GetField("currentAirlockPart",BindingFlags.Instance|BindingFlags.NonPublic);
        Check(visitor!=null && visitor.OnALadder && entry.GetValue(visitor) as Part==lab,"Emergency laboratory EVA did not acquire the free west hatch");
        visitor.BoardPart(lab);
        yield return new WaitForSeconds(1);
        Check(lab.protoModuleCrew.Contains(scientist),"Laboratory could not reboard returning crew");
        Write("Crew exited and reboarded the laboratory through its free western stock port");
    }

    IEnumerator Catalogue(string[] ids)
    {
        const string save="FAM Expansion VAB";
        var settings=GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,GameParameters.Preset.Normal);
        var game=GamePersistence.CreateNewGame(save,Game.Modes.SANDBOX,settings,"Squad/Flags/default",GameScenes.SPACECENTER,EditorFacility.None);
        HighLogic.SaveFolder=save;HighLogic.CurrentGame=game;
        GameEvents.onGameNewStart.Fire();game.Start();
        while(HighLogic.LoadedScene!=GameScenes.SPACECENTER || SpaceCenter.Instance==null)yield return null;
        var craft=Path.Combine(KSPUtil.ApplicationRootPath,"Ships","VAB","FAM S2 - Jamestown Power Hall.craft");
        EditorDriver.StartAndLoadVessel(craft,EditorFacility.VAB);
        while(EditorLogic.fetch==null || EditorLogic.fetch.ship==null || !PartCategorizer.Ready || EditorPartList.Instance==null)yield return null;
        Check(EditorLogic.fetch.ship.parts.Any(p=>p.partInfo.name=="famExpansionFrame"),"The native editor did not open the supplied power hall");
        foreach(var group in ids.Select(PartLoader.getPartInfoByName).GroupBy(p=>p.category.ToString())) {
            var tab=typeof(PartCategorizer).GetMethod("SetPanel_Function"+group.Key,BindingFlags.Static|BindingFlags.Public);
            Check(tab!=null,"No stock Sandbox category panel for "+group.Key);
            tab.Invoke(null,null);
            foreach(var info in group) {
                float until=Time.realtimeSinceStartup+30;
                while(!FindObjectsOfType<EditorPartIcon>().Any(icon=>icon.AvailPart==info && !icon.isGrey)) {
                    Check(Time.realtimeSinceStartup<until,"Missing selectable Sandbox icon for "+info.name);yield return null;
                }
                Write($"Selectable stock VAB {group.Key} icon: {info.name}");
            }
        }
    }

    static void SetHeight(ModuleRoboticServoPiston piston,float value)
    {
        var request=piston.Fields[nameof(piston.targetExtension)];
        float previous=piston.targetExtension;
        request.SetValue(value,piston);
        request.uiControlFlight.onFieldChanged?.Invoke(request,previous);
    }

    static float Clearance(Collider shoe,Vector3 up)
    {
        var bottom=shoe.ClosestPoint(shoe.bounds.center-up*1.5f);
        var ground=Physics.RaycastAll(bottom+up*2,-up,6).Where(h=>!h.collider.isTrigger &&
            h.collider.GetComponentInParent<Part>()==null).OrderBy(h=>h.distance).First();
        return Vector3.Dot(bottom-ground.point,up);
    }

    void MeasureTable(string phase,ModuleDockingNode upper,ModuleDockingNode lower,Part truck)
    {
        var table=truck.FindModelComponents<Collider>().Where(c=>c.enabled && !c.isTrigger &&
            c.gameObject.activeInHierarchy && c.name.StartsWith("Lifting table")).ToArray();
        var incoming=upper.part.FindModelComponents<Collider>().Where(c=>c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy).ToArray();
        Check(table.Length>0 && incoming.Length>0,"No live Clamp-O-Tron or lifting table solids");
        float depth=0;
        foreach (var a in incoming) foreach (var b in table)
            if(Physics.ComputePenetration(a,a.transform.position,a.transform.rotation,b,b.transform.position,b.transform.rotation,out Vector3 direction,out float distance))
                depth=Mathf.Max(depth,distance);
        var axis=lower.nodeTransform.forward;
        float axial=Vector3.Dot(upper.nodeTransform.position-lower.nodeTransform.position,axis);
        float tableHigh=table.Max(c=>Vector3.Dot(c.ClosestPoint(c.bounds.center+axis*2)-lower.nodeTransform.position,axis));
        float ringLow=incoming.Min(c=>Vector3.Dot(c.ClosestPoint(c.bounds.center-axis*2)-lower.nodeTransform.position,axis));
        Write($"{phase}: real ring/table penetration {depth:F4} m, ring low {ringLow:F3} and table high {tableHigh:F3} relative to lower docking plane, axial gap {axial:F3}, {incoming.Length}x{table.Length} collider pairs");
    }

    void Drive(FlightCtrlState input) { input.wheelThrottle=driveInput;input.wheelSteer=0; }
    IEnumerator DriveLoaded(Part truck,Collider[] feet,ModuleWheelBase[] wheels)
    {
        var rig=truck.vessel;
        if (FlightGlobals.ActiveVessel!=rig) FlightGlobals.SetActiveVessel(rig);
        while(rig.packed || FlightGlobals.ActiveVessel!=rig)yield return null;
        var command=truck.FindModuleImplementing<ModuleCommand>();
        command.SetControlPoint("forward");
        command.MakeReference();
        var contacts=feet.Select(f=>f.attachedRigidbody.gameObject).Distinct().Select(o=>o.AddComponent<ExpansionPadContacts>()).ToArray();
        var body=rig.mainBody;double lat=rig.latitude,lon=rig.longitude;
        var brakes=rig.FindPartModulesImplementing<ModuleWheelBrakes>();
        Write($"As docked, brakes group {rig.ActionGroups[KSPActionGroup.Brakes]}, six wheel brakes {string.Join(", ",brakes.Select(b=>b.brakeInput.ToString("F1")).ToArray())}");
        // The hall is dominant on docking. Its brakes indicator can read off even
        // while the six wheels retain the parking brakes of the incoming truck.
        rig.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        yield return new WaitForFixedUpdate();
        rig.ActionGroups.SetGroup(KSPActionGroup.Brakes,false);
        yield return new WaitForFixedUpdate();
        Write($"After stock brake cycle, six wheel brakes {string.Join(", ",brakes.Select(b=>b.brakeInput.ToString("F1")).ToArray())}");
        rig.OnFlyByWire+=Drive;
        double start=Time.fixedTime,travel=0,peak=0;float low=float.MaxValue,next=Time.fixedTime;
        int lowestWheelCount=6;
        while(travel<3 && Time.fixedTime<start+40) {
            double speed=rig.srfSpeed;
            driveInput=Mathf.Clamp((float)(.45-speed)*1.4f,-.3f,.6f);
            peak=Math.Max(peak,speed);
            travel=Vector3d.Distance(body.GetWorldSurfacePosition(lat,lon,0),body.GetWorldSurfacePosition(rig.latitude,rig.longitude,0));
            if(Time.fixedTime>=next){
                next=Time.fixedTime+.10f;
                var vertical=(rig.GetWorldPos3D()-body.position).normalized;
                low=Mathf.Min(low,feet.Min(f=>Clearance(f,(Vector3)vertical)));
                lowestWheelCount=Math.Min(lowestWheelCount,wheels.Count(w=>w.Wheel.IsGrounded));
            }
            yield return new WaitForFixedUpdate();
        }
        driveInput=0;rig.OnFlyByWire-=Drive;rig.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        yield return new WaitForSeconds(3);
        int contactsSeen=contacts.Sum(c=>c.withTerrain);
        Write($"Loaded field drive {travel:F3} m in {Time.fixedTime-start-3:F2} s, peak {peak:F3} m/s; minimum foot height {low:F3} m, {contactsSeen} actual foot/terrain contact callbacks, minimum {lowestWheelCount}/6 tyres, stopped {rig.srfSpeed:F3} m/s");
        Check(travel>=3 && rig.parts.Any(p=>p.partInfo.name=="famExpansionHall") && rig.srfSpeed<.5,"Loaded rover could not drive three metres and stop with the hall attached");
        foreach(var listener in contacts)Destroy(listener);
    }

    IEnumerator Pickup(Part hall, Part truck)
    {
        var frame=hall.vessel.parts.Single(p=>p.partInfo.name=="famExpansionFrame");
        var struts=frame.FindModelComponents<Collider>().Where(c=>c.name.StartsWith("Tubular load path")).ToArray();
        int strutLayer=struts.First().gameObject.layer;
        Write($"Frame upper load paths on {LayerMask.LayerToName(strutLayer)} ({strutLayer}), "
            +$"stock wheel query 27 collides {!Physics.GetIgnoreLayerCollision(27,strutLayer)}, "
            +$"chassis 0 collides {!Physics.GetIgnoreLayerCollision(0,strutLayer)}, "
            +$"rigid M1 suspension 26 collides {!Physics.GetIgnoreLayerCollision(26,strutLayer)}, "
            +$"EVA 17 collides {!Physics.GetIgnoreLayerCollision(17,strutLayer)}");
        var piston=truck.FindModuleImplementing<ModuleRoboticServoPiston>();
        var lower=truck.FindAttachNode("top").attachedPart.FindModuleImplementing<ModuleDockingNode>();
        var upper=frame.FindAttachNode("pickup").attachedPart.FindModuleImplementing<ModuleDockingNode>();
        var feet=frame.FindModelComponents<Collider>().Where(c=>c.name.StartsWith("Leveling shoe")&&!c.isTrigger).ToArray();
        var wheels=truck.vessel.FindPartModulesImplementing<ModuleWheelBase>().ToArray();
        Check(feet.Length==4 && wheels.Length==6,"Four authored load pads and six stock M1s required");
        var suspensions=truck.vessel.FindPartModulesImplementing<ModuleWheelSuspension>();
        var settings=suspensions.Select(module=>{
            var saved=new ConfigNode("MODULE");module.Save(saved);
            return $"{saved.GetValue("autoSpringDamper")}/{saved.GetValue("springTweakable")}/{saved.GetValue("damperTweakable")}";
        }).Distinct().ToArray();
        Write($"Six native M1 suspension settings (auto/spring/damper): {string.Join(", ",settings)}");
        Func<Vector3> up=()=>(frame.transform.position-frame.vessel.mainBody.transform.position).normalized;
        Func<string> heights=()=>string.Join(", ",feet.Select(f=>Clearance(f,up()).ToString("F3")).ToArray());
        if(FlightGlobals.ActiveVessel!=truck.vessel)FlightGlobals.SetActiveVessel(truck.vessel);
        yield return new WaitForSeconds(3);
        truck.vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes,true);
        // Begin this hardware-only check at the final centimetres. The driving
        // mission starts with different vessels and performs the complete approach.
        var align=upper.nodeTransform.position-lower.nodeTransform.position-up()*.21f;
        truck.vessel.SetPosition(truck.vessel.GetWorldPos3D()+align,false);
        foreach(var part in truck.vessel.parts) if(part.rb!=null)part.rb.velocity=frame.rb.velocity;
        Physics.SyncTransforms();
        yield return new WaitForSeconds(.4f);
        Write($"Pickup positioned, port gap {Vector3.Distance(lower.nodeTransform.position,upper.nodeTransform.position):F3} m, axis cosine {Vector3.Dot(lower.nodeTransform.forward,upper.nodeTransform.forward):F3}, {lower.state}/{upper.state}; feet {heights()} m");
        MeasureTable("Initial magnetic approach",upper,lower,truck);
        GamePersistence.SaveGame("hall-pre-acquire",Folder,SaveMode.OVERWRITE);
        SetHeight(piston,.21f);
        float limit=Time.time+25,next=Time.time;
        while(lower.part.vessel!=upper.part.vessel && Time.time<limit) {
            if(Time.time>=next) {
                Write($"Capture {piston.currentExtension:F3} m, gap {Vector3.Distance(lower.nodeTransform.position,upper.nodeTransform.position):F3} m, {lower.state}/{upper.state}");next+=3;
            }
            yield return null;
        }
        Check(lower.otherNode==upper && upper.otherNode==lower && lower.part.vessel==upper.part.vessel,"Stock pickup did not capture the actual hall");
        Write($"Real stock pickup {lower.part.flightID}/{upper.part.flightID}, captured {hall.vessel.GetTotalMass():F3} t with mover");
        MeasureTable("Stock capture",upper,lower,truck);
        SetHeight(piston,.37f);
        yield return new WaitForSeconds(9);
        Write($"Loaded carry, stroke {piston.currentExtension:F3} m, feet {heights()} m, {wheels.Count(w=>w.Wheel.IsGrounded)}/6 wheels grounded");
        MeasureTable("Full loaded stroke",upper,lower,truck);
        Check(piston.currentExtension>.33 && wheels.Count(w=>w.Wheel.IsGrounded)>=4,"The native loaded table did not rise on its tyres");
        GamePersistence.SaveGame("hall-on-transporter",Folder,SaveMode.OVERWRITE);
        yield return DriveLoaded(truck,feet,wheels);
        SetHeight(piston,.21f);
        yield return new WaitForSeconds(5);
        var releasing=lower.Events["Undock"].active?lower:upper;
        releasing.Undock();
        SetHeight(piston,0);
        yield return new WaitForSeconds(7);
        Write($"Set down, feet {heights()} m, release {lower.state}/{upper.state}, {wheels.Count(w=>w.Wheel.IsGrounded)}/6 tires");
        Check(hall.vessel!=truck.vessel && hall.vessel.Landed && hall.vessel.srfSpeed<.5 && feet.Any(f=>Clearance(f,up())<.06),"Hall failed to settle separately after releasing the native pickup");
        GamePersistence.SaveGame("hall-set-down",Folder,SaveMode.OVERWRITE);
    }

    static double Total(Vessel vessel,string resource) => vessel.parts.Sum(p=>p.Resources.Get(resource)?.amount??0);

    IEnumerator CheckLights(Part part,int expected)
    {
        var lamp=part.FindModuleImplementing<ModuleLight>();
        var lights=part.transform.Find("model").GetComponentsInChildren<Light>(true).Where(l=>l.name=="workLamp").ToArray();
        Check(lights.Length==expected && lamp!=null,"Missing work light at "+part.partInfo.name);
        lamp.LightsOff();
        yield return new WaitForSeconds(1);
        double off=Total(part.vessel,"ElectricCharge"),start=Planetarium.GetUniversalTime();
        yield return new WaitForSeconds(3);
        double baseline=(off-Total(part.vessel,"ElectricCharge"))/(Planetarium.GetUniversalTime()-start);
        lamp.LightsOn();
        yield return new WaitForSeconds(1);
        Check(lamp.isOn && lights.All(l=>l.enabled && l.intensity>.01f),"Stock lights did not illuminate "+part.partInfo.name);
        double on=Total(part.vessel,"ElectricCharge");start=Planetarium.GetUniversalTime();
        yield return new WaitForSeconds(3);
        double added=(on-Total(part.vessel,"ElectricCharge"))/(Planetarium.GetUniversalTime()-start)-baseline;
        Check(added>.009,"Missing lighting load on "+part.partInfo.name);
        lamp.LightsOff();
        Write($"{part.partInfo.name} {expected} lights emitted, measured +{added:F3} EC/s");
    }

    IEnumerator CheckFuelHose(Part hall,Part donor,KerbalEVA eva)
    {
        var receiver=hall.FindModuleImplementing<FAMSurfaceService>();
        var supply=donor.FindModuleImplementing<FAMSurfaceService>();
        var tank=hall.vessel.parts.Single(p=>p.partInfo.name=="famExpansionFrame");
        tank.Resources.Get("LiquidFuel").amount-=30;
        tank.Resources.Get("Oxidizer").amount-=40;
        double ownLf=Total(hall.vessel,"LiquidFuel"),ownOx=Total(hall.vessel,"Oxidizer");
        double otherLf=Total(donor.vessel,"LiquidFuel"),otherOx=Total(donor.vessel,"Oxidizer");
        Check(receiver!=null && supply!=null && hall.FindModelTransform("fuelCoupling")!=null,"Missing ground fill fitting");
        yield return PlaceAtFitting(hall,eva);
        Write($"Receiving PAW: {receiver.Events["TakeHose"].guiName}");
        receiver.Events["TakeHose"].Invoke();
        Check(!string.IsNullOrEmpty(receiver.carrierName),"The local EVA could not take the hall's hose");
        yield return PlaceAtFitting(donor,eva);
        yield return new WaitForSeconds(.65f);
        Write($"Supply PAW: {supply.Events["ConnectSupply"].guiName}");
        Check(supply.Events["ConnectSupply"].active,"Ground supply PAW was out of reach");
        supply.Events["ConnectSupply"].Invoke();
        Check(receiver.donorFlightId==donor.flightID,"Hall failed to connect to the separate annex source");
        Write($"Pump PAW: {supply.Events["TogglePump"].guiName}");
        supply.Events["TogglePump"].Invoke();
        yield return new WaitForSeconds(.8f);
        GamePersistence.SaveGame("hall-connected-hose",Folder,SaveMode.OVERWRITE);
        yield return new WaitForSeconds(.8f);
        supply.Events["TogglePump"].Invoke();
        double fuel=Total(hall.vessel,"LiquidFuel")-ownLf,ox=Total(hall.vessel,"Oxidizer")-ownOx;
        Check(fuel>5 && ox>6 && Math.Abs(otherLf-Total(donor.vessel,"LiquidFuel")-fuel)<.01 &&
              Math.Abs(otherOx-Total(donor.vessel,"Oxidizer")-ox)<.01,"Fuel did not move between actual donor and landing-frame tanks");
        receiver.Disconnect();
        Write($"Landing frame LF/Ox {ownLf:F3}/{ownOx:F3} -> {Total(hall.vessel,"LiquidFuel"):F3}/{Total(hall.vessel,"Oxidizer"):F3}; annex {otherLf:F3}/{otherOx:F3} -> {Total(donor.vessel,"LiquidFuel"):F3}/{Total(donor.vessel,"Oxidizer"):F3}");
        Write($"Surface hose transferred {fuel:F2} LF/{ox:F2} oxidizer from the separate annex into the hall landing frame; both tank debits matched");
    }

    // Stage only the EVA's position at the two fittings; all pumping, resource debits and PAW proximity tests run in KSP.
    IEnumerator PlaceAtFitting(Part part,KerbalEVA eva)
    {
        var socket=part.FindModelTransform("fuelCoupling")??part.airlock;
        Vector3 up=(part.transform.position-part.vessel.mainBody.transform.position).normalized;
        Vector3 outside=Vector3.ProjectOnPlane(socket.position-part.transform.position,up).normalized;
        var ray=socket.position+outside*1.10f+3*up;
        var floor=Physics.RaycastAll(ray,-up,10).Where(h=>!h.collider.isTrigger &&
            h.collider.GetComponentInParent<Part>()==null).OrderBy(h=>h.distance).First();
        var standing=floor.point+up*.64f;
        Check(!Physics.OverlapSphere(standing,.32f).Any(c=>!c.isTrigger && c.GetComponentInParent<Part>()?.vessel==part.vessel),
              "The exterior standing position overlaps a solid crew or vehicle fitting");
        for(int i=0;i<6;i++) {
            eva.vessel.SetPosition(standing,false);
            eva.part.rb.velocity=part.rb.velocity;
            Physics.SyncTransforms();yield return new WaitForFixedUpdate();
        }
        Write($"{part.partInfo.name} EVA standing outside on physical terrain, {Vector3.Distance(eva.transform.position,socket.position):F2} m from the fill panel");
    }

    void DescribeHatch(Part hall,Transform hatch)
    {
        var original=hatch.position;
        foreach(var hit in Physics.OverlapSphere(original,1).Where(c=>!c.isTrigger && c.GetComponentInParent<Part>()!=null))
            Write($"Near hatch: {hit.name}, {Vector3.Distance(original,hit.ClosestPoint(original)):F3} m");
        foreach(float outward in new[]{-.20f,0,.1f,.2f,.3f,.4f,.55f,.70f}) {
            hatch.position=original-hatch.forward*outward;
            Write($"Stock obstructed at outward {outward:F2} m: {FlightEVA.HatchIsObstructedMore(hall,hatch)}");
        }
        hatch.position=original;
    }
}

public sealed class ExpansionPadContacts : MonoBehaviour
{
    public int withTerrain;
    void OnCollisionStay(Collision collision)
    {
        foreach(var pair in collision.contacts) {
            if((pair.thisCollider.name.StartsWith("Leveling shoe") && pair.otherCollider.GetComponentInParent<Part>()==null) ||
               (pair.otherCollider.name.StartsWith("Leveling shoe") && pair.thisCollider.GetComponentInParent<Part>()==null)) {
                withTerrain++;return;
            }
        }
    }
}
