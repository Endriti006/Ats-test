// LocalPlanner.cs - obstacle-aware route finder used by HooligansBot 1.6.0
//
// Why this exists:
//   Without a NavMesh the bot only "steers toward the target and avoids what is right in front of it".
//   That cannot get out of a dead end such as a sidewalk next to a fenced court: every locally best
//   direction points into the fence. This planner looks at the whole neighbourhood (40 m radius),
//   finds a real route with A*, and returns a short list of waypoints.
//
// It has no Unity dependency. The caller supplies a "probe" delegate that says whether a world
// position is blocked, so the logic can be tested outside the game.
using System;
using System.Collections.Generic;

namespace HooligansBot
{
    internal sealed class LocalPlanner
    {
        public struct P2
        {
            public float X, Z;
            public P2(float x, float z) { X = x; Z = z; }
        }

        // probe(worldX, worldZ, radius) -> true if a character of that radius cannot stand there
        public delegate bool ProbeFn(float x, float z, float radius);

        public const float Cell = 0.5f;
        private const int Radius = 80;                 // cells -> 40 m in every direction
        private const int Size = Radius * 2 + 1;
        private const float WideRadius = 0.40f;        // first attempt: comfortable clearance
        private const float TightRadius = 0.28f;       // second attempt: squeeze through narrow gaps
        private const float CacheSeconds = 12f;
        private const int MaxCache = 80000;
        private const int MaxExpansions = 9000;        // bounds the cost of one plan (hitch guard)

        private struct CellState { public bool Blocked; public float Expires; }

        private readonly Dictionary<long, CellState>[] cache =
            { new Dictionary<long, CellState>(), new Dictionary<long, CellState>() };
        private readonly Dictionary<long, float> learned = new Dictionary<long, float>();

        // A* working memory, allocated once
        private readonly float[] g = new float[Size * Size];
        private readonly int[] parent = new int[Size * Size];
        private readonly int[] stamp = new int[Size * Size];
        private readonly byte[] state = new byte[Size * Size]; // 1 = open, 2 = closed
        private int stampCounter;
        private readonly int[] blockStamp = new int[Size * Size];
        private readonly bool[] blockVal = new bool[Size * Size];
        private int memoOriginX, memoOriginZ, memoStamp = -1;
        private const int HeapCap = Size * Size * 4;
        private readonly int[] heapIdx = new int[HeapCap];
        private readonly float[] heapKey = new float[HeapCap];
        private int heapCount;

        private static readonly int[] Dx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] Dz = { 0, 0, 1, -1, 1, -1, 1, -1 };

        // ---- public API ---------------------------------------------------------------------

        public void Clear()
        {
            cache[0].Clear();
            cache[1].Clear();
            learned.Clear();
        }

        /// <summary>Remember that this spot is blocked even though the probe said it was free
        /// (e.g. an invisible collider). Expires after 'seconds'.</summary>
        public void MarkBlocked(float x, float z, float now, float seconds)
        {
            learned[Key(ToCell(x), ToCell(z))] = now + seconds;
        }

        public int LearnedCount { get { return learned.Count; } }

        /// <summary>True if a straight walk from A to B crosses no blocked cell.</summary>
        public bool LineClear(float ax, float az, float bx, float bz, float now, ProbeFn probe)
        {
            return LineClearPass(ax, az, bx, bz, now, probe, 0, false);
        }

        /// <summary>
        /// Find a route from (sx,sz) to within goalRadius of (gx,gz).
        /// Returns false if no useful route exists. 'partial' is true when the goal itself is
        /// unreachable and the route leads to the reachable spot closest to it.
        /// 'length' is the route length in metres.
        /// </summary>
        public bool Plan(float sx, float sz, float gx, float gz, float goalRadius, float now,
            ProbeFn probe, List<P2> result, out bool partial, out float length)
        {
            partial = false;
            length = 0f;
            result.Clear();

            if (Dist(sx, sz, gx, gz) <= goalRadius)
            {
                result.Add(new P2(sx, sz));
                return true;
            }

            for (int pass = 0; pass < 2; pass++)
            {
                if (RunAStar(sx, sz, gx, gz, goalRadius, now, probe, pass, result, out partial))
                {
                    float routeLength = 0f;
                    for (int i = 1; i < result.Count; i++)
                        routeLength += Dist(result[i - 1].X, result[i - 1].Z, result[i].X, result[i].Z);
                    // a "partial" route on the wide pass is retried on the tight pass first
                    if (partial && pass == 0) continue;
                    length = routeLength;
                    return true;
                }
            }
            return false;
        }

