using System.Collections.Generic;
using UnityEngine;

namespace DroneLab.Comparison
{
    public enum ObstacleKind { Container, Building }

    // 배치된 구조물 하나의 정적 정보(모든 AI·플레이어 규칙이 공유). 플레이어 현재 위치 같은 동적 정보는 없다.
    public sealed class ArenaObstacle
    {
        // C01: 6.058 x 2.591 x 2.438, 피벗 바닥 중심. B01: 6.35 x 3.28 x 4.44, 피벗 바닥 중심, 문은 -Z 벽 x=1.88.
        public static readonly Vector3 ContainerSize = new Vector3(6.058f, 2.591f, 2.438f);
        public static readonly Vector3 BuildingSize = new Vector3(6.35f, 3.28f, 4.44f);
        static readonly Vector3 DoorLocal = new Vector3(1.88f, 0, -2.175f);
        static readonly Vector3[] InteriorLocal = { new Vector3(-1.9f, 0, .9f), new Vector3(-1.9f, 0, -.8f), new Vector3(.1f, 0, 1f), new Vector3(1.9f, 0, 1f), new Vector3(.1f, 0, -.6f) };

        public ObstacleKind kind;
        public Vector3 position;       // 월드, 바닥 중심
        public float yaw;              // 0/90/180/270
        public Transform transform;
        public Vector3 Size => kind == ObstacleKind.Container ? ContainerSize : BuildingSize;
        public float Height => Size.y;
        public Quaternion Rotation => Quaternion.Euler(0, yaw, 0);

        public Vector3 ToWorld(Vector3 local) => position + Rotation * local;
        public Vector3 ToLocal(Vector3 world) => Quaternion.Inverse(Rotation) * (world - position);

        // 월드 XZ 기준 반 크기(축 정렬, yaw는 90도 단위)
        public Vector2 HalfXZ
        {
            get { bool swap = Mathf.RoundToInt(yaw / 90f) % 2 != 0; var s = Size * .5f; return swap ? new Vector2(s.z, s.x) : new Vector2(s.x, s.z); }
        }

        public bool ContainsXZ(Vector3 p, float margin = 0)
        {
            var h = HalfXZ; return Mathf.Abs(p.x - position.x) <= h.x + margin && Mathf.Abs(p.z - position.z) <= h.y + margin;
        }

        public float FootprintDistance(Vector3 p)
        {
            var h = HalfXZ;
            float dx = Mathf.Max(0, Mathf.Abs(p.x - position.x) - h.x), dz = Mathf.Max(0, Mathf.Abs(p.z - position.z) - h.y);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        // 드론이 문을 통과할 때 쓰는 두 점(고도 1.3 m)
        public Vector3 DoorOutside(float y = 1.3f) { var p = ToWorld(DoorLocal + Vector3.back * 1.3f); p.y = position.y + y; return p; }
        public Vector3 DoorInside(float y = 1.3f) { var p = ToWorld(DoorLocal + Vector3.forward * 1.0f); p.y = position.y + y; return p; }
        public Vector3 DoorFeetOutside => ToWorld(DoorLocal + Vector3.back * 1.0f);

        public IEnumerable<Vector3> InteriorFeet() { foreach (var l in InteriorLocal) yield return ToWorld(l); }

        // 외곽 은신 후보(발 위치): 각 면에서 0.8 m 바깥, 긴 면은 ±2 m 지점도 포함
        public List<Vector3> ExteriorSpots(float offset = .8f)
        {
            var s = Size * .5f; var list = new List<Vector3>();
            float ex = s.x + offset, ez = s.z + offset;
            list.Add(ToWorld(new Vector3(0, 0, ez))); list.Add(ToWorld(new Vector3(0, 0, -ez)));
            list.Add(ToWorld(new Vector3(ex, 0, 0))); list.Add(ToWorld(new Vector3(-ex, 0, 0)));
            foreach (float x in new[] { -2f, 2f }) { list.Add(ToWorld(new Vector3(x, 0, ez))); list.Add(ToWorld(new Vector3(x, 0, -ez))); }
            return list;
        }

        // 드론 순회 지점: 외곽에서 2 m 떨어진 8점(모서리+면 중앙), 시계 방향
        public List<Vector3> OrbitPoints(float height, float offset = 2f)
        {
            var s = Size * .5f; float ex = s.x + offset, ez = s.z + offset;
            var local = new[] { new Vector3(0, 0, ez), new Vector3(ex, 0, ez), new Vector3(ex, 0, 0), new Vector3(ex, 0, -ez), new Vector3(0, 0, -ez), new Vector3(-ex, 0, -ez), new Vector3(-ex, 0, 0), new Vector3(-ex, 0, ez) };
            var list = new List<Vector3>();
            foreach (var l in local) { var p = ToWorld(l); p.y = position.y + height; list.Add(p); }
            return list;
        }

        public Vector3 InteriorCenter(float y = 1.4f) { var p = position; p.y += y; return p; }
    }

    // 아레나 하나의 정적 맵: 구조물 목록 + 비행/지상 격자
    public sealed class ArenaMap
    {
        public readonly List<ArenaObstacle> obstacles = new List<ArenaObstacle>();
        public readonly FlightGrid flight = new FlightGrid();
        public readonly GroundGrid ground = new GroundGrid();
        public Vector3 center; public float half; public float floor;

        public void RebuildGround() { Physics.SyncTransforms(); ground.Build(center, half, floor); }
        public void RebuildFlight() { Physics.SyncTransforms(); flight.Build(center, half, floor); }

        public ArenaObstacle BuildingContaining(Vector3 p, float margin = -.15f)
        {
            foreach (var o in obstacles)
                if (o.kind == ObstacleKind.Building && o.ContainsXZ(p, margin) && p.y < o.position.y + o.Height) return o;
            return null;
        }

        public ArenaObstacle Nearest(Vector3 p, ICollection<ArenaObstacle> exclude = null)
        {
            ArenaObstacle best = null; float bd = float.PositiveInfinity;
            foreach (var o in obstacles)
            {
                if (exclude != null && exclude.Contains(o)) continue;
                float dist = o.FootprintDistance(p); if (dist < bd) { bd = dist; best = o; }
            }
            return best;
        }

        public bool InsideArea(Vector3 p, float margin) => Mathf.Abs(p.x - center.x) <= half - margin && Mathf.Abs(p.z - center.z) <= half - margin;
    }
}
