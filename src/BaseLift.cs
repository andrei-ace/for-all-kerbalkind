using Expansions.Serenity;
using ModuleWheels;
using UnityEngine;
using System.Linq;

namespace FAMSeasons
{
    public sealed class FAMYardLiftControls : PartModule
    {
        bool tractor, shippedJib, parkedOnPreviousCheck;
        float nextBrakeCheck;
        ModuleRoboticServoPiston piston;
        Transform counterweight;
        Vector3 stowedCentre;
        float weightPosition = -1;

        [KSPField]
        public float counterweightMass;

        [KSPField(isPersistant = true)]
        public bool shippingLockReleased;

        public override void OnStartFinished(StartState state)
        {
            base.OnStartFinished(state);
            piston = part.FindModuleImplementing<ModuleRoboticServoPiston>();
            if (piston == null) return;
            // These are normal controls for the yard's shipping lock. KSP filters advanced
            // stock actions out of even preassigned action groups under its default settings.
            piston.Actions["ServoDisgageLockAction"].advancedTweakable = false;
            piston.Fields[nameof(piston.servoIsLocked)].advancedTweakable = false;
            tractor = HighLogic.LoadedSceneIsFlight && part.partInfo.name == "famExpansionTransporter";
            // The supplied jib uses this binding as a marker for its original transport restraint.
            shippedJib = HighLogic.LoadedSceneIsFlight && part.partInfo.name == "famExpansionHoist" &&
                (piston.Actions["ServoDisgageLockAction"].actionGroup & KSPActionGroup.Custom08) != 0;
            Events[nameof(OpenAssemblyComputer)].active = tractor;
            if (HighLogic.LoadedSceneIsFlight && counterweightMass > 0)
            {
                counterweight = part.FindModelTransform("SlidingCounterweight");
                stowedCentre = part.CoMOffset;
            }
            if (tractor)
            {
                FitYardDrive();
                var limits = piston.softMinMaxExtension;
                if (Mathf.Approximately(limits.x, 0f) && Mathf.Approximately(limits.y, .37f))
                {
                    // Extend the factory range on older saves while preserving adjusted limits.
                    var field = piston.Fields[nameof(piston.softMinMaxExtension)];
                    piston.softMinMaxExtension = new Vector2(0f, .47f);
                    field?.uiControlFlight?.onFieldChanged?.Invoke(field, limits);
                }
            }
        }

        [KSPEvent(guiActive = true, guiName = "Unlock shipping lock")]
        public void UnlockShippingLock()
        {
            if (piston?.servoIsLocked == true) piston.DisengageServoLock();
        }

        [KSPEvent(guiActive = true, guiName = "Assembly computer")]
        public void OpenAssemblyComputer() => YardAssemblyComputer.Open(this);

        public void FixedUpdate()
        {
            if (piston != null) Events[nameof(UnlockShippingLock)].active = piston.servoIsLocked;
            if (counterweight != null && vessel?.packed == false) ShiftCentreOfMass();
            if (vessel == null || vessel.packed || Time.fixedTime < nextBrakeCheck) return;
            nextBrakeCheck = Time.fixedTime + .12f;
            if (shippedJib && !shippingLockReleased) ReleaseAfterHitch();
            if (!tractor) return;
            if (vessel.ActionGroups[KSPActionGroup.Brakes])
            {
                parkedOnPreviousCheck = false;
                return;
            }
            // Docking or splitting a parked tractor can give it the other vessel's unlit
            // brake indicator while every stock wheel still has its parking brake applied.
            // Wait for stock's split and input updates to settle before lighting the indicator.
            bool parked = WheelsParked();
            if (parked && parkedOnPreviousCheck)
                vessel.ActionGroups.SetGroup(KSPActionGroup.Brakes, true);
            parkedOnPreviousCheck = parked;
        }

        private void ShiftCentreOfMass()
        {
            float position = counterweight.localPosition.z;
            if (Mathf.Abs(position - weightPosition) < .001f) return;
            weightPosition = position;
            // The paired ballast blocks move along the model rails. Their mass is included
            // in the jib's dry mass, so only their contribution to the centre of mass changes.
            var travel = part.transform.InverseTransformVector(counterweight.parent.TransformVector(Vector3.forward * position));
            part.CoMOffset = stowedCentre + travel * (counterweightMass / part.mass);
        }

