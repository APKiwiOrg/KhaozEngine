using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Windowing;

internal sealed class NativeGamepadReader
{
    Dictionary<uint, uint> _previous = new();
    Dictionary<uint, uint> _current = new();

    internal IReadOnlyList<GamepadState> Read(ReadOnlySpan<khaoz_platform_gamepad> pads)
    {
        _current.Clear();
        var states = pads.Length == 0 ? Array.Empty<GamepadState>() : new GamepadState[pads.Length];
        for (int i = 0; i < pads.Length; i++)
        {
            ref readonly var pad = ref pads[i];
            _previous.TryGetValue(pad.instance_id, out uint previous);
            _current.Add(pad.instance_id, pad.buttons_down);
            states[i] = new GamepadState(i, Buttons(pad.buttons_down), Buttons(pad.buttons_down & ~previous),
                Buttons(previous & ~pad.buttons_down), new Vector2(pad.left_x, pad.left_y),
                new Vector2(pad.right_x, pad.right_y), pad.left_trigger, pad.right_trigger);
        }
        (_previous, _current) = (_current, _previous);
        return states;
    }

    static HashSet<GamepadButton> Buttons(uint mask)
    {
        var buttons = new HashSet<GamepadButton>();
        while (mask != 0)
        {
            int index = BitOperations.TrailingZeroCount(mask);
            buttons.Add((GamepadButton)index);
            mask &= mask - 1;
        }
        return buttons;
    }
}
