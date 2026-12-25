using System;

namespace KhaozEngine.Windowing.Rumble
{
    /// <summary>The gamepad rumble output: a sustained level and decaying pulses, of which the strongest reaches each motor.</summary>
    public interface IRumble
    {
        /// <summary>
        /// Set a SUSTAINED vibration level for a player's pad. <paramref name="lowFrequency"/> drives the heavy
        /// (left) motor, <paramref name="highFrequency"/> the light (right) motor; both are clamped to [0,1]. The
        /// level holds until changed (set both to 0 to stop the sustained layer). Pulses compose on top via MAX.
        /// A disconnected / motor-less pad is a graceful no-op.
        /// </summary>
        void SetRumble(PlayerIndex player, float lowFrequency, float highFrequency);

        /// <summary>
        /// Fire a fire-and-forget rumble pulse on a player's pad: it reaches <paramref name="intensity"/> (applied to
        /// both motors, or scaled per motor via <paramref name="highFrequencyScale"/>) and decays to zero over
        /// <paramref name="duration"/>, then auto-stops. Ticked by the engine loop. Multiple live pulses and the
        /// sustained level compose by per-motor MAX. A non-positive duration or a zero intensity is a no-op.
        /// </summary>
        /// <param name="player">Which pad.</param>
        /// <param name="intensity">Peak intensity in [0,1], applied to the low-frequency (heavy) motor.</param>
        /// <param name="duration">How long the pulse lasts before it auto-stops.</param>
        /// <param name="highFrequencyScale">Scales the peak for the high-frequency (light) motor relative to
        /// <paramref name="intensity"/> (default 1 = same peak on both). Clamped so the resulting peak stays in [0,1].</param>
        /// <param name="shape">Decay shape over the pulse's lifetime.</param>
        void Pulse(PlayerIndex player, float intensity, TimeSpan duration,
            float highFrequencyScale = 1f, RumbleDecay shape = RumbleDecay.Linear);

        /// <summary>
        /// Advance all live pulses by <paramref name="dt"/> seconds, recompute each player's effective motor levels
        /// (sustained MAX live pulses), and push them to the device. The engine loop calls this once per frame; a
        /// game driving <see cref="AppWindow.Run(System.Action{Frame})"/> directly should call it once per frame too. Idempotent for
        /// <paramref name="dt"/> &lt;= 0 (pushes current levels without advancing time).
        /// </summary>
        void Tick(float dt);

        /// <summary>Immediately stop everything on every player (clears sustained levels and all live pulses, pushes zero).</summary>
        void StopAll();

        /// <summary>Immediately stop everything on one player (clears its sustained level and pulses, pushes zero for it).</summary>
        void Stop(PlayerIndex player);
    }

    /// <summary>Decay shape of a rumble <see cref="IRumble.Pulse"/> over its lifetime.</summary>
    public enum RumbleDecay
    {
        /// <summary>Hold the peak intensity flat for the whole duration, then cut to zero (a square pulse).</summary>
        Constant = 0,
        /// <summary>Ramp linearly from the peak down to zero across the duration (the default).</summary>
        Linear = 1,
        /// <summary>Quadratic ease-out: starts at the peak and falls off faster early, tailing to zero (a sharp "hit").</summary>
        EaseOut = 2,
    }
}
