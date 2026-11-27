using AstroPhotoChecker.Core.Analysis;

namespace AstroPhotoChecker.Core.Registration;

/// <summary>
/// 基準フレームからこのフレームへの相似変換（平行移動・回転・拡大率）。
/// 座標は解析画像の画素。基準の点 (x, y) は (Scale·R(θ)·(x, y) + (Dx, Dy)) に写る。
/// </summary>
public sealed record SimilarityTransform(double Scale, double RotationRad, double Dx, double Dy)
{
    public static readonly SimilarityTransform Identity = new(1, 0, 0, 0);

    public double RotationDeg => RotationRad * 180 / Math.PI;

    public (double X, double Y) Apply(double x, double y)
    {
        double c = Math.Cos(RotationRad) * Scale, s = Math.Sin(RotationRad) * Scale;
        return (c * x - s * y + Dx, s * x + c * y + Dy);
    }

    /// <summary>画面中央 (cx, cy) がどれだけ動いたか（ずれの大きさとして使う）。</summary>
    public (double Dx, double Dy) CenterShift(double cx, double cy)
    {
        var (x, y) = Apply(cx, cy);
        return (x - cx, y - cy);
    }
}

/// <summary>星の対応づけの結果。</summary>
public sealed record MatchResult(
    bool Success,
    SimilarityTransform Transform,
    int MatchedCount,
    double RmsPx,
    IReadOnlyList<(StarMeasurement Ref, StarMeasurement Cur)> Pairs)
{
    public static readonly MatchResult Failed = new(false, SimilarityTransform.Identity, 0, double.NaN, []);
}

/// <summary>
/// 三角形マッチングによる星の対応づけ（ディザリング・ドリフト・回転・子午線反転があっても位置が合う）。
/// </summary>
/// <remarks>
/// 1. 明るい星（各 40 個まで）から、近い星どうしで三角形を作る（辺の比が形の手がかり。位置・回転・拡大に依らない）。
/// 2. 形の似た三角形の組から星の対応に投票し、票の多い対応で RANSAC により相似変換を求める。
/// 3. 変換で全部の星を写して近いものを対応とし、最小二乗で変換を仕上げる。
/// </remarks>
public static class StarMatcher
{
    public sealed record Options
    {
        public int BrightStars { get; init; } = 40;
        public int Neighbors { get; init; } = 6;
        /// <summary>三角形の形（辺の比）の許容差。</summary>
        public double ShapeTolerance { get; init; } = 0.01;
        /// <summary>対応とみなす距離（解析画像の画素）。</summary>
        public double MatchRadiusPx { get; init; } = 3.0;
        public int MinMatches { get; init; } = 6;
        /// <summary>拡大率の許容範囲（同じ光学系なので 1 に近いはず）。</summary>
        public double MaxScaleDeviation { get; init; } = 0.05;
    }

    private readonly record struct Tri(int A, int B, int C, double R1, double R2);

    /// <summary>
    /// 対応づける。うまくいかなければ、三角形の形の許容差と使う星の数を段階的に広げてやり直す
    /// （背景が明るい・星像がぼけたフレームでは星の位置が乱れるため。参考データ test1 0001 で確認）。
    /// </summary>
    public static MatchResult Match(IReadOnlyList<StarMeasurement> reference, IReadOnlyList<StarMeasurement> current, Options? options = null)
    {
        var o = options ?? new Options();
        var r = MatchOnce(reference, current, o);
        if (r.Success) return r;
        foreach (var (tol, n) in new[] { (0.02, 60), (0.035, 80) })
        {
            r = MatchOnce(reference, current, o with { ShapeTolerance = Math.Max(o.ShapeTolerance, tol), BrightStars = Math.Max(o.BrightStars, n) });
            if (r.Success) return r;
        }
        // 最後の手段：平行移動だけを仮定し、明るい星どうしの移動ベクトルの多数決で求める
        return MatchByTranslation(reference, current, o);
    }

