using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class MaterialParamsLayoutTests
{
    static readonly GpuShaderBundle Bundle = GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly);
    static readonly Dictionary<string, (int Set, int Binding)> Roster = new(StringComparer.Ordinal)
    {
        ["coverage.model"] = (1, 12),
        ["coverage.model-dissolve"] = (1, 12),
        ["coverage.model-dissolve-motion"] = (1, 12),
        ["coverage.model-motion"] = (1, 12),
        ["foliage.lit"] = (0, 22),
        ["foliage.lit-motion"] = (0, 22),
        ["foliage.prepared-lit"] = (0, 22),
        ["foliage.prepared-lit-motion"] = (0, 22),
        ["model.cpu-skinned-dissolve-motion"] = (0, 22),
        ["model.cpu-skinned-motion"] = (0, 22),
        ["model.rigid"] = (0, 22),
        ["model.rigid-dissolve"] = (0, 22),
        ["model.rigid-motion"] = (0, 22),
        ["model.skinned"] = (1, 12),
        ["model.skinned-dissolve"] = (1, 12),
        ["model.skinned-dissolve-motion"] = (1, 12),
        ["model.skinned-motion"] = (1, 12),
    };

    public static TheoryData<string, string, int, int> DeclaringPrograms()
    {
        var cases = new TheoryData<string, string, int, int>();
        foreach (var program in Bundle.Programs)
            if (Roster.TryGetValue(program.Id, out var layout))
                cases.Add(program.Id, program.Variant, layout.Set, layout.Binding);
        return cases;
    }

    [Fact]
    public void The_CSharp_mirror_is_one_std140_vec4()
    {
        Assert.Equal(16, Marshal.SizeOf<ModelRenderer.MaterialParamsUbo>());
        Assert.Equal((int)ModelRenderer.MaterialParamsUbo.SizeInBytes, Marshal.SizeOf<ModelRenderer.MaterialParamsUbo>());
        Assert.Equal(0, (int)Marshal.OffsetOf<ModelRenderer.MaterialParamsUbo>(nameof(ModelRenderer.MaterialParamsUbo.Emissive)));
    }

    [Fact]
    public void The_programs_declaring_the_block_are_the_material_layout_roster()
    {
        var declaring = Bundle.Programs
            .Where(program => program.Bindings.Any(binding => binding.Name == "MaterialParams"))
            .Select(program => program.Id).Distinct(StringComparer.Ordinal);
        Assert.Equal(Roster.Keys.Order(StringComparer.Ordinal), declaring.Order(StringComparer.Ordinal));
    }

    [Theory, MemberData(nameof(DeclaringPrograms))]
    public void A_material_program_declares_the_block_at_its_layouts_binding(string id, string variant, int set, int binding)
    {
        var program = Bundle.Get(id, variant);
        var material = Assert.Single(program.Bindings, entry => entry.Name == "MaterialParams");
        Assert.Equal((set, binding, GpuResourceKind.UniformBuffer), (material.Set, material.Binding, material.Kind));
        var fragment = new LitModelPackingTests.SpirvPacking(program.Fragment.Spirv.Span);
        var block = fragment.AssertNamedBlock(set, binding, [("MaterialEmissive", 0)]);
        fragment.AssertFloat4Member(block, 0);
    }
}
