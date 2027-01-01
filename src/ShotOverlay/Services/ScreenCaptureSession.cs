using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ShotOverlay.Services;

public sealed class CaptureSelection : IDisposable
{
    public Bitmap Image { get; }
    public Rectangle ScreenRect { get; }

    public CaptureSelection(Bitmap image, Rectangle screenRect)
    {
        Image = image;
        ScreenRect = screenRect;
    }

    public void Dispose() => Image.Dispose();
}

/// <summary>Снимок всего рабочего стола и интерактивный выбор области поверх замороженного изображения.</summary>
public static class ScreenCaptureSession
{
    public static CaptureSelection? CaptureInteractive()
    {
        IReadOnlyList<DisplayMonitor> monitors = DisplayMonitors.All();
        if (monitors.Count == 0) throw new InvalidOperationException("Не найдено ни одного монитора.");
        Rectangle virtualBounds = DisplayMonitors.VirtualBounds(monitors);

        using var full = new Bitmap(virtualBounds.Width, virtualBounds.Height, PixelFormat.Format32bppRgb);
        CaptureScreen(full, virtualBounds);

        IntPtr previousForeground = NativeMethods.GetForegroundWindow();
        var session = new InteractiveSession(full, virtualBounds, monitors);
        CaptureSelection? result = session.Run();

        if (previousForeground != IntPtr.Zero && NativeMethods.IsWindow(previousForeground))
            NativeMethods.SetForegroundWindow(previousForeground);
        return result;
    }