    private static MatchResult MatchByTranslation(IReadOnlyList<StarMeasurement> reference, IReadOnlyList<StarMeasurement> current, Options o)
    {
        var rb = reference.OrderByDescending(s => s.Flux).Take(80).ToArray();
        var cb = current.OrderByDescending(s => s.Flux).Take(80).ToArray();
        const double bin = 3.0;
        var votes = new Dictionary<(int, int), int>();
        foreach (var r in rb)
            foreach (var c in cb)
            {
                var key = ((int)Math.Floor((c.X - r.X) / bin), (int)Math.Floor((c.Y - r.Y) / bin));
                votes[key] = votes.GetValueOrDefault(key) + 1;
            }
        // 隣り合うビンもまとめて数える（境界で割れないように）
        (int, int) best = default;
        int bestV = 0;
        foreach (var (k, _) in votes)
        {
            int v = 0;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    v += votes.GetValueOrDefault((k.Item1 + dx, k.Item2 + dy));
            if (v > bestV) { bestV = v; best = k; }
        }
        if (bestV < o.MinMatches) return MatchResult.Failed;
        var tr = new SimilarityTransform(1, 0, (best.Item1 + 0.5) * bin, (best.Item2 + 0.5) * bin);
        List<(StarMeasurement, StarMeasurement)> pairs = new();
        for (int pass = 0; pass < 3; pass++)
        {
            pairs = Pair(reference, current, tr, o.MatchRadiusPx * (pass == 0 ? 3 : pass == 1 ? 2 : 1));
            if (pairs.Count < o.MinMatches) return MatchResult.Failed;
            var ls = LeastSquares(pairs);
            if (ls == null || Math.Abs(ls.Scale - 1) > o.MaxScaleDeviation) return MatchResult.Failed;
            tr = ls;
        }
        pairs = Pair(reference, current, tr, o.MatchRadiusPx);
        // 偶然の一致を避けるため、明るい星の一定数以上が合うことを求める
        if (pairs.Count < Math.Max(o.MinMatches, Math.Min(rb.Length, cb.Length) / 4)) return MatchResult.Failed;
        double rms = Math.Sqrt(pairs.Average(p => { var (x, y) = tr.Apply(p.Item1.X, p.Item1.Y); return Dist2(x, y, p.Item2.X, p.Item2.Y); }));
        return new MatchResult(true, tr, pairs.Count, rms, pairs);
    }

