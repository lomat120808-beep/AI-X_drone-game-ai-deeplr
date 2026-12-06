using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using UnityEngine;
using UnityEngine.InputSystem;
using DroneSurvival.Training;

namespace DroneLab.Comparison
{
    public enum RunMode { Train, Evaluate, Demo }

    // 비교 실험 진입점.
    //  Train    : 아레나 N개 + ML-Agents 에이전트. PPO+LSTM과 PPO(MLP)가 같은 빌드·같은 mlagents-learn 설정으로 학습.
    //  Evaluate : 같은 평가 사례 집합(시나리오 4 × 행동 2 × 100)을 한 AI로 실행하고 사례별 CSV 기록.
    //  Demo     : 한 아레나를 화면에 띄워 행동 확인(리플레이 분석용). 1~4 AI 전환, N 다음 사례, R 다시, C 카메라.
    // 명령줄: -compareMode train|eval|demo -brain FSM|BTGOAP|LSTM|PPO -model <onnx이름> -trainSeed <n>
    //         -split Test|Validation -cases 100 -arenas 8 -out <csv> -trajCases <n> -scenarios A,B -modes Fixed,Reactive
    public sealed class ComparisonManager : MonoBehaviour
    {
        [Header("공통")]
        public RunMode mode = RunMode.Demo;
        public GameObject containerPrefab, buildingPrefab;
        public int arenaCount = 8;
        public float arenaSpacing = 120f;

        [Header("평가")]
        public BrainKind evalBrain = BrainKind.FSM;
        public string evalModel = "";
        public string trainSeedLabel = "-";
        public CaseSplit evalSplit = CaseSplit.Test;
        public int casesPerCombo = 100;
        public string outputPath = "";
        public int trajectoryCases = 0;        // 조합별 앞쪽 n개 사례는 결정 단위 궤적도 기록
        public bool quitWhenDone = false;

        [Header("데모")]
        public BrainKind demoBrain = BrainKind.FSM;
        public string lstmModel = "";
        [UnityEngine.Serialization.FormerlySerializedAs("tcnModel")] public string ppoModel = "";
        public CaseSplit demoSplit = CaseSplit.Validation;
        public ScenarioType demoScenario = ScenarioType.ContainerHide;
        public PlayerMode demoMode = PlayerMode.Fixed;
        public int demoIndex = 0;
        [Range(.1f, 8f)] public float demoSpeed = 1f;

        CompareSettings settings;
        readonly List<DroneEnv> envs = new List<DroneEnv>();
        readonly List<DronePursuitAgent> agents = new List<DronePursuitAgent>();
        readonly float[] obs = new float[DroneEnv.ObservationSize];

        void Awake()
        {
            ParseCommandLine();
            settings = CompareSettings.Load();
            Physics.simulationMode = SimulationMode.Script;   // 강체 없음. 이동은 모터·캐릭터 컨트롤러 + 물리 질의로만 처리
            bool visuals = mode == RunMode.Demo && !Application.isBatchMode;
            int count = mode == RunMode.Demo ? 1 : Mathf.Max(1, arenaCount);
            for (int i = 0; i < count; i++)
            {
                var root = new GameObject($"Arena{i:00}");
                root.transform.position = new Vector3(i * arenaSpacing, 0, 0);
                var env = root.AddComponent<DroneEnv>();
                env.Build(settings, containerPrefab, buildingPrefab, visuals);
                envs.Add(env);
            }
            if (mode == RunMode.Train) SetupTraining();
            else if (mode == RunMode.Evaluate) SetupEvaluation();
            else SetupDemo();
        }

        void ParseCommandLine()
        {
            var a = Environment.GetCommandLineArgs();
            string Arg(string key) { for (int i = 0; i < a.Length - 1; i++) if (string.Equals(a[i], key, StringComparison.OrdinalIgnoreCase)) return a[i + 1]; return null; }
            string v;
            if ((v = Arg("-compareMode")) != null) mode = v.ToLowerInvariant() switch { "train" => RunMode.Train, "eval" => RunMode.Evaluate, _ => RunMode.Demo };
            if ((v = Arg("-brain")) != null) evalBrain = (BrainKind)Enum.Parse(typeof(BrainKind), v, true);
            if ((v = Arg("-model")) != null) evalModel = v;
            if ((v = Arg("-trainSeed")) != null) trainSeedLabel = v;
            if ((v = Arg("-split")) != null) evalSplit = (CaseSplit)Enum.Parse(typeof(CaseSplit), v, true);
            if ((v = Arg("-cases")) != null) casesPerCombo = int.Parse(v);
            if ((v = Arg("-arenas")) != null) arenaCount = int.Parse(v);
            if ((v = Arg("-out")) != null) outputPath = v;
            if ((v = Arg("-trajCases")) != null) trajectoryCases = int.Parse(v);
            if ((v = Arg("-scenarios")) != null) scenarioFilter = v.Split(',');
            if ((v = Arg("-modes")) != null) modeFilter = v.Split(',');
            if (mode == RunMode.Evaluate && Application.isBatchMode) quitWhenDone = true;
        }
        string[] scenarioFilter, modeFilter;

