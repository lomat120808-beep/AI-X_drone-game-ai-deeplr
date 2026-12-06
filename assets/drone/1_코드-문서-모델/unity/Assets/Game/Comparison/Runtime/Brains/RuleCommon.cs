using System.Collections.Generic;
using UnityEngine;
using DroneSurvival.Training;

namespace DroneLab.Comparison
{
    // ───────────────────────────────────────────────────────────────────────────
    // 규칙 기반 AI(FSM, BT+GOAP) 공통층.
    //  1) RuleBlackboard : 공통 관측 + 정적 맵 → 공통 조건(기준값은 CompareSettings 한 곳)
    //  2) RuleNavigator  : 정적 맵 A* + 문 통과 경로 → 이동 방향
    //  3) RuleAction 6종 : 접근, 거리 유지, 마지막 위치, 엄폐물 순회, 실내 진입, 탈출
    // 두 AI는 이 코드를 그대로 쓰고 "어떤 순서로 행동을 고르는지"만 다르다.
    // ───────────────────────────────────────────────────────────────────────────

    public sealed class RuleBlackboard
    {
        public DroneEnv env; public CompareSettings s; public ArenaMap map;
        // 관측(46개 관측과 같은 출처: PursuitSensors, 모터)
        public bool Visible, HasMemory, VelocityValid, Contact;
        public float Age, AimProgress;
        public Vector3 LastSeen, LastVelocity;
        // 자기 자세(정적 맵에서 자기 위치를 아는 것은 규칙 AI에 허용된 조건)
        public Vector3 Position; public float Yaw, Pitch, Now;
        // 공통 조건
        public bool Lost, InBand, TooClose, TooFar, SteepAngle, AtLastSeen, NearBuilding, Stuck;
        public float HorizontalDistance, Depression;
        public ArenaObstacle LastSeenBuilding;
        public bool VisibleChanged;
        bool prevVisible;

        public void Begin(DroneEnv e) { env = e; s = e.settings; map = e.Map; prevVisible = true; }

        public void Update()
        {
            var sensors = env.Sensors; var motor = env.Motor;
            Visible = sensors.Visible; HasMemory = sensors.HasMemory; VelocityValid = sensors.VelocityValid;
            Contact = env.LastDecisionContact; Age = sensors.Age; AimProgress = env.AimProgress;
            LastSeen = sensors.LastPosition; LastVelocity = sensors.LastVelocity;
            Position = env.DronePosition; Yaw = motor.Yaw; Pitch = motor.Pitch; Now = env.Time;
            VisibleChanged = Visible != prevVisible; prevVisible = Visible;

            Lost = HasMemory && !Visible && Age >= s.lostAfter;
            var flat = Vector3.ProjectOnPlane(LastSeen - Position, Vector3.up);
            HorizontalDistance = flat.magnitude;
            Depression = Mathf.Atan2(Position.y - LastSeen.y, Mathf.Max(.01f, HorizontalDistance)) * Mathf.Rad2Deg;
            InBand = HasMemory && HorizontalDistance >= s.bandMin && HorizontalDistance <= s.bandMax;
            TooClose = HasMemory && HorizontalDistance < s.bandMin;
            TooFar = HasMemory && HorizontalDistance > s.bandMax;
            SteepAngle = HasMemory && Depression > s.maxDepression;
            AtLastSeen = HasMemory && HorizontalDistance < s.arriveDistance && Mathf.Abs(FlyHeight(LastSeen) - Position.y) < 1f;
            LastSeenBuilding = null;
            if (HasMemory)
                foreach (var o in map.obstacles)
                    if (o.kind == ObstacleKind.Building && o.FootprintDistance(LastSeen) < 3f) { LastSeenBuilding = o; break; }
            NearBuilding = LastSeenBuilding != null;
            Stuck = env.Stuck;
        }

        public float FlyHeight(Vector3 eye) => Mathf.Clamp(eye.y, map.floor + 1.3f, map.floor + 7f);
        public Vector3 FlyPoint(Vector3 eye) { eye.y = FlyHeight(eye); return eye; }

