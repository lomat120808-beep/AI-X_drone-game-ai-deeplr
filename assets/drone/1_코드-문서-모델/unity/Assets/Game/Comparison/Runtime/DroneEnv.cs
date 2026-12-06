using System.Collections.Generic;
using UnityEngine;
using DroneSurvival;            // DroneAttackRules (기존 공통 사격 규칙)
using DroneSurvival.Training;   // DroneTrainingMotor, DroneAction, PursuitSensors (기존 공통 모터·센서)

namespace DroneLab.Comparison
{
    public struct StepOutcome { public float reward; public bool done, killed, timeout; }

    // 아레나 하나 = 드론 + 플레이어 + 구조물. 네 AI가 모두 이 클래스의 Step(DroneAction)만으로 행동한다.
    //  관측 46개(6.1), 행동 5개(6.2), 제어 25 Hz / 물리 50 Hz(4.3), 자동 사격(4.1), 보상(6.3), 지표(7.3)
    public sealed class DroneEnv : MonoBehaviour
    {
        public const int ObservationSize = 46, ActionSize = 5;
        public const int DroneLayer = 9, PlayerLayer = 8;
        public float Half = 20f;

        public CompareSettings settings;
        public GameObject containerPrefab, buildingPrefab;
        public readonly ArenaMap Map = new ArenaMap();
        public DroneTrainingMotor Motor { get; private set; }
        public PursuitSensors Sensors { get; private set; }
        // 플레이어 실제 위치는 기록·시각화 전용. AI는 절대 읽지 않는다(PursuitSensors만 사용).
        public ScenarioPlayer PlayerForLoggingOnly { get; private set; }

        public ScenarioCase Case { get; private set; }
        public ScenarioLayout Layout { get; private set; }
        public readonly EpisodeMetrics Metrics = new EpisodeMetrics();
        public int PhysicsSteps { get; private set; }
        public float Time => PhysicsSteps * CompareSettings.PhysicsStep;
        public float RemainingRatio => Mathf.Clamp01(1f - PhysicsSteps / (float)settings.EpisodePhysicsSteps);
        public float AimProgress => Mathf.Clamp01(1f - fireRemaining / settings.aimSeconds);
        public float PlayerHealth => playerHealth;
        public bool Done { get; private set; }
        public bool Stuck { get; private set; }
        public bool LastDecisionContact { get; private set; }
        public DroneAction LastAction { get; private set; }
        public Vector3 Center => transform.position;
        public Vector3 DronePosition => Motor.transform.position;

        // ── 학습 전용 보상 형성(경로 거리 퍼텐셜, 2026-12-05 추가) ──
        //  Φ(s) = -shapingScale × (드론 → 마지막 목격 위치의 비행 경로 길이 m), 플레이어가 안 보이고 기록이 있을 때만. 보이면 0.
        //  결정마다 F = γΦ(s') − Φ(s), 종료 상태 Φ = 0 (Ng et al. 1999, 최적 정책 불변).
        //  정책이 아는 정보(마지막 목격 위치)와 정적 지형만 쓴다. shapingScale = 0(기본, 평가·규칙 AI)이면 아무것도 바뀌지 않는다.
        public float shapingScale = 0f, shapingGamma = .995f;
        public float ShapingTotal { get; private set; }
        float phiPrev; float[] distField; Vector3 fieldGoal; bool fieldValid;

        float Potential()
        {
            if (shapingScale <= 0 || Sensors.Visible || !Sensors.HasMemory) return 0;
            var goal = Sensors.LastPosition;
            if (!fieldValid || (goal - fieldGoal).sqrMagnitude > 1e-4f)
            {
                fieldGoal = goal; fieldValid = Map.flight.DistanceField(goal, ref distField);
            }
            float dist;
            int cell = fieldValid ? Map.flight.NearestFree(DronePosition) : -1;
            if (cell >= 0 && !float.IsInfinity(distField[cell])) dist = distField[cell] + Vector3.Distance(Map.flight.Point(cell), DronePosition);
            else dist = Vector3.Distance(DronePosition, goal) * 1.5f;
            return -shapingScale * Mathf.Min(dist, 80f);
        }

        float playerHealth, fireRemaining;
        readonly Vector3[] stuckPos = new Vector3[64]; readonly float[] stuckCmd = new float[64]; int stuckCount;
        readonly List<ArenaObstacle> poolContainers = new List<ArenaObstacle>(), poolBuildings = new List<ArenaObstacle>();
        Transform obstacleRoot; bool built;

