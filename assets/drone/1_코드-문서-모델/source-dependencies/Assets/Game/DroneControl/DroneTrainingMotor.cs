using System;
using UnityEngine;

namespace DroneSurvival.Training
{
    // Attach to the logical root, not to the animated visual. Unity main thread only.
    [DisallowMultipleComponent]
    public sealed class DroneTrainingMotor : MonoBehaviour
    {
        public const float PhysicsStep = .02f;
        public const float Clearance = .43f;
        public bool automaticFixedStep = true;
        public LayerMask collisionMask = ~0;
        public float floorHeight;
        [Min(.01f)] public float maximumSpeed = 8.5f;
        // Optional hard limits (0 / +-60 keep the original behavior). minimumHeight is measured straight down to
        // whatever solid surface is below (ground, roof or indoor floor), so the drone can never sink onto it.
        [Min(0)] public float minimumHeight;
        public float minimumPitch = -60, maximumPitch = 60;
        // Level airframe: the body only yaws and Pitch tilts the camera/sensor view (ViewRotation) like a gimbal.
        public bool levelBody;
        public Quaternion ViewRotation => Quaternion.Euler(-Pitch, Yaw, 0);
        Quaternion BodyRotation => levelBody ? Quaternion.Euler(0, Yaw, 0) : ViewRotation;
        public Vector3 Velocity { get; private set; }
        public bool Contact { get; private set; }
        // True when the minimum-height limit had to hold or lift the drone on the preceding step.
        public bool HeightLimited { get; private set; }
        // Height above the surface below after the last step (obstacleRange-capped; +inf if nothing below).
        public float GroundHeight { get; private set; } = float.PositiveInfinity;
        public float Yaw { get; private set; }
        public float Pitch { get; private set; }
        public DroneAction Action { get; private set; }
        public int RemainingSteps { get; private set; }

        void OnEnable()
        {
            Yaw = transform.eulerAngles.y;
            Pitch = Mathf.Clamp(-Mathf.DeltaAngle(0, transform.eulerAngles.x), minimumPitch, maximumPitch);
            Stop();
        }
        void OnDisable() { Stop(); }
        public void Stop() { Action = default; RemainingSteps = 0; Velocity = Vector3.zero; Contact = HeightLimited = false; }

        // One 25 Hz decision is consumed by exactly two 50 Hz physics steps.
        public void ApplyAction(DroneAction action)
        {
            try { Action = action.Validated(); RemainingSteps = 2; }
            catch { Stop(); throw; }
        }
        public void ApplyAction(float[] values)
        {
            try { ApplyAction(DroneAction.FromArray(values)); }
            catch { Stop(); throw; }
        }
        void FixedUpdate()
        {
            if (!automaticFixedStep) return;
            if (Mathf.Abs(Time.fixedDeltaTime - PhysicsStep) > .00001f)
                throw new InvalidOperationException("Drone training requires fixedDeltaTime = 0.02.");
            StepPhysics();
        }
        // Use only with automaticFixedStep=false when driving the simulation manually.
        public void StepManual()
        {
            if (automaticFixedStep) throw new InvalidOperationException("Disable automaticFixedStep before manual stepping.");
            if (!isActiveAndEnabled) throw new InvalidOperationException("Motor is disabled.");
            StepPhysics();
        }
        bool External(Collider collider) => !collider.transform.IsChildOf(transform);
        public void ResetPose(Vector3 position, float yaw = 0, float pitch = 0)
        {
            Stop();
            if (!Finite(position.x) || !Finite(position.y) || !Finite(position.z) || !Finite(yaw) || !Finite(pitch))
                throw new ArgumentException("Pose must be finite.");
            if (position.y < floorHeight + Clearance || position.y > floorHeight + 20)
                throw new ArgumentException("Spawn is outside the altitude range.");
            Physics.SyncTransforms();
            foreach (var c in Physics.OverlapSphere(position, Clearance - .001f, collisionMask, QueryTriggerInteraction.Ignore))
                if (External(c)) throw new ArgumentException("Spawn overlaps a solid collider.");
            Yaw = Mathf.Repeat(yaw, 360); Pitch = Mathf.Clamp(pitch, minimumPitch, maximumPitch);
            transform.SetPositionAndRotation(position, BodyRotation);
            GroundHeight = Below(position);
        }

