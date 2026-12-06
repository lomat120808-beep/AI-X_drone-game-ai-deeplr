using DroneSurvival.Training;

namespace DroneLab.Comparison
{
    // PPO = 순환 메모리 없는 PPO(MLP). PPO+LSTM과 학습기·설정이 같고 memory 블록만 없다(메모리 효과 분리용).
    public enum BrainKind { FSM, BTGOAP, LSTM, PPO }

    // 네 AI의 공통 인터페이스. 입력은 같은 환경(관측 46개 + 규칙 AI는 정적 맵), 출력은 같은 5개 연속 제어값.
    public interface IDroneBrain
    {
        string Name { get; }
        void BeginEpisode(DroneEnv env);                   // 4.3: 모델 내부 상태·관측 이력·규칙 메모리 초기화
        DroneAction Decide(DroneEnv env, float[] observation);
        string DebugText { get; }
    }
}
