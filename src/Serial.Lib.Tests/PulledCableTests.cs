using System.Runtime.InteropServices;
using Shouldly;
using Xunit;

namespace SharpAstro.Serial.Tests;

/// <summary>
/// The managed backend on a Linux pseudo-terminal, whose far end the test holds. Closing that end hangs the port up, as
/// pulling its cable does to a USB adapter. No fake shows what <c>System.IO.Ports</c> says then.
/// </summary>
public sealed class PulledCableTests
{
    [Fact(Timeout = 10_000)]
    public async Task DiscardingTheInputSaysThatTheDeviceIsGone()
    {
        using var device = new PseudoTerminal();
        await using var port = await SerialPorts.OpenAsync(device.PortName, new SerialSettings(9600), TestContext.Current.CancellationToken);
        port.DiscardInput(new byte[16]).ShouldBe(0);

        device.Pull();

        Should.Throw<SerialPortRemovedException>(() => port.DiscardInput(new byte[16]));
    }

    [Fact(Timeout = 10_000)]
    public async Task AReadSaysThatTheDeviceIsGone()
    {
        var ct = TestContext.Current.CancellationToken;
        using var device = new PseudoTerminal();
        await using var port = await SerialPorts.OpenAsync(device.PortName, new SerialSettings(9600), ct);

        device.Pull();

        await Should.ThrowAsync<SerialPortRemovedException>(async () => await port.ReadExactlyAsync(new byte[1], Timeout.InfiniteTimeSpan, ct));
    }

    /// <summary>The first request to see the hang-up stops System.IO.Ports serving any later one; the second write shows it.</summary>
    [Fact(Timeout = 10_000)]
    public async Task EveryWriteAfterThePullSaysThatTheDeviceIsGone()
    {
        var ct = TestContext.Current.CancellationToken;
        using var device = new PseudoTerminal();
        await using var port = await SerialPorts.OpenAsync(device.PortName, new SerialSettings(9600), ct);

        device.Pull();

        await Should.ThrowAsync<SerialPortRemovedException>(async () => await port.WriteAsync(":00#"u8.ToArray(), ct));
        await Should.ThrowAsync<SerialPortRemovedException>(async () => await port.WriteAsync(":00#"u8.ToArray(), ct));
        port.HasAbandonedIo.ShouldBeFalse();
    }

    [Fact(Timeout = 10_000)]
    public async Task AWaitingReadSaysThatTheDeviceIsGoneWhileAWriteWaitsBesideIt()
    {
        var ct = TestContext.Current.CancellationToken;
        using var device = new PseudoTerminal();
        await using var port = await SerialPorts.OpenAsync(device.PortName, new SerialSettings(9600), ct);
        var read = port.ReadExactlyAsync(new byte[1], Timeout.InfiniteTimeSpan, ct).AsTask();
        // More than the terminal holds, with nobody reading the far end: the write waits.
        var write = port.WriteAsync(new byte[1 << 20], ct).AsTask();
        await Task.Delay(500, ct);

        device.Pull();

        await Should.ThrowAsync<SerialPortRemovedException>(() => read);
        // How the stranded write ends is not what this test is about.
        await Should.ThrowAsync<SerialException>(() => write);
    }

    [Fact(Timeout = 10_000)]
    public async Task ADiscardWithNoRoomSaysThatTheDeviceIsGone()
    {
        using var device = new PseudoTerminal();
        await using var port = await SerialPorts.OpenAsync(device.PortName, new SerialSettings(9600), TestContext.Current.CancellationToken);

        device.Pull();

        Should.Throw<SerialPortRemovedException>(() => port.DiscardInput(Span<byte>.Empty));
    }

    [Fact(Timeout = 10_000)]
    public async Task OpeningItAgainSaysThatThereIsNoSuchPort()
    {
        using var device = new PseudoTerminal();
        device.Pull();

        await Should.ThrowAsync<SerialPortNotFoundException>(async () =>
            await SerialPorts.OpenAsync(device.PortName, new SerialSettings(9600), TestContext.Current.CancellationToken));
    }

    private sealed class PseudoTerminal : IDisposable
    {
        private const int O_RDWR = 0x2;
        private const int O_NOCTTY = 0x100; // Linux's number for it.

        private int _farEnd = -1;

        public PseudoTerminal()
        {
            Assert.SkipUnless(OperatingSystem.IsLinux(), "a pseudo-terminal, opened with Linux's numbers");
            _farEnd = posix_openpt(O_RDWR | O_NOCTTY);
            var name = new byte[64];
            if (_farEnd < 0 || grantpt(_farEnd) != 0 || unlockpt(_farEnd) != 0 || ptsname_r(_farEnd, name, (nuint)name.Length) != 0)
            {
                throw new InvalidOperationException($"No pseudo-terminal: error {Marshal.GetLastPInvokeError()}.");
            }
            PortName = System.Text.Encoding.ASCII.GetString(name, 0, Array.IndexOf(name, (byte)0));
        }

        public string PortName { get; }

        public void Pull()
        {
            if (_farEnd >= 0)
            {
                _ = close(_farEnd);
                _farEnd = -1;
            }
        }

        public void Dispose() => Pull();

        [DllImport("libc", SetLastError = true)]
        private static extern int posix_openpt(int flags);

        [DllImport("libc", SetLastError = true)]
        private static extern int grantpt(int fd);

        [DllImport("libc", SetLastError = true)]
        private static extern int unlockpt(int fd);

        [DllImport("libc", SetLastError = true)]
        private static extern int ptsname_r(int fd, byte[] buffer, nuint length);

        [DllImport("libc", SetLastError = true)]
        private static extern int close(int fd);
    }
}
