namespace AstroPhotoChecker.Core.Analysis;

/// <summary>
/// 楕円 Moffat 関数のフィット（レーベンバーグ・マルカート法）。
/// I(x,y) = B + A·(1 + Q)^(−β)、Q = (u/αx)² + (v/αy)²（u,v は角度 θ だけ回した座標）。
/// </summary>
public static class MoffatFitter
{
    public sealed record Fit(double X, double Y, double AlphaMajor, double AlphaMinor, double ThetaImageRad, double Beta, double Amplitude, double Background, double RelResidual)
    {
        private double K => 2 * Math.Sqrt(Math.Pow(2, 1 / Beta) - 1);
        public double FwhmMajor => AlphaMajor * K;
        public double FwhmMinor => AlphaMinor * K;
    }

    private const int NP = 8;   // x0, y0, ln αx, ln αy, θ, ln(β−1), A, B

    /// <param name="res">背景を引いた画像。</param>
    /// <param name="init">モーメントによる初期値（σ と画像座標の角度）。</param>
    public static Fit? FitStar(float[] res, int w, int h, double cx, double cy, double sigmaMajor, double sigmaMinor, double thetaImageRad, int radius)
    {
        int x0 = (int)Math.Round(cx) - radius, x1 = (int)Math.Round(cx) + radius;
        int y0 = (int)Math.Round(cy) - radius, y1 = (int)Math.Round(cy) + radius;
        if (x0 < 0 || y0 < 0 || x1 >= w || y1 >= h) return null;

        var xs = new List<double>(); var ys = new List<double>(); var vs = new List<double>();
        double peak = double.MinValue;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                double dx = x - cx, dy = y - cy;
                if (dx * dx + dy * dy > radius * radius) continue;
                double v = res[y * w + x];
                xs.Add(x); ys.Add(y); vs.Add(v);
                if (v > peak) peak = v;
            }
        int n = vs.Count;
        if (n < 15 || peak <= 0) return null;

        const double beta0 = 3.0;
        double k0 = 2 * Math.Sqrt(Math.Pow(2, 1 / beta0) - 1);
        var p = new double[NP]
        {
            cx, cy,
            Math.Log(Math.Max(0.3, sigmaMajor * 2.3548 / k0)),
            Math.Log(Math.Max(0.3, sigmaMinor * 2.3548 / k0)),
            thetaImageRad,
            Math.Log(beta0 - 1),
            peak, 0,
        };

        double lambda = 1e-2;
        var J = new double[n, NP];
        var r = new double[n];
        double cost = Residuals(p, xs, ys, vs, r);
        for (int it = 0; it < 60; it++)
        {
            Jacobian(p, xs, ys, J);
            var JtJ = new double[NP, NP];
            var Jtr = new double[NP];
            for (int i = 0; i < n; i++)
                for (int a = 0; a < NP; a++)
                {
                    Jtr[a] += J[i, a] * r[i];
                    for (int b = a; b < NP; b++) JtJ[a, b] += J[i, a] * J[i, b];
                }
            for (int a = 0; a < NP; a++) for (int b = 0; b < a; b++) JtJ[a, b] = JtJ[b, a];

            bool improved = false;
            for (int tries = 0; tries < 10; tries++)
            {
                var A = (double[,])JtJ.Clone();
                for (int a = 0; a < NP; a++) A[a, a] *= 1 + lambda;
                var delta = Solve(A, Jtr);
                if (delta == null) { lambda *= 10; continue; }
                var np = new double[NP];
                for (int a = 0; a < NP; a++) np[a] = p[a] + delta[a];
                // 不自然な値を避ける
                np[5] = Math.Clamp(np[5], Math.Log(0.3), Math.Log(15));
                np[2] = Math.Clamp(np[2], Math.Log(0.2), Math.Log(radius));
                np[3] = Math.Clamp(np[3], Math.Log(0.2), Math.Log(radius));
                var nr = new double[n];
                double nc = Residuals(np, xs, ys, vs, nr);
                if (nc < cost)
                {
                    double rel = (cost - nc) / cost;
                    p = np; r = nr; cost = nc;
                    lambda = Math.Max(1e-7, lambda / 10);
                    improved = true;
                    if (rel < 1e-7) it = 1000;
                    break;
                }
                lambda *= 10;
            }
            if (!improved) break;
        }

        if (Math.Abs(p[0] - cx) > radius / 2.0 || Math.Abs(p[1] - cy) > radius / 2.0 || p[6] <= 0) return null;

