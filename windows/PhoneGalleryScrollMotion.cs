using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace NorthCedar.PhoneHub
{
    internal sealed class GalleryScrollMotion : IDisposable
    {
        private const double Response = 20;
        private readonly Control owner;
        private readonly Func<int> maximum;
        private readonly System.Threading.Timer timer;
        private readonly Action frame;
        private double target, velocity;
        private long lastFrame;
        private int framePending;
        private bool paused;

        public double Offset { get; private set; }
        public bool IsAnimating { get; private set; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfo(uint action, uint parameter, out int result, uint flags);

        public GalleryScrollMotion(Control owner, Func<int> maximum)
        {
            this.owner = owner;
            this.maximum = maximum;
            frame = Animate;
            timer = new System.Threading.Timer(QueueFrame);
        }

        public void Reset(double position)
        {
            if (IsAnimating)
            {
                IsAnimating = false;
                timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
            Offset = target = Math.Clamp(position, 0, maximum());
            velocity = 0;
            owner.Invalidate();
        }

        public void Wheel(MouseEventArgs e, int rowHeight, int viewportHeight)
        {
            int lines = SystemInformation.MouseWheelScrollLines;
            int limit = maximum();
            if (paused || lines == 0 || e.Delta == 0 || limit == 0) return;
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            int distance = lines < 0 ? Math.Max(rowHeight, viewportHeight - rowHeight) : lines * rowHeight;
            double movement = -e.Delta / 120.0 * distance;
            long now = Stopwatch.GetTimestamp();
            if (IsAnimating)
            {
                Advance(now);
                if ((target - Offset) * movement < 0)
                {
                    target = Offset;
                    velocity = 0;
                }
            }
            target = Math.Clamp(target + movement, 0, limit);
            if (IsAnimating) { owner.Invalidate(); return; }
            if (Math.Abs(target - Offset) < 0.01) return;
            if (SystemParametersInfo(0x1042, 0, out int animation, 0) && animation == 0) Reset(target);
            else
            {
                lastFrame = now;
                IsAnimating = true;
                timer.Change(0, 16);
            }
        }

        private void QueueFrame(object state)
        {
            if (owner.IsDisposed || !owner.IsHandleCreated || Interlocked.Exchange(ref framePending, 1) != 0) return;
            try { owner.BeginInvoke(frame); }
            catch (InvalidOperationException) { Interlocked.Exchange(ref framePending, 0); }
        }

        private void Advance(long now)
        {
            double elapsed = Math.Min(0.060, Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds);
            lastFrame = now;
            double distance = Offset - target;
            double slope = velocity + Response * distance;
            double decay = Math.Exp(-Response * elapsed);
            Offset = Math.Clamp(target + (distance + slope * elapsed) * decay, 0, maximum());
            velocity = (velocity - Response * slope * elapsed) * decay;
        }

        private void Animate()
        {
            Interlocked.Exchange(ref framePending, 0);
            if (paused || !IsAnimating || owner.IsDisposed) return;
            double before = Offset;
            Advance(Stopwatch.GetTimestamp());
            if (Math.Abs(target - Offset) < 0.45 && Math.Abs(velocity) < 8) Reset(target);
            else if (Math.Round(before) != Math.Round(Offset)) owner.Invalidate();
        }

        public void SetPaused(bool value)
        {
            if (paused == value) return;
            paused = value;
            if (!IsAnimating) return;
            if (paused) timer.Change(Timeout.Infinite, Timeout.Infinite);
            else
            {
                lastFrame = Stopwatch.GetTimestamp();
                timer.Change(0, 16);
            }
        }

        public void Dispose()
        {
            IsAnimating = false;
            timer.Dispose();
        }
    }
}
