using System;
using System.IO;
using UnityEngine;

namespace DroneLab.Comparison
{
    // 네 가지 AI에 공통으로 적용하는 모든 수치. 한 곳에서만 정의한다.
    // StreamingAssets/compare_settings.json 이 있으면 그 값으로 덮어쓴다(검증 단계에서 조정, 최종 평가 전 고정).
    [Serializable]
    public sealed class CompareSettings
    {
        // ── 시간 ──
        public float episodeSeconds = 60f;          // 4.1 제한 시간
        public const float PhysicsStep = .02f;      // 4.3 물리 50 Hz
        public const int PhysicsPerDecision = 2;    // 4.3 제어 25 Hz (제어값을 두 물리 단계 동안 적용)

        // ── 시야/센서 (4.2) ──
        public float detectionRange = 32f;
        public float fieldOfView = 100f;            // 카메라(짐벌) 기준 원뿔 시야각
        public float obstacleRange = 20f;

        // ── 기체/이동 (4.3) ──
        public float droneMaxSpeed = 8.5f;
        public float minimumHeight = .9f;           // 아래 바닥(지면/실내 바닥/지붕)까지 최소 고도
        public float minimumPitch = -60f, maximumPitch = 60f;

        // ── 플레이어 ──
        public float playerSpeed = 5f;
        public float playerHealth = 100f;

        // ── 전투 (4.1 사격 규칙) ──
        public float attackRange = 19f;
        public float aimSeconds = .775f;            // 조건 유지 시간 = 사격 간격
        // 100 / 12.5 = 8발 처치(누적 조준 약 6.2초). 검증 사례 난이도 보정(4/6/8/10발)으로 결정:
        //  4발은 27% 사례가 시야 상실 없이 끝나 재탐지가 거의 시험되지 않음 → 수색이 90% 이상 사례에서 일어나는 최소값 8발.
        //  근거: Results/eval/Calibration/hits*/, Training/calibrate_difficulty.ps1
        public float shotDamage = 12.5f;

        // ── 보상 (6.3, PPO 학습 전용) ──
        public float rewardHit = 1f;
        public float rewardKill = 5f;
        public float penaltyTime = .0005f;          // 물리 단계마다
        public float penaltyContact = .0002f;       // 접촉한 물리 단계마다
        public float penaltyHeightLimit = .0003f;   // 최소 고도 제한이 작동한 물리 단계마다
        public float penaltyTimeout = .25f;

        // ── 규칙 기반 AI 공통 조건 (FSM, BT+GOAP 동일) ──
        public float lostAfter = .5f;               // 이 시간 이상 안 보이면 '놓침'
        public float bandMin = 8f, bandMax = 15f;   // 교전 거리 구간(수평)
        public float maxDepression = 45f;           // 내려다보는 각도 한계(카메라 -60 전에 여유)
        public float arriveDistance = 1f;
        public float stuckSeconds = 1f, stuckDistance = .15f, stuckCommand = .3f;
        public float replanSeconds = 1f;            // BT+GOAP 주기 재계획

        // ── 평가 로그 ──
        // 시야 상실 사건: 보이다가 lostAfter 이상 연속으로 안 보인 구간. 재탐지 = 그 뒤 reacquireHold 이상 연속으로 보임.
        public float reacquireHold = .3f;

        public int EpisodePhysicsSteps => Mathf.RoundToInt(episodeSeconds / PhysicsStep);
        public float AimProgressMax => aimSeconds;

        public static CompareSettings Load()
        {
            var s = new CompareSettings();
            try
            {
                string path = Path.Combine(Application.streamingAssetsPath, "compare_settings.json");
                if (File.Exists(path)) JsonUtility.FromJsonOverwrite(File.ReadAllText(path), s);
            }
            catch (Exception e) { Debug.LogWarning("compare_settings.json 무시: " + e.Message); }
            return s;
        }

        public string ToJson() => JsonUtility.ToJson(this, true);
    }
}
