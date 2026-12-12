// HarleAccel — Criado por Harle. (c) 2026.
// Pode modificar e redistribuir mantendo os creditos e deixando claro que e baseado no HarleAccel. Ver LICENSE.
// https://github.com/Harlezinhuu/HarleAccel

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HarleAccel.Core;

namespace HarleAccel.Views
{
    /// <summary>
    /// Aim test em primeira pessoa que imita o jogo: mira fixa no centro, câmera que gira.
    /// Lê o mouse pelo Raw Input (igual o jogo lê, já com a curva do driver) e converte em graus
    /// com a sens e o yaw do jogo. Assim 1 cm de mouse gira o mesmo tanto que no jogo,
    /// sem depender da velocidade do ponteiro do Windows.
    /// </summary>
    public sealed class AimTestWindow : Window
    {
        readonly Scene _scene = new();
        readonly TextBlock _hud, _big;
        readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
        readonly Random _rnd = new();
        readonly double _seconds;
        readonly Stopwatch _clock = new();
        readonly Stopwatch _targetClock = new();
        readonly StackPanel _centerPanel;

        const double RadiusPx = 15; // raio do alvo no centro da tela

        readonly double _degPerCount;  // graus por contagem do mouse (yaw do jogo × sens)
        readonly double _fov;          // FOV horizontal
        double _f = 800;               // distância focal em px (vem do FOV e da largura da tela)
        double _pxPerDeg = 14;

        // câmera e alvo, em graus
        double _camYaw, _camPitch;
        double _tYaw, _tPitch;
        bool _hasTarget;

        RawMouseListener? _raw;

        // caminho da mira até o alvo atual (para o diagnóstico de passou/parou antes)
        readonly List<AimDiagnosis.Sample> _path = new();
        double _startX, _startY;
        readonly AimResult _counts = new();
        int _hits, _misses;
        double _sumHitMs;
        bool _running, _closing;
        const double Countdown = 3;

        public AimResult? Result { get; private set; }

        bool _paused;
        readonly TextBlock _pauseText = new()
        {
            Text = "PAUSADO\nClique aqui para continuar",
            FontSize = 28,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE4, 0xEC, 0xFF)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        /// <summary>Alt-tab no meio do teste: para o relógio, solta o cursor e ignora o mouse até voltar.</summary>
        void Pause(bool on)
        {
            if (_closing || _raw == null || on == _paused) return;
            _paused = on;
            _pauseText.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            Cursor = on ? Cursors.Arrow : Cursors.None;
            if (on)
            {
                _clock.Stop();
                _targetClock.Stop();
                LockCursor(false);
            }
            else
            {
                _clock.Start();
                if (_running) _targetClock.Start();
                LockCursor(true);
            }
        }