        private void ReleaseAfterHitch()
        {
            var hitch = part.FindAttachNode("tractor")?.attachedPart?.FindModuleImplementing<ModuleDockingNode>();
            uint mateId = ExpansionSite.DockedMate(hitch);
            if (mateId == 0) return;
            var port = hitch.otherNode?.part ?? vessel.parts.Find(p => p.flightID == mateId);
            var transporter = port?.FindAttachNode("bottom")?.attachedPart;
            if (transporter?.partInfo.name != "famExpansionTransporter" || transporter.vessel != vessel ||
                transporter.FindAttachNode("top")?.attachedPart != port) return;
            var mate = port.FindModuleImplementing<ModuleDockingNode>();
            if (!ExpansionSite.Reciprocal(hitch.part.flightID, mateId, port.flightID, ExpansionSite.DockedMate(mate))) return;

            // Release the transport lock once, when the tractor has taken the load.
            // A lock applied by the operator after the first hitch stays engaged.
            UnlockShippingLock();
            shippingLockReleased = !piston.servoIsLocked;
        }

        private void FitYardDrive()
        {
            // Apply the low gearing to the supplied chassis's stock M1 motors in either direction.
            var torque = new FloatCurve();
            torque.Add(0f, 1f);
            torque.Add(.65f, 1f);
            torque.Add(1.2f, 0f);
            foreach (var child in part.children)
            {
                if (child.partInfo.name != "roverWheel1") continue;
                var motor = child.FindModuleImplementing<ModuleWheelMotor>();
                if (motor == null) continue;
                motor.wheelSpeedMax = 1.2f;
                motor.torqueCurve = torque;
            }
        }

        bool WheelsParked()
        {
            bool found = false;
            foreach (var child in part.children)
            {
                var brake = child.FindModuleImplementing<ModuleWheelBrakes>();
                var action = brake?.Actions["BrakeAction"];
                if (action == null || (action.actionGroup & KSPActionGroup.Brakes) == 0) continue;
                if (brake.brakeInput < .99f) return false;
                found = true;
            }
            return found;
        }
    }

    // The secondary flight slides under the fixed stairs. Its ground shoe follows the
    // actual lift travel only on an upright, side-docked airlock with the stairs down.
    public sealed class FAMBoardingStairs : PartModule
    {
        Transform lower;
        BoxCollider shoe;
        ModuleAnimateGeneric stairs;
        FAMBaseLift lift;
        Vessel host;
        int partCount;

        public override void OnStart(StartState state)
        {
            lower = part.FindModelTransform("stairExtension");
            if (lower != null) shoe = lower.Find("Extension shoe")?.GetComponent<BoxCollider>();
            stairs = part.FindModuleImplementing<ModuleAnimateGeneric>();
        }

