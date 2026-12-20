// The pet window: a transparent, always-on-top WPF window.
// Body language (colour, breathing, glow, mouth, eyes) reflects mood, which is
// derived from real CPU / memory plus an AI-quota / agent-progress feed.
// The numeric panel is hidden by default and toggled with a single click.

using System;
using System.Collections.Generic;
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
        Ellipse _glow;
        RadialGradientBrush _glowBrush;
        GradientStop _glowInner;
        ScaleTransform _breath;
        TranslateTransform _bob;
        TransformGroup _group;
        readonly List<Rectangle> _pixelParts = new List<Rectangle>();
        readonly List<Rectangle> _faceParts = new List<Rectangle>();   // 当前表情的眼睛/眼泪像素
        readonly Dictionary<string, string[]> _eyeLFace = new Dictionary<string, string[]>
        {
            { "default", new[] { ".....", ".KKK.", ".KKK.", ".KKK.", ".KKK.", ".KKK.", ".KKK.", "....." } },
            { "happy",   new[] { ".....", ".....", ".KKK.", "KK.KK", "K...K", ".....", ".....", "....." } },
            { "wince",   new[] { ".....", "KK...", ".KKK.", "...KK", ".KKK.", "KK...", ".....", "....." } },
            { "cry",     new[] { ".....", ".KKK.", ".KKK.", ".KKK.", ".KKK.", "..T..", ".TTT.", "..T.." } },
            { "smug",    new[] { ".....", ".....", ".....", "KKKKK", ".KKK.", ".KKK.", ".....", "....." } },
            { "yawn",    new[] { ".....", ".....", ".....", ".....", "KKKKK", ".....", ".....", "....." } },
            { "sleep",   new[] { ".....", ".....", ".....", "K...K", "KK.KK", ".KKK.", ".....", "....." } },
        };
        readonly Dictionary<string, string[]> _eyeRFace = new Dictionary<string, string[]>
        {
            { "default", new[] { ".....", ".KKK.", ".KKK.", ".KKK.", ".KKK.", ".KKK.", ".KKK.", "....." } },
            { "happy",   new[] { ".....", ".....", ".KKK.", "KK.KK", "K...K", ".....", ".....", "....." } },
            { "wince",   new[] { ".....", "...KK", ".KKK.", "KK...", ".KKK.", "...KK", ".....", "....." } },
            { "cry",     new[] { ".....", ".KKK.", ".KKK.", ".KKK.", ".KKK.", "..T..", ".TTT.", "..T.." } },
            { "smug",    new[] { ".....", ".....", ".....", "KKKKK", ".KKK.", ".KKK.", ".....", "....." } },
            { "yawn",    new[] { ".....", ".....", ".....", ".....", "KKKKK", ".....", ".....", "....." } },
            { "sleep",   new[] { ".....", ".....", ".....", "K...K", "KK.KK", ".KKK.", ".....", "....." } },
        };
        const double Pixel = 9;
        const double PetLeft = 58, PetTop = 78;
        static readonly Color ClawdBody = Color.FromRgb(0xD7, 0x77, 0x57);
        string _face = "";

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
        Color _curTop = Color.FromRgb(0xD7, 0x77, 0x57);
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
        bool _airborne;
        double _throwVx, _throwVy;
        const double Gravity = 2600.0;      // physics-clawd-pet: DEFAULT_TUNING.gravity
        const double Bounce = 0.38;         // floorRestitution
        readonly VelocitySampler _vel = new VelocitySampler(400);

        // Clawd 播片（来自 reference/physics-clawd-pet 的动画 GIF，帧序列）
        ClipLibrary _clips;
        Image _clipImage;
        Clip _clip;
        string _clipName;
        int _clipFrame;
        double _clipTime;
        bool _clipLoop;
        bool _procVisible = true;
        Mood _prevMood = Mood.Content;

        // 窗口固定铺满工作区，宠物在窗口内移动（不再移动窗口本身）。
        // AllowsTransparency 的分层窗口在部分显卡/驱动上拖动会留残影，
        // 改成“窗口不动、只动内容”从根上规避。
        Canvas _outer;
        double _petX, _petY;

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
            // 窗口铺满主屏工作区；宠物位置由 _petX/_petY 控制
            Rect work = SystemParameters.WorkArea;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = work.Left;
            Top = work.Top;
            Width = work.Width;
            Height = work.Height;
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
            _root = new Canvas { Width = PetSize, Height = FullH };
            _hitArea = new Rectangle { Width = PetSize, Height = PetSize, Fill = Brushes.Transparent };
            Canvas.SetTop(_hitArea, Head); _root.Children.Add(_hitArea);
            _stage = new Canvas { Width = PetSize, Height = PetSize };
            Canvas.SetTop(_stage, Head); _root.Children.Add(_stage);
            _group = new TransformGroup();
            _breath = new ScaleTransform(1, 1, Cx, Cy);
            _bob = new TranslateTransform();
            _group.Children.Add(_breath); _group.Children.Add(_bob); _stage.RenderTransform = _group;
            _glow = new Ellipse { Width = 190, Height = 160 };
            _glowInner = new GradientStop(Color.FromArgb(120, 0xD7, 0x77, 0x57), 0.55);
            _glowBrush = new RadialGradientBrush();
            _glowBrush.GradientStops.Add(_glowInner);
            _glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0xD7, 0x77, 0x57), 1));
            _glow.Fill = _glowBrush; Canvas.SetLeft(_glow, Cx - 95); Canvas.SetTop(_glow, Cy - 66);
            _glow.Opacity = 0.22; _stage.Children.Add(_glow);

            AddPart(2, 0, 12, 8); // shell
            AddPart(0, 4, 2, 2); AddPart(14, 4, 2, 2); // claws
            AddPart(3, 8, 1, 2); AddPart(5, 8, 1, 2);
            AddPart(10, 8, 1, 2); AddPart(12, 8, 1, 2);
            ApplyFace("default");

            _clips = new ClipLibrary(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets"));
            _clipImage = new Image
            {
                Width = 240, Height = 168, Stretch = Stretch.Uniform,
                Visibility = Visibility.Collapsed, IsHitTestVisible = false,
                SnapsToDevicePixels = true,
            };
            Canvas.SetLeft(_clipImage, 10);   // 画布锚点 x=120 -> 角色中心 x=130
            Canvas.SetTop(_clipImage, 0);     // 画布底边 y=168 = 脚底
            _stage.Children.Add(_clipImage);

            Rect work = SystemParameters.WorkArea;
            _outer = new Canvas { Width = work.Width, Height = work.Height };
            _outer.Children.Add(_root);
            Canvas.SetLeft(_root, _petX);
            Canvas.SetTop(_root, _petY);
            Content = _outer;
        }

        // 按 skin.json 的 5×8 眼睛像素图绘制当前表情
        void ApplyFace(string face)
        {
            if (face == _face) return;
            _face = face;

            string[] patL, patR;
            if (!_eyeLFace.TryGetValue(face, out patL)) patL = _eyeLFace["default"];
            if (!_eyeRFace.TryGetValue(face, out patR)) patR = _eyeRFace["default"];

            foreach (Rectangle r in _faceParts)
            {
                _stage.Children.Remove(r);
                _pixelParts.Remove(r);
            }
            _faceParts.Clear();

            const double eyeW = 1.6667, eyeH = 2.6667;   // skin.json 里眼睛的格子尺寸
            double cw = Pixel * eyeW / 5.0;
            double ch = Pixel * eyeH / 8.0;

            for (int side = 0; side < 2; side++)
            {
                double bx = PetLeft + Pixel * (side == 0 ? 3.6667 : 10.6667);
                double by = PetTop + Pixel * 1.6667;
                string[] pat = side == 0 ? patL : patR;

                for (int row = 0; row < 8; row++)
                {
                    string line = pat[row];
                    for (int col = 0; col < 5 && col < line.Length; col++)
                    {
                        char c = line[col];
                        if (c == '.') continue;
                        Color color = c == 'T'
                            ? Color.FromRgb(0x8F, 0xD0, 0xFF)     // 眼泪
                            : Color.FromRgb(0x14, 0x14, 0x13);    // 眼睛
                        var r = new Rectangle
                        {
                            Width = cw, Height = ch,
                            Fill = new SolidColorBrush(color),
                            SnapsToDevicePixels = true,
                            // 播片期间新生成的表情像素也要隐藏，否则会叠在动画上
                            Visibility = _procVisible ? Visibility.Visible : Visibility.Collapsed,
                        };
                        Canvas.SetLeft(r, bx + col * cw);
                        Canvas.SetTop(r, by + row * ch);
                        _stage.Children.Add(r);
                        _pixelParts.Add(r);
                        _faceParts.Add(r);
                    }
                }
            }
        }

        // Mood → 表情（对应 skin.json 的 faces）
        static string FaceFor(Mood m)
        {
            switch (m)
            {
                case Mood.Energetic: return "happy";
                case Mood.Tired:     return "yawn";
                case Mood.Anxious:   return "wince";
                case Mood.Sleepy:    return "sleep";
                default:             return "default";
            }
        }

        Rectangle AddPart(int x, int y, int w, int h, Color? color = null)
        {
            var r = new Rectangle { Width = Pixel * w, Height = Pixel * h,
                Fill = new SolidColorBrush(color ?? ClawdBody),
                SnapsToDevicePixels = true };
            Canvas.SetLeft(r, PetLeft + Pixel * x); Canvas.SetTop(r, PetTop + Pixel * y);
            _stage.Children.Add(r); _pixelParts.Add(r); return r;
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
            Left = work.Left;
            Top = work.Top;
            Width = work.Width;
            Height = work.Height;
            _outer.Width = work.Width;
            _outer.Height = work.Height;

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
                        _petX = px - work.Left;
                        _petY = py - work.Top;
                        placed = true;
                    }
                }
            }
            catch { }

            if (!placed)
            {
                _petX = 48;
                _petY = Math.Max(0, (work.Height - CollapsedH) / 2);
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
                    "pet      L={4:F1} T={5:F1} W={6:F1} H={7:F1}\n" +
                    "dpiX={8:F2} dpiY={9:F2}\n",
                    work.Left, work.Top, work.Right, work.Bottom,
                    work.Left + _petX, work.Top + _petY, PetSize, _panelOpen ? FullH : CollapsedH,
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
            double boxH = _panelOpen ? FullH : CollapsedH;
            double maxX = Math.Max(0, work.Width - PetSize);
            double maxY = Math.Max(0, work.Height - boxH);
            if (_petX > maxX) _petX = maxX;
            if (_petY > maxY) _petY = maxY;
            if (_petX < 0) _petX = 0;
            if (_petY < 0) _petY = 0;
            ApplyPetPosition();
        }

        void ApplyPetPosition()
        {
            if (_root != null)
            {
                Canvas.SetLeft(_root, _petX);
                Canvas.SetTop(_root, _petY);
            }
        }

        void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            Point pos = e.GetPosition(this);
            // 面板区域用“根画布坐标”判断（窗口现在铺满工作区，pos 是窗口坐标）
            Point rp = e.GetPosition(_root);
            // 点击面板时不要开始拖动（也不触发开关面板）
            if (_panelOpen && rp.X >= PanelX && rp.X <= PanelX + PanelW &&
                rp.Y >= PanelY && rp.Y <= PanelY + PanelH)
                return;

            _dragging = true;
            _moved = false;
            _dragStart = pos;
            _throwVx = _throwVy = 0;
            _airborne = false;
            _winStart = new Point(_petX, _petY);
            // 轨迹必须用屏幕坐标：窗口跟着鼠标移动，窗口内坐标几乎不变，测不出速度
            Point sp = ScreenPoint(e);
            _vel.Clear();
            _vel.Add(Environment.TickCount, sp.X, sp.Y);
            CaptureMouse();
        }

        Point ScreenPoint(MouseEventArgs e)
        {
            Point p = PointToScreen(e.GetPosition(this));
            PresentationSource src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
                p = src.CompositionTarget.TransformFromDevice.Transform(p);
            return p;
        }

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
            Point p = e.GetPosition(this);
            Point sp = ScreenPoint(e);
            _vel.Add(Environment.TickCount, sp.X, sp.Y);
            double dx = p.X - _dragStart.X;
            double dy = p.Y - _dragStart.Y;
            if (!_moved && (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)) _moved = true;
            if (_moved)
            {
                _petX = _winStart.X + dx;
                _petY = _winStart.Y + dy;
                ClampToWorkArea();
            }
        }

        void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            if (!_moved) SetPanel(!_panelOpen);
            else
            {
                double now = Environment.TickCount;
                double vx, vy;
                _vel.Velocity(now, 80, out vx, out vy);   // throwWindowMs = 80
                if (_vel.IdleMs(now) > 100) { vx = 0; vy = 0; }   // 松手前已经停住
                _throwVx = Math.Max(-2400, Math.Min(2400, vx * 0.95));   // throwMul = 0.95
                _throwVy = Math.Max(-2400, Math.Min(2400, vy * 0.95));
                _airborne = Math.Abs(_throwVx) + Math.Abs(_throwVy) > 180;
                if (!_airborne) { ClampToWorkArea(); SavePosition(); }
            }
        }

        void SavePosition()
        {
            try
            {
                string posPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "deskpet_pos.txt");
                Rect work = SystemParameters.WorkArea;
                System.IO.File.WriteAllText(posPath,
                    string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0:F0},{1:F0}", work.Left + _petX, work.Top + _petY));
            }
            catch { }
        }

        void OnRightClick(object sender, MouseButtonEventArgs e)
        {
            if (ContextMenu != null)
            {
                ContextMenu.PlacementTarget = this;
                // 窗口现在铺满工作区，菜单必须跟随鼠标，否则会跑到屏幕左上角
                ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                ContextMenu.IsOpen = true;
            }
        }

        void SetPanel(bool open)
        {
            _panelOpen = open;
            _panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            // 窗口本身不再改大小；面板展开/收起后重新夹紧宠物位置
            ClampToWorkArea();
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

            if (_airborne && !_dragging && !_preview)
            {
                Rect work = SystemParameters.WorkArea;
                _throwVy += Gravity * dt;
                _petX += _throwVx * dt;
                _petY += _throwVy * dt;
                double right = Math.Max(0, work.Width - PetSize);
                double bottom = Math.Max(0, work.Height - (_panelOpen ? FullH : CollapsedH));
                if (_petX < 0) { _petX = 0; _throwVx = Math.Abs(_throwVx) * Bounce; }
                else if (_petX > right) { _petX = right; _throwVx = -Math.Abs(_throwVx) * Bounce; }
                if (_petY < 0) { _petY = 0; _throwVy = Math.Abs(_throwVy) * Bounce; }
                else if (_petY > bottom)
                {
                    _petY = bottom;
                    if (_throwVy > 180) _throwVy = -_throwVy * Bounce;
                    else _throwVy = 0;
                    _throwVx *= 0.70;   // physics-clawd-pet: floorFriction
                }
                if (Math.Abs(_throwVy) < 8 && Math.Abs(_throwVx) < 8 && _petY >= bottom - 0.5)
                {
                    _airborne = false;
                    _throwVx = _throwVy = 0;
                    ClampToWorkArea();
                    SavePosition();
                }
                ApplyPetPosition();
            }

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
            // 预览模式：直接按 progress 决定，方便逐个验证表情（不被额度/CPU 默认值干扰）
            if (_preview)
            {
                switch (Progress)
                {
                    case "generating":
                    case "thinking": return Mood.Energetic;
                    case "stuck":    return Mood.Tired;
                    case "error":    return Mood.Anxious;
                    default:         return Mood.Content;
                }
            }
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

        // ---- Clawd 播片 ----
        // 拖动 -> dangle；抛出后在空中 -> tumble；休眠 -> sleep；报错瞬间 -> zap
        void UpdateClipTriggers()
        {
            if (_dragging)
            {
                PlayClip("dangle", true);
            }
            else if (_airborne)
            {
                PlayClip("tumble", true);
            }
            else
            {
                if (_clipName == "dangle" || _clipName == "tumble") StopClip();

                if (_mood == Mood.Sleepy)
                {
                    PlayClip("sleep", true);
                }
                else if (_mood == Mood.Energetic)
                {
                    // AI 正在干活 → 敲电脑（官方 clawd-typing）
                    PlayClip("typing", true);
                }
                else
                {
                    if (_clipName == "sleep" || _clipName == "typing") StopClip();
                    if (_mood == Mood.Anxious && _prevMood != Mood.Anxious && _clipName == null)
                        PlayClip("zap", false);
                }
            }
            _prevMood = _mood;
        }

        void PlayClip(string name, bool loop)
        {
            if (_clipName == name) return;
            if (_clips == null || !_clips.Has(name)) return;
            Clip c = _clips.Get(name);
            if (c == null) return;

            _clip = c;
            _clipName = name;
            _clipLoop = loop;
            _clipFrame = 0;
            _clipTime = 0;
            _clipImage.Height = c.H;
            Canvas.SetTop(_clipImage, 168 - c.H);   // 画布底边对齐脚底
            _clipImage.Source = c.Frames[0];
            _clipImage.Visibility = Visibility.Visible;
            SetProcVisible(false);
        }

        void StopClip()
        {
            if (_clipName == null) return;
            _clipName = null;
            _clip = null;
            _clipImage.Visibility = Visibility.Collapsed;
            _clipImage.Source = null;
            SetProcVisible(true);
        }

        void SetProcVisible(bool visible)
        {
            _procVisible = visible;
            Visibility v = visible ? Visibility.Visible : Visibility.Collapsed;
            foreach (Rectangle r in _pixelParts) r.Visibility = v;
        }

        void UpdateClip(double dt)
        {
            if (_clip == null) return;
            _clipTime += dt * 1000.0;
            while (_clipTime >= _clip.Delays[_clipFrame])
            {
                _clipTime -= _clip.Delays[_clipFrame];
                _clipFrame++;
                if (_clipFrame >= _clip.Frames.Length)
                {
                    if (_clipLoop) _clipFrame = 0;
                    else { StopClip(); return; }
                }
            }
            _clipImage.Source = _clip.Frames[_clipFrame];
        }

        // 离线渲染一帧播片，用于验证素材与对齐（--clip out.png name [frame]）
        public void RenderClipPreview(string path, string name, int frame)
        {
            _preview = true;
            if (_clips == null || !_clips.Has(name)) return;
            Clip c = _clips.Get(name);
            if (c == null) return;
            int i = Math.Max(0, Math.Min(frame, c.Frames.Length - 1));
            _clipImage.Height = c.H;
            Canvas.SetTop(_clipImage, 168 - c.H);
            _clipImage.Source = c.Frames[i];
            _clipImage.Visibility = Visibility.Visible;
            SetProcVisible(false);
            _mood = Mood.Content;
            _t = 0.42;
            RenderTo(path, false);
        }

        void Animate(double dt)
        {
            if (!_preview) UpdateClipTriggers();
            UpdateClip(dt);

            double speed = _mood == Mood.Sleepy ? 0.65 : (_mood == Mood.Energetic ? 2.4 : 1.45);
            double amp = _mood == Mood.Sleepy ? 0.025 : 0.045;
            double pulse = Math.Sin(_t * speed * Math.PI);
            bool clipActive = _clip != null;
            if (clipActive)
            {
                // 播片自带动作，整张 stage 不再呼吸/上下浮动（否则敲电脑时电脑会跟着漂）
                _breath.ScaleY = 1;
                _breath.ScaleX = 1;
                _bob.Y = 0;
            }
            else
            {
                _breath.ScaleY = 1 + pulse * amp;
                _breath.ScaleX = 1 - pulse * amp * 0.35;
                _bob.Y = Math.Sin(_t * speed * 1.1 * Math.PI) * (_mood == Mood.Sleepy ? 1 : 3);
            }
            double cpu = Cpu / 100.0;
            _glow.Opacity = 0.12 + cpu * (0.22 + 0.15 * (0.5 + 0.5 * Math.Sin(_t * 2)));
            _glowInner.Color = Color.FromArgb(100, ClawdBody.R, ClawdBody.G, ClawdBody.B);
            _blinkTimer -= dt;
            if (_blinkTimer <= 0) { _blink = 1; _blinkTimer = 1.8 + new Random(Environment.TickCount).NextDouble() * 3; }
            _blink = Math.Max(0, _blink - dt * 6);

            // 表情：眨眼时闭眼（yawn 图案的横线眼）；报错时带泪（cry）
            string wantFace = FaceFor(_mood);
            if (_mood == Mood.Anxious && _state.AgentError) wantFace = "cry";
            else if (_blink > 0.5 && _mood != Mood.Sleepy) wantFace = "yawn";
            ApplyFace(wantFace);
            double stretch = 0;
            if (_stretch > 0)
            {
                _stretch = Math.Max(0, _stretch - dt);
                if (!clipActive)
                {
                    double phase = _stretchP >= 0 ? _stretchP : 1 - _stretch / StretchDur;
                    stretch = Math.Sin(Math.Max(0, Math.Min(1, phase)) * Math.PI);
                    _breath.ScaleY += 0.18 * stretch; _breath.ScaleX -= 0.06 * stretch; _bob.Y -= 8 * stretch;
                }
            }
            foreach (Rectangle r in _pixelParts) r.RenderTransform = new TranslateTransform(0, -stretch * 4);
            _jitter = _mood == Mood.Anxious ? Math.Sin(_t * 40) * 1.6 : _jitter * 0.9;
            Canvas.SetLeft(_stage, _jitter);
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

            // 从 _outer 里摘下来，才能挂到离屏宿主上（一个元素只能有一个视觉父级）
            if (_root.Parent is Panel)
                ((Panel)_root.Parent).Children.Remove(_root);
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
                        "petDip    L={0:F1} T={1:F1} W={2:F1} H={3:F1}\n" +
                        "workDip   L={4:F1} T={5:F1} R={6:F1} B={7:F1}\n",
                        work.Left + _petX, work.Top + _petY, PetSize,
                        _panelOpen ? FullH : CollapsedH,
                        work.Left, work.Top, work.Right, work.Bottom));

                    int w = (int)Math.Max(1, PetSize);
                    int h = (int)Math.Max(1, _panelOpen ? FullH : CollapsedH);
                    RenderTargetBitmap bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(_root);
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