    private static MatchResult MatchOnce(IReadOnlyList<StarMeasurement> reference, IReadOnlyList<StarMeasurement> current, Options o)
    {
        if (reference.Count < 3 || current.Count < 3) return MatchResult.Failed;

        var refB = reference.OrderByDescending(s => s.Flux).Take(o.BrightStars).ToArray();
        var curB = current.OrderByDescending(s => s.Flux).Take(o.BrightStars).ToArray();
        var refT = Triangles(refB, o.Neighbors);
        var curT = Triangles(curB, o.Neighbors);
        if (refT.Count == 0 || curT.Count == 0) return MatchResult.Failed;

        // 形の似た三角形の組 → 頂点の対応に投票
        var votes = new int[refB.Length, curB.Length];
        var curSorted = curT.OrderBy(t => t.R1).ToArray();
        var keys = curSorted.Select(t => t.R1).ToArray();
        foreach (var rt in refT)
        {
            int lo = LowerBound(keys, rt.R1 - o.ShapeTolerance);
            for (int i = lo; i < curSorted.Length && curSorted[i].R1 <= rt.R1 + o.ShapeTolerance; i++)
            {
                var ct = curSorted[i];
                if (Math.Abs(ct.R2 - rt.R2) > o.ShapeTolerance) continue;
                votes[rt.A, ct.A]++;
                votes[rt.B, ct.B]++;
                votes[rt.C, ct.C]++;
            }
        }

        // 各基準星について票の最も多い対応を候補にする
        var cand = new List<(int R, int C, int V)>();
        for (int r = 0; r < refB.Length; r++)
        {
            int best = -1, bv = 0;
            for (int c = 0; c < curB.Length; c++)
                if (votes[r, c] > bv) { bv = votes[r, c]; best = c; }
            if (best >= 0 && bv >= 2) cand.Add((r, best, bv));
        }
        if (cand.Count < 2) return MatchResult.Failed;
        cand.Sort((a, b) => b.V.CompareTo(a.V));
        cand = cand.Take(25).ToList();

        // RANSAC：2 組の対応から相似変換を作り、ほかの候補がどれだけ合うかで選ぶ
        SimilarityTransform? best2 = null;
        int bestInliers = 0;
        for (int i = 0; i < cand.Count; i++)
            for (int j = i + 1; j < cand.Count; j++)
            {
                var t = FromTwo(refB[cand[i].R], refB[cand[j].R], curB[cand[i].C], curB[cand[j].C]);
                if (t == null || Math.Abs(t.Scale - 1) > o.MaxScaleDeviation) continue;
                int inl = 0;
                foreach (var c in cand)
                {
                    var (x, y) = t.Apply(refB[c.R].X, refB[c.R].Y);
                    if (Dist2(x, y, curB[c.C].X, curB[c.C].Y) <= o.MatchRadiusPx * o.MatchRadiusPx) inl++;
                }
                if (inl > bestInliers) { bestInliers = inl; best2 = t; }
            }
        if (best2 == null || bestInliers < 3) return MatchResult.Failed;

        // 全部の星で対応を取り直し、最小二乗で仕上げる（2 回）
        var tr = best2;
        List<(StarMeasurement, StarMeasurement)> pairs = new();
        for (int pass = 0; pass < 2; pass++)
        {
            pairs = Pair(reference, current, tr, o.MatchRadiusPx * (pass == 0 ? 2 : 1));
            if (pairs.Count < o.MinMatches) return MatchResult.Failed;
            tr = LeastSquares(pairs) ?? tr;
        }
        pairs = Pair(reference, current, tr, o.MatchRadiusPx);
        if (pairs.Count < o.MinMatches) return MatchResult.Failed;
        double rms = Math.Sqrt(pairs.Average(p => { var (x, y) = tr.Apply(p.Item1.X, p.Item1.Y); return Dist2(x, y, p.Item2.X, p.Item2.Y); }));
        return new MatchResult(true, tr, pairs.Count, rms, pairs);
    }

    private static List<Tri> Triangles(StarMeasurement[] s, int k)
    {
        var set = new HashSet<(int, int, int)>();
        var list = new List<Tri>();
        for (int i = 0; i < s.Length; i++)
        {
            var nn = Enumerable.Range(0, s.Length).Where(j => j != i)
                .OrderBy(j => Dist2(s[i].X, s[i].Y, s[j].X, s[j].Y)).Take(k).ToArray();
            for (int a = 0; a < nn.Length; a++)
                for (int b = a + 1; b < nn.Length; b++)
                {
                    var ids = new[] { i, nn[a], nn[b] };
                    Array.Sort(ids);
                    if (!set.Add((ids[0], ids[1], ids[2]))) continue;
                    var t = MakeTri(s, ids[0], ids[1], ids[2]);
                    if (t != null) list.Add(t.Value);
                }
        }
        return list;
    }