        public void Build(CompareSettings s, GameObject container, GameObject building, bool visuals)
        {
            if (built) return; built = true;
            settings = s; containerPrefab = container; buildingPrefab = building;
            Map.center = Center; Map.half = Half; Map.floor = Center.y;

            // 지면과 경계벽(고도 상한 20 m보다 높게)
            var ground = GameObject.CreatePrimitive(PrimitiveType.Cube); ground.name = "Ground";
            ground.transform.SetParent(transform, false); ground.transform.localPosition = new Vector3(0, -.5f, 0);
            ground.transform.localScale = new Vector3(Half * 2 + 2, 1, Half * 2 + 2);
            if (!visuals) Kill(ground.GetComponent<MeshRenderer>());
            else Paint(ground.GetComponent<Renderer>(), new Color(.55f, .57f, .52f));
            for (int i = 0; i < 4; i++)
            {
                var wall = GameObject.CreatePrimitive(PrimitiveType.Cube); wall.name = "Wall" + i;
                wall.transform.SetParent(transform, false);
                bool x = i < 2; float sgn = i % 2 == 0 ? 1 : -1;
                wall.transform.localPosition = x ? new Vector3(sgn * (Half + .25f), 11, 0) : new Vector3(0, 11, sgn * (Half + .25f));
                wall.transform.localScale = x ? new Vector3(.5f, 22, Half * 2 + 1) : new Vector3(Half * 2 + 1, 22, .5f);
                var r = wall.GetComponent<MeshRenderer>(); if (!visuals) Kill(r); else r.enabled = false;
            }
            obstacleRoot = new GameObject("Obstacles").transform; obstacleRoot.SetParent(transform, false);

            // 드론: 충돌체 없음(모터가 Default 레이어에 대해 구 스윕), 수평 기체 + 짐벌 카메라
            var drone = new GameObject("Drone") { layer = DroneLayer };
            drone.transform.SetParent(transform, false);
            drone.SetActive(false);
            Motor = drone.AddComponent<DroneTrainingMotor>();
            Motor.automaticFixedStep = false; Motor.levelBody = true; Motor.collisionMask = 1;
            Motor.floorHeight = Center.y; Motor.maximumSpeed = s.droneMaxSpeed; Motor.minimumHeight = s.minimumHeight;
            Motor.minimumPitch = s.minimumPitch; Motor.maximumPitch = s.maximumPitch;
            Sensors = drone.AddComponent<PursuitSensors>();
            Sensors.environmentMask = 1; Sensors.detectionRange = s.detectionRange; Sensors.fieldOfView = s.fieldOfView;
            Sensors.obstacleRange = s.obstacleRange; Sensors.aimOffset = new Vector3(0, ScenarioPlayer.EyeHeight, 0);
            drone.SetActive(true);
            if (visuals) Visual(PrimitiveType.Cube, drone.transform, new Vector3(.8f, .2f, .8f), new Color(.9f, .3f, .2f));

            var player = new GameObject("Player") { layer = PlayerLayer };
            player.transform.SetParent(transform, false);
            var cc = player.AddComponent<CharacterController>();
            cc.radius = .3f; cc.height = 1.8f; cc.center = new Vector3(0, .9f, 0); cc.stepOffset = .3f; cc.skinWidth = .02f;
            PlayerForLoggingOnly = player.AddComponent<ScenarioPlayer>();
            if (visuals) { var v = Visual(PrimitiveType.Capsule, player.transform, new Vector3(.6f, .9f, .6f), new Color(.2f, .6f, 1f)); v.transform.localPosition = new Vector3(0, .9f, 0); }
            Sensors.target = player.transform;
        }

        static void Kill(Object o) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }

        static GameObject Visual(PrimitiveType type, Transform parent, Vector3 scale, Color color)
        {
            var g = GameObject.CreatePrimitive(type); DestroyImmediate(g.GetComponent<Collider>());
            g.transform.SetParent(parent, false); g.transform.localScale = scale; g.layer = parent.gameObject.layer;
            Paint(g.GetComponent<Renderer>(), color);
            return g;
        }