        // ---- internals ----------------------------------------------------------------------

        private static int ToCell(float v) { return (int)Math.Floor(v / Cell); }
        private static float CellCenter(int c) { return (c + 0.5f) * Cell; }
        private static long Key(int cx, int cz) { return ((long)cx << 32) ^ (uint)cz; }
        private static float Dist(float ax, float az, float bx, float bz)
        {
            float dx = bx - ax, dz = bz - az;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        // Fast path used inside one plan: remembers each cell's answer in flat arrays.
        private bool IsBlockedMemo(int cx, int cz, float now, ProbeFn probe, int pass)
        {
            int ix = cx - memoOriginX + Radius, iz = cz - memoOriginZ + Radius;
            if (ix < 0 || iz < 0 || ix >= Size || iz >= Size) return IsBlocked(cx, cz, now, probe, pass);
            int idx = iz * Size + ix;
            if (blockStamp[idx] == memoStamp) return blockVal[idx];
            bool b = IsBlocked(cx, cz, now, probe, pass);
            blockStamp[idx] = memoStamp; blockVal[idx] = b;
            return b;
        }

        private bool IsBlocked(int cx, int cz, float now, ProbeFn probe, int pass)
        {
            long key = Key(cx, cz);
            float until;
            if (learned.TryGetValue(key, out until))
            {
                if (until > now) return true;
                learned.Remove(key);
            }

            var dict = cache[pass];
            CellState s;
            if (dict.TryGetValue(key, out s) && s.Expires > now) return s.Blocked;

            if (dict.Count > MaxCache) dict.Clear();
            bool blocked = probe(CellCenter(cx), CellCenter(cz), pass == 0 ? WideRadius : TightRadius);
            dict[key] = new CellState { Blocked = blocked, Expires = now + CacheSeconds };
            return blocked;
        }

        private bool LineClearPass(float ax, float az, float bx, float bz, float now, ProbeFn probe, int pass, bool useMemo)
        {
            float len = Dist(ax, az, bx, bz);
            if (len < 0.01f) return true;
            float dx = (bx - ax) / len, dz = (bz - az) / len;
            float px = -dz, pz = dx;                    // perpendicular
            int startX = ToCell(ax), startZ = ToCell(az);
            const float step = 0.25f;
            const float side = 0.2f;
            for (float t = 0f; t <= len + 0.001f; t += step)
            {
                float x = ax + dx * Math.Min(t, len), z = az + dz * Math.Min(t, len);
                for (int k = -1; k <= 1; k++)
                {
                    int cx = ToCell(x + px * side * k), cz = ToCell(z + pz * side * k);
                    if (cx == startX && cz == startZ) continue;    // we are standing here already
                    if (useMemo ? IsBlockedMemo(cx, cz, now, probe, pass) : IsBlocked(cx, cz, now, probe, pass)) return false;
                }
            }
            return true;
        }

        // ---- binary heap (min on key) -------------------------------------------------------

        private void HeapPush(int idx, float key)
        {
            if (heapCount >= HeapCap) return;
            int i = heapCount++;
            heapIdx[i] = idx; heapKey[i] = key;
            while (i > 0)
            {
                int p = (i - 1) >> 1;
                if (heapKey[p] <= heapKey[i]) break;
                Swap(i, p); i = p;
            }
        }

        private int HeapPop()
        {
            int top = heapIdx[0];
            heapCount--;
            if (heapCount > 0)
            {
                heapIdx[0] = heapIdx[heapCount]; heapKey[0] = heapKey[heapCount];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < heapCount && heapKey[l] < heapKey[m]) m = l;
                    if (r < heapCount && heapKey[r] < heapKey[m]) m = r;
                    if (m == i) break;
                    Swap(i, m); i = m;
                }
            }
            return top;
        }

        private void Swap(int a, int b)
        {
            int ti = heapIdx[a]; heapIdx[a] = heapIdx[b]; heapIdx[b] = ti;
            float tk = heapKey[a]; heapKey[a] = heapKey[b]; heapKey[b] = tk;
        }

        // ---- A* -----------------------------------------------------------------------------

        private bool RunAStar(float sx, float sz, float gx, float gz, float goalRadius, float now,
            ProbeFn probe, int pass, List<P2> result, out bool partial)
        {
            partial = false;
            result.Clear();
            stampCounter++;
            heapCount = 0;

            int originX = ToCell(sx), originZ = ToCell(sz);
            memoOriginX = originX; memoOriginZ = originZ; memoStamp = stampCounter;

            int startIdx = Radius * Size + Radius;
            g[startIdx] = 0f; parent[startIdx] = -1; stamp[startIdx] = stampCounter; state[startIdx] = 1;
            HeapPush(startIdx, Heuristic(originX, originZ, gx, gz));

            int bestIdx = startIdx;
            float bestH = Dist(CellCenter(originX), CellCenter(originZ), gx, gz);
            int goalIdx = -1;
            int expansions = 0;

            while (heapCount > 0 && expansions < MaxExpansions)
            {
                int cur = HeapPop();
                if (stamp[cur] != stampCounter || state[cur] == 2) continue;
                state[cur] = 2;
                expansions++;

                int ix = cur % Size, iz = cur / Size;
                int cx = originX + ix - Radius, cz = originZ + iz - Radius;

                float h = Dist(CellCenter(cx), CellCenter(cz), gx, gz);
                if (h <= goalRadius) { goalIdx = cur; break; }
                if (h < bestH - 0.001f || (Math.Abs(h - bestH) <= 0.001f && g[cur] < g[bestIdx]))
                {
                    bestH = h; bestIdx = cur;
                }

                for (int d = 0; d < 8; d++)
                {
                    int nix = ix + Dx[d], niz = iz + Dz[d];
                    if (nix < 0 || niz < 0 || nix >= Size || niz >= Size) continue;
                    int nIdx = niz * Size + nix;
                    if (stamp[nIdx] == stampCounter && state[nIdx] == 2) continue;

                    int ncx = cx + Dx[d], ncz = cz + Dz[d];
                    if (IsBlockedMemo(ncx, ncz, now, probe, pass)) continue;
                    if (d >= 4)
                    {
                        // no cutting corners through diagonal gaps
                        if (IsBlockedMemo(cx + Dx[d], cz, now, probe, pass) ||
                            IsBlockedMemo(cx, cz + Dz[d], now, probe, pass)) continue;
                    }

                    float ng = g[cur] + (d < 4 ? Cell : Cell * 1.4142136f);
                    if (stamp[nIdx] != stampCounter || ng < g[nIdx])
                    {
                        stamp[nIdx] = stampCounter;
                        g[nIdx] = ng; parent[nIdx] = cur; state[nIdx] = 1;
                        HeapPush(nIdx, ng + Heuristic(ncx, ncz, gx, gz));
                    }
                }
            }

            int endIdx = goalIdx;
            if (endIdx < 0)
            {
                if (bestIdx == startIdx) return false;      // boxed in: nothing better than here
                endIdx = bestIdx;
                partial = true;
            }

            // reconstruct
            var raw = new List<P2>();
            for (int i = endIdx; i != -1; i = parent[i])
            {
                int ix = i % Size, iz = i / Size;
                raw.Add(new P2(CellCenter(originX + ix - Radius), CellCenter(originZ + iz - Radius)));
            }
            raw.Reverse();
            raw[0] = new P2(sx, sz);

            // string-pull: keep only the corners that are really needed
            result.Add(raw[0]);
            int a = 0;
            while (a < raw.Count - 1)
            {
                int b = raw.Count - 1;
                while (b > a + 1 && !LineClearPass(raw[a].X, raw[a].Z, raw[b].X, raw[b].Z, now, probe, pass, true)) b--;
                result.Add(raw[b]);
                a = b;
            }
            return true;
        }

        private static float Heuristic(int cx, int cz, float gx, float gz)
        {
            float dx = Math.Abs(CellCenter(cx) - gx), dz = Math.Abs(CellCenter(cz) - gz);
            float mn = Math.Min(dx, dz), mx = Math.Max(dx, dz);
            return (mx - mn) + mn * 1.4142136f;
        }
    }
}
