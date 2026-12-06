using System;
using System.Collections.Generic;
using UnityEngine;
using DroneSurvival.Training;

namespace DroneLab.Comparison
{
    // 5.2 BT+GOAP: BT가 공통 조건으로 목표 상태를 고르고, GOAP가 공통 행동 6종을
    // 선행 조건·효과·기대 비용으로 조합해 순서를 계획한다.
    //  수색 행동의 기대 비용 = 소요 시간 / 성공 확률. 성공 확률은 플레이어 위치 믿음(마지막 관측 위치 중심,
    //  반경 = 플레이어 속도 × (놓친 시간 + 소요 시간)의 고정 표본 48점) 중 그 행동이 확인하는 비율.
    //  이미 확인한 곳(마지막 위치, 순회한 엄폐물, 들어가 본 건물)이 덮는 점은 믿음에서 뺀다.
    //  사용 정보는 FSM과 같다: 정적 맵, 마지막 관측 위치, 놓친 시간(+ 게임 규칙 값인 플레이어 속도).
    //  재계획: 목표 변경 / 행동 성공·실패 → 즉시.  1초마다 → 새 첫 행동의 기대 비용이 현재보다 25% 이상 작을 때만 교체.
    //  근거와 수정 전후 비교: Training/BTGOAP_REVISION.md
    public sealed class BtGoapBrain : IDroneBrain
    {
        public string Name => "BTGOAP";

        // ── 사실(world state) ──
        [Flags]
        public enum Fact
        {
            // NearBuilding = 마지막 위치 근처 건물이 있고, 아직 들어가 보지 않음(건물별 기록). FSM과 같은 규칙
            None = 0, Visible = 1, InBand = 2, HasMemory = 4, LastSeenChecked = 8, NearBuilding = 16,
            Stuck = 64, TargetEngaged = 128, TargetReacquired = 256, NotStuck = 512,
        }

        const int BeliefPoints = 48;
        const float MinProbability = .05f, SwitchRatio = .75f, SweepSeeDistance = 3.5f, BodyHeight = 1.2f, BuildingFloor = .32f;
        static readonly Vector2[] UnitDisc = BuildDisc();
        static Vector2[] BuildDisc()
        {
            // 해바라기 배치: 원 안에 고르게 퍼진 결정론적 점(재현성)
            var d = new Vector2[BeliefPoints];
            for (int i = 0; i < BeliefPoints; i++)
            {
                float r = Mathf.Sqrt((i + .5f) / BeliefPoints), th = i * 2.399963f;
                d[i] = new Vector2(Mathf.Cos(th), Mathf.Sin(th)) * r;
            }
            return d;
        }

        // ── BT ──
        enum Node { Success, Failure }
        abstract class BtNode { public abstract Node Tick(); }
        sealed class Selector : BtNode { readonly BtNode[] c; public Selector(params BtNode[] c) { this.c = c; } public override Node Tick() { foreach (var n in c) if (n.Tick() == Node.Success) return Node.Success; return Node.Failure; } }
        sealed class Sequence : BtNode { readonly BtNode[] c; public Sequence(params BtNode[] c) { this.c = c; } public override Node Tick() { foreach (var n in c) if (n.Tick() == Node.Failure) return Node.Failure; return Node.Success; } }
        sealed class Condition : BtNode { readonly Func<bool> f; public Condition(Func<bool> f) { this.f = f; } public override Node Tick() => f() ? Node.Success : Node.Failure; }
        sealed class SetGoal : BtNode { readonly Action a; public SetGoal(Action a) { this.a = a; } public override Node Tick() { a(); return Node.Success; } }

        // ── GOAP ──
        sealed class GoapAction
        {
            public string name; public Fact pre, preFalse, add, remove;
            public Func<float> cost; public Func<RuleAction> make; public Func<object> target;
        }

        RuleKit kit; BtNode tree;
        readonly List<GoapAction> actions = new List<GoapAction>();
        readonly List<GoapAction> plan = new List<GoapAction>();
        readonly List<Vector3> scratch = new List<Vector3>();
        readonly HashSet<ArenaObstacle> swept = new HashSet<ArenaObstacle>();     // 순회한 구조물(+ 들어가 본 건물)
        readonly HashSet<ArenaObstacle> entered = new HashSet<ArenaObstacle>();   // 들어가 본 건물. 다시 보일 때만 비움
        readonly List<ArenaObstacle> candidates = new List<ArenaObstacle>();
        Fact goal, memory; string goalName = "", planText = "";
        RuleAction running; GoapAction runningStep;
        float nextReplan, firstCost; bool replan;
        ArenaObstacle bestCover; float bestCoverCost, lastProbability = float.NaN;

