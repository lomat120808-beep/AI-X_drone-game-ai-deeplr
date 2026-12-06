using System;
using Unity.InferenceEngine;
using UnityEngine;
using DroneSurvival.Training;

namespace DroneLab.Comparison
{
    // 학습된 PPO 정책의 평가용 추론. 관측 46개 → 5개 제어값(결정적 평균 행동).
    public abstract class OnnxBrain : IDroneBrain, IDisposable
    {
        protected Worker worker; protected Model model;
        public string ModelName { get; }
        public abstract string Name { get; }
        protected OnnxBrain(ModelAsset asset)
        {
            if (asset == null) throw new ArgumentNullException(nameof(asset), "ONNX 모델이 없습니다(Resources/ComparisonModels).");
            ModelName = asset.name; model = ModelLoader.Load(asset); worker = new Worker(model, BackendType.CPU);
        }
        protected int InputDim(string input, int axis)
        {
            foreach (var i in model.inputs) if (i.name == input) return i.shape.Get(axis);
            throw new InvalidOperationException($"{ModelName}: 입력 '{input}' 없음");
        }
        protected bool HasOutput(string name) { foreach (var o in model.outputs) if (o.name == name) return true; return false; }
        protected static DroneAction ToAction(float[] a) =>
            new DroneAction(Mathf.Clamp(a[0], -1, 1), Mathf.Clamp(a[1], -1, 1), Mathf.Clamp(a[2], -1, 1), Mathf.Clamp(a[3], -1, 1), Mathf.Clamp(a[4], -1, 1));
        public abstract void BeginEpisode(DroneEnv env);
        public abstract DroneAction Decide(DroneEnv env, float[] observation);
        public virtual string DebugText => $"{Name}  model={ModelName}";
        public void Dispose() { worker?.Dispose(); worker = null; }
    }

    // ML-Agents(mlagents-learn)로 학습·내보낸 LSTM 정책. 입력 obs_0 [1,46], recurrent_in [1,1,M] → recurrent_out
    public sealed class LstmBrain : OnnxBrain
    {
        public override string Name => "PPO+LSTM";
        readonly int memorySize; float[] memory; readonly string actionOutput;
        public LstmBrain(ModelAsset asset) : base(asset)
        {
            memorySize = InputDim("recurrent_in", 2);
            actionOutput = HasOutput("deterministic_continuous_actions") ? "deterministic_continuous_actions" : "continuous_actions";
        }
        public override void BeginEpisode(DroneEnv env) { memory = new float[memorySize]; }   // 5.4: 에피소드 시작 시 내부 상태 초기화
        public override DroneAction Decide(DroneEnv env, float[] observation)
        {
            using var obs = new Tensor<float>(new TensorShape(1, observation.Length), observation);
            using var mem = new Tensor<float>(new TensorShape(1, 1, memorySize), memory);
            worker.SetInput("obs_0", obs); worker.SetInput("recurrent_in", mem);
            worker.Schedule();
            var action = (worker.PeekOutput(actionOutput) as Tensor<float>).DownloadToArray();
            memory = (worker.PeekOutput("recurrent_out") as Tensor<float>).DownloadToArray();
            return ToAction(action);
        }
    }

    // ML-Agents(mlagents-learn)로 학습·내보낸 메모리 없는 PPO(MLP) 정책. 입력 obs_0 [1,46] → 행동 [1,5]
    // PPO+LSTM과 같은 학습기·하이퍼파라미터, network_settings.memory만 없음. 현재 관측만으로 결정한다.
    public sealed class PpoBrain : OnnxBrain
    {
        public override string Name => "PPO";
        readonly string actionOutput;
        public PpoBrain(ModelAsset asset) : base(asset)
        {
            foreach (var i in model.inputs)
                if (i.name == "recurrent_in") throw new InvalidOperationException($"{ModelName}: LSTM 모델입니다. PPO에는 memory 없는 모델을 쓰세요.");
            actionOutput = HasOutput("deterministic_continuous_actions") ? "deterministic_continuous_actions" : "continuous_actions";
        }
        public override void BeginEpisode(DroneEnv env) { }   // 내부 상태 없음
        public override DroneAction Decide(DroneEnv env, float[] observation)
        {
            using var obs = new Tensor<float>(new TensorShape(1, observation.Length), observation);
            worker.SetInput("obs_0", obs); worker.Schedule();
            return ToAction((worker.PeekOutput(actionOutput) as Tensor<float>).DownloadToArray());
        }
    }

    // 규칙 AI는 DroneEnv만 보면 되므로 BrainFactory가 종류별로 만든다.
    public static class BrainFactory
    {
        public const string ModelFolder = "ComparisonModels/";
        public static IDroneBrain Create(BrainKind kind, string model)
        {
            switch (kind)
            {
                case BrainKind.FSM: return new FsmBrain();
                case BrainKind.BTGOAP: return new BtGoapBrain();
                case BrainKind.LSTM: return new LstmBrain(Load(model));
                default: return new PpoBrain(Load(model));
            }
        }
        static ModelAsset Load(string name)
        {
            var asset = Resources.Load<ModelAsset>(ModelFolder + name);
            if (asset == null) throw new ArgumentException($"Resources/{ModelFolder}{name}.onnx 를 찾을 수 없습니다.");
            return asset;
        }
    }
}
