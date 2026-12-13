using System.Runtime.InteropServices;
using OmtCaptureStudio.Interop;
using OmtCaptureStudio.Models;

namespace OmtCaptureStudio.Services;

/// <summary>
/// Reads a WASAPI endpoint's <b>native mix format</b> channel count and produces one
/// <see cref="AsioInputChannel"/> per input channel, so the stereo-pair picker can offer
/// <c>Ch 1</c>/<c>Ch 3</c>/… for devices exposing more than two channels
/// (TASK-AUDIO-STEREO-PAIR).
///
/// <para><b>Metadata only.</b> This never calls <c>IAudioClient::Initialize</c> or <c>Start</c>, so it opens
/// nothing exclusively, allocates no stream, and cannot disturb a running capture. It is safe to call from
/// a dropdown-open retry path.</para>
///
/// <para><b>Why the interop is duplicated here.</b> <see cref="WasapiHostAudioSource"/> already owns proven
/// vtable bindings for exactly these calls. Per the project's source rule ("do not refactor the big working
/// COM file to share primitives"), this second, small consumer <em>deliberately</em> repeats the few slots it
/// needs rather than widening that file's private surface. The slot indices below are copied from bindings
/// that are already exercised by the shipping capture path — they are not re-derived from memory:
/// <c>GetDevice</c> vtbl[5], <c>Activate</c> vtbl[3], <c>IAudioClient::GetMixFormat</c> vtbl[8],
/// <c>IUnknown::Release</c> vtbl[2]. AOT-safe: no <c>[ComImport]</c>, no reflection.</para>
///
/// <para><b>Never throws.</b> Any failure returns an empty list plus a human-readable reason, so a hostile or
/// vanished endpoint degrades the picker to hidden instead of faulting the shell.</para>
/// </summary>
public static unsafe class WasapiInputChannelProbe
{
    private const uint ClsctxAll = 0x17;                 // CLSCTX_ALL
    private const int CoinitApartmentThreaded = 0x2;     // COINIT_APARTMENTTHREADED

    /// <summary>RPC_E_CHANGED_MODE: COM is already initialised on a DIFFERENT apartment.</summary>
    private const int RpcEChangedMode = unchecked((int)0x80010106);
    private const ushort WaveFormatTagExtensible = 0xFFFE;

    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatExtensible
    {
        public WaveFormatEx Format;
        public ushort SamplesUnion;
        public uint ChannelMask;
        public Guid SubFormat;
    }

