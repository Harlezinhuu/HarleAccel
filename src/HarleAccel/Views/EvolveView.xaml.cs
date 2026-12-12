// HarleAccel — Criado por Harle. (c) 2026.
// Pode modificar e redistribuir mantendo os creditos e deixando claro que e baseado no HarleAccel. Ver LICENSE.
// https://github.com/Harlezinhuu/HarleAccel

using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using HarleAccel.Core;

namespace HarleAccel.Views
{
    public partial class EvolveView : UserControl, IRefreshable
    {
        readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromSeconds(1) };

        public EvolveView()
        {
            InitializeComponent();
            _live.Tick += (_, _) => UpdateLive();
            Loaded += (_, _) => { EvolveService.Changed += OnChanged; _live.Start(); };
            Unloaded += (_, _) => { EvolveService.Changed -= OnChanged; _live.Stop(); };
        }

        void OnChanged() => Dispatcher.BeginInvoke(new Action(Refresh));

        static EvolveState S => AppState.Current.Evolve;

        static string P(double v) => CurveEvolution.F(v, "0.00");

        public void Refresh()
        {
            var st = AppState.Current;
            bool supported = CurveEvolution.Supported(st.Applied);
            bool driver = DriverService.IsDriverActive;

            ToggleBtn.Content = S.Enabled ? "Desativar" : "Ativar";
            StateTitle.Text = S.Enabled ? (S.Stable ? "Ativada · curva estável" : "Ativada") : "Desativada";
            StateText.Text =
                !driver ? "O driver do Raw Accel não está ativo. Ele precisa estar ativo para a curva funcionar (Assistente)." :
                !supported ? "Funciona com curva Linear, Natural ou Personalizada. Aplique uma na tela Curva (ou use a Recomendada do Teste de Perfil)." :
                S.Enabled
                    ? (S.Stable
                        ? "Os últimos jogos ficaram equilibrados, então a curva parou de mudar. Ela continua de olho e volta a propor se você mudar o jeito de jogar."
                        : "Pronta. Abra um jogo e jogue normalmente.")
                    : $"Sua curva atual: {st.Applied!.Describe()}.";
            ToggleBtn.IsEnabled = S.Enabled || (driver && supported);

            // proposta
            var pr = S.Proposal;
            ProposalCard.Visibility = pr != null ? Visibility.Visible : Visibility.Collapsed;
            if (pr != null)
            {
                int n = pr.Over + pr.Under + pr.Direct;
                double over = 100.0 * pr.Over / Math.Max(1, n), under = 100.0 * pr.Under / Math.Max(1, n);
                ProposalTitle.Text = pr.Dir < 0
                    ? "Diminuir um pouco a aceleração nos flicks"
                    : "Aumentar um pouco a aceleração nos flicks";
                ProposalText.Text =
                    $"Nos seus últimos {n} flicks, você passou do ponto em {over:0}% e ficou curto em {under:0}%. " +
                    (pr.Dir < 0
                        ? "Passar do ponto bem mais vezes do que ficar curto indica que a aceleração está forte para você."
                        : "Ficar curto bem mais vezes do que passar indica que falta um pouco de aceleração.") +
                    $"\nNos seus flicks típicos (~{pr.RefSpeed:0} cm/s), a sens vai de {P(pr.MultBefore)}x para {P(pr.MultAfter)}x. " +
                    "Nos movimentos lentos nada muda.";
                ProposalChart.SetCurves(c => pr.After.MultX(c), null, c => pr.Before.MultX(c), Math.Max(120, pr.RefSpeed * 1.6));
                AcceptBtn.IsEnabled = RejectBtn.IsEnabled = true;
            }

            UpdateLive();
            BuildSteps();
        }

        void UpdateLive()
        {
            var p = S.Pending;
            if (!S.Enabled) LiveText.Text = "Desativada: nada está sendo gravado.";
            else if (EvolveService.Recording)
                LiveText.Text = EvolveService.RecordingInGame
                    ? $"● Gravando agora: {EvolveService.RecordingGame} · {EvolveService.LiveFlicks} flicks lidos nesta partida"
                    : $"● {EvolveService.RecordingGame} aberto · esperando a partida (só grava com o jogo em foco e o cursor escondido)";
            else LiveText.Text = "Esperando um jogo abrir.";
            LiveText.Foreground = Ui.Res(EvolveService.RecordingInGame ? "Ok" : "Muted");

            int n = p.Classified;
            Progress.Value = Math.Min(1, n / (double)CurveEvolution.MinFlicks);
            ProgressText.Text = $"{Math.Min(n, CurveEvolution.MinFlicks)} de {CurveEvolution.MinFlicks} flicks";
            PendingText.Text = n == 0
                ? "Ainda sem dados para a curva atual."
                : $"Desde a última análise: passou do ponto {Pct(p.Over, n)} · ficou curto {Pct(p.Under, n)} · direto {Pct(p.Direct, n)}" +
                  (p.Unknown > 0 ? $" ({p.Unknown} trocas de alvo ignoradas)" : "") + ".";

            var last = S.LastSession;
            LastSessionText.Text = last == null || S.LastSessionDate == null ? "" :
                $"Última partida: {S.LastSessionGame} em {S.LastSessionDate:dd/MM HH:mm}, {last.Classified} flicks lidos. " +
                $"Total: {S.Sessions} sessões, {S.PlaySeconds / 3600:0.#} h de jogo.";
        }

