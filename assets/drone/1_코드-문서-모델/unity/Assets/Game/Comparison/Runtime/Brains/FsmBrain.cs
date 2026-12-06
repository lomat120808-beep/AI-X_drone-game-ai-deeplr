using System.Collections.Generic;
using DroneSurvival.Training;

namespace DroneLab.Comparison
{
    // 5.1 FSM: 감지(공통 조건) → 상태 판단(전환 표) → 상태별 행동(공통 행동) → 전환 처리(행동 초기화)
    //
    //  현재 상태        조건                           다음 상태
    //  (모든 상태)      Stuck                          Unstick (끝나면 이전 상태로)
    //  (모든 상태)      Visible && TooFar              Approach
    //  (모든 상태)      Visible && !TooFar             Hold
    //  Approach/Hold    !Visible && !Lost              Pursue (마지막 관측 쪽으로 계속 접근)
    //  Approach/Hold/Pursue  Lost(0.5 s)               GoToLastSeen
    //  GoToLastSeen     도착/실패 && NearBuilding(미확인)  SearchBuilding
    //  GoToLastSeen     도착/실패                       SweepCover(마지막 위치에서 가장 가까운 구조물)
    //  SearchBuilding   끝(그 건물은 확인 기록에 추가)    SweepCover(확인 안 한 구조물 중 가장 가까운 것)
    //  ※ 확인 기록(swept)은 구조물별 집합이며 BT+GOAP와 같은 규칙. 플레이어가 다시 보이면 비운다.
    //  SweepCover       한 바퀴 끝                      SweepCover(다음으로 가까운 구조물, 모두 돌면 처음부터) — 포기 없음
    public sealed class FsmBrain : IDroneBrain
    {
        public enum State { Approach, Hold, Pursue, GoToLastSeen, SearchBuilding, SweepCover, Unstick }
        public string Name => "FSM";
        public State Current { get; private set; }
        RuleKit kit; RuleAction action; State resume;
        readonly HashSet<ArenaObstacle> swept = new HashSet<ArenaObstacle>();
        string lastTransition = "";

        public void BeginEpisode(DroneEnv env)
        {
            kit = new RuleKit(); kit.bb.Begin(env); kit.bb.Update();
            swept.Clear(); lastTransition = "";
            Enter(kit.bb.TooFar ? State.Approach : State.Hold, null, "시작: 플레이어 보임");
        }

        void Enter(State next, object target, string reason)
        {
            Current = next; lastTransition = reason;
            action = next switch
            {
                State.Approach => kit.approach,
                State.Pursue => kit.approach,
                State.Hold => kit.hold,
                State.GoToLastSeen => kit.goToLastSeen,
                State.SearchBuilding => kit.enter,
                State.SweepCover => kit.sweep,
                _ => kit.unstick,
            };
            action.Target = target; action.Begin();
        }

        ArenaObstacle NextCover()
        {
            foreach (var o in kit.bb.CoversByDistance()) if (!swept.Contains(o)) return o;
            swept.Clear();
            var all = kit.bb.CoversByDistance(); return all.Count > 0 ? all[0] : null;
        }

        void StartSearch(string reason)
        {
            var bb = kit.bb;
            if (bb.NearBuilding && !swept.Contains(bb.LastSeenBuilding)) Enter(State.SearchBuilding, bb.LastSeenBuilding, reason + " → 건물 근처");
            else { var c = NextCover(); Enter(State.SweepCover, c, reason + " → 엄폐물 순회"); }
        }

        public DroneAction Decide(DroneEnv env, float[] observation)
        {
            var bb = kit.bb; bb.Update(); var s = bb.s;

            // ── 상태 판단 ──
            if (bb.Stuck && Current != State.Unstick) { resume = Current; Enter(State.Unstick, null, "끼임"); }
            else if (Current != State.Unstick)
            {
                if (bb.Visible)
                {
                    swept.Clear();
                    if (Current == State.Hold && bb.HorizontalDistance > s.bandMax + 1f) Enter(State.Approach, null, "멀어짐");
                    else if (Current != State.Hold && Current != State.Approach) Enter(bb.TooFar ? State.Approach : State.Hold, null, "다시 보임");
                }
                else if (Current == State.Approach || Current == State.Hold)
                {
                    if (bb.Lost) Enter(State.GoToLastSeen, null, "놓침");
                    else if (Current == State.Hold) Enter(State.Pursue, null, "가려짐");
                }
                else if (Current == State.Pursue && bb.Lost) Enter(State.GoToLastSeen, null, "놓침");
            }

            // ── 상태별 행동 ──
            var status = action.Tick(out var command);
            if (status != ActionStatus.Running)
            {
                switch (Current)
                {
                    case State.Unstick: Enter(resume == State.Unstick ? State.GoToLastSeen : resume, resumeTarget(), "탈출 끝"); break;
                    case State.Approach: if (bb.Visible) Enter(State.Hold, null, "교전 거리 도착"); else if (bb.Lost) Enter(State.GoToLastSeen, null, "놓침"); break;
                    case State.Pursue: if (bb.Lost) Enter(State.GoToLastSeen, null, "놓침"); break;
                    case State.Hold: break;   // 안 보이면 위의 전환이 처리
                    case State.GoToLastSeen: StartSearch("마지막 위치 확인"); break;
                    case State.SearchBuilding: if (kit.enter.Building != null) swept.Add(kit.enter.Building); Enter(State.SweepCover, NextCover(), "실내 확인 끝 → 다음 엄폐물"); break;
                    case State.SweepCover: if (kit.sweep.Cover != null) swept.Add(kit.sweep.Cover); Enter(State.SweepCover, NextCover(), "순회 끝 → 다음 엄폐물"); break;
                }
                action.Tick(out command);   // 전환된 상태의 행동으로 이번 제어값을 만든다
            }
            return command;
        }

        object resumeTarget() => resume == State.SweepCover ? (object)kit.sweep.Cover : resume == State.SearchBuilding ? kit.enter.Building : null;

        public string DebugText => $"FSM  {Current}  ({lastTransition})";
    }
}
