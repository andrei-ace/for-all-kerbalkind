using System;
using System.Collections.Generic;
using System.Linq;
using CommNet;
using UnityEngine;

// Read the actual radio path and joints in the isolated native flight.
internal static class YardFreightDiagnostics
{
    static string Radio(Vessel vessel)
    {
        var link = vessel.connection;
        if (link == null || link.Comm == null) return $"{vessel.vesselName} ({vessel.vesselType}), no network node: module={link != null}, vessel component={vessel.GetComponent<CommNetVessel>() != null}";
        var node = link.Comm;
        string crew = string.Join(",", vessel.GetVesselCrew().Select(k => k.name + "/" + k.trait + "/inactive=" + k.inactive));
        string radios = string.Join(",", vessel.FindPartModulesImplementing<ModuleDataTransmitter>().Select(
            a => a.antennaType + "/" + a.antennaPower + "/enabled=" + a.isEnabled));
        return $"{vessel.vesselName} ({vessel.vesselType}), {vessel.CurrentControlLevel}/{link.ControlState}, " +
               $"canComm={link.CanComm} linked={link.IsConnected} home={link.IsConnectedHome} " +
               $"source={node.isControlSource}/{node.isControlSourceMultiHop} range={node.antennaTransmit.power}/{node.antennaRelay.power} " +
               $"controlPath={link.ControlPath?.Count} strength={link.SignalStrength:F3}, pilot={crew}, radios={radios}";
    }

