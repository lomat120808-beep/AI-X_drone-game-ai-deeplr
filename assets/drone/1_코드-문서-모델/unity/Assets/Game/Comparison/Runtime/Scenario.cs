using System;
using System.Collections.Generic;
using UnityEngine;

namespace DroneLab.Comparison
{
    // 2.4 평가 시나리오
    // Relocation(원거리 재은신)은 평가 전용: 학습 샘플링(ComparisonManager.NextTrainingCase)은 앞의 4개만 쓴다.
    //  근거: Training/BTGOAP_REVISION.md C절. 기존 값의 순서를 바꾸지 말 것(사례 시드에 섞임).
    public enum ScenarioType { ContainerHide, BuildingInterior, BuildingInOut, BetweenBuildings, Relocation }
    // 2.3 플레이어 행동
    public enum PlayerMode { Fixed, Reactive }
    // 2.5 학습/검증/최종평가 분리 + 6.5 초기 학습 단계
    public enum CaseSplit { Train, Validation, Test, Stage0, Stage1 }

    [Serializable]
    public struct ScenarioCase
    {
        public CaseSplit split;
        public ScenarioType type;
        public PlayerMode mode;
        public int index;

        public ScenarioCase(CaseSplit split, ScenarioType type, PlayerMode mode, int index)
        { this.split = split; this.type = type; this.mode = mode; this.index = index; }

        // 같은 (split, type, index)는 같은 맵 배치·시작 위치·경로. 고정/반응형은 같은 배치를 공유해 짝 비교가 된다.
        // split마다 다른 상수를 섞어 학습·검증·평가 사례가 겹치지 않게 한다.
        public int Seed
        {
            get
            {
                unchecked
                {
                    uint h = 2166136261u;
                    void Mix(uint v) { for (int i = 0; i < 4; i++) { h ^= (v >> (8 * i)) & 0xff; h *= 16777619u; } }
                    Mix(0x51A7u + (uint)split * 0x9E3779B1u); Mix((uint)type); Mix((uint)index);
                    return (int)(h & 0x7fffffff);
                }
            }
        }

        public override string ToString() => $"{split}/{type}/{mode}/{index}";
    }

    public struct PlayerLeg { public Vector3 target; public float hold; }

    public sealed class ScenarioLayout
    {
        public Vector3 droneSpawn; public float droneYaw, dronePitch;
        public Vector3 playerSpawn;
        public readonly List<PlayerLeg> legs = new List<PlayerLeg>();
        public readonly List<Vector3> hideCandidates = new List<Vector3>();
        public int attempts;
    }

    // 시드 기반 절차 배치. 같은 시드 → 같은 결과(물리 질의가 결정적이므로).
    public static class ScenarioGenerator
    {
        const float Forever = 1e6f;
        const float EyeHeight = 1.65f;

        public static ScenarioLayout Generate(DroneEnv env, ScenarioCase sc)
        {
            var rng = new System.Random(sc.Seed);
            for (int attempt = 0; attempt < 300; attempt++)
            {
                env.ClearObstacles();
                if (!PlaceObstacles(env, sc, rng)) continue;
                env.Map.RebuildGround();
                var layout = new ScenarioLayout();
                if (!PickSpawns(env, sc, rng, layout)) continue;
                if (!BuildPlan(env, sc, rng, layout)) continue;
                env.Map.RebuildFlight();
                layout.attempts = attempt + 1;
                return layout;
            }
            throw new InvalidOperationException("시나리오 생성 실패: " + sc);
        }

        static float Range(System.Random r, float a, float b) => a + (float)r.NextDouble() * (b - a);

        static bool Overlaps(DroneEnv env, ObstacleKind kind, Vector3 p, float yaw, float gap)
        {
            var size = kind == ObstacleKind.Container ? ArenaObstacle.ContainerSize : ArenaObstacle.BuildingSize;
            bool swap = Mathf.RoundToInt(yaw / 90f) % 2 != 0;
            float hx = (swap ? size.z : size.x) * .5f, hz = (swap ? size.x : size.z) * .5f;
            if (!env.Map.InsideArea(p, Mathf.Max(hx, hz) + 3f)) return true;
            foreach (var o in env.Map.obstacles)
            {
                var h = o.HalfXZ;
                if (Mathf.Abs(p.x - o.position.x) < hx + h.x + gap && Mathf.Abs(p.z - o.position.z) < hz + h.y + gap) return true;
            }
            return false;
        }

        static bool TryPlace(DroneEnv env, System.Random rng, ObstacleKind kind, float spread, bool anyYaw)
        {
            for (int i = 0; i < 60; i++)
            {
                var p = env.Center + new Vector3(Range(rng, -spread, spread), 0, Range(rng, -spread, spread));
                float yaw = 90f * rng.Next(anyYaw ? 4 : 2);
                if (Overlaps(env, kind, p, yaw, 2.2f)) continue;
                env.PlaceObstacle(kind, p, yaw); return true;
            }
            return false;
        }

