using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace DroneLab.Comparison
{
    // 7.3 평가 지표. 환경이 물리 단계마다 기록하므로 모든 AI에 같은 기준이 적용된다.
    //  시야 상실 사건: 보이던 플레이어가 lostAfter(0.5 s) 이상 연속으로 안 보인 구간(시작 시각 = 처음 안 보인 순간)
    //  재탐지 성공: 그 사건 이후 reacquireHold(0.3 s) 이상 연속으로 보임(짧은 노출은 재탐지로 치지 않고 사건이 이어짐)
    //  재탐지 시간 = 안정적으로 다시 보이기 시작한 시각 - 사건 시작 시각
    //  재탐지 실패: 에피소드 종료 시까지 안정적으로 다시 보지 못한 사건. 분모 = 시야 상실 사건 수
    //  끼임: 이동 명령 평균 크기 > stuckCommand 인데 1초 동안 이동 거리 < stuckDistance
    public sealed class EpisodeMetrics
    {
        public bool success, timeout;
        public float killTime = float.NaN, episodeTime;
        public int hits, decisions;
        public int visibleSteps, steps;
        public int lossEvents, reacquired;
        public readonly List<float> reacquireTimes = new List<float>();
        public int contactSteps, heightLimitSteps;
        public int stuckEvents, stuckDecisions;
        public float pathLength, altitudeSum;
        public int flees;

        bool lossCounted; float hiddenSince = -1, visibleSince = -1;

        public void Reset()
        {
            success = timeout = false; killTime = float.NaN; episodeTime = 0;
            hits = decisions = visibleSteps = steps = lossEvents = reacquired = 0; reacquireTimes.Clear();
            contactSteps = heightLimitSteps = stuckEvents = stuckDecisions = 0; pathLength = altitudeSum = 0; flees = 0;
            lossCounted = false; hiddenSince = -1; visibleSince = 0;   // 7.1: 시작 시 보이는 상태
        }

        public void Tick(float time, bool visible, bool contact, bool heightLimited, float moved, float altitude, float lostAfter, float reacquireHold)
        {
            steps++; pathLength += moved; altitudeSum += altitude;
            if (contact) contactSteps++;
            if (heightLimited) heightLimitSteps++;
            const float eps = 1e-4f;
            if (visible)
            {
                visibleSteps++;
                if (visibleSince < 0) visibleSince = time - CompareSettings.PhysicsStep;
                if (!lossCounted) hiddenSince = -1;                                   // 상실 전 짧은 가림은 무시
                else if (time - visibleSince >= reacquireHold - eps)
                {
                    reacquired++; reacquireTimes.Add(visibleSince - hiddenSince);
                    lossCounted = false; hiddenSince = -1;
                }
            }
            else
            {
                visibleSince = -1;
                if (hiddenSince < 0) hiddenSince = time - CompareSettings.PhysicsStep;
                if (!lossCounted && time - hiddenSince >= lostAfter - eps) { lossCounted = true; lossEvents++; }
            }
        }

        public int ReacquireFailures => lossEvents - reacquired;

        public static string Header =>
            "agent,model,train_seed,split,scenario,mode,case_index,case_seed,success,kill_time,episode_time,hits,decisions," +
            "visible_ratio,loss_events,reacquired,reacquire_fail,reacquire_rate,reacquire_time_mean," +
            "contact_time,height_limit_time,stuck_events,stuck_time,path_length,mean_altitude,player_flees,layout_attempts";

        public string Row(string agent, string model, string trainSeed, ScenarioCase c, int layoutAttempts)
        {
            var ci = CultureInfo.InvariantCulture;
            string F(float v) => float.IsNaN(v) ? "" : v.ToString("0.####", ci);
            float mean = 0; foreach (var t in reacquireTimes) mean += t;
            mean = reacquireTimes.Count > 0 ? mean / reacquireTimes.Count : float.NaN;
            float rate = lossEvents > 0 ? reacquired / (float)lossEvents : float.NaN;
            var sb = new StringBuilder();
            sb.Append(agent).Append(',').Append(model).Append(',').Append(trainSeed).Append(',')
              .Append(c.split).Append(',').Append(c.type).Append(',').Append(c.mode).Append(',').Append(c.index).Append(',').Append(c.Seed).Append(',')
              .Append(success ? 1 : 0).Append(',').Append(F(killTime)).Append(',').Append(F(episodeTime)).Append(',').Append(hits).Append(',').Append(decisions).Append(',')
              .Append(F(steps > 0 ? visibleSteps / (float)steps : 0)).Append(',').Append(lossEvents).Append(',').Append(reacquired).Append(',').Append(ReacquireFailures).Append(',')
              .Append(F(rate)).Append(',').Append(F(mean)).Append(',')
              .Append(F(contactSteps * CompareSettings.PhysicsStep)).Append(',').Append(F(heightLimitSteps * CompareSettings.PhysicsStep)).Append(',')
              .Append(stuckEvents).Append(',').Append(F(stuckDecisions * CompareSettings.PhysicsStep * CompareSettings.PhysicsPerDecision)).Append(',')
              .Append(F(pathLength)).Append(',').Append(F(steps > 0 ? altitudeSum / steps : 0)).Append(',').Append(flees).Append(',').Append(layoutAttempts);
            return sb.ToString();
        }
    }
}
