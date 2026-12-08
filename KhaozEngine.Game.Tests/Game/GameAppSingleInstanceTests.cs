using System;
using KhaozEngine.Game;
using Xunit;

namespace KhaozEngine.Tests.Game
{
    // The GameAppOptions knobs that govern the single-instance guard (GameApp.ResolveSingleInstanceKey is the
    // pure fallback decision, headless-testable without standing up a window - mirrors GameAppDiagnosticsTests
    // / GameAppJobSchedulerTests). The guard itself (KhaozEngine.App.SingleInstanceGuard) has its own coverage
    // in KhaozEngine.Tests.App.SingleInstanceGuardTests; this file only covers GameApp's option resolution.
    public sealed class GameAppSingleInstanceTests
    {
        [Fact]
        public void ResolveKey_ExplicitSingleInstanceId_Wins()
        {
            var opts = GameAppOptions.For("t", 640, 480);
            opts.SingleInstanceId = "explicit-key";
            opts.AppUserModelId = "Company.App";

            Assert.Equal("explicit-key", GameApp.ResolveSingleInstanceKey(opts));
        }

        [Fact]
        public void ResolveKey_NoSingleInstanceId_FallsBackToAppUserModelId()
        {
            var opts = GameAppOptions.For("t", 640, 480);
            opts.AppUserModelId = "Company.App";

            Assert.Equal("Company.App", GameApp.ResolveSingleInstanceKey(opts));
        }

        [Fact]
        public void ResolveKey_NeitherSet_ReturnsNull()
        {
            var opts = GameAppOptions.For("t", 640, 480);
            Assert.Null(GameApp.ResolveSingleInstanceKey(opts));
        }

        [Fact]
        public void ResolveKey_EmptySingleInstanceId_FallsBackToAppUserModelId()
        {
            var opts = GameAppOptions.For("t", 640, 480);
            opts.SingleInstanceId = string.Empty;
            opts.AppUserModelId = "Company.App";

            Assert.Equal("Company.App", GameApp.ResolveSingleInstanceKey(opts));
        }

        [Fact]
        public void SingleInstance_DefaultsToFalse()
        {
            // Both GameAppOptions.For and a raw default(GameAppOptions) must keep multi-instance the historic
            // default - opting in is explicit.
            Assert.False(GameAppOptions.For("t", 640, 480).SingleInstance);
            Assert.False(default(GameAppOptions).SingleInstance);
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData(null, true)]
        [InlineData("facade", false)]
        [InlineData("hook", true)]
        public void CloseRetryKeepsTheSingleInstanceLockUntilTheWindowCloses(string? failingStep, bool reportsTeardownError)
        {
            var disposal = new GameAppDisposal();
            using var instanceLock = new HeldLock();
            var pending = new InvalidOperationException();
            var teardownError = new InvalidOperationException();
            var cleanupError = new InvalidOperationException();
            bool hookRan = false;
            bool facadeReleased = false;
            bool surfaceReleased = false;
            bool windowClosed = false;
            bool canClose = false;

            Assert.Same(pending, Record.Exception(Dispose));
            Assert.True(hookRan);
            Assert.True(facadeReleased);
            Assert.True(surfaceReleased);
            Assert.True(instanceLock.Held);
            Assert.False(disposal.IsDisposed);

            canClose = true;
            Assert.Same(failingStep is not null ? cleanupError : reportsTeardownError ? teardownError : null,
                Record.Exception(Dispose));
            Assert.True(windowClosed);
            Assert.False(instanceLock.Held);
            Assert.True(disposal.IsDisposed);
            Dispose();

            void Dispose() => disposal.Dispose(() => { }, () => null, CloseWindow, () => windowClosed, instanceLock,
                RunHook, ReleaseFacade, ReleaseSurface);

            void RunHook()
            {
                if (hookRan) throw new ObjectDisposedException(nameof(RunHook));
                hookRan = true;
                if (failingStep == "hook") throw cleanupError;
            }

            void ReleaseFacade()
            {
                if (facadeReleased) throw new ObjectDisposedException(nameof(ReleaseFacade));
                facadeReleased = true;
                if (failingStep == "facade") throw cleanupError;
            }

            void ReleaseSurface()
            {
                if (surfaceReleased) throw new ObjectDisposedException(nameof(ReleaseSurface));
                surfaceReleased = true;
            }

            void CloseWindow()
            {
                if (windowClosed) throw new ObjectDisposedException(nameof(CloseWindow));
                if (!canClose) throw pending;
                windowClosed = true;
                if (reportsTeardownError) throw teardownError;
            }
        }

        [Fact]
        public void RefusedWindowDisposalReleasesNoGameResources()
        {
            var disposal = new GameAppDisposal();
            using var instanceLock = new HeldLock();
            var refusal = new InvalidOperationException();
            bool canDispose = false;
            bool resourcesReleased = false;
            bool windowClosed = false;

            Assert.Same(refusal, Record.Exception(Dispose));
            Assert.False(resourcesReleased);
            Assert.False(windowClosed);
            Assert.True(instanceLock.Held);

            canDispose = true;
            Dispose();
            Assert.True(resourcesReleased);
            Assert.True(windowClosed);
            Assert.False(instanceLock.Held);

            void Dispose() => disposal.Dispose(Validate, () => null, () => windowClosed = true, () => windowClosed,
                instanceLock, () => resourcesReleased = true);

            void Validate()
            {
                if (!canDispose) throw refusal;
            }
        }

        [Fact]
        [Trait("Issue", "2151")]
        public void OwnerCanDisposeWhileAForeignCallIsBeingValidated()
        {
            var disposal = new GameAppDisposal();
            using var instanceLock = new HeldLock();
            var refusal = new InvalidOperationException();
            bool owner = false;
            bool windowClosed = false;
            bool resourcesReleased = false;

            Assert.Same(refusal, Record.Exception(Dispose));
            Assert.True(windowClosed);
            Assert.True(resourcesReleased);
            Assert.False(instanceLock.Held);

            void Dispose() => disposal.Dispose(Validate, () => null, () => windowClosed = true, () => windowClosed,
                instanceLock, () => resourcesReleased = true);

            void Validate()
            {
                if (owner) return;
                owner = true;
                Dispose();
                throw refusal;
            }
        }

        sealed class HeldLock : IDisposable
        {
            public bool Held { get; private set; } = true;
            public void Dispose() => Held = false;
        }
    }
}
