using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;

internal static class FreightUpgradeSmoke
{
    const string Yoke="famYardFreightLander", Spark="liquidEngineMini.v2", Old="famYardSlingTractor";
    static readonly CultureInfo Culture=CultureInfo.InvariantCulture;
    static readonly double[] OldTrim={72.328,100,72.328,100};
    static readonly Quaternion Turn=new Quaternion(0,.6f,0,.8f);

    static Quaternion Cant(int sx,double deg) => new Quaternion(0,0,(float)(sx*Math.Sin(deg*Math.PI/360)),(float)Math.Cos(deg*Math.PI/360));

    // Both stock encodings, rolled in ship space. The secured tractor is the vessel root.
    static ConfigNode FormerRig(bool craft)
    {
        var rig=new ConfigNode(craft ? "SHIP" : "VESSEL");
        rig.AddValue("sit","LANDED"); rig.AddValue("lat",90); rig.AddValue("lon",0);
        rig.AddValue("rot","0,0,0,1"); rig.AddValue("hgt",.5); rig.AddValue("alt",6100);
        var parts=new List<ConfigNode>();
        int Add(string name,Vector3 position,Quaternion rotation,int parent,string outer,string inner)
        {
            int i=parts.Count;
            var p=rig.AddNode("PART"); parts.Add(p);
            p.AddValue(craft ? "part" : "name",craft ? name+"_"+(80+i) : name);
            p.AddValue("uid",80+i); p.AddValue("persistentId",160+i);
            p.AddValue("istg",3); p.AddValue("parent",Math.Max(0,parent));
            p.AddValue(craft ? "pos" : "position",ConfigNode.WriteVector(Turn*position));
            p.AddValue(craft ? "rot" : "rotation",ConfigNode.WriteQuaternion(Turn*rotation));
            if(parent>=0)
            {
                var previous=parts[parent];
                string Seat(int other) => craft ? parts[other].GetValue("part")+"_0|0|0" : " "+other;
                previous.AddValue("attN",outer+","+Seat(i)); p.AddValue("attN",inner+","+Seat(parent));
                if(craft) previous.AddValue("link",p.GetValue("part"));
            }
            return i;
        }
        var id=Quaternion.identity;
        var frame=new Vector3(0,2.55f,0);
        Add("famExpansionTransporter",Vector3.zero,id,-1,null,null);
        var motor=parts[0].AddNode("MODULE"); motor.AddValue("name","ModuleRoboticServoPiston");
        motor.AddValue("targetExtension",0); motor.AddValue("servoIsLocked",false);
        Add("dockingPort2",new Vector3(0,-.0328832f,0),id,0,"top","bottom");
        Add("dockingPort2",new Vector3(0,.5328832f,0),new Quaternion(1,0,0,0),1,"top","top");
        var lockPort=parts[2].AddNode("MODULE"); lockPort.AddValue("name","ModuleDockingNode");
        lockPort.AddValue("state","PreAttached"); lockPort.AddValue("dockUId",0);
        Add(Old,frame,id,2,"bottom","cargo"); Add(Yoke,frame,id,3,"frame","cargo");
        var fuel=parts[4].AddNode("RESOURCE"); fuel.AddValue("name","LiquidFuel"); fuel.AddValue("amount",31.68);
        for(int i=0;i<4;i++)
        {
            int sx=i<2 ? -1 : 1, sz=i%2==0 ? -1 : 1;
            var engine=Add(Spark,frame+new Vector3(sx*3.16f,-2.01f,sz*1.14f),Cant(sx,18),4,"spark"+i,"top");
            var m=parts[engine].AddNode("MODULE"); m.AddValue("name","ModuleEnginesFX");
            m.AddValue("thrustPercentage",OldTrim[i]); m.AddValue("EngineIgnited",true);
            m.AddValue("currentThrottle",.432); m.AddValue("stagingEnabled",false);
        }
        return rig;
    }

