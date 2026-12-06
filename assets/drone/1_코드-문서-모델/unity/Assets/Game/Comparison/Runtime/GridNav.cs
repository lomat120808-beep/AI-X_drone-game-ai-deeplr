using System.Collections.Generic;
using UnityEngine;

namespace DroneLab.Comparison
{
    // 작은 이진 힙 A*. FlightGrid(3D, 드론)와 GroundGrid(2D, 플레이어)가 같이 쓴다.
    sealed class AStar
    {
        readonly List<(float f, int id)> open = new List<(float, int)>();
        float[] g; int[] parent; int[] stamp; bool[] closed; int run;

        public delegate int Neighbours(int id, int[] buffer, float[] costs);

        void Ensure(int n)
        {
            if (g != null && g.Length >= n) return;
            g = new float[n]; parent = new int[n]; stamp = new int[n]; closed = new bool[n];
        }

        public bool Search(int nodeCount, int start, int goal, Neighbours neighbours, System.Func<int, float> heuristic, List<int> result, int maxExpanded = 60000)
        {
            Ensure(nodeCount); run++; open.Clear(); result.Clear();
            var nb = new int[32]; var nc = new float[32];
            Touch(start); g[start] = 0; parent[start] = -1; Push(heuristic(start), start);
            int expanded = 0;
            while (open.Count > 0 && expanded < maxExpanded)
            {
                int cur = Pop();
                if (closed[cur]) continue;
                closed[cur] = true; expanded++;
                if (cur == goal)
                {
                    for (int c = goal; c >= 0; c = parent[c]) result.Add(c);
                    result.Reverse(); return true;
                }
                int n = neighbours(cur, nb, nc);
                for (int i = 0; i < n; i++)
                {
                    int m = nb[i]; Touch(m);
                    if (closed[m]) continue;
                    float cost = g[cur] + nc[i];
                    if (cost >= g[m]) continue;
                    g[m] = cost; parent[m] = cur; Push(cost + heuristic(m), m);
                }
            }
            return false;
        }

        void Touch(int id)
        {
            if (stamp[id] == run) return;
            stamp[id] = run; g[id] = float.PositiveInfinity; parent[id] = -1; closed[id] = false;
        }
        void Push(float f, int id)
        {
            open.Add((f, id)); int i = open.Count - 1;
            while (i > 0) { int p = (i - 1) / 2; if (open[p].f <= open[i].f) break; (open[p], open[i]) = (open[i], open[p]); i = p; }
        }
        int Pop()
        {
            int top = open[0].id, last = open.Count - 1; open[0] = open[last]; open.RemoveAt(last);
            for (int i = 0; ;)
            {
                int l = 2 * i + 1, r = l + 1, m = i;
                if (l < open.Count && open[l].f < open[m].f) m = l;
                if (r < open.Count && open[r].f < open[m].f) m = r;
                if (m == i) break; (open[m], open[i]) = (open[i], open[m]); i = m;
            }
            return top;
        }
    }

    // 정적 맵으로 만든 드론 비행 격자. 규칙 기반 AI(FSM, BT+GOAP)만 사용한다(정적 지형 지식).
    public sealed class FlightGrid
    {
        public static readonly float[] Levels = { 1.3f, 2.2f, 3.4f, 5f, 7f };
        public const float Cell = 1f, Radius = .47f;
        Vector3 origin; int w, d; bool[] free;
        readonly AStar astar = new AStar();
        readonly List<int> cells = new List<int>();
        public int Mask = 1;

        public void Build(Vector3 center, float half, float floor)
        {
            origin = new Vector3(center.x - half, floor, center.z - half);
            w = d = Mathf.CeilToInt(half * 2 / Cell) + 1;
            free = new bool[w * d * Levels.Length];
            for (int i = 0; i < free.Length; i++)
                free[i] = !Physics.CheckSphere(Point(i), Radius, Mask, QueryTriggerInteraction.Ignore);
        }

        int Id(int x, int z, int h) => (h * d + z) * w + x;
        public Vector3 Point(int id) { int x = id % w, z = id / w % d, h = id / (w * d); return origin + new Vector3(x * Cell, Levels[h], z * Cell); }

        public static bool Clear(Vector3 a, Vector3 b, int mask = 1, float radius = .45f)
        {
            Vector3 delta = b - a; float len = delta.magnitude;
            if (Physics.CheckSphere(b, radius, mask, QueryTriggerInteraction.Ignore)) return false;
            if (len < 1e-4f) return true;
            return !Physics.SphereCast(a, radius, delta / len, out _, len, mask, QueryTriggerInteraction.Ignore);
        }