        static bool PlaceObstacles(DroneEnv env, ScenarioCase sc, System.Random rng)
        {
            switch (sc.split)
            {
                case CaseSplit.Stage0: env.PlaceObstacle(ObstacleKind.Container, env.Center, 0); return true;
                case CaseSplit.Stage1: return TryPlace(env, rng, ObstacleKind.Container, 3f, false);
            }
            switch (sc.type)
            {
                case ScenarioType.ContainerHide:
                    { int n = 1 + rng.Next(3); for (int i = 0; i < n; i++) if (!TryPlace(env, rng, ObstacleKind.Container, 9f, false)) return false; return true; }
                case ScenarioType.BuildingInterior:
                    {
                        if (!TryPlace(env, rng, ObstacleKind.Building, 5f, true)) return false;
                        int n = rng.Next(3); for (int i = 0; i < n; i++) if (!TryPlace(env, rng, ObstacleKind.Container, 11f, false)) return false; return true;
                    }
                case ScenarioType.BuildingInOut:
                    {
                        if (!TryPlace(env, rng, ObstacleKind.Building, 5f, true)) return false;
                        if (rng.Next(2) == 1 && !TryPlace(env, rng, ObstacleKind.Container, 11f, false)) return false; return true;
                    }
                case ScenarioType.Relocation:
                    {
                        for (int i = 0; i < 2; i++) if (!TryPlace(env, rng, ObstacleKind.Building, 10f, true)) return false;
                        for (int i = 0; i < 2; i++) if (!TryPlace(env, rng, ObstacleKind.Container, 11f, false)) return false;
                        return true;
                    }
                default:
                    {
                        int n = 2 + rng.Next(2); for (int i = 0; i < n; i++) if (!TryPlace(env, rng, ObstacleKind.Building, 10f, true)) return false;
                        if (rng.Next(2) == 1 && !TryPlace(env, rng, ObstacleKind.Container, 11f, false)) return false; return true;
                    }
            }
        }

        public static bool LineClear(Vector3 a, Vector3 b) => !Physics.Linecast(a, b, 1, QueryTriggerInteraction.Ignore);

        static bool PickSpawns(DroneEnv env, ScenarioCase sc, System.Random rng, ScenarioLayout L)
        {
            var s = env.settings; var map = env.Map;
            float minD = s.attackRange + 2f, maxD = s.detectionRange - 4f;
            if (sc.split == CaseSplit.Stage0)
            {
                L.droneSpawn = env.Center + new Vector3(0, 3, -14); L.playerSpawn = env.Center + new Vector3(6, 0, 8);
                return Aim(L, s) && LineClear(L.droneSpawn, L.playerSpawn + Vector3.up * EyeHeight);
            }
            for (int i = 0; i < 300; i++)
            {
                float a = Range(rng, 0, Mathf.PI * 2), r = Range(rng, 13f, 18f);
                var d = env.Center + new Vector3(Mathf.Cos(a) * r, Range(rng, 2.5f, 4f), Mathf.Sin(a) * r);
                if (!map.InsideArea(d, 2.5f) || Physics.CheckSphere(d, .8f, 1, QueryTriggerInteraction.Ignore) || map.BuildingContaining(d, 1f) != null) continue;
                for (int j = 0; j < 40; j++)
                {
                    var p = env.Center + new Vector3(Range(rng, -env.Half + 2, env.Half - 2), 0, Range(rng, -env.Half + 2, env.Half - 2));
                    if (!map.ground.Walkable(p) || map.BuildingContaining(p, .5f) != null) continue;
                    var eye = p + Vector3.up * EyeHeight; float dist = Vector3.Distance(d, eye);
                    if (dist < minD || dist > maxD || !LineClear(d, eye)) continue;
                    L.droneSpawn = d; L.playerSpawn = p;
                    if (Aim(L, s)) return true;
                }
            }
            return false;
        }

        // 7.1 시작 조건: 드론이 플레이어를 바라보고(시야각 안), 탐지 거리 안·사거리 밖, 가림 없음
        static bool Aim(ScenarioLayout L, CompareSettings s)
        {
            var delta = L.playerSpawn + Vector3.up * EyeHeight - L.droneSpawn;
            L.droneYaw = Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg;
            L.dronePitch = Mathf.Clamp(Mathf.Atan2(delta.y, new Vector2(delta.x, delta.z).magnitude) * Mathf.Rad2Deg, s.minimumPitch, s.maximumPitch);
            return delta.magnitude > s.attackRange && delta.magnitude < s.detectionRange;
        }

        static bool Occluded(Vector3 observer, Vector3 feet) => !LineClear(observer, feet + Vector3.up * EyeHeight);

        static void Shuffle<T>(List<T> list, System.Random rng)
        { for (int i = list.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); } }

