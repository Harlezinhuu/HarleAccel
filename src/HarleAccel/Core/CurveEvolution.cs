// HarleAccel — Criado por Harle. (c) 2026.
// Pode modificar e redistribuir mantendo os creditos e deixando claro que e baseado no HarleAccel. Ver LICENSE.
// https://github.com/Harlezinhuu/HarleAccel

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HarleAccel.Core
{
    // ====================================================================== dados salvos

    /// <summary>Contagem dos flicks: depois do flick, a mão voltou (passou), continuou (faltou) ou parou (direto).</summary>
    public sealed class FlickStats
    {
        public int Over { get; set; }
        public int Under { get; set; }
        public int Direct { get; set; }
        public int Unknown { get; set; }
        /// <summary>Pico de velocidade da mão em cada flick (cm/s), para saber onde a curva trabalha.</summary>
        public List<double> Peaks { get; set; } = new();

        public int Classified => Over + Under + Direct;

        public void Add(FlickStats o)
        {
            Over += o.Over; Under += o.Under; Direct += o.Direct; Unknown += o.Unknown;
            Peaks.AddRange(o.Peaks);
            if (Peaks.Count > 600) Peaks.RemoveRange(0, Peaks.Count - 600);
        }

        public double MedianPeak() =>
            Peaks.Count == 0 ? 60 : Peaks.OrderBy(p => p).ElementAt(Peaks.Count / 2);
    }

    public sealed class EvolveProposal
    {
        public DateTime Date { get; set; } = DateTime.Now;
        public int Dir { get; set; }          // -1 diminui, +1 aumenta
        public double Factor { get; set; }    // multiplica o "excesso" da curva (o que passa de 1x)
        public double RefSpeed { get; set; }  // cm/s dos flicks típicos
        public double MultBefore { get; set; }
        public double MultAfter { get; set; }
        public int Over { get; set; }
        public int Under { get; set; }
        public int Direct { get; set; }
        public AccelProfile Before { get; set; } = new();
        public AccelProfile After { get; set; } = new();
    }

    public sealed class EvolveStep
    {
        public DateTime Date { get; set; } = DateTime.Now;
        /// <summary>aplicado | recusado | equilibrado | desfeito</summary>
        public string Kind { get; set; } = "";
        public int Dir { get; set; }
        public double MultBefore { get; set; }
        public double MultAfter { get; set; }
        public int Over { get; set; }
        public int Under { get; set; }
        public int Direct { get; set; }
        public AccelProfile? Before { get; set; }
    }

    public sealed class EvolveState
    {
        public bool Enabled { get; set; }
        /// <summary>Tamanho do próximo ajuste (fração do excesso). Diminui quando a direção inverte.</summary>
        public double Step { get; set; } = CurveEvolution.StartStep;
        public int LastDir { get; set; }
        public int BalancedStreak { get; set; }
        public bool Stable { get; set; }

        /// <summary>Dados acumulados desde a última decisão (só valem para a curva <see cref="PendingCurveKey"/>).</summary>
        public FlickStats Pending { get; set; } = new();
        public string PendingCurveKey { get; set; } = "";
        public int Sessions { get; set; }
        public double PlaySeconds { get; set; }

        public FlickStats? LastSession { get; set; }
        public string? LastSessionGame { get; set; }
        public DateTime? LastSessionDate { get; set; }

        public EvolveProposal? Proposal { get; set; }
        public List<EvolveStep> Steps { get; set; } = new();
    }

    // ====================================================================== lógica (pura, testável)

    public static class CurveEvolution
    {
        public const double StartStep = 0.12;   // ~3–4% de sens nos flicks com uma curva típica
        public const double MinStep = 0.03;
        public const int MinFlicks = 100;       // flicks classificados antes de sugerir qualquer coisa

        // parâmetros do analisador
        public const double FlickCmS = 40;      // pico mínimo para contar como flick
        const double Gap = 0.035;               // buraco no movimento que separa trechos
        const double Window = 0.35;             // tempo olhando a correção depois do flick

        /// <summary>
        /// Lê os flicks gravados numa partida e classifica a correção logo depois de cada um.
        /// Não sabemos onde estava o inimigo, então é estatística: precisa de muitos flicks.
        /// </summary>
        public static FlickStats Analyze(IReadOnlyList<MoveBin> bins, int dpi, AccelProfile? curve)
        {
            var st = new FlickStats();
            int n = bins.Count;
            if (n == 0) return st;

            var v = new double[n];
            for (int i = 0; i < n; i++)
            {
                double counts = Math.Sqrt((double)bins[i].Dx * bins[i].Dx + (double)bins[i].Dy * bins[i].Dy);
                v[i] = counts <= 0 ? 0 : ProfileAnalyzer.HandSpeed(counts, Math.Max(1, dpi), curve);
            }

            int k0 = 0;
            while (k0 < n)
            {
                if (v[k0] < 2) { k0++; continue; }

                // trecho contínuo de movimento
                int s = k0, peak = k0, e = k0;
                while (e + 1 < n && bins[e + 1].T - bins[e].T <= Gap && v[e + 1] >= 2)
                {
                    e++;
                    if (v[e] > v[peak]) peak = e;
                }
                k0 = e + 1;
                if (v[peak] < FlickCmS) continue;

                // fim do movimento principal: a mão quase parou (10% do pico)
                int settle = e;
                for (int k = peak + 1; k <= e; k++)
                    if (v[k] < 0.1 * v[peak]) { settle = k; break; }

                double dX = 0, dY = 0;
                for (int k = s; k <= settle; k++) { dX += bins[k].Dx; dY += bins[k].Dy; }
                double d2 = dX * dX + dY * dY;
                if (d2 < 1) continue;

                // correção: o que a mão faz nos próximos 350 ms
                double cX = 0, cY = 0, maxV = 0;
                double tEnd = bins[settle].T + Window;
                for (int k = settle + 1; k < n && bins[k].T <= tEnd; k++)
                {
                    cX += bins[k].Dx;
                    cY += bins[k].Dy;
                    maxV = Math.Max(maxV, v[k]);
                }

                st.Peaks.Add(v[peak]);

                // outro flick logo em seguida = mudou de alvo, não é correção
                if (maxV >= Math.Max(FlickCmS, 0.6 * v[peak])) { st.Unknown++; continue; }

                // se o trecho acabou (a mão parou), a velocidade no fim é zero
                double vSettle = settle == e ? 0 : v[settle];
                double r = Math.Sqrt(cX * cX + cY * cY) / Math.Sqrt(d2);
                if (r < 0.03) { st.Direct++; continue; }
                if (r > 0.5) { st.Unknown++; continue; }

                double proj = (cX * dX + cY * dY) / d2;
                if (proj <= -0.03) st.Over++;
                // "faltou" só conta se a mão acelerou de novo (não só o finalzinho do próprio flick)
                else if (proj >= 0.03 && maxV >= Math.Max(4, 2 * vSettle)) st.Under++;
                else st.Direct++;
            }
            return st;
        }

        /// <summary>
        /// -1 = diminuir a aceleração (passa do ponto), +1 = aumentar (falta), 0 = equilibrado.
        /// null = ainda não tem flicks suficientes. Só decide se a diferença for maior que o ruído.
        /// </summary>
        public static int? Decide(int over, int under, int direct)
        {
            int n = over + under + direct;
            if (n < MinFlicks) return null;
            int diff = over - under;
            double noise = 2 * Math.Sqrt(Math.Max(1, over + under));
            if (Math.Abs(diff) > noise && Math.Abs(diff) >= 0.08 * n) return diff > 0 ? -1 : +1;
            return 0;
        }

        public static bool Supported(AccelProfile? p) =>
            p != null && p.X.Style is CurveStyle.Linear or CurveStyle.Natural or CurveStyle.Custom;

        /// <summary>Chave da curva (para saber se os dados acumulados ainda valem).</summary>
        public static string CurveKey(AccelProfile? p)
        {
            if (p == null) return "";
            var c = p.Clone();
            c.Name = "";
            c.Dpi = 0;
            var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(c)));
            return Convert.ToHexString(bytes)[..16];
        }

        /// <summary>
        /// Escala a parte acelerada da curva por <paramref name="k"/>: o que passa de 1x fica k vezes maior.
        /// A faixa lenta (1x, a sua sens base) não muda. Retorna null se a curva não é suportada.
        /// </summary>
        public static AccelProfile? Scale(AccelProfile p, double k, double refCmS)
        {
            if (!Supported(p)) return null;
            var q = p.Clone();
            q.X = ScaleAxis(q.X, k, refCmS);
            if (q.SeparateY && q.Y.Style is CurveStyle.Linear or CurveStyle.Natural or CurveStyle.Custom)
                q.Y = ScaleAxis(q.Y, k, refCmS);
            return q;
        }

        static AxisCurve ScaleAxis(AxisCurve a, double k, double refCmS)
        {
            var c = a.Clone();
            switch (a.Style)
            {
                case CurveStyle.Natural:
                    c.Limit = Math.Clamp(1 + (a.Limit - 1) * k, 1.01, 4);
                    return c;

                case CurveStyle.Custom:
                    c.SetPoints(a.GetPoints().Select(pt => (pt.CmS, Math.Clamp(1 + (pt.Mult - 1) * k, 0.05, 4))));
                    return c;

                case CurveStyle.Linear:
                {
                    bool outCap = a.CapMode is "output" or "in_out";
                    if (outCap) c.CapY = Math.Clamp(1 + (a.CapY - 1) * k, 1.01, 4);
                    double m = CurveMath.MultiplierAtCmS(a, refCmS);
                    bool atCap = outCap && m >= a.CapY - 1e-3;
                    if (double.IsNaN(m) || m <= 1.0005 || atCap)
                    {
                        c.Acceleration = a.Acceleration * k;
                        return c;
                    }
                    // acha a aceleração que deixa o excesso na velocidade dos flicks exatamente k vezes maior
                    double target = 1 + (m - 1) * k;
                    double lo = a.Acceleration * 0.1, hi = a.Acceleration * 10;
                    for (int i = 0; i < 60; i++)
                    {
                        double mid = Math.Sqrt(lo * hi);
                        c.Acceleration = mid;
                        double mm = CurveMath.MultiplierAtCmS(c, refCmS);
                        if (double.IsNaN(mm)) break;
                        if (mm < target) lo = mid; else hi = mid;
                    }
                    c.Acceleration = Math.Sqrt(lo * hi);
                    return c;
                }
            }
            return c;
        }

        public static double Mult(AccelProfile p, double cmS) => p.MultX(cmS);

        /// <summary>Próximo tamanho de passo depois de um ajuste aplicado.</summary>
        public static double NextStep(double step, int lastDir, int dir) =>
            lastDir != 0 && dir == -lastDir ? Math.Max(MinStep, step / 2) : step;

        public static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    }
}
