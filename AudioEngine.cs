using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace AutoMic
{
    internal sealed class AudioEngine : IDisposable
    {
        private readonly Settings settings;
        private readonly Thread worker;
        private readonly ManualResetEvent stopping = new ManualResetEvent(false);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly List<Microphone> microphones = new List<Microphone>();
        private readonly SourceSelection selection = new SourceSelection();
        private VirtualOutput output;
        private Microphone active;
        private string applied;
        internal volatile LocalText Status = Texts.Connecting;
        internal volatile string ActiveName;
        internal volatile string WindowsMutedInput;
        internal volatile bool OutputMuted;
        internal volatile bool ManualMute;
        internal volatile bool MuteStopsOutput;
        internal volatile bool Finished;

        internal AudioEngine(Settings settings, bool muted)
        {
            this.settings = settings;
            ManualMute = muted;
            OutputMuted = muted;
            MuteStopsOutput = settings.MuteStopsOutput;
            worker = new Thread(Run) { IsBackground = true, Name = "AutoMic audio" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        private void Run()
        {
            IntPtr priority = IntPtr.Zero;
            try
            {
                uint taskId;
                priority = AvSetMmThreadCharacteristics("Audio", out taskId);
                using (var devices = new AudioDevices())
                using (var windows = settings.UseVirtualOutput ? null : new WindowsInput(devices))
                    ProcessAudio(devices, windows);
            }
            catch (Exception error) { Status = Texts.AudioStopped.Format(error.Message); }
            finally
            {
                if (output != null) output.Dispose();
                foreach (Microphone microphone in microphones) microphone.Dispose();
                if (priority != IntPtr.Zero) AvRevertMmThreadCharacteristics(priority);
                Finished = true;
            }
        }

        private void ProcessAudio(AudioDevices devices, WindowsInput windows)
        {
            long nextScan = 0;
            long nextDecision = 0;
            long lastRender = 0;
            LocalText deviceStatus = null;
            string preferred = devices.DefaultCapture(0);
            WaitHandle[] handles = null;
            while (!stopping.WaitOne(0))
            {
                long now = clock.ElapsedMilliseconds;
                if (now >= nextScan)
                {
                    if (output != null && now - lastRender > 500)
                    {
                        output.Dispose();
                        output = null;
                    }
                    // Idle endpoint discovery can block the audio thread. Healthy streams already signal their events.
                    if (!settings.UseVirtualOutput || handles == null || microphones.Count != settings.MicrophoneIds.Count ||
                        microphones.Exists(microphone => now - microphone.LastPacket > 500) ||
                        output == null)
                    {
                        deviceStatus = RefreshDevices(devices, now);
                        handles = CreateWaitHandles();
                        if (output != null) lastRender = now;
                    }
                    nextScan = now + 1500;
                }
                if (now >= nextDecision)
                {
                    UpdateSelection(now, preferred, windows, deviceStatus);
                    nextDecision = now + 20;
                }

                int ready = WaitHandle.WaitAny(handles, 20);
                if (ready == 0) break;
                if (ready == WaitHandle.WaitTimeout) continue;
                if (ready <= microphones.Count)
                {
                    if (!ReadMicrophone(ready - 1)) nextScan = 0;
                    if (output == null || !output.Stream.Ready.WaitOne(0)) continue;
                }

                // Input signalled at the same time as the output can be sent in this period.
                for (int index = microphones.Count - 1; index >= 0; index--)
                {
                    if (microphones[index].Stream.Ready.WaitOne(0) && !ReadMicrophone(index)) nextScan = 0;
                }
                lastRender = clock.ElapsedMilliseconds;
                try { output.Write(OutputMuted || ManualMute); }
                catch (COMException)
                {
                    output.Dispose();
                    output = null;
                    nextScan = 0;
                }
            }
            Status = Texts.SwitchingStopped;
        }

        private bool ReadMicrophone(int index)
        {
            Microphone microphone = microphones[index];
            try
            {
                VirtualOutput destination = microphone == active && !OutputMuted && !ManualMute ? output : null;
                microphone.Read(clock.ElapsedMilliseconds, destination);
                return true;
            }
            catch (COMException)
            {
                microphones.RemoveAt(index);
                microphone.Dispose();
                return false;
            }
        }

        private LocalText RefreshDevices(AudioDevices devices, long now)
        {
            LocalText status = null;
            var available = devices.List(AudioDevices.Recording);
            for (int index = microphones.Count - 1; index >= 0; index--)
            {
                Microphone microphone = microphones[index];
                bool stalled = settings.UseVirtualOutput && now - microphone.LastPacket > 500;
                if (!stalled && available.Exists(device => device.Id == microphone.Device.Id)) continue;
                microphones.RemoveAt(index);
                microphone.Dispose();
            }
            foreach (AudioDevice device in available)
            {
                if (!settings.MicrophoneIds.Contains(device.Id) ||
                    microphones.Exists(microphone => microphone.Device.Id == device.Id)) continue;
                if (microphones.Count == Settings.MaxMicrophones) break;
                try { microphones.Add(new Microphone(devices, device)); }
                catch (Exception error)
                {
                    if (!IsDeviceError(error)) throw;
                    status = Texts.OpenInputFailed.Format(device.Name, error.Message);
                }
            }

            if (settings.UseVirtualOutput && output == null)
            {
                try
                {
                    output = new VirtualOutput(devices, settings.OutputId);
                    if (active != null) output.ChangeSource(active.Stream);
                }
                catch (Exception error)
                {
                    if (!IsDeviceError(error)) throw;
                    return Texts.VirtualOutputUnavailable.Format(error.Message);
                }
            }
            return status;
        }

        private WaitHandle[] CreateWaitHandles()
        {
            var handles = new WaitHandle[1 + microphones.Count + (output == null ? 0 : 1)];
            handles[0] = stopping;
            for (int index = 0; index < microphones.Count; index++)
                handles[index + 1] = microphones[index].Stream.Ready;
            if (output != null) handles[handles.Length - 1] = output.Stream.Ready;
            return handles;
        }

        private void UpdateSelection(long now, string preferred, WindowsInput windows, LocalText deviceStatus)
        {
            bool muted = ManualMute;
            bool muteStopsOutput = settings.UseVirtualOutput && MuteStopsOutput;
            string windowsMutedInput = null;
            foreach (Microphone microphone in microphones)
            {
                microphone.UpdateMute();
                if (microphone.Muted && windowsMutedInput == null) windowsMutedInput = microphone.Device.Name;
                muted |= muteStopsOutput && microphone.Muted;
            }
            muted &= settings.UseVirtualOutput;
            Microphone selected = selection.Choose(microphones, active, preferred, now);
            if (output != null && (selected != active || muted != OutputMuted))
                output.ChangeSource(selected == null ? null : selected.Stream);
            active = selected;
            OutputMuted = muted;
            ActiveName = !muted && active != null ? active.Device.Name : null;
            WindowsMutedInput = windowsMutedInput;

            if (windows != null && active != null && applied != active.Device.Id)
            {
                try
                {
                    windows.Select(active.Device.Id);
                    applied = active.Device.Id;
                }
                catch (COMException error)
                {
                    Status = Texts.WindowsInputFailed.Format(error.Message);
                    return;
                }
            }
            if (active == null) applied = null;

            if (deviceStatus != null) Status = deviceStatus;
            else if (muted) Status = Texts.OutputMuted;
            else if (active == null) Status = Texts.WaitingForInput;
            else Status = settings.UseVirtualOutput ? Texts.RoutingToCable : Texts.SwitchingWindowsInput;
        }

        private static bool IsDeviceError(Exception error)
        {
            return error is COMException || error is UnauthorizedAccessException ||
                error is NotSupportedException || error is ArgumentException;
        }

        public void Dispose()
        {
            stopping.Set();
            worker.Join();
            stopping.Dispose();
        }

        [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr AvSetMmThreadCharacteristics(string taskName, out uint taskIndex);

        [DllImport("avrt.dll")]
        private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
    }

    internal sealed class SourceSelection
    {
        private Microphone challenger;
        private long challengerSince;

        internal Microphone Choose(List<Microphone> microphones, Microphone active, string preferred, long now)
        {
            Microphone best = null;
            Microphone fallback = null;
            bool activeAvailable = false;
            foreach (Microphone microphone in microphones)
            {
                if (microphone.Muted || now - microphone.LastPacket > 350) continue;
                if (microphone == active) activeAvailable = true;
                if (fallback == null || microphone.Device.Id == preferred) fallback = microphone;
                if (microphone.Voice.HasVoice && (best == null || microphone.Voice.Score > best.Voice.Score))
                    best = microphone;
            }
            if (!activeAvailable)
            {
                challenger = null;
                return best ?? fallback;
            }
            if (best == null || best == active || active.Voice.HasVoice && best.Voice.Score < active.Voice.Score + 4)
            {
                challenger = null;
                return active;
            }
            if (challenger != best)
            {
                challenger = best;
                challengerSince = now;
                return active;
            }
            if (now - challengerSince < (active.Voice.HasVoice ? 100 : 40)) return active;
            challenger = null;
            return best;
        }
    }

    internal sealed unsafe class Microphone : IDisposable
    {
        internal readonly AudioDevice Device;
        internal readonly AudioStream Stream;
        internal readonly VoiceMeter Voice;
        internal bool Muted { get; private set; }
        internal long LastPacket { get; private set; }
        private IAudioCaptureClient capture;
        private IAudioEndpointVolume volume;

        internal Microphone(AudioDevices devices, AudioDevice device)
        {
            Device = device;
            LastPacket = -1000;
            Stream = new AudioStream(devices, device.Id);
            try
            {
                Voice = new VoiceMeter(Stream.Format.Rate);
                capture = Stream.Service<IAudioCaptureClient>();
                try { volume = devices.Activate<IAudioEndpointVolume>(device.Id); }
                catch (COMException) { }
                UpdateMute();
                Stream.Start();
            }
            catch { Dispose(); throw; }
        }

        internal void UpdateMute()
        {
            bool muted;
            Muted = volume != null && volume.GetMute(out muted) >= 0 && muted;
        }

        internal void Read(long now, VirtualOutput destination)
        {
            int packet;
            AudioDevices.Check(capture.GetNextPacketSize(out packet));
            while (packet > 0)
            {
                IntPtr data;
                int frames;
                uint flags;
                ulong position, timestamp;
                AudioDevices.Check(capture.GetBuffer(out data, out frames, out flags, out position, out timestamp));
                if (frames == 0) break;
                try
                {
                    if (destination != null && (flags & 1) != 0) destination.ResetContinuity();
                    bool silence = (flags & 2) != 0 || data == IntPtr.Zero || Muted;
                    byte* current = (byte*)data;
                    for (int frame = 0; frame < frames; frame++)
                    {
                        float sample = silence ? 0 : Stream.Format.ReadMono(current);
                        current += Stream.Format.FrameBytes;
                        Voice.Add(sample);
                        if (destination != null) destination.Add(sample);
                    }
                    LastPacket = now;
                }
                finally { AudioDevices.Check(capture.ReleaseBuffer(frames)); }
                AudioDevices.Check(capture.GetNextPacketSize(out packet));
            }
        }

        public void Dispose()
        {
            AudioDevices.Release(volume);
            AudioDevices.Release(capture);
            Stream.Dispose();
        }
    }

    internal sealed class VoiceMeter
    {
        private readonly int window;
        private readonly float highPass;
        private readonly float lowPass;
        private readonly float[] recentMinima = new float[3];
        private int frames, voicedFrames;
        private int noiseFrames, noiseBlocks;
        private float blockMinimum = float.MaxValue;
        private float dc, speech, energy, noise = 0.001f, smooth = 0.001f;
        internal bool HasVoice { get { return voicedFrames >= 2; } }
        internal double Score { get; private set; }

        internal VoiceMeter(int rate)
        {
            window = Math.Max(1, rate / 100);
            highPass = 1f - (float)Math.Exp(-2 * Math.PI * 110 / rate);
            lowPass = 1f - (float)Math.Exp(-2 * Math.PI * 3200 / rate);
        }

        internal void Add(float sample)
        {
            dc += highPass * (sample - dc);
            speech += lowPass * (sample - dc - speech);
            energy += speech * speech;
            if (++frames < window) return;

            float rms = (float)Math.Sqrt(energy / frames);
            frames = 0;
            energy = 0;
            smooth += (rms > smooth ? 0.6f : 0.3f) * (rms - smooth);
            UpdateBackground(rms);
            const float floor = 0.00015f;
            float background = Math.Max(floor, noise);
            Score = 20 * Math.Log10(Math.Max(floor, smooth) / background);
            bool voiced = smooth > 0.0007f && Score >= 8;
            voicedFrames = voiced ? Math.Min(4, voicedFrames + 1) : Math.Max(0, voicedFrames - 1);
        }

        private void UpdateBackground(float rms)
        {
            if (rms < Math.Max(0.00015f, noise) * 2.2f)
                noise += (rms < noise ? 0.025f : 0.006f) * (rms - noise);

            blockMinimum = Math.Min(blockMinimum, rms);
            if (++noiseFrames < 30) return;
            noiseFrames = 0;
            recentMinima[noiseBlocks % recentMinima.Length] = blockMinimum;
            noiseBlocks++;
            blockMinimum = float.MaxValue;
            if (noiseBlocks < recentMinima.Length) return;
            float sustainedFloor = Math.Min(recentMinima[0], Math.Min(recentMinima[1], recentMinima[2]));
            noise += 0.45f * (sustainedFloor - noise);
        }
    }

    internal sealed unsafe class VirtualOutput : IDisposable
    {
        internal readonly AudioStream Stream;
        private readonly IAudioRenderClient render;
        private readonly SampleQueue samples = new SampleQueue();
        private readonly int paddingTarget, fadeLength;
        private int inputRate, reserveFrames, fadeRemaining;
        private bool primed, droppedFrames;
        private double clockCorrection;
        private float lastSample, fadeStart;

        internal VirtualOutput(AudioDevices devices, string id)
        {
            Stream = new AudioStream(devices, id);
            try
            {
                render = Stream.Service<IAudioRenderClient>();
                int safetyFrames = Math.Min(Stream.PeriodFrames, Math.Max(1, Stream.Format.Rate * 3 / 1000));
                paddingTarget = Math.Min(Stream.BufferFrames, Stream.PeriodFrames + safetyFrames);
                fadeLength = Math.Max(1, Stream.Format.Rate * 2 / 1000);
                IntPtr ignored;
                AudioDevices.Check(render.GetBuffer(paddingTarget, out ignored));
                AudioDevices.Check(render.ReleaseBuffer(paddingTarget, 2));
                Stream.Start();
            }
            catch { Dispose(); throw; }
        }

        internal void ChangeSource(AudioStream source)
        {
            inputRate = source == null ? 0 : source.Format.Rate;
            reserveFrames = source == null ? 0 : source.PeriodFrames;
            samples.Resize(Math.Max(2, Math.Max(inputRate / 20, reserveFrames * 3)));
            ResetContinuity();
        }

        internal void ResetContinuity()
        {
            samples.Clear();
            primed = false;
            droppedFrames = false;
            clockCorrection = 0;
        }

        internal void Add(float sample)
        {
            if (samples.Add(sample)) droppedFrames = true;
        }

        internal void Write(bool muted)
        {
            uint padding;
            AudioDevices.Check(Stream.Client.GetCurrentPadding(out padding));
            int frames = paddingTarget - (int)padding;
            if (frames <= 0) return;
            IntPtr raw;
            AudioDevices.Check(render.GetBuffer(frames, out raw));
            try
            {
                if (muted) { lastSample = 0; return; }
                byte* data = (byte*)raw;
                double nominal = (double)inputRate / Stream.Format.Rate;
                if (!primed && inputRate > 0)
                {
                    // Capture and render wake independently. Keep a capture packet in reserve.
                    int needed = Math.Max(2, (int)Math.Ceiling(frames * nominal));
                    primed = samples.Count >= needed + reserveFrames;
                    if (primed) StartFade();
                }
                if (droppedFrames)
                {
                    StartFade();
                    droppedFrames = false;
                }
                double ratio = SampleRatio(nominal, frames);
                for (int frame = 0; frame < frames; frame++)
                {
                    float sample;
                    if (primed && samples.Read(ratio, out sample))
                    {
                        if (fadeRemaining > 0)
                        {
                            float weight = (float)fadeRemaining-- / fadeLength;
                            sample += (fadeStart - sample) * weight;
                        }
                    }
                    else
                    {
                        primed = false;
                        sample = lastSample * 0.94f;
                    }
                    Stream.Format.WriteMono(data, sample);
                    data += Stream.Format.FrameBytes;
                    lastSample = sample;
                }
            }
            finally { AudioDevices.Check(render.ReleaseBuffer(frames, muted ? 2u : 0u)); }
        }

        private void StartFade()
        {
            fadeStart = lastSample;
            fadeRemaining = fadeLength;
        }

        private double SampleRatio(double nominal, int frames)
        {
            if (inputRate == 0) return 1;
            double extra = samples.Count - (frames * nominal + reserveFrames);
            double target = Math.Max(-0.005, Math.Min(0.005, extra / inputRate));
            clockCorrection += 0.04 * (target - clockCorrection);
            return nominal * (1 + clockCorrection);
        }

        public void Dispose()
        {
            AudioDevices.Release(render);
            Stream.Dispose();
        }
    }

    internal sealed class SampleQueue
    {
        private float[] buffer = new float[2];
        private int head;
        private double phase;
        internal int Count { get; private set; }

        internal void Resize(int capacity)
        {
            if (buffer.Length != capacity) buffer = new float[capacity];
        }

        internal void Clear()
        {
            Count = 0;
            head = 0;
            phase = 0;
        }

        internal bool Add(float sample)
        {
            bool full = Count == buffer.Length;
            if (full) Discard(1);
            buffer[(head + Count++) % buffer.Length] = sample;
            return full;
        }

        internal bool Read(double ratio, out float value)
        {
            value = 0;
            double advance = phase + ratio;
            int whole = (int)advance;
            if (Count < 2 || whole > Count) return false;
            int next = (head + 1) % buffer.Length;
            value = buffer[head] + (buffer[next] - buffer[head]) * (float)phase;
            phase = advance - whole;
            Discard(whole);
            return true;
        }

        private void Discard(int length)
        {
            head = (head + length) % buffer.Length;
            Count -= length;
        }
    }
}