        public void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || shoe == null || stairs == null || vessel == null) return;
            if (vessel != host || vessel.parts.Count != partCount)
            {
                host = vessel;
                partCount = vessel.parts.Count;
                lift = vessel.FindPartModuleImplementing<FAMBaseLift>();
            }
            float travel = 0;
            Vector3 slideAxis = new Vector3(0, 1.03f, -1.055f);
            if (lift != null && vessel.Landed && stairs.animTime > .9f &&
                Vector3.Dot(part.transform.forward, lift.part.transform.up) > .97f)
            {
                var up = lift.part.transform.up;
                var nestedShoe = shoe.transform.TransformPoint(shoe.center) - up*.013f -
                                 lower.parent.TransformVector(lower.localPosition);
                var rate = -Vector3.Dot(lower.parent.TransformVector(slideAxis),up);
                if (rate > .4f)
                    travel = lift.StairTravel(nestedShoe, rate) * Mathf.InverseLerp(.90f, 1f, stairs.animTime);
            }
            // Blender local Y is vertical across the docked barrel, local Z is outboard.
            lower.localPosition = slideAxis*travel;
        }
    }

    public sealed class FAMBaseLift : PartModule
    {
        [KSPField]
        public float dockingStroke = 0.75f;

        ModuleRoboticServoPiston[] lifting;
        float nextTrim, finishTrim;
        ModuleRoboticServoPiston[] stairLegs;

        internal float StairTravel(Vector3 nestedShoe, float verticalRate)
        {
            if (stairLegs == null || stairLegs.Any(leg => leg == null || leg.vessel != vessel)) stairLegs = Legs();
            float height = 0, stroke = 0;
            foreach (var leg in stairLegs)
            {
                var pad = leg?.part.FindAttachNode("top")?.attachedPart;
                if (pad == null || pad.partInfo.name != "famJamestownFootpad") return 0;
                height += Vector3.Dot(nestedShoe-pad.transform.position,part.transform.up)+.10f;
                stroke += leg.currentExtension;
            }
            // Leave a boot-width tread close to the surface without unloading any foot.
            return Mathf.Clamp((height*.25f-.035f)/verticalRate, 0, Mathf.Clamp(stroke*.25f,0,dockingStroke));
        }

        [KSPEvent(guiActive = true, guiName = "Lower to boarding height")]
        public void LowerToBoard() { SetStroke(0f); }

        [KSPEvent(guiActive = true, guiName = "Raise to expansion height")]
        public void RaiseToDock() { SetStroke(dockingStroke); }

        [KSPAction("Extend / retract landing cylinders", KSPActionGroup.Gear)]
        public void SetLandingGear(KSPActionParam action)
        {
            bool extend = action.type == KSPActionType.Activate;
            if (action.type == KSPActionType.Toggle)
                extend = (Legs()[0]?.targetExtension ?? 0f) < dockingStroke * 0.5f;
            SetStroke(extend ? dockingStroke : 0f);
        }

        [KSPEvent(guiActive = true, guiName = "Lock landing cylinders")]
        public void LockFeet()
        {
            lifting = null;
            foreach (var leg in Legs())
                leg?.EngageServoLock();
        }

        ModuleRoboticServoPiston[] Legs()
        {
            var legs = new ModuleRoboticServoPiston[4];
            for (int i = 0; i < legs.Length; i++)
                legs[i] = part.FindAttachNode("jack" + (i + 1))?.attachedPart?
                    .FindModuleImplementing<ModuleRoboticServoPiston>();
            return legs;
        }

        void SetStroke(float metres)
        {
            var legs = Legs();
            foreach (var leg in legs)
            {
                if (leg == null || !leg.servoMotorIsEngaged || metres < leg.softMinMaxExtension.x ||
                    metres > leg.softMinMaxExtension.y + 0.001f)
                {
                    ScreenMessages.PostScreenMessage("Jamestown needs four powered cylinders with the requested travel.", 4f);
                    return;
                }
            }

            lifting = null;
            float travelTime = 0f;
            foreach (var leg in legs)
            {
                leg.DisengageServoLock();
                travelTime = Mathf.Max(travelTime, Mathf.Abs(metres - leg.currentExtension) / Mathf.Max(0.01f, leg.traverseVelocity));
                SetTarget(leg, metres);
            }
            if (metres > 0)
            {
                lifting = legs;
                nextTrim = Time.fixedTime + travelTime + 0.8f;
                finishTrim = nextTrim + 12f;
            }
        }

        static void SetTarget(ModuleRoboticServoPiston leg, float metres)
        {
            var field = leg.Fields[nameof(leg.targetExtension)];
            float previous = leg.targetExtension;
            field.SetValue(metres, leg);
            field.uiControlFlight.onFieldChanged?.Invoke(field, previous);
        }

        public void FixedUpdate()
        {
            if (lifting == null || Time.fixedTime < nextTrim) return;
            nextTrim = Time.fixedTime + 0.5f;
            bool settled = true;
            foreach (var leg in lifting)
            {
                if (leg == null || leg.vessel != vessel || leg.servoIsLocked || !leg.servoMotorIsEngaged)
                {
                    lifting = null;
                    return;
                }
                // A loaded stock piston can settle short of its target. Use the remaining
                // 50 mm of travel independently at each foot, including on the heavier Kerbin pad.
                float error = dockingStroke - leg.currentExtension;
                if (Mathf.Abs(error) <= 0.004f) continue;
                float target = Mathf.Clamp(leg.targetExtension + 0.65f * error, dockingStroke - 0.05f,
                                          Mathf.Min(leg.softMinMaxExtension.y, dockingStroke + 0.05f));
                if (Mathf.Abs(target - leg.targetExtension) > 0.0005f) SetTarget(leg, target);
                settled = false;
            }
            if (settled || Time.fixedTime >= finishTrim) lifting = null;
        }
    }
}