        /// <param name="sensFactor">Multiplica a sens do jogo só dentro do teste (Buscador de sens).</param>
        /// <param name="showSens">False no Buscador, que é às cegas.</param>
        public AimTestWindow(double seconds, string title, double sensFactor = 1.0, bool showSens = true)
        {
            _seconds = seconds;
            var st = AppState.Current;
            var game = st.Game;
            double sens = (st.Sens > 0 ? st.Sens : 1) * sensFactor;
            _degPerCount = game.Yaw * sens;
            if (!(_degPerCount > 0)) _degPerCount = 0.022;
            _fov = Math.Clamp(game.Fov, 60, 150);

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            Topmost = true;
            Background = (Brush)Application.Current.FindResource("Bg");
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            Cursor = Cursors.None;
            ShowInTaskbar = false;

            var muted = new SolidColorBrush(Color.FromRgb(0x83, 0x91, 0xAB));
            _hud = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0xE4, 0xEC, 0xFF)),
                FontFamily = (FontFamily)Application.Current.FindResource("DataFont"),
                FontSize = 15,
                Margin = new Thickness(24),
                IsHitTestVisible = false,
            };
            _big = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0xE4, 0xEC, 0xFF)),
                FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
                Effect = (System.Windows.Media.Effects.Effect)Application.Current.FindResource("Glow"),
                FontSize = 64,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                IsHitTestVisible = false,
            };

            var grid = new Grid();
            _scene.Draw = Draw;
            grid.Children.Add(_scene);
            grid.Children.Add(_hud);
            var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false, Margin = new Thickness(0, 0, 0, 260) };
            center.Children.Add(new TextBlock { Text = title, Foreground = muted, FontSize = 18, TextAlignment = TextAlignment.Center });
            center.Children.Add(_big);
            string info = showSens
                ? $"Igual ao {game.Name}: sens {AssistantTools.FormatSens(game, sens)} · {Ui.N(SensMath.Cm360(st.Dpi, sens, game), "0.#")} cm/360 · FOV {_fov:0}"
                : $"Simulando o {game.Name} (FOV {_fov:0}). A sens desta versão fica escondida.";
            center.Children.Add(new TextBlock { Text = info, Foreground = muted, FontSize = 14, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
            center.Children.Add(new TextBlock
            {
                Text = "Mire com o mouse como no jogo e atire nos alvos. Esc cancela.",
                Foreground = muted,
                FontSize = 14,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            });
            grid.Children.Add(center);
            grid.Children.Add(_pauseText);
            Content = grid;
            _centerPanel = center;

            _timer.Tick += OnTick;
            Loaded += OnLoaded;
            KeyDown += (_, e) => { if (e.Key == Key.Escape) { Result = null; Close(); } };
            Closed += OnClosed;
            Deactivated += (_, _) => Pause(true);
            Activated += (_, _) => Pause(false);
            MouseLeftButtonDown += (_, _) => { if (_paused) Activate(); };
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            Activate();
            Focus();
            double w = Math.Max(400, _scene.ActualWidth);
            _f = (w / 2) / Math.Tan(_fov * Math.PI / 360);
            _pxPerDeg = _f * Math.PI / 180;

            try
            {
                _raw = new RawMouseListener();
            }
            catch (Exception ex)
            {
                _big.FontSize = 22;
                _big.Text = ex.Message.Contains("andamento")
                    ? "Já tem outra medição do mouse aberta (Teste de Perfil ou Diagnóstico). Termine ela antes."
                    : "Não consegui ler o mouse.";
                _big.TextWrapping = TextWrapping.Wrap;
                _big.MaxWidth = 900;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                t.Tick += (_, _) => { t.Stop(); Close(); };
                t.Start();
                return;
            }
            _raw.Moved += OnMove;
            _raw.Buttons += OnButtons;
            LockCursor(true);
            CompositionTarget.Rendering += OnFrame;
            _clock.Start();
            _timer.Start();
        }

        void OnClosed(object? sender, EventArgs e)
        {
            _closing = true;
            _timer.Stop();
            CompositionTarget.Rendering -= OnFrame;
            _raw?.Dispose();
            _raw = null;
            LockCursor(false);
        }

        void OnFrame(object? sender, EventArgs e) => _scene.InvalidateVisual();

        // ------------------------------------------------------------------ mouse

        void OnMove(int dx, int dy, long ts)
        {
            if (_closing || _paused) return;
            _camYaw += dx * _degPerCount;
            _camPitch = Math.Clamp(_camPitch - dy * _degPerCount, -89, 89);
            if (_running && _hasTarget)
            {
                _path.Add(new AimDiagnosis.Sample(_targetClock.Elapsed.TotalSeconds, _camYaw * _pxPerDeg, -_camPitch * _pxPerDeg));
                if (_path.Count > 8000) _path.RemoveRange(0, 2000);
            }
        }

        void OnButtons(bool down, bool up, long ts)
        {
            if (!down || !_running || !_hasTarget || _closing || _paused) return;

            double ang = AngleBetween(_camYaw, _camPitch, _tYaw, _tPitch);
            double radiusDeg = Math.Atan((RadiusPx + 1) / _f) * 180 / Math.PI;
            if (ang <= radiusDeg)
            {
                _hits++;
                _sumHitMs += _targetClock.Elapsed.TotalMilliseconds;
                double tx = _tYaw * _pxPerDeg, ty = -_tPitch * _pxPerDeg;
                double dist = Math.Sqrt((tx - _startX) * (tx - _startX) + (ty - _startY) * (ty - _startY));
                var approach = AimDiagnosis.Classify(_path, _startX, _startY, tx, ty, RadiusPx);
                AimDiagnosis.Count(_counts, approach, dist < AimDiagnosis.NearMaxPx);
                Spawn();
            }
            else _misses++;
        }

        // ------------------------------------------------------------------ partida

        void OnTick(object? sender, EventArgs e)
        {
            double t = _clock.Elapsed.TotalSeconds;
            if (!_running)
            {
                double left = Countdown - t;
                if (left > 0)
                {
                    _big.Text = Math.Ceiling(left).ToString();
                    return;
                }
                _running = true;
                _centerPanel.Visibility = Visibility.Collapsed;
                _clock.Restart();
                Spawn();
                return;
            }

            double remaining = _seconds - t;
            _hud.Text = $"{Math.Max(0, remaining):0.0}s   ·   acertos {_hits}   ·   erros {_misses}";
            if (remaining <= 0) Finish();
        }

        /// <summary>Novo alvo a partir do anterior: metade perto (microajuste), metade longe (flick).</summary>
        void Spawn()
        {
            double fromYaw = _hasTarget ? _tYaw : _camYaw;
            double fromPitch = _hasTarget ? _tPitch : _camPitch;
            double vHalf = Math.Atan(Math.Tan(_fov * Math.PI / 360) * Math.Max(0.4, _scene.ActualHeight / Math.Max(1, _scene.ActualWidth))) * 180 / Math.PI;
            double maxFar = Math.Min(40, _fov / 2 - 8);

            double dist = _rnd.NextDouble() < 0.5 ? 4 + _rnd.NextDouble() * 11 : 18 + _rnd.NextDouble() * Math.Max(4, maxFar - 18);
            double a = _rnd.NextDouble() * Math.PI * 2;
            double dYaw = dist * Math.Cos(a);
            double dPitch = Math.Clamp(dist * Math.Sin(a), -(vHalf - 8), vHalf - 8);
            _tYaw = fromYaw + dYaw;
            _tPitch = Math.Clamp(fromPitch + dPitch, -25, 25);
            _hasTarget = true;

            _targetClock.Restart();
            _startX = _camYaw * _pxPerDeg;
            _startY = -_camPitch * _pxPerDeg;
            _path.Clear();
            _path.Add(new AimDiagnosis.Sample(0, _startX, _startY));
        }

        void Finish()
        {
            _timer.Stop();
            _running = false;
            Result = new AimResult
            {
                Hits = _hits,
                Misses = _misses,
                Seconds = _seconds,
                AvgMsPerHit = _hits > 0 ? _sumHitMs / _hits : 0,
                NearOver = _counts.NearOver, NearUnder = _counts.NearUnder, NearDirect = _counts.NearDirect,
                FarOver = _counts.FarOver, FarUnder = _counts.FarUnder, FarDirect = _counts.FarDirect,
            };
            Close();
        }

        // ------------------------------------------------------------------ desenho (câmera em 1ª pessoa)

        static readonly Brush DotBrush = Frozen(Color.FromArgb(0x55, 0x6F, 0xB8, 0xFF));
        static readonly Brush HorizonBrush = Frozen(Color.FromArgb(0x99, 0x6F, 0xB8, 0xFF));
        static readonly Brush TargetFill = Frozen(Color.FromArgb(0x77, 0x6F, 0xB8, 0xFF));
        static readonly Pen TargetPen = FrozenPen(Color.FromRgb(0x9F, 0xD0, 0xFF), 2);
        static readonly Pen CrossPen = FrozenPen(Color.FromRgb(0xF2, 0xF6, 0xFF), 2);

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        static Pen FrozenPen(Color c, double w) { var p = new Pen(Frozen(c), w); p.Freeze(); return p; }

        static (double X, double Y, double Z) Dir(double yawDeg, double pitchDeg)
        {
            double y = yawDeg * Math.PI / 180, p = pitchDeg * Math.PI / 180;
            return (Math.Cos(p) * Math.Sin(y), Math.Sin(p), Math.Cos(p) * Math.Cos(y));
        }

        public static double AngleBetween(double yaw1, double pitch1, double yaw2, double pitch2)
        {
            var a = Dir(yaw1, pitch1);
            var b = Dir(yaw2, pitch2);
            double dot = Math.Clamp(a.X * b.X + a.Y * b.Y + a.Z * b.Z, -1, 1);
            return Math.Acos(dot) * 180 / Math.PI;
        }

        /// <summary>Projeta uma direção do mundo na tela, a partir da câmera atual.</summary>
        bool Project(double yaw, double pitch, double w, double h, out Point p)
        {
            double cy = _camYaw * Math.PI / 180, cp = _camPitch * Math.PI / 180;
            var d = Dir(yaw, pitch);
            var f = Dir(_camYaw, _camPitch);
            (double X, double Y, double Z) r = (Math.Cos(cy), 0, -Math.Sin(cy));
            (double X, double Y, double Z) u = (-Math.Sin(cp) * Math.Sin(cy), Math.Cos(cp), -Math.Sin(cp) * Math.Cos(cy));
            double z = d.X * f.X + d.Y * f.Y + d.Z * f.Z;
            if (z < 0.05) { p = default; return false; }
            double x = d.X * r.X + d.Y * r.Y + d.Z * r.Z;
            double y = d.X * u.X + d.Y * u.Y + d.Z * u.Z;
            p = new Point(w / 2 + _f * x / z, h / 2 - _f * y / z);
            return p.X > -50 && p.X < w + 50 && p.Y > -50 && p.Y < h + 50;
        }

        void Draw(DrawingContext dc)
        {
            double w = _scene.ActualWidth, h = _scene.ActualHeight;
            if (w <= 0 || h <= 0) return;

            // grade de pontos fixa no "mundo": é ela que mostra a câmera girando
            double baseYaw = Math.Floor(_camYaw / 10) * 10;
            for (double pitch = -60; pitch <= 60; pitch += 10)
                for (double yaw = baseYaw - 80; yaw <= baseYaw + 80; yaw += 10)
                    if (Project(yaw, pitch, w, h, out var p))
                    {
                        bool horizon = Math.Abs(pitch) < 0.01;
                        dc.DrawEllipse(horizon ? HorizonBrush : DotBrush, null, p, horizon ? 2.6 : 1.8, horizon ? 2.6 : 1.8);
                    }

            if (_running && _hasTarget && Project(_tYaw, _tPitch, w, h, out var t))
                dc.DrawEllipse(TargetFill, TargetPen, t, RadiusPx, RadiusPx);

            // mira
            double cx = w / 2, cy = h / 2;
            dc.DrawLine(CrossPen, new Point(cx - 11, cy), new Point(cx - 4, cy));
            dc.DrawLine(CrossPen, new Point(cx + 4, cy), new Point(cx + 11, cy));
            dc.DrawLine(CrossPen, new Point(cx, cy - 11), new Point(cx, cy - 4));
            dc.DrawLine(CrossPen, new Point(cx, cy + 4), new Point(cx, cy + 11));
        }

        sealed class Scene : FrameworkElement
        {
            public Action<DrawingContext>? Draw;
            protected override void OnRender(DrawingContext dc)
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
                Draw?.Invoke(dc);
            }
        }

        // ------------------------------------------------------------------ prende o cursor na janela

        void LockCursor(bool on)
        {
            try
            {
                if (!on) { ClipCursor(IntPtr.Zero); return; }
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r))
                {
                    SetCursorPos((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
                    ClipCursor(ref r);
                }
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] static extern bool ClipCursor(ref RECT r);
        [DllImport("user32.dll")] static extern bool ClipCursor(IntPtr r);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    }
}
