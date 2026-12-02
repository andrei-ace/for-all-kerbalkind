using UnityEngine;

// Pilot inputs shared by the desktop flight test and the isolated camera recorder.
internal static class FlightAttitude
{
    internal static Vector3 Stick(Vessel vessel, Vector3d direction, bool wingsLevel, float bankDegrees=0)
    {
        var reference = vessel.ReferenceTransform;
        var target = ((Vector3)direction).normalized;
        var axis = Vector3.Cross(reference.up, target);
        if (axis.sqrMagnitude < .000001f && Vector3.Dot(reference.up, target) < 0) axis = reference.right;
        var rate = axis.normalized * Mathf.Min(.5f, Vector3.Angle(reference.up, target) * Mathf.Deg2Rad * 1.25f);
        if (wingsLevel)
        {
            var up = (Vector3)(vessel.GetWorldPos3D()-vessel.mainBody.position).normalized;
            var down = Vector3.ProjectOnPlane(-up, reference.up);
            if (bankDegrees != 0) down = Quaternion.AngleAxis(bankDegrees, reference.up) * down;
            float roll = Vector3.SignedAngle(reference.forward, down, reference.up) * Mathf.Deg2Rad;
            rate += reference.up * Mathf.Clamp(roll * 1.4f, -.55f, .55f);
        }
        var error = reference.InverseTransformDirection(rate - vessel.rootPart.rb.angularVelocity);
        return new Vector3(Mathf.Clamp(-5.5f*error.x, -1, 1), Mathf.Clamp(-4*error.y, -1, 1),
                           Mathf.Clamp(-4*error.z, -1, 1));
    }
}
