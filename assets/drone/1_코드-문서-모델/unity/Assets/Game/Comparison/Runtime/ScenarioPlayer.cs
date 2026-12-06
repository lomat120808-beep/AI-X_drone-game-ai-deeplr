using System.Collections.Generic;
using UnityEngine;

namespace DroneLab.Comparison
{
    // 2.3 플레이어 행동. 네 AI에 동일한 규칙.
    //  고정: 드론과 무관하게 정해진 은신 지점·은신 시간을 따른다(발견돼도 예정 시점까지 머묾).
    //  반응형: 같은 일정을 따르다가, 은신 중 발견(공통 탐지 판정)되거나 드론이 4 m 안으로 접근하면
    //          0.3초 뒤 드론에서 가려진 다른 은신 지점 중 드론과 가장 먼 곳으로 도주한 뒤 다시 은신한다.
    [RequireComponent(typeof(CharacterController))]
    public sealed class ScenarioPlayer : MonoBehaviour
    {
        public const float EyeHeight = 1.65f, ReactDelay = .3f, ApproachReact = 4f, MinFlee = 4f;
        CharacterController body;
        ArenaMap map; ScenarioLayout layout; PlayerMode mode; float speed;
        readonly List<Vector3> path = new List<Vector3>();
        int pathIndex, legIndex; float holdTimer, reactTimer, gravity;
        bool holding, abandonedSchedule;
        public int Flees { get; private set; }
        public int LegIndex => legIndex;
        public bool Hiding => holding;
        public Vector3 Velocity { get; private set; }
        public string Status => holding ? (abandonedSchedule ? "은신(도주 후)" : $"은신 {legIndex}") : $"이동 → {(abandonedSchedule ? "도주지" : legIndex.ToString())}";

        public void Begin(ArenaMap map, ScenarioLayout layout, PlayerMode mode, float speed)
        {
            if (!body) body = GetComponent<CharacterController>();
            this.map = map; this.layout = layout; this.mode = mode; this.speed = speed;
            body.enabled = false; transform.SetPositionAndRotation(layout.playerSpawn, Quaternion.identity); body.enabled = true;
            Physics.SyncTransforms();
            legIndex = 0; holdTimer = reactTimer = gravity = 0; holding = abandonedSchedule = false; Flees = 0; Velocity = Vector3.zero;
            Route(layout.legs[0].target);
        }

        void Route(Vector3 target)
        {
            holding = false; pathIndex = 0;
            if (!map.ground.FindPath(transform.position, target, path)) { path.Clear(); path.Add(target); }
        }

        public void Step(float dt, bool discovered, Vector3 dronePosition)
        {
            Vector3 start = transform.position, move = Vector3.zero;
            if (!holding)
            {
                if (pathIndex < path.Count)
                {
                    Vector3 delta = Vector3.ProjectOnPlane(path[pathIndex] - start, Vector3.up);
                    float step = speed * dt;
                    if (delta.magnitude <= step) { move = delta; pathIndex++; }
                    else move = delta.normalized * step;
                    if (move.sqrMagnitude > 1e-6f) transform.rotation = Quaternion.LookRotation(move.normalized);
                }
                if (pathIndex >= path.Count)
                {
                    holding = true; reactTimer = 0;
                    holdTimer = abandonedSchedule ? float.PositiveInfinity : layout.legs[legIndex].hold;
                }
            }
            else
            {
                holdTimer -= dt;
                bool threatened = discovered || Vector3.ProjectOnPlane(dronePosition - start, Vector3.up).magnitude < ApproachReact;
                if (mode == PlayerMode.Reactive && threatened)
                {
                    reactTimer += dt;
                    if (reactTimer >= ReactDelay && Flee(dronePosition)) { Flees++; abandonedSchedule = true; }
                }
                else reactTimer = 0;
                if (holding && !abandonedSchedule && holdTimer <= 0 && legIndex + 1 < layout.legs.Count)
                { legIndex++; Route(layout.legs[legIndex].target); }
            }
            gravity = body.isGrounded ? -1f : Mathf.Max(-30f, gravity - 22f * dt);
            body.Move(move + Vector3.up * gravity * dt);
            Velocity = (transform.position - start) / dt;
        }

        bool Flee(Vector3 drone)
        {
            Vector3 here = transform.position; int best = -1; float bestScore = float.NegativeInfinity; bool bestHidden = false;
            var c = layout.hideCandidates;
            for (int i = 0; i < c.Count; i++)
            {
                if (Vector3.Distance(c[i], here) < MinFlee) continue;
                bool hidden = !ScenarioGenerator.LineClear(drone, c[i] + Vector3.up * EyeHeight);
                float score = Vector3.ProjectOnPlane(c[i] - drone, Vector3.up).magnitude;
                if ((hidden && !bestHidden) || (hidden == bestHidden && score > bestScore)) { best = i; bestScore = score; bestHidden = hidden; }
            }
            if (best < 0) return false;
            Route(c[best]);
            return true;
        }
    }
}
