// HarleAccel — Criado por Harle. (c) 2026.
// Pode modificar e redistribuir mantendo os creditos e deixando claro que e baseado no HarleAccel. Ver LICENSE.
// https://github.com/Harlezinhuu/HarleAccel

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;

namespace HarleAccel.Core
{
    // ====================================================================== gravação em segundo plano

    /// <summary>
    /// Grava o mouse enquanto o jogo está em foco (cursor escondido), em janelas de 10 ms,
    /// e analisa em pedaços para não acumular memória em partidas longas.
    /// </summary>
    public sealed class EvolveRecorder : IDisposable
    {
        readonly RawMouseListener _listener;
        readonly DispatcherTimer _timer;
        readonly int _dpi;
        readonly AccelProfile? _curve;
        readonly long _t0;
        readonly List<MoveBin> _bins = new();
        long _curIndex = -1;
        int _curDx, _curDy;
        int _ticks;
        bool _stopped;

        public bool InGame { get; private set; }
        public double ActiveSeconds { get; private set; }
        public FlickStats Stats { get; } = new();

        public EvolveRecorder(int dpi, AccelProfile? curve)
        {
            _dpi = Math.Max(1, dpi);
            _curve = curve?.Clone();
            _t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _listener = new RawMouseListener();
            _listener.Moved += OnMove;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += (_, _) =>
            {
                InGame = RawMouseListener.IsLikelyInGame();
                if (InGame) ActiveSeconds += 0.25;
                if (++_ticks % 120 == 0) AnalyzeChunk(false); // a cada 30 s
            };
            _timer.Start();
        }

        void OnMove(int dx, int dy, long ts)
        {
            if (!InGame || _stopped) return;
            double t = (ts - _t0) / RawMouseListener.TicksPerSecond;
            long index = (long)Math.Floor(t / ProfileAnalyzer.BinSeconds);
            if (index != _curIndex) Flush(index);
            _curDx += dx;
            _curDy += dy;
        }

        void Flush(long newIndex)
        {
            if (_curIndex >= 0 && (_curDx != 0 || _curDy != 0))
                _bins.Add(new MoveBin(_curIndex * ProfileAnalyzer.BinSeconds, _curDx, _curDy));
            _curIndex = newIndex;
            _curDx = _curDy = 0;
        }

        /// <summary>Analisa o que já dá para analisar: corta num momento em que a mão ficou parada.</summary>
        void AnalyzeChunk(bool final)
        {
            if (final) Flush(-1);
            if (_bins.Count == 0) return;
            int cut = _bins.Count - 1;
            if (!final)
            {
                cut = -1;
                for (int i = _bins.Count - 2; i >= 0; i--)
                    if (_bins[i + 1].T - _bins[i].T >= 0.5) { cut = i; break; }
                if (cut < 0) return;
            }
            Stats.Add(CurveEvolution.Analyze(_bins.GetRange(0, cut + 1), _dpi, _curve));
            _bins.RemoveRange(0, cut + 1);
        }

        public FlickStats Stop()
        {
            if (!_stopped)
            {
                _stopped = true;
                _timer.Stop();
                _listener.Moved -= OnMove;
                AnalyzeChunk(true);
            }
            return Stats;
        }

        public void Dispose()
        {
            Stop();
            _listener.Dispose();
        }
    }

    // ====================================================================== serviço (liga tudo)

    /// <summary>
    /// "Curva que evolui": grava enquanto você joga e, quando o jogo fecha, decide se propõe um ajuste.
    /// Nunca muda nada sozinha e nunca durante a partida.
    /// </summary>
    public static class EvolveService
    {
        static EvolveRecorder? _rec;
        static string? _game;

        public static event Action? Changed;
        public static bool Recording => _rec != null;
        public static string? RecordingGame => _rec != null ? _game : null;
        public static bool RecordingInGame => _rec?.InGame == true;
        public static int LiveFlicks => _rec?.Stats.Classified ?? 0;

        static EvolveState S => AppState.Current.Evolve;

        /// <summary>Chamado quando o jogo aberto muda (null = nenhum jogo).</summary>
        public static void OnGameChanged(string? game)
        {
            if (_rec != null) EndSession();
            if (game == null || !S.Enabled) { Changed?.Invoke(); return; }

            var st = AppState.Current;
            var curve = DriverService.IsDriverActive ? st.Applied : null;
            if (!CurveEvolution.Supported(curve)) { Changed?.Invoke(); return; }
            try
            {
                _rec = new EvolveRecorder(st.Dpi, curve);
                _game = game;
            }
            catch (Exception ex)
            {
                CrashLog.Write(ex, "evolve-start");
                _rec = null;
            }
            Changed?.Invoke();
        }

        /// <summary>Fecha a sessão atual (jogo fechou ou o app está fechando).</summary>
        public static void EndSession()
        {
            var rec = _rec;
            if (rec == null) return;
            _rec = null;
            FlickStats got;
            double secs;
            try { got = rec.Stop(); secs = rec.ActiveSeconds; }
            catch (Exception ex) { CrashLog.Write(ex, "evolve-stop"); return; }
            finally { rec.Dispose(); }

            if (secs < 60 || got.Classified + got.Unknown == 0) { Changed?.Invoke(); return; } // abriu e fechou

            var st = AppState.Current;
            string key = CurveEvolution.CurveKey(st.Applied);
            if (S.PendingCurveKey != key)
            {
                // a curva mudou por fora: os dados antigos não valem para a curva nova
                S.Pending = new FlickStats();
                S.PendingCurveKey = key;
            }
            S.Pending.Add(got);
            S.Sessions++;
            S.PlaySeconds += secs;
            S.LastSession = got;
            S.LastSessionGame = _game;
            S.LastSessionDate = DateTime.Now;
            TryDecide();
            AppState.Save();
            Changed?.Invoke();
        }

