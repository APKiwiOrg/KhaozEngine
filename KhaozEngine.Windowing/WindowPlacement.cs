using System;
using System.Collections.Generic;

namespace KhaozEngine.Windowing
{
    /// <summary>A connected monitor's identity and bounds in virtual-desktop (window) coordinates.</summary>
    public readonly record struct MonitorInfo(int Index, string Name, int X, int Y, int Width, int Height)
    {
        /// <summary>X of the monitor centre.</summary>
        public int CenterX => X + Width / 2;
        /// <summary>Y of the monitor centre.</summary>
        public int CenterY => Y + Height / 2;
    }

    /// <summary>The placement math for a window: which monitor it is on, where its centre goes and how it stays on a screen.</summary>
    public static class WindowPlacement
    {
        /// <summary>A window must keep at least this many points visible on both axes (or its whole
        /// extent, when smaller) to count as adequately on-screen.</summary>
        const int MinVisible = 48;

        // More than a title bar needs, because X11 gives its real height only for a window that is shown.
        const int TitleBarPoints = 40;

        /// <summary>The monitor a window rect belongs to: the one containing the window centre, else
        /// the one it overlaps most, else the nearest by centre distance. Returns -1 when
        /// <paramref name="monitors"/> is empty (headless / no display).</summary>
        public static int MonitorIndexFor(int wx, int wy, int ww, int wh, IReadOnlyList<MonitorInfo> monitors)
        {
            if (monitors == null || monitors.Count == 0) return -1;
            int cx = wx + ww / 2, cy = wy + wh / 2;

            int bestOverlap = -1; long bestOverlapArea = 0;
            int nearest = 0; long nearestDist = long.MaxValue;
            for (int i = 0; i < monitors.Count; i++)
            {
                MonitorInfo m = monitors[i];
                if (cx >= m.X && cx < m.X + m.Width && cy >= m.Y && cy < m.Y + m.Height)
                    return i; // centre containment wins outright

                long area = OverlapArea(wx, wy, ww, wh, m);
                if (area > bestOverlapArea) { bestOverlapArea = area; bestOverlap = i; }

                long dx = cx - m.CenterX, dy = cy - m.CenterY, dist = dx * dx + dy * dy;
                if (dist < nearestDist) { nearestDist = dist; nearest = i; }
            }
            return bestOverlapArea > 0 ? bestOverlap : nearest;
        }

        /// <summary>Index of the RIGHTMOST monitor: the greatest <see cref="MonitorInfo.X"/> origin, ties
        /// broken by the lower index. Returns -1 when <paramref name="monitors"/> is empty (headless / no
        /// display). The origin is compared rather than the right edge, so a narrow monitor parked to the
        /// right of a wide one still wins, which is what "the one on the right" means to a person looking
        /// at the desk.</summary>
        public static int RightmostIndex(IReadOnlyList<MonitorInfo> monitors)
            => ExtremeIndex(monitors, rightmost: true);

        /// <summary>Index of the LEFTMOST monitor: the least <see cref="MonitorInfo.X"/> origin, ties broken
        /// by the lower index. Returns -1 when <paramref name="monitors"/> is empty.</summary>
        public static int LeftmostIndex(IReadOnlyList<MonitorInfo> monitors)
            => ExtremeIndex(monitors, rightmost: false);

        static int ExtremeIndex(IReadOnlyList<MonitorInfo> monitors, bool rightmost)
        {
            if (monitors == null || monitors.Count == 0) return -1;
            int best = 0;
            for (int i = 1; i < monitors.Count; i++)
            {
                int x = monitors[i].X, bx = monitors[best].X;
                if (rightmost ? x > bx : x < bx) best = i;
            }
            return best;
        }

        /// <summary>The window top-left that centres a <paramref name="ww"/> x <paramref name="wh"/>
        /// window on <paramref name="m"/>.</summary>
        public static (int X, int Y) CenterOn(MonitorInfo m, int ww, int wh)
            => (m.X + (m.Width - ww) / 2, m.Y + (m.Height - wh) / 2);

        /// <summary>The client top-left that centres a new window in <paramref name="area"/> and leaves room for its title bar.</summary>
        internal static (int X, int Y) OpenIn(MonitorInfo area, int ww, int wh, float coordinatesPerPoint)
        {
            float scale = DisplayScale.IsUsable(coordinatesPerPoint) ? coordinatesPerPoint : 1f;
            var (x, y) = CenterOn(area, ww, wh);
            return (Math.Max(x, area.X), Math.Max(y, area.Y + (int)MathF.Ceiling(TitleBarPoints * scale)));
        }

        /// <summary>Clamp a window rect back on-screen. When the window already keeps at least
        /// <see cref="MinVisible"/> points visible on both axes it is returned unchanged; otherwise it
        /// is relocated onto its best monitor (greatest overlap, else nearest centre) with the top-left
        /// clamped so the window sits inside that monitor, or at the monitor origin when the window is
        /// larger than the monitor. Position only (never resizes). Returns the input unchanged when
        /// <paramref name="monitors"/> is empty.</summary>
        public static (int X, int Y) ClampVisible(int wx, int wy, int ww, int wh, IReadOnlyList<MonitorInfo> monitors)
        {
            if (monitors == null || monitors.Count == 0) return (wx, wy);

            int target = MonitorIndexFor(wx, wy, ww, wh, monitors);
            MonitorInfo m = monitors[target < 0 ? 0 : target];

            int visW = OverlapLength(wx, ww, m.X, m.Width);
            int visH = OverlapLength(wy, wh, m.Y, m.Height);
            if (visW >= Math.Min(MinVisible, ww) && visH >= Math.Min(MinVisible, wh))
                return (wx, wy);

            return (ClampAxis(wx, ww, m.X, m.Width), ClampAxis(wy, wh, m.Y, m.Height));
        }

        /// <summary>Whether a monitor shows any part of a window rect.</summary>
        internal static bool IsShown(int wx, int wy, int ww, int wh, IReadOnlyList<MonitorInfo> monitors)
        {
            foreach (var m in monitors)
                if (OverlapArea(wx, wy, ww, wh, m) > 0) return true;
            return false;
        }

        static long OverlapArea(int wx, int wy, int ww, int wh, MonitorInfo m)
            => (long)OverlapLength(wx, ww, m.X, m.Width) * OverlapLength(wy, wh, m.Y, m.Height);

        static int OverlapLength(int aStart, int aLen, int bStart, int bLen)
        {
            int lo = Math.Max(aStart, bStart), hi = Math.Min(aStart + aLen, bStart + bLen);
            return Math.Max(0, hi - lo);
        }

        // Clamp a window start so a wLen-long window sits inside [mStart, mStart+mLen); pin to the
        // monitor origin (title bar visible) when the window is larger than the monitor.
        static int ClampAxis(int wStart, int wLen, int mStart, int mLen)
            => wLen >= mLen ? mStart : Math.Clamp(wStart, mStart, mStart + mLen - wLen);
    }
}
