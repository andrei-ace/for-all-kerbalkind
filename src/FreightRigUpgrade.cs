using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace FAMSeasons
{
    // Both stock file formats store poses in the ship's coordinate system. Never reorder parts:
    // stock docking records, fuel lines, staged engines and scenario ledgers reference them.
    internal static class FreightRigUpgrade
    {
        const string Yoke = "famYardFreightLander", Spark = "liquidEngineMini.v2";
        const string Tractor = "famExpansionTransporter", Jib = "famExpansionHoist";
        static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
        static readonly HashSet<string> LandedParts = new HashSet<string> {
            Yoke,Spark,Tractor,Jib,"famYardSlingTractor","famYardSlingLiftingJib","famExpansionBatteryRack",
            "dockingPort2","dockingPort3","solarPanels5","batteryBankLarge","roverWheel1"};

        sealed class Ship
        {
            internal readonly ConfigNode Vessel;
            internal readonly ConfigNode[] Parts;
            internal readonly bool Craft;
            internal readonly int[] Parents;
            readonly Dictionary<string,int> ids = new Dictionary<string,int>();
            internal Ship(ConfigNode vessel, ConfigNode[] parts, bool craft)
            {
                Vessel=vessel; Parts=parts; Craft=craft;
                Parents=Enumerable.Repeat(-1,parts.Length).ToArray();
                for(int i=0;i<parts.Length;i++) ids[Id(i)]=i;
                for(int i=0;i<parts.Length;i++)
                {
                    if(craft)
                    {
                        foreach(string name in parts[i].GetValues("link"))
                            if(ids.TryGetValue(name,out int child)) Parents[child]=i;
                    }
                    else if(int.TryParse(parts[i].GetValue("parent"),out int parent) && parent!=i &&
                            parent>=0 && parent<parts.Length) Parents[i]=parent;
                }
            }
            internal string Id(int i) => Craft ? Parts[i].GetValue("part") : i.ToString(Culture);
            internal string Kind(int i) => i<0 ? null : Craft ? Id(i).Substring(0,Id(i).LastIndexOf('_')) : Parts[i].GetValue("name");
            internal Vector3 Pos(int i) => ConfigNode.ParseVector3(Parts[i].GetValue(Craft ? "pos" : "position"));
            internal Quaternion Rot(int i) => ConfigNode.ParseQuaternion(Parts[i].GetValue(Craft ? "rot" : "rotation"));
            internal Vector3 Point(int i, Vector3 local) => Pos(i)+Rot(i)*local;
            internal int Seat(int i,string name)
            {
                if(i<0) return -1;
                string entry=null;
                foreach(string value in Parts[i].GetValues("attN"))
                    if(value.StartsWith(name+",",StringComparison.Ordinal))
                    {
                        if(entry!=null) return -1;
                        entry=value;
                    }
                if(entry==null) return -1;
                string key=entry.Substring(entry.IndexOf(',')+1).Trim();
                if(Craft && key.Contains("|"))
                {
                    int split=key.LastIndexOf('_');
                    if(split<1) return -1;
                    key=key.Substring(0,split);
                }
                return ids.TryGetValue(key,out int n) ? n : -1;
            }
            internal bool AmbiguousSeat(int i,string seat) =>
                Parts[i].GetValues("attN").Count(s=>s.StartsWith(seat+",",StringComparison.Ordinal))>1;
            internal void ChangeSeat(int i,string from,string to,int other,string coordinates)
            {
                var part=Parts[i];
                var values=part.values.Cast<ConfigNode.Value>().Where(v=>v.name=="attN").ToArray();
                var old=values.Single(v=>v.value.StartsWith(from+",",StringComparison.Ordinal));
                string occupied=to+(Craft ? "," : ", ")+Id(other)+(Craft ? "_"+coordinates : "");
                if(from==to) old.value=occupied;
                else
                {
                    var replacement=values.FirstOrDefault(v=>v.value.StartsWith(to+",",StringComparison.Ordinal));
                    if(Craft) {
                        if(replacement!=null) part.values.Remove(replacement);
                        old.value=occupied;
                        return;
                    }
                    old.value=from+", -1";
                    if(replacement==null) part.AddValue("attN",occupied); else replacement.value=occupied;
                }
            }
            internal HashSet<int> Branch(int a,int b)
            {
                var branch=new HashSet<int>{a};
                var queue=new Queue<int>(); queue.Enqueue(a);
                while(queue.Count>0)
                {
                    int next=queue.Dequeue();
                    for(int i=0;i<Parts.Length;i++)
                        if(i!=b && (Parents[i]==next || Parents[next]==i) && branch.Add(i)) queue.Enqueue(i);
                }
                return branch;
            }
            internal void Offset(IEnumerable<int> group,Vector3 delta)
            {
                foreach(int i in group)
                    Parts[i].SetValue(Craft ? "pos" : "position",ConfigNode.WriteVector(Pos(i)+delta));
            }
            internal void RefreshOffset(int i)
            {
                if(Craft && Parents[i]>=0)
                    Parts[i].SetValue("attPos0",ConfigNode.WriteVector(Pos(i)-Pos(Parents[i])),true);
            }
            internal void Rename(int i,string name)
            {
                if(!Craft)
                {
                    if(Parts[i].GetValue("rTrf")==Kind(i)) Parts[i].SetValue("rTrf",name);
                    Parts[i].SetValue("name",name);
                    return;
                }
                string before=Id(i), after=name+before.Substring(before.LastIndexOf('_'));
                foreach(var part in Parts)
                    foreach(var value in part.values.Cast<ConfigNode.Value>())
                    {
                        if((value.name=="link" || value.name=="sym" || value.name=="part") && value.value==before)
                            value.value=after;
                        if(value.name!="attN" && value.name!="srfN") continue;
                        int comma=value.value.IndexOf(',');
                        if(comma<0) continue;
                        string other=value.value.Substring(comma+1).TrimStart();
                        if(other==before || other.StartsWith(before+"_",StringComparison.Ordinal))
                            value.value=value.value.Substring(0,comma+1)+after+other.Substring(before.Length);
                    }
                ids.Remove(before); ids[after]=i;
            }
        }

        static bool Close(Vector3 a,Vector3 b) => (a-b).sqrMagnitude<.000225f;
        static bool Aligned(Quaternion a,Quaternion b) => Math.Abs(Quaternion.Dot(a,b))>.99996f;
        static Quaternion Cant(int side,double degrees)
        {
            double radians=degrees*Math.PI/360;
            return new Quaternion(0,0,(float)(side*Math.Sin(radians)),(float)Math.Cos(radians));
        }

        // The released ocean stacks trimmed their four stock Sparks at the loaded centre of mass.
        // Keep custom limiters and the full-thrust setting of a surfaced or empty lander.
        static readonly Dictionary<string,double[][]> FactoryTrim = new Dictionary<string,double[][]> {
            { Jib,new[]{new[]{16.938,100,16.938,100},new[]{4.498,100,4.498,100}} },
            { Tractor,new[]{new[]{72.328,100,72.328,100},new[]{66.023,100,66.023,100}} },
            { "famExpansionJunction",new[]{new[]{99.254,99.254,100,100},new[]{99.320,99.320,100,100}} },
            { "famExpansionElbow",new[]{new[]{85.904,100,85.548,99.586},new[]{82.245,100,81.935,99.622}} }
        };
        static void Trim(Ship ship,int yoke,int[] engines)
        {
            int sling=ship.Seat(yoke,"cargo"), upper=ship.Seat(sling,"cargo"), lower=ship.Seat(upper,"top");
            string kind=ship.Kind(ship.Seat(lower,"bottom"));
            if(kind==null || !FactoryTrim.TryGetValue(kind,out var setting) || ship.Seat(lower,"top")!=upper) return;
            var motors=engines.Select(i=>Module(ship.Parts[i],"ModuleEnginesFX")).ToArray();
            for(int i=0;i<motors.Length;i++)
                if(motors[i]==null || !double.TryParse(motors[i].GetValue("thrustPercentage") ?? "100",NumberStyles.Float,Culture,out double old) ||
                   Math.Abs(old-setting[0][i])>.0015) return;
            for(int i=0;i<motors.Length;i++)
                motors[i].SetValue("thrustPercentage",setting[1][i].ToString("0.###",Culture),true);
        }

        static int Engines(Ship ship,int yoke)
        {
            var bank=new int[4];
            for(int i=0;i<4;i++)
            {
                int sx=i<2 ? -1 : 1, sz=i%2==0 ? -1 : 1;
                int engine=bank[i]=ship.Seat(yoke,"spark"+i);
                if(ship.Kind(engine)!=Spark || ship.Parents[engine]!=yoke || ship.Seat(engine,"top")!=yoke ||
                   ship.AmbiguousSeat(yoke,"outboard"+i) || ship.Seat(yoke,"outboard"+i)>=0 || ship.Parents.Contains(engine) ||
                   !Close(ship.Pos(engine),ship.Point(yoke,new Vector3(sx*3.16f,-2.01f,sz*1.14f))) ||
                   !Aligned(ship.Rot(engine),ship.Rot(yoke)*Cant(sx,18))) return 0;
            }
            Trim(ship,yoke,bank);
            for(int i=0;i<4;i++)
            {
                int sx=i<2 ? -1 : 1, sz=i%2==0 ? -1 : 1, engine=bank[i];
                var seat=new Vector3(sx*3.54f,-2.01f,sz*.88f);
                string coordinates=(sx<0 ? "-" : "")+"3.54|-2.01|"+(sz<0 ? "-" : "")+"0.88";
                ship.ChangeSeat(yoke,"spark"+i,"outboard"+i,engine,coordinates);
                ship.Offset(new[]{engine},ship.Point(yoke,seat)-ship.Pos(engine));
                var rotation=ConfigNode.WriteQuaternion(ship.Rot(yoke)*Cant(sx,23));
                var part=ship.Parts[engine];
                part.SetValue(ship.Craft ? "rot" : "rotation",rotation);
                if(ship.Craft) part.SetValue("attRot0",rotation,true);
                ship.RefreshOffset(engine);
            }
            return 4;
        }

        static ConfigNode Module(ConfigNode part,string name) =>
            part.GetNodes("MODULE").FirstOrDefault(m=>m.GetValue("name")==name);

        static bool AtRest(ConfigNode piston)
        {
            if(piston==null) return false;
            if(string.Equals(piston.GetValue("servoIsMotorized"),"False",StringComparison.OrdinalIgnoreCase) ||
               string.Equals(piston.GetValue("servoMotorIsEngaged"),"False",StringComparison.OrdinalIgnoreCase)) return false;
            foreach(string k in new[]{"targetExtension","currentExtension","launchPosition"})
                if(piston.HasValue(k) && (!double.TryParse(piston.GetValue(k),NumberStyles.Float,Culture,out var n) ||
                                          Math.Abs(n)>.005)) return false;
            string position=piston.GetValue("servoTransformPosition");
            if(position!=null && ConfigNode.ParseVector3(position.Trim('(',')')).sqrMagnitude>.000025f) return false;
            string binding=piston.GetNode("ACTIONS")?.GetNode("ServoDisgageLockAction")?.GetValue("actionGroup");
            return binding==null || binding=="None" || binding=="Custom08";
        }

        static int Sling(Ship ship,int yoke)
        {
            int sling=ship.Seat(yoke,"cargo");
            string name=ship.Kind(sling);
            bool tractor=name=="famYardSlingTractor";
            if(!tractor && name!="famYardSlingLiftingJib") return 0;
            string port=tractor ? "dockingPort2" : "dockingPort3";
            int upper=ship.Seat(sling,"cargo"), lower=ship.Seat(upper,"top");
            if(ship.Kind(upper)!=port || ship.Seat(sling,"frame")!=yoke || ship.Seat(upper,"bottom")!=sling ||
               !Close(ship.Pos(sling),ship.Pos(yoke)) || !Aligned(ship.Rot(sling),ship.Rot(yoke)) ||
               !Aligned(ship.Rot(upper),ship.Rot(sling)*new Quaternion(1,0,0,0))) return 0;
            var seat=tractor ? new Vector3(0,-2.0171168f,0) : new Vector3(0,2.3248228f,.14f);
            if(!Close(ship.Pos(upper),ship.Point(sling,seat))) return 0;
            ConfigNode piston=null;
            if(lower>=0)
            {
                int cargo=ship.Seat(lower,"bottom");
                if(ship.Kind(lower)!=port || ship.Seat(lower,"top")!=upper ||
                   ship.Kind(cargo)!=(tractor ? Tractor : Jib) || ship.Seat(cargo,tractor ? "top" : "handling")!=lower)
                    return 0;
                piston=Module(ship.Parts[cargo],"ModuleRoboticServoPiston");
                if(!AtRest(piston)) return 0;
            }
            bool landed=!ship.Craft && ship.Vessel.GetValue("sit")=="LANDED";
            if(landed && Enumerable.Range(0,ship.Parts.Length).Any(i=>!LandedParts.Contains(ship.Kind(i)))) return 0;
            if(landed)
            {
                if(!double.TryParse(ship.Vessel.GetValue("lat"),NumberStyles.Float,Culture,out double lat) ||
                   !double.TryParse(ship.Vessel.GetValue("lon"),NumberStyles.Float,Culture,out double lon) ||
                   !ship.Vessel.HasValue("rot")) return 0;
                lat*=Math.PI/180; lon*=Math.PI/180;
                var radial=new Vector3((float)(Math.Cos(lat)*Math.Cos(lon)),(float)Math.Sin(lat),(float)(Math.Cos(lat)*Math.Sin(lon)));
                var up=ConfigNode.ParseQuaternion(ship.Vessel.GetValue("rot"))*(ship.Rot(yoke)*Vector3.up);
                if(Vector3.Dot(up,radial)<.978f) return 0; // A tipped lander needs recovery in its existing pose.
            }
            var carrier=ship.Branch(sling,upper);
            var cargoSide=ship.Branch(upper,sling);
            if(carrier.Count+cargoSide.Count!=ship.Parts.Length || carrier.Overlaps(cargoSide)) return 0;
            bool moveCarrier=cargoSide.Any(i=>ship.Parents[i]<0);
            double oldHeight=0,oldAltitude=0;
            if(landed && moveCarrier && (!double.TryParse(ship.Vessel.GetValue("hgt"),NumberStyles.Float,Culture,out oldHeight) ||
               oldHeight<0 || !double.TryParse(ship.Vessel.GetValue("alt"),NumberStyles.Float,Culture,out oldAltitude))) return 0;
            var delta=ship.Rot(sling)*(Vector3.up*.30f);
            ship.Offset(moveCarrier ? carrier : cargoSide,moveCarrier ? -delta : delta);
            ship.RefreshOffset(moveCarrier ? sling : upper);
            if(landed && moveCarrier)
            {
                // The vessel origin belongs to the load. Leave the lander's four feet on the original ground.
                ship.Vessel.SetValue("alt",(oldAltitude+.30).ToString("R",Culture));
                ship.Vessel.SetValue("hgt",(oldHeight+.30).ToString("R",Culture));
            }
            ship.ChangeSeat(sling,"cargo","cargo",upper,tractor ? "0|-1.71712|0" : "0|2.62482|0.14");
            ship.Rename(sling,name+"Raised");
            if(piston!=null)
            {
                piston.SetValue("servoIsLocked",true,true);
                var actions=piston.GetNode("ACTIONS") ?? piston.AddNode("ACTIONS");
                var unlock=actions.GetNode("ServoDisgageLockAction") ?? actions.AddNode("ServoDisgageLockAction");
                unlock.SetValue("actionGroup","Custom08",true);
            }
            return 1;
        }

        // SpawnVessel on an older offer loads the current installed blueprint but still uses
        // the offer's saved reference height. Use the higher datum only when that fitting exists.
        internal static float SpawnHeight(float height,string role,IEnumerable<string> partNames)
        {
            if(role=="transporter" && Math.Abs(height-.50f)<.001f && partNames.Contains("famYardSlingTractorRaised") ||
               role=="hoist" && Math.Abs(height-1.15f)<.001f && partNames.Contains("famYardSlingLiftingJibRaised"))
                return height+.30f;
            return height;
        }

        static bool UninitializedRotation(ConfigNode node,string field)
        {
            string value=node.GetValue(field);
            if(value==null) return false;
            var rotation=ConfigNode.ParseQuaternion(value.Trim('(',')'));
            return Quaternion.Dot(rotation,rotation)<1e-10f;
        }

        static void PrepareFreight(int count,Func<int,string> kind,Func<int,string,int> seat,Func<int,string,ConfigNode> module)
        {
            for(int yoke=0;yoke<count;yoke++)
            {
                if(kind(yoke)!=Yoke) continue;
                int sling=seat(yoke,"cargo"), upper=seat(sling,"cargo"), lower=seat(upper,"top"), cargo=seat(lower,"bottom");
                if(sling<0 || upper<0 || lower<0 || cargo<0 ||
                   !kind(sling).StartsWith("famYardSling",StringComparison.Ordinal) || seat(sling,"frame")!=yoke ||
                   (kind(upper)!="dockingPort2" && kind(upper)!="dockingPort3") || kind(lower)!=kind(upper) ||
                   seat(upper,"bottom")!=sling || seat(lower,"top")!=upper ||
                   seat(cargo,kind(cargo)==Tractor ? "top" : "handling")!=lower) continue;
                // CC saves editor-loaded prefabs before their flight FSM starts. These two stock
                // top faces are already one physical preattached joint. Free service ports and
                // live field couplings (with nonzero mate IDs) keep their own FSM and actions.
                var locks=new[]{module(upper,"ModuleDockingNode"),module(lower,"ModuleDockingNode")};
                if(!locks.All(m=>m!=null && (m.GetValue("state")=="Ready" || m.GetValue("state")=="PreAttached") &&
                    (m.GetValue("dockUId") ?? "0")=="0")) continue;
                foreach(var m in locks) m.SetValue("state","PreAttached");
                if(kind(cargo)!=Tractor && kind(cargo)!=Jib) continue;
                var piston=module(cargo,"ModuleRoboticServoPiston");
                if(!AtRest(piston) || !UninitializedRotation(piston,"servoTransformRotation") ||
                   !UninitializedRotation(piston,"jointParentRotation")) continue;
                // Breaking Ground treats the presence of these values as real motion saved
                // from flight. Let the stock servo initialize its bearings from its model.
                piston.RemoveValue("servoTransformRotation");
                piston.RemoveValue("jointParentRotation");
                piston.RemoveValue("servoTransformPosition");
            }
        }

        internal static void PrepareSavedFreight(ConfigNode vessel)
        {
            if(vessel==null) return;
            var parts=vessel.GetNodes("PART");
            if(!parts.Any(p=>p.GetValue("name")==Yoke)) return;
            var ship=new Ship(vessel,parts,false);
            PrepareFreight(parts.Length,ship.Kind,ship.Seat,(i,name)=>Module(parts[i],name));
        }

        internal static void PrepareNewFreight(ProtoVessel vessel)
        {
            var parts=vessel.protoPartSnapshots;
            int Seat(int index,string name)
            {
                if(index<0) return -1;
                var node=parts[index].attachNodes?.FirstOrDefault(n=>n.id==name);
                return node==null || node.partIdx<0 || node.partIdx>=parts.Count ? -1 : node.partIdx;
            }
            PrepareFreight(parts.Count,i=>parts[i].partName,Seat,
                (i,name)=>parts[i].modules.FirstOrDefault(m=>m.moduleName==name)?.moduleValues);
        }

        static int UpgradeStand(Ship ship,int yoke)
        {
            // A player may have mounted a custom tank, ladder or auxiliary engine on the
            // reaction frame. Preserve such a build's routing and original compatible saddles.
            int sling=ship.Seat(yoke,"cargo"), lower=ship.Seat(yoke,"lower"), upper=ship.Seat(yoke,"upper");
            for(int i=0;i<ship.Parts.Length;i++)
            {
                if(i==yoke || (ship.Parents[i]!=yoke && ship.Parents[yoke]!=i)) continue;
                string kind=ship.Kind(i);
                if(kind==Spark || kind=="solarPanels5" || (i==sling && kind.StartsWith("famYardSling",StringComparison.Ordinal)) ||
                   ((i==lower || i==upper) && (kind=="famYardLaunchAdapter" || kind=="famYardFreightRing"))) continue;
                return 0;
            }
            int engines=Engines(ship,yoke);
            return engines==0 ? 0 : engines+Sling(ship,yoke);
        }

        // Stock steering recalculates its turning centre as the jib picks up a load.
        // Let each axle follow that turn without dragging a fixed pair across the ground.
        static int UpgradeAxles(Ship ship,int body,bool jib)
        {
            var wheels=Enumerable.Range(0,ship.Parts.Length)
                .Where(i=>ship.Parents[i]==body && ship.Kind(i)=="roverWheel1").ToArray();
            var axles=jib ? new[]{-1.88f,1.10f} : new[]{-1.18f,0f,1.18f};
            if(wheels.Length!=2*axles.Length) return 0;
            var seats=new HashSet<int>();
            var fixedPairs=new List<ConfigNode>();
            var origin=ship.Pos(body);
            var rotation=ship.Rot(body);
            var inverse=new Quaternion(-rotation.x,-rotation.y,-rotation.z,rotation.w);
            foreach(int i in wheels)
            {
                var local=inverse*(ship.Pos(i)-origin);
                int row=Array.FindIndex(axles,z=>Math.Abs(z-local.z)<.015f);
                float halfTrack=jib ? 2.24f : 1.015f;
                float height=jib ? -.78893f : -.13893f;
                if(row<0 || Math.Abs(Math.Abs(local.x)-halfTrack)>.015f || Math.Abs(local.y-height)>.015f ||
                   !seats.Add(2*row+(local.x>0 ? 1 : 0))) return 0;
                var steering=Module(ship.Parts[i],"ModuleWheelSteering");
                bool oldEnabled=jib ? row==0 : row!=1;
                if(steering==null || !bool.TryParse(steering.GetValue("steeringEnabled"),out bool enabled) ||
                   enabled!=oldEnabled || steering.GetValue("steeringInvert")?.Equals("True",StringComparison.OrdinalIgnoreCase)==true)
                    return 0;
                string angle=steering.GetValue("angleTweakable");
                if(angle!=null && (!float.TryParse(angle,NumberStyles.Float,Culture,out float degrees) ||
                                   !(Math.Abs(degrees-25)<.001f))) return 0;
                if(!enabled) fixedPairs.Add(steering);
            }
            // Only migrate the old factory settings. Other wheel layouts and adjusted pairs keep their values.
            foreach(var steering in fixedPairs) steering.SetValue("steeringEnabled","True");
            return fixedPairs.Count;
        }

        internal static int Upgrade(ConfigNode vessel,bool craft)
        {
            if(vessel==null) return 0;
            var parts=vessel.GetNodes("PART");
            bool Present(ConfigNode p,string kind) => craft
                ? p.GetValue("part")?.StartsWith(kind+"_",StringComparison.Ordinal)==true
                : p.GetValue("name")==kind;
            if(!parts.Any(p=>Present(p,Yoke) || Present(p,Tractor) || Present(p,Jib))) return 0;
            if(parts.Any(p=>p.GetValue(craft ? "pos" : "position")==null || p.GetValue(craft ? "rot" : "rotation")==null ||
                (craft ? (p.GetValue("part") ?? "").LastIndexOf('_')<1 : string.IsNullOrEmpty(p.GetValue("name"))))) return 0;
            if(craft && parts.Select(p=>p.GetValue("part")).Distinct().Count()!=parts.Length) return 0;
            var ship=new Ship(vessel,parts,craft);
            int changed=0;
            for(int i=0;i<parts.Length;i++)
            {
                switch(ship.Kind(i))
                {
                    case Yoke: changed+=UpgradeStand(ship,i); break;
                    case Tractor: changed+=UpgradeAxles(ship,i,false); break;
                    case Jib: changed+=UpgradeAxles(ship,i,true); break;
                }
            }
            return changed;
        }
    }
}
