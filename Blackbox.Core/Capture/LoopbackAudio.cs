using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace Blackbox.Core;

/// <summary>What the speakers are playing (WASAPI loopback), streamed as 32-bit float samples.</summary>
public sealed class LoopbackAudio : IDisposable
{
    private readonly IAudioClient _client;
    private readonly IAudioCaptureClient _capture;
    private readonly int _block;
    private volatile bool _stop;

    public int Rate { get; }
    public int Channels { get; }

    private LoopbackAudio(IAudioClient client, IAudioCaptureClient capture, int rate, int channels, int block) =>
        (_client, _capture, Rate, Channels, _block) = (client, capture, rate, channels, block);

    public static LoopbackAudio? TryOpen() => Open(microphone: false);

    /// <summary>The default microphone, for people who turn it on for their clips.</summary>
    public static LoopbackAudio? TryOpenMicrophone() => Open(microphone: true);

    private static LoopbackAudio? Open(bool microphone)
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
            if (enumerator.GetDefaultAudioEndpoint(microphone ? 1 : 0, 0, out var device) != 0) return null;
            var iid = typeof(IAudioClient).GUID;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out var o) != 0) return null;
            var client = (IAudioClient)o;
            if (client.GetMixFormat(out var format) != 0) return null;
            try
            {
                // WAVEFORMATEX: tag, channels, rate, bytes/sec, block align, bits
                var channels = (int)Marshal.ReadInt16(format, 2);
                var rate = Marshal.ReadInt32(format, 4);
                var block = (int)Marshal.ReadInt16(format, 12);
                if (Marshal.ReadInt16(format, 14) != 32) return null; // the Windows mixer is 32-bit float
                const int loopback = 0x00020000;
                if (client.Initialize(0, microphone ? 0 : loopback, 5_000_000, 0, format, IntPtr.Zero) != 0) return null;
                var service = typeof(IAudioCaptureClient).GUID;
                if (client.GetService(ref service, out var c) != 0) return null;
                return new LoopbackAudio(client, (IAudioCaptureClient)c, rate, channels, block);
            }
            finally { Marshal.FreeCoTaskMem(format); }
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            Log.Warn((microphone ? "The microphone" : "Game audio") + " cannot be captured: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Writes audio at real-time pace. Windows sends nothing while the PC is silent, so the gaps are
    /// filled with silence or the video would wait for sound that never comes.
    /// </summary>
    public Task Feed(NamedPipeServerStream pipe) => Task.Factory.StartNew(() =>
    {
        try
        {
            using (pipe)
            {
                var connect = pipe.WaitForConnectionAsync();
                if (!connect.Wait(10000)) return;
                _client.Start();
                var clock = Stopwatch.StartNew();
                long written = 0;
                var silence = new byte[Rate * _block / 10];
                while (!_stop)
                {
                    while (_capture.GetNextPacketSize(out var frames) == 0 && frames > 0)
                    {
                        if (_capture.GetBuffer(out var data, out var count, out var flags, out _, out _) != 0) break;
                        var bytes = new byte[count * _block];
                        if ((flags & 2) == 0) Marshal.Copy(data, bytes, 0, bytes.Length); // flag 2: silent
                        _capture.ReleaseBuffer(count);
                        pipe.Write(bytes);
                        written += count;
                    }
                    var behind = (long)(clock.Elapsed.TotalSeconds * Rate) - written;
                    if (behind > Rate / 20)
                    {
                        var fill = (int)Math.Min(behind - Rate / 40, Rate / 10);
                        pipe.Write(silence, 0, fill * _block);
                        written += fill;
                    }
                    Thread.Sleep(8);
                }
                _client.Stop();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or COMException or AggregateException) { }
    }, TaskCreationOptions.LongRunning);

    public void Dispose() => _stop = true;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int flags, long duration, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long position, out long qpc);
        [PreserveSig] int ReleaseBuffer(int frames);
        [PreserveSig] int GetNextPacketSize(out int frames);
    }
}