        // ───────────────────────── 학습 ─────────────────────────
        readonly Dictionary<int, System.Random> samplers = new Dictionary<int, System.Random>();
        int samplerSeed = int.MinValue;

        void SetupTraining()
        {
            Academy.Instance.AutomaticSteppingEnabled = false;
            Time.fixedDeltaTime = CompareSettings.PhysicsStep * CompareSettings.PhysicsPerDecision;   // FixedUpdate 1회 = 결정 1회
            for (int i = 0; i < envs.Count; i++)
            {
                var go = new GameObject("Agent"); go.SetActive(false); go.transform.SetParent(envs[i].transform, false);
                var bp = go.AddComponent<BehaviorParameters>();
                bp.BehaviorName = DronePursuitAgent.BehaviorName;
                bp.BrainParameters.VectorObservationSize = DroneEnv.ObservationSize;
                bp.BrainParameters.NumStackedVectorObservations = 1;
                bp.BrainParameters.ActionSpec = ActionSpec.MakeContinuous(DroneEnv.ActionSize);
                bp.BehaviorType = BehaviorType.Default; bp.UseChildSensors = false;
                var agent = go.AddComponent<DronePursuitAgent>();
                agent.env = envs[i]; agent.manager = this; agent.arenaIndex = i;
                envs[i].ResetEpisode(new ScenarioCase(CaseSplit.Stage0, ScenarioType.ContainerHide, PlayerMode.Fixed, 0));
                go.SetActive(true);
                agents.Add(agent);
            }
        }

        // 6.4/6.5 학습 시나리오 샘플링(두 PPO에 동일). 환경 파라미터:
        //  stage 0 = 단일 컨테이너·고정 배치·숨은 뒤 정지, 1 = 단일 컨테이너·무작위 배치, 2 = 학습용 4 시나리오 × 2 행동
        //  sampling_seed = 학습 시드(두 학습기에 같은 값을 넣는다)
        public ScenarioCase NextTrainingCase(int arena)
        {
            var p = Academy.Instance.EnvironmentParameters;
            int stage = Mathf.RoundToInt(p.GetWithDefault("stage", 2f));
            int seed = Mathf.RoundToInt(p.GetWithDefault("sampling_seed", 0f));
            if (seed != samplerSeed) { samplers.Clear(); samplerSeed = seed; }
            if (!samplers.TryGetValue(arena, out var rng)) samplers[arena] = rng = new System.Random(seed * 7919 + arena * 104729 + 17);
            // 2026-12-05 추가(실내 진입 실패 대응). 파라미터가 없으면 0 → 이전 학습과 똑같다.
            //  shaping_scale   : 경로 거리 퍼텐셜 보상 계수(DroneEnv.Potential)
            //  interior_weight : stage 2에서 '건물 내부 · 고정'을 추가로 뽑을 확률
            //  stage 3         : 실내 단계 = 학습용 건물 내부 · 고정만
            envs[arena].shapingScale = p.GetWithDefault("shaping_scale", 0f);
            float interiorWeight = p.GetWithDefault("interior_weight", 0f);
            if (stage <= 0) return new ScenarioCase(CaseSplit.Stage0, ScenarioType.ContainerHide, PlayerMode.Fixed, 0);
            if (stage == 1) return new ScenarioCase(CaseSplit.Stage1, ScenarioType.ContainerHide, PlayerMode.Fixed, rng.Next(1_000_000));
            if (stage == 3) return new ScenarioCase(CaseSplit.Train, ScenarioType.BuildingInterior, PlayerMode.Fixed, rng.Next(1_000_000));
            if (interiorWeight > 0 && rng.NextDouble() < interiorWeight)
                return new ScenarioCase(CaseSplit.Train, ScenarioType.BuildingInterior, PlayerMode.Fixed, rng.Next(1_000_000));
            // 학습용 4 시나리오만(Relocation은 평가 전용). 이 줄을 바꾸면 기존 학습과 분포가 달라진다
            return new ScenarioCase(CaseSplit.Train, (ScenarioType)rng.Next(4), (PlayerMode)rng.Next(2), rng.Next(1_000_000));
        }

