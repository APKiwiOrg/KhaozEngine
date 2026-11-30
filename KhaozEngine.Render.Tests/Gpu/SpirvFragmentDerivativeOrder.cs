using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class SpirvFragmentDerivativeOrder
{
    const uint Function = 54, FunctionEnd = 56;
    const uint Kill = 252, Return = 253, ReturnValue = 254;
    const uint TerminateInvocation = 4416, DemoteToHelperInvocation = 5380;

    /// <summary>Checks instruction order within each fragment function for derivatives after a discard or return.</summary>
    internal static void RequireBeforeDiscardOrReturn(GpuShaderProgram program)
    {
        var instructions = new SpirvLocalSize.Instructions(program.Fragment.Spirv.Span, program.Id);
        uint function = 0, firstExit = 0;
        int functions = 0;
        while (instructions.MoveNext())
        {
            uint opcode = instructions.Opcode;
            switch (opcode)
            {
                case Function:
                    function = instructions.Current[2];
                    firstExit = 0;
                    functions++;
                    break;
                case FunctionEnd:
                    function = 0;
                    break;
                case Kill or TerminateInvocation or DemoteToHelperInvocation or Return or ReturnValue:
                    if (firstExit == 0) firstExit = opcode;
                    break;
                case >= 207 and <= 215:
                case var sample when IsImplicitLodSample(sample):
                    Assert.True(function != 0 && firstExit == 0,
                        $"{program.Id}/{program.Variant}, fragment function %{function}: derivative opcode {opcode} follows exit opcode {firstExit}.");
                    break;
            }
        }
        Assert.True(functions > 0, $"{program.Id}/{program.Variant} has no fragment functions.");
    }

    internal static int ImplicitLodSampleCount(GpuShaderProgram program)
    {
        var instructions = new SpirvLocalSize.Instructions(program.Fragment.Spirv.Span, program.Id);
        int count = 0;
        while (instructions.MoveNext())
            if (IsImplicitLodSample(instructions.Opcode)) count++;
        return count;
    }

    static bool IsImplicitLodSample(uint opcode) => opcode is 87 or 89 or 91 or 93 or 305 or 307 or 309 or 311;
}