        int Nearest(Vector3 p)
        {
            int bx = Mathf.RoundToInt((p.x - origin.x) / Cell), bz = Mathf.RoundToInt((p.z - origin.z) / Cell);
            int best = -1; float bestD = float.PositiveInfinity;
            for (int r = 0; r <= 3 && best < 0; r++)
                for (int h = 0; h < Levels.Length; h++)
                    for (int z = bz - r; z <= bz + r; z++)
                        for (int x = bx - r; x <= bx + r; x++)
                        {
                            if (x < 0 || z < 0 || x >= w || z >= d) continue;
                            int id = Id(x, z, h); if (!free[id]) continue;
                            float dist = (Point(id) - p).sqrMagnitude;
                            if (dist < bestD && Clear(p, Point(id), Mask, .4f)) { bestD = dist; best = id; }
                        }
            return best;
        }

        int Neighbours(int id, int[] nb, float[] nc)
        {
            int x = id % w, z = id / w % d, h = id / (w * d), n = 0;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int xx = x + dx, zz = z + dz; if (xx < 0 || zz < 0 || xx >= w || zz >= d) continue;
                    int m = Id(xx, zz, h); if (!free[m]) continue;
                    if (dx != 0 && dz != 0 && (!free[Id(x + dx, z, h)] || !free[Id(x, z + dz, h)])) continue;
                    nb[n] = m; nc[n++] = dx != 0 && dz != 0 ? 1.4142f * Cell : Cell;
                }
            for (int dh = -1; dh <= 1; dh += 2)
            {
                int hh = h + dh; if (hh < 0 || hh >= Levels.Length) continue;
                int m = Id(x, z, hh); if (!free[m]) continue;
                nb[n] = m; nc[n++] = Mathf.Abs(Levels[hh] - Levels[h]);
            }
            return n;
        }

        // 시작→목표 경로(시작점 제외, 목표 포함). 직선이 비어 있으면 목표 하나.
        public bool FindPath(Vector3 start, Vector3 goal, List<Vector3> path)
        {
            path.Clear();
            if (Clear(start, goal, Mask)) { path.Add(goal); return true; }
            int a = Nearest(start), b = Nearest(goal);
            if (a < 0 || b < 0) return false;
            Vector3 target = Point(b);
            if (!astar.Search(free.Length, a, b, Neighbours, id => Vector3.Distance(Point(id), target), cells)) return false;
            var raw = new List<Vector3>(cells.Count + 1);
            foreach (int c in cells) raw.Add(Point(c));
            raw.Add(goal);
            // 충돌 검사된 지름길만 사용하는 문자열 당기기
            Vector3 from = start; int i = 0;
            while (i < raw.Count)
            {
                int far = i;
                for (int j = raw.Count - 1; j > i; j--) if (Clear(from, raw[j], Mask)) { far = j; break; }
                path.Add(raw[far]); from = raw[far]; i = far + 1;
            }
            return true;
        }

        // ── 학습 보상 형성 전용(경로 거리 퍼텐셜). 규칙 AI와 평가에는 쓰지 않는다. ──
        // goal 셀에서 모든 비행 셀까지의 최단 경로 길이(Dijkstra). 도달 불가 셀은 +Infinity.
        readonly List<(float f, int id)> dijkstraOpen = new List<(float, int)>();
        public bool DistanceField(Vector3 goal, ref float[] dist)
        {
            if (free == null) return false;
            if (dist == null || dist.Length != free.Length) dist = new float[free.Length];
            for (int i = 0; i < dist.Length; i++) dist[i] = float.PositiveInfinity;
            int g = Nearest(goal); if (g < 0) return false;
            var nb = new int[32]; var nc = new float[32];
            dist[g] = Vector3.Distance(Point(g), goal);
            var open = dijkstraOpen; open.Clear(); HeapPush(open, dist[g], g);
            while (open.Count > 0)
            {
                var (f, cur) = HeapPop(open);
                if (f > dist[cur]) continue;
                int n = Neighbours(cur, nb, nc);
                for (int i = 0; i < n; i++)
                {
                    float c = f + nc[i];
                    if (c < dist[nb[i]]) { dist[nb[i]] = c; HeapPush(open, c, nb[i]); }
                }
            }
            return true;
        }

        // 위치에서 가장 가까운 비어 있는 셀(가림 검사 없이 빠르게). 없으면 -1.
        public int NearestFree(Vector3 p)
        {
            if (free == null) return -1;
            int bx = Mathf.RoundToInt((p.x - origin.x) / Cell), bz = Mathf.RoundToInt((p.z - origin.z) / Cell);
            int best = -1; float bestD = float.PositiveInfinity;
            for (int r = 0; r <= 2 && best < 0; r++)
                for (int h = 0; h < Levels.Length; h++)
                    for (int z = bz - r; z <= bz + r; z++)
                        for (int x = bx - r; x <= bx + r; x++)
                        {
                            if (x < 0 || z < 0 || x >= w || z >= d) continue;
                            int id = Id(x, z, h); if (!free[id]) continue;
                            float dd = (Point(id) - p).sqrMagnitude; if (dd < bestD) { bestD = dd; best = id; }
                        }
            return best;
        }