        void FixedUpdate()
        {
            if (mode != RunMode.Train) return;
            foreach (var agent in agents) agent.RequestDecision();
            Academy.Instance.EnvironmentStep();
            for (int i = 0; i < agents.Count; i++)
            {
                var agent = agents[i];
                var action = agent.HasPending ? agent.TakePending() : default;
                var outcome = envs[i].Step(action);
                agent.AddReward(outcome.reward);
                if (outcome.done)
                {
                    // 학습 곡선에 처치율을 남긴다(학습에는 영향 없음)
                    var env = envs[i]; var stats = Academy.Instance.StatsRecorder;
                    stats.Add("Pursuit/Kill", env.Metrics.success ? 1f : 0f);
                    stats.Add("Pursuit/Kill_" + env.Case.type + "_" + env.Case.mode, env.Metrics.success ? 1f : 0f);
                    if (env.shapingScale > 0) stats.Add("Pursuit/ShapingReturn", env.ShapingTotal);
                    // 보상 형성을 뺀 원래 과제 보상(README 6.3). 기존 학습의 Cumulative Reward와 비교할 때 이 값을 쓴다.
                    stats.Add("Pursuit/TaskReturn", agent.GetCumulativeReward() - env.ShapingTotal);
                    agent.EndEpisode();
                }
            }
        }

        // ───────────────────────── 평가 ─────────────────────────
        sealed class Slot { public DroneEnv env; public IDroneBrain brain; public int caseIndex = -1; }
        readonly List<Slot> slots = new List<Slot>();
        readonly List<ScenarioCase> cases = new List<ScenarioCase>();
        int nextCase, finished; StreamWriter csv, traj; string modelLabel; float startTime;
        public int Finished => finished; public int Total => cases.Count;

        static string ProjectRelative(string p) => Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(Application.dataPath, "..", p));

