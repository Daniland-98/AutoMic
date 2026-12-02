using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace AutoMic
{
    internal sealed class AudioDevice
    {
        internal readonly string Id;
        internal readonly string Name;
        internal readonly bool IsPlaceholder;

        internal AudioDevice(string id, string name, bool isPlaceholder = false)
        {
            Id = id;
            Name = name;
            IsPlaceholder = isPlaceholder;
        }

        public override string ToString() { return Name; }
    }

    internal sealed class AudioDevices : IDisposable
    {
        internal const int Playback = 0;
        internal const int Recording = 1;
        private readonly IDeviceEnumerator enumerator = Create<IDeviceEnumerator>("BCDE0395-E52F-467C-8E3D-C4579291692E");

        internal static T Create<T>(string clsid)
        {
            return (T)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid), true));
        }

        internal static void Check(int result) { Marshal.ThrowExceptionForHR(result); }
        internal static void Release(object instance)
        {
            if (instance != null && Marshal.IsComObject(instance))
                Marshal.ReleaseComObject(instance);
        }

        internal List<AudioDevice> List(int flow)
        {
            IDeviceCollection collection;
            Check(enumerator.EnumAudioEndpoints(flow, 1, out collection));
            try
            {
                var result = new List<AudioDevice>();
                uint count;
                Check(collection.GetCount(out count));
                for (uint index = 0; index < count; index++)
                {
                    IDevice device;
                    Check(collection.Item(index, out device));
                    try
                    {
                        string id;
                        Check(device.GetId(out id));
                        result.Add(new AudioDevice(id, FriendlyName(device, id)));
                    }
                    finally { Release(device); }
                }
                result.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
                return result;
            }
            finally { Release(collection); }
        }

        private static string FriendlyName(IDevice device, string fallback)
        {
            IPropertyStore store;
            if (device.OpenPropertyStore(0, out store) < 0) return fallback;
            try
            {
                var key = new PropertyKey { Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
                PropertyValue value;
                Check(store.GetValue(ref key, out value));
                try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? fallback : fallback; }
                finally { PropVariantClear(ref value); }
            }
            finally { Release(store); }
        }

        internal string DefaultCapture(int role)
        {
            IDevice device;
            int result = enumerator.GetDefaultAudioEndpoint(Recording, role, out device);
            if (result == unchecked((int)0x80070490)) return null;
            Check(result);
            try
            {
                string id;
                Check(device.GetId(out id));
                return id;
            }
            finally { Release(device); }
        }

        internal T Activate<T>(string id)
        {
            IDevice device;
            Check(enumerator.GetDevice(id, out device));
            try
            {
                object service;
                Guid iid = typeof(T).GUID;
                Check(device.Activate(ref iid, 23, IntPtr.Zero, out service));
                return (T)service;
            }
            finally { Release(device); }
        }

        public void Dispose() { Release(enumerator); }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropertyValue value);
    }

    internal sealed class WindowsInput : IDisposable
    {
        private readonly AudioDevices devices;
        private readonly IPolicyConfig policy;
        private readonly string[] original = new string[3];
        private readonly string[] assigned = new string[3];

        internal WindowsInput(AudioDevices devices)
        {
            this.devices = devices;
            for (int role = 0; role < original.Length; role++) original[role] = devices.DefaultCapture(role);
            policy = AudioDevices.Create<IPolicyConfig>("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
        }

        internal void Select(string id)
        {
            for (int role = 0; role < original.Length; role++)
            {
                string current = devices.DefaultCapture(role);
                if (current == id) continue;
                if (assigned[role] != current || assigned[role] == null) original[role] = current;
                AudioDevices.Check(policy.SetDefaultEndpoint(id, role));
                assigned[role] = id;
            }
        }

        public void Dispose()
        {
            try
            {
                var active = new HashSet<string>();
                foreach (AudioDevice device in devices.List(AudioDevices.Recording)) active.Add(device.Id);
                for (int role = 0; role < original.Length; role++)
                {
                    if (assigned[role] == null || original[role] == null || !active.Contains(original[role])) continue;
                    if (devices.DefaultCapture(role) == assigned[role])
                        policy.SetDefaultEndpoint(original[role], role);
                }
            }
            finally { AudioDevices.Release(policy); }
        }
    }

    internal sealed class AudioStream : IDisposable
    {
        internal readonly AutoResetEvent Ready = new AutoResetEvent(false);
        internal readonly AudioFormat Format;
        internal readonly int BufferFrames;
        internal readonly int PeriodFrames;
        internal IAudioClient Client { get; private set; }
        private bool started;

        internal AudioStream(AudioDevices devices, string id)
        {
            IntPtr format = IntPtr.Zero;
            try
            {
                Client = devices.Activate<IAudioClient>(id);
                AudioDevices.Check(Client.GetMixFormat(out format));
                Format = new AudioFormat(format);
                PeriodFrames = Initialize(devices, id, format);
                uint frames;
                AudioDevices.Check(Client.GetBufferSize(out frames));
                BufferFrames = checked((int)frames);
                AudioDevices.Check(Client.SetEventHandle(Ready.SafeWaitHandle.DangerousGetHandle()));
            }
            catch
            {
                Dispose();
                throw;
            }
            finally { Marshal.FreeCoTaskMem(format); }
        }

        private int Initialize(AudioDevices devices, string id, IntPtr format)
        {
            const uint eventCallback = 0x40000;
            var modern = Client as IAudioClient3;
            uint standard, step, minimum, maximum;
            if (modern != null && modern.GetSharedModeEnginePeriod(format, out standard, out step, out minimum, out maximum) >= 0 && step != 0)
            {
                // Prefer roughly 3 ms, then use the driver's normal period if the engine is already in use.
                uint target = (uint)(Format.Rate * 3 / 1000);
                uint rounded = ((target + step - 1) / step) * step;
                uint period = Math.Max(minimum, Math.Min(standard, rounded));
                if (modern.InitializeSharedAudioStream(eventCallback, period, format, IntPtr.Zero) >= 0)
                    return (int)period;
                AudioDevices.Release(Client);
                Client = null;
                Client = devices.Activate<IAudioClient>(id);
            }
            AudioDevices.Check(Client.Initialize(0, eventCallback, 0, 0, format, IntPtr.Zero));
            modern = Client as IAudioClient3;
            IntPtr mix;
            uint runningPeriod;
            if (modern != null && modern.GetCurrentSharedModeEnginePeriod(out mix, out runningPeriod) >= 0)
            {
                Marshal.FreeCoTaskMem(mix);
                if (runningPeriod > 0) return (int)runningPeriod;
            }
            long normal, unused;
            AudioDevices.Check(Client.GetDevicePeriod(out normal, out unused));
            return Math.Max(1, (int)Math.Ceiling(normal * Format.Rate / 10000000.0));
        }

        internal T Service<T>()
        {
            object service;
            Guid iid = typeof(T).GUID;
            AudioDevices.Check(Client.GetService(ref iid, out service));
            return (T)service;
        }

        internal void Start()
        {
            AudioDevices.Check(Client.Start());
            started = true;
        }

        public void Dispose()
        {
            if (started) Client.Stop();
            AudioDevices.Release(Client);
            Client = null;
            Ready.Dispose();
        }
    }

    internal sealed unsafe class AudioFormat
    {
        internal readonly int Rate, Channels, FrameBytes;
        private readonly int sampleBytes;
        private readonly bool floating;

        internal AudioFormat(IntPtr format)
        {
            int tag = (ushort)Marshal.ReadInt16(format, 0);
            Channels = (ushort)Marshal.ReadInt16(format, 2);
            Rate = Marshal.ReadInt32(format, 4);
            FrameBytes = (ushort)Marshal.ReadInt16(format, 12);
            int bits = (ushort)Marshal.ReadInt16(format, 14);
            if (tag == 0xfffe && Marshal.ReadInt16(format, 16) >= 22)
            {
                Guid subtype = (Guid)Marshal.PtrToStructure(IntPtr.Add(format, 24), typeof(Guid));
                if (subtype == new Guid("00000001-0000-0010-8000-00AA00389B71")) tag = 1;
                if (subtype == new Guid("00000003-0000-0010-8000-00AA00389B71")) tag = 3;
            }
            floating = tag == 3;
            sampleBytes = bits / 8;
            if (Channels < 1 || Rate < 1 || FrameBytes < Channels * sampleBytes ||
                !(floating && bits == 32 || tag == 1 && (bits == 16 || bits == 24 || bits == 32)))
                throw new NotSupportedException(string.Format(
                    "WAVEFORMATEX 0x{0:X4} ({1} Hz, {2} ch, {3} bit)", tag, Rate, Channels, bits));
        }

        internal float ReadMono(byte* data)
        {
            float value = 0;
            for (int channel = 0; channel < Channels; channel++, data += sampleBytes)
            {
                if (floating) value += *(float*)data;
                else if (sampleBytes == 2) value += *(short*)data / 32768f;
                else if (sampleBytes == 3) value += (data[0] | data[1] << 8 | (sbyte)data[2] << 16) / 8388608f;
                else value += *(int*)data / 2147483648f;
            }
            return float.IsNaN(value) ? 0 : Math.Max(-1f, Math.Min(1f, value / Channels));
        }

        internal void WriteMono(byte* data, float value)
        {
            for (int channel = 0; channel < Channels; channel++, data += sampleBytes)
            {
                if (floating) *(float*)data = value;
                else if (sampleBytes == 2) *(short*)data = (short)(value * 32767);
                else if (sampleBytes == 3)
                {
                    int sample = (int)(value * 8388607);
                    data[0] = (byte)sample;
                    data[1] = (byte)(sample >> 8);
                    data[2] = (byte)(sample >> 16);
                }
                else *(int*)data = (int)(value * 2147483647.0);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey { internal Guid Format; internal uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropertyValue
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal IntPtr Pointer;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IDeviceCollection collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr args, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropertyValue value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long duration, long periodicity, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    // COM interop requires a flat vtable for derived WASAPI interfaces.
    [ComImport, Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient3
    {
        void Initialize(); void GetBufferSize(); void GetStreamLatency();
        void GetCurrentPadding(); void IsFormatSupported(); void GetMixFormat();
        void GetDevicePeriod(); void Start(); void Stop(); void Reset(); void SetEventHandle(); void GetService();
        void IsOffloadCapable(); void SetClientProperties(); void GetBufferSizeLimits();
        [PreserveSig] int GetSharedModeEnginePeriod(IntPtr format, out uint normal, out uint fundamental, out uint minimum, out uint maximum);
        [PreserveSig] int GetCurrentSharedModeEnginePeriod(out IntPtr format, out uint period);
        [PreserveSig] int InitializeSharedAudioStream(uint flags, uint period, IntPtr format, IntPtr session);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out uint flags, out ulong position, out ulong timestamp);
        [PreserveSig] int ReleaseBuffer(int frames);
        [PreserveSig] int GetNextPacketSize(out int frames);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(int frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(int frames, uint flags);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(); void UnregisterControlChangeNotify(); void GetChannelCount();
        void SetMasterVolumeLevel(); void SetMasterVolumeLevelScalar();
        void GetMasterVolumeLevel(); void GetMasterVolumeLevelScalar();
        void SetChannelVolumeLevel(); void SetChannelVolumeLevelScalar();
        void GetChannelVolumeLevel(); void GetChannelVolumeLevelScalar(); void SetMute();
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    // Windows exposes capture enumeration publicly and uses this internal policy interface for setting defaults.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPolicyConfig
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat();
        void GetProcessingPeriod(); void SetProcessingPeriod(); void GetShareMode(); void SetShareMode();
        void GetPropertyValue(); void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}
