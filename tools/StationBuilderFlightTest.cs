using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Expansions.Serenity;
using UnityEngine;

public sealed partial class CareerOfferSmoke
{
    static void MoveJoint(BaseServo servo, float angle)
    {
        servo.DisengageServoLock();
        var field = servo.Fields["targetAngle"];
        var previous = field.GetValue(servo);
        field.SetValue(angle, servo);
        field.uiControlFlight.onFieldChanged?.Invoke(field, previous);
    }
    static Quaternion JointRotation(BaseServo joint) => Quaternion.Inverse(joint.part.FindModelTransform("BottomJoint").rotation) *
        joint.part.FindModelTransform("TopJoint").rotation;

    static IEnumerator PositionArm(BaseServo[] joints, Quaternion[] rest, float[] targets)
    {
        Need(TimeWarp.CurrentRateIndex == 0, "Arm must run at normal physics speed");
        for (int i = 0; i < joints.Length; i++) MoveJoint(joints[i], targets[i]);
        Func<int,float> angle = i => Quaternion.Angle(rest[i], JointRotation(joints[i]));
        Func<bool> reached = () => Enumerable.Range(0,joints.Length).All(i => Math.Abs(angle(i) - Math.Abs(targets[i])) <= 2);
        double began = Planetarium.GetUniversalTime();
        float deadline = Time.realtimeSinceStartup + 60;
        while (!reached() && Planetarium.GetUniversalTime() - began < 20 && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        string observed = string.Join(", ", Enumerable.Range(0,joints.Length).Select(i => angle(i).ToString("F1")));
        string drives = string.Join(", ", joints.Select(j => $"{j.Fields["targetAngle"].GetValue(j)}/{j.servoIsLocked}/{j.servoMotorIsEngaged}"));
        Need(reached(), $"Arm physical angles {observed}, requested {string.Join(", ", targets)}, target/lock/motor {drives}, EC {Total(joints[0].vessel,"ElectricCharge"):F1}, elapsed {Planetarium.GetUniversalTime()-began:F1}");
        Debug.Log(Tag + "Station arm measured angles " + observed + " degrees at 1× physics");
    }

    static Collider[] SolidColliders(Part p) => p.GetComponentsInChildren<Collider>()
        .Where(c => c.enabled && !c.isTrigger && c.GetComponentInParent<Part>() == p).ToArray();

    static IEnumerator CaptureWithClaw(ModuleGrappleNode claw, Part cargo)
    {
        var animator = claw.part.FindModuleImplementing<ModuleAnimateGeneric>();
        if (animator.animTime < .99f) animator.Toggle();
        float deadline = Time.realtimeSinceStartup + 9;
        while (animator.animTime < .99f && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
        Need(animator.animTime >= .99f, "The Jr. claw did not deploy");
        var tip = claw.part.FindModelTransform(claw.nodeTransformName);
        var colliders = SolidColliders(cargo);
        Need(tip != null && colliders.Length > 0, "Missing flight claw or payload collider");
        deadline = Time.realtimeSinceStartup + 12;
        string hitName = "no collider";
        while (cargo.vessel != claw.vessel && Time.realtimeSinceStartup < deadline)
        {
            cargo.vessel.SetRotation(Quaternion.FromToRotation(cargo.transform.right, -tip.forward) * cargo.vessel.transform.rotation, false);
            // The exposed shoulder sits 0.40 m aft of the center of the OX-STAT glass.
            var grip=cargo.transform.TransformPoint(new Vector3(0,0,-.40f));
            cargo.vessel.Translate((Vector3d)(tip.position + tip.forward * 2 - grip));
            Physics.SyncTransforms();
            var ray = new Ray(tip.position, tip.forward);
            var distances = colliders.Select(c => c.Raycast(ray, out RaycastHit h, 4) ? h.distance : float.PositiveInfinity);
            float depth = distances.Min();
            Need(!float.IsInfinity(depth), "The deployed claw could not aim at the station housing");
            cargo.vessel.Translate((Vector3d)(tip.forward * (.035f - depth)));
            cargo.rb.velocity = claw.part.rb.velocity;
            cargo.rb.angularVelocity = claw.part.rb.angularVelocity;
            Physics.SyncTransforms();
            if (Physics.Raycast(tip.position, tip.forward, out RaycastHit hit, claw.captureRange, LayerUtil.DefaultEquivalent))
                hitName = $"{hit.collider.name}, {hit.distance:F3} m, normal dot {Vector3.Dot(tip.forward,-hit.normal):F3}, relative speed {(claw.part.Rigidbody.velocity-cargo.Rigidbody.velocity).magnitude:F3}";
            yield return new WaitForFixedUpdate();
        }
        // The stock claw joins the vessels during physics, then publishes the PAW state on a rendered frame.
        yield return new WaitForSeconds(.5f);
        Need(cargo.vessel == claw.vessel && claw.dockedPartUId == cargo.flightID && claw.state == "Grappled",
            $"Jr. claw joint {claw.dockedPartUId}/{cargo.flightID}, shared vessel {cargo.vessel == claw.vessel}, state {claw.state}, ray {hitName}");
        Debug.Log(Tag + "The armed Jr. claw captured the released station using its stock collider at " + hitName);
    }

    static float ClearestRoll(ModuleDockingNode moving, ModuleDockingNode host, out float minimum, out string obstruction)
    {
        var visiting = moving.vessel.parts.SelectMany(SolidColliders).ToArray();
        var receiving = host.vessel.parts.SelectMany(SolidColliders).ToArray();
        Need(visiting.Length > 0 && receiving.Length > 0, "Missing physical docking clearance geometry");
        minimum = float.PositiveInfinity;
        obstruction = "none";
        float best = 0;
        foreach (float roll in new[] { 0f, 90f, 180f, 270f, 45f, 135f, 225f, 315f })
        {
            float deepest = 0;
            string collider = "none";
            var guestPort = moving.nodeTransform;
            var hostPort = host.nodeTransform;
            var orientation = Quaternion.LookRotation(-hostPort.forward, Quaternion.AngleAxis(roll, hostPort.forward) * hostPort.up) *
                Quaternion.Inverse(guestPort.rotation);
            foreach (float gap in new[] { 2f, 1f, .5f, .2f, .045f })
            {
                Vector3 face = hostPort.position + hostPort.forward * gap;
                foreach (var a in visiting)
                {
                    var visitingPart = a.GetComponentInParent<Part>();
                    Vector3 position = face + orientation * (a.transform.position - guestPort.position);
                    Quaternion rotation = orientation * a.transform.rotation;
                    foreach (var b in receiving)
                        if ((visitingPart != moving.part || b.GetComponentInParent<Part>() != host.part) && Physics.ComputePenetration(a, position, rotation,
                            b, b.transform.position, b.transform.rotation, out _, out float depth) && depth > deepest)
                        {
                            deepest = depth;
                            collider = $"{visitingPart.partInfo.name} {a.name} / {b.GetComponentInParent<Part>().partInfo.name} {b.name} at {gap:F3} m";
                        }
                }
            }
            if (deepest < minimum) { minimum = deepest; best = roll; obstruction = collider; }
            if (minimum < .001f) break;
        }
        return best;
    }
    static IEnumerator CheckStationBuilder()
    {
        var flight = new CargoFlight();
        yield return ReleaseCargo("FAM S2 - Pathfinder Station Builder.craft", "famStationNode", flight);
        var orbiter = flight.Orbiter;
        var station = flight.Payload;
        var claw = orbiter.vessel.FindPartModulesImplementing<ModuleGrappleNode>().Single();
        var shoulder = orbiter.vessel.FindPartModulesImplementing<ModuleRoboticRotationServo>().Single();
        var hinges = orbiter.vessel.FindPartModulesImplementing<ModuleRoboticServoHinge>();
        var proximal = hinges.Single(h => h.part.parent == shoulder.part);
        var distal = hinges.Single(h => h != proximal);
        var tip = claw.part.FindModelTransform(claw.nodeTransformName);
        var joints = new BaseServo[] { shoulder, proximal, distal };
        var zero = joints.Select(JointRotation).ToArray();
        Vector3 rest = orbiter.transform.InverseTransformPoint(tip.position);
        yield return PositionArm(joints, zero, new[] { 34f, 32f, -38f });
        float travel = Vector3.Distance(rest, orbiter.transform.InverseTransformPoint(tip.position));
        Need(travel > .2f, $"The arm joint readouts changed but the claw moved only {travel:F3} m");
        yield return CaptureWithClaw(claw, station);
        Vector3 before = orbiter.transform.InverseTransformPoint(station.transform.position);
        yield return PositionArm(joints, zero, new[] { 52f, 43f, -30f });
        float carried = Vector3.Distance(before, orbiter.transform.InverseTransformPoint(station.transform.position));
        Need(carried > .08f && station.vessel == orbiter.vessel, $"The moving arm lost its station payload or moved it only {carried:F3} m");
        claw.Release();
        yield return new WaitForSeconds(.5f);
        Need(station.vessel != orbiter.vessel, "The Jr. claw failed to release the captured station");
        station.vessel.Translate((Vector3d)(tip.forward * 9));
        yield return PositionArm(joints, zero, new[] { 0f, 0f, 0f });
        Debug.Log(Tag + $"Station Builder moved its empty end effector {travel:F2} m and its grasped station {carried:F2} m before release");
        yield return StationFaces(flight);
    }
    static IEnumerator CheckStationPorts()
    {
        var flight = new CargoFlight();
        yield return ReleaseCargo("FAM S2 - Pathfinder Station Builder.craft", "famStationNode", flight);
        yield return StationFaces(flight);
    }
    static IEnumerator StationFaces(CargoFlight flight)
    {
        var station = flight.Payload;
        var orbiter = flight.Orbiter;
        var faces = station.FindModulesImplementing<ModuleDockingNode>();
        Need(faces.Count == 4 && faces.Select(d => d.referenceAttachNode).Distinct().Count() == 4, "Missing distinct station docking faces");
        var blocked = new List<string>();
        foreach (var face in faces)
        {
            float roll = ClearestRoll(face, flight.OrbiterPort, out float depth, out string obstruction);
            Debug.Log(Tag + $"Station {face.referenceAttachNode} approach at roll {roll:F0}°, peak non-port penetration {depth:F3} m, {obstruction}");
            if (depth >= .012f) { blocked.Add($"{face.referenceAttachNode}: {depth:F3} m, {obstruction}"); continue; }
            yield return DockTo(face, flight.OrbiterPort, roll);
            var command = face.Events["Undock"].active ? face : flight.OrbiterPort;
            command.Undock();
            yield return new WaitForSeconds(.4f);
            Need(station.vessel != orbiter.vessel, "Station remained docked at " + face.referenceAttachNode);
            station.vessel.Translate((Vector3d)(flight.OrbiterPort.nodeTransform.forward * 9));
            float deadline = Time.realtimeSinceStartup + 5;
            while (flight.OrbiterPort.state != "Ready" && Time.realtimeSinceStartup < deadline) yield return new WaitForFixedUpdate();
            Debug.Log(Tag + "Stock capture and undock passed on station face " + face.referenceAttachNode);
        }
        Need(blocked.Count == 0, "Station approaches obstructed: " + string.Join("; ", blocked));
    }
}