        void SetupEvaluation()
        {
            foreach (ScenarioType t in Enum.GetValues(typeof(ScenarioType)))
            {
                if (scenarioFilter != null && Array.IndexOf(scenarioFilter, t.ToString()) < 0) continue;
                foreach (PlayerMode m in Enum.GetValues(typeof(PlayerMode)))
                {
                    if (modeFilter != null && Array.IndexOf(modeFilter, m.ToString()) < 0) continue;
                    for (int i = 0; i < casesPerCombo; i++) cases.Add(new ScenarioCase(evalSplit, t, m, i));
                }
            }
            modelLabel = evalBrain == BrainKind.FSM || evalBrain == BrainKind.BTGOAP ? "rule" : evalModel;
            foreach (var env in envs) slots.Add(new Slot { env = env, brain = BrainFactory.Create(evalBrain, evalModel) });
            if (string.IsNullOrEmpty(outputPath)) outputPath = $"Results/eval/{evalSplit}_{evalBrain}_{(modelLabel == "rule" ? "rule" : modelLabel)}.csv";
            string path = ProjectRelative(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            bool fresh = !File.Exists(path);
            csv = new StreamWriter(path, true, new UTF8Encoding(false));
            if (fresh) csv.WriteLine(EpisodeMetrics.Header);
            File.WriteAllText(Path.ChangeExtension(path, ".settings.json"), settings.ToJson());
            if (trajectoryCases > 0)
            {
                string tp = Path.ChangeExtension(path, ".traj.csv"); bool tf = !File.Exists(tp);
                traj = new StreamWriter(tp, true, new UTF8Encoding(false));
                if (tf) traj.WriteLine("agent,model,train_seed,scenario,mode,case_index,t,drone_x,drone_y,drone_z,yaw,pitch,player_x,player_y,player_z,visible,has_memory,age,aim,contact,stuck,a_fwd,a_strafe,a_vert,a_yaw,a_pitch,state");
            }
            startTime = Time.realtimeSinceStartup;
            Debug.Log($"[Compare] 평가 시작 {evalBrain} model={modelLabel} split={evalSplit} cases={cases.Count} → {path}");
        }

        void Update()
        {
            if (mode == RunMode.Evaluate) EvaluateTick();
            else if (mode == RunMode.Demo) DemoTick();
        }

        void EvaluateTick()
        {
            if (csv == null) return;
            float budget = Time.realtimeSinceStartup + .05f;
            while (Time.realtimeSinceStartup < budget)
            {
                bool any = false;
                foreach (var s in slots)
                {
                    if (s.caseIndex < 0)
                    {
                        if (nextCase >= cases.Count) continue;
                        s.caseIndex = nextCase++;
                        s.env.ResetEpisode(cases[s.caseIndex]); s.brain.BeginEpisode(s.env);
                    }
                    any = true;
                    s.env.WriteObservation(obs);
                    var action = s.brain.Decide(s.env, obs);
                    var c = cases[s.caseIndex];
                    if (traj != null && c.index < trajectoryCases) WriteTrajectory(s, action);
                    if (s.env.Step(action).done)
                    {
                        csv.WriteLine(s.env.Metrics.Row(s.brain.Name, modelLabel, trainSeedLabel, c, s.env.Layout.attempts));
                        s.caseIndex = -1; finished++;
                        if (finished % 50 == 0) { csv.Flush(); Debug.Log($"[Compare] {finished}/{cases.Count}  ({Time.realtimeSinceStartup - startTime:F0}s)"); }
                    }
                }
                if (!any) { FinishEvaluation(); return; }
            }
        }

        void WriteTrajectory(Slot s, DroneAction a)
        {
            var e = s.env; var p = e.PlayerForLoggingOnly.transform.position; var d = e.DronePosition; var ci = CultureInfo.InvariantCulture;
            string F(float v) => v.ToString("0.###", ci);
            var c = e.Case;
            traj.WriteLine(string.Join(",", s.brain.Name, modelLabel, trainSeedLabel, c.type, c.mode, c.index, F(e.Time), F(d.x - e.Center.x), F(d.y), F(d.z - e.Center.z), F(e.Motor.Yaw), F(e.Motor.Pitch),
                F(p.x - e.Center.x), F(p.y), F(p.z - e.Center.z), e.Sensors.Visible ? 1 : 0, e.Sensors.HasMemory ? 1 : 0, F(e.Sensors.Age), F(e.AimProgress), e.LastDecisionContact ? 1 : 0, e.Stuck ? 1 : 0,
                F(a.forward), F(a.strafe), F(a.vertical), F(a.yaw), F(a.pitch), "\"" + s.brain.DebugText.Replace("\"", "'") + "\""));
        }

        void FinishEvaluation()
        {
            csv.Flush(); csv.Dispose(); csv = null; traj?.Dispose(); traj = null;
            foreach (var s in slots) (s.brain as IDisposable)?.Dispose();
            Debug.Log($"[Compare] 평가 완료 {finished}개 ({Time.realtimeSinceStartup - startTime:F0}s) → {ProjectRelative(outputPath)}");
            if (quitWhenDone)
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false;
#else
                Application.Quit();
#endif
            }
        }

        void OnDestroy() { csv?.Dispose(); traj?.Dispose(); foreach (var s in slots) (s.brain as IDisposable)?.Dispose(); (demo as IDisposable)?.Dispose(); }

        // ───────────────────────── 데모 ─────────────────────────
        IDroneBrain demo; string demoError = ""; float demoAccumulator; int camMode; Transform marker; Camera cam;
        bool demoFinished; string lastResult = "";

        void SetupDemo()
        {
            cam = Camera.main;
            marker = GameObject.CreatePrimitive(PrimitiveType.Sphere).transform; Destroy(marker.GetComponent<Collider>());
            marker.localScale = Vector3.one * .35f; DroneEnv.Paint(marker.GetComponent<Renderer>(), Color.magenta);
            StartDemo();
        }

        void StartDemo()
        {
            (demo as IDisposable)?.Dispose(); demoError = "";
            try { demo = BrainFactory.Create(demoBrain, demoBrain == BrainKind.LSTM ? lstmModel : ppoModel); }
            catch (Exception e) { demo = null; demoError = e.Message; return; }
            envs[0].ResetEpisode(new ScenarioCase(demoSplit, demoScenario, demoMode, demoIndex));
            demo.BeginEpisode(envs[0]); demoFinished = false; demoAccumulator = 0;
        }

