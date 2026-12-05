using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Gpu.Internal;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalResource;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalFactory
{
    public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d)
    {
        const string command = nameof(CreateResourceLayout);
        ulong owner = device.RequireHandle();
        var elements = d.Elements is { } source ? (GpuResourceLayoutElement[])source.Clone() : [];
        var native = new khaoz_gpu_resource_layout_element[elements.Length];
        for (int i = 0; i < native.Length; i++)
        {
            var element = elements[i];
            MetalResourceLayout.Validate(element, i);
            native[i] = new()
            {
                size = (uint)sizeof(khaoz_gpu_resource_layout_element),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                kind = (uint)element.Kind,
                stages = (uint)element.Stages,
                dynamic_offset = element.Dynamic ? 1u : 0u,
            };
        }
        fixed (khaoz_gpu_resource_layout_element* entries = native)
        {
            var desc = new khaoz_gpu_resource_layout_desc
            {
                size = (uint)sizeof(khaoz_gpu_resource_layout_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                elements = entries,
                element_count = (uint)native.Length,
            };
            khaoz_gpu_refusal refusal;
            ulong result;
            Check(khaoz_gpu_resource_layout_create(owner, &desc, &result, &refusal), in refusal, command, nameof(d));
            return new CppMetalLayout(device, result, new(elements));
        }
    }

    public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d)
    {
        const string command = nameof(CreateResourceSet);
        ulong owner = device.RequireHandle();
        var layout = RequireResource<CppMetalLayout>(d.Layout, "layout", "resource layout", command);
        ulong layoutHandle = layout.RequireOwner(device, command, "layout");
        GpuResourceLayoutElement[] elements = layout.Description.Elements;
        var resources = d.Resources ?? [];
        if (elements.Length != resources.Length)
            throw new GpuResourceSetException(GpuResourceSetRefusal.ResourceCountMismatch,
                "The resource count must match the Metal layout.", "description")
            { DeclaredCount = elements.Length, SuppliedCount = resources.Length };
        var bindings = new khaoz_gpu_resource_binding[resources.Length];
        for (int i = 0; i < bindings.Length; i++)
            bindings[i] = DescribeBinding(resources[i], elements[i], i);

        fixed (khaoz_gpu_resource_binding* entries = bindings)
        {
            var desc = new khaoz_gpu_resource_set_desc
            {
                size = (uint)sizeof(khaoz_gpu_resource_set_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                layout = layoutHandle,
                bindings = entries,
                binding_count = (uint)bindings.Length,
            };
            khaoz_gpu_refusal refusal;
            ulong result;
            int status = khaoz_gpu_resource_set_create(owner, &desc, &result, &refusal);
            if ((khaoz_gpu_reason)refusal.reason == khaoz_gpu_reason.KHAOZ_GPU_REASON_SET_BUFFER_USAGE)
            {
                int binding = (int)refusal.binding;
                throw new GpuResourceSetException(GpuResourceSetRefusal.BufferUsageMissing,
                    NativeGpuApi.Message(command), "buffer")
                {
                    ElementName = elements[binding].Name,
                    Binding = binding,
                    ResourceKind = elements[binding].Kind,
                    ActualBufferUsage = (GpuBufferUsage)refusal.invalid_value,
                    RequiredBufferUsage = (GpuBufferUsage)refusal.required_usage,
                };
            }
            Check(status, in refusal, command, "resource", "resource set");
            return new CppMetalSet(device, result);
        }
    }

    khaoz_gpu_resource_binding DescribeBinding(IGpuBindableResource? resource,
        in GpuResourceLayoutElement element, int binding)
    {
        const string command = nameof(CreateResourceSet);
        if (resource is null)
            throw new GpuResourceSetException(GpuResourceSetRefusal.ResourceMissing,
                "The Metal layout element needs a resource.", nameof(resource))
            { Binding = binding, ElementName = element.Name, ResourceKind = element.Kind };

        var result = new khaoz_gpu_resource_binding
        {
            size = (uint)sizeof(khaoz_gpu_resource_binding),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        switch (element.Kind)
        {
            case GpuResourceKind.TextureReadWrite:
                throw device.Unsupported(MetalCandidateOperationRefusal.ComputeNotImplemented, command);
            case GpuResourceKind.TextureReadOnly:
                var texture = Binding<CppMetalTexture>(resource, element, binding);
                result.resource = texture.RequireOwner(device, command, nameof(resource));
                if ((texture.Usage & GpuTextureUsage.Staging) != 0)
                    throw new GpuResourceSetException(GpuResourceSetRefusal.StagingTextureCannotBind,
                        "A Metal staging texture cannot be bound for sampling.", nameof(resource))
                    { ElementName = element.Name, ResourceKind = element.Kind, Binding = binding, ActualUsage = texture.Usage };
                MetalResourceSet.RequireTextureUsage(element.Kind, texture.Usage, command, element.Name, binding);
                break;
            case GpuResourceKind.Sampler:
                result.resource = Binding<CppMetalSampler>(resource, element, binding)
                    .RequireOwner(device, command, nameof(resource));
                break;
            default:
                var buffer = Binding<CppMetalBuffer>(resource is GpuBufferRange window ? window.Buffer : resource,
                    element, binding);
                result.resource = buffer.RequireOwner(device, command, nameof(resource));
                result.offset = resource is GpuBufferRange range ? range.Offset : 0;
                result.range_bytes = resource is GpuBufferRange slice ? slice.Size : buffer.SizeInBytes;
                MetalResourceSet.RequireWindowInBuffer(result.offset, result.range_bytes, buffer.SizeInBytes,
                    command, element.Name, binding);
                break;
        }
        return result;
    }

    static T Binding<T>(IGpuBindableResource? resource, in GpuResourceLayoutElement element, int index)
        where T : CppMetalResource
        => resource as T ?? throw GpuResourceSetMismatch.Refusal(resource, element, index, GpuBackendKind.MetalNative,
            typeof(T), "The resource does not match its Metal binding.", nameof(resource));
}

internal sealed class CppMetalLayout(CppMetalDevice owner, ulong handle, GpuResourceLayoutDescription description)
    : CppMetalResource(owner, handle, "resource layout"), IGpuResourceLayout
{
    internal GpuResourceLayoutDescription Description { get; } = description;
}

internal sealed class CppMetalSet(CppMetalDevice owner, ulong handle)
    : CppMetalResource(owner, handle, "resource set"), IGpuResourceSet;
