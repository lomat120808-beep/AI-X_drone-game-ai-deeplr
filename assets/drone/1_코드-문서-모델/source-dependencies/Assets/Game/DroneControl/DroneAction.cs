using System;
using UnityEngine;

namespace DroneSurvival.Training
{
    [Serializable]
    public struct DroneAction
    {
        public float forward, strafe, vertical, yaw, pitch;
        public DroneAction(float forward, float strafe, float vertical, float yaw, float pitch = 0)
        {
            this.forward = Axis(forward); this.strafe = Axis(strafe);
            this.vertical = Axis(vertical); this.yaw = Axis(yaw); this.pitch = Axis(pitch);
        }
        static float Axis(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                throw new ArgumentException("Drone action must contain finite values.");
            return Mathf.Clamp(value, -1, 1);
        }
        public DroneAction Validated() => new DroneAction(forward, strafe, vertical, yaw, pitch);
        public static DroneAction FromArray(float[] values)
        {
            if (values == null || values.Length != 5)
                throw new ArgumentException("Expected [forward, strafe, vertical, yaw, pitch].");
            return new DroneAction(values[0], values[1], values[2], values[3], values[4]);
        }
        public Vector3 WorldVelocity(float heading, float maximumSpeed = 8.5f)
        {
            var a = Validated();
            return Quaternion.Euler(0, heading, 0) *
                Vector3.ClampMagnitude(new Vector3(a.strafe, a.vertical, a.forward), 1) * maximumSpeed;
        }
    }
}