        // 런타임 기본 도형의 기본 머티리얼은 빌드에서 셰이더가 빠져 분홍색이 된다.
        // Resources의 URP Lit 머티리얼을 써서 셰이더가 빌드에 포함되게 한다.
        static Material primitiveMaterial;
        public static void Paint(Renderer r, Color color)
        {
            if (primitiveMaterial == null) primitiveMaterial = Resources.Load<Material>("ComparisonPrimitive");
            if (primitiveMaterial != null) r.sharedMaterial = new Material(primitiveMaterial) { color = color };
            else r.material.color = color;
        }

        // ── 구조물 배치(풀 재사용: 비활성화하면 충돌체가 즉시 빠진다) ──
        public void ClearObstacles()
        {
            foreach (var o in Map.obstacles) o.transform.gameObject.SetActive(false);
            Map.obstacles.Clear();
        }

        public ArenaObstacle PlaceObstacle(ObstacleKind kind, Vector3 position, float yaw)
        {
            var pool = kind == ObstacleKind.Container ? poolContainers : poolBuildings;
            ArenaObstacle o = pool.Find(p => !p.transform.gameObject.activeSelf);
            if (o == null)
            {
                var prefab = kind == ObstacleKind.Container ? containerPrefab : buildingPrefab;
                var go = Instantiate(prefab, obstacleRoot);
                foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 0;
                o = new ArenaObstacle { kind = kind, transform = go.transform }; pool.Add(o);
            }
            o.position = position; o.yaw = yaw;
            o.transform.SetPositionAndRotation(position, Quaternion.Euler(0, yaw, 0));
            o.transform.gameObject.SetActive(true);
            Map.obstacles.Add(o);
            return o;
        }

        // ── 에피소드 초기화(4.3/7.1: 관측 기록·조준 진행도·지표 초기화) ──
        public void ResetEpisode(ScenarioCase sc)
        {
            Case = sc;
            Layout = ScenarioGenerator.Generate(this, sc);
            Motor.ResetPose(Layout.droneSpawn, Layout.droneYaw, Layout.dronePitch);
            PlayerForLoggingOnly.Begin(Map, Layout, sc.mode, settings.playerSpeed);
            Physics.SyncTransforms();
            Sensors.ClearMemory(); Sensors.Sample(0);
            playerHealth = settings.playerHealth; fireRemaining = settings.aimSeconds;
            PhysicsSteps = 0; Done = false; Stuck = false; stuckCount = 0; LastDecisionContact = false; LastAction = default;
            Metrics.Reset();
            fieldValid = false; ShapingTotal = 0; phiPrev = Potential();
        }

        // ── 6.1 공통 관측 46개 (기존 deeplr PursuitAgent / D2bDroneAgent와 같은 순서·정규화) ──
        public void WriteObservation(float[] o)
        {
            int i = 0; var s = settings;
            foreach (var direction in PursuitSensors.Directions) o[i++] = Sensors.ObstacleDistance(direction);          // 26
            var yawFrame = Quaternion.Inverse(Quaternion.Euler(0, Motor.Yaw, 0));
            var v = yawFrame * Motor.Velocity / Motor.maximumSpeed; o[i++] = v.x; o[i++] = v.y; o[i++] = v.z;           // 3
            o[i++] = Mathf.Sin(Motor.Yaw * Mathf.Deg2Rad); o[i++] = Mathf.Cos(Motor.Yaw * Mathf.Deg2Rad);               // 2
            o[i++] = Motor.Pitch / 60f;                                                                                  // 1
            o[i++] = (DronePosition.y - Motor.floorHeight) / 20f;                                                        // 1
            o[i++] = LastDecisionContact ? 1 : 0;                                                                        // 1
            o[i++] = Sensors.Visible ? 1 : 0; o[i++] = Sensors.HasMemory ? 1 : 0;                                         // 2
            var rel = Sensors.HasMemory ? Vector3.ClampMagnitude(yawFrame * (Sensors.LastPosition - DronePosition) / 40f, 1) : Vector3.zero;
            o[i++] = rel.x; o[i++] = rel.y; o[i++] = rel.z;                                                              // 3
            var pv = Sensors.HasMemory ? Vector3.ClampMagnitude(yawFrame * Sensors.LastVelocity / s.playerSpeed, 1) : Vector3.zero;
            o[i++] = pv.x; o[i++] = pv.y; o[i++] = pv.z;                                                                 // 3
            o[i++] = Sensors.Age / 20f;                                                                                  // 1
            o[i++] = Sensors.VelocityValid ? 1 : 0;                                                                      // 1
            o[i++] = AimProgress;                                                                                        // 1
            o[i++] = RemainingRatio;                                                                                     // 1
        }

