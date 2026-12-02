using System;
using System.Linq;
using UnityEngine;

namespace FAMSeasons
{
    // Read the old one-piece elevon before KSP matches its saved modules to the new wing prefab.
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class FAMAircraftControlUpgrade : MonoBehaviour
    {
        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            GameEvents.onProtoVesselLoad.Add(LoadVessel);
        }

        private void OnDestroy() => GameEvents.onProtoVesselLoad.Remove(LoadVessel);

        private static ConfigNode Module(ConfigNode part, string name) =>
            part.GetNodes("MODULE").FirstOrDefault(m => m.GetValue("name") == name);

        private static void SplitSurface(ConfigNode wing, bool carrier)
        {
            var modules = wing.GetNodes("MODULE").Where(m => m.GetValue("name") == "ModuleControlSurface").ToArray();
            if (modules.Length != 1 || !modules[0].HasValue("ignoreRoll")) return;
            var inner = modules[0];
            var outer = new ConfigNode("MODULE");
            outer.AddValue("name", "ModuleControlSurface");
            foreach (string key in new[] { "isEnabled", "authorityLimiter", "ignoreRoll" })
                if (inner.HasValue(key)) outer.AddValue(key, inner.GetValue(key));
            outer.AddValue("ignorePitch", true);
            outer.AddValue("ignoreYaw", true);
            // The original deployment state, actions and pilot's pitch setting stay on the inboard panel.
            inner.SetValue("ignoreRoll", true, true);
            inner.SetValue("ignoreYaw", true, true);
            if (carrier) inner.SetValue("ignorePitch", true, true);
            wing.RemoveNode(inner);
            wing.AddNode(outer);
            wing.AddNode(inner);
        }

        private void LoadVessel(GameEvents.FromToAction<ProtoVessel, ConfigNode> loaded)
        {
            if (loaded.to == null) return;
            var parts = loaded.to.GetNodes("PART");
            foreach (var part in parts)
            {
                string kind = part.GetValue("name");
                if (kind == "famDeltaPanel" || kind == "famDeltaPanelR") SplitSurface(part, false);
                if (kind == "famCarrierWing" || kind == "famCarrierWingR") SplitSurface(part, true);
                if (kind != "SmallGearBay" && kind != "GearSmall") continue;
                int index;
                if (!int.TryParse(part.GetValue("parent"), out index) || index < 0 || index >= parts.Length) continue;
                var parent = parts[index];
                bool carrier = kind == "GearSmall";
                if (parent.GetValue("name") != (carrier ? "famCarrier" : "famPathfinder")) continue;
                var center = ConfigNode.ParseVector3(parent.GetValue("position"));
                var rotation = ConfigNode.ParseQuaternion(parent.GetValue("rotation"));
                var mount = Quaternion.Inverse(rotation) * (ConfigNode.ParseVector3(part.GetValue("position")) - center);
                var side = Math.Sign(mount.x);
                if (!carrier)
                {
                    if (side != 0 && Vector3.Distance(mount, new Vector3(side*.73f,-1.65f,.52f)) < .003f)
                        part.SetValue("position", ConfigNode.WriteVector(center + rotation*(mount + Vector3.up*.15f)));
                    continue;
                }
                bool nose = Vector3.Distance(mount, new Vector3(0,4.92f,1.12f)) < .003f;
                if (!nose && (side == 0 || Vector3.Distance(mount,new Vector3(side*.78f,-.90f,1.10f)) >= .003f)) continue;
                var tire = Module(part,"ModuleWheelBase");
                var steer = Module(part,"ModuleWheelSteering");
                var brakes = Module(part,"ModuleWheelBrakes");
                if (tire?.GetValue("autoFriction") != "True" || steer?.GetValue("steeringEnabled") != "True" ||
                    steer.GetValue("angleTweakable") != "30" || steer.GetValue("steeringInvert") != "False" ||
                    brakes?.GetValue("brakeTweakable") != "50") continue;
                tire.SetValue("autoFriction",false);
                tire.SetValue("frictionMultiplier",nose ? "0.35" : "1.5",true);
                steer.SetValue("steeringEnabled",nose);
                if (nose) steer.SetValue("angleTweakable",15);
                brakes.SetValue("brakeTweakable",nose ? 0 : 75);
            }
        }
    }
}
