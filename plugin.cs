// CapsLock Lite 全局批注插件
// 版本：1.0.3
// 适用：CapsLock Lite 1.3.0（插件契约 1）
// 许可：MIT（见分发包内 LICENSE）
//
// 只有一个动作：开关全局批注。
// 按一次冻结屏幕并显示批注层；再按一次（或 Esc / 关闭按钮）退出。
//
// 批注层内置：画笔、橡皮擦、矩形框、椭圆框、箭头、马赛克，
// 以及撤销 / 重做 / 清空 / 复制到剪贴板 / 导出 PNG。
// 导出范围自动跟随批注所在屏幕：单屏批注只导出该屏，跨屏批注导出联合区域。
//
// 批注层内快捷键：
//   P / 1  画笔          E / 2  橡皮擦
//   R / 3  矩形框        O / 4  椭圆框
//   A / 5  箭头          M / 6  马赛克
//   Ctrl+Z 撤销          Ctrl+Y 重做
//   Delete 清空          Ctrl+C / Enter 复制并退出
//   Ctrl+S 导出 PNG      [ ] / 鼠标滚轮 调线宽
//   Esc 退出
//
// 只使用 C# 5 语法；只调用插件契约与 WinForms 公开 API。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using CapsLockLite;

namespace CapsLockLite.Plugins.Annotation
{
    // ------------------------------------------------------------------
    // 插件入口：只暴露一个动作
    // ------------------------------------------------------------------

    public sealed class AnnotationPlugin : IPlugin
    {
        public AnnotationPlugin()
        {
            // 宿主退出时收起批注层，避免留下一个顶层窗口。
            Application.ApplicationExit += delegate { AnnotationService.Shutdown(); };
        }

        public string Id { get { return "com.capslocklite.annotation"; } }
        public string Name { get { return "全局批注"; } }
        public string Version { get { return "1.0.3"; } }
        public string Author { get { return "CapsLock Lite 社区"; } }
        public string Description { get { return "冻结屏幕并在上面批注：提供画笔、橡皮擦、矩形、椭圆、箭头、马赛克等工具，可复制到剪贴板或导出 PNG。"; } }

        public IPluginAction[] CreateActions()
        {
            return new IPluginAction[] { new ToggleAnnotationAction() };
        }
    }

    internal sealed class ToggleAnnotationAction : IPluginAction
    {
        public string Id { get { return "toggle"; } }
        public string Category { get { return "批注"; } }
        public string Name { get { return "开关全局批注"; } }
        public string Description { get { return "按一次进入批注层，再按一次退出；Esc 也可以退出。"; } }
        public ActionParamKind ParamKind { get { return ActionParamKind.None; } }
        public string DefaultParam { get { return string.Empty; } }
        public bool Repeatable { get { return false; } }

        public void Execute(PluginContext context)
        {
            AnnotationService.Toggle(context);
        }
    }

    // ------------------------------------------------------------------
    // 批注层生命周期
    // ------------------------------------------------------------------

    internal static class AnnotationService
    {
        private static AnnotationForm _form;
        private static bool _starting;

        public static bool IsOpen
        {
            get
            {
                AnnotationForm form = _form;
                return form != null && !form.IsDisposed;
            }
        }

        public static void Toggle(PluginContext context)
        {
            AnnotationForm open = _form;
            if (open != null && !open.IsDisposed)
            {
                _form = null;
                try { open.CloseWithReport("已退出全局批注。"); }
                catch (Exception ex) { if (context != null) context.Log("关闭批注层失败：" + ex); }
                return;
            }

            if (_starting) return;
            _starting = true;

            Bitmap screen = null;
            AnnotationForm created = null;
            try
            {
                // 让 Caps 组合键先松开，避免状态条/按键提示被截进冻结画面。
                Thread.Sleep(160);

                Rectangle bounds = SystemInformation.VirtualScreen;
                if (bounds.Width <= 0 || bounds.Height <= 0)
                {
                    if (context != null) context.Error("无法获取屏幕尺寸。");
                    return;
                }

                screen = Capture(bounds);
                if (screen == null)
                {
                    if (context != null) context.Error("无法捕获屏幕，请稍后重试。");
                    return;
                }

                created = new AnnotationForm(screen, bounds, context);
                screen = null; // 所有权交给窗体

                _form = created;
                created.FormClosed += delegate
                {
                    if (object.ReferenceEquals(_form, created)) _form = null;
                };

                created.Show();
                created.ActivateOverlay();

                if (context != null)
                    context.Report("批注已开启：P 画笔 · E 橡皮 · Ctrl+S 导出 · Esc 退出。");
            }
            catch (Exception ex)
            {
                if (screen != null) screen.Dispose();
                if (created != null && !created.IsDisposed)
                {
                    try { created.CloseSilently(); } catch { }
                    try { created.Dispose(); } catch { }
                }
                _form = null;
                if (context != null)
                {
                    context.Error("打开批注失败：" + ex.Message);
                    context.Log(ex.ToString());
                }
            }
            finally
            {
                _starting = false;
            }
        }

        public static void Shutdown()
        {
            AnnotationForm form = _form;
            _form = null;
            if (form == null || form.IsDisposed) return;
            try { form.CloseSilently(); }
            catch { }
        }

