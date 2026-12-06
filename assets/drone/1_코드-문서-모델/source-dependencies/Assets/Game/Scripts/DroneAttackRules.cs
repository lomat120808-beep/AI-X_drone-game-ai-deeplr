using UnityEngine;

namespace DroneSurvival
{
    // Shared by gameplay and training. Training records a dry-run shot, without damage/VFX.
    public static class DroneAttackRules
    {
        public static bool WithinRange(Vector3 origin, Vector3 target, float range)
            => Vector3.SqrMagnitude(target - origin) <= range * range;

        public static bool Tick(ref float remaining, bool eligible, float dt, float interval)
        {
            if (!eligible) { remaining = interval; return false; }
            remaining -= dt;
            if (remaining > 0) return false;
            remaining = interval;
            return true;
        }
    }
}