        float Below(Vector3 position)
        {
            float best = float.PositiveInfinity;
            foreach (var hit in Physics.RaycastAll(position, Vector3.down, 25, collisionMask, QueryTriggerInteraction.Ignore))
                if (External(hit.collider) && hit.distance < best) best = hit.distance;
            return best;
        }

        // Lift straight up (swept, so it cannot pass through a ceiling) until minimumHeight above the surface below.
        Vector3 HoldHeight(Vector3 start, Vector3 position)
        {
            GroundHeight = Below(position);
            if (minimumHeight <= 0 || GroundHeight >= minimumHeight) return position;
            HeightLimited = true;
            // The climb shares this tick's speed budget with the move already made, so total speed stays capped.
            // Flying fast over a raised roof therefore climbs only as fast as the remaining budget allows.
            Vector3 moved = position - start; float step = maximumSpeed * PhysicsStep;
            float budget = Mathf.Max(0, -moved.y + Mathf.Sqrt(Mathf.Max(0, step * step - moved.x * moved.x - moved.z * moved.z)));
            float lift = Mathf.Min(minimumHeight - GroundHeight, floorHeight + 20 - position.y, budget);
            foreach (var hit in Physics.SphereCastAll(position, Clearance, Vector3.up, lift, collisionMask, QueryTriggerInteraction.Ignore))
                if (External(hit.collider) && hit.distance < lift) lift = Mathf.Max(0, hit.distance - .001f);
            position.y += Mathf.Max(0, lift);
            GroundHeight = Below(position);
            return position;
        }
        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        void StepPhysics()
        {
            Contact = HeightLimited = false;
            var action = RemainingSteps > 0 ? Action : default;
            if (RemainingSteps > 0) RemainingSteps--;
            Yaw = Mathf.Repeat(Yaw + action.yaw * 120 * PhysicsStep, 360);
            Pitch = Mathf.Clamp(Pitch + action.pitch * 90 * PhysicsStep, minimumPitch, maximumPitch);
            var start = transform.position;
            var position = start;
            var remaining = action.WorldVelocity(Yaw, maximumSpeed) * PhysicsStep;
            // Refuse descent into the minimum-height band; this is a limit, not a collision, so Contact is unaffected.
            if (minimumHeight > 0 && remaining.y < 0)
            {
                float allowed = Mathf.Max(0, Below(position) - minimumHeight);
                if (-remaining.y > allowed) { remaining.y = -allowed; HeightLimited = true; }
            }
            float height = Mathf.Clamp(position.y + remaining.y, floorHeight + Clearance, floorHeight + 20);
            if (Mathf.Abs(height - position.y - remaining.y) > .000001f) Contact = true;
            remaining.y = height - position.y;
            Physics.SyncTransforms();
            // Swept sphere prevents tunnelling; project the remaining movement onto contact planes.
            for (int i = 0; i < 4 && remaining.sqrMagnitude > 1e-10f; i++)
            {
                float distance = remaining.magnitude;
                var direction = remaining / distance;
                RaycastHit nearest = default; float nearestDistance = float.PositiveInfinity;
                foreach (var hit in Physics.SphereCastAll(position, Clearance, direction, distance, collisionMask, QueryTriggerInteraction.Ignore))
                    if (External(hit.collider) && Vector3.Dot(direction, hit.normal) < -.00001f && hit.distance < nearestDistance)
                    { nearest = hit; nearestDistance = hit.distance; }
                if (float.IsPositiveInfinity(nearestDistance)) { position += remaining; break; }
                Contact = true;
                float travel = Mathf.Max(0, nearestDistance - .001f);
                position += direction * travel;
                remaining = Vector3.ProjectOnPlane(remaining - direction * travel, nearest.normal);
            }
            // Moving over rising ground (e.g. onto a container roof) can also leave the band: lift back out.
            position = HoldHeight(start, position);
            transform.SetPositionAndRotation(position, BodyRotation);
            Velocity = (position - start) / PhysicsStep;
        }
    }
}