        // 마지막 관측 위치에서 가까운 순서의 구조물
        public List<ArenaObstacle> CoversByDistance()
        {
            var list = new List<ArenaObstacle>(map.obstacles);
            var p = LastSeen; list.Sort((a, b) => a.FootprintDistance(p).CompareTo(b.FootprintDistance(p)));
            return list;
        }

        public bool FreeAt(Vector3 p) => map.InsideArea(p, 1f) && !Physics.CheckSphere(p, .6f, 1, QueryTriggerInteraction.Ignore) && map.BuildingContaining(p, .5f) == null;

        // 정적 맵 기준 시선 확보 여부(규칙 AI에 허용된 맵 지식). 센서 판정과 같은 레이어(1)를 쓴다.
        public bool LineOfSight(Vector3 from, Vector3 to) => !Physics.Linecast(from, to, 1, QueryTriggerInteraction.Ignore);

        // 교전 고도: 목표가 실내면 눈높이(문·창 개구부로 보이도록), 실외면 눈높이 + 2 m
        public float EngageHeight()
        {
            bool indoor = map.BuildingContaining(LastSeen, .5f) != null;
            return Mathf.Clamp(LastSeen.y + (indoor ? 0f : 2f), map.floor + 1.3f, map.floor + 7f);
        }

        public float TravelTime(Vector3 target, List<Vector3> scratch)
        {
            float speed = s.droneMaxSpeed * .8f;
            if (map.flight.FindPath(Position, target, scratch)) return FlightGrid.Length(Position, scratch) / speed;
            return Vector3.Distance(Position, target) / speed * 3f;   // 경로를 못 찾으면 비싸게
        }
    }

    public sealed class RuleNavigator
    {
        readonly List<Vector3> route = new List<Vector3>();
        readonly List<Vector3> scratch = new List<Vector3>();
        Vector3 goal = new Vector3(float.NaN, 0, 0); int index; float nextPlan;
        public bool Failed { get; private set; }

        public void Clear() { route.Clear(); index = 0; goal = new Vector3(float.NaN, 0, 0); Failed = false; nextPlan = 0; }

        void Plan(RuleBlackboard bb, Vector3 target)
        {
            route.Clear(); index = 0; goal = target; Failed = false; nextPlan = bb.Now + 1f;
            var map = bb.map; Vector3 from = bb.Position;
            var bs = map.BuildingContaining(from); var bt = map.BuildingContaining(target);
            if (bs != null && bs != bt) { route.Add(bs.DoorInside()); route.Add(bs.DoorOutside()); from = bs.DoorOutside(); }
            Vector3 open = bt != null && bt != bs ? bt.DoorOutside() : target;
            if (bs != null && bs == bt) { route.Add(target); return; }        // 같은 실내: 직선
            if (map.flight.FindPath(from, open, scratch)) route.AddRange(scratch);
            else { Failed = true; route.Add(open); }
            if (bt != null && bt != bs) { route.Add(bt.DoorInside()); route.Add(target); }
        }

        // 목표까지 이동할 월드 속도 방향(크기 0~1)
        public Vector3 Direction(RuleBlackboard bb, Vector3 target, float arrive = .5f)
        {
            if (float.IsNaN(goal.x) || (target - goal).sqrMagnitude > 2.25f || bb.Now >= nextPlan && (target - goal).sqrMagnitude > .04f) Plan(bb, target);
            else if (bb.Now >= nextPlan) { nextPlan = bb.Now + 1f; }
            while (index < route.Count - 1 && (route[index] - bb.Position).sqrMagnitude < .5f) index++;
            if (route.Count == 0) return Vector3.zero;
            Vector3 wp = route[index], delta = wp - bb.Position;
            float toGoal = Vector3.Distance(bb.Position, target);
            if (index == route.Count - 1 && toGoal < arrive) return Vector3.zero;
            float speed = index == route.Count - 1 ? Mathf.Clamp(toGoal / 3f, .2f, 1f) : 1f;
            return delta.normalized * speed;
        }

        public Vector3 NextWaypoint(RuleBlackboard bb) => route.Count > 0 ? route[Mathf.Min(index, route.Count - 1)] : bb.Position;
    }

    public enum ActionStatus { Running, Success, Failure }