        void DemoTick()
        {
            var k = Keyboard.current;
            if (k != null)
            {
                if (k.digit1Key.wasPressedThisFrame) { demoBrain = BrainKind.FSM; StartDemo(); }
                if (k.digit2Key.wasPressedThisFrame) { demoBrain = BrainKind.BTGOAP; StartDemo(); }
                if (k.digit3Key.wasPressedThisFrame) { demoBrain = BrainKind.LSTM; StartDemo(); }
                if (k.digit4Key.wasPressedThisFrame) { demoBrain = BrainKind.PPO; StartDemo(); }
                if (k.nKey.wasPressedThisFrame) { demoIndex++; StartDemo(); }
                if (k.rKey.wasPressedThisFrame) StartDemo();
                if (k.mKey.wasPressedThisFrame) { demoMode = demoMode == PlayerMode.Fixed ? PlayerMode.Reactive : PlayerMode.Fixed; StartDemo(); }
                if (k.tKey.wasPressedThisFrame) { demoScenario = (ScenarioType)(((int)demoScenario + 1) % Enum.GetValues(typeof(ScenarioType)).Length); StartDemo(); }
                if (k.cKey.wasPressedThisFrame) camMode = (camMode + 1) % 3;
            }
            var env = envs[0];
            if (demo != null && !demoFinished)
            {
                demoAccumulator += Time.deltaTime * demoSpeed / (CompareSettings.PhysicsStep * CompareSettings.PhysicsPerDecision);
                int n = Mathf.Min(50, (int)demoAccumulator); demoAccumulator -= n;
                for (int i = 0; i < n && !demoFinished; i++)
                {
                    env.WriteObservation(obs);
                    if (env.Step(demo.Decide(env, obs)).done)
                    {
                        demoFinished = true; var m = env.Metrics;
                        lastResult = m.success ? $"처치 성공 {m.killTime:F1}s" : "시간 초과";
                    }
                }
            }
            if (env.Sensors != null) { marker.gameObject.SetActive(env.Sensors.HasMemory); marker.position = env.Sensors.LastPosition; }
            UpdateCamera(env);
        }

        void UpdateCamera(DroneEnv env)
        {
            if (cam == null) return;
            var d = env.DronePosition;
            if (camMode == 0) { cam.transform.position = env.Center + new Vector3(0, 42, -14); cam.transform.LookAt(env.Center); }
            else if (camMode == 1)
            {
                var back = Quaternion.Euler(0, env.Motor.Yaw, 0) * new Vector3(0, 2.5f, -6f);
                cam.transform.position = Vector3.Lerp(cam.transform.position, d + back, .2f); cam.transform.LookAt(d + Vector3.up * .5f);
            }
            else { cam.transform.SetPositionAndRotation(d, env.Motor.ViewRotation); cam.fieldOfView = settings.fieldOfView * .75f; }
            if (camMode != 2) cam.fieldOfView = 60;
        }

        void OnGUI()
        {
            if (mode == RunMode.Evaluate)
            {
                GUI.Box(new Rect(10, 10, 420, 26), $"평가 {evalBrain} {modelLabel}  {finished}/{cases.Count}");
                return;
            }
            if (mode != RunMode.Demo || envs.Count == 0) return;
            var env = envs[0]; var m = env.Metrics;
            var sb = new StringBuilder();
            sb.AppendLine($"[{demoBrain}] {env.Case}   t={env.Time:F1}s   플레이어 HP {env.PlayerHealth:F0}   {lastResult}");
            sb.AppendLine(demo != null ? demo.DebugText : "오류: " + demoError);
            sb.AppendLine($"보임 {env.Sensors.Visible}  기록 {env.Sensors.HasMemory}  경과 {env.Sensors.Age:F1}s  조준 {env.AimProgress:P0}  접촉 {env.LastDecisionContact}  끼임 {env.Stuck}");
            sb.AppendLine($"플레이어: {env.PlayerForLoggingOnly.Status}   명중 {m.hits}  시야상실 {m.lossEvents}  재탐지 {m.reacquired}");
            sb.Append("1 FSM  2 BT+GOAP  3 PPO+LSTM  4 PPO | N 다음 사례  R 다시  M 고정/반응형  T 시나리오  C 카메라");
            GUI.Box(new Rect(10, 10, 760, 100), "");
            GUI.Label(new Rect(18, 14, 750, 96), sb.ToString());
        }
    }
}