        static void HeapPush(List<(float f, int id)> h, float f, int id)
        {
            h.Add((f, id)); int i = h.Count - 1;
            while (i > 0) { int p = (i - 1) / 2; if (h[p].f <= h[i].f) break; (h[p], h[i]) = (h[i], h[p]); i = p; }
        }
        static (float, int) HeapPop(List<(float f, int id)> h)
        {
            var top = h[0]; int last = h.Count - 1; h[0] = h[last]; h.RemoveAt(last);
            for (int i = 0; ;)
            {
                int l = 2 * i + 1, r = l + 1, m = i;
                if (l < h.Count && h[l].f < h[m].f) m = l;
                if (r < h.Count && h[r].f < h[m].f) m = r;
                if (m == i) break; (h[m], h[i]) = (h[i], h[m]); i = m;
            }
            return top;
        }

        public static float Length(Vector3 start, List<Vector3> path)
        {
            float sum = 0; Vector3 p = start;
            foreach (var q in path) { sum += Vector3.Distance(p, q); p = q; }
            return sum;
        }
    }

    // 플레이어 지상 이동 격자(발 위치, y=0 평지 가정). 시나리오 경로 생성과 반응형 도주에 사용.
    public sealed class GroundGrid
    {
        public const float Cell = .5f, Radius = .32f;
        Vector3 origin; int w, d; bool[] walk;
        readonly AStar astar = new AStar();
        readonly List<int> cells = new List<int>();
        public int Mask = 1;
        public float Floor;

        public void Build(Vector3 center, float half, float floor)
        {
            Floor = floor;
            origin = new Vector3(center.x - half, floor, center.z - half);
            w = d = Mathf.CeilToInt(half * 2 / Cell) + 1;
            walk = new bool[w * d];
            for (int i = 0; i < walk.Length; i++) walk[i] = Free(Point(i));
        }

        public bool Free(Vector3 feet)
        {
            Vector3 a = new Vector3(feet.x, Floor + .35f + Radius, feet.z), b = new Vector3(feet.x, Floor + 1.8f - Radius, feet.z);
            return !Physics.CheckCapsule(a, b, Radius, Mask, QueryTriggerInteraction.Ignore);
        }

        Vector3 Point(int id) => origin + new Vector3(id % w * Cell, 0, id / w * Cell);
        int Index(Vector3 p)
        {
            int x = Mathf.RoundToInt((p.x - origin.x) / Cell), z = Mathf.RoundToInt((p.z - origin.z) / Cell);
            return x < 0 || z < 0 || x >= w || z >= d ? -1 : z * w + x;
        }
        public bool Walkable(Vector3 p) { int i = Index(p); return i >= 0 && walk[i] && Free(p); }

        int Snap(Vector3 p)
        {
            int i = Index(p); if (i >= 0 && walk[i]) return i;
            int bx = Mathf.RoundToInt((p.x - origin.x) / Cell), bz = Mathf.RoundToInt((p.z - origin.z) / Cell);
            int best = -1; float bd = float.PositiveInfinity;
            for (int z = bz - 2; z <= bz + 2; z++) for (int x = bx - 2; x <= bx + 2; x++)
                {
                    if (x < 0 || z < 0 || x >= w || z >= d) continue;
                    int id = z * w + x; if (!walk[id]) continue;
                    float dist = (Point(id) - p).sqrMagnitude; if (dist < bd) { bd = dist; best = id; }
                }
            return best;
        }

        int Neighbours(int id, int[] nb, float[] nc)
        {
            int x = id % w, z = id / w, n = 0;
            for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int xx = x + dx, zz = z + dz; if (xx < 0 || zz < 0 || xx >= w || zz >= d) continue;
                    int m = zz * w + xx; if (!walk[m]) continue;
                    if (dx != 0 && dz != 0 && (!walk[z * w + x + dx] || !walk[(z + dz) * w + x])) continue;
                    nb[n] = m; nc[n++] = dx != 0 && dz != 0 ? 1.4142f * Cell : Cell;
                }
            return n;
        }

        bool StraightWalk(Vector3 a, Vector3 b)
        {
            float len = Vector3.Distance(a, b); int steps = Mathf.CeilToInt(len / (Cell * .5f));
            for (int i = 1; i <= steps; i++) { int id = Index(Vector3.Lerp(a, b, i / (float)steps)); if (id < 0 || !walk[id]) return false; }
            return true;
        }

        public bool FindPath(Vector3 start, Vector3 goal, List<Vector3> path)
        {
            path.Clear();
            int a = Snap(start), b = Snap(goal); if (a < 0 || b < 0) return false;
            Vector3 target = Point(b);
            if (!astar.Search(walk.Length, a, b, Neighbours, id => Vector3.Distance(Point(id), target), cells)) return false;
            var raw = new List<Vector3>();
            foreach (int c in cells) raw.Add(Point(c));
            raw.Add(new Vector3(goal.x, Floor, goal.z));
            Vector3 from = start; int i = 0;
            while (i < raw.Count)
            {
                int far = i;
                for (int j = raw.Count - 1; j > i; j--) if (StraightWalk(from, raw[j])) { far = j; break; }
                path.Add(raw[far]); from = raw[far]; i = far + 1;
            }
            return true;
        }
    }
}