    static void Check(bool valid,string message)
    {
        if(!valid) throw new InvalidDataException("Freight upgrade: "+message);
    }

    public static void Run(Assembly plugin,string root)
    {
        var policy=plugin.GetType("FAMSeasons.FreightRigUpgrade",true);
        var upgrade=policy.GetMethod("Upgrade",BindingFlags.Static|BindingFlags.NonPublic);
        int Apply(ConfigNode node,bool craft) => (int)upgrade.Invoke(null,new object[]{node,craft});
        foreach(bool craft in new[]{false,true})
        {
            var loaded=FormerRig(craft);
            var parts=loaded.GetNodes("PART");
            string id=craft ? "part" : "name", pos=craft ? "pos" : "position", rot=craft ? "rot" : "rotation";
            var originalIds=parts.Select(p=>p.GetValue("uid")+"/"+p.GetValue("persistentId")).ToArray();
            var upper=parts[2].GetValue(pos);
            var fuel=parts[4].GetNode("RESOURCE").ToString(); var lockPort=parts[2].GetNode("MODULE").ToString();
            Check(Apply(loaded,craft)==5 && Apply(loaded,craft)==0,"factory load/second reload");
            Check(parts[3].GetValue(id)==Old+"Raised"+(craft ? "_83" : "") &&
                  parts[0].GetNode("MODULE").GetValue("servoIsLocked")=="True" &&
                  parts[0].GetNode("MODULE").GetNode("ACTIONS").GetNode("ServoDisgageLockAction").GetValue("actionGroup")=="Custom08",
                  "wheeled bridle or real piston lock");
            Check(loaded.GetNodes("PART").Length==9 && originalIds.SequenceEqual(parts.Select(p=>p.GetValue("uid")+"/"+p.GetValue("persistentId"))) &&
                  parts[2].GetValue(pos)==upper && parts[2].GetNode("MODULE").ToString()==lockPort &&
                  parts[4].GetNode("RESOURCE").ToString()==fuel,"part identity, cargo socket, fuel or stock port state");
            if(craft) Check(parts[2].GetValues("link").Contains(Old+"Raised_83") &&
                            parts[4].GetValues("attN").Any(s=>s.StartsWith("cargo,"+Old+"Raised_83_")),"editor crosslinks");
            else Check(Math.Abs(double.Parse(loaded.GetValue("alt"),Culture)-6100.3)<1e-6 &&
                       Math.Abs(double.Parse(loaded.GetValue("hgt"),Culture)-.8)<1e-6,"landed feet");
            for(int i=0;i<4;i++)
            {
                int sx=i<2 ? -1 : 1, sz=i%2==0 ? -1 : 1;
                var engine=parts[5+i]; var m=engine.GetNode("MODULE");
                var local=new Vector3(sx*3.54f,.24f,sz*.88f);
                Check((ConfigNode.ParseVector3(engine.GetValue(pos))-Turn*local).sqrMagnitude<.000001f &&
                      Math.Abs(Quaternion.Dot(ConfigNode.ParseQuaternion(engine.GetValue(rot)),Turn*Cant(sx,23)))>.99999 &&
                      parts[4].GetValues("attN").Any(s=>s.StartsWith("outboard"+i+","+(craft ? Spark+"_"+(85+i)+"_" : " "+(5+i)))) &&
                      engine.GetValue("istg")=="3" && m.GetValue("EngineIgnited")=="True" && m.GetValue("currentThrottle")=="0.432" &&
                      m.GetValue("stagingEnabled")=="False" && Math.Abs(double.Parse(m.GetValue("thrustPercentage"),Culture)-(i%2==0?66.023:100))<.001,
                      "Spark "+i+" seat, vector, stage, running-engine state or loaded trim");
            }
            var moved=FormerRig(craft);
            moved.GetNodes("PART")[5].SetValue(pos,"1,2,3");
            string untouched=moved.ToString();
            Check(Apply(moved,craft)==0 && moved.ToString()==untouched,"player-offset engine or bridle was moved");
            var extra=FormerRig(craft);
            var added=extra.AddNode("PART"); added.AddValue(id,craft ? "fuelTank_901" : "fuelTank");
            added.AddValue("parent",4); added.AddValue(pos,"0,2,0"); added.AddValue(rot,"0,0,0,1");
            if(craft) extra.GetNodes("PART")[4].AddValue("link","fuelTank_901");
            Check(Apply(extra,craft)==0,"extra hardware attached to lander frame");
            var custom=FormerRig(craft);
            var tuned=custom.GetNodes("PART"); tuned[0].GetNode("MODULE").SetValue("targetExtension",.2);
            tuned[5].GetNode("MODULE").SetValue("thrustPercentage",83);
            Check(Apply(custom,craft)==4 && tuned[3].GetValue(id).StartsWith(Old+(craft ? "_" : "")) &&
                  tuned[0].GetNode("MODULE").GetValue("servoIsLocked")=="False" && tuned[5].GetNode("MODULE").GetValue("thrustPercentage")=="83" &&
                  double.Parse(tuned[7].GetNode("MODULE").GetValue("thrustPercentage"),Culture)==OldTrim[2],
                  "manually tuned engine bank or raised equipment");
        }
        var tipped=FormerRig(false); tipped.SetValue("rot","1,0,0,0");
        Check(Apply(tipped,false)==4 && tipped.GetNodes("PART")[3].GetValue("name")==Old &&
              tipped.GetValue("alt")=="6100","tipped wheel load");
        var height=policy.GetMethod("SpawnHeight",BindingFlags.Static|BindingFlags.NonPublic);
        float Height(float saved,string role,params string[] kinds) => (float)height.Invoke(null,new object[]{saved,role,kinds});
        Check(Math.Abs(Height(.50f,"transporter",Old+"Raised")-.80f)<.00001f &&
              Math.Abs(Height(1.15f,"hoist","famYardSlingLiftingJibRaised")-1.45f)<.00001f &&
              Height(.50f,"transporter",Old)==.50f && Height(.96f,"transporter",Old+"Raised")==.96f,
              "previously offered Career heights");
        var folder=Path.Combine(root,"Ships","VAB");
        foreach(var file in Directory.GetFiles(folder,"FAM S2 - Sea Dragon Yard *.craft"))
            Check(Apply(ConfigNode.Load(file),true)==0,"already repaired ocean stack "+file);
        var state=ConfigNode.Load(Path.Combine(root,"saves/scenarios/FAM S2.2 Jamestown Expansion.sfs"));
        var yokes=state.GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL")
            .Where(v=>v.GetNodes("PART").Any(p=>p.GetValue("name")==Yoke)).ToArray();
        Check(yokes.Length==8 && yokes.All(v=>Apply(v,false)==0),"fresh standalone delivery ships");
        foreach(var kit in new[]{(kind:"famExpansionTransporter",title:"Surface Transporter",count:6),
                                 (kind:"famExpansionHoist",title:"Mobile Lifting Jib",count:4)})
        {
            var cargo=yokes.Single(v=>v.GetNodes("PART").Any(p=>p.GetValue("name")==kit.kind));
            var craft=ConfigNode.Load(Path.Combine(root,"Ships/SPH/FAM S2 - "+kit.title+".craft"));
            foreach(var input in new[]{(ship:craft,editor:true),(ship:cargo,editor:false)})
            {
                ConfigNode[] Wheels(ConfigNode ship) => ship.GetNodes("PART").SelectMany(p=>p.GetNodes("MODULE"))
                    .Where(m=>m.GetValue("name")=="ModuleWheelSteering").ToArray();
                var legacyFullSteer=input.ship.CreateCopy();
                foreach(var wheel in Wheels(legacyFullSteer)) wheel.SetValue("angleTweakable","25");
                var previous=legacyFullSteer.CreateCopy();
                var wheels=Wheels(previous);
                Check(wheels.Length==kit.count && wheels.All(w=>w.GetValue("steeringEnabled")=="True"),
                      "released all-wheel settings on "+kit.title);
                wheels[1].SetValue("steeringEnabled","False");
                wheels[kit.count==6 ? 4 : 3].SetValue("steeringEnabled","False");
                var custom=previous.CreateCopy();
                Wheels(custom)[0].SetValue("angleTweakable","22",true);
                string original=custom.ToString();
                Check(Apply(custom,input.editor)==0 && custom.ToString()==original,"custom steering was overwritten");
                Check(Apply(previous,input.editor)==2 && previous.ToString()==legacyFullSteer.ToString() &&
                      Apply(previous,input.editor)==0,"legacy steering, original IDs or idempotent reload on "+kit.title);
            }
        }
        var prepare=policy.GetMethod("PrepareSavedFreight",BindingFlags.Static|BindingFlags.NonPublic);
        void Prepare(ConfigNode v) => prepare.Invoke(null,new object[]{v});
        foreach(var actual in yokes)
        {
            var sample=actual.CreateCopy(); var saved=sample.GetNodes("PART"); var cargo=saved[0];
            var ports=saved.SelectMany(p=>p.GetNodes("MODULE")).Where(m=>m.GetValue("name")=="ModuleDockingNode").ToArray();
            var connected=ports.Where(m=>m.GetValue("state")=="PreAttached").ToArray();
            Check(connected.Length==2,"packaged freight must have a stock release pair");
            foreach(var m in connected) m.SetValue("state","Ready");
            connected[0].SetValue("dockUId","816",true);
            Prepare(sample);
            Check(connected.All(m=>m.GetValue("state")=="Ready") && connected[0].GetValue("dockUId")=="816",
                  "real stock mate ID was rewritten as an editor joint");
            connected[0].SetValue("dockUId","0");
            var piston=cargo.GetNodes("MODULE").FirstOrDefault(m=>m.GetValue("name")=="ModuleRoboticServoPiston");
            if(piston!=null)
            {
                piston.SetValue("servoTransformPosition","(0, 0, 0)",true);
                piston.SetValue("servoTransformRotation","(0, 0, 0, 0)",true);
                piston.SetValue("jointParentRotation","(0, 0, 0, 0)",true);
                // Genuine unlocked, moved or disconnected hardware retains its saved pose.
                var previous=sample.CreateCopy();
                var servo=previous.GetNode("PART").GetNodes("MODULE").Single(m=>m.GetValue("name")=="ModuleRoboticServoPiston");
                servo.SetValue("targetExtension",.17); servo.SetValue("servoTransformRotation","(0, 0, 0, 1)");
                var recorded=servo.ToString();
                Prepare(previous);
                Check(servo.ToString()==recorded,"worked cargo piston overwritten");
                var released=sample.CreateCopy(); var unit=released.GetNodes("PART").Single(p=>p.GetValue("name")==Yoke);
                foreach(var value in unit.values.Cast<ConfigNode.Value>().Where(v=>v.name=="attN" && v.value.StartsWith("cargo,")))
                    value.value="cargo, -1";
                string untouched=released.ToString(); Prepare(released);
                Check(released.ToString()==untouched,"released or independently driven rig was reset");
            }
            Prepare(sample);
            Check(connected.All(m=>m.GetValue("state")=="PreAttached") && ports.Except(connected).All(m=>m.GetValue("state")=="Ready"),
                  "stock free and preattached ports");
            Check(piston==null || (!piston.HasValue("servoTransformRotation") && !piston.HasValue("jointParentRotation") &&
                  !piston.HasValue("servoTransformPosition") && piston.GetValue("servoIsLocked")=="True"),"invalid CC piston snapshot left on the freight");
            string valid=sample.ToString(); Prepare(sample);
            Check(sample.ToString()==valid,"previously prepared freight changed on reload");
        }
        Console.WriteLine("Stock freight upgrades preserved rotated editor/flight attachments, live engine and docking state, custom rigs, and previous Career offers.");
    }
}