    /// <summary>
    /// 三角形の頂点を「向かいの辺の長さ」の順に並べ、形を (中の辺/最長辺, 最短辺/最長辺) で表す。
    /// 頂点 A は最短辺の向かい、C は最長辺の向かい。
    /// </summary>
    private static Tri? MakeTri(StarMeasurement[] s, int i, int j, int k)
    {
        double dij = Math.Sqrt(Dist2(s[i].X, s[i].Y, s[j].X, s[j].Y));
        double djk = Math.Sqrt(Dist2(s[j].X, s[j].Y, s[k].X, s[k].Y));
        double dki = Math.Sqrt(Dist2(s[k].X, s[k].Y, s[i].X, s[i].Y));
        // 各頂点の向かいの辺：i ↔ djk、j ↔ dki、k ↔ dij
        var v = new[] { (Id: i, Opp: djk), (Id: j, Opp: dki), (Id: k, Opp: dij) }.OrderBy(t => t.Opp).ToArray();
        double longest = v[2].Opp;
        if (longest < 8 || v[0].Opp / longest < 0.15) return null;   // 小さすぎる・つぶれた三角形は形が不安定
        return new Tri(v[0].Id, v[1].Id, v[2].Id, v[1].Opp / longest, v[0].Opp / longest);
    }

    private static SimilarityTransform? FromTwo(StarMeasurement r1, StarMeasurement r2, StarMeasurement c1, StarMeasurement c2)
    {
        double rx = r2.X - r1.X, ry = r2.Y - r1.Y, cx = c2.X - c1.X, cy = c2.Y - c1.Y;
        double rl = Math.Sqrt(rx * rx + ry * ry), cl = Math.Sqrt(cx * cx + cy * cy);
        if (rl < 5) return null;
        double scale = cl / rl;
        double rot = Math.Atan2(cy, cx) - Math.Atan2(ry, rx);
        double c = Math.Cos(rot) * scale, s = Math.Sin(rot) * scale;
        double dx = c1.X - (c * r1.X - s * r1.Y), dy = c1.Y - (s * r1.X + c * r1.Y);
        return new SimilarityTransform(scale, rot, dx, dy);
    }

    private static List<(StarMeasurement, StarMeasurement)> Pair(IReadOnlyList<StarMeasurement> reference, IReadOnlyList<StarMeasurement> current, SimilarityTransform t, double radius)
    {
        var pairs = new List<(StarMeasurement, StarMeasurement)>();
        var used = new HashSet<int>();
        double r2 = radius * radius;
        foreach (var rs in reference)
        {
            var (x, y) = t.Apply(rs.X, rs.Y);
            int best = -1;
            double bd = r2;
            for (int i = 0; i < current.Count; i++)
            {
                if (used.Contains(i)) continue;
                double d = Dist2(x, y, current[i].X, current[i].Y);
                if (d <= bd) { bd = d; best = i; }
            }
            if (best >= 0) { used.Add(best); pairs.Add((rs, current[best])); }
        }
        return pairs;
    }

    /// <summary>対応する点の組から相似変換を最小二乗で求める（x' = a·x − b·y + tx、y' = b·x + a·y + ty）。</summary>
    private static SimilarityTransform? LeastSquares(List<(StarMeasurement R, StarMeasurement C)> pairs)
    {
        int n = pairs.Count;
        if (n < 2) return null;
        double mx = pairs.Average(p => p.R.X), my = pairs.Average(p => p.R.Y);
        double ux = pairs.Average(p => p.C.X), uy = pairs.Average(p => p.C.Y);
        double sxx = 0, sab = 0, sba = 0;
        foreach (var (r, c) in pairs)
        {
            double x = r.X - mx, y = r.Y - my, u = c.X - ux, v = c.Y - uy;
            sxx += x * x + y * y;
            sab += x * u + y * v;
            sba += x * v - y * u;
        }
        if (sxx <= 0) return null;
        double a = sab / sxx, b = sba / sxx;
        double scale = Math.Sqrt(a * a + b * b), rot = Math.Atan2(b, a);
        double tx = ux - (a * mx - b * my), ty = uy - (b * mx + a * my);
        return new SimilarityTransform(scale, rot, tx, ty);
    }

    private static int LowerBound(double[] a, double v)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi) { int m = (lo + hi) / 2; if (a[m] < v) lo = m + 1; else hi = m; }
        return lo;
    }

    private static double Dist2(double x1, double y1, double x2, double y2) => (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2);
}
