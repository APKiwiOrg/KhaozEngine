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
        [InlineData(false)]
        [InlineData(true)]
        public void CloseRetryKeepsTheSingleInstanceLockUntilTheWindowCloses(bool reportsTeardownError)
        {
            var disposal = new GameAppDisposal();
            using var instanceLock = new HeldLock();
            var pending = new InvalidOperationException();
            var teardownError = new InvalidOperationException();
            bool resourcesReleased = false;
            bool windowClosed = false;
            bool canClose = false;

            Assert.Same(pending, Record.Exception(Dispose));
            Assert.True(resourcesReleased);
            Assert.True(instanceLock.Held);
            Assert.False(disposal.IsDisposed);

            canClose = true;
            Assert.Same(reportsTeardownError ? teardownError : null, Record.Exception(Dispose));
            Assert.True(windowClosed);
            Assert.False(instanceLock.Held);
            Assert.True(disposal.IsDisposed);
            Dispose();

            void Dispose() => disposal.Dispose(ReleaseResources, CloseWindow, () => windowClosed, instanceLock);

            void ReleaseResources()
            {
                if (resourcesReleased) throw new ObjectDisposedException(nameof(ReleaseResources));
                resourcesReleased = true;
            }

            void CloseWindow()
            {
                if (windowClosed) throw new ObjectDisposedException(nameof(CloseWindow));
                if (!canClose) throw pending;
                windowClosed = true;
                if (reportsTeardownError) throw teardownError;
            }
        }

        sealed class HeldLock : IDisposable
        {
            public bool Held { get; private set; } = true;
            public void Dispose() => Held = false;
        }
    }
}