        // ── 한 번의 결정(25 Hz) = 물리 2단계(50 Hz) ──
        public StepOutcome Step(DroneAction action)
        {
            var outcome = new StepOutcome();
            if (Done) { outcome.done = true; return outcome; }
            action = action.Validated();
            LastAction = action;
            Motor.ApplyAction(action);
            bool contact = false;
            for (int k = 0; k < CompareSettings.PhysicsPerDecision && !Done; k++) contact |= PhysicsTick(ref outcome);
            LastDecisionContact = contact;
            Metrics.decisions++;
            TrackStuck(action);
            if (shapingScale > 0)
            {
                float phi = Done ? 0f : Potential();
                float f = (Done ? 0f : shapingGamma * phi) - phiPrev;
                outcome.reward += f; ShapingTotal += f; phiPrev = phi;
            }
            outcome.done = Done;
            if (Done) { Metrics.episodeTime = Time; Metrics.flees = PlayerForLoggingOnly.Flees; }
            return outcome;
        }

        bool PhysicsTick(ref StepOutcome o)
        {
            var s = settings; const float dt = CompareSettings.PhysicsStep;
            Vector3 before = DronePosition;
            Motor.StepManual();
            Physics.SyncTransforms();
            PlayerForLoggingOnly.Step(dt, Sensors.Visible, DronePosition);
            Physics.SyncTransforms();
            Sensors.Sample(dt);
            PhysicsSteps++;

            // 4.1 자동 사격: 시야+사거리+가림 없음(Visible에 포함)을 aimSeconds 유지하면 발사, 끊기면 초기화
            bool eligible = Sensors.Visible && DroneAttackRules.WithinRange(DronePosition, Sensors.LastPosition, s.attackRange);
            if (DroneAttackRules.Tick(ref fireRemaining, eligible, dt, s.aimSeconds))
            {
                playerHealth -= s.shotDamage; Metrics.hits++; o.reward += s.rewardHit;
                if (playerHealth <= 0)
                {
                    o.reward += s.rewardKill; o.killed = true; Done = true;
                    Metrics.success = true; Metrics.killTime = Time;
                }
            }
            // 6.3 감점
            o.reward -= s.penaltyTime;
            if (Motor.Contact) o.reward -= s.penaltyContact;
            if (Motor.HeightLimited) o.reward -= s.penaltyHeightLimit;
            Metrics.Tick(Time, Sensors.Visible, Motor.Contact, Motor.HeightLimited, Vector3.Distance(before, DronePosition), DronePosition.y - Motor.floorHeight, s.lostAfter, s.reacquireHold);
            if (!Done && PhysicsSteps >= s.EpisodePhysicsSteps)
            { Done = true; o.timeout = true; Metrics.timeout = true; o.reward -= s.penaltyTimeout; }
            return Motor.Contact || Motor.HeightLimited;
        }

        // 공통 끼임 판정(평가 지표이자 규칙 AI의 Stuck 조건)
        void TrackStuck(DroneAction a)
        {
            int window = Mathf.Max(2, Mathf.RoundToInt(settings.stuckSeconds / (CompareSettings.PhysicsStep * CompareSettings.PhysicsPerDecision)));
            window = Mathf.Min(window, stuckPos.Length - 1);
            int idx = stuckCount % stuckPos.Length;
            stuckPos[idx] = DronePosition;
            stuckCmd[idx] = Mathf.Clamp01(new Vector3(a.forward, a.strafe, a.vertical).magnitude);
            stuckCount++;
            bool now = false;
            if (stuckCount > window)
            {
                float cmd = 0; for (int k = 0; k < window; k++) cmd += stuckCmd[(stuckCount - 1 - k) % stuckPos.Length];
                cmd /= window;
                Vector3 old = stuckPos[(stuckCount - 1 - window) % stuckPos.Length];
                now = cmd > settings.stuckCommand && Vector3.Distance(old, DronePosition) < settings.stuckDistance;
            }
            if (now && !Stuck) Metrics.stuckEvents++;
            if (now) Metrics.stuckDecisions++;
            Stuck = now;
        }
    }
}