        static string Pct(int x, int n) => $"{100.0 * x / Math.Max(1, n):0}%";

        void BuildSteps()
        {
            StepsPanel.Children.Clear();
            var steps = S.Steps.AsEnumerable().Reverse().Take(12).ToList();
            if (steps.Count == 0)
                StepsPanel.Children.Add(Ui.Text("Nenhum ajuste ainda.", 13, "Muted"));
            foreach (var s in steps)
            {
                string what = s.Kind switch
                {
                    "aplicado" => $"Aplicado: {(s.Dir < 0 ? "menos" : "mais")} aceleração ({P(s.MultBefore)}x → {P(s.MultAfter)}x nos flicks)",
                    "recusado" => $"Recusado: {(s.Dir < 0 ? "menos" : "mais")} aceleração ({P(s.MultBefore)}x → {P(s.MultAfter)}x)",
                    "desfeito" => $"Desfeito: {(s.Dir < 0 ? "menos" : "mais")} aceleração ({P(s.MultBefore)}x → {P(s.MultAfter)}x)",
                    "equilibrado" => "Equilibrado: nenhum ajuste necessário",
                    _ => s.Kind,
                };
                int n = s.Over + s.Under + s.Direct;
                var row = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
                row.Children.Add(Ui.Text($"{s.Date:dd/MM HH:mm}  ·  {what}", 13, s.Kind == "aplicado" ? "Silver" : "Muted"));
                if (n > 0) row.Children.Add(Ui.Text($"{n} flicks: passou {Pct(s.Over, n)}, curto {Pct(s.Under, n)}, direto {Pct(s.Direct, n)}", 11, "Muted"));
                StepsPanel.Children.Add(row);
            }
            UndoBtn.IsEnabled = EvolveService.LastApplied != null;
        }

        // ------------------------------------------------------------------ ações

        void Toggle_Click(object sender, RoutedEventArgs e)
        {
            S.Enabled = !S.Enabled;
            if (S.Enabled && S.PendingCurveKey.Length == 0)
                S.PendingCurveKey = CurveEvolution.CurveKey(AppState.Current.Applied);
            AppState.Save();
            // começa (ou para) a gravar se um jogo já estiver aberto
            EvolveService.OnGameChanged(S.Enabled ? MainWindow.Instance?.CurrentGame : null);
            MainWindow.Instance?.EnsureGameWatch();
            Refresh();
        }

        async void Accept_Click(object sender, RoutedEventArgs e)
        {
            AcceptBtn.IsEnabled = RejectBtn.IsEnabled = false;
            Ui.SetStatus(ProposalStatus, "Aplicando...", true);
            var (ok, msg) = await EvolveService.AcceptAsync();
            Refresh();
            Ui.SetStatus(HistoryStatus, msg, ok);
            if (!ok) { ProposalCard.Visibility = S.Proposal != null ? Visibility.Visible : Visibility.Collapsed; Ui.SetStatus(ProposalStatus, msg, false); }
            MainWindow.Instance?.RefreshEvolveBanner();
        }

        void Reject_Click(object sender, RoutedEventArgs e)
        {
            EvolveService.Reject();
            Refresh();
            Ui.SetStatus(HistoryStatus, "Recusado. O próximo ajuste vai ser menor.", true);
            MainWindow.Instance?.RefreshEvolveBanner();
        }

        async void Undo_Click(object sender, RoutedEventArgs e)
        {
            UndoBtn.IsEnabled = false;
            var (ok, msg) = await EvolveService.UndoLastAsync();
            Refresh();
            Ui.SetStatus(HistoryStatus, msg, ok);
            MainWindow.Instance?.RefreshEvolveBanner();
        }

        void Reset_Click(object sender, RoutedEventArgs e)
        {
            var r = MessageBox.Show("Zerar o que a curva aprendeu até agora? A sua curva atual não muda.",
                "HarleAccel", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            EvolveService.ResetLearning();
            Refresh();
            Ui.SetStatus(HistoryStatus, "Aprendizado zerado. Começa do zero com a curva atual.", true);
            MainWindow.Instance?.RefreshEvolveBanner();
        }
    }
}