    public abstract class RuleAction
    {
        public abstract string Name { get; }
        protected RuleKit kit;
        protected float started;
        public object Target;           // 같은 행동·같은 대상이면 재계획 시 이어서 실행
        protected RuleAction(RuleKit kit) { this.kit = kit; }
        public virtual void Begin() { started = kit.bb.Now; kit.nav.Clear(); }
        public abstract ActionStatus Tick(out DroneAction action);
        protected float Elapsed => kit.bb.Now - started;
    }

    // 공통 행동 6종과 조향 변환을 묶은 도구 상자(FSM과 BT+GOAP가 각각 하나씩 소유)
    public sealed class RuleKit
    {
        public readonly RuleBlackboard bb = new RuleBlackboard();
        public readonly RuleNavigator nav = new RuleNavigator();
        public DroneAction lastAction;
        public readonly ApproachAction approach; public readonly HoldBandAction hold; public readonly GoToLastSeenAction goToLastSeen;
        public readonly SweepCoverAction sweep; public readonly EnterBuildingAction enter; public readonly UnstickAction unstick;

        public RuleKit()
        {
            approach = new ApproachAction(this); hold = new HoldBandAction(this); goToLastSeen = new GoToLastSeenAction(this);
            sweep = new SweepCoverAction(this); enter = new EnterBuildingAction(this); unstick = new UnstickAction(this);
        }

        // 원하는 월드 속도(크기≤1)와 시선(yaw/pitch, 도)을 다섯 제어값으로 변환. 모든 규칙 AI가 이 함수만 쓴다.
        public DroneAction Steer(Vector3 worldVelocity, float desiredYaw, float desiredPitch)
        {
            const float yawPerDecision = 120f * CompareSettings.PhysicsStep * CompareSettings.PhysicsPerDecision;
            const float pitchPerDecision = 90f * CompareSettings.PhysicsStep * CompareSettings.PhysicsPerDecision;
            float yawCmd = Mathf.Clamp(Mathf.DeltaAngle(bb.Yaw, desiredYaw) / yawPerDecision, -1, 1);
            float pitchCmd = Mathf.Clamp((desiredPitch - bb.Pitch) / pitchPerDecision, -1, 1);
            float midYaw = bb.Yaw + yawCmd * yawPerDecision * .5f;
            var local = Quaternion.Inverse(Quaternion.Euler(0, midYaw, 0)) * Vector3.ClampMagnitude(worldVelocity, 1);
            lastAction = new DroneAction(local.z, local.x, local.y, yawCmd, pitchCmd);
            return lastAction;
        }

        public static void Look(Vector3 from, Vector3 to, out float yaw, out float pitch)
        {
            var d = to - from; yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            pitch = Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg;
        }

        // 이동 방향을 바라보며 이동(목표가 안 보일 때)
        public DroneAction MoveLookingAhead(Vector3 target, float pitch = -10f, float arrive = .5f)
        {
            var v = nav.Direction(bb, target, arrive);
            var ahead = nav.NextWaypoint(bb) - bb.Position;
            float yaw = new Vector2(ahead.x, ahead.z).sqrMagnitude > .04f ? Mathf.Atan2(ahead.x, ahead.z) * Mathf.Rad2Deg : bb.Yaw;
            return Steer(v, yaw, pitch);
        }

        // 마지막 관측 위치를 바라보며 이동
        public DroneAction MoveLookingAt(Vector3 target, Vector3 lookAt, float arrive = .5f)
        {
            var v = nav.Direction(bb, target, arrive);
            Look(bb.Position, lookAt, out float yaw, out float pitch);
            return Steer(v, yaw, pitch);
        }
    }

