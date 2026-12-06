using UnityEngine;

namespace DroneSurvival.Training
{
    public sealed class PursuitSensors : MonoBehaviour
    {
        public Transform target;
        public GadgetController gadgets;
        public LayerMask environmentMask = 1; // Solid environment only; never the hidden player.
        public float detectionRange = 32, fieldOfView = 100, obstacleRange = 20;
        public Vector3 aimOffset = new Vector3(0, 1.65f, 0);
        public bool Visible { get; private set; }
        public bool HasMemory { get; private set; }
        public bool VelocityValid { get; private set; }
        public Vector3 LastPosition { get; private set; }
        public Vector3 LastVelocity { get; private set; }
        public float Age { get; private set; }
        public static readonly Vector3[] Directions = MakeDirections();

        static Vector3[] MakeDirections()
        {
            var result = new Vector3[26]; int i = 0;
            for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                if (x != 0 || y != 0 || z != 0) result[i++] = new Vector3(x, y, z).normalized;
            return result;
        }

        public void ClearMemory()
        {
            Visible = HasMemory = VelocityValid = false;
            LastPosition = LastVelocity = Vector3.zero; Age = 20;
        }

        public bool CanSee(Vector3 point)
        {
            Vector3 delta = point - transform.position;
            // With a level-body motor the camera direction is the motor's view (gimbal) rotation, not the body.
            Vector3 forward = TryGetComponent<DroneTrainingMotor>(out var motor) && motor.levelBody ? motor.ViewRotation * Vector3.forward : transform.forward;
            return delta.magnitude < detectionRange &&
                Vector3.Dot(forward, delta.normalized) >= Mathf.Cos(fieldOfView * .5f * Mathf.Deg2Rad) &&
                !Physics.Linecast(transform.position, point, environmentMask, QueryTriggerInteraction.Ignore) &&
                (gadgets == null || !gadgets.BlocksVision(transform.position, point));
        }

        public void Sample(float dt)
        {
            bool previouslyVisible = Visible;
            Visible = target != null && CanSee(target.position + aimOffset);
            if (!Visible) { Age = Mathf.Min(20, Age + dt); return; }
            Vector3 point = target.position + aimOffset;
            VelocityValid = previouslyVisible && dt > 0;
            // Never compute velocity across an occlusion using the hidden trajectory.
            LastVelocity = VelocityValid ? (point - LastPosition) / dt : Vector3.zero;
            LastPosition = point; HasMemory = true; Age = 0;
        }

        public float ObstacleDistance(Vector3 localDirection)
        {
            // Yaw-relative ring plus upward/downward rays; independent of camera pitch.
            Vector3 direction = Quaternion.Euler(0, transform.eulerAngles.y, 0) * localDirection;
            if (Physics.CheckSphere(transform.position, DroneTrainingMotor.Clearance - .002f,
                environmentMask, QueryTriggerInteraction.Ignore)) return 0;
            return Physics.SphereCast(transform.position, DroneTrainingMotor.Clearance, direction,
                out var hit, obstacleRange, environmentMask, QueryTriggerInteraction.Ignore)
                ? Mathf.Clamp01(hit.distance / obstacleRange) : 1;
        }
    }
}
