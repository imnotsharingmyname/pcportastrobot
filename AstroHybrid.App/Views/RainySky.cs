using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AstroHybrid.App.Views
{
    /// <summary>The night view from a plane window on the developer's message: a still scene with light rain over it.</summary>
    public sealed class RainySky : Grid
    {
        public RainySky()
        {
            ClipToBounds = true;
            IsHitTestVisible = false;
            var random = new SceneRandom();
            Children.Add(new Scene(random) { CacheMode = new BitmapCache(2) });
            Children.Add(new Rain(random));
        }

        // The same sequence on every start, so the scene always looks the same.
        private sealed class SceneRandom
        {
            private long _seed = 52;

            public double Next()
            {
                _seed = _seed * 16807 % 2147483647;
                return _seed / 2147483647.0;
            }

            public double[][] Rows(int count, int columns)
            {
                var rows = new double[count][];
                for (int i = 0; i < count; i++)
                {
                    rows[i] = new double[columns];
                    for (int j = 0; j < columns; j++) rows[i][j] = Next();
                }
                return rows;
            }
        }

        private static SolidColorBrush Brush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static Color Hex(string color) => (Color)ColorConverter.ConvertFromString(color);

        private static Color Alpha(double alpha, byte r, byte g, byte b) => Color.FromArgb((byte)Math.Round(alpha * 255), r, g, b);

        private sealed class Scene : FrameworkElement
        {
            private readonly double[][] _clouds, _lights, _drops;

            public Scene(SceneRandom random)
            {
                _clouds = random.Rows(38, 4);
                _lights = random.Rows(106, 4);
                _drops = random.Rows(155, 5);
            }

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight;
                if (w <= 0 || h <= 0) return;

                var sky = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                sky.GradientStops.Add(new GradientStop(Hex("#101E34"), 0));
                sky.GradientStops.Add(new GradientStop(Hex("#344966"), 0.4));
                sky.GradientStops.Add(new GradientStop(Hex("#647384"), 0.65));
                sky.GradientStops.Add(new GradientStop(Hex("#374859"), 0.77));
                sky.GradientStops.Add(new GradientStop(Hex("#101722"), 1));
                dc.DrawRectangle(sky, null, new Rect(0, 0, w, h));
                Glow(dc, w * 0.72, h * 0.65, 160, 160, Hex("#50ECB390"));

                foreach (var c in _clouds)
                {
                    double radius = c[2] * 110 + 35;
                    Glow(dc, c[0] * w, c[1] * 0.67 * h, radius, radius * 0.27, Alpha(c[3] * 0.14, 8, 19, 37));
                }

                DrawSkyline(dc, w, h);

                foreach (var l in _lights)
                {
                    double x = l[0] * w, y = h * (0.66 + l[1] * 0.16), size = l[2];
                    var color = Hex(size > 0.68 ? "#FFCD89" : size > 0.3 ? "#B0D6FF" : "#FF9280");
                    dc.PushOpacity(0.2 + l[3] * 0.6);
                    Glow(dc, x, y, 3 + size * 6, 3 + size * 6, color);
                    dc.DrawEllipse(Brush(color), null, new Point(x, y), 0.5 + size, 0.5 + size);
                    dc.Pop();
                }

                DrawPlane(dc, w, h);

                foreach (var d in _drops) DrawDrop(dc, d[0] * w, d[1] * h, d[2] * 1.6 + 0.45, d[3] * 0.35 + 0.06, d[4]);
            }

            private static void Glow(DrawingContext dc, double x, double y, double rx, double ry, Color color)
            {
                var brush = new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B));
                brush.Freeze();
                dc.DrawEllipse(brush, null, new Point(x, y), rx, ry);
            }

            private static void DrawSkyline(DrawingContext dc, double w, double h)
            {
                var land = new StreamGeometry();
                using (var g = land.Open())
                {
                    g.BeginFigure(new Point(0, h), true, true);
                    for (int i = 0; i < 65; i++)
                    {
                        double x = i / 64.0 * w, y = h * (0.67 + 0.017 * Math.Sin(i * 4) + 0.012 * Math.Sin(i * 7));
                        g.LineTo(new Point(x, y), false, false);
                        g.LineTo(new Point(x + w / 64, y), false, false);
                    }
                    g.LineTo(new Point(w, h), false, false);
                }
                land.Freeze();
                dc.DrawGeometry(Brush(Hex("#1B2A3C")), null, land);
            }

            private static readonly Geometry Plane = Geometry.Parse(
                "M58,-2 C55,-5 49,-6 42,-6 L8,-6 -15,-25 -24,-25 -11,-5 -39,-4 -49,-16 -55,-16 -51,-1 -42,3 -6,6 -31,23 -21,23 14,6 45,5 Q61,4 58,-2 Z");

            private static void DrawPlane(DrawingContext dc, double w, double h)
            {
                double scale = Math.Min(w / 600, 1.1);
                dc.PushTransform(new TranslateTransform(w * 0.74, h * 0.35));
                dc.PushTransform(new RotateTransform(-0.12 * 180 / Math.PI));
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.DrawGeometry(Brush(Hex("#101C2C")), null, Plane);
                var windows = Brush(Hex("#7AE3CDA7"));
                for (int i = 0; i < 12; i++) dc.DrawRectangle(windows, null, new Rect(-28 + i * 5, -2, 2, 1.3));
                Glow(dc, 53, 0, 7, 7, Hex("#E0FFE6BD"));
                Glow(dc, -26, 22, 4, 4, Hex("#FA7474"));
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }

            private static void DrawDrop(DrawingContext dc, double x, double y, double size, double alpha, double stretch)
            {
                dc.PushTransform(new RotateTransform(0.15 * 180 / Math.PI, x, y));
                dc.DrawEllipse(Brush(Alpha(alpha, 8, 23, 42)), null, new Point(x, y), size, size * (1.2 + stretch));

                // The light caught on the drop's lower edge, from 0.3 to 2.7 radians.
                double rx = size * 0.85, ry = size * 1.25;
                var edge = new StreamGeometry();
                using (var g = edge.Open())
                {
                    g.BeginFigure(new Point(x + rx * Math.Cos(0.3), y + ry * Math.Sin(0.3)), false, false);
                    g.ArcTo(new Point(x + rx * Math.Cos(2.7), y + ry * Math.Sin(2.7)), new Size(rx, ry), 0, false, SweepDirection.Clockwise, true, false);
                }
                edge.Freeze();
                var pen = new Pen(Brush(Alpha(alpha * 0.8, 207, 230, 255)), 0.65);
                pen.Freeze();
                dc.DrawGeometry(null, pen, edge);
                dc.Pop();
            }
        }

        private sealed class Rain : FrameworkElement
        {
            private readonly double[][] _rain;
            private readonly Pen _pen = new Pen(Brush(Hex("#19C4DDFF")), 0.6);
            private readonly Stopwatch _clock = new Stopwatch();
            private readonly DispatcherTimer _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

            public Rain(SceneRandom random)
            {
                _rain = random.Rows(40, 4);
                _pen.Freeze();
                _timer.Tick += (s, e) => InvalidateVisual();
                // Still when Windows' animation effects are off.
                Loaded += (s, e) => { if (SystemParameters.ClientAreaAnimation) { _clock.Start(); _timer.Start(); } };
                Unloaded += (s, e) => _timer.Stop();
            }

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight, time = _clock.Elapsed.TotalMilliseconds;
                foreach (var r in _rain)
                {
                    double length = r[2] * 13 + 5, speed = r[3] * 12 + 5;
                    double y = (r[1] * h + time * speed * 0.001) % (h + 40) - 20, x = r[0] * w - y * 0.1;
                    dc.DrawLine(_pen, new Point(x, y), new Point(x + 1.5, y - length));
                }
            }
        }
    }
}