    /// <summary>
    /// Probes <paramref name="deviceId"/> for its native channel count.
    /// Returns one <see cref="AsioInputChannel"/> per channel (index 0-based, display <c>Ch 1</c>…), or an
    /// empty list with <paramref name="reason"/> set when the endpoint cannot be read.
    /// </summary>
    public static IReadOnlyList<AsioInputChannel> Probe(string? deviceId, HostAudioCaptureMode mode, out string? reason)
    {
        reason = null;
        var channels = new List<AsioInputChannel>();

        if (string.IsNullOrWhiteSpace(deviceId))
        {
            reason = "no endpoint id on this option";
            return channels;
        }

        IntPtr pEnumerator = IntPtr.Zero;
        IntPtr pDevice = IntPtr.Zero;
        IntPtr pAudioClient = IntPtr.Zero;
        WaveFormatEx* pFormat = null;
        bool comInitialized = false;

        try
        {
            int hr = NativeMethods.CoInitializeEx(IntPtr.Zero, CoinitApartmentThreaded);

            // Apartment discipline. This probe is invoked from AsioInputPairSelector.BeginProbe inside
            // Task.Run - i.e. on an MTA thread-pool thread - while the UI thread is STA. Asking for
            // APARTMENTTHREADED there fails with RPC_E_CHANGED_MODE (0x80010106) because COM is ALREADY
            // initialised on a different apartment for that thread. That is not an error for us: MMDevice
            // activation works fine on an MTA thread, so we proceed with the existing apartment.
            //
            // Reference-count discipline is the part that matters: S_OK (0) and S_FALSE (1, "already
            // initialised on THIS thread") both mean we now hold a count and MUST CoUninitialize;
            // RPC_E_CHANGED_MODE means we took NO count and must NOT CoUninitialize.
            if (hr < 0 && hr != RpcEChangedMode)
            {
                reason = $"CoInitializeEx failed 0x{hr:X8}";
                return channels;
            }
            comInitialized = hr >= 0;

            Guid clsid = ClsidMMDeviceEnumerator;
            Guid iidEnumerator = IidIMMDeviceEnumerator;
            hr = NativeMethods.CoCreateInstance(&clsid, IntPtr.Zero, ClsctxAll, &iidEnumerator, &pEnumerator);
            if (hr < 0 || pEnumerator == IntPtr.Zero)
            {
                reason = $"MMDeviceEnumerator create failed 0x{hr:X8}";
                return channels;
            }

            hr = GetDeviceById(pEnumerator, deviceId, &pDevice);
            if (hr < 0 || pDevice == IntPtr.Zero)
            {
                reason = $"GetDevice failed 0x{hr:X8} (endpoint may be unplugged or disabled)";
                return channels;
            }

            Guid iidAudioClient = IidIAudioClient;
            hr = ActivateDevice(pDevice, &iidAudioClient, ClsctxAll, IntPtr.Zero, &pAudioClient);
            if (hr < 0 || pAudioClient == IntPtr.Zero)
            {
                reason = $"Activate(IAudioClient) failed 0x{hr:X8}";
                return channels;
            }

            // Metadata read only - no Initialize, no Start.
            hr = AudioClientGetMixFormat(pAudioClient, &pFormat);
            if (hr < 0 || pFormat == null)
            {
                reason = $"GetMixFormat failed 0x{hr:X8}";
                return channels;
            }

            int channelCount = pFormat->Channels;
            uint channelMask = 0;
            if (pFormat->FormatTag == WaveFormatTagExtensible && pFormat->Size >= 22)
            {
                channelMask = ((WaveFormatExtensible*)pFormat)->ChannelMask;
            }

            if (channelCount <= 0 || channelCount > 64)
            {
                // A nonsense count means the bindings are wrong, not that the device is odd. Say so rather
                // than presenting a fabricated pair list.
                reason = $"implausible channel count {channelCount} for mode {mode}";
                return channels;
            }

            for (int i = 0; i < channelCount; i++)
            {
                channels.Add(new AsioInputChannel(i, LabelFor(i, channelMask, channelCount)));
            }
        }
        catch (Exception ex)
        {
            reason = $"probe threw {ex.GetType().Name}: {ex.Message}";
            channels.Clear();
        }
        finally
        {
            // The mix format is CoTaskMemAlloc'd, not a COM object - free it with CoTaskMemFree.
            if (pFormat != null) NativeMethods.CoTaskMemFree((IntPtr)pFormat);
            if (pAudioClient != IntPtr.Zero) ReleaseCom(pAudioClient);
            if (pDevice != IntPtr.Zero) ReleaseCom(pDevice);
            if (pEnumerator != IntPtr.Zero) ReleaseCom(pEnumerator);
            if (comInitialized) NativeMethods.CoUninitialize();
        }

        return channels;
    }

    /// <summary>Speaker label from the channel mask when the layout is known, else <c>Ch N</c>.</summary>
    private static string LabelFor(int index, uint channelMask, int channelCount)
    {
        // Standard SPEAKER_* bit order. Only used to make the picker readable; the pair logic is by index.
        string[] standard = { "L", "R", "C", "LFE", "BL", "BR", "FLC", "FRC", "BC", "SL", "SR", "TFL", "TFC", "TFR", "TBL", "TBC", "TBR" };
        if (channelMask != 0 && index < standard.Length && (channelMask & (1u << index)) != 0)
        {
            return standard[index];
        }
        return $"Ch {index + 1}";
    }

    private static void ReleaseCom(IntPtr ptr)
    {
        void** vtbl = *(void***)ptr;
        var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2];
        release(ptr);
    }

    private static int GetDeviceById(IntPtr pEnumerator, string deviceId, IntPtr* ppDevice)
    {
        void** vtbl = *(void***)pEnumerator;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr*, int>)vtbl[5];
        fixed (char* pId = deviceId)
        {
            return fn(pEnumerator, pId, ppDevice);
        }
    }

    private static int ActivateDevice(IntPtr pDevice, Guid* iid, uint clsCtx, IntPtr pActivationParams, IntPtr* ppInterface)
    {
        void** vtbl = *(void***)pDevice;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)vtbl[3];
        return fn(pDevice, iid, clsCtx, pActivationParams, ppInterface);
    }

    private static int AudioClientGetMixFormat(IntPtr pAudioClient, WaveFormatEx** ppDeviceFormat)
    {
        void** vtbl = *(void***)pAudioClient;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, WaveFormatEx**, int>)vtbl[8];
        return fn(pAudioClient, ppDeviceFormat);
    }
}
