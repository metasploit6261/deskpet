// The pet window: a transparent, always-on-top WPF window.
// Body language (colour, breathing, glow, mouth, eyes) reflects mood, which is
// derived from real CPU / memory plus an AI-quota / agent-progress feed.
// The numeric panel is hidden by default and toggled with a single click.

using System;
using System.Runtime.InteropServices;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;
using Ellipse = System.Windows.Shapes.Ellipse;
using Line = System.Windows.Shapes.Line;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace DeskPet
{
    enum Mood { Sleepy, Energetic, Content, Tired, Anxious }

    class DeskPetWindow : Window
    {
        // Re-assert "always on top" so full-screen apps cannot cover the pet.
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter,
            int x, int y, int cx, int cy, uint flags);
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010;

        const double Cx = 130, Cy = 148;
        const double Rx = 76, Ry = 68;
        const double PetSize = 260;           // stage box (body area)
        const double Head = 46;               // headroom so a stretch is not clipped
        const double CollapsedH = PetSize + Head;
        const double PanelW = 236, PanelH = 144;
        const double PanelX = 12, PanelY = 264 + Head;
        const double FullH = 416 + Head;

        SystemMonitor _sys = new SystemMonitor();
        PetState _state = new PetState();
        string _statePath;

        Canvas _root, _stage;
        Rectangle _hitArea;
        Ellipse _glow, _body, _shine, _footL, _footR, _antennaBall;
        Ellipse _eyeL, _eyeR, _pupilL, _pupilR, _cheekL, _cheekR;
        Path _mouth;
        Line _antennaStem;

        LinearGradientBrush _bodyBrush;
        GradientStop _bodyTop, _bodyBottom;
        RadialGradientBrush _glowBrush;
        GradientStop _glowInner;
        SolidColorBrush _antennaBrush, _mouthBrush;

        ScaleTransform _breath, _eyeScaleL, _eyeScaleR;
        TranslateTransform _bob;
        TransformGroup _group;
        ScaleTransform _antennaSquash;        // stretches the antenna on a yawn
        TranslateTransform _footLPush, _footRPush;

        Border _panel;
        TextBlock _tMood, _tQuota, _tCpu, _tMem, _tAgent, _tToken;
        Rectangle _fQuota, _fCpu, _fMem;
        const double BarW = 108;
        bool _panelOpen;

        DispatcherTimer _timer;
        double _t, _lastMs, _sampleAcc;
        int _tickCount;
        double _hello = 3.0;   // startup "wave" so the pet is easy to spot

        Mood _mood = Mood.Content;
        Color _curTop = Color.FromRgb(0x6C, 0xB8, 0xF6);
        Color _curBottom = Color.FromRgb(0x3E, 0x8F, 0xE0);
        Color _curAntenna = Color.FromRgb(0x9A, 0xE0, 0x8A);
        Color _curMouth = Color.FromRgb(0x24, 0x28, 0x33);

        double _blinkTimer = 2.0, _blink;
        double _stretch;                      // seconds left in the stretch animation
        const double StretchDur = 2.6;
        double _stretchP = -1;                // preview override for the stretch phase
        bool _sleeping;
        double _jitter;

        bool _preview;
        double _pCpu = 42, _pMem = 61, _pQuota = 82;
        string _pProgress = "thinking";

        bool _dragging, _moved;
        Point _dragStart, _winStart;

        public DeskPetWindow()
        {
            _statePath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "deskpet_state.txt");
            PetState.SetBaseDirectory(AppDomain.CurrentDomain.BaseDirectory);

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            // Null (not Transparent): Transparent is still hit-testable in WPF,
            // which would make the empty headroom swallow clicks. Null lets the
            // transparent regions pass clicks through to windows underneath.
            Background = null;
            Topmost = true;
            ShowInTaskbar = true;
            ResizeMode = ResizeMode.NoResize;
            Width = PetSize;
            Height = CollapsedH;
            Title = "Desk Pet";

            BuildVisuals();
            BuildPanel();
            BuildMenu();

            Loaded += OnLoaded;
            MouseLeftButtonDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseLeftButtonUp += OnMouseUp;
            MouseRightButtonUp += OnRightClick;

            _timer = new DispatcherTimer(DispatcherPriority.Render);
            _timer.Interval = TimeSpan.FromMilliseconds(33);
            _timer.Tick += OnTick;
        }

        Ellipse Blob(double left, double top, double w, double h, Color c, double op)
        {
            Ellipse e = new Ellipse();
            e.Width = w; e.Height = h;
            e.Fill = new SolidColorBrush(c);
            e.Opacity = op;
            Canvas.SetLeft(e, left);
            Canvas.SetTop(e, top);
            return e;
        }

        void BuildVisuals()
        {
            _root = new Canvas();
            _root.Width = PetSize;
            _root.Height = FullH;

            _hitArea = new Rectangle();
            // Only the body box is clickable; the transparent headroom above
            // passes clicks through to whatever window is underneath.
            _hitArea.Width = PetSize; _hitArea.Height = PetSize;
            _hitArea.Fill = Brushes.Transparent;
            Canvas.SetTop(_hitArea, Head);
            _root.Children.Add(_hitArea);

            _stage = new Canvas();
            _stage.Width = PetSize; _stage.Height = PetSize;
            Canvas.SetTop(_stage, Head);   // leave headroom above for stretches
            _root.Children.Add(_stage);

            _group = new TransformGroup();
            _breath = new ScaleTransform(1, 1, Cx, Cy);
            _bob = new TranslateTransform(0, 0);
            _group.Children.Add(_breath);
            _group.Children.Add(_bob);
            _stage.RenderTransform = _group;

            _glow = new Ellipse();
            _glow.Width = (Rx + 26) * 2;
            _glow.Height = (Ry + 26) * 2;
            _glowInner = new GradientStop(Color.FromArgb(150, 0x4F, 0xD1, 0xA5), 0.55);
            _glowBrush = new RadialGradientBrush();
            _glowBrush.GradientStops.Add(_glowInner);
            _glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0x4F, 0xD1, 0xA5), 1.0));
            _glow.Fill = _glowBrush;
            Canvas.SetLeft(_glow, Cx - _glow.Width / 2);
            Canvas.SetTop(_glow, Cy - _glow.Height / 2);
            _glow.Opacity = 0.25;
            _stage.Children.Add(_glow);

            _antennaBrush = new SolidColorBrush(_curAntenna);
            _antennaStem = new Line();
            _antennaStem.X1 = Cx; _antennaStem.Y1 = Cy - Ry + 8;
            _antennaStem.X2 = Cx; _antennaStem.Y2 = Cy - Ry - 22;
            _antennaStem.StrokeThickness = 5;
            _antennaStem.StrokeStartLineCap = PenLineCap.Round;
            _antennaStem.StrokeEndLineCap = PenLineCap.Round;
            _antennaStem.Stroke = _antennaBrush;
            _stage.Children.Add(_antennaStem);
            _antennaBall = Blob(Cx - 8, Cy - Ry - 30, 16, 16, _curAntenna, 1.0);
            _antennaSquash = new ScaleTransform(1, 1, 8, 8);
            _antennaBall.RenderTransform = _antennaSquash;
            _stage.Children.Add(_antennaBall);

            _footL = Blob(Cx - 44, Cy + Ry - 6, 36, 16, Color.FromRgb(0x2A, 0x2F, 0x3A), 0.85);
            _footR = Blob(Cx + 8, Cy + Ry - 6, 36, 16, Color.FromRgb(0x2A, 0x2F, 0x3A), 0.85);
            _footLPush = new TranslateTransform(0, 0);
            _footRPush = new TranslateTransform(0, 0);
            _footL.RenderTransform = _footLPush;
            _footR.RenderTransform = _footRPush;
            _stage.Children.Add(_footL);
            _stage.Children.Add(_footR);

            _bodyBrush = new LinearGradientBrush();
            _bodyTop = new GradientStop(_curTop, 0.0);
            _bodyBottom = new GradientStop(_curBottom, 1.0);
            _bodyBrush.StartPoint = new Point(0.5, 0);
            _bodyBrush.EndPoint = new Point(0.5, 1);
            _bodyBrush.GradientStops.Add(_bodyTop);
            _bodyBrush.GradientStops.Add(_bodyBottom);
            _body = new Ellipse();
            _body.Width = Rx * 2; _body.Height = Ry * 2;
            _body.Fill = _bodyBrush;
            Canvas.SetLeft(_body, Cx - Rx);
            Canvas.SetTop(_body, Cy - Ry);
            _stage.Children.Add(_body);

            _shine = Blob(Cx - 46, Cy - 54, 42, 26, Colors.White, 0.28);
            _stage.Children.Add(_shine);

            _cheekL = Blob(Cx - 56, Cy + 8, 26, 15, Color.FromRgb(0xFF, 0x8A, 0xA8), 0.42);
            _cheekR = Blob(Cx + 30, Cy + 8, 26, 15, Color.FromRgb(0xFF, 0x8A, 0xA8), 0.42);
            _stage.Children.Add(_cheekL);
            _stage.Children.Add(_cheekR);

            _eyeL = Blob(Cx - 32, Cy - 18, 26, 32, Colors.White, 1.0);
            _eyeR = Blob(Cx + 6, Cy - 18, 26, 32, Colors.White, 1.0);
            _eyeScaleL = new ScaleTransform(1, 1, 13, 16);
            _eyeScaleR = new ScaleTransform(1, 1, 13, 16);
            _eyeL.RenderTransform = _eyeScaleL;
            _eyeR.RenderTransform = _eyeScaleR;
            _stage.Children.Add(_eyeL);
            _stage.Children.Add(_eyeR);

            _pupilL = Blob(Cx - 24, Cy - 8, 12, 14, Color.FromRgb(0x24, 0x28, 0x33), 1.0);
            _pupilR = Blob(Cx + 14, Cy - 8, 12, 14, Color.FromRgb(0x24, 0x28, 0x33), 1.0);
            _stage.Children.Add(_pupilL);
            _stage.Children.Add(_pupilR);

            _mouthBrush = new SolidColorBrush(_curMouth);
            _mouth = new Path();
            _mouth.Stroke = _mouthBrush;
            _mouth.StrokeThickness = 4;
            _mouth.StrokeStartLineCap = PenLineCap.Round;
            _mouth.StrokeEndLineCap = PenLineCap.Round;
            _stage.Children.Add(_mouth);

            Content = _root;
        }

        Rectangle Bar(double left, double top, double w, double h, Color c)
        {
            Rectangle r = new Rectangle();
            r.Width = w; r.Height = h;
            r.RadiusX = h / 2; r.RadiusY = h / 2;
            r.Fill = new SolidColorBrush(c);
            Canvas.SetLeft(r, left);
            Canvas.SetTop(r, top);
            return r;
        }

        TextBlock Label(double left, double top, double w, double size, Color c, TextAlignment align)
        {
            TextBlock t = new TextBlock();
            t.FontSize = size;
            t.Foreground = new SolidColorBrush(c);
            t.TextAlignment = align;
            t.Width = w;
            Canvas.SetLeft(t, left);
            Canvas.SetTop(t, top);
            return t;
        }

        void BuildPanel()
        {
            _panel = new Border();
            _panel.Width = PanelW;
            _panel.Height = PanelH;
            _panel.CornerRadius = new CornerRadius(12);
            _panel.Background = new SolidColorBrush(Color.FromArgb(224, 0x16, 0x1A, 0x22));
            _panel.BorderBrush = new SolidColorBrush(Color.FromArgb(60, 0xFF, 0xFF, 0xFF));
            _panel.BorderThickness = new Thickness(1);
            _panel.Visibility = Visibility.Collapsed;
            Canvas.SetLeft(_panel, PanelX);
            Canvas.SetTop(_panel, PanelY);

            Canvas p = new Canvas();
            p.Width = PanelW; p.Height = PanelH;

            Color dim = Color.FromRgb(0x9A, 0xA3, 0xB2);
            Color bright = Color.FromRgb(0xEC, 0xF1, 0xF7);

            _tMood = Label(12, 8, 212, 13, bright, TextAlignment.Left);
            _tMood.FontWeight = FontWeights.SemiBold;
            p.Children.Add(_tMood);

            double[] rowY = { 34, 58, 82 };
            string[] names = { "AI\u989d\u5ea6", "CPU", "\u5185\u5b58" };
            for (int i = 0; i < 3; i++)
            {
                TextBlock lab = Label(12, rowY[i] - 2, 52, 11, dim, TextAlignment.Left);
                lab.Text = names[i];
                p.Children.Add(lab);
                p.Children.Add(Bar(66, rowY[i], BarW, 8, Color.FromArgb(70, 0xFF, 0xFF, 0xFF)));
            }
            _fQuota = Bar(66, rowY[0], 0, 8, Color.FromRgb(0x3F, 0xD8, 0xA0));
            _fCpu = Bar(66, rowY[1], 0, 8, Color.FromRgb(0x3F, 0xD8, 0xA0));
            _fMem = Bar(66, rowY[2], 0, 8, Color.FromRgb(0x3F, 0xD8, 0xA0));
            p.Children.Add(_fQuota);
            p.Children.Add(_fCpu);
            p.Children.Add(_fMem);

            _tQuota = Label(180, rowY[0] - 3, 46, 11, bright, TextAlignment.Right);
            _tCpu = Label(180, rowY[1] - 3, 46, 11, bright, TextAlignment.Right);
            _tMem = Label(180, rowY[2] - 3, 46, 11, bright, TextAlignment.Right);
            p.Children.Add(_tQuota);
            p.Children.Add(_tCpu);
            p.Children.Add(_tMem);

            _tAgent = Label(12, 122, 212, 11, dim, TextAlignment.Left);
            p.Children.Add(_tAgent);

            _tToken = Label(12, 106, 212, 11, dim, TextAlignment.Left);
            p.Children.Add(_tToken);

            _panel.Child = p;
            _root.Children.Add(_panel);
        }

        void BuildMenu()
        {
            ContextMenu menu = new ContextMenu();

            MenuItem show = new MenuItem();
            show.Header = "\u663e\u793a\u6570\u636e";
            show.Click += delegate { SetPanel(true); };
            menu.Items.Add(show);

            MenuItem hide = new MenuItem();
            hide.Header = "\u9690\u85cf\u6570\u636e";
            hide.Click += delegate { SetPanel(false); };
            menu.Items.Add(hide);

            MenuItem sleep = new MenuItem();
            sleep.Header = "\u4f11\u7720 / \u5524\u9192";
            sleep.Click += delegate { _sleeping = !_sleeping; };
            menu.Items.Add(sleep);

            MenuItem wake = new MenuItem();
            wake.Header = "\u4f38\u4e2a\u61d2\u8170";
            wake.Click += delegate { _sleeping = false; _stretch = 1.0; };
            wake.Click += delegate { _sleeping = false; StartStretch(); };
            menu.Items.Add(wake);

            menu.Items.Add(new Separator());

            MenuItem quit = new MenuItem();
            quit.Header = "\u9000\u51fa";
            quit.Click += delegate { Close(); };
            menu.Items.Add(quit);

            ContextMenu = menu;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            Rect work = SystemParameters.WorkArea;
            Left = work.Right - Width - 40;
            Top = work.Bottom - Height - 40;

            // Restore last position if we have one, otherwise sit on the left
            // side (clear of the usual chat / editor windows) and centre it
            // vertically. Then guarantee it is fully on screen.
            bool placed = false;
            try
            {
                string posPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "deskpet_pos.txt");
                if (System.IO.File.Exists(posPath))
                {
                    string[] parts = System.IO.File.ReadAllText(posPath).Split(',');
                    double px, py;
                    if (parts.Length == 2 &&
                        double.TryParse(parts[0], out px) &&
                        double.TryParse(parts[1], out py))
                    {
                        Left = px;
                        Top = py;
                        placed = true;
                    }
                }
            }
            catch { }

            if (!placed)
            {
                Left = work.Left + 48;
                Top = work.Top + (work.Height - Height) / 2;
            }
            ClampToWorkArea();

            _sys.Sample();
            _lastMs = Environment.TickCount;
            _stretch = 1.0;
            StartStretch();
            _hello = 3.0;

            // Make ourselves obvious on first launch: raise to the top and
            // take focus once, so the pet is not silently born under another
            // window. Fails harmlessly when focus cannot be taken.
            try { Activate(); } catch { }
            ReassertTopmost();

            // Diagnostic: record our own geometry so DPI issues are visible.
            try
            {
                string diag = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "deskpet_where.txt");
                System.IO.File.WriteAllText(diag, string.Format(
                    "workarea L={0:F1} T={1:F1} R={2:F1} B={3:F1}\n" +
                    "window   L={4:F1} T={5:F1} W={6:F1} H={7:F1}\n" +
                    "dpiX={8:F2} dpiY={9:F2}\n",
                    work.Left, work.Top, work.Right, work.Bottom,
                    Left, Top, Width, Height,
                    VisualTreeHelper.GetDpi(this).PixelsPerDip,
                    VisualTreeHelper.GetDpi(this).PixelsPerDip));
            }
            catch { }

            _timer.Start();
        }

        void ReassertTopmost()
        {
            try
            {
                IntPtr h = new WindowInteropHelper(this).Handle;
                if (h != IntPtr.Zero)
                    SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }

        void ClampToWorkArea()
        {
            Rect work = SystemParameters.WorkArea;
            double maxLeft = work.Right - Width;
            double maxTop = work.Bottom - Height;
            if (Left > maxLeft) Left = maxLeft;
            if (Top > maxTop) Top = maxTop;
            if (Left < work.Left) Left = work.Left;
            if (Top < work.Top) Top = work.Top;
        }

        void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragging = true;
            _moved = false;
            _dragStart = e.GetPosition(this);
            _winStart = new Point(Left, Top);
            CaptureMouse();
        }

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
            Point p = e.GetPosition(this);
            double dx = p.X - _dragStart.X;
            double dy = p.Y - _dragStart.Y;
            if (!_moved && (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)) _moved = true;
            if (_moved)
            {
                Left = _winStart.X + dx;
                Top = _winStart.Y + dy;
            }
        }

        void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            if (!_moved) SetPanel(!_panelOpen);
            else SavePosition();
        }

        void SavePosition()
        {
            try
            {
                string posPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "deskpet_pos.txt");
                System.IO.File.WriteAllText(posPath,
                    string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F0},{1:F0}", Left, Top));
            }
            catch { }
        }

        void OnRightClick(object sender, MouseButtonEventArgs e)
        {
            if (ContextMenu != null)
            {
                ContextMenu.PlacementTarget = this;
                ContextMenu.IsOpen = true;
            }
        }

        void SetPanel(bool open)
        {
            _panelOpen = open;
            _panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (open)
            {
                Height = FullH;
                Rect work = SystemParameters.WorkArea;
                if (Top + Height > work.Bottom) Top = Math.Max(work.Top, work.Bottom - Height);
            }
            else
            {
                Height = CollapsedH;
            }
        }

        void StartStretch()
        {
            _stretch = StretchDur;
            _blink = 1.0;   // squeeze the eyes shut as it stretches
        }

        double Cpu { get { return _preview ? _pCpu : _sys.Cpu; } }
        double Mem { get { return _preview ? _pMem : _sys.Mem; } }
        double Quota { get { return _preview ? _pQuota : _state.Quota; } }
        string Progress { get { return _preview ? _pProgress : _state.Progress; } }

        void OnTick(object sender, EventArgs e)
        {
            double nowMs = Environment.TickCount;
            double dt = (nowMs - _lastMs) / 1000.0;
            _lastMs = nowMs;
            if (dt < 0) dt = 0;
            if (dt > 0.25) dt = 0.25;
            _t += dt;

            // Full-screen windows can steal the topmost slot; take it back a
            // couple of times per second. Cheap and flicker-free.
            _tickCount++;
            if ((_tickCount % 45) == 0) ReassertTopmost();

            if (_hello > 0) _hello = Math.Max(0, _hello - dt);

            _sampleAcc += dt;
            if (_sampleAcc >= 0.5)
            {
                _sampleAcc = 0;
                _sys.Sample();
                _state.Update(0.5, _statePath);
            }

            _mood = ComputeMood();
            Animate(dt);
            if (_panelOpen) UpdatePanel();
        }

        Mood ComputeMood()
        {
            if (_sleeping) return Mood.Sleepy;
            if (_state.AgentError || Progress == "error") return Mood.Anxious;
            if (Progress == "stuck") return Mood.Tired;
            // 真实数据源：AI 正在生成 / 思考 → 活力状态
            if (Progress == "generating" || Progress == "thinking") return Mood.Energetic;
            if (Quota >= 0 && Quota < 20) return Mood.Tired;
            if (Cpu > 88) return Mood.Anxious;
            if (Quota > 70 && Cpu < 80) return Mood.Energetic;
            return Mood.Content;
        }

        static Color Lerp(Color a, Color b, double k)
        {
            return Color.FromRgb(
                (byte)(a.R + (b.R - a.R) * k),
                (byte)(a.G + (b.G - a.G) * k),
                (byte)(a.B + (b.B - a.B) * k));
        }

        static Color Level(double v)
        {
            if (v >= 75) return Color.FromRgb(0xFF, 0x6B, 0x6B);
            if (v >= 50) return Color.FromRgb(0xFF, 0xB0, 0x4A);
            return Color.FromRgb(0x3F, 0xD8, 0xA0);
        }

        void SetBar(Rectangle bar, double value)
        {
            double v = Math.Max(0, Math.Min(100, value));
            bar.Width = Math.Max(0.001, BarW * v / 100.0);
            bar.Fill = new SolidColorBrush(Level(v));
        }

        static string FormatTokens(long v)
        {
            if (v < 0) return "--";
            if (v >= 100000000L) return (v / 1e8).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "\u4ebf";
            if (v >= 10000L) return (v / 1e4).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "\u4e07";
            return v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        string MoodText()
        {
            switch (_mood)
            {
                case Mood.Energetic: return "\u72b6\u6001\uff1a\u6d3b\u529b\u5145\u6c9b";
                case Mood.Tired: return "\u72b6\u6001\uff1a\u75b2\u60eb\u4e4f\u529b";
                case Mood.Anxious: return "\u72b6\u6001\uff1a\u7126\u8651\u4e0d\u5b89";
                case Mood.Sleepy: return "\u72b6\u6001\uff1a\u4f11\u7720\u4e2d";
                default: return "\u72b6\u6001\uff1a\u5e73\u9759\u81ea\u5728";
            }
        }

        void UpdatePanel()
        {
            _tMood.Text = MoodText();
            _tQuota.Text = Quota < 0 ? "--" : string.Format("{0:F0}%", Quota);
            _tCpu.Text = string.Format("{0:F0}%", Cpu);
            _tMem.Text = string.Format("{0:F0}%", Mem);
            SetBar(_fQuota, Quota < 0 ? 0 : Quota);
            SetBar(_fCpu, Cpu);
            SetBar(_fMem, Mem);

            string prog;
            switch (Progress)
            {
                case "idle": prog = "\u7a7a\u95f2"; break;
                case "thinking": prog = "\u601d\u8003\u4e2d"; break;
                case "generating": prog = "\u751f\u6210\u4e2d"; break;
                case "stuck": prog = "\u5361\u4f4f\u4e86"; break;
                case "error": prog = "\u62a5\u9519"; break;
                default: prog = Progress; break;
            }
            _tAgent.Text = "Agent\uff1a" + prog + (_state.FileLive && !_preview ? "\uff08\u5b9e\u65f6\uff09" : "\uff08\u6f14\u793a\uff09");
            _tToken.Text = "Token\uff1a" + (_preview ? "12.8\u4e07" : FormatTokens(_state.Tokens));
        }

        void SetMouth(double smile, double squiggle)
        {
            SetMouth(smile, squiggle, 0);
        }

        void SetMouth(double smile, double squiggle, double open)
        {
            PathGeometry g = new PathGeometry();
            PathFigure f = new PathFigure();
            f.StartPoint = new Point(Cx - 20, Cy + 30);
            if (open > 0.05)
            {
                // Yawn: a round open mouth (drawn as a closed ellipse path).
                double ry = 4 + 13 * open;
                double rx = 5 + 8 * open;
                Point top = new Point(Cx, Cy + 33 - ry);
                Point bot = new Point(Cx, Cy + 33 + ry);
                f.StartPoint = top;
                ArcSegment a1 = new ArcSegment();
                a1.Point = bot;
                a1.Size = new Size(rx, ry);
                a1.SweepDirection = SweepDirection.Clockwise;
                a1.IsLargeArc = true;
                f.Segments.Add(a1);
                ArcSegment a2 = new ArcSegment();
                a2.Point = top;
                a2.Size = new Size(rx, ry);
                a2.SweepDirection = SweepDirection.Clockwise;
                a2.IsLargeArc = true;
                f.Segments.Add(a2);
                f.IsClosed = true;
                _mouth.StrokeThickness = 0;
                _mouth.Fill = _mouthBrush;
            }
            else if (squiggle > 0.5)
            {
                _mouth.StrokeThickness = 4;
                _mouth.Fill = null;
                f.StartPoint = new Point(Cx - 20, Cy + 30);
                PolyLineSegment p = new PolyLineSegment();
                p.Points.Add(new Point(Cx - 10, Cy + 36));
                p.Points.Add(new Point(Cx, Cy + 30));
                p.Points.Add(new Point(Cx + 10, Cy + 36));
                p.Points.Add(new Point(Cx + 20, Cy + 30));
                f.Segments.Add(p);
                f.IsClosed = false;
            }
            else
            {
                _mouth.StrokeThickness = 4;
                _mouth.Fill = null;
                f.StartPoint = new Point(Cx - 20, Cy + 30);
                QuadraticBezierSegment q = new QuadraticBezierSegment();
                q.Point1 = new Point(Cx, Cy + 30 + 20 * smile);
                q.Point2 = new Point(Cx + 20, Cy + 30);
                f.Segments.Add(q);
                f.IsClosed = false;
            }
            f.IsClosed = false;
            g.Figures.Add(f);
            _mouth.Data = g;
        }

        void Animate(double dt)
        {
            Color tTop, tBottom, tAntenna, tMouth;
            double breathAmp, breathSpeed, bobAmp, smile, squiggle, eyeOpen;

            switch (_mood)
            {
                case Mood.Energetic:
                    tTop = Color.FromRgb(0x74, 0xE4, 0xC8);
                    tBottom = Color.FromRgb(0x33, 0xA8, 0xE0);
                    tAntenna = Color.FromRgb(0xFF, 0xE0, 0x6A);
                    tMouth = Color.FromRgb(0x1C, 0x22, 0x2C);
                    breathAmp = 0.055; breathSpeed = 2.6; bobAmp = 3.5;
                    smile = 1.0; squiggle = 0; eyeOpen = 1.0;
                    break;
                case Mood.Tired:
                    tTop = Color.FromRgb(0x9A, 0x8F, 0xC9);
                    tBottom = Color.FromRgb(0x5E, 0x59, 0x8C);
                    tAntenna = Color.FromRgb(0xB0, 0xA6, 0xD6);
                    tMouth = Color.FromRgb(0x2A, 0x26, 0x36);
                    breathAmp = 0.045; breathSpeed = 0.9; bobAmp = 1.5;
                    smile = -0.5; squiggle = 0; eyeOpen = 0.55;
                    break;
                case Mood.Anxious:
                    tTop = Color.FromRgb(0xFF, 0xB1, 0x7A);
                    tBottom = Color.FromRgb(0xE0, 0x5C, 0x5C);
                    tAntenna = Color.FromRgb(0xFF, 0x7A, 0x7A);
                    tMouth = Color.FromRgb(0x3A, 0x14, 0x18);
                    breathAmp = 0.075; breathSpeed = 4.6; bobAmp = 5.0;
                    smile = -0.2; squiggle = 1; eyeOpen = 1.05;
                    break;
                case Mood.Sleepy:
                    tTop = Color.FromRgb(0x5A, 0x64, 0x86);
                    tBottom = Color.FromRgb(0x33, 0x3B, 0x55);
                    tAntenna = Color.FromRgb(0x6E, 0x7A, 0xA0);
                    tMouth = Color.FromRgb(0x20, 0x24, 0x30);
                    breathAmp = 0.022; breathSpeed = 0.6; bobAmp = 1.0;
                    smile = 0.1; squiggle = 0; eyeOpen = 0.12;
                    break;
                default:
                    tTop = Color.FromRgb(0x6C, 0xB8, 0xF6);
                    tBottom = Color.FromRgb(0x3E, 0x8F, 0xE0);
                    tAntenna = Color.FromRgb(0x9A, 0xE0, 0x8A);
                    tMouth = Color.FromRgb(0x24, 0x28, 0x33);
                    breathAmp = 0.038; breathSpeed = 1.6; bobAmp = 3.0;
                    smile = 0.6; squiggle = 0; eyeOpen = 1.0;
                    break;
            }

            double k = 1 - Math.Exp(-4.0 * dt);
            _curTop = Lerp(_curTop, tTop, k);
            _curBottom = Lerp(_curBottom, tBottom, k);
            _curAntenna = Lerp(_curAntenna, tAntenna, k);
            _curMouth = Lerp(_curMouth, tMouth, k);
            _bodyTop.Color = _curTop;
            _bodyBottom.Color = _curBottom;
            _antennaBrush.Color = _curAntenna;
            _antennaBall.Fill = new SolidColorBrush(_curAntenna);
            _mouthBrush.Color = _curMouth;

            double cpu = Cpu / 100.0;
            double breathe = Math.Sin(_t * breathSpeed * Math.PI) * breathAmp;
            _breath.ScaleY = 1 + breathe;
            _breath.ScaleX = 1 - breathe * 0.5;
            _bob.Y = Math.Sin(_t * breathSpeed * 1.1 * Math.PI) * bobAmp;

            double glowPulse = 0.5 + 0.5 * Math.Sin(_t * (0.9 + cpu * 3.2) * Math.PI);
            _glow.Opacity = 0.14 + cpu * 0.55 * glowPulse + 0.12;
            _glowInner.Color = Color.FromArgb(
                (byte)(90 + 120 * cpu), _curAntenna.R, _curAntenna.G, _curAntenna.B);

            // Startup hello: a brighter, slightly larger presence for a moment.
            if (_hello > 0)
            {
                double h = _hello / 3.0;
                _glow.Opacity = Math.Min(1.0, _glow.Opacity + 0.35 * h);
                _breath.ScaleY += 0.03 * h * Math.Sin(_t * 6.0);
            }

            _blinkTimer -= dt;
            if (_blinkTimer <= 0)
            {
                _blink = 1.0;
                _blinkTimer = 1.6 + new Random(Environment.TickCount).NextDouble() * 3.0;
            }
            _blink = Math.Max(0, _blink - dt * 6.0);

            double eyeScale = eyeOpen * (1 - 0.85 * _blink);
            _eyeScaleL.ScaleY = eyeScale;
            _eyeScaleR.ScaleY = eyeScale;

            double drift = _mood == Mood.Anxious ? 3.0 : 1.4;
            double dx = Math.Sin(_t * (1.3 + cpu) * Math.PI) * drift;
            Canvas.SetLeft(_pupilL, Cx - 24 + dx);
            Canvas.SetLeft(_pupilR, Cx + 14 + dx);

            // Stretch: an obvious "wake up and reach" pose -- the body pulls
            // tall and thin, floats up, the antenna extends, the feet push
            // apart, and it yawns. Runs on a 0..1 progress curve so the
            // anticipation, the big reach, and the settle are all visible.
            double yawn = 0;
            if (_stretch > 0)
            {
                _stretch = Math.Max(0, _stretch - dt * 0.9);
                double es = Math.Sin(_stretch * Math.PI) * 0.12;
                _breath.ScaleY += es;
                _breath.ScaleX -= es * 0.4;
                _stretch = Math.Max(0, _stretch - dt);
                double p = 1 - _stretch / StretchDur;   // 0 -> 1
                if (_stretchP >= 0) p = _stretchP;
                double s;
                if (p < 0.22)
                {
                    double u = p / 0.22;                 // anticipation crouch
                    s = -0.16 * u;
                }
                else if (p < 0.62)
                {
                    double u = (p - 0.22) / 0.40;        // the big reach
                    u = u * u * (3 - 2 * u);
                    s = -0.16 + 1.16 * u;
                }
                else
                {
                    double u = (p - 0.62) / 0.38;        // settle + overshoot
                    u = u * u * (3 - 2 * u);
                    s = 1.0 * (1 - u);
                }

                _breath.ScaleY += 0.46 * s;              // pull tall
                _breath.ScaleX -= 0.17 * s;              // ...and thin
                _bob.Y -= 16 * s;                        // float upward
                _antennaSquash.ScaleY = 1 + 1.7 * Math.Max(0, s);
                _footLPush.X = -10 * s;                  // feet push outward
                _footRPush.X = 10 * s;
                yawn = Math.Max(0, Math.Min(1, s * 1.25));
            }
            else
            {
                _antennaSquash.ScaleY = 1;
                _footLPush.X = 0;
                _footRPush.X = 0;
            }

            _jitter = _mood == Mood.Anxious ? Math.Sin(_t * 40.0) * 1.6 : _jitter * (1 - k);
            Canvas.SetLeft(_stage, _jitter);

            SetMouth(smile, squiggle, yawn);
        }

        // Offline render helper: paint one frame, open the panel, save a PNG.
        public void RenderPreview(string path, double cpu, double mem, double quota, string progress, bool panel)
        {
            _preview = true;
            _pCpu = cpu; _pMem = mem; _pQuota = quota; _pProgress = progress;
            _mood = ComputeMood();
            _t = 0.42;
            Animate(0.016);
            SetPanel(panel);
            if (panel) UpdatePanel();
            RenderTo(path, panel);
        }

        // Offline render of a single frame of the stretch animation, so the
        // motion can be inspected without watching it live.
        public void RenderStretchFrame(string path, double phase)
        {
            _preview = true;
            _mood = Mood.Content;
            _t = 0.42;
            _stretch = StretchDur;
            _stretchP = phase;
            Animate(0.0001);
            RenderTo(path, false);
        }

        void RenderTo(string path, bool panel)
        {
            _stretchP = -1;

            Content = null;   // detach so the canvas can be hosted for offscreen render

            // Render the canvas itself; rendering an unshown Window yields blank.
            double w = PetSize;
            double h = panel ? FullH : CollapsedH;

            Canvas host = new Canvas();
            host.Width = w;
            host.Height = h;
            host.Background = new LinearGradientBrush(
                Color.FromRgb(0x24, 0x2C, 0x3A), Color.FromRgb(0x18, 0x1E, 0x2A),
                new Point(0, 0), new Point(0, 1));
            host.Children.Add(_root);

            host.Measure(new Size(w, h));
            host.Arrange(new Rect(0, 0, w, h));
            host.UpdateLayout();

            int iw = (int)w, ih = (int)h;
            RenderTargetBitmap bmp = new RenderTargetBitmap(iw, ih, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(host);
            PngBitmapEncoder enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (FileStream fs = new FileStream(path, FileMode.Create))
                enc.Save(fs);
        }

        // Live shot: let the window show normally for a moment, then grab its
        // rendered pixels. Also writes the real on-screen position to a sidecar
        // text file, so an off-screen placement would be provable.
        public void PrepareLiveShot(string path)
        {
            DispatcherTimer shot = new DispatcherTimer();
            shot.Interval = TimeSpan.FromMilliseconds(1500);
            shot.Tick += delegate
            {
                shot.Stop();
                try
                {
                    Rect work = SystemParameters.WorkArea;
                    File.WriteAllText(path + ".txt", string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        "windowDip L={0:F1} T={1:F1} W={2:F1} H={3:F1}\n" +
                        "workDip   L={4:F1} T={5:F1} R={6:F1} B={7:F1}\n",
                        Left, Top, ActualWidth, ActualHeight,
                        work.Left, work.Top, work.Right, work.Bottom));

                    int w = (int)Math.Max(1, ActualWidth);
                    int h = (int)Math.Max(1, ActualHeight);
                    RenderTargetBitmap bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(this);
                    PngBitmapEncoder enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    using (FileStream fs = new FileStream(path, FileMode.Create))
                        enc.Save(fs);
                }
                catch { }
                Close();
            };
            shot.Start();
        }
    }
}