    /// <summary>Копирует виртуальный экран напрямую через BitBlt (SRCCOPY | CAPTUREBLT), включая слоистые окна.</summary>
    private static void CaptureScreen(Bitmap target, Rectangle virtualBounds)
    {
        using Graphics g = Graphics.FromImage(target);
        IntPtr destDc = g.GetHdc();
        IntPtr sourceDc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            if (sourceDc == IntPtr.Zero)
                throw new InvalidOperationException("Не удалось получить доступ к экрану.");
            bool ok = NativeMethods.BitBlt(destDc, 0, 0, target.Width, target.Height, sourceDc,
                virtualBounds.Left, virtualBounds.Top, NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT);
            if (!ok)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось скопировать изображение экрана.");
        }
        finally
        {
            if (sourceDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, sourceDc);
            g.ReleaseHdc(destDc);
        }
    }

    private sealed class InteractiveSession
    {
        private readonly Bitmap _full;
        private readonly Rectangle _virtualBounds;
        private readonly IReadOnlyList<DisplayMonitor> _monitors;
        private readonly List<SelectorForm> _forms = new();
        private bool _finished;
        private CaptureSelection? _result;

        public InteractiveSession(Bitmap full, Rectangle virtualBounds, IReadOnlyList<DisplayMonitor> monitors)
        {
            _full = full;
            _virtualBounds = virtualBounds;
            _monitors = monitors;
        }

        public CaptureSelection? Run()
        {
            try
            {
                foreach (DisplayMonitor monitor in _monitors)
                {
                    var form = new SelectorForm(this, monitor, _full, _virtualBounds);
                    _forms.Add(form);
                }

                foreach (SelectorForm form in _forms)
                {
                    form.Show();
                    NativeMethods.SetWindowPos(form.Handle, NativeMethods.HWND_TOPMOST,
                        form.Monitor.Bounds.Left, form.Monitor.Bounds.Top,
                        form.Monitor.Bounds.Width, form.Monitor.Bounds.Height,
                        NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
                    NativeMethods.ExcludeFromCapture(form.Handle);
                }

                Point cursor = Cursor.Position;
                SelectorForm? focused = _forms.FirstOrDefault(f => f.Monitor.Bounds.Contains(cursor)) ?? _forms.FirstOrDefault();
                if (focused != null)
                {
                    focused.Activate();
                    NativeMethods.SetForegroundWindow(focused.Handle);
                }

                Application.DoEvents();
                while (!_finished)
                {
                    Application.DoEvents();
                    Thread.Sleep(2);
                }
            }
            finally
            {
                _finished = true;
                foreach (SelectorForm form in _forms.ToList())
                {
                    try
                    {
                        if (!form.IsDisposed) form.Close();
                        form.Dispose();
                    }
                    catch { /* окно уже могло быть закрыто */ }
                }
                _forms.Clear();
            }
            return _result;
        }

        public void Confirm(SelectorForm source, Rectangle localSelection)
        {
            if (_finished) return;
            localSelection.Intersect(new Rectangle(0, 0, source.Monitor.Bounds.Width, source.Monitor.Bounds.Height));
            if (localSelection.Width < 2 || localSelection.Height < 2) return;

            var screenRect = new Rectangle(
                source.Monitor.Bounds.Left + localSelection.Left,
                source.Monitor.Bounds.Top + localSelection.Top,
                localSelection.Width, localSelection.Height);
            var fullRect = new Rectangle(
                screenRect.Left - _virtualBounds.Left,
                screenRect.Top - _virtualBounds.Top,
                screenRect.Width, screenRect.Height);
            fullRect.Intersect(new Rectangle(0, 0, _full.Width, _full.Height));
            if (fullRect.Width < 2 || fullRect.Height < 2) return;

            Bitmap cropped = _full.Clone(fullRect, PixelFormat.Format24bppRgb);
            _result = new CaptureSelection(cropped, screenRect);
            Finish();
        }

        public void Cancel()
        {
            if (_finished) return;
            _result = null;
            Finish();
        }

        public void NotifyFormClosed(SelectorForm form)
        {
            if (_finished) return;
            _result = null;
            Finish();
        }

        private void Finish()
        {
            _finished = true;
            foreach (SelectorForm form in _forms.ToList())
            {
                if (!form.IsDisposed && form.Visible)
                {
                    try { form.Close(); } catch { /* ignore */ }
                }
            }
        }
    }

    private enum ToolbarAction { None, Save, Reset, Cancel }

    private sealed class SelectorForm : Form
    {
        private enum DragMode { None, Creating, Moving, Resizing }

        [Flags]
        private enum ResizeEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

        private static readonly Color Accent = Color.FromArgb(255, 94, 234, 212);
        private static readonly Color Ink = Color.FromArgb(255, 9, 15, 24);
        private static readonly Color TextPrimary = Color.FromArgb(255, 243, 246, 251);
        private static readonly Color TextSecondary = Color.FromArgb(255, 166, 180, 200);

        private readonly InteractiveSession _session;
        private readonly Bitmap _screen;
        private readonly Font _hintTitleFont = new("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Point);
        private readonly Font _hintSubFont = new("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point);
        private readonly Font _labelFont = new("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Point);
        private readonly Font _buttonFont = new("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Point);

        private Rectangle? _selection;
        private Rectangle _startSelection;
        private Point _startMouse;
        private Point _anchor;
        private DragMode _dragMode = DragMode.None;
        private ResizeEdges _resizeEdges = ResizeEdges.None;
        private Point _lastMouse;
        private readonly List<(RectangleF Rect, ToolbarAction Action)> _buttons = new();
        private ToolbarAction _hoverButton = ToolbarAction.None;

        public DisplayMonitor Monitor { get; }

        public SelectorForm(InteractiveSession session, DisplayMonitor monitor, Bitmap full, Rectangle virtualBounds)
        {
            _session = session;
            Monitor = monitor;

            int localW = monitor.Bounds.Width;
            int localH = monitor.Bounds.Height;
            var localSource = new Rectangle(monitor.Bounds.Left - virtualBounds.Left, monitor.Bounds.Top - virtualBounds.Top, localW, localH);
            localSource.Intersect(new Rectangle(0, 0, full.Width, full.Height));
            _screen = new Bitmap(localW, localH, PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(_screen))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                if (localSource.Width > 0 && localSource.Height > 0)
                    g.DrawImage(full, new Rectangle(localSource.X, localSource.Y, localSource.Width, localSource.Height), localSource, GraphicsUnit.Pixel);
            }

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = monitor.Bounds;
            TopMost = true;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            ControlBox = false;
            KeyPreview = true;
            BackColor = Color.Black;
            Cursor = Cursors.Cross;
            Text = "ShotOverlay — выбор области";
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdateStyles();

            Paint += OnPaintSurface;
            MouseDown += OnMouseDownSurface;
            MouseMove += OnMouseMoveSurface;
            MouseUp += OnMouseUpSurface;
            MouseLeave += (_, _) => { _hoverButton = ToolbarAction.None; Invalidate(); };
            FormClosed += (_, _) => _session.NotifyFormClosed(this);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = Monitor.Bounds;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                _session.Cancel();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                if (_selection is Rectangle sel && sel.Width >= 2 && sel.Height >= 2)
                    _session.Confirm(this, sel);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode is Keys.Back or Keys.Delete)
            {
                ResetSelection();
                e.Handled = true;
            }
        }

        private Rectangle BoundsLocal => new(0, 0, Monitor.Bounds.Width, Monitor.Bounds.Height);

        private static Point Clamp(Point p, Rectangle bounds)
        {
            int x = Math.Max(bounds.Left, Math.Min(bounds.Right - 1, p.X));
            int y = Math.Max(bounds.Top, Math.Min(bounds.Bottom - 1, p.Y));
            return new Point(x, y);
        }

        private void ResetSelection()
        {
            _selection = null;
            _dragMode = DragMode.None;
            _resizeEdges = ResizeEdges.None;
            _hoverButton = ToolbarAction.None;
            Capture = false;
            Cursor = Cursors.Cross;
            Invalidate();
        }

        private void OnMouseDownSurface(object? sender, MouseEventArgs e)
        {
            var bounds = BoundsLocal;
            Point p = Clamp(e.Location, bounds);
            _lastMouse = p;

            if (e.Button == MouseButtons.Right)
            {
                if (_selection is Rectangle r && r.Width >= 2 && r.Height >= 2 && _dragMode == DragMode.None) ResetSelection();
                else _session.Cancel();
                return;
            }
            if (e.Button != MouseButtons.Left) return;

            if (_dragMode == DragMode.None && _selection is Rectangle selected && selected.Width >= 2 && selected.Height >= 2)
            {
                ToolbarAction action = HitButton(p);
                if (action == ToolbarAction.Save) { _session.Confirm(this, selected); return; }
                if (action == ToolbarAction.Reset) { ResetSelection(); return; }
                if (action == ToolbarAction.Cancel) { _session.Cancel(); return; }

                ResizeEdges handle = HitHandle(p, selected);
                if (handle != ResizeEdges.None)
                {
                    _dragMode = DragMode.Resizing;
                    _resizeEdges = handle;
                    _startSelection = selected;
                    _startMouse = p;
                    Capture = true;
                    _hoverButton = ToolbarAction.None;
                    Invalidate();
                    return;
                }
                if (selected.Contains(p))
                {
                    _dragMode = DragMode.Moving;
                    _startSelection = selected;
                    _startMouse = p;
                    Capture = true;
                    _hoverButton = ToolbarAction.None;
                    Invalidate();
                    return;
                }
            }

            if (_dragMode == DragMode.None)
            {
                _dragMode = DragMode.Creating;
                _anchor = p;
                _selection = new Rectangle(p.X, p.Y, 0, 0);
                _hoverButton = ToolbarAction.None;
                Capture = true;
                Cursor = Cursors.Cross;
                Invalidate();
            }
        }

        private void OnMouseMoveSurface(object? sender, MouseEventArgs e)
        {
            var bounds = BoundsLocal;
            Point p = Clamp(e.Location, bounds);
            _lastMouse = p;

            if (_dragMode == DragMode.Creating)
            {
                _selection = Rectangle.FromLTRB(Math.Min(_anchor.X, p.X), Math.Min(_anchor.Y, p.Y), Math.Max(_anchor.X, p.X), Math.Max(_anchor.Y, p.Y));
                Invalidate();
                return;
            }
            if (_dragMode == DragMode.Moving && _selection is Rectangle current)
            {
                int dx = p.X - _startMouse.X;
                int dy = p.Y - _startMouse.Y;
                int left = Math.Max(0, Math.Min(bounds.Width - _startSelection.Width, _startSelection.Left + dx));
                int top = Math.Max(0, Math.Min(bounds.Height - _startSelection.Height, _startSelection.Top + dy));
                _selection = new Rectangle(left, top, _startSelection.Width, _startSelection.Height);
                Invalidate();
                return;
            }
            if (_dragMode == DragMode.Resizing)
            {
                int l = _startSelection.Left, t = _startSelection.Top, r = _startSelection.Right, b = _startSelection.Bottom;
                if (_resizeEdges.HasFlag(ResizeEdges.Left)) l = Math.Max(0, Math.Min(r - 1, p.X));
                if (_resizeEdges.HasFlag(ResizeEdges.Top)) t = Math.Max(0, Math.Min(b - 1, p.Y));
                if (_resizeEdges.HasFlag(ResizeEdges.Right)) r = Math.Max(l + 1, Math.Min(bounds.Width, p.X));
                if (_resizeEdges.HasFlag(ResizeEdges.Bottom)) b = Math.Max(t + 1, Math.Min(bounds.Height, p.Y));
                _selection = Rectangle.FromLTRB(l, t, r, b);
                Invalidate();
                return;
            }

            UpdateHover(p);
        }

        private void OnMouseUpSurface(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (_dragMode == DragMode.None) return;
            Point p = Clamp(e.Location, BoundsLocal);
            _lastMouse = p;
            if (_dragMode == DragMode.Creating)
            {
                if (_selection is Rectangle r)
                {
                    if (r.Width < 5 || r.Height < 5) _selection = null;
                    else _selection = r;
                }
            }
            _dragMode = DragMode.None;
            _resizeEdges = ResizeEdges.None;
            Capture = false;
            UpdateHover(p);
            Invalidate();
        }

        private void UpdateHover(Point p)
        {
            ToolbarAction previous = _hoverButton;
            Cursor nextCursor = Cursors.Cross;
            if (_selection is Rectangle sel && sel.Width >= 2 && sel.Height >= 2)
            {
                ToolbarAction overButton = HitButton(p);
                _hoverButton = overButton;
                ResizeEdges handle = overButton == ToolbarAction.None ? HitHandle(p, sel) : ResizeEdges.None;
                if (overButton != ToolbarAction.None) nextCursor = Cursors.Hand;
                else if (handle != ResizeEdges.None) nextCursor = CursorForEdges(handle);
                else if (sel.Contains(p)) nextCursor = Cursors.SizeAll;
            }
            else _hoverButton = ToolbarAction.None;

            if (Cursor != nextCursor) Cursor = nextCursor;
            if (previous != _hoverButton || _dragMode == DragMode.None) Invalidate();
        }

        private static Cursor CursorForEdges(ResizeEdges edges)
        {
            bool lr = edges.HasFlag(ResizeEdges.Left) || edges.HasFlag(ResizeEdges.Right);
            bool tb = edges.HasFlag(ResizeEdges.Top) || edges.HasFlag(ResizeEdges.Bottom);
            if (lr && tb) return (edges.HasFlag(ResizeEdges.Left) && edges.HasFlag(ResizeEdges.Top)) || (edges.HasFlag(ResizeEdges.Right) && edges.HasFlag(ResizeEdges.Bottom))
                ? Cursors.SizeNWSE : Cursors.SizeNESW;
            if (lr) return Cursors.SizeWE;
            if (tb) return Cursors.SizeNS;
            return Cursors.SizeAll;
        }

        private static ResizeEdges HitHandle(Point p, Rectangle s)
        {
            const int tol = 10;
            int midX = s.Left + s.Width / 2;
            int midY = s.Top + s.Height / 2;
            bool nearL = Math.Abs(p.X - s.Left) <= tol;
            bool nearR = Math.Abs(p.X - s.Right) <= tol;
            bool nearT = Math.Abs(p.Y - s.Top) <= tol;
            bool nearB = Math.Abs(p.Y - s.Bottom) <= tol;

            if (nearL && nearT) return ResizeEdges.Left | ResizeEdges.Top;
            if (nearR && nearT) return ResizeEdges.Right | ResizeEdges.Top;
            if (nearL && nearB) return ResizeEdges.Left | ResizeEdges.Bottom;
            if (nearR && nearB) return ResizeEdges.Right | ResizeEdges.Bottom;

            bool horizontalSpan = p.X >= s.Left + tol && p.X <= s.Right - tol;
            bool verticalSpan = p.Y >= s.Top + tol && p.Y <= s.Bottom - tol;
            if (nearT && Math.Abs(p.X - midX) <= tol && horizontalSpan) return ResizeEdges.Top;
            if (nearB && Math.Abs(p.X - midX) <= tol && horizontalSpan) return ResizeEdges.Bottom;
            if (nearL && Math.Abs(p.Y - midY) <= tol && verticalSpan) return ResizeEdges.Left;
            if (nearR && Math.Abs(p.Y - midY) <= tol && verticalSpan) return ResizeEdges.Right;
            return ResizeEdges.None;
        }

        private ToolbarAction HitButton(Point p)
        {
            foreach ((RectangleF rect, ToolbarAction action) in _buttons)
                if (rect.Contains(p)) return action;
            return ToolbarAction.None;
        }

        private static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Max(0.1f, Math.Min(radius * 2f, Math.Min(r.Width, r.Height)));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void FillRound(Graphics g, Color color, RectangleF rect, float radius)
        {
            using GraphicsPath path = RoundRect(rect, radius);
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }

        private static void DrawRound(Graphics g, Color color, float width, RectangleF rect, float radius)
        {
            using GraphicsPath path = RoundRect(rect, radius);
            using var pen = new Pen(color, width);
            g.DrawPath(pen, path);
        }

        private static SizeF Measure(Graphics g, string text, Font font) => g.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic);

        private void OnPaintSurface(object? sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            int w = Monitor.Bounds.Width, h = Monitor.Bounds.Height;
            g.Clear(Color.Black);
            g.DrawImage(_screen, 0, 0, _screen.Width, _screen.Height);

            Rectangle? maybeSelection = _selection;
            Rectangle sel = maybeSelection ?? Rectangle.Empty;
            bool hasSelection = sel.Width >= 2 && sel.Height >= 2;
            _buttons.Clear();

            if (hasSelection)
            {
                using (var dim = new SolidBrush(Color.FromArgb(126, 3, 7, 13)))
                {
                    g.FillRectangle(dim, 0, 0, w, sel.Top);
                    g.FillRectangle(dim, 0, sel.Bottom, w, h - sel.Bottom);
                    g.FillRectangle(dim, 0, sel.Top, sel.Left, sel.Height);
                    g.FillRectangle(dim, sel.Right, sel.Top, w - sel.Right, sel.Height);
                }
                g.DrawImage(_screen, new Rectangle(sel.X, sel.Y, sel.Width, sel.Height), new Rectangle(sel.X, sel.Y, sel.Width, sel.Height), GraphicsUnit.Pixel);

                if (_dragMode != DragMode.Creating)
                {
                    using var shadowPen = new Pen(Color.FromArgb(150, 0, 0, 0), 4f);
                    g.DrawRectangle(shadowPen, sel.X, sel.Y, sel.Width - 1, sel.Height - 1);
                    using var borderPen = new Pen(Accent, 2f);
                    g.DrawRectangle(borderPen, sel.X, sel.Y, sel.Width - 1, sel.Height - 1);
                    DrawHandles(g, sel);
                    DrawSizeLabel(g, sel);
                }

                if (_dragMode == DragMode.None) DrawToolbar(g, sel);
            }
            else
            {
                DrawHint(g, w, h);
            }
        }

        private static void DrawHandles(Graphics g, Rectangle s)
        {
            int midX = s.Left + s.Width / 2, midY = s.Top + s.Height / 2;
            Point[] points =
            {
                new(s.Left, s.Top), new(midX, s.Top), new(s.Right, s.Top),
                new(s.Right, midY), new(s.Right, s.Bottom), new(midX, s.Bottom),
                new(s.Left, s.Bottom), new(s.Left, midY),
            };
            foreach (Point p in points)
            {
                var handle = new RectangleF(p.X - 4.5f, p.Y - 4.5f, 9f, 9f);
                FillRound(g, Color.FromArgb(255, 247, 252, 255), handle, 2.5f);
                DrawRound(g, Accent, 1.6f, handle, 2.5f);
            }
        }

        private void DrawSizeLabel(Graphics g, Rectangle s)
        {
            string text = $"{s.Width} × {s.Height}";
            SizeF measured = Measure(g, text, _labelFont);
            float bw = measured.Width + 18f, bh = measured.Height + 10f;
            float x = s.Left + 9f, y = s.Top + 9f;
            if (s.Width < bw + 20f || s.Height < bh + 20f)
            {
                y = s.Top - bh - 7f;
                if (y < 6f) y = Math.Min(BoundsLocal.Height - bh - 6f, s.Bottom + 7f);
                x = Math.Max(6f, Math.Min(BoundsLocal.Width - bw - 6f, s.Left));
            }
            var rect = new RectangleF(x, y, bw, bh);
            FillRound(g, Color.FromArgb(232, 12, 20, 33), rect, 7f);
            DrawRound(g, Color.FromArgb(100, 94, 234, 212), 1f, rect, 7f);
            using var brush = new SolidBrush(Accent);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(text, _labelFont, brush, rect, format);
        }

        private void DrawToolbar(Graphics g, Rectangle sel)
        {
            var items = new (ToolbarAction Action, string Text, bool Primary)[]
            {
                (ToolbarAction.Save, "Сохранить", true),
                (ToolbarAction.Reset, "Заново", false),
                (ToolbarAction.Cancel, "Отмена", false),
            };
            const float pad = 6f, gap = 4f, buttonH = 36f, barH = 48f;
            float[] widths = new float[items.Length];
            float contentW = 0f;
            for (int i = 0; i < items.Length; i++)
            {
                widths[i] = Math.Max(items[i].Primary ? 104f : 84f, Measure(g, items[i].Text, _buttonFont).Width + 28f);
                contentW += widths[i] + (i > 0 ? gap : 0f);
            }
            float barW = contentW + pad * 2f;
            float barX = sel.Left + (sel.Width - barW) / 2f;
            float barY = sel.Top - barH - 12f;
            if (barY < 10f) barY = sel.Bottom + 12f;
            if (barY + barH > BoundsLocal.Height - 10f) barY = Math.Max(10f, BoundsLocal.Height - barH - 10f);
            barX = Math.Max(10f, Math.Min(BoundsLocal.Width - barW - 10f, barX));

            var barRect = new RectangleF(barX, barY, barW, barH);
            using (GraphicsPath path = RoundRect(barRect, 14f))
            using (var shadow = new SolidBrush(Color.FromArgb(80, 0, 0, 0)))
            {
                using GraphicsPath sh = RoundRect(new RectangleF(barX, barY + 3f, barW, barH), 14f);
                g.FillPath(shadow, sh);
            }
            FillRound(g, Color.FromArgb(242, 15, 23, 36), barRect, 14f);
            DrawRound(g, Color.FromArgb(120, 60, 82, 108), 1f, barRect, 14f);

            float x = barX + pad;
            float y = barY + (barH - buttonH) / 2f;
            for (int i = 0; i < items.Length; i++)
            {
                var item = items[i];
                var rect = new RectangleF(x, y, widths[i], buttonH);
                _buttons.Add((rect, item.Action));
                bool hovered = _hoverButton == item.Action;
                if (item.Primary)
                {
                    Color fill = hovered ? Color.FromArgb(255, 128, 243, 224) : Accent;
                    FillRound(g, fill, rect, 10f);
                }
                else
                {
                    Color fill = hovered ? Color.FromArgb(255, 40, 56, 79) : Color.FromArgb(255, 26, 38, 56);
                    FillRound(g, fill, rect, 10f);
                    DrawRound(g, Color.FromArgb(120, 70, 92, 120), 1f, rect, 10f);
                }
                using var textBrush = new SolidBrush(item.Primary ? Ink : TextPrimary);
                using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(item.Text, _buttonFont, textBrush, rect, format);
                x += widths[i] + gap;
            }
        }

        private void DrawHint(Graphics g, int w, int h)
        {
            string title = "Выделите область скриншота";
            string subtitle = "Потяните мышь, чтобы выбрать  ·  Enter — сохранить  ·  Esc — отмена";
            SizeF ts = Measure(g, title, _hintTitleFont);
            SizeF ss = Measure(g, subtitle, _hintSubFont);
            float bw = Math.Min(w - 32f, Math.Max(ts.Width, ss.Width) + 56f);
            float bh = 86f;
            float bx = (w - bw) / 2f;
            float by = 38f;
            var rect = new RectangleF(bx, by, bw, bh);
            FillRound(g, Color.FromArgb(236, 14, 22, 35), rect, 16f);
            DrawRound(g, Color.FromArgb(150, 94, 234, 212), 1.2f, rect, 16f);
            using var tb = new SolidBrush(TextPrimary);
            using var sb = new SolidBrush(TextSecondary);
            using var cf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
            g.DrawString(title, _hintTitleFont, tb, new RectangleF(bx + 16f, by + 12f, bw - 32f, ts.Height + 4f), cf);
            g.DrawString(subtitle, _hintSubFont, sb, new RectangleF(bx + 16f, by + 45f, bw - 32f, ss.Height + 4f), cf);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _screen.Dispose();
                _hintTitleFont.Dispose();
                _hintSubFont.Dispose();
                _labelFont.Dispose();
                _buttonFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
