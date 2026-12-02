using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory
{
    public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d)
    {
        GpuResourceLayoutElement[] elements = d.Elements is { } source ? (GpuResourceLayoutElement[])source.Clone() : [];
        var native = new khaoz_gpu_resource_layout_element[elements.Length];
        for (int i = 0; i < elements.Length; i++)
            native[i] = DescribeElement(elements[i], i);

        fixed (khaoz_gpu_resource_layout_element* bindings = native)
        {
            var desc = new khaoz_gpu_resource_layout_desc
            {
                size = (uint)sizeof(khaoz_gpu_resource_layout_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                elements = bindings,
                element_count = (uint)native.Length,
            };
            ulong handle;
            khaoz_gpu_refusal refusal;
            Check(khaoz_gpu_resource_layout_create(device.Handle, &desc, &handle, &refusal),
                in refusal, nameof(CreateResourceLayout), nameof(d));
            return new CppGpuResourceLayout(device, handle, elements);
        }
    }

    static khaoz_gpu_resource_layout_element DescribeElement(in GpuResourceLayoutElement element, int index)
    {
        const GpuShaderStages graphics = GpuShaderStages.Vertex | GpuShaderStages.Geometry |
            GpuShaderStages.TessellationControl | GpuShaderStages.TessellationEvaluation | GpuShaderStages.Fragment;
        VulkanDescriptorPolicy.TypeFor(element, index);
        if (element.Kind is GpuResourceKind.StructuredBufferReadWrite or GpuResourceKind.TextureReadWrite)
            throw Unsupported(element.Kind.ToString());
        if ((element.Stages & ~(graphics | GpuShaderStages.Compute)) != 0)
            throw new ArgumentOutOfRangeException(nameof(element), element.Stages, "The shader stage mask is invalid.");
        if ((element.Stages & GpuShaderStages.Compute) != 0)
            throw Unsupported(nameof(GpuShaderStages.Compute));

        return new khaoz_gpu_resource_layout_element
        {
            size = (uint)sizeof(khaoz_gpu_resource_layout_element),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            kind = (uint)element.Kind,
            stages = (uint)element.Stages,
            dynamic_offset = element.Dynamic ? 1u : 0u,
        };
    }

    public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d)
    {
        var layout = CppGpuResourceLayout.RequireLayout(d.Layout, "a resource set");
        var elements = layout.Elements;
        var resources = d.Resources ?? [];
        if (resources.Length != elements.Length)
            throw CountMismatch(elements.Length, resources.Length);

        var native = new khaoz_gpu_resource_binding[resources.Length];
        for (int i = 0; i < native.Length; i++)
            native[i] = DescribeResource(resources[i], elements[i], i);

        fixed (khaoz_gpu_resource_binding* bindings = native)
        {
            var desc = new khaoz_gpu_resource_set_desc
            {
                size = (uint)sizeof(khaoz_gpu_resource_set_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                layout = layout.Handle,
                bindings = bindings,
                binding_count = (uint)native.Length,
            };
            ulong handle;
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_resource_set_create(device.Handle, &desc, &handle, &refusal);
            CheckSetBinding(in refusal, elements, native);
            Check(status, in refusal, nameof(CreateResourceSet), refusal.subject == desc.layout ? "layout" : "resource");
            return new CppGpuResourceSet(device, handle);
        }
    }

    static khaoz_gpu_resource_binding DescribeResource(IGpuBindableResource? resource,
        in GpuResourceLayoutElement element, int index)
    {
        if (resource is null)
            throw new GpuResourceSetException(GpuResourceSetRefusal.ResourceMissing,
                "The descriptor needs a resource.", nameof(resource))
            { ElementName = element.Name, Binding = index };

        var binding = new khaoz_gpu_resource_binding
        {
            size = (uint)sizeof(khaoz_gpu_resource_binding),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        switch (element.Kind)
        {
            case GpuResourceKind.UniformBuffer:
            case GpuResourceKind.StructuredBufferReadOnly:
                if (resource is GpuBufferRange range)
                {
                    var buffer = RequireBinding<CppGpuBuffer>(range.Buffer, element, index);
                    binding.resource = buffer.Handle;
                    binding.offset = range.Offset;
                    binding.range_bytes = range.Size;
                }
                else
                {
                    var buffer = RequireBinding<CppGpuBuffer>(resource, element, index);
                    binding.resource = buffer.Handle;
                    binding.range_bytes = buffer.SizeInBytes;
                }
                break;
            case GpuResourceKind.TextureReadOnly:
                binding.resource = RequireBinding<CppGpuTexture>(resource, element, index).Handle;
                break;
            case GpuResourceKind.Sampler:
                binding.resource = RequireBinding<CppGpuSampler>(resource, element, index).Handle;
                break;
            default:
                throw Unsupported(element.Kind.ToString());
        }
        return binding;
    }

    static T RequireBinding<T>(IGpuBindableResource? resource, in GpuResourceLayoutElement element, int index)
        where T : CppGpuResource
        => resource as T ?? throw GpuResourceSetMismatch.Refusal(resource, element, index, GpuBackendKind.VulkanNative,
            typeof(T), "The supplied resource does not match the layout binding.", nameof(resource));

    static GpuResourceSetException CountMismatch(int declared, int supplied)
        => new(GpuResourceSetRefusal.ResourceCountMismatch, "The resource count must match the layout's binding count.",
            "description") { DeclaredCount = declared, SuppliedCount = supplied };

    static void CheckSetBinding(in khaoz_gpu_refusal refusal, ReadOnlySpan<GpuResourceLayoutElement> elements,
        ReadOnlySpan<khaoz_gpu_resource_binding> bindings)
    {
        var reason = (khaoz_gpu_reason)refusal.reason;
        if (reason == KHAOZ_GPU_REASON_SET_COUNT)
            throw CountMismatch((int)refusal.invalid_value, bindings.Length);
        if (reason is not (KHAOZ_GPU_REASON_SET_BUFFER_WINDOW or KHAOZ_GPU_REASON_SET_BUFFER_USAGE
            or KHAOZ_GPU_REASON_SET_BUFFER_ALIGNMENT or KHAOZ_GPU_REASON_SET_BUFFER_LIMIT or KHAOZ_GPU_REASON_SET_TEXTURE_USAGE))
            return;

        int index = (int)refusal.binding;
        var element = elements[index];
        string message = Message(nameof(CreateResourceSet));
        if (reason == KHAOZ_GPU_REASON_SET_TEXTURE_USAGE)
        {
            var usage = (GpuTextureUsage)refusal.invalid_value;
            throw new GpuResourceSetException((usage & GpuTextureUsage.Staging) != 0
                ? GpuResourceSetRefusal.StagingTextureCannotBind : GpuResourceSetRefusal.TextureUsageMissing, message, "resource")
            {
                ElementName = element.Name, Binding = index, ResourceKind = element.Kind,
                ActualUsage = usage, RequiredUsage = GpuTextureUsage.Sampled | GpuTextureUsage.GenerateMipmaps,
            };
        }

        if (reason == KHAOZ_GPU_REASON_SET_BUFFER_USAGE)
        {
            var usage = (GpuBufferUsage)refusal.invalid_value;
            if (element.Kind == GpuResourceKind.UniformBuffer)
                throw new VulkanResourceSetRingException(VulkanResourceSetRingRefusal.UniformBufferNotRingBacked,
                    message, "resource") { ElementName = element.Name, Binding = index, ActualUsage = usage };
            if ((usage & GpuBufferUsage.UniformBuffer) != 0)
                throw new VulkanResourceSetRingException(VulkanResourceSetRingRefusal.RingBufferUsedAsStorage,
                    message, "resource") { ElementName = element.Name, Binding = index, ResourceKind = element.Kind };
        }

        var binding = bindings[index];
        var bufferReason = reason switch
        {
            KHAOZ_GPU_REASON_SET_BUFFER_WINDOW => GpuResourceSetRefusal.BufferWindowOutsideResource,
            KHAOZ_GPU_REASON_SET_BUFFER_USAGE => GpuResourceSetRefusal.BufferUsageMissing,
            KHAOZ_GPU_REASON_SET_BUFFER_ALIGNMENT => GpuResourceSetRefusal.BufferOffsetMisaligned,
            _ => GpuResourceSetRefusal.BufferWindowExceedsDescriptorLimit,
        };
        throw new GpuResourceSetException(bufferReason, message, "buffer")
        {
            ElementName = element.Name,
            Binding = index,
            ResourceKind = element.Kind,
            RangeOffset = binding.offset,
            RangeBytes = binding.range_bytes,
            BufferBytes = reason != KHAOZ_GPU_REASON_SET_BUFFER_USAGE ? refusal.invalid_value : null,
            ActualBufferUsage = reason == KHAOZ_GPU_REASON_SET_BUFFER_USAGE ? (GpuBufferUsage)refusal.invalid_value : null,
            RequiredBufferUsage = reason == KHAOZ_GPU_REASON_SET_BUFFER_USAGE ? (GpuBufferUsage)refusal.required_usage : null,
            RequiredOffsetAlignment = reason == KHAOZ_GPU_REASON_SET_BUFFER_ALIGNMENT ? refusal.limit : null,
            MaximumRangeBytes = reason == KHAOZ_GPU_REASON_SET_BUFFER_LIMIT ? refusal.limit : null,
        };
    }
}

internal sealed class CppGpuResourceLayout(CppGpuDevice owner, ulong handle, GpuResourceLayoutElement[] elements)
    : CppGpuResource(owner, handle, "resource layout"), IGpuResourceLayout
{
    internal ReadOnlySpan<GpuResourceLayoutElement> Elements => elements;

    internal static CppGpuResourceLayout RequireLayout(IGpuResourceLayout? layout, string context)
        => layout as CppGpuResourceLayout
            ?? throw new GpuResourceOwnershipArgumentException(layout is null ? GpuResourceOwnershipRefusal.MissingResource
                : GpuResourceOwnershipRefusal.ForeignBackend, "The layout belongs to another backend.", nameof(layout))
            {
                ExpectedBackend = GpuBackendKind.VulkanNative,
                ActualType = layout?.GetType(),
                ExpectedType = typeof(CppGpuResourceLayout),
                Context = context,
                ResourceKind = "resource layout",
            };
}

internal sealed class CppGpuResourceSet(CppGpuDevice owner, ulong handle)
    : CppGpuResource(owner, handle, "resource set"), IGpuResourceSet;