        public void BeginEpisode(DroneEnv env)
        {
            kit = new RuleKit(); kit.bb.Begin(env); kit.bb.Update();
            swept.Clear(); entered.Clear(); memory = Fact.None; plan.Clear(); running = null; runningStep = null; replan = true; nextReplan = 0;
            var bb = kit.bb; var s = bb.s;

            tree = new Selector(
                new Sequence(new Condition(() => bb.Stuck), new SetGoal(() => Goal(Fact.NotStuck, "탈출"))),
                new Sequence(new Condition(() => bb.Visible), new SetGoal(() => Goal(Fact.TargetEngaged, "처치"))),
                new Sequence(new Condition(() => bb.HasMemory && !bb.Lost), new SetGoal(() => Goal(Fact.InBand, "접근 유지"))),
                new Sequence(new Condition(() => bb.Lost), new SetGoal(() => Goal(Fact.TargetReacquired, "재탐지"))));

            actions.Clear();
            actions.Add(new GoapAction { name = "Unstick", pre = Fact.Stuck, add = Fact.NotStuck, remove = Fact.Stuck, cost = () => .6f, make = () => kit.unstick });
            actions.Add(new GoapAction
            {
                name = "Approach", pre = Fact.HasMemory, add = Fact.InBand, make = () => kit.approach,
                cost = () => Math.Max(0f, bb.HorizontalDistance - s.bandMax) / (s.droneMaxSpeed * .8f) + .1f,
            });
            actions.Add(new GoapAction
            {
                name = "HoldBand", pre = Fact.Visible | Fact.InBand, add = Fact.TargetEngaged, make = () => kit.hold,
                cost = () => (1f - bb.AimProgress) * s.aimSeconds + .1f,
            });
            actions.Add(new GoapAction
            {
                name = "GoToLastSeen", pre = Fact.HasMemory, preFalse = Fact.LastSeenChecked, add = Fact.LastSeenChecked | Fact.TargetReacquired,
                make = () => kit.goToLastSeen, cost = LastSeenCost,
            });
            actions.Add(new GoapAction
            {
                name = "EnterBuilding", pre = Fact.NearBuilding, add = Fact.TargetReacquired, remove = Fact.NearBuilding,
                make = () => kit.enter, target = () => bb.LastSeenBuilding, cost = () => BuildingCost(bb.LastSeenBuilding),
            });
            actions.Add(new GoapAction
            {
                name = "SweepCover", pre = Fact.HasMemory, add = Fact.TargetReacquired, make = () => kit.sweep,
                target = () => bestCover, cost = ChooseCover,
            });
        }

        void Goal(Fact g, string name) { if (g != goal) replan = true; goal = g; goalName = name; }

        // ── 믿음(플레이어가 있을 수 있는 곳) ──
        static bool InBuildingXZ(ArenaObstacle b, Vector3 p) => b != null && b.ContainsXZ(p, -.15f);
        ArenaObstacle BuildingAt(Vector3 p)
        {
            foreach (var o in kit.bb.map.obstacles) if (o.kind == ObstacleKind.Building && InBuildingXZ(o, p)) return o;
            return null;
        }

        // 표본 점(플레이어 몸 중심 높이). 아레나 밖·컨테이너 안은 제외
        bool Sample(Vector2 u, float radius, out Vector3 p)
        {
            var bb = kit.bb; var map = bb.map;
            p = bb.LastSeen + new Vector3(u.x, 0, u.y) * radius;
            if (!map.InsideArea(p, .5f)) return false;
            foreach (var o in map.obstacles) if (o.kind == ObstacleKind.Container && o.ContainsXZ(p, .3f)) return false;
            var b = BuildingAt(p);
            p.y = (b != null ? b.position.y + BuildingFloor : map.floor) + BodyHeight;
            return true;
        }

        bool SeenFromLastSeen(Vector3 p)
        {
            var bb = kit.bb; var v = bb.FlyPoint(bb.LastSeen);
            return Vector3.Distance(v, p) <= bb.s.detectionRange && bb.LineOfSight(v, p);
        }
        bool SweepSees(ArenaObstacle c, Vector3 p) => c.FootprintDistance(p) <= SweepSeeDistance && BuildingAt(p) == null;

        bool AlreadyChecked(Vector3 p)
        {
            if ((memory & Fact.LastSeenChecked) != 0 && SeenFromLastSeen(p)) return true;
            foreach (var b in entered) if (InBuildingXZ(b, p)) return true;
            foreach (var c in swept) if (c.kind == ObstacleKind.Container && SweepSees(c, p)) return true;
            return false;
        }

