using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using DroneSurvival.Training;

namespace DroneLab.Comparison.Editor
{
    public static class ComparisonTools
    {
        public const string ScenePath = "Assets/Game/Comparison/Scenes/Comparison.unity";
        public const string ContainerPrefab = "Assets/Game/UrbanDistrict/Prefabs/C01.prefab";
        public const string BuildingPrefab = "Assets/Game/UrbanDistrict/Prefabs/B01.prefab";
        public const string BuildPath = "Builds/Comparison/DroneCompare.exe";

        [MenuItem("DeepLearningLab/Comparison/Create Scene")]
        public static void CreateScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>(); cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(.55f, .65f, .75f);
            camGo.transform.SetPositionAndRotation(new Vector3(0, 42, -14), Quaternion.Euler(72, 0, 0));
            var light = new GameObject("Sun").AddComponent<Light>(); light.type = LightType.Directional; light.transform.rotation = Quaternion.Euler(50, -30, 0);
            var manager = new GameObject("Comparison").AddComponent<ComparisonManager>();
            manager.containerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ContainerPrefab);
            manager.buildingPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(BuildingPrefab);
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            Directory.CreateDirectory("Assets/Game/Comparison/Resources/ComparisonModels");
            AssetDatabase.Refresh();
            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log("COMPARE_SCENE_CREATED " + ScenePath);
        }

        [MenuItem("DeepLearningLab/Comparison/Open Scene")]
        public static void OpenScene() { if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) EditorSceneManager.OpenScene(ScenePath); }

        // 학습·평가 공용 빌드(같은 실행 파일을 -compareMode train|eval 로 사용)
        [MenuItem("DeepLearningLab/Comparison/Build Windows")]
        public static void Build()
        {
            if (!File.Exists(ScenePath)) CreateScene();
            PlayerSettings.runInBackground = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1280; PlayerSettings.defaultScreenHeight = 720;
            Directory.CreateDirectory(Path.GetDirectoryName(BuildPath));
            var report = BuildPipeline.BuildPlayer(new[] { ScenePath }, BuildPath, BuildTarget.StandaloneWindows64, BuildOptions.None);
            if (report.summary.result != BuildResult.Succeeded) throw new Exception("Comparison build failed");
            Debug.Log("COMPARE_BUILD_PASS " + BuildPath);
        }

        // ── 자동 검증(에디터 모드에서 물리 질의로 실행) ──
        [MenuItem("DeepLearningLab/Comparison/Validate")]
        public static void ValidateMenu() { var r = Validate(20, 6); EditorUtility.DisplayDialog("Comparison validation", r.Length > 1500 ? r.Substring(0, 1500) + "\n…" : r, "OK"); }

        public static void ValidateBatch()
        {
            try { Validate(20, 6); EditorApplication.Exit(0); }
            catch (Exception e) { Debug.LogError(e); EditorApplication.Exit(1); }
        }

        public static string Validate(int layoutsPerCombo, int episodesPerBrain)
        {
            var report = new StringBuilder(); int fail = 0;
            void Check(bool ok, string what) { if (!ok) { fail++; report.AppendLine("FAIL " + what); } }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var settings = new CompareSettings();
            var root = new GameObject("ValidationArena");
            var env = root.AddComponent<DroneEnv>();
            env.Build(settings, AssetDatabase.LoadAssetAtPath<GameObject>(ContainerPrefab), AssetDatabase.LoadAssetAtPath<GameObject>(BuildingPrefab), true);
            var obs = new float[DroneEnv.ObservationSize];
            var watch = System.Diagnostics.Stopwatch.StartNew();

            // 1) 배치 생성: 시작 조건(7.1), 문 통과(드론 기체), 학습/검증/평가 분리
            var seeds = new Dictionary<CaseSplit, HashSet<int>>();
            int doorChecks = 0, doorOk = 0;
            foreach (var split in new[] { CaseSplit.Train, CaseSplit.Validation, CaseSplit.Test, CaseSplit.Stage0, CaseSplit.Stage1 })
            {
                seeds[split] = new HashSet<int>();
                foreach (ScenarioType t in Enum.GetValues(typeof(ScenarioType)))
                {
                    int n = split == CaseSplit.Stage0 ? 1 : layoutsPerCombo;
                    int attempts = 0;
                    for (int i = 0; i < n; i++)
                    {
                        var sc = new ScenarioCase(split, t, PlayerMode.Fixed, i); seeds[split].Add(sc.Seed);
                        try
                        {
                            env.ResetEpisode(sc); attempts += env.Layout.attempts;
                            var L = env.Layout;
                            float dist = Vector3.Distance(L.droneSpawn, L.playerSpawn + Vector3.up * ScenarioPlayer.EyeHeight);
                            Check(env.Sensors.Visible, $"{sc}: 시작 시 플레이어가 보이지 않음");
                            Check(dist > settings.attackRange && dist < settings.detectionRange, $"{sc}: 시작 거리 {dist:F1}");
                            env.WriteObservation(obs);
                            Check(obs.All(v => !float.IsNaN(v) && !float.IsInfinity(v) && Mathf.Abs(v) <= 1.0001f), $"{sc}: 관측값 범위");
                            foreach (var o in env.Map.obstacles.Where(o => o.kind == ObstacleKind.Building))
                            {
                                doorChecks++;
                                if (FlightGrid.Clear(o.DoorOutside(), o.DoorInside(), 1, DroneTrainingMotor.Clearance) && FlightGrid.Clear(o.DoorInside(), o.InteriorCenter(), 1, DroneTrainingMotor.Clearance)) doorOk++;
                            }
                        }
                        catch (Exception e) { Check(false, $"{sc}: {e.Message}"); }
                    }
                    report.AppendLine($"layout {split,-10} {t,-17} n={n} 평균 시도 {attempts / (float)n:F1}");
                }
            }
            Check(!seeds[CaseSplit.Train].Overlaps(seeds[CaseSplit.Test]) && !seeds[CaseSplit.Validation].Overlaps(seeds[CaseSplit.Test]), "split 시드 겹침");
            report.AppendLine($"문 통과(드론 반경 {DroneTrainingMotor.Clearance}) {doorOk}/{doorChecks}");
            Check(doorChecks == 0 || doorOk == doorChecks, "일부 건물 문을 드론이 통과하지 못함");

            // 2) 결정성: 같은 사례 + 같은 AI → 같은 결과
            string RunOnce(BrainKind kind, ScenarioCase sc, out EpisodeMetrics metrics)
            {
                var brain = BrainFactory.Create(kind, null);
                env.ResetEpisode(sc); brain.BeginEpisode(env);
                int guard = 0;
                while (guard++ < 2000) { env.WriteObservation(obs); if (env.Step(brain.Decide(env, obs)).done) break; }
                metrics = env.Metrics;
                return metrics.Row(brain.Name, "rule", "-", sc, env.Layout.attempts);
            }
            var probe = new ScenarioCase(CaseSplit.Validation, ScenarioType.ContainerHide, PlayerMode.Reactive, 3);
            string a1 = RunOnce(BrainKind.FSM, probe, out _), a2 = RunOnce(BrainKind.FSM, probe, out _);
            Check(a1 == a2, "같은 사례 재실행 결과가 다름(비결정적)");

            // 3) 규칙 AI 스모크 테스트(검증 split)
            foreach (var kind in new[] { BrainKind.FSM, BrainKind.BTGOAP })
                foreach (ScenarioType t in Enum.GetValues(typeof(ScenarioType)))
                    foreach (PlayerMode m in Enum.GetValues(typeof(PlayerMode)))
                    {
                        int ok = 0; float time = 0; int loss = 0, reacq = 0, stuck = 0;
                        for (int i = 0; i < episodesPerBrain; i++)
                        {
                            try
                            {
                                RunOnce(kind, new ScenarioCase(CaseSplit.Validation, t, m, i), out var mt);
                                if (mt.success) { ok++; time += mt.killTime; }
                                loss += mt.lossEvents; reacq += mt.reacquired; stuck += mt.stuckEvents;
                            }
                            catch (Exception e) { Check(false, $"{kind} {t} {m} {i}: {e}"); }
                        }
                        report.AppendLine($"smoke {kind,-6} {t,-17} {m,-8} 처치 {ok}/{episodesPerBrain}  평균 {(ok > 0 ? time / ok : 0):F1}s  상실 {loss} 재탐지 {reacq} 끼임 {stuck}");
                    }

            report.Insert(0, (fail == 0 ? "COMPARE_VALIDATION_PASS" : $"COMPARE_VALIDATION_FAIL ({fail})") + $"  {watch.Elapsed.TotalSeconds:F0}s\n");
            Directory.CreateDirectory("Validation/Comparison");
            File.WriteAllText("Validation/Comparison/report.txt", report.ToString(), new UTF8Encoding(false));
            Debug.Log(report.ToString());
            UnityEngine.Object.DestroyImmediate(root);
            if (fail > 0) throw new Exception($"Comparison validation failed: {fail} (Validation/Comparison/report.txt)");
            return report.ToString();
        }

        // 삭제한 기존 FSM 컴포넌트가 남긴 빈 스크립트 참조를 Week3 씬에서 제거
        public static void CleanLegacyScenesBatch()
        {
            const string week3 = "Assets/Game/Scenes/Week3_ContainerArena.unity";
            var scene = EditorSceneManager.OpenScene(week3);
            int removed = 0;
            foreach (var r in scene.GetRootGameObjects())
                foreach (var t in r.GetComponentsInChildren<Transform>(true))
                    removed += GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"COMPARE_CLEAN_WEEK3 removed={removed}");
        }

        // 한 번에: 정리 → 씬 생성 → 검증 (명령줄 -executeMethod DroneLab.Comparison.Editor.ComparisonTools.SetupBatch)
        public static void SetupBatch()
        {
            try { CleanLegacyScenesBatch(); CreateScene(); Validate(20, 6); EditorApplication.Exit(0); }
            catch (Exception e) { Debug.LogError(e); EditorApplication.Exit(1); }
        }

        public static void BuildBatch()
        {
            try { Build(); EditorApplication.Exit(0); }
            catch (Exception e) { Debug.LogError(e); EditorApplication.Exit(1); }
        }
    }
}