        static bool BuildPlan(DroneEnv env, ScenarioCase sc, System.Random rng, ScenarioLayout L)
        {
            var map = env.Map; var R = L.droneSpawn;
            var exterior = new List<Vector3>(); var interior = new List<Vector3>();
            foreach (var o in map.obstacles)
            {
                foreach (var p in o.ExteriorSpots()) if (map.ground.Walkable(p) && map.InsideArea(p, 1f)) exterior.Add(p);
                if (o.kind == ObstacleKind.Building) foreach (var p in o.InteriorFeet()) if (map.ground.Walkable(p)) interior.Add(p);
            }
            L.hideCandidates.AddRange(exterior); L.hideCandidates.AddRange(interior);
            var occluded = exterior.FindAll(p => Occluded(R, p));

            void Leg(Vector3 p, float hold) => L.legs.Add(new PlayerLeg { target = p, hold = hold });

            if (sc.split == CaseSplit.Stage0 || sc.split == CaseSplit.Stage1)
            {
                if (occluded.Count == 0) return false;
                // 6.5: 정해진 경로로 컨테이너 뒤로 이동한 뒤 계속 정지
                occluded.Sort((a, b) => Vector3.Distance(a, L.playerSpawn).CompareTo(Vector3.Distance(b, L.playerSpawn)));
                Leg(sc.split == CaseSplit.Stage0 ? occluded[0] : occluded[rng.Next(occluded.Count)], Forever);
            }
            else switch (sc.type)
                {
                    case ScenarioType.ContainerHide:
                        {
                            if (occluded.Count == 0) return false;
                            int legs = 4 + rng.Next(3); Vector3 prev = L.playerSpawn;
                            for (int i = 0; i < legs; i++)
                            {
                                var pool = occluded.FindAll(p => Vector3.Distance(p, prev) > 2.5f);
                                if (pool.Count == 0) pool = exterior.FindAll(p => Vector3.Distance(p, prev) > 2.5f);
                                if (pool.Count == 0) break;
                                prev = pool[rng.Next(pool.Count)]; Leg(prev, Range(rng, 3f, 8f));
                            }
                            break;
                        }
                    case ScenarioType.BuildingInterior:
                        {
                            if (interior.Count < 2) return false;
                            var order = new List<Vector3>(interior); Shuffle(order, rng);
                            Leg(order[0], Range(rng, 15f, 25f)); Leg(order[1], Forever);
                            break;
                        }
                    case ScenarioType.BuildingInOut:
                        {
                            var b = map.obstacles.Find(o => o.kind == ObstacleKind.Building);
                            var outside = exterior.FindAll(p => b.FootprintDistance(p) < 1.5f && Vector3.Distance(p, b.DoorFeetOutside) < 6f);
                            if (interior.Count == 0 || outside.Count == 0) return false;
                            int legs = 8;
                            for (int i = 0; i < legs; i++)
                            {
                                var pool = i % 2 == 0 ? interior : outside;
                                Leg(pool[rng.Next(pool.Count)], Range(rng, 2f, 5f));
                            }
                            break;
                        }
                    case ScenarioType.Relocation:
                        {
                            // 은신 4곳: 매번 직전과 다른 구조물(건물 내부 또는 외곽), 직전 지점에서 12 m 이상
                            ArenaObstacle prevObstacle = null; Vector3 prevPos = L.playerSpawn;
                            for (int i = 0; i < 4; i++)
                            {
                                var pool = new List<(ArenaObstacle o, Vector3 p)>();
                                foreach (var o in map.obstacles)
                                {
                                    if (o == prevObstacle) continue;
                                    foreach (var p in o.ExteriorSpots()) if (map.ground.Walkable(p) && map.InsideArea(p, 1f) && Vector3.Distance(p, prevPos) >= 12f) pool.Add((o, p));
                                    if (o.kind == ObstacleKind.Building) foreach (var p in o.InteriorFeet()) if (map.ground.Walkable(p) && Vector3.Distance(p, prevPos) >= 12f) pool.Add((o, p));
                                }
                                if (pool.Count == 0) return false;
                                var pick = pool[rng.Next(pool.Count)];
                                Leg(pick.p, Range(rng, 4f, 8f)); prevObstacle = pick.o; prevPos = pick.p;
                            }
                            break;
                        }
                    default:
                        {
                            var buildings = map.obstacles.FindAll(o => o.kind == ObstacleKind.Building);
                            int legs = 5; ArenaObstacle prev = null;
                            for (int i = 0; i < legs; i++)
                            {
                                var choices = buildings.FindAll(o => o != prev); var b = choices[rng.Next(choices.Count)];
                                var spots = exterior.FindAll(p => b.FootprintDistance(p) < 1.5f);
                                var hidden = spots.FindAll(p => Occluded(R, p));
                                var pool = hidden.Count > 0 ? hidden : spots;
                                if (pool.Count == 0) return false;
                                Leg(pool[rng.Next(pool.Count)], Range(rng, 3f, 8f)); prev = b;
                            }
                            break;
                        }
                }
            if (L.legs.Count == 0) return false;
            var last = L.legs[L.legs.Count - 1]; last.hold = Forever; L.legs[L.legs.Count - 1] = last;
            // 모든 구간이 실제로 걸어갈 수 있는지 확인
            var path = new List<Vector3>(); Vector3 from = L.playerSpawn;
            foreach (var leg in L.legs) { if (!map.ground.FindPath(from, leg.target, path)) return false; from = leg.target; }
            return true;
        }
    }
}