        /// <summary>Com dados suficientes: cria uma proposta, ou registra que está equilibrado.</summary>
        public static void TryDecide()
        {
            if (S.Proposal != null) return;
            var p = S.Pending;
            int? dir = CurveEvolution.Decide(p.Over, p.Under, p.Direct);
            if (dir == null) return;

            var cur = AppState.Current.Applied;
            if (dir == 0)
            {
                S.BalancedStreak++;
                if (S.BalancedStreak >= 2) S.Stable = true;
                double m = cur != null ? cur.MultX(p.MedianPeak()) : 1;
                AddStep(new EvolveStep { Kind = "equilibrado", MultBefore = m, MultAfter = m, Over = p.Over, Under = p.Under, Direct = p.Direct });
                ResetPending();
                return;
            }
            if (cur == null || !CurveEvolution.Supported(cur)) return;

            double refCmS = Math.Clamp(p.MedianPeak(), 30, 200);
            double k = 1 + dir.Value * S.Step;
            var after = CurveEvolution.Scale(cur, k, refCmS);
            if (after == null) return;
            after.Name = "Curva que evolui";
            S.Stable = false;
            S.Proposal = new EvolveProposal
            {
                Dir = dir.Value,
                Factor = k,
                RefSpeed = refCmS,
                MultBefore = cur.MultX(refCmS),
                MultAfter = after.MultX(refCmS),
                Over = p.Over, Under = p.Under, Direct = p.Direct,
                Before = cur.Clone(),
                After = after,
            };
        }

        public static async System.Threading.Tasks.Task<(bool Ok, string Msg)> AcceptAsync()
        {
            var pr = S.Proposal;
            if (pr == null) return (false, "Não tem proposta agora.");
            var st = AppState.Current;
            if (CurveEvolution.CurveKey(st.Applied) != CurveEvolution.CurveKey(pr.Before))
            {
                S.Proposal = null;
                ResetPending();
                AppState.Save();
                Changed?.Invoke();
                return (false, "A sua curva mudou depois dessa proposta, então ela foi descartada. Os próximos jogos geram uma nova.");
            }
            var p = pr.After.Clone();
            p.Dpi = st.Dpi;
            var (ok, msg) = await DriverService.ApplyAsync(p);
            if (!ok) return (false, msg);

            st.Applied = p.Clone();
            st.Profile = p.Clone();
            st.AddHistory($"Curva que evolui: {(pr.Dir < 0 ? "menos" : "mais")} aceleração nos flicks ({CurveEvolution.F(pr.MultBefore, "0.00")}x → {CurveEvolution.F(pr.MultAfter, "0.00")}x)", p);
            S.Step = CurveEvolution.NextStep(S.Step, S.LastDir, pr.Dir);
            S.LastDir = pr.Dir;
            S.BalancedStreak = 0;
            AddStep(new EvolveStep { Kind = "aplicado", Dir = pr.Dir, MultBefore = pr.MultBefore, MultAfter = pr.MultAfter, Over = pr.Over, Under = pr.Under, Direct = pr.Direct, Before = pr.Before.Clone() });
            S.Proposal = null;
            ResetPending();
            AppState.Save();
            Changed?.Invoke();
            return (true, "Ajuste aplicado! Jogue normalmente: os próximos jogos dizem se foi na direção certa.");
        }

        public static void Reject()
        {
            var pr = S.Proposal;
            if (pr == null) return;
            // você discordou: o próximo passo fica menor
            S.Step = Math.Max(CurveEvolution.MinStep, S.Step / 2);
            AddStep(new EvolveStep { Kind = "recusado", Dir = pr.Dir, MultBefore = pr.MultBefore, MultAfter = pr.MultAfter, Over = pr.Over, Under = pr.Under, Direct = pr.Direct });
            S.Proposal = null;
            ResetPending();
            AppState.Save();
            Changed?.Invoke();
        }

        public static EvolveStep? LastApplied => S.Steps.LastOrDefault(x => x.Kind == "aplicado" && x.Before != null);

        public static async System.Threading.Tasks.Task<(bool Ok, string Msg)> UndoLastAsync()
        {
            var step = LastApplied;
            if (step?.Before == null) return (false, "Nada para desfazer.");
            var st = AppState.Current;
            var p = step.Before.Clone();
            p.Dpi = st.Dpi;
            var (ok, msg) = await DriverService.ApplyAsync(p);
            if (!ok) return (false, msg);
            st.Applied = p.Clone();
            st.Profile = p.Clone();
            st.AddHistory("Curva que evolui: ajuste desfeito", p);
            step.Kind = "desfeito";
            S.LastDir = 0;
            S.Step = Math.Max(CurveEvolution.MinStep, S.Step / 2);
            S.Proposal = null;
            ResetPending();
            AppState.Save();
            Changed?.Invoke();
            return (true, "Voltou para a curva de antes do último ajuste.");
        }

        public static void ResetLearning()
        {
            bool on = S.Enabled;
            var steps = S.Steps;
            AppState.Current.Evolve = new EvolveState { Enabled = on, Steps = steps };
            AppState.Current.Evolve.PendingCurveKey = CurveEvolution.CurveKey(AppState.Current.Applied);
            AppState.Save();
            Changed?.Invoke();
        }

        static void ResetPending()
        {
            S.Pending = new FlickStats();
            S.PendingCurveKey = CurveEvolution.CurveKey(AppState.Current.Applied);
        }

        static void AddStep(EvolveStep s)
        {
            S.Steps.Add(s);
            if (S.Steps.Count > 40) S.Steps.RemoveRange(0, S.Steps.Count - 40);
        }
    }
}
