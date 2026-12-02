using System.Linq;
using UnityEngine;

namespace FAMSeasons
{
    // The Season 2 preview ferry used both the Season 1 fixed-foot frame and four LT-05s.
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class FAMRescueFrameUpgrade : MonoBehaviour
    {
        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            GameEvents.onProtoVesselLoad.Add(LoadVessel);
        }

        private void OnDestroy() => GameEvents.onProtoVesselLoad.Remove(LoadVessel);

        private void LoadVessel(GameEvents.FromToAction<ProtoVessel, ConfigNode> loaded)
        {
            // A newly spawned vessel can raise this event without serialized save data.
            if (loaded.to == null) return;
            var parts = loaded.to.GetNodes("PART");
            var frame = parts.FirstOrDefault(p => p.GetValue("cid") == "2027161485" && p.GetValue("name") == "famLSAMDriveFrame");
            if (frame == null) return;
            if (!parts.Any(p => p.GetValue("name") == "famRescueTank")) return;
            var tank = parts.FirstOrDefault(p => p.GetValue("name") == "famLSAMDriveTank" && p.GetValue("cid") == "265500443");
            if (tank == null) return;
            var tankIndex = System.Array.IndexOf(parts,tank).ToString();
            var legs = parts.Where(p => p.GetValue("name") == "miniLandingLeg" && p.GetValue("parent") == tankIndex).ToArray();
            if (legs.Length != 4) return;

            frame.SetValue("name", "famLSAMRescueFrame");
            var center = ConfigNode.ParseVector3(tank.GetValue("position"));
            var rotation = ConfigNode.ParseQuaternion(tank.GetValue("rotation"));
            foreach (var leg in legs)
            {
                var offset = Quaternion.Inverse(rotation) * (ConfigNode.ParseVector3(leg.GetValue("position")) - center);
                var radial = new Vector3(offset.x,0,offset.z);
                // Correct only the authored preview mounts. Preserve any editor offsets made by the player.
                if (Mathf.Abs(radial.magnitude - 1.258678f) > .003f || Mathf.Abs(offset.y + .241441f) > .003f) continue;
                var seated = center + rotation * (offset + .055f*radial.normalized + .090f*Vector3.up);
                leg.SetValue("position", ConfigNode.WriteVector(seated));
            }
        }
    }
}