        private static Bitmap Capture(Rectangle bounds)
        {
            Bitmap bitmap = null;
            try
            {
                bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bitmap.Size,
                        CopyPixelOperation.SourceCopy);
                }
                return bitmap;
            }
            catch
            {
                if (bitmap != null) bitmap.Dispose();
                return null;
            }
        }
    }

    // ------------------------------------------------------------------
    // 工具、颜色与尺寸
    // ------------------------------------------------------------------

    internal enum AnnotationTool
    {
        Pen = 0,
        Eraser = 1,
        Rect = 2,
        Ellipse = 3,
        Arrow = 4,
        Mosaic = 5
    }

    internal static class AnnotationStyle
    {
        public static readonly Color Accent = Color.FromArgb(255, 56, 116, 255);
        public static readonly Color[] PaletteColors = new Color[]
        {
            Color.FromArgb(255, 255, 59, 48),
            Color.FromArgb(255, 255, 149, 0),
            Color.FromArgb(255, 255, 214, 10),
            Color.FromArgb(255, 52, 199, 89),
            Color.FromArgb(255, 50, 173, 230),
            Color.FromArgb(255, 10, 132, 255),
            Color.FromArgb(255, 191, 90, 242),
            Color.FromArgb(255, 255, 45, 85),
            Color.FromArgb(255, 255, 255, 255),
            Color.FromArgb(255, 0, 0, 0)
        };
        public static readonly string[] PaletteNames = new string[]
        {
            "红色", "橙色", "黄色", "绿色", "青色",
            "蓝色", "紫色", "粉色", "白色", "黑色"
        };
        public static readonly int[] WidthSteps = new int[] { 2, 3, 4, 6, 9, 14 };
    }

    // ------------------------------------------------------------------
    // 通用绘制与几何
    // ------------------------------------------------------------------

    internal static class Ui
    {
        public static GraphicsPath Rounded(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float diameter = Math.Max(1f, radius) * 2f;
            if (diameter > bounds.Width) diameter = bounds.Width;
            if (diameter > bounds.Height) diameter = bounds.Height;
            if (diameter <= 0f)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180f, 90f);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270f, 90f);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0f, 90f);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public static bool IsLight(Color color)
        {
            return (color.R * 299 + color.G * 587 + color.B * 114) / 1000 > 160;
        }
    }

    internal static class Geo
    {
        public static Rectangle Normalize(Point a, Point b)
        {
            return Rectangle.FromLTRB(
                Math.Min(a.X, b.X),
                Math.Min(a.Y, b.Y),
                Math.Max(a.X, b.X),
                Math.Max(a.Y, b.Y));
        }

        public static Rectangle Clamp(Rectangle rect, Rectangle bounds)
        {
            int left = Math.Max(bounds.Left, rect.Left);
            int top = Math.Max(bounds.Top, rect.Top);
            int right = Math.Min(bounds.Right, rect.Right);
            int bottom = Math.Min(bounds.Bottom, rect.Bottom);
            if (right < left) right = left;
            if (bottom < top) bottom = top;
            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        public static Point Square(Point start, Point end)
        {
            int dx = end.X - start.X;
            int dy = end.Y - start.Y;
            int size = Math.Max(Math.Abs(dx), Math.Abs(dy));
            return new Point(
                start.X + (dx < 0 ? -size : size),
                start.Y + (dy < 0 ? -size : size));
        }

        public static Point Snap(Point start, Point end)
        {
            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.5) return end;

            double step = Math.PI / 4.0;
            double angle = Math.Atan2(dy, dx);
            double snapped = Math.Round(angle / step) * step;
            return new Point(
                start.X + (int)Math.Round(Math.Cos(snapped) * length),
                start.Y + (int)Math.Round(Math.Sin(snapped) * length));
        }

        public static double Distance(Point a, Point b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public static double DistanceToSegment(Point p, Point a, Point b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            if (dx == 0 && dy == 0) return Distance(p, a);

            double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (dx * dx + dy * dy);
            if (t < 0.0) t = 0.0;
            if (t > 1.0) t = 1.0;
            double px = a.X + t * dx;
            double py = a.Y + t * dy;
            double ex = p.X - px;
            double ey = p.Y - py;
            return Math.Sqrt(ex * ex + ey * ey);
        }
    }

    // ------------------------------------------------------------------
    // 形状
    // ------------------------------------------------------------------

    internal abstract class AnnotationShape
    {
        protected AnnotationShape(Color ink, float strokeWidth)
        {
            Ink = ink;
            StrokeWidth = Math.Max(1f, strokeWidth);
        }

        public Color Ink { get; set; }
        public float StrokeWidth { get; set; }

        public abstract void Draw(Graphics g);
        public abstract bool HitTest(Point p, float tolerance);
        public abstract Rectangle GetBounds();
        public virtual void Dispose() { }
    }

    internal sealed class PenShape : AnnotationShape
    {
        private readonly List<Point> _points = new List<Point>();

        public PenShape(Color ink, float strokeWidth)
            : base(ink, strokeWidth)
        {
        }

        public IList<Point> Points { get { return _points; } }

        public void AddPoint(Point point)
        {
            if (_points.Count > 0)
            {
                Point last = _points[_points.Count - 1];
                int dx = point.X - last.X;
                int dy = point.Y - last.Y;
                if (dx * dx + dy * dy < 2) return;
            }
            _points.Add(point);
        }

        public override void Draw(Graphics g)
        {
            if (_points.Count == 0) return;

            if (_points.Count == 1)
            {
                float diameter = Math.Max(2f, StrokeWidth);
                using (SolidBrush brush = new SolidBrush(Ink))
                {
                    Point p = _points[0];
                    g.FillEllipse(brush, p.X - diameter / 2f, p.Y - diameter / 2f,
                        diameter, diameter);
                }
                return;
            }

            using (Pen pen = new Pen(Ink, StrokeWidth))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, _points.ToArray());
            }
        }

        public override bool HitTest(Point p, float tolerance)
        {
            float limit = tolerance + StrokeWidth / 2f;
            if (_points.Count == 1)
                return Geo.Distance(p, _points[0]) <= limit;

            for (int i = 1; i < _points.Count; i++)
            {
                if (Geo.DistanceToSegment(p, _points[i - 1], _points[i]) <= limit)
                    return true;
            }
            return false;
        }

        public override Rectangle GetBounds()
        {
            if (_points.Count == 0) return Rectangle.Empty;

            int minX = _points[0].X;
            int minY = _points[0].Y;
            int maxX = minX;
            int maxY = minY;
            for (int i = 1; i < _points.Count; i++)
            {
                if (_points[i].X < minX) minX = _points[i].X;
                if (_points[i].Y < minY) minY = _points[i].Y;
                if (_points[i].X > maxX) maxX = _points[i].X;
                if (_points[i].Y > maxY) maxY = _points[i].Y;
            }

            Rectangle bounds = Rectangle.FromLTRB(minX, minY, maxX, maxY);
            int pad = (int)Math.Ceiling(Math.Max(2f, StrokeWidth) / 2f) + 2;
            bounds.Inflate(pad, pad);
            return bounds;
        }
    }

    internal sealed class BoxShape : AnnotationShape
    {
        public BoxShape(Color ink, float strokeWidth, bool isEllipse)
            : base(ink, strokeWidth)
        {
            IsEllipse = isEllipse;
        }

        public Rectangle Rect;
        public bool IsEllipse;

        public override void Draw(Graphics g)
        {
            if (Rect.Width < 1 && Rect.Height < 1) return;
            using (Pen pen = new Pen(Ink, StrokeWidth))
            {
                if (IsEllipse)
                    g.DrawEllipse(pen, Rect);
                else
                    g.DrawRectangle(pen, Rect);
            }
        }

        public override bool HitTest(Point p, float tolerance)
        {
            float limit = tolerance + StrokeWidth / 2f;
            if (Rect.Width < 1 || Rect.Height < 1)
                return Geo.Distance(p, new Point(Rect.Left, Rect.Top)) <= limit;

            if (IsEllipse)
            {
                float rx = Rect.Width / 2f;
                float ry = Rect.Height / 2f;
                float nx = (p.X - (Rect.Left + rx)) / rx;
                float ny = (p.Y - (Rect.Top + ry)) / ry;
                double d = Math.Sqrt(nx * nx + ny * ny);
                double rim = Math.Abs(d - 1.0) * Math.Min(rx, ry);
                return rim <= limit;
            }

            bool nearVertical =
                (Math.Abs(p.X - Rect.Left) <= limit || Math.Abs(p.X - Rect.Right) <= limit) &&
                p.Y >= Rect.Top - limit && p.Y <= Rect.Bottom + limit;
            bool nearHorizontal =
                (Math.Abs(p.Y - Rect.Top) <= limit || Math.Abs(p.Y - Rect.Bottom) <= limit) &&
                p.X >= Rect.Left - limit && p.X <= Rect.Right + limit;
            return nearVertical || nearHorizontal;
        }

        public override Rectangle GetBounds()
        {
            Rectangle bounds = Rect;
            int pad = (int)Math.Ceiling(StrokeWidth / 2f) + 2;
            bounds.Inflate(pad, pad);
            return bounds;
        }
    }

    internal sealed class ArrowShape : AnnotationShape
    {
        public ArrowShape(Color ink, float strokeWidth, Point start, Point end)
            : base(ink, strokeWidth)
        {
            Start = start;
            End = end;
        }

        public Point Start;
        public Point End;

        public override void Draw(Graphics g)
        {
            double dx = End.X - Start.X;
            double dy = End.Y - Start.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1.0) return;

            double ux = dx / length;
            double uy = dy / length;
            float head = Math.Max(10f, StrokeWidth * 3.6f);
            if (head > length) head = (float)Math.Max(4.0, length * 0.8);

            PointF shaftEnd = new PointF(
                End.X - (float)(ux * head * 0.78),
                End.Y - (float)(uy * head * 0.78));

            using (Pen pen = new Pen(Ink, StrokeWidth))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, Start, shaftEnd);
            }

            PointF tip = new PointF(End.X, End.Y);
            PointF p1 = new PointF(
                End.X - (float)(ux * head) - (float)(uy * head * 0.52),
                End.Y - (float)(uy * head) + (float)(ux * head * 0.52));
            PointF p2 = new PointF(
                End.X - (float)(ux * head) + (float)(uy * head * 0.52),
                End.Y - (float)(uy * head) - (float)(ux * head * 0.52));

            using (SolidBrush brush = new SolidBrush(Ink))
            {
                g.FillPolygon(brush, new PointF[] { tip, p1, p2 });
            }
        }

        public override bool HitTest(Point p, float tolerance)
        {
            float limit = tolerance + StrokeWidth / 2f;
            if (Geo.DistanceToSegment(p, Start, End) <= limit) return true;

            double dx = End.X - Start.X;
            double dy = End.Y - Start.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1.0) return false;
            float head = Math.Max(10f, StrokeWidth * 3.6f);
            return Geo.Distance(p, End) <= head * 0.9f;
        }

        public override Rectangle GetBounds()
        {
            int left = Math.Min(Start.X, End.X);
            int top = Math.Min(Start.Y, End.Y);
            int right = Math.Max(Start.X, End.X);
            int bottom = Math.Max(Start.Y, End.Y);

            Rectangle bounds = Rectangle.FromLTRB(left, top, right, bottom);
            int pad = (int)Math.Ceiling(Math.Max(StrokeWidth * 2f, 12f)) + 2;
            bounds.Inflate(pad, pad);
            return bounds;
        }
    }

    internal sealed class MosaicShape : AnnotationShape
    {
        private Bitmap _patch;

        public MosaicShape(Rectangle rect, Bitmap source)
            : base(Color.Black, 1f)
        {
            Rect = rect;
            _patch = Pixelate(source, rect);
        }

        public Rectangle Rect;
        public bool HasPatch { get { return _patch != null; } }

        public override void Draw(Graphics g)
        {
            if (_patch == null) return;
            g.DrawImageUnscaled(_patch, Rect.Left, Rect.Top);
        }

        public override bool HitTest(Point p, float tolerance)
        {
            Rectangle hit = Rect;
            int pad = (int)Math.Ceiling(tolerance);
            hit.Inflate(pad, pad);
            return hit.Contains(p);
        }

        public override Rectangle GetBounds()
        {
            return Rect;
        }

        public override void Dispose()
        {
            if (_patch != null)
            {
                _patch.Dispose();
                _patch = null;
            }
        }

        private static Bitmap Pixelate(Bitmap source, Rectangle area)
        {
            Rectangle safe = Rectangle.Intersect(area, new Rectangle(0, 0, source.Width, source.Height));
            if (safe.Width < 2 || safe.Height < 2) return null;

            int block = Math.Max(8, Math.Min(safe.Width, safe.Height) / 10);
            int columns = Math.Max(1, safe.Width / block);
            int rows = Math.Max(1, safe.Height / block);

            Bitmap patch = null;
            try
            {
                using (Bitmap small = new Bitmap(columns, rows, PixelFormat.Format32bppArgb))
                {
                    using (Graphics gs = Graphics.FromImage(small))
                    {
                        gs.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        gs.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        gs.DrawImage(source,
                            new Rectangle(0, 0, columns, rows),
                            safe,
                            GraphicsUnit.Pixel);
                    }

                    patch = new Bitmap(safe.Width, safe.Height, PixelFormat.Format32bppArgb);
                    using (Graphics gp = Graphics.FromImage(patch))
                    {
                        gp.InterpolationMode = InterpolationMode.NearestNeighbor;
                        gp.PixelOffsetMode = PixelOffsetMode.Half;
                        gp.DrawImage(small, new Rectangle(0, 0, safe.Width, safe.Height));
                    }
                }
                return patch;
            }
            catch
            {
                if (patch != null) patch.Dispose();
                return null;
            }
        }
    }

    // ------------------------------------------------------------------
    // 导出范围：跟批注所在的屏幕走
    // ------------------------------------------------------------------

    internal static class ExportBounds
    {
        /// <summary>
        /// 返回需要导出的画布区域（窗体客户区坐标）。
        /// 规则：只包含与批注相交的显示器；没有任何批注时退回 fallback（工具栏所在显示器）。
        /// </summary>
        public static Rectangle Compute(Rectangle canvas, IList<Rectangle> screens,
            IList<AnnotationShape> shapes, Rectangle fallback)
        {
            if (canvas.Width <= 0 || canvas.Height <= 0) return Rectangle.Empty;
            if (screens == null || screens.Count == 0) return Clamp(fallback, canvas);

            List<Rectangle> valid = new List<Rectangle>();
            for (int i = 0; i < screens.Count; i++)
            {
                Rectangle clipped = Rectangle.Intersect(screens[i], canvas);
                if (clipped.Width > 0 && clipped.Height > 0) valid.Add(clipped);
            }
            if (valid.Count == 0) return Clamp(fallback, canvas);

            bool touched = false;
            Rectangle union = Rectangle.Empty;
            if (shapes != null)
            {
                for (int shapeIndex = 0; shapeIndex < shapes.Count; shapeIndex++)
                {
                    Rectangle bounds = shapes[shapeIndex].GetBounds();
                    if (bounds.Width <= 0 || bounds.Height <= 0) continue;

                    for (int screenIndex = 0; screenIndex < valid.Count; screenIndex++)
                    {
                        if (!valid[screenIndex].IntersectsWith(bounds)) continue;
                        union = touched ? Rectangle.Union(union, valid[screenIndex]) : valid[screenIndex];
                        touched = true;
                    }
                }
            }

            if (touched)
            {
                Rectangle cropped = Rectangle.Intersect(union, canvas);
                if (cropped.Width > 0 && cropped.Height > 0) return cropped;
            }

            Rectangle result = Clamp(fallback, canvas);
            if (result.Width > 0 && result.Height > 0) return result;

            // 极端情况：fallback 也不在画布内时，取面积最大的显示器区域。
            Rectangle largest = valid[0];
            int largestArea = largest.Width * largest.Height;
            for (int i = 1; i < valid.Count; i++)
            {
                int area = valid[i].Width * valid[i].Height;
                if (area > largestArea)
                {
                    largest = valid[i];
                    largestArea = area;
                }
            }
            return largest;
        }

        private static Rectangle Clamp(Rectangle rect, Rectangle canvas)
        {
            return Rectangle.Intersect(rect, canvas);
        }
    }

    // ------------------------------------------------------------------
    // 撤销 / 重做
    // ------------------------------------------------------------------

    internal interface IEditCommand
    {
        void Undo(List<AnnotationShape> shapes);
        void Redo(List<AnnotationShape> shapes);
    }

    internal sealed class RemovedShape
    {
        public RemovedShape(AnnotationShape shape, int index)
        {
            Shape = shape;
            Index = index;
        }

        public AnnotationShape Shape;
        public int Index;
    }

    internal sealed class AddShapeCommand : IEditCommand
    {
        private readonly AnnotationShape _shape;

        public AddShapeCommand(AnnotationShape shape)
        {
            _shape = shape;
        }

        public void Undo(List<AnnotationShape> shapes)
        {
            shapes.Remove(_shape);
        }

        public void Redo(List<AnnotationShape> shapes)
        {
            if (!shapes.Contains(_shape)) shapes.Add(_shape);
        }
    }

    internal sealed class RemoveShapesCommand : IEditCommand
    {
        private readonly List<RemovedShape> _removed;

        public RemoveShapesCommand(List<RemovedShape> removed)
        {
            _removed = removed;
        }

        public void Undo(List<AnnotationShape> shapes)
        {
            List<RemovedShape> ordered = new List<RemovedShape>(_removed);
            ordered.Sort(delegate(RemovedShape a, RemovedShape b)
            {
                return a.Index.CompareTo(b.Index);
            });

            for (int i = 0; i < ordered.Count; i++)
            {
                RemovedShape item = ordered[i];
                if (item.Index >= 0 && item.Index <= shapes.Count)
                    shapes.Insert(item.Index, item.Shape);
                else
                    shapes.Add(item.Shape);
            }
        }

        public void Redo(List<AnnotationShape> shapes)
        {
            for (int i = 0; i < _removed.Count; i++)
                shapes.Remove(_removed[i].Shape);
        }
    }

    internal sealed class ClearCommand : IEditCommand
    {
        private readonly List<AnnotationShape> _snapshot;

        public ClearCommand(List<AnnotationShape> snapshot)
        {
            _snapshot = snapshot;
        }

        public void Undo(List<AnnotationShape> shapes)
        {
            shapes.Clear();
            shapes.AddRange(_snapshot);
        }

        public void Redo(List<AnnotationShape> shapes)
        {
            shapes.Clear();
        }
    }

    // ------------------------------------------------------------------
    // 自绘工具栏
    // ------------------------------------------------------------------

    internal enum ToolbarItemKind
    {
        Tool = 0,
        ColorButton = 1,
        WidthButton = 2,
        Command = 3,
        Swatch = 4
    }

    internal sealed class ToolbarItem
    {
        public ToolbarItemKind Kind;
        public Rectangle Bounds;
        public AnnotationTool Tool;
        public string Command;
        public Color ValueColor;
        public string Tooltip;
    }

    internal sealed class AnnotationToolbar : Control
    {
        private const int ShadowPadBase = 7;
        private const int PanelWidthBase = 562;
        private const int PanelHeightBase = 46;
        private const int PaletteRowBase = 30;
        private const int ButtonBase = 34;
        private const int GapBase = 4;
        private const int GroupGapBase = 6;
        private const int PadBase = 8;

        private static readonly Color IconColor = Color.FromArgb(255, 226, 230, 238);
        private static readonly Color DisabledColor = Color.FromArgb(70, 226, 230, 238);

        private readonly float _scale;
        private readonly ToolTip _tip;
        private readonly List<ToolbarItem> _items = new List<ToolbarItem>();
        private readonly List<Rectangle> _separators = new List<Rectangle>();

        private AnnotationTool _tool;
        private Color _color;
        private int _strokeWidth;
        private bool _paletteOpen;
        private ToolbarItem _hover;
        private ToolbarItem _pressed;
        private bool _canUndo;
        private bool _canRedo;
        private Bitmap _background;

        public AnnotationToolbar(float scale, AnnotationTool tool, Color color, int strokeWidth)
        {
            _scale = scale <= 0f ? 1f : scale;
            _tool = tool;
            _color = color;
            _strokeWidth = strokeWidth;

            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(255, 20, 22, 27);

            _tip = new ToolTip();
            _tip.InitialDelay = 350;
            _tip.ReshowDelay = 60;
            _tip.AutoPopDelay = 8000;

            ApplySize();
        }

        public event Action<AnnotationTool> ToolChanged;
        public event Action<Color> ColorChanged;
        public event Action<int> WidthChanged;
        public event Action<string> CommandInvoked;

        public Bitmap Background
        {
            get { return _background; }
            set
            {
                _background = value;
                Invalidate();
            }
        }

        public AnnotationTool Tool
        {
            get { return _tool; }
            set
            {
                if (_tool != value)
                {
                    _tool = value;
                    Invalidate();
                }
            }
        }

        public Color InkColor
        {
            get { return _color; }
            set
            {
                if (_color.ToArgb() != value.ToArgb())
                {
                    _color = value;
                    Invalidate();
                }
            }
        }

        public int StrokeWidth
        {
            get { return _strokeWidth; }
            set
            {
                int width = Math.Max(1, Math.Min(40, value));
                if (_strokeWidth != width)
                {
                    _strokeWidth = width;
                    Invalidate();
                }
            }
        }

        public bool CanUndo
        {
            get { return _canUndo; }
            set
            {
                if (_canUndo != value)
                {
                    _canUndo = value;
                    Invalidate();
                }
            }
        }

        public bool CanRedo
        {
            get { return _canRedo; }
            set
            {
                if (_canRedo != value)
                {
                    _canRedo = value;
                    Invalidate();
                }
            }
        }

        public bool PaletteOpen { get { return _paletteOpen; } }

        public static int MeasureWidth(float scale)
        {
            int pad = (int)Math.Round(ShadowPadBase * scale);
            return (int)Math.Round(PanelWidthBase * scale) + pad * 2;
        }

        public static int NextWidth(int current)
        {
            for (int i = 0; i < AnnotationStyle.WidthSteps.Length; i++)
            {
                if (AnnotationStyle.WidthSteps[i] == current)
                    return AnnotationStyle.WidthSteps[(i + 1) % AnnotationStyle.WidthSteps.Length];
            }
            for (int i = 0; i < AnnotationStyle.WidthSteps.Length; i++)
            {
                if (AnnotationStyle.WidthSteps[i] > current)
                    return AnnotationStyle.WidthSteps[i];
            }
            return AnnotationStyle.WidthSteps[0];
        }

        public static int StepWidth(int current, int direction)
        {
            int index = 0;
            for (int i = 0; i < AnnotationStyle.WidthSteps.Length; i++)
            {
                if (AnnotationStyle.WidthSteps[i] == current)
                {
                    index = i;
                    break;
                }
            }
            index += direction > 0 ? 1 : -1;
            if (index < 0) index = 0;
            if (index >= AnnotationStyle.WidthSteps.Length) index = AnnotationStyle.WidthSteps.Length - 1;
            return AnnotationStyle.WidthSteps[index];
        }

        public void ClosePalette()
        {
            if (!_paletteOpen) return;
            _paletteOpen = false;
            _hover = null;
            ApplySize();
            if (Parent != null) Parent.Invalidate();
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _tip != null) _tip.Dispose();
            base.Dispose(disposing);
        }

        // ---- 布局 ------------------------------------------------------

        private int S(int value)
        {
            return (int)Math.Round(value * _scale);
        }

        private void ApplySize()
        {
            int pad = S(ShadowPadBase);
            int panelHeight = S(PanelHeightBase) + (_paletteOpen ? S(PaletteRowBase) : 0);
            Width = S(PanelWidthBase) + pad * 2;
            Height = panelHeight + pad * 2;
            Rebuild();
        }

        private void Rebuild()
        {
            _items.Clear();
            _separators.Clear();

            int pad = S(ShadowPadBase);
            int panelWidth = Width - pad * 2;
            int button = S(ButtonBase);
            int gap = S(GapBase);
            int groupGap = S(GroupGapBase);
            int y = pad + (S(PanelHeightBase) - button) / 2;
            int x = pad + S(PadBase);

            AnnotationTool[] tools = new AnnotationTool[]
            {
                AnnotationTool.Pen,
                AnnotationTool.Eraser,
                AnnotationTool.Rect,
                AnnotationTool.Ellipse,
                AnnotationTool.Arrow,
                AnnotationTool.Mosaic
            };
            string[] tips = new string[]
            {
                "画笔 (P)",
                "橡皮擦 (E)：划过笔迹整段擦除",
                "矩形框 (R)",
                "椭圆框 (O)",
                "箭头 (A)",
                "马赛克 (M)"
            };

            for (int i = 0; i < tools.Length; i++)
            {
                ToolbarItem item = AddItem(ToolbarItemKind.Tool,
                    new Rectangle(x, y, button, button), tips[i]);
                item.Tool = tools[i];
                x += button + gap;
            }
            x -= gap;
            x += groupGap;

            int line = Math.Max(1, S(1));
            AddSeparator(x, y, button);
            x += line + groupGap;

            AddItem(ToolbarItemKind.ColorButton,
                new Rectangle(x, y, button, button), "颜色（点击展开调色板）");
            x += button + gap;

            AddItem(ToolbarItemKind.WidthButton,
                new Rectangle(x, y, button, button), "线宽 " + _strokeWidth + " px（点击切换）");
            x += button + groupGap;

            AddSeparator(x, y, button);
            x += line + groupGap;

            string[] commands = new string[] { "undo", "redo", "clear", "copy", "save", "close" };
            string[] commandTips = new string[]
            {
                "撤销 (Ctrl+Z)",
                "重做 (Ctrl+Y)",
                "清空 (Delete)",
                "复制到剪贴板 (Ctrl+C / Enter)",
                "导出 PNG (Ctrl+S)",
                "退出 (Esc)"
            };
            for (int i = 0; i < commands.Length; i++)
            {
                ToolbarItem item = AddItem(ToolbarItemKind.Command,
                    new Rectangle(x, y, button, button), commandTips[i]);
                item.Command = commands[i];
                x += button + gap;
            }

            if (_paletteOpen)
            {
                int rowTop = pad + S(PanelHeightBase);
                int swatch = S(22);
                int swatchGap = S(6);
                int total = AnnotationStyle.PaletteColors.Length * swatch +
                    (AnnotationStyle.PaletteColors.Length - 1) * swatchGap;
                int px = pad + (panelWidth - total) / 2;
                int py = rowTop + (S(PaletteRowBase) - swatch) / 2;

                for (int i = 0; i < AnnotationStyle.PaletteColors.Length; i++)
                {
                    ToolbarItem item = AddItem(ToolbarItemKind.Swatch,
                        new Rectangle(px, py, swatch, swatch),
                        AnnotationStyle.PaletteNames[i]);
                    item.ValueColor = AnnotationStyle.PaletteColors[i];
                    px += swatch + swatchGap;
                }

                _separators.Add(new Rectangle(
                    pad + S(PadBase), rowTop,
                    panelWidth - S(PadBase) * 2, Math.Max(1, S(1))));
            }
        }

        private ToolbarItem AddItem(ToolbarItemKind kind, Rectangle bounds, string tooltip)
        {
            ToolbarItem item = new ToolbarItem();
            item.Kind = kind;
            item.Bounds = bounds;
            item.Tooltip = tooltip;
            _items.Add(item);
            return item;
        }

        private void AddSeparator(int x, int y, int button)
        {
            _separators.Add(new Rectangle(
                x, y + S(6), Math.Max(1, S(1)), Math.Max(2, button - S(12))));
        }

        // ---- 绘制 ------------------------------------------------------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            if (_background != null)
                g.DrawImageUnscaled(_background, -Left, -Top);
            else
                g.Clear(BackColor);

            int pad = S(ShadowPadBase);
            int panelHeight = S(PanelHeightBase) + (_paletteOpen ? S(PaletteRowBase) : 0);
            Rectangle panel = new Rectangle(pad, pad, Width - pad * 2, panelHeight);

            for (int i = 3; i >= 1; i--)
            {
                Rectangle shadow = panel;
                shadow.Inflate(S(i), S(i));
                shadow.Offset(0, S(2));
                using (GraphicsPath path = Ui.Rounded(shadow, S(10) + S(i)))
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(16, 0, 0, 0)))
                    g.FillPath(brush, path);
            }

            using (GraphicsPath panelPath = Ui.Rounded(panel, S(11)))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(
                    panel,
                    Color.FromArgb(248, 35, 38, 45),
                    Color.FromArgb(248, 22, 24, 30),
                    LinearGradientMode.Vertical))
                {
                    g.FillPath(fill, panelPath);
                }
                using (Pen border = new Pen(Color.FromArgb(48, 255, 255, 255),
                    Math.Max(1f, 1f * _scale)))
                {
                    g.DrawPath(border, panelPath);
                }
            }

            using (SolidBrush separatorBrush = new SolidBrush(Color.FromArgb(38, 255, 255, 255)))
            {
                for (int i = 0; i < _separators.Count; i++)
                    g.FillRectangle(separatorBrush, _separators[i]);
            }

            for (int i = 0; i < _items.Count; i++)
            {
                ToolbarItem item = _items[i];
                bool enabled = IsItemEnabled(item);
                bool hover = item == _hover && enabled;
                bool selected = IsSelected(item);
                DrawItem(g, item, hover, selected, enabled);
            }
        }

        private void DrawItem(Graphics g, ToolbarItem item, bool hover, bool selected, bool enabled)
        {
            if (item.Kind == ToolbarItemKind.Swatch)
            {
                DrawSwatch(g, item, hover, selected);
                return;
            }

            if (selected)
            {
                using (GraphicsPath path = Ui.Rounded(item.Bounds, S(8)))
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(240, AnnotationStyle.Accent)))
                    g.FillPath(fill, path);
            }
            else if (hover)
            {
                using (GraphicsPath path = Ui.Rounded(item.Bounds, S(8)))
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(24, 255, 255, 255)))
                    g.FillPath(fill, path);
            }

            Color iconColor = !enabled
                ? DisabledColor
                : (selected ? Color.White : IconColor);

            RectangleF inner = new RectangleF(
                item.Bounds.X + 7f * _scale,
                item.Bounds.Y + 7f * _scale,
                item.Bounds.Width - 14f * _scale,
                item.Bounds.Height - 14f * _scale);

            switch (item.Kind)
            {
                case ToolbarItemKind.Tool:
                    DrawToolIcon(g, item.Tool, inner, iconColor);
                    break;
                case ToolbarItemKind.ColorButton:
                    DrawColorButton(g, item.Bounds);
                    break;
                case ToolbarItemKind.WidthButton:
                    DrawWidthButton(g, item.Bounds);
                    break;
                case ToolbarItemKind.Command:
                    DrawCommandIcon(g, item.Command, inner, iconColor);
                    break;
            }
        }

        private void DrawToolIcon(Graphics g, AnnotationTool tool, RectangleF b, Color c)
        {
            float s = _scale;
            switch (tool)
            {
                case AnnotationTool.Pen:
                    using (Pen pen = new Pen(c, Math.Max(1.5f, 2.2f * s)))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawLine(pen, b.Left + 1f * s, b.Bottom - 1f * s,
                            b.Right - 2f * s, b.Top + 1f * s);
                    }
                    using (SolidBrush brush = new SolidBrush(c))
                    {
                        g.FillPolygon(brush, new PointF[]
                        {
                            new PointF(b.Left - 0.5f * s, b.Bottom + 1.5f * s),
                            new PointF(b.Left + 5.2f * s, b.Bottom - 0.4f * s),
                            new PointF(b.Left + 1.4f * s, b.Bottom - 4.6f * s)
                        });
                    }
                    break;

                case AnnotationTool.Eraser:
                    GraphicsState state = g.Save();
                    try
                    {
                        g.TranslateTransform(b.Left + b.Width / 2f, b.Top + b.Height / 2f);
                        g.RotateTransform(-35f);
                        RectangleF body = new RectangleF(-9f * s, -5f * s, 18f * s, 10f * s);
                        using (GraphicsPath path = Ui.Rounded(body, 2f * s))
                        {
                            using (SolidBrush fill = new SolidBrush(Color.FromArgb(55, c)))
                                g.FillPath(fill, path);
                            using (Pen pen = new Pen(c, Math.Max(1.3f, 1.7f * s)))
                                g.DrawPath(pen, path);
                        }
                        using (Pen divider = new Pen(c, Math.Max(1.1f, 1.4f * s)))
                            g.DrawLine(divider, -1f * s, -5f * s, -1f * s, 5f * s);
                    }
                    finally
                    {
                        g.Restore(state);
                    }
                    break;

                case AnnotationTool.Rect:
                    using (Pen pen = new Pen(c, Math.Max(1.4f, 1.8f * s)))
                        g.DrawRectangle(pen, b.Left + 1f * s, b.Top + 2f * s,
                            b.Width - 2f * s, b.Height - 4f * s);
                    break;

                case AnnotationTool.Ellipse:
                    using (Pen pen = new Pen(c, Math.Max(1.4f, 1.8f * s)))
                        g.DrawEllipse(pen, b.Left + 1f * s, b.Top + 2f * s,
                            b.Width - 2f * s, b.Height - 4f * s);
                    break;

                case AnnotationTool.Arrow:
                    using (Pen pen = new Pen(c, Math.Max(1.4f, 1.9f * s)))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawLine(pen, b.Left + 1f * s, b.Bottom - 1f * s,
                            b.Right - 1f * s, b.Top + 1f * s);
                    }
                    using (SolidBrush brush = new SolidBrush(c))
                    {
                        PointF tip = new PointF(b.Right - 1f * s, b.Top + 1f * s);
                        float head = Math.Max(5f, 7f * s);
                        g.FillPolygon(brush, new PointF[]
                        {
                            tip,
                            new PointF(tip.X - head, tip.Y + head * 0.52f),
                            new PointF(tip.X - head * 0.52f, tip.Y + head)
                        });
                    }
                    break;

                case AnnotationTool.Mosaic:
                    float cell = b.Width / 3f;
                    using (SolidBrush brush = new SolidBrush(Color.FromArgb(205, c)))
                    using (Pen pen = new Pen(Color.FromArgb(130, c), Math.Max(1f, 1f * s)))
                    {
                        for (int row = 0; row < 3; row++)
                        {
                            for (int column = 0; column < 3; column++)
                            {
                                RectangleF box = new RectangleF(
                                    b.Left + column * cell,
                                    b.Top + row * cell,
                                    cell, cell);
                                if ((row + column) % 2 == 0)
                                    g.FillRectangle(brush, box);
                                else
                                    g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
                            }
                        }
                    }
                    break;
            }
        }

        private void DrawColorButton(Graphics g, Rectangle bounds)
        {
            float s = _scale;
            float radius = 8f * s;
            float cx = bounds.X + bounds.Width / 2f;
            float cy = bounds.Y + bounds.Height / 2f;

            using (SolidBrush fill = new SolidBrush(_color))
                g.FillEllipse(fill, cx - radius, cy - radius, radius * 2f, radius * 2f);
            using (Pen ring = new Pen(Color.FromArgb(230, 255, 255, 255),
                Math.Max(1f, 1.2f * s)))
                g.DrawEllipse(ring, cx - radius, cy - radius, radius * 2f, radius * 2f);

            if (_paletteOpen)
            {
                using (Pen ring = new Pen(Color.FromArgb(220, 255, 255, 255), Math.Max(1f, 1f * s)))
                    g.DrawEllipse(ring, cx - radius - 4f * s, cy - radius - 4f * s,
                        (radius + 4f * s) * 2f, (radius + 4f * s) * 2f);
            }
        }

        private void DrawWidthButton(Graphics g, Rectangle bounds)
        {
            float s = _scale;
            float thickness = Math.Max(1.5f, Math.Min(12f, _strokeWidth * 0.8f));
            float x1 = bounds.Left + 7f * s;
            float x2 = bounds.Right - 7f * s;
            float y = bounds.Top + bounds.Height / 2f;

            using (Pen outline = new Pen(Color.FromArgb(225, 255, 255, 255),
                Math.Min(14f * s, (thickness + 2.2f) * s)))
            {
                outline.StartCap = LineCap.Round;
                outline.EndCap = LineCap.Round;
                g.DrawLine(outline, x1, y, x2, y);
            }
            using (Pen line = new Pen(_color, thickness * s))
            {
                line.StartCap = LineCap.Round;
                line.EndCap = LineCap.Round;
                g.DrawLine(line, x1, y, x2, y);
            }
        }

        private void DrawCommandIcon(Graphics g, string command, RectangleF b, Color c)
        {
            float s = _scale;
            switch (command)
            {
                case "undo":
                    DrawCurvedArrow(g, b, c, false);
                    break;
                case "redo":
                    DrawCurvedArrow(g, b, c, true);
                    break;
                case "clear":
                    DrawTrash(g, b, c);
                    break;
                case "copy":
                    DrawCopy(g, b, c);
                    break;
                case "save":
                    DrawSave(g, b, c);
                    break;
                case "close":
                    using (Pen pen = new Pen(c, Math.Max(1.4f, 1.9f * s)))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawLine(pen, b.Left + 4f * s, b.Top + 4f * s,
                            b.Right - 4f * s, b.Bottom - 4f * s);
                        g.DrawLine(pen, b.Right - 4f * s, b.Top + 4f * s,
                            b.Left + 4f * s, b.Bottom - 4f * s);
                    }
                    break;
            }
        }

        private void DrawCurvedArrow(Graphics g, RectangleF b, Color c, bool mirrored)
        {
            GraphicsState state = g.Save();
            try
            {
                if (mirrored)
                {
                    g.TranslateTransform(b.Left + b.Right, 0f);
                    g.ScaleTransform(-1f, 1f);
                }

                // 24×24 viewBox 的经典「撤销」图形，放大/缩小到当前按钮。
                using (GraphicsPath path = new GraphicsPath())
                {
                    PointF start = IconPoint(b, 12.5f, 8f);
                    PointF c1 = IconPoint(b, 9.85f, 8f);
                    PointF c2 = IconPoint(b, 7.45f, 8.99f);
                    PointF p1 = IconPoint(b, 5.6f, 10.6f);
                    path.AddBezier(start, c1, c2, p1);

                    PointF corner = IconPoint(b, 2f, 7f);
                    path.AddLine(p1, corner);
                    path.AddLine(corner, IconPoint(b, 2f, 16f));
                    path.AddLine(IconPoint(b, 2f, 16f), IconPoint(b, 11f, 16f));
                    path.AddLine(IconPoint(b, 11f, 16f), IconPoint(b, 7.38f, 12.38f));

                    path.AddBezier(
                        IconPoint(b, 7.38f, 12.38f),
                        IconPoint(b, 8.77f, 11.22f),
                        IconPoint(b, 10.54f, 10.5f),
                        IconPoint(b, 12.5f, 10.5f));
                    path.AddBezier(
                        IconPoint(b, 12.5f, 10.5f),
                        IconPoint(b, 16.04f, 10.5f),
                        IconPoint(b, 19.05f, 12.81f),
                        IconPoint(b, 20.1f, 16f));
                    path.AddLine(IconPoint(b, 20.1f, 16f), IconPoint(b, 22.47f, 15.22f));
                    path.AddBezier(
                        IconPoint(b, 22.47f, 15.22f),
                        IconPoint(b, 21.08f, 11.03f),
                        IconPoint(b, 17.15f, 8f),
                        start);
                    path.CloseFigure();

                    using (SolidBrush brush = new SolidBrush(c))
                        g.FillPath(brush, path);
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private static PointF IconPoint(RectangleF bounds, float x, float y)
        {
            return new PointF(
                bounds.Left + x * bounds.Width / 24f,
                bounds.Top + y * bounds.Height / 24f);
        }

        private void DrawTrash(Graphics g, RectangleF b, Color c)
        {
            float s = _scale;
            using (Pen pen = new Pen(c, Math.Max(1.3f, 1.8f * s)))
            {
                g.DrawLine(pen, b.Left + 2f * s, b.Top + 5f * s,
                    b.Right - 2f * s, b.Top + 5f * s);
                g.DrawLine(pen, b.Left + 7f * s, b.Top + 5f * s,
                    b.Left + 7f * s, b.Top + 2.5f * s);
                g.DrawLine(pen, b.Left + 7f * s, b.Top + 2.5f * s,
                    b.Right - 7f * s, b.Top + 2.5f * s);
                g.DrawLine(pen, b.Right - 7f * s, b.Top + 2.5f * s,
                    b.Right - 7f * s, b.Top + 5f * s);

                RectangleF body = new RectangleF(
                    b.Left + 4f * s, b.Top + 6f * s,
                    b.Width - 8f * s, b.Height - 8f * s);
                using (GraphicsPath path = Ui.Rounded(body, 2f * s))
                    g.DrawPath(pen, path);

                g.DrawLine(pen, b.Left + 8.5f * s, b.Top + 9f * s,
                    b.Left + 8.5f * s, b.Bottom - 4f * s);
                g.DrawLine(pen, b.Right - 8.5f * s, b.Top + 9f * s,
                    b.Right - 8.5f * s, b.Bottom - 4f * s);
            }
        }

        private void DrawCopy(Graphics g, RectangleF b, Color c)
        {
            float s = _scale;
            using (Pen pen = new Pen(c, Math.Max(1.3f, 1.7f * s)))
            {
                RectangleF back = new RectangleF(
                    b.Left + 6f * s, b.Top + 1f * s,
                    b.Width - 7f * s, b.Height - 7f * s);
                RectangleF front = new RectangleF(
                    b.Left + 2f * s, b.Top + 6f * s,
                    b.Width - 7f * s, b.Height - 7f * s);

                using (GraphicsPath path = Ui.Rounded(back, 2f * s))
                    g.DrawPath(pen, path);

                using (SolidBrush fill = new SolidBrush(Color.FromArgb(245, 28, 30, 36)))
                    g.FillRectangle(fill, front);
                using (GraphicsPath path = Ui.Rounded(front, 2f * s))
                    g.DrawPath(pen, path);
            }
        }

        private void DrawSave(Graphics g, RectangleF b, Color c)
        {
            float s = _scale;
            using (Pen pen = new Pen(c, Math.Max(1.3f, 1.8f * s)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, b.Left + b.Width / 2f, b.Top + 1f * s,
                    b.Left + b.Width / 2f, b.Top + 11f * s);
            }

            using (SolidBrush brush = new SolidBrush(c))
            {
                float cx = b.Left + b.Width / 2f;
                g.FillPolygon(brush, new PointF[]
                {
                    new PointF(cx, b.Top + 14f * s),
                    new PointF(cx - 4f * s, b.Top + 9f * s),
                    new PointF(cx + 4f * s, b.Top + 9f * s)
                });
            }

            using (Pen pen = new Pen(c, Math.Max(1.3f, 1.8f * s)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, b.Left + 2f * s, b.Top + 15f * s,
                    b.Left + 2f * s, b.Bottom - 2f * s);
                g.DrawLine(pen, b.Left + 2f * s, b.Bottom - 2f * s,
                    b.Right - 2f * s, b.Bottom - 2f * s);
                g.DrawLine(pen, b.Right - 2f * s, b.Bottom - 2f * s,
                    b.Right - 2f * s, b.Top + 15f * s);
            }
        }

        private void DrawSwatch(Graphics g, ToolbarItem item, bool hover, bool selected)
        {
            float s = _scale;
            Rectangle bounds = item.Bounds;
            float size = 18f * s;
            float x = bounds.X + (bounds.Width - size) / 2f;
            float y = bounds.Y + (bounds.Height - size) / 2f;
            Color color = item.ValueColor;

            using (SolidBrush fill = new SolidBrush(color))
                g.FillEllipse(fill, x, y, size, size);

            Color edge = Ui.IsLight(color)
                ? Color.FromArgb(150, 0, 0, 0)
                : Color.FromArgb(150, 255, 255, 255);
            using (Pen pen = new Pen(edge, Math.Max(1f, 1f * s)))
                g.DrawEllipse(pen, x, y, size, size);

            if (selected)
            {
                using (Pen ring = new Pen(Color.White, Math.Max(1.5f, 2f * s)))
                    g.DrawEllipse(ring, x - 2f * s, y - 2f * s, size + 4f * s, size + 4f * s);

                using (Pen check = new Pen(Ui.IsLight(color) ? Color.Black : Color.White,
                    Math.Max(1.4f, 2f * s)))
                {
                    check.StartCap = LineCap.Round;
                    check.EndCap = LineCap.Round;
                    float cx = x + size / 2f;
                    float cy = y + size / 2f;
                    g.DrawLines(check, new PointF[]
                    {
                        new PointF(cx - 3.5f * s, cy + 0.2f * s),
                        new PointF(cx - 1.0f * s, cy + 2.6f * s),
                        new PointF(cx + 4.0f * s, cy - 3.0f * s)
                    });
                }
            }
            else if (hover)
            {
                using (Pen ring = new Pen(Color.FromArgb(120, 255, 255, 255),
                    Math.Max(1f, 1f * s)))
                    g.DrawEllipse(ring, x - 2f * s, y - 2f * s, size + 4f * s, size + 4f * s);
            }
        }

        private bool IsSelected(ToolbarItem item)
        {
            if (item.Kind == ToolbarItemKind.Tool)
                return item.Tool == _tool;
            if (item.Kind == ToolbarItemKind.ColorButton)
                return _paletteOpen;
            if (item.Kind == ToolbarItemKind.Swatch)
                return item.ValueColor.ToArgb() == _color.ToArgb();
            return false;
        }

        private bool IsItemEnabled(ToolbarItem item)
        {
            if (item == null) return false;
            if (item.Kind == ToolbarItemKind.Command)
            {
                if (item.Command == "undo") return _canUndo;
                if (item.Command == "redo") return _canRedo;
            }
            return true;
        }

        // ---- 交互 ------------------------------------------------------

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            ToolbarItem item = ItemAt(e.Location);
            if (item != _hover)
            {
                _hover = item;
                Invalidate();

                string tip = item == null ? string.Empty : item.Tooltip;
                if (item != null && item.Kind == ToolbarItemKind.WidthButton)
                    tip = "线宽 " + _strokeWidth + " px（点击切换）";
                if (!string.IsNullOrEmpty(tip) && !IsItemEnabled(item))
                    tip += "（当前不可用）";
                _tip.SetToolTip(this, tip);
            }

            Cursor = item != null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            ToolbarItem item = ItemAt(e.Location);
            if (item == null || !IsItemEnabled(item)) return;

            _pressed = item;
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;

            ToolbarItem item = ItemAt(e.Location);
            ToolbarItem pressed = _pressed;
            _pressed = null;
            Capture = false;
            Invalidate();

            if (pressed == null || item != pressed || !IsItemEnabled(item)) return;
            ActivateItem(item);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_pressed == null)
            {
                _hover = null;
                _tip.SetToolTip(this, string.Empty);
                Invalidate();
            }
            Cursor = Cursors.Default;
        }

        private ToolbarItem ItemAt(Point point)
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (_items[i].Bounds.Contains(point)) return _items[i];
            }
            return null;
        }

        private void ActivateItem(ToolbarItem item)
        {
            switch (item.Kind)
            {
                case ToolbarItemKind.Tool:
                    if (_paletteOpen) ClosePalette();
                    SelectTool(item.Tool);
                    break;

                case ToolbarItemKind.ColorButton:
                    TogglePalette();
                    break;

                case ToolbarItemKind.WidthButton:
                    if (_paletteOpen) ClosePalette();
                    CycleWidth();
                    break;

                case ToolbarItemKind.Command:
                    if (item.Command == "undo" && !_canUndo) return;
                    if (item.Command == "redo" && !_canRedo) return;
                    if (_paletteOpen) ClosePalette();
                    if (CommandInvoked != null) CommandInvoked(item.Command);
                    break;

                case ToolbarItemKind.Swatch:
                    _color = item.ValueColor;
                    ClosePalette();
                    if (ColorChanged != null) ColorChanged(item.ValueColor);
                    break;
            }
        }

        private void SelectTool(AnnotationTool tool)
        {
            if (_tool == tool) return;
            _tool = tool;
            Invalidate();
            if (ToolChanged != null) ToolChanged(tool);
        }

        private void CycleWidth()
        {
            int next = NextWidth(_strokeWidth);
            if (next == _strokeWidth) return;
            _strokeWidth = next;
            Invalidate();
            if (WidthChanged != null) WidthChanged(next);
        }

        private void TogglePalette()
        {
            _paletteOpen = !_paletteOpen;
            _hover = null;
            ApplySize();
            if (Parent != null) Parent.Invalidate();
            Invalidate();
        }
    }

    // ------------------------------------------------------------------
    // 批注覆盖层
    // ------------------------------------------------------------------

    internal sealed class AnnotationForm : Form
    {
        private static AnnotationTool _lastTool = AnnotationTool.Pen;
        private static Color _lastColor = Color.FromArgb(255, 255, 59, 48);
        private static int _lastWidth = 4;

        private Bitmap _screen;
        private readonly Rectangle _virtualBounds;
        private readonly PluginContext _context;
        private readonly List<AnnotationShape> _shapes = new List<AnnotationShape>();
        private readonly List<AnnotationShape> _allShapes = new List<AnnotationShape>();
        private readonly Stack<IEditCommand> _undo = new Stack<IEditCommand>();
        private readonly Stack<IEditCommand> _redo = new Stack<IEditCommand>();

        private readonly Font _badgeFont;
        private readonly Font _hintFont;
        private readonly Screen _anchorScreen;
        private Rectangle _monitorLocal;

        private AnnotationToolbar _toolbar;
        private AnnotationTool _tool;
        private Color _color;
        private int _width;
        private float _uiScale = 1f;

        private AnnotationShape _preview;
        private bool _drawing;
        private bool _erasingDrag;
        private List<AnnotationShape> _eraseSnapshot;
        private bool _eraseChanged;
        private Point _start;
        private Point _end;
        private Point _last;
        private Point _cursor;
        private bool _cursorInside;

        private string _closeMessage;
        private bool _suppressReport;
        private string _toastMessage;
        private bool _toastError;
        private int _toastUntil;
        private System.Windows.Forms.Timer _toastTimer;

        public AnnotationForm(Bitmap screen, Rectangle virtualBounds, PluginContext context)
        {
            _screen = screen;
            _virtualBounds = virtualBounds;
            _context = context;

            _tool = _lastTool;
            _color = _lastColor;
            _width = _lastWidth;
            _cursor = Point.Empty;

            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.Opaque, true);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = virtualBounds;
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            BackColor = Color.Black;
            Text = "全局批注";
            Cursor = _tool == AnnotationTool.Eraser ? Cursors.Default : Cursors.Cross;

            _badgeFont = new Font("Consolas", 9f, FontStyle.Bold, GraphicsUnit.Point);
            _hintFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);

            try { _anchorScreen = Screen.FromPoint(Cursor.Position); }
            catch { _anchorScreen = null; }
            if (_anchorScreen == null) _anchorScreen = Screen.PrimaryScreen;
            _monitorLocal = ComputeMonitorLocal();
        }

        public void ActivateOverlay()
        {
            try
            {
                if (IsDisposed || !Visible) return;
                Activate();
                BringToFront();

                // 热键可能在别的应用处于前台时触发。仅调用 SetForegroundWindow
                // 会被前台锁拒绝，附加到前台线程输入队列可以可靠地拿到键盘焦点。
                IntPtr foreground = GetForegroundWindow();
                uint foregroundProcess;
                uint foregroundThread = foreground == IntPtr.Zero
                    ? 0
                    : GetWindowThreadProcessId(foreground, out foregroundProcess);
                uint currentThread = GetCurrentThreadId();

                bool attached = false;
                if (foregroundThread != 0 && foregroundThread != currentThread)
                {
                    try { attached = AttachThreadInput(currentThread, foregroundThread, true); }
                    catch { attached = false; }
                }

                try
                {
                    SetForegroundWindow(Handle);
                    SetFocus(Handle);
                }
                finally
                {
                    if (attached)
                    {
                        try { AttachThreadInput(currentThread, foregroundThread, false); }
                        catch { }
                    }
                }
            }
            catch
            {
            }
        }

        public void CloseWithReport(string message)
        {
            _closeMessage = message;
            if (!IsDisposed) Close();
        }

        public void CloseSilently()
        {
            _suppressReport = true;
            if (!IsDisposed) Close();
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint attachFrom, uint attachTo, bool attach);

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hwnd);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

        [DllImport("Shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType,
            out uint dpiX, out uint dpiY);

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                CreateToolbar();
            }
            catch (Exception ex)
            {
                ReportError("初始化批注工具栏失败：" + ex.Message, ex);
            }
            ActivateOverlay();
            Invalidate();
        }

        private void CreateToolbar()
        {
            if (_toolbar != null) return;

            float scale = DetectScale();
            if (scale < 0.75f) scale = 0.75f;
            if (scale > 2.5f) scale = 2.5f;

            int maxWidth = _monitorLocal.Width - 24;
            if (maxWidth < 300) maxWidth = Math.Max(240, _monitorLocal.Width - 8);
            if (AnnotationToolbar.MeasureWidth(scale) > maxWidth)
            {
                scale = Math.Max(0.55f, maxWidth / 562f);
            }
            _uiScale = scale;

            _toolbar = new AnnotationToolbar(scale, _tool, _color, _width);
            _toolbar.Background = _screen;
            _toolbar.ToolChanged += delegate(AnnotationTool tool) { ApplyTool(tool); };
            _toolbar.ColorChanged += delegate(Color color) { ApplyInkColor(color); };
            _toolbar.WidthChanged += delegate(int width) { ApplyWidth(width); };
            _toolbar.CommandInvoked += delegate(string command) { RunCommand(command); };

            int x = _monitorLocal.Left + (_monitorLocal.Width - _toolbar.Width) / 2;
            int y = _monitorLocal.Top + (int)Math.Round(14f * scale);
            x = Math.Max(0, Math.Min(x, ClientSize.Width - _toolbar.Width));
            y = Math.Max(0, Math.Min(y, ClientSize.Height - _toolbar.Height));
            _toolbar.Location = new Point(x, y);

            Controls.Add(_toolbar);
            UpdateToolbarState();
        }

        private float DetectScale()
        {
            try
            {
                if (_anchorScreen != null)
                {
                    Rectangle bounds = _anchorScreen.Bounds;
                    POINT point = new POINT();
                    point.X = bounds.Left + Math.Min(1, bounds.Width / 2);
                    point.Y = bounds.Top + Math.Min(1, bounds.Height / 2);

                    IntPtr monitor = MonitorFromPoint(point, 2); // MONITOR_DEFAULTTONEAREST
                    if (monitor != IntPtr.Zero)
                    {
                        uint dpiX;
                        uint dpiY;
                        if (GetDpiForMonitor(monitor, 0, out dpiX, out dpiY) == 0 && dpiX > 0)
                            return dpiX / 96f;
                    }
                }
            }
            catch
            {
            }

            try { return DeviceDpi / 96f; }
            catch { return 1f; }
        }

        private Rectangle ComputeMonitorLocal()
        {
            if (_anchorScreen == null) return ClientRectangle;

            Rectangle local = new Rectangle(
                _anchorScreen.Bounds.X - _virtualBounds.X,
                _anchorScreen.Bounds.Y - _virtualBounds.Y,
                _anchorScreen.Bounds.Width,
                _anchorScreen.Bounds.Height);
            local.Intersect(ClientRectangle);
            if (local.Width < 1 || local.Height < 1) local = ClientRectangle;
            return local;
        }

        private void RunCommand(string command)
        {
            switch (command)
            {
                case "undo":
                    Undo();
                    break;
                case "redo":
                    Redo();
                    break;
                case "clear":
                    ClearAll();
                    break;
                case "copy":
                    CopyAndClose();
                    break;
                case "save":
                    SaveAndClose();
                    break;
                case "close":
                    CloseWithReport("已退出全局批注。");
                    break;
            }
        }

        // ---- 绘制 ------------------------------------------------------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (_screen == null) return;

            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_screen, new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            for (int i = 0; i < _shapes.Count; i++)
                _shapes[i].Draw(g);

            if (_preview != null)
                _preview.Draw(g);
            else if (_drawing && _tool == AnnotationTool.Mosaic)
                DrawMosaicPreview(g);

            if (_drawing && (_tool == AnnotationTool.Rect || _tool == AnnotationTool.Ellipse ||
                _tool == AnnotationTool.Arrow || _tool == AnnotationTool.Mosaic))
                DrawSizeBadge(g);

            if (_cursorInside && _tool == AnnotationTool.Eraser)
                DrawEraserRing(g);

            DrawHint(g);
            DrawToast(g);
        }

        private Rectangle CurrentRect()
        {
            return Geo.Clamp(Geo.Normalize(_start, _end), ClientRectangle);
        }

        private void DrawMosaicPreview(Graphics g)
        {
            Rectangle rect = CurrentRect();
            if (rect.Width < 2 || rect.Height < 2) return;

            using (SolidBrush fill = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                g.FillRectangle(fill, rect);
            using (HatchBrush hatch = new HatchBrush(HatchStyle.LargeCheckerBoard,
                Color.FromArgb(55, 255, 255, 255), Color.Transparent))
                g.FillRectangle(hatch, rect);

            int block = Math.Max(8, Math.Min(rect.Width, rect.Height) / 10);
            using (Pen grid = new Pen(Color.FromArgb(35, 255, 255, 255), 1f))
            {
                for (int x = rect.Left + block; x < rect.Right; x += block)
                    g.DrawLine(grid, x, rect.Top, x, rect.Bottom);
                for (int y = rect.Top + block; y < rect.Bottom; y += block)
                    g.DrawLine(grid, rect.Left, y, rect.Right, y);
            }

            using (Pen border = new Pen(Color.FromArgb(230, 255, 255, 255), 1f))
            {
                border.DashStyle = DashStyle.Dash;
                g.DrawRectangle(border, rect);
            }
        }

        private void DrawEraserRing(Graphics g)
        {
            float radius = EraserRadius;
            float x = _cursor.X - radius;
            float y = _cursor.Y - radius;
            float diameter = radius * 2f;

            using (SolidBrush fill = new SolidBrush(Color.FromArgb(28, 255, 255, 255)))
                g.FillEllipse(fill, x, y, diameter, diameter);
            using (Pen outline = new Pen(Color.FromArgb(185, 0, 0, 0), 3f))
                g.DrawEllipse(outline, x, y, diameter, diameter);
            using (Pen ring = new Pen(Color.FromArgb(240, 255, 255, 255), 1.4f))
                g.DrawEllipse(ring, x, y, diameter, diameter);
        }

        private float EraserRadius
        {
            get { return 13f * Math.Max(0.8f, _uiScale); }
        }

        private void DrawSizeBadge(Graphics g)
        {
            Rectangle rect = CurrentRect();
            string text;
            if (_tool == AnnotationTool.Arrow)
            {
                double dx = _end.X - _start.X;
                double dy = _end.Y - _start.Y;
                text = "长度 " + (int)Math.Round(Math.Sqrt(dx * dx + dy * dy)) + " px";
            }
            else if (_tool == AnnotationTool.Mosaic)
            {
                text = "马赛克 " + rect.Width + " × " + rect.Height;
            }
            else
            {
                text = rect.Width + " × " + rect.Height;
            }

            SizeF measured = g.MeasureString(text, _badgeFont);
            int width = (int)Math.Ceiling(measured.Width) + Px(14);
            int height = (int)Math.Ceiling(measured.Height) + Px(6);

            int x = _cursor.X + Px(18);
            int y = _cursor.Y + Px(18);
            if (x + width > ClientSize.Width - Px(6)) x = _cursor.X - width - Px(12);
            if (y + height > ClientSize.Height - Px(6)) y = _cursor.Y - height - Px(12);
            if (x < Px(4)) x = Px(4);
            if (y < Px(4)) y = Px(4);

            Rectangle box = new Rectangle(x, y, width, height);
            using (GraphicsPath path = Ui.Rounded(box, Px(4)))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(205, 0, 0, 0)))
                g.FillPath(fill, path);

            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                format.FormatFlags = StringFormatFlags.NoWrap;
                using (SolidBrush textBrush = new SolidBrush(Color.White))
                    g.DrawString(text, _badgeFont, textBrush, box, format);
            }
        }

        private void DrawHint(Graphics g)
        {
            string text = "左键绘制 · Shift 等比 · 滚轮调粗细 · Ctrl+Z 撤销 · Ctrl+S 导出 · Esc 退出";
            SizeF measured = g.MeasureString(text, _hintFont);
            int width = (int)Math.Ceiling(measured.Width) + Px(24);
            int height = (int)Math.Ceiling(measured.Height) + Px(10);

            if (width > _monitorLocal.Width - Px(40))
            {
                text = "左键绘制 · Ctrl+Z 撤销 · Ctrl+S 导出 · Esc 退出";
                measured = g.MeasureString(text, _hintFont);
                width = (int)Math.Ceiling(measured.Width) + Px(24);
                height = (int)Math.Ceiling(measured.Height) + Px(10);
            }

            int x = _monitorLocal.Left + (_monitorLocal.Width - width) / 2;
            int y = _monitorLocal.Bottom - height - Px(16);
            if (x < Px(4)) x = Px(4);
            if (y < Px(4)) y = Px(4);

            Rectangle box = new Rectangle(x, y, width, height);
            using (GraphicsPath path = Ui.Rounded(box, Px(7)))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(196, 18, 20, 24)))
                g.FillPath(fill, path);
            using (Pen border = new Pen(Color.FromArgb(36, 255, 255, 255), 1f))
            using (GraphicsPath path = Ui.Rounded(box, Px(7)))
                g.DrawPath(border, path);

            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                format.FormatFlags = StringFormatFlags.NoWrap;
                using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(235, 240, 240, 245)))
                    g.DrawString(text, _hintFont, textBrush, box, format);
            }
        }

        private void DrawToast(Graphics g)
        {
            if (string.IsNullOrEmpty(_toastMessage)) return;

            int maxWidth = Math.Min(Px(900), Math.Max(Px(240), _monitorLocal.Width - Px(80)));
            SizeF measured = g.MeasureString(_toastMessage, _hintFont, maxWidth);
            int width = (int)Math.Ceiling(measured.Width) + Px(30);
            int height = (int)Math.Ceiling(measured.Height) + Px(14);

            int x = _monitorLocal.Left + (_monitorLocal.Width - width) / 2;
            int y = _toolbar != null
                ? _toolbar.Bottom + Px(10)
                : _monitorLocal.Top + Px(84);
            if (y + height > _monitorLocal.Bottom - Px(64))
                y = _monitorLocal.Bottom - height - Px(64);
            if (x < Px(8)) x = Px(8);

            Rectangle box = new Rectangle(x, y, width, height);
            using (GraphicsPath path = Ui.Rounded(box, Px(8)))
            {
                using (SolidBrush fill = new SolidBrush(_toastError
                    ? Color.FromArgb(236, 154, 28, 28)
                    : Color.FromArgb(228, 26, 28, 34)))
                    g.FillPath(fill, path);
                using (Pen border = new Pen(Color.FromArgb(55, 255, 255, 255), 1f))
                    g.DrawPath(border, path);
            }

            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                using (SolidBrush text = new SolidBrush(Color.FromArgb(255, 248, 248, 250)))
                    g.DrawString(_toastMessage, _hintFont, text, box, format);
            }
        }

        private void ShowToast(string message, bool error)
        {
            if (string.IsNullOrEmpty(message)) return;

            _toastMessage = message;
            _toastError = error;
            _toastUntil = Environment.TickCount + 3600;

            if (_toastTimer == null)
            {
                _toastTimer = new System.Windows.Forms.Timer();
                _toastTimer.Interval = 200;
                _toastTimer.Tick += delegate { OnToastTick(); };
            }
            _toastTimer.Start();
            Invalidate();
        }

        private void OnToastTick()
        {
            int elapsed = unchecked(Environment.TickCount - _toastUntil);
            if (elapsed < 0)
            {
                Invalidate();
                return;
            }

            _toastMessage = null;
            if (_toastTimer != null) _toastTimer.Stop();
            Invalidate();
        }

        private int Px(int value)
        {
            return (int)Math.Round(value * _uiScale);
        }

        // ---- 鼠标 ------------------------------------------------------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button == MouseButtons.Right)
            {
                if (_toolbar != null && _toolbar.PaletteOpen) _toolbar.ClosePalette();
                CancelDrawing();
                Invalidate();
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            if (_toolbar != null && _toolbar.PaletteOpen)
            {
                _toolbar.ClosePalette();
                return;
            }

            if (_drawing) return;

            Focus();
            _drawing = true;
            _erasingDrag = _tool == AnnotationTool.Eraser;
            _start = e.Location;
            _end = e.Location;
            _last = e.Location;
            _cursor = e.Location;
            _cursorInside = true;
            Capture = true;

            if (_tool == AnnotationTool.Eraser)
            {
                _eraseSnapshot = new List<AnnotationShape>(_shapes);
                _eraseChanged = false;
                EraseAt(e.Location);
            }
            else
            {
                BeginShape(e.Location);
            }

            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _cursor = e.Location;
            _cursorInside = true;

            if (_drawing)
            {
                _end = ConstrainPoint(e.Location);

                if (_tool == AnnotationTool.Pen)
                {
                    PenShape pen = _preview as PenShape;
                    if (pen != null) pen.AddPoint(e.Location);
                }
                else if (_tool == AnnotationTool.Rect || _tool == AnnotationTool.Ellipse)
                {
                    BoxShape box = _preview as BoxShape;
                    if (box != null) box.Rect = CurrentRect();
                }
                else if (_tool == AnnotationTool.Arrow)
                {
                    ArrowShape arrow = _preview as ArrowShape;
                    if (arrow != null)
                    {
                        arrow.Start = _start;
                        arrow.End = _end;
                    }
                }
                else if (_tool == AnnotationTool.Eraser)
                {
                    EraseSegment(_last, e.Location);
                }

                _last = e.Location;
                Invalidate();
            }
            else if (_tool == AnnotationTool.Eraser)
            {
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_drawing || e.Button != MouseButtons.Left) return;

            _cursor = e.Location;
            _end = ConstrainPoint(e.Location);
            _drawing = false;
            Capture = false;

            if (_tool == AnnotationTool.Pen)
            {
                PenShape pen = _preview as PenShape;
                if (pen != null)
                {
                    pen.AddPoint(e.Location);
                    AddShape(pen);
                }
                _preview = null;
            }
            else if (_tool == AnnotationTool.Rect || _tool == AnnotationTool.Ellipse)
            {
                BoxShape box = _preview as BoxShape;
                if (box != null)
                {
                    box.Rect = Geo.Clamp(Geo.Normalize(_start, _end), ClientRectangle);
                    if (box.Rect.Width >= 2 && box.Rect.Height >= 2)
                        AddShape(box);
                }
                _preview = null;
            }
            else if (_tool == AnnotationTool.Arrow)
            {
                ArrowShape arrow = _preview as ArrowShape;
                if (arrow != null && Geo.Distance(_start, _end) >= 5.0)
                {
                    arrow.Start = _start;
                    arrow.End = _end;
                    AddShape(arrow);
                }
                _preview = null;
            }
            else if (_tool == AnnotationTool.Mosaic)
            {
                Rectangle rect = Geo.Clamp(Geo.Normalize(_start, _end), ClientRectangle);
                if (rect.Width >= 4 && rect.Height >= 4)
                {
                    MosaicShape mosaic = new MosaicShape(rect, _screen);
                    if (mosaic.HasPatch)
                        AddShape(mosaic);
                    else
                        mosaic.Dispose();
                }
            }
            else if (_tool == AnnotationTool.Eraser)
            {
                FinishErase();
            }

            _erasingDrag = false;
            UpdateToolbarState();
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_drawing)
            {
                _cursorInside = false;
                Invalidate();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_drawing || e.Delta == 0) return;
            StepWidth(e.Delta > 0 ? 1 : -1);
        }

        private Point ConstrainPoint(Point point)
        {
            bool shift = (ModifierKeys & Keys.Shift) == Keys.Shift;
            if (!shift) return point;

            if (_tool == AnnotationTool.Rect || _tool == AnnotationTool.Ellipse)
                return Geo.Square(_start, point);
            if (_tool == AnnotationTool.Arrow)
                return Geo.Snap(_start, point);
            return point;
        }

        private void BeginShape(Point point)
        {
            if (_tool == AnnotationTool.Pen)
            {
                PenShape pen = new PenShape(_color, _width);
                pen.AddPoint(point);
                _preview = pen;
            }
            else if (_tool == AnnotationTool.Rect || _tool == AnnotationTool.Ellipse)
            {
                BoxShape box = new BoxShape(_color, _width, _tool == AnnotationTool.Ellipse);
                box.Rect = new Rectangle(point, Size.Empty);
                _preview = box;
            }
            else if (_tool == AnnotationTool.Arrow)
            {
                _preview = new ArrowShape(_color, _width, point, point);
            }
        }

        // ---- 橡皮擦 ----------------------------------------------------

        private void EraseAt(Point point)
        {
            float tolerance = Math.Max(6f, EraserRadius - 2f);
            for (int i = _shapes.Count - 1; i >= 0; i--)
            {
                if (_shapes[i].HitTest(point, tolerance))
                {
                    _shapes.RemoveAt(i);
                    _eraseChanged = true;
                }
            }
        }

        private void EraseSegment(Point from, Point to)
        {
            double distance = Geo.Distance(from, to);
            int steps = (int)Math.Ceiling(distance / 6.0);
            if (steps < 1) steps = 1;
            for (int i = 1; i <= steps; i++)
            {
                double t = (double)i / steps;
                Point p = new Point(
                    (int)Math.Round(from.X + (to.X - from.X) * t),
                    (int)Math.Round(from.Y + (to.Y - from.Y) * t));
                EraseAt(p);
            }
        }

        private void FinishErase()
        {
            if (_eraseSnapshot != null && _eraseChanged)
            {
                List<RemovedShape> removed = new List<RemovedShape>();
                for (int i = 0; i < _eraseSnapshot.Count; i++)
                {
                    AnnotationShape shape = _eraseSnapshot[i];
                    if (!_shapes.Contains(shape))
                        removed.Add(new RemovedShape(shape, i));
                }
                if (removed.Count > 0)
                    PushCommand(new RemoveShapesCommand(removed));
            }
            _eraseSnapshot = null;
            _eraseChanged = false;
        }

        private void CancelDrawing()
        {
            if (!_drawing)
            {
                _preview = null;
                _eraseSnapshot = null;
                _eraseChanged = false;
                return;
            }

            _drawing = false;
            Capture = false;
            _preview = null;

            if (_eraseSnapshot != null && _eraseChanged)
            {
                _shapes.Clear();
                _shapes.AddRange(_eraseSnapshot);
            }
            _eraseSnapshot = null;
            _eraseChanged = false;
            _erasingDrag = false;
            UpdateToolbarState();
            Invalidate();
        }

        // ---- 编辑 ------------------------------------------------------

        private void AddShape(AnnotationShape shape)
        {
            _shapes.Add(shape);
            _allShapes.Add(shape);
            PushCommand(new AddShapeCommand(shape));
        }

        private void PushCommand(IEditCommand command)
        {
            _undo.Push(command);
            _redo.Clear();
            UpdateToolbarState();
        }

        private void Undo()
        {
            CancelDrawing();
            if (_undo.Count == 0) return;
            IEditCommand command = _undo.Pop();
            command.Undo(_shapes);
            _redo.Push(command);
            UpdateToolbarState();
            Invalidate();
        }

        private void Redo()
        {
            CancelDrawing();
            if (_redo.Count == 0) return;
            IEditCommand command = _redo.Pop();
            command.Redo(_shapes);
            _undo.Push(command);
            UpdateToolbarState();
            Invalidate();
        }

        private void ClearAll()
        {
            CancelDrawing();
            if (_shapes.Count == 0) return;
            List<AnnotationShape> snapshot = new List<AnnotationShape>(_shapes);
            _shapes.Clear();
            PushCommand(new ClearCommand(snapshot));
            Invalidate();
        }

        private void UpdateToolbarState()
        {
            if (_toolbar == null) return;
            _toolbar.CanUndo = _undo.Count > 0;
            _toolbar.CanRedo = _redo.Count > 0;
        }

        private void ApplyTool(AnnotationTool tool)
        {
            CancelDrawing();
            _tool = tool;
            _lastTool = tool;
            Cursor = tool == AnnotationTool.Eraser ? Cursors.Default : Cursors.Cross;
            if (_toolbar != null)
            {
                if (_toolbar.PaletteOpen) _toolbar.ClosePalette();
                _toolbar.Tool = tool;
            }
            Invalidate();
        }

        private void ApplyInkColor(Color color)
        {
            _color = color;
            _lastColor = color;
            if (_toolbar != null) _toolbar.InkColor = color;
            Invalidate();
        }

        private void ApplyWidth(int width)
        {
            _width = Math.Max(1, Math.Min(40, width));
            _lastWidth = _width;
            if (_toolbar != null) _toolbar.StrokeWidth = _width;
            Invalidate();
        }

        private void StepWidth(int direction)
        {
            int next = AnnotationToolbar.StepWidth(_width, direction);
            if (next != _width) ApplyWidth(next);
        }

        // ---- 键盘 ------------------------------------------------------

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape:
                    CloseWithReport("已退出全局批注。");
                    return true;

                case Keys.Control | Keys.Z:
                    Undo();
                    return true;

                case Keys.Control | Keys.Y:
                case Keys.Control | Keys.Shift | Keys.Z:
                    Redo();
                    return true;

                case Keys.Control | Keys.S:
                    SaveAndClose();
                    return true;

                case Keys.Control | Keys.C:
                case Keys.Enter:
                    CopyAndClose();
                    return true;

                case Keys.Delete:
                    ClearAll();
                    return true;

                case Keys.P:
                case Keys.D1:
                    ApplyTool(AnnotationTool.Pen);
                    return true;

                case Keys.E:
                case Keys.D2:
                    ApplyTool(AnnotationTool.Eraser);
                    return true;

                case Keys.R:
                case Keys.D3:
                    ApplyTool(AnnotationTool.Rect);
                    return true;

                case Keys.O:
                case Keys.D4:
                    ApplyTool(AnnotationTool.Ellipse);
                    return true;

                case Keys.A:
                case Keys.D5:
                    ApplyTool(AnnotationTool.Arrow);
                    return true;

                case Keys.M:
                case Keys.D6:
                    ApplyTool(AnnotationTool.Mosaic);
                    return true;

                case Keys.OemOpenBrackets:
                case Keys.OemMinus:
                case Keys.Subtract:
                    StepWidth(-1);
                    return true;

                case Keys.OemCloseBrackets:
                case Keys.Oemplus:
                case Keys.Add:
                    StepWidth(1);
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ---- 导出 / 复制 -----------------------------------------------

        private List<Rectangle> GetScreenRects()
        {
            List<Rectangle> result = new List<Rectangle>();
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                Rectangle bounds = screens[i].Bounds;
                Rectangle local = new Rectangle(
                    bounds.X - _virtualBounds.X,
                    bounds.Y - _virtualBounds.Y,
                    bounds.Width,
                    bounds.Height);
                local.Intersect(ClientRectangle);
                if (local.Width > 0 && local.Height > 0) result.Add(local);
            }
            return result;
        }

        private Rectangle ComputeExportBounds()
        {
            Rectangle fallback = _monitorLocal;
            if (fallback.Width <= 0 || fallback.Height <= 0) fallback = ClientRectangle;
            return ExportBounds.Compute(ClientRectangle, GetScreenRects(), _shapes, fallback);
        }

        private Bitmap RenderComposite()
        {
            Rectangle bounds = ComputeExportBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0)
                bounds = new Rectangle(0, 0, Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));

            Bitmap result = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            try
            {
                using (Graphics g = Graphics.FromImage(result))
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(_screen,
                        new Rectangle(0, 0, bounds.Width, bounds.Height),
                        bounds,
                        GraphicsUnit.Pixel);

                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TranslateTransform(-bounds.X, -bounds.Y);
                    for (int i = 0; i < _shapes.Count; i++)
                        _shapes[i].Draw(g);
                }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        private void SaveAndClose()
        {
            CancelDrawing();

            string folder = DefaultSaveFolder();
            try { Directory.CreateDirectory(folder); }
            catch { folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures); }

            string path = null;
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "导出批注画面";
                dialog.Filter = "PNG 图片 (*.png)|*.png";
                dialog.DefaultExt = "png";
                dialog.AddExtension = true;
                dialog.RestoreDirectory = true;
                dialog.InitialDirectory = folder;
                dialog.FileName = "批注-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";

                bool topMost = TopMost;
                TopMost = false;
                DialogResult result;
                try { result = dialog.ShowDialog(this); }
                finally
                {
                    TopMost = topMost;
                    ActivateOverlay();
                }

                if (result != DialogResult.OK) return;
                path = dialog.FileName;
            }

            try
            {
                if (string.IsNullOrEmpty(path)) return;
                SaveImageTo(path);

                try { Clipboard.SetText(path); } catch { }
                if (_context != null) _context.Log("批注已保存：" + path);
                CloseWithReport("批注已保存：" + path);
            }
            catch (Exception ex)
            {
                ReportError("保存批注失败：" + ex.Message, ex);
            }
        }

        private void SaveImageTo(string path)
        {
            using (Bitmap bitmap = RenderComposite())
                bitmap.Save(path, ImageFormat.Png);
        }

        private void CopyAndClose()
        {
            CancelDrawing();
            try
            {
                using (Bitmap bitmap = RenderComposite())
                {
                    if (!TryCopyImage(bitmap))
                    {
                        ReportError("复制失败：剪贴板正被其他程序占用，请稍后重试。", null);
                        return;
                    }
                }
                CloseWithReport("批注已复制到剪贴板。");
            }
            catch (Exception ex)
            {
                ReportError("复制批注失败：" + ex.Message, ex);
            }
        }

        private static bool TryCopyImage(Bitmap bitmap)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Clipboard.SetImage(bitmap);
                    return true;
                }
                catch (ExternalException)
                {
                    Thread.Sleep(60);
                }
                catch (Exception)
                {
                    Thread.Sleep(60);
                }
            }
            return false;
        }

        private static string DefaultSaveFolder()
        {
            string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrEmpty(pictures))
                pictures = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(pictures, "CapsLockLite");
        }

        private void ReportError(string message, Exception exception)
        {
            ShowToast(message, true);
            if (_context != null)
            {
                _context.Error(message);
                if (exception != null) _context.Log(exception.ToString());
            }
            else
            {
                Debug.WriteLine(message + (exception == null ? string.Empty : " " + exception));
            }
        }

        // ---- 收尾 ------------------------------------------------------

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_drawing) CancelDrawing();
            if (!_suppressReport && string.IsNullOrEmpty(_closeMessage))
                _closeMessage = "已退出全局批注。";
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _lastTool = _tool;
            _lastColor = _color;
            _lastWidth = _width;

            if (_toolbar != null) _toolbar.Background = null;

            if (_screen != null)
            {
                _screen.Dispose();
                _screen = null;
            }

            for (int i = 0; i < _allShapes.Count; i++)
                _allShapes[i].Dispose();
            _allShapes.Clear();
            _shapes.Clear();

            if (_preview != null)
            {
                _preview.Dispose();
                _preview = null;
            }

            if (_toastTimer != null)
            {
                _toastTimer.Stop();
                _toastTimer.Dispose();
                _toastTimer = null;
            }

            if (_badgeFont != null) _badgeFont.Dispose();
            if (_hintFont != null) _hintFont.Dispose();

            if (!_suppressReport && _context != null && !string.IsNullOrEmpty(_closeMessage))
                _context.Report(_closeMessage);

            base.OnFormClosed(e);
        }
    }
}
