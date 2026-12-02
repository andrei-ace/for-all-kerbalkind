// Sends ordinary stock EVA movement keys to the disposable flight. Both residents
// must physically reach the boarding trigger before the native part accepts them.
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

public sealed partial class ExpansionHardwareTest
{
    static KeyBinding heldKey,releasedKey;
    static int pressedFrame,releasedFrame;
    static void PressGroundKey(KeyBinding key)
    {
        if(heldKey==key)return;
        releasedKey=heldKey;releasedFrame=Time.frameCount+1;
        heldKey=key;pressedFrame=Time.frameCount+1;
    }
    static void HeldEVA(KeyBinding __instance,ref bool __result){if(__instance==heldKey)__result=true;}
    static void DownEVA(KeyBinding __instance,ref bool __result){if(__instance==heldKey&&pressedFrame==Time.frameCount)__result=true;}
    static void UpEVA(KeyBinding __instance,ref bool __result){if(__instance==releasedKey&&releasedFrame==Time.frameCount)__result=true;}

    IEnumerator Staff(bool finish)
    {
        var hall=PartOf(VesselWith(Hall),Hall);
        var lab=PartOf(VesselWith("famExpansionLab"),"famExpansionLab");
        var annex=PartOf(VesselWith("famAnnex"),"famAnnex");
        var keys=new Harmony("fam.expansion.fixture.eva");
        foreach(var pair in new[]{new[]{"GetKey","HeldEVA"},new[]{"GetKeyDown","DownEVA"},new[]{"GetKeyUp","UpEVA"}})
            keys.Patch(AccessTools.Method(typeof(KeyBinding),pair[0]),postfix:new HarmonyMethod(typeof(ExpansionHardwareTest),pair[1]));
        var stair=hall.FindModuleImplementing<ModuleAnimateGeneric>();
        if(stair.animTime<.5f){stair.Events["Toggle"].Invoke();yield return new WaitForSeconds(4);}
        var annexLadder=annex.FindModuleImplementing<RetractableLadder>();
        if(annex.protoModuleCrew.Count>0 && annexLadder.StateName!="Extended")
        {
            annexLadder.Extend();
            yield return new WaitForSeconds(4);
        }
        foreach(var crew in annex.protoModuleCrew.ToArray())yield return WalkToHall(crew,annex,hall);
        Need(hall.protoModuleCrew.Count>=1 && hall.protoModuleCrew.Count+lab.protoModuleCrew.Count>=2,
             "The original two residents did not physically enter the expansion");
        Save("residents-in-hall");
        if(finish && lab.protoModuleCrew.Count==0)
        {
            Need(hall.vessel==lab.vessel,"The original residents require a connected pressurized passage");
            var resident=hall.protoModuleCrew.Last();
            var menu=CrewTransfer.Create(hall,resident,(action,target)=>{});
            var select=typeof(CrewTransfer).GetMethod("OnPartSelect",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
            select.Invoke(menu,new object[]{lab});
            yield return new WaitForSeconds(4);
            Need(lab.protoModuleCrew.Contains(resident) && hall.protoModuleCrew.Count>0,"The stock connected-passage transfer did not seat both original residents");
            Log($"STAFFED {hall.protoModuleCrew[0].name} in the hall and {resident.name} in the laboratory");
        }
        PressGroundKey(null);
        keys.UnpatchAll(keys.Id);
    }

    IEnumerator WalkToHall(ProtoCrewMember member,Part annex,Part hall)
    {
        yield return SetPilot(annex.vessel);
        Need(annex.airlock!=null&&!FlightEVA.HatchIsObstructedMore(annex,annex.airlock),"The repaired annex hatch must be physically clear");
        var eva=FlightEVA.fetch.spawnEVA(member,annex,annex.airlock,true);
        Need(eva!=null,"The original annex resident could not exit");
        yield return new WaitForSeconds(1);
        PressGroundKey(GameSettings.EVA_back);
        float initialHeight=annex.transform.InverseTransformPoint(eva.transform.position).y;
        float low=initialHeight;
        double leaveBy=Now+16,lastMovement=Now;
        while(eva.OnALadder && Now<leaveBy)
        {
            float current=annex.transform.InverseTransformPoint(eva.transform.position).y;
            if(current<low-.015f){low=current;lastMovement=Now;}
            if(initialHeight-low>.60f && Now-lastMovement>.7 || Now>leaveBy-2)
            {
                PressGroundKey(GameSettings.EVA_Jump);yield return new WaitForSeconds(.2f);PressGroundKey(null);
                yield return new WaitForSeconds(.45f);
            }
            else yield return null;
        }
        PressGroundKey(null);
        double landBy=Now+14;
        while(!eva.vessel.Landed && Now<landBy)yield return null;
        Need(!eva.OnALadder && eva.vessel.Landed,"The original resident did not reach the ground from the annex ladder");
        var start=Now;double next=0,retry=0;
        var airlock=typeof(KerbalEVA).GetField("currentAirlockPart",BindingFlags.NonPublic|BindingFlags.Instance);
        var nearby=typeof(KerbalEVA).GetField("currentLadderTriggers",BindingFlags.NonPublic|BindingFlags.Instance);
        var foot=hall.transform.TransformPoint(new Vector3(0,-1.62f,-4.55f));
        while((Part)airlock.GetValue(eva)!=hall)
        {
            var up=(Vector3)Up(eva.vessel);
            var offset=Vector3.ProjectOnPlane(foot-eva.transform.position,up);
            float hatchRange=Vector3.Distance(eva.transform.position,hall.airlock.position);
            if(!eva.OnALadder)
            {
                if(offset.sqrMagnitude>.015f)FlightCamera.fetch.SetCamCoordsFromPosition(eva.transform.position-offset.normalized*6+up*2);
                if(hatchRange<3.8 && ((nearby.GetValue(eva) as ICollection)?.Count??0)>0 && Now>retry)
                {
                    PressGroundKey(GameSettings.EVA_Use);yield return new WaitForSeconds(.15f);
                    PressGroundKey(null);retry=Now+.5;
                }
                else PressGroundKey(GameSettings.EVA_forward);
            }
            else if(hatchRange<6) PressGroundKey(GameSettings.EVA_forward);
            else
            {
                PressGroundKey(GameSettings.EVA_Jump);yield return new WaitForSeconds(.18f);PressGroundKey(null);
                yield return new WaitForSeconds(.45f);
            }
            if(Now>next){Log($"EVA {member.name}: {offset.magnitude:F2} m to threshold, hatch {hatchRange:F2}, ladder {eva.OnALadder}");next=Now+4;}
            Need(Now-start<160,"The resident did not reach the actual stock boarding trigger");
            yield return null;
        }
        PressGroundKey(null);
        eva.BoardPart(hall);
        yield return new WaitForSeconds(1);
        Need(hall.protoModuleCrew.Contains(member),"The reached hall hatch did not board its original resident");
        Log($"BOARDED {member.name} from the independent repaired annex via its native exterior hatch");
    }
}
