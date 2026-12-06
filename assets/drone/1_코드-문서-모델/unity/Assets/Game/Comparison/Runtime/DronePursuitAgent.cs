using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using DroneSurvival.Training;

namespace DroneLab.Comparison
{
    // PPO 학습용 ML-Agents 에이전트. PPO+LSTM과 PPO(MLP)가 모두 mlagents-learn으로
    // 똑같이 이 에이전트(같은 관측 46개·행동 5개·보상·시나리오 샘플링)로 학습한다.
    // 결정 요청과 Academy 진행은 ComparisonManager가 25 Hz로 직접 한다.
    public sealed class DronePursuitAgent : Agent
    {
        public const string BehaviorName = "DronePursuit";
        public DroneEnv env; public ComparisonManager manager; public int arenaIndex;
        public DroneAction Pending { get; private set; }
        public bool HasPending { get; private set; }
        readonly float[] obs = new float[DroneEnv.ObservationSize];

        public override void Initialize() { MaxStep = 0; }   // 제한 시간은 환경이 처리(시간 초과 = 종료 + 감점)

        public override void OnEpisodeBegin()
        {
            env.ResetEpisode(manager.NextTrainingCase(arenaIndex));
            HasPending = false;
        }

        public override void CollectObservations(VectorSensor sensor)
        {
            env.WriteObservation(obs);
            foreach (float v in obs) sensor.AddObservation(v);
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            var a = actions.ContinuousActions;
            Pending = new DroneAction(a[0], a[1], a[2], a[3], a[4]); HasPending = true;
        }

        public DroneAction TakePending() { HasPending = false; return Pending; }

        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var a = actionsOut.ContinuousActions; for (int i = 0; i < a.Length; i++) a[i] = 0;
        }
    }
}