    internal static void Record(Part frame, Part cargo, bool showStations)
    {
        var vessels = new[] {frame.vessel, cargo.vessel};
        string rbody(Rigidbody r) => r == null ? "none" : r.name + "#" + r.GetInstanceID();
        string ancestry(Transform t) {
            var names = new List<string>();
            for(;t!=null;t=t.parent) names.Add(t.name+"#"+t.GetInstanceID());
            return string.Join("/",names);
        }
        Debug.Log($"[FAM Cargo Bodies] same rb={frame.rb==cargo.rb}, {rbody(frame.rb)} vs {rbody(cargo.rb)}, " +
                  $"origins {ancestry(frame.transform)} | {ancestry(cargo.transform)}, " +
                  $"packed {frame.vessel.packed}/{cargo.vessel.packed}, velocities {frame.rb?.velocity}/{cargo.rb?.velocity}");
        var bodies = new Dictionary<Rigidbody,Part>();
        foreach(var v in vessels)
            foreach(var p in v.parts) {
                if(p.rb!=null) bodies[p.rb]=p;
                foreach(var rb in p.GetComponentsInChildren<Rigidbody>(true)) {
                    var owner=rb.GetComponentInParent<Part>();
                    if(owner!=null) bodies[rb]=owner;
                }
            }
        Part bodyOwner(Rigidbody rb) {
            if(rb==null) return null;
            return bodies.TryGetValue(rb,out var owner) ? owner : rb.GetComponentInParent<Part>();
        }
        foreach(var joint in UnityEngine.Object.FindObjectsOfType<Joint>()) {
            var a=bodyOwner(joint.GetComponent<Rigidbody>());
            var b=bodyOwner(joint.connectedBody);
            if(a==null && b==null || a?.vessel==b?.vessel ||
               !vessels.Contains(a?.vessel) && !vessels.Contains(b?.vessel)) continue;
            Debug.Log($"[FAM Cargo Joint] {joint.name} {joint.GetType().Name} " +
                      $"{a?.partInfo?.name}/{a?.flightID} ({a?.vessel?.vesselName}) -> " +
                      $"{b?.partInfo?.name}/{b?.flightID} ({b?.vessel?.vesselName}); " +
                      $"world={joint.connectedBody==null}, force={joint.currentForce.magnitude:F1} torque={joint.currentTorque.magnitude:F1}");
        }
        CrossContacts(frame.vessel,cargo.vessel);
        foreach(var wheel in cargo.vessel.FindPartModulesImplementing<ModuleWheelBase>()) {
            var host=wheel.wheelColliderHost;
            if(host==null) continue;
            var ray=Physics.RaycastAll(host.position+host.up*.02f,-host.up,1.35f,~0,QueryTriggerInteraction.Ignore)
                          .OrderBy(h=>h.distance).FirstOrDefault(h=>h.collider.GetComponentInParent<Part>()?.vessel!=cargo.vessel);
            Debug.Log($"[FAM Cargo Wheel] {wheel.part.flightID} above {ray.collider?.name}/{ray.collider?.GetComponentInParent<Part>()?.partInfo?.name}, " +
                      $"distance={ray.distance:F3}, up={host.up}");
            foreach(var wc in host.GetComponentsInChildren<WheelCollider>(true))
                if(wc.enabled && wc.GetGroundHit(out WheelHit hit))
                    Debug.Log($"[FAM Cargo Wheel Unity] {wc.name} hits {hit.collider?.name}/{hit.collider?.GetComponentInParent<Part>()?.partInfo?.name}, force={hit.force:F2}");
        }
        foreach (var vessel in vessels) {
            if (showStations) Debug.Log("[FAM Cargo Radio] " + Radio(vessel));
            foreach (var port in vessel.FindPartModulesImplementing<ModuleDockingNode>()) {
                var other = port.otherNode;
                Debug.Log($"[FAM Cargo Dock] {vessel.vesselName}/{port.part.flightID} {port.state}/" +
                          $"{port.fsm?.CurrentState?.name}, opposite={other?.part?.flightID}, " +
                          $"node={port.nodeTransform.position}, up={port.nodeTransform.forward}");
            }
        }
        if (showStations)
            foreach (var station in FlightGlobals.VesselsLoaded.Where(v => !vessels.Contains(v) && v.GetCrewCount() > 0))
                Debug.Log("[FAM Cargo Station] " + Radio(station));
    }
    internal static void CrossContacts(Vessel frame,Vessel cargo)
    {
        Collider[] colliders(Vessel v) => v.parts.SelectMany(p=>p.GetComponentsInChildren<Collider>(true))
            .Where(c=>c.enabled && c.gameObject.activeInHierarchy && !c.isTrigger && !(c is WheelCollider) &&
                c.GetComponentInParent<Part>()?.vessel==v).Distinct().ToArray();
        bool convex(Collider c) => c is BoxCollider || c is SphereCollider || c is CapsuleCollider || c is MeshCollider m && m.convex;
        var aSet=colliders(frame);
        var bSet=colliders(cargo);
        string nearest="none";
        float gap=float.MaxValue;
        int n=0;
        foreach(var a in aSet)
            foreach(var b in bSet) {
                var near=a.bounds;near.Expand(1.0f);
                if(!near.Intersects(b.bounds) || !convex(a) && !convex(b)) continue;
                bool ignored=Physics.GetIgnoreLayerCollision(a.gameObject.layer,b.gameObject.layer) || Physics.GetIgnoreCollision(a,b);
                string pair=$"{a.GetComponentInParent<Part>()?.partInfo?.name}/{a.name} & {b.GetComponentInParent<Part>()?.partInfo?.name}/{b.name}";
                if(Physics.ComputePenetration(a,a.transform.position,a.transform.rotation,b,b.transform.position,b.transform.rotation,out Vector3 axis,out float depth)) {
                    ++n;
                    Debug.Log($"[FAM Cargo Contact] {pair}, depth={depth:F4} m direction={axis}, ignored={ignored}");
                } else if(convex(a) && convex(b)) {
                    Vector3 x=a.ClosestPoint(b.bounds.center), y=b.ClosestPoint(x);
                    for(int i=0;i<4;i++){ x=a.ClosestPoint(y);y=b.ClosestPoint(x); }
                    float d=Vector3.Distance(x,y);
                    if(d<gap){gap=d;nearest=pair+" ignored="+ignored;}
                }
            }
        Debug.Log($"[FAM Cargo Clearance] {aSet.Length} x {bSet.Length} live solids, {n} overlaps, closest gap={gap:F4} m ({nearest})");
    }

}