    // 1) 접근: 마지막 관측 위치 쪽 교전 거리 구간 중앙(11.5 m), 고도 = 목표 눈높이 + 2 m
    public sealed class ApproachAction : RuleAction
    {
        public override string Name => "Approach";
        public ApproachAction(RuleKit k) : base(k) { }
        public Vector3 Goal()
        {
            var bb = kit.bb; var s = bb.s;
            Vector3 away = Vector3.ProjectOnPlane(bb.Position - bb.LastSeen, Vector3.up);
            if (away.sqrMagnitude < .01f) away = Quaternion.Euler(0, bb.Yaw, 0) * Vector3.back;
            away.Normalize();
            float dist = Mathf.Min((s.bandMin + s.bandMax) * .5f, Mathf.Max(s.bandMin, bb.HorizontalDistance));
            float y = bb.EngageHeight();
            Vector3 fallback = bb.FlyPoint(bb.LastSeen); bool hasFallback = false;
            foreach (float turn in new[] { 0f, 30f, -30f, 60f, -60f, 90f, -90f })
            {
                var p = bb.LastSeen + Quaternion.Euler(0, turn, 0) * away * dist; p.y = y;
                if (!bb.FreeAt(p)) continue;
                if (bb.LineOfSight(p, bb.LastSeen)) return p;          // 시선이 확보되는 지점 우선
                if (!hasFallback) { fallback = p; hasFallback = true; }
            }
            return fallback;
        }
        public override ActionStatus Tick(out DroneAction action)
        {
            var bb = kit.bb; action = default;
            if (!bb.HasMemory) return ActionStatus.Failure;
            if (bb.HorizontalDistance <= bb.s.bandMax - 1f && !bb.TooClose) { action = kit.MoveLookingAt(bb.Position, bb.LastSeen); return ActionStatus.Success; }
            action = kit.MoveLookingAt(Goal(), bb.LastSeen);
            return ActionStatus.Running;
        }
    }

    // 2) 거리 유지·조준: 8~15 m 유지, 너무 가까우면 후퇴, 내려다보는 각이 크면 수평 거리를 늘림. 시선은 항상 플레이어
    //    목표 지점에서 시선이 끊기면(문·창 개구부 너머의 실내 목표 등) 이동하지 않고 현재 위치에서 조준을 유지한다.
    public sealed class HoldBandAction : RuleAction
    {
        public override string Name => "HoldBand";
        public HoldBandAction(RuleKit k) : base(k) { }
        public override ActionStatus Tick(out DroneAction action)
        {
            var bb = kit.bb; var s = bb.s; action = default;
            if (!bb.Visible) return ActionStatus.Failure;
            float y = bb.EngageHeight();
            float want = Mathf.Clamp(bb.HorizontalDistance, s.bandMin + 1f, s.bandMax - 1f);
            float steepMin = Mathf.Max(0f, y - bb.LastSeen.y) / Mathf.Tan((s.maxDepression - 5f) * Mathf.Deg2Rad);
            want = Mathf.Max(want, steepMin);
            Vector3 away = Vector3.ProjectOnPlane(bb.Position - bb.LastSeen, Vector3.up);
            if (away.sqrMagnitude < .01f) away = Quaternion.Euler(0, bb.Yaw, 0) * Vector3.back;
            var goal = bb.LastSeen + away.normalized * want; goal.y = y;
            if (!bb.FreeAt(goal) || !bb.LineOfSight(goal, bb.LastSeen)) goal = bb.Position;
            action = kit.MoveLookingAt(goal, bb.LastSeen, .3f);
            return ActionStatus.Running;
        }
    }

    // 3) 마지막 관측 위치로 직행(예측 없음). 이동 방향을 바라봄
    public sealed class GoToLastSeenAction : RuleAction
    {
        public override string Name => "GoToLastSeen";
        public GoToLastSeenAction(RuleKit k) : base(k) { }
        public override ActionStatus Tick(out DroneAction action)
        {
            var bb = kit.bb; action = default;
            if (!bb.HasMemory) return ActionStatus.Failure;
            if (bb.AtLastSeen) { action = kit.Steer(Vector3.zero, bb.Yaw, -10f); return ActionStatus.Success; }
            if (Elapsed > 12f) return ActionStatus.Failure;
            action = kit.MoveLookingAhead(bb.FlyPoint(bb.LastSeen), -10f, .4f);
            return ActionStatus.Running;
        }
    }