        // 소요 시간 동안 퍼진 믿음 중, 아직 확인하지 않은 점에서 이 행동이 확인하는 비율
        float Probability(float duration, Func<Vector3, bool> covers)
        {
            var bb = kit.bb;
            float radius = Mathf.Max(2f, bb.s.playerSpeed * (bb.Age + duration));
            int alive = 0, hit = 0;
            foreach (var u in UnitDisc)
            {
                if (!Sample(u, radius, out var p) || AlreadyChecked(p)) continue;
                alive++; if (covers(p)) hit++;
            }
            return alive == 0 ? 0f : (float)hit / alive;
        }

        float Expected(float duration, float probability) { lastProbability = probability; return duration / Mathf.Max(MinProbability, probability); }

        float LastSeenCost()
        {
            var bb = kit.bb; float t = bb.TravelTime(bb.FlyPoint(bb.LastSeen), scratch) + .5f;
            return Expected(t, Probability(t, SeenFromLastSeen));
        }

        float BuildingCost(ArenaObstacle b)
        {
            if (b == null) return 1e4f;
            float t = kit.bb.TravelTime(b.DoorOutside(), scratch) + 1.5f + 3f;
            return Expected(t, Probability(t, p => InBuildingXZ(b, p)));
        }

        float SweepCost(ArenaObstacle c, float remaining = 1f)
        {
            if (c == null) return 1e4f;
            var bb = kit.bb;
            float near = float.PositiveInfinity; Vector3 best = bb.Position;
            foreach (var p in c.OrbitPoints(c.kind == ObstacleKind.Container ? 2.2f : 1.6f))
            { float d = Vector3.Distance(p, bb.Position); if (d < near && bb.FreeAt(p)) { near = d; best = p; } }
            var saved = kit.sweep.Target; kit.sweep.Target = c; float loop = kit.sweep.LoopTime(bb); kit.sweep.Target = saved;
            float t = (remaining < 1f ? 0f : bb.TravelTime(best, scratch)) + loop * remaining;
            return Expected(t, Probability(t, p => SweepSees(c, p)));
        }

        // 확인 안 한 구조물 중 마지막 위치에서 가까운 3개 → 기대 비용 최소. 모두 확인했으면 전체에서(기록은 여기서 바꾸지 않음)
        float ChooseCover()
        {
            candidates.Clear();
            var all = kit.bb.CoversByDistance();
            foreach (var o in all) if (!swept.Contains(o) && candidates.Count < 3) candidates.Add(o);
            if (candidates.Count == 0) for (int i = 0; i < all.Count && i < 3; i++) candidates.Add(all[i]);
            bestCover = null; bestCoverCost = 1e4f; float p = float.NaN;
            foreach (var c in candidates) { float cost = SweepCost(c); if (cost < bestCoverCost) { bestCoverCost = cost; bestCover = c; p = lastProbability; } }
            lastProbability = p;
            return bestCoverCost;
        }

        Fact Facts()
        {
            var bb = kit.bb; Fact f = memory;
            if (bb.Visible) f |= Fact.Visible;
            if (bb.InBand || (bb.Visible && bb.TooClose)) f |= Fact.InBand;   // 너무 가까우면 HoldBand가 물러난다
            if (bb.HasMemory) f |= Fact.HasMemory;
            if (bb.NearBuilding && !entered.Contains(bb.LastSeenBuilding)) f |= Fact.NearBuilding;
            if (bb.Stuck) f |= Fact.Stuck; else f |= Fact.NotStuck;
            return f;
        }

        // 순방향 균일 비용 탐색(최대 3단계). 비용은 계획 시점에 한 번 계산.
        bool Plan(Fact start, Fact want)
        {
            plan.Clear(); firstCost = float.PositiveInfinity;
            var costs = new float[actions.Count];
            for (int i = 0; i < actions.Count; i++) costs[i] = float.NaN;   // 필요할 때 한 번만 계산
            var open = new List<(float g, Fact s, List<int> path)> { (0, start, new List<int>()) };
            while (open.Count > 0)
            {
                int bi = 0; for (int i = 1; i < open.Count; i++) if (open[i].g < open[bi].g) bi = i;
                var node = open[bi]; open.RemoveAt(bi);
                if ((node.s & want) == want)
                {
                    foreach (int k in node.path) plan.Add(actions[k]);
                    if (node.path.Count > 0) firstCost = costs[node.path[0]];
                    planText = string.Join(" → ", plan.ConvertAll(p => p.name)); return true;
                }
                if (node.path.Count >= 3) continue;
                for (int i = 0; i < actions.Count; i++)
                {
                    var a = actions[i];
                    if ((node.s & a.pre) != a.pre || (node.s & a.preFalse) != 0 || node.path.Contains(i)) continue;
                    var next = (node.s | a.add) & ~a.remove;
                    if (next == node.s) continue;
                    var p = new List<int>(node.path) { i };
                    if (float.IsNaN(costs[i])) costs[i] = Math.Max(.01f, a.cost());
                    open.Add((node.g + costs[i], next, p));
                }
            }
            planText = "(계획 없음)"; return false;
        }

