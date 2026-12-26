using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Serial because its classes swap the process's backend provider or shader request observer, open a GPU device, or change its environment and current folder.</summary>
[CollectionDefinition("NativeDeviceLifecycle", DisableParallelization = true)]
public sealed class NativeDeviceLifecycleCollection { }