    // 4) 엄폐물 순회: 구조물 외곽 2 m 바깥 8점을 시계 방향으로 한 바퀴. 진행 방향을 바라봄(벽면을 따라 훑어봄)
    public sealed class SweepCoverAction : RuleAction
    {
        public override string Name => "SweepCover";
        public ArenaObstacle Cover => Target as ArenaObstacle;
        readonly List<Vector3> points = new List<Vector3>(); int index, visited;
        public float RemainingFraction => points.Count == 0 ? 1f : 1f - (float)visited / points.Count;   // 읽기 전용(BT+GOAP 비용 계산)
        public SweepCoverAction(RuleKit k) : base(k) { }
        public float LoopTime(RuleBlackboard bb)
        {
            var c = Cover; if (c == null) return 0;
            var h = c.HalfXZ; return 4f * (h.x + h.y + 4f) / (bb.s.droneMaxSpeed * .6f);
        }
        public override void Begin()
        {
            base.Begin(); points.Clear(); visited = 0;
            var c = Cover; if (c == null) return;
            float height = c.kind == ObstacleKind.Container ? 2.2f : 1.6f;
            foreach (var p in c.OrbitPoints(height)) if (kit.bb.FreeAt(p)) points.Add(p);
            index = 0; float best = float.PositiveInfinity;
            for (int i = 0; i < points.Count; i++) { float d = Vector3.Distance(points[i], kit.bb.Position); if (d < best) { best = d; index = i; } }
        }
        public override ActionStatus Tick(out DroneAction action)
        {
            var bb = kit.bb; action = default;
            if (points.Count == 0) return ActionStatus.Failure;
            if (visited >= points.Count) return ActionStatus.Success;
            var p = points[index];
            if (Vector3.Distance(bb.Position, p) < 1f || kit.nav.Failed || Elapsed > 6f * (visited + 1))
            { visited++; index = (index + 1) % points.Count; kit.nav.Clear(); if (visited >= points.Count) return ActionStatus.Success; p = points[index]; }
            action = kit.MoveLookingAhead(p, -15f, .8f);
            return ActionStatus.Running;
        }
    }

    // 5) 실내 진입: 문 밖 → 문 안 → 방 중앙 → 제자리 360° 둘러보기
    public sealed class EnterBuildingAction : RuleAction
    {
        public override string Name => "EnterBuilding";
        public ArenaObstacle Building => Target as ArenaObstacle;
        float scanned; bool inside;
        public EnterBuildingAction(RuleKit k) : base(k) { }
        public override void Begin() { base.Begin(); scanned = 0; inside = false; }
        public override ActionStatus Tick(out DroneAction action)
        {
            var bb = kit.bb; action = default; var b = Building;
            if (b == null) return ActionStatus.Failure;
            var center = b.InteriorCenter();
            if (!inside)
            {
                if (Elapsed > 15f) return ActionStatus.Failure;
                if (Vector3.Distance(bb.Position, center) < .8f) inside = true;
                else { action = kit.MoveLookingAhead(center, -10f, .6f); return ActionStatus.Running; }
            }
            const float yawPerDecision = 120f * CompareSettings.PhysicsStep * CompareSettings.PhysicsPerDecision;
            scanned += yawPerDecision;
            action = kit.Steer(Vector3.zero, bb.Yaw + 90f, -15f);
            return scanned >= 360f ? ActionStatus.Success : ActionStatus.Running;
        }
    }

    // 6) 탈출: 직전 이동의 반대 방향 + 상승을 0.6초
    public sealed class UnstickAction : RuleAction
    {
        public override string Name => "Unstick";
        Vector3 escape;
        public UnstickAction(RuleKit k) : base(k) { }
        public override void Begin()
        {
            base.Begin();
            var a = kit.lastAction;
            var world = Quaternion.Euler(0, kit.bb.Yaw, 0) * new Vector3(a.strafe, 0, a.forward);
            escape = (-world.normalized + Vector3.up * .6f).normalized;
            if (world.sqrMagnitude < .01f) escape = Vector3.up;
        }
        public override ActionStatus Tick(out DroneAction action)
        {
            action = kit.Steer(escape, kit.bb.Yaw, kit.bb.Pitch);
            if (Elapsed >= .6f) { kit.nav.Clear(); return ActionStatus.Success; }
            return ActionStatus.Running;
        }
    }
}