        double ax = Math.Exp(p[2]), ay = Math.Exp(p[3]), th = p[4];
        if (ay > ax) { (ax, ay) = (ay, ax); th += Math.PI / 2; }
        th = Math.IEEERemainder(th, Math.PI);   // −π/2〜π/2
        double ss = 0;
        foreach (var v in vs) ss += v * v;
        return new Fit(p[0], p[1], ax, ay, th, 1 + Math.Exp(p[5]), p[6], p[7], Math.Sqrt(cost / Math.Max(ss, 1e-12)));
    }

    private static double Model(double[] p, double x, double y)
    {
        double dx = x - p[0], dy = y - p[1];
        double c = Math.Cos(p[4]), s = Math.Sin(p[4]);
        double u = c * dx + s * dy, v = -s * dx + c * dy;
        double ax = Math.Exp(p[2]), ay = Math.Exp(p[3]);
        double q = u * u / (ax * ax) + v * v / (ay * ay);
        double beta = 1 + Math.Exp(p[5]);
        return p[7] + p[6] * Math.Pow(1 + q, -beta);
    }

    private static double Residuals(double[] p, List<double> xs, List<double> ys, List<double> vs, double[] r)
    {
        double c = 0;
        for (int i = 0; i < vs.Count; i++)
        {
            r[i] = vs[i] - Model(p, xs[i], ys[i]);
            c += r[i] * r[i];
        }
        return c;
    }

    private static void Jacobian(double[] p, List<double> xs, List<double> ys, double[,] J)
    {
        double c = Math.Cos(p[4]), s = Math.Sin(p[4]);
        double ax = Math.Exp(p[2]), ay = Math.Exp(p[3]);
        double beta = 1 + Math.Exp(p[5]);
        double A = p[6];
        for (int i = 0; i < xs.Count; i++)
        {
            double dx = xs[i] - p[0], dy = ys[i] - p[1];
            double u = c * dx + s * dy, v = -s * dx + c * dy;
            double q = u * u / (ax * ax) + v * v / (ay * ay);
            double base1 = 1 + q;
            double f = Math.Pow(base1, -beta);
            double dfdq = -beta * f / base1;
            // q の各パラメータでの微分
            double du_dx0 = -c, du_dy0 = -s, dv_dx0 = s, dv_dy0 = -c;
            double dq_du = 2 * u / (ax * ax), dq_dv = 2 * v / (ay * ay);
            double dq_dx0 = dq_du * du_dx0 + dq_dv * dv_dx0;
            double dq_dy0 = dq_du * du_dy0 + dq_dv * dv_dy0;
            double dq_dlax = -2 * u * u / (ax * ax);
            double dq_dlay = -2 * v * v / (ay * ay);
            double du_dth = -s * dx + c * dy, dv_dth = -c * dx - s * dy;
            double dq_dth = dq_du * du_dth + dq_dv * dv_dth;
            // 残差 = 値 − モデル なので、ヤコビアンはモデルの微分（符号は解くときに合わせる）
            J[i, 0] = A * dfdq * dq_dx0;
            J[i, 1] = A * dfdq * dq_dy0;
            J[i, 2] = A * dfdq * dq_dlax;
            J[i, 3] = A * dfdq * dq_dlay;
            J[i, 4] = A * dfdq * dq_dth;
            J[i, 5] = A * f * (-Math.Log(base1)) * (beta - 1);
            J[i, 6] = f;
            J[i, 7] = 1;
        }
    }

    /// <summary>A·x = b をガウスの消去法で解く（部分ピボット）。</summary>
    private static double[]? Solve(double[,] A, double[] b)
    {
        int n = b.Length;
        var M = (double[,])A.Clone();
        var x = (double[])b.Clone();
        for (int col = 0; col < n; col++)
        {
            int piv = col;
            for (int r = col + 1; r < n; r++) if (Math.Abs(M[r, col]) > Math.Abs(M[piv, col])) piv = r;
            if (Math.Abs(M[piv, col]) < 1e-15) return null;
            if (piv != col)
            {
                for (int k = 0; k < n; k++) (M[col, k], M[piv, k]) = (M[piv, k], M[col, k]);
                (x[col], x[piv]) = (x[piv], x[col]);
            }
            for (int r = col + 1; r < n; r++)
            {
                double f = M[r, col] / M[col, col];
                for (int k = col; k < n; k++) M[r, k] -= f * M[col, k];
                x[r] -= f * x[col];
            }
        }
        for (int r = n - 1; r >= 0; r--)
        {
            double s = x[r];
            for (int k = r + 1; k < n; k++) s -= M[r, k] * x[k];
            x[r] = s / M[r, r];
        }
        return x;
    }
}