        void MakePlan()
        {
            replan = false; nextReplan = kit.bb.Now + kit.bb.s.replanSeconds;
            if (!Plan(Facts(), goal) || plan.Count == 0)
            {
                // 계획이 없거나 목표가 이미 참이면 목표별 기본 행동(공통 행동 중 하나)
                plan.Clear(); firstCost = float.PositiveInfinity;
                var fallback = actions.Find(a => a.name == (goal == Fact.TargetReacquired ? "SweepCover" : goal == Fact.NotStuck ? "Unstick" : "Approach"));
                if (fallback.name == "SweepCover") ChooseCover();
                plan.Add(fallback); planText = "기본: " + fallback.name;
            }
        }

        bool SameAsRunning(GoapAction step) => runningStep != null && step.name == runningStep.name && Equals(step.target?.Invoke(), running.Target);

        // 주기 재계획: 현재 행동이 아직 유효하고 새 첫 행동이 충분히(25%) 싸지 않으면 현재 행동을 유지
        bool KeepRunning(GoapAction first)
        {
            if (running == null || runningStep == null || runningStep.name == "Unstick" || SameAsRunning(first)) return false;
            var f = Facts();
            if ((f & runningStep.pre) != runningStep.pre || (f & runningStep.preFalse) != 0 || (runningStep.add & goal) == 0) return false;
            float current = runningStep.name == "SweepCover" ? SweepCost(kit.sweep.Cover, kit.sweep.RemainingFraction)
                          : runningStep.name == "EnterBuilding" ? BuildingCost(kit.enter.Building)
                          : runningStep.cost();
            return firstCost > SwitchRatio * current;
        }

        void Replan(bool periodic)
        {
            MakePlan();
            var first = plan[0];
            if (periodic && KeepRunning(first)) { plan.Clear(); planText += $"  (유지: {runningStep.name})"; return; }
            plan.RemoveAt(0); StartStep(first);
        }

        void StartStep(GoapAction step)
        {
            var next = step.make(); object target = step.target?.Invoke();
            // 같은 행동·같은 대상이 이미 실행 중이면 끊지 않고 이어감. 대상은 행동이 끝날 때까지 고정
            if (running == next && Equals(running.Target, target)) { runningStep = step; return; }
            running = next; runningStep = step; running.Target = target; running.Begin();
        }

        void Complete(GoapAction step, bool success)
        {
            // 효과를 기억(성공·실패 모두 같은 곳을 반복하지 않도록)
            if (step.name == "GoToLastSeen") memory |= Fact.LastSeenChecked;
            if (step.name == "EnterBuilding" && kit.enter.Building != null) { entered.Add(kit.enter.Building); swept.Add(kit.enter.Building); }
            if (step.name == "SweepCover" && kit.sweep.Cover != null)
            {
                swept.Add(kit.sweep.Cover);
                if (swept.Count >= kit.bb.map.obstacles.Count) swept.Clear();   // 모두 돌았으면 순회 기록만 처음부터(FSM과 같음). 건물 진입 기록은 유지
            }
        }

        public DroneAction Decide(DroneEnv env, float[] observation)
        {
            var bb = kit.bb; bb.Update();
            if (bb.Visible) { memory = Fact.None; swept.Clear(); entered.Clear(); }   // 새 관측 → 수색 기억 초기화(FSM과 같음)
            tree.Tick();                                                                 // 목표가 바뀌면 replan = true
            if (replan) Replan(false);
            else if (bb.Now >= nextReplan) Replan(true);

            DroneAction command;
            var status = running.Tick(out command);
            if (status != ActionStatus.Running)
            {
                Complete(runningStep, status == ActionStatus.Success);
                bool again = true;
                if (status == ActionStatus.Success && plan.Count > 0)
                {
                    var next = plan[0]; var f = Facts();
                    if ((f & next.pre) == next.pre && (f & next.preFalse) == 0) { plan.RemoveAt(0); running = null; StartStep(next); again = false; }
                }
                if (again) { running = null; runningStep = null; Replan(false); }
                running.Tick(out command);
            }
            return command;
        }

        public string DebugText => $"BT 목표: {goalName}  |  GOAP: {planText}  |  실행: {running?.Name}";
    }
}
