using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SbusMonitor
{
    internal sealed class PoseView : Control
    {
        private sealed class Motion
        {
            public double[] Shown, From;
            public int[] Target;
            public long Start;

            public bool SetTarget(int[] next, long now)
            {
                if (next == null)
                {
                    bool wasVisible = Shown != null;
                    Shown = From = null;
                    Target = null;
                    return wasVisible;
                }
                if (Target != null && Target[0] == next[0] && Target[1] == next[1] && Target[2] == next[2])
                    return false;
                if (Shown == null)
                {
                    Shown = new[] { (double)next[0], next[1], next[2] };
                    Target = next;
                    return true;
                }

                Advance(now);
                From = (double[])Shown.Clone();
                Target = next;
                Start = now;
                return true;
            }

            public bool Advance(long now)
            {
                if (From == null)
                    return false;
                double t = Math.Min(1, (now - Start) / 24.0);
                for (int i = 0; i < 3; i++)
                    Shown[i] = From[i] + (Target[i] - From[i]) * t;
                if (t == 1)
                    From = null;
                return true;
            }
        }

        private static readonly double[,] Corners =
        {
            { -.7, -.7, -.7 }, { .7, -.7, -.7 }, { .7, .7, -.7 }, { -.7, .7, -.7 },
            { -.7, -.7,  .7 }, { .7, -.7,  .7 }, { .7, .7,  .7 }, { -.7, .7,  .7 }
        };
        private static readonly double[] Neutral = { 0, 0, 0 };
        private readonly Motion raw = new Motion();
        private readonly Motion processed = new Motion();

        public bool English { get; set; }

        public PoseView()
        {
            BackColor = Theme.Background;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        public void SetPoses(int[] rawAxes, int[] outputAxes, long now)
        {
            bool rawChanged = raw.SetTarget(rawAxes, now);
            bool outputChanged = processed.SetTarget(outputAxes, now);
            if (rawChanged || outputChanged)
                Invalidate();
        }

        public void Advance(long now)
        {
            bool rawMoved = raw.Advance(now);
            bool outputMoved = processed.Advance(now);
            if (rawMoved || outputMoved)
                Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float half = ClientSize.Width / 2f;
            using (var divider = new Pen(Theme.Border))
                g.DrawLine(divider, half, 10, half, ClientSize.Height - 12);
            DrawPose(g, half / 2, raw.Shown, English ? "Raw SBUS" : "Вход SBUS");
            DrawPose(g, half * 1.5f, processed.Shown, English ? "After settings" : "После обработки");
        }

        private void DrawPose(Graphics g, float cx, double[] axes, string title)
        {
            using (var heading = new SolidBrush(Theme.Text))
                CenterText(g, title, heading, cx, 4);
            bool valid = axes != null;
            axes = axes ?? Neutral;
            double pitch = axes[0] * 1.10 / 1024;
            double yaw = -axes[1] * 1.35 / 1024;
            double roll = axes[2] * 1.55 / 1024;
            double cp = Math.Cos(pitch), sp = Math.Sin(pitch);
            double cyaw = Math.Cos(yaw), syaw = Math.Sin(yaw);
            double cr = Math.Cos(roll), sr = Math.Sin(roll);
            float cy = ClientSize.Height / 2f + 5;

            // Roll about Y, pitch about X, then yaw about Z. The viewer looks along +Y.
            Func<double, double, double, PointF> project = (x, y, z) =>
            {
                double x1 = x * cr + z * sr;
                double z1 = -x * sr + z * cr;
                double y2 = y * cp - z1 * sp;
                double z2 = y * sp + z1 * cp;
                double x3 = x1 * cyaw - y2 * syaw;
                double y3 = x1 * syaw + y2 * cyaw;
                double scale = 27 * (6 / (6 + y3));
                return new PointF((float)(cx + x3 * scale), (float)(cy - z2 * scale));
            };

            var corners = new PointF[8];
            for (int i = 0; i < corners.Length; i++)
                corners[i] = project(Corners[i, 0], Corners[i, 1], Corners[i, 2]);
            using (var wire = new Pen(valid ? Theme.Muted : Theme.Border))
            using (var top = new Pen(valid ? Theme.Text : Theme.Border))
            {
                for (int i = 0; i < 4; i++)
                {
                    int next = (i + 1) % 4;
                    g.DrawLine(wire, corners[i], corners[next]);
                    g.DrawLine(wire, corners[i], corners[i + 4]);
                    g.DrawLine(top, corners[i + 4], corners[next + 4]);
                }
            }

            if (!valid)
            {
                using (var muted = new SolidBrush(Theme.Muted))
                    CenterText(g, English ? "No signal" : "Нет сигнала", muted, cx, ClientSize.Height - 24);
                return;
            }

            PointF origin = project(0, 0, 0);
            PointF right = project(1.2, 0, 0);
            PointF up = project(0, 0, 1.2);
            PointF forward = project(0, 2.1, 0);
            using (var xPen = new Pen(Theme.PoseX))
            using (var xLabel = new SolidBrush(Theme.PoseX))
            using (var zPen = new Pen(Theme.PoseZ))
            using (var zLabel = new SolidBrush(Theme.PoseZ))
            {
                g.DrawLine(xPen, origin, right);
                g.DrawString("X", Font, xLabel, right.X + 3, right.Y - 11);
                g.DrawLine(zPen, origin, up);
                g.DrawString("Z", Font, zLabel, up.X + 3, up.Y - 11);
            }

            float dx = forward.X - origin.X, dy = forward.Y - origin.Y;
            using (var yLabel = new SolidBrush(Theme.PoseY))
            {
                if (dx * dx + dy * dy < 36)
                {
                    using (var yPen = new Pen(Theme.PoseY))
                    {
                        g.DrawEllipse(yPen, origin.X - 5, origin.Y - 5, 10, 10);
                        g.DrawLine(yPen, origin.X - 2, origin.Y - 2, origin.X + 2, origin.Y + 2);
                        g.DrawLine(yPen, origin.X - 2, origin.Y + 2, origin.X + 2, origin.Y - 2);
                    }
                    g.DrawString("Y", Font, yLabel, origin.X + 8, origin.Y + 7);
                }
                else
                {
                    using (var arrow = new Pen(Theme.PoseY, 3) { EndCap = LineCap.ArrowAnchor })
                        g.DrawLine(arrow, origin, forward);
                    float y = forward.Y < cy - 10 ? Math.Max(30, forward.Y - 17) : Math.Max(cy + 7, forward.Y + 4);
                    g.DrawString("Y", Font, yLabel, forward.X + 3, y);
                }
            }

        }

        private void CenterText(Graphics g, string text, Brush brush, float x, float y)
        {
            g.DrawString(text, Font, brush, x - g.MeasureString(text, Font).Width / 2, y);
        }
    }
}
