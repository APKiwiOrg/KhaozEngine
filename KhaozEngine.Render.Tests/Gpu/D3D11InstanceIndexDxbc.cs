using System.Globalization;
using System.Linq;
using System.Numerics;
using static KhaozEngine.Tests.Gpu.TemporalVisibilityDxbc;

namespace KhaozEngine.Tests.Gpu;

internal static class D3D11InstanceIndexDxbc
{
    internal static bool WritesDirectSignedConversion(string disassembly,
        (uint Register, uint Mask) instanceInput, (uint Register, uint Mask) slotOutput)
    {
        if (!BitOperations.IsPow2(instanceInput.Mask) || !BitOperations.IsPow2(slotOutput.Mask)) return false;

        var code = Parse(disassembly);
        // The fixture is straight-line code. An unknown instruction could change which write reaches ret.
        if (code.Count < 2 || code[^1].Opcode != "ret"
            || code.Take(code.Count - 1).Any(step => step.Opcode is not ("mov" or "itof")))
            return false;

        string inputRegister = "v" + instanceInput.Register.ToString(CultureInfo.InvariantCulture);
        int inputLane = BitOperations.TrailingZeroCount(instanceInput.Mask);
        string register = "o" + slotOutput.Register.ToString(CultureInfo.InvariantCulture);
        int lane = BitOperations.TrailingZeroCount(slotOutput.Mask);
        bool converted = false;
        for (int i = code.Count - 2; i >= 0; i--)
        {
            var step = code[i];
            if (step.Destinations.Length != 1 || step.Sources.Length != 1) return false;
            var destination = Operand.Parse(step.Destinations[0]);
            if (destination.Name != register || !destination.Mask().Contains(lane)) continue;

            var source = Operand.Parse(step.Sources[0]);
            if (source.Negated || source.Absolute) return false;
            if (step.Opcode == "itof")
            {
                if (converted) return false;
                converted = true;
            }

            lane = source.Component(lane);
            if (source.Name == inputRegister) return converted && lane == inputLane;
            if (!source.IsRegister) return false;
            register = source.Name;
        }
        return false;
    }
}
