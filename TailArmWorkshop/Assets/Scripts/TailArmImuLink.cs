using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TailArmWorkshop
{
    /// <summary>USB serial link to the WaistIMU Nano. COM I/O runs on a dedicated thread.</summary>
    public sealed class TailArmImuLink : IDisposable
    {
        private const int FreshMs = 250;
        private const int NineAxisSamplesToResume = 3;
        private const int PaperIntervalMs = 100;
        private const float MaxHapticAngle = 90f;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly bool TraceHaptics = Array.IndexOf(Environment.GetCommandLineArgs(), "-hapticsTrace") >= 0;
        private static readonly byte[] StopCommand = { (byte)'x' };
        private static readonly byte[] StartCommand = { (byte)'p' };
        private static readonly byte[] ZeroCommand = { (byte)'z' };

        private enum Drive { Off, Requested, Starting, On, Recovering, StopPending, Stopping }

        // Shared fields are accessed under gate. A new session cannot inherit an old arm request.
        private sealed class Session
        {
            public string Name = "";
            public string Message = "未接続";
            public string HapticInterruption;
            public bool Online, Paper, BootReady, ZeroQueued, AllowOutput, HasSample;
            public float Yaw, Forward, Right;
            public float? TailAngle;
            public int Axes;
            public int NineAxisRecoverySamples;
            public uint SourceMs;
            public long SampleMs = -1, TickMs = -1, ZeroSentMs = -1, OpenMs, SentMs, NextFrameMs;
            public Drive State;
        }

        private readonly object gate = new object();
        private Session current = new Session();
        private Thread worker;
        private bool disposed;

        public bool IsConnected { get { lock (gate) return current.Online; } }
        public bool HasFreshYaw { get { lock (gate) return Fresh(current, Clock.ElapsedMilliseconds); } }
        public float YawDegrees { get { lock (gate) return current.Yaw; } }
        public float ForwardTiltDegrees { get { lock (gate) return current.Forward; } }
        public float RightTiltDegrees { get { lock (gate) return current.Right; } }
        public bool IsHapticsActive { get { lock (gate) return current.State == Drive.On; } }
        public bool IsHapticsRequested { get { lock (gate) return Driving(current.State); } }
        public string HapticInterruption { get { lock (gate) return current.HapticInterruption; } }
        public string Status
        {
            get
            {
                lock (gate)
                {
                    if (current.Online && current.State == Drive.Off && current.HasSample &&
                        !Fresh(current, Clock.ElapsedMilliseconds)) return "姿勢データが途絶えました。USB接続を確認してください。";
                    return current.Message;
                }
            }
        }
        public string PortName { get { lock (gate) return current.Name; } }

        public void Connect(string portName)
        {
            var name = (portName ?? "").Trim().ToUpperInvariant();
            int number;
            bool valid = name.StartsWith("COM", StringComparison.Ordinal) &&
                         int.TryParse(name.Substring(3), NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
                         number > 0 && name == "COM" + number.ToString(CultureInfo.InvariantCulture);
            lock (gate)
            {
                if (disposed) return;
                if (!valid || Environment.OSVersion.Platform != PlatformID.Win32NT)
                {
                    current = new Session { Message = valid ? "NanoのUSB接続はWindowsで使えます。" : "COM3のようにポート名を入力してください。" };
                    Monitor.PulseAll(gate);
                    return;
                }
                if (current.Online && current.Name == name) return;
                current = new Session { Name = name, Message = name + " を開いています…" };
                if (worker == null)
                {
                    worker = new Thread(Run) { IsBackground = true, Name = "TailArm Nano serial" };
                    worker.Start();
                }
                Monitor.PulseAll(gate);
            }
        }

        public void Disconnect()
        {
            lock (gate)
            {
                if (disposed) return;
                current = new Session();
                Monitor.PulseAll(gate);
            }
        }

        public void Calibrate()
        {
            lock (gate)
            {
                if (!current.Online || current.ZeroQueued || current.ZeroSentMs >= 0) return;
                StopDrive(current, "姿勢を固定してください。正面を0°として記録します。");
                current.HapticInterruption = null;
                current.HasSample = false;
                current.ZeroQueued = true;
                Monitor.PulseAll(gate);
            }
        }

        public void SetHaptics(bool enabled, string interruption = null)
        {
            lock (gate)
            {
                var s = current;
                if (!enabled)
                {
                    if (Driving(s.State)) StopDrive(s, interruption ?? "触覚出力を停止しました。", interruption != null);
                }
                else if (s.State == Drive.Off)
                {
                    if (!s.Online || !s.Paper) s.Message = "触覚出力には対応するNanoスケッチが必要です。";
                    else if (!CanDrive(s, Clock.ElapsedMilliseconds))
                        s.Message = "ゲームを表示し、正面を設定して、最新の9軸計測を確認してください。";
                    else
                    {
                        s.HapticInterruption = null;
                        s.State = Drive.Requested;
                        s.Message = "Nanoの開始確認を待っています。";
                    }
                }
                Monitor.PulseAll(gate);
            }
        }

        /// <summary>Call every Unity frame. Use false on focus loss, pause or leaving play.</summary>
        public void Tick(bool allowServoOutput, float? tailAngleDegrees = null)
        {
            lock (gate)
            {
                var s = current;
                long now = Clock.ElapsedMilliseconds;
                s.AllowOutput = allowServoOutput && (!tailAngleDegrees.HasValue || Finite(tailAngleDegrees.Value));
                if (Driving(s.State))
                {
                    if (!s.AllowOutput) StopDrive(s, "ゲームの操作が中断されました。", true);
                    else if (s.TickMs < 0 || now - s.TickMs >= FreshMs)
                        StopDrive(s, "ゲームの更新が途切れました。", true);
                }
                s.TickMs = now;
                s.TailAngle = tailAngleDegrees;
                if (s.State == Drive.StopPending) Monitor.PulseAll(gate);
            }
        }

        public void Dispose()
        {
            Thread closing;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                current = new Session();
                closing = worker;
                Monitor.PulseAll(gate);
            }
            // Give the owner of the handle a bounded opportunity to send x on editor shutdown.
            if (closing != null && closing != Thread.CurrentThread) closing.Join(350);
        }

        private static bool Finite(float n) { return !float.IsNaN(n) && !float.IsInfinity(n); }
        private static bool Driving(Drive state) =>
            state == Drive.Requested || state == Drive.Starting || state == Drive.On || state == Drive.Recovering;
        private static bool Fresh(Session s, long now)
        {
            return s.Online && s.HasSample && !s.ZeroQueued && s.ZeroSentMs < 0 && now - s.SampleMs < FreshMs;
        }

        private static bool CanDrive(Session s, long now) => DriveBlock(s, now) == null;

        private static string DriveBlock(Session s, long now)
        {
            if (!s.AllowOutput) return "ゲームの操作が中断されました。";
            if (s.TickMs < 0 || now - s.TickMs >= FreshMs) return "ゲームの更新が途切れました。";
            if (!Fresh(s, now)) return "Nanoの姿勢データが途切れました。";
            bool allowsSixAxis = s.State == Drive.On || s.State == Drive.Recovering;
            if (s.Axes != 9 && (!allowsSixAxis || s.Axes != 6))
                return "触覚の開始には9軸姿勢が必要です。";
            if (Math.Abs(s.Yaw) >= 150 || Math.Abs(s.Forward) >= 70) return "腰の姿勢が触覚の範囲を外れました。";
            return null;
        }

        private static void RecordInterruption(Session s, string reason)
        {
            if (!Driving(s.State)) return;
            s.HapticInterruption = reason;
            UnityEngine.Debug.Log($"[Haptics] {reason} (axes={s.Axes}, yaw={s.Yaw:F1}, forward={s.Forward:F1})");
        }

        private static void StopDrive(Session s, string reason, bool interrupted = false)
        {
            if (interrupted) RecordInterruption(s, reason);
            if (s.State == Drive.Requested || s.State == Drive.Recovering) s.State = Drive.Off;
            else if (s.State == Drive.Starting || s.State == Drive.On) s.State = Drive.StopPending;
            s.Message = reason;
        }

        private void Run()
        {
            Session previous = null;
            for (;;)
            {
                Session s;
                lock (gate)
                {
                    while (!disposed && (current == previous || current.Name.Length == 0)) Monitor.Wait(gate);
                    if (disposed) return;
                    s = previous = current;
                }
                try { RunSession(s); }
                catch (Exception e)
                {
                    lock (gate)
                    {
                        var os = e as Win32Exception;
                        RecordInterruption(s, "USBの通信が途切れました。");
                        s.Message = os != null && os.NativeErrorCode == 5
                            ? s.Name + " を開けません。姿勢モニターやArduino IDEのシリアル接続を閉じて再接続してください。"
                            : s.Name + " の通信が終了しました。再接続してください。 " + e.Message;
                    }
                }
                finally
                {
                    lock (gate) { s.Online = false; s.HasSample = false; s.State = Drive.Off; }
                }
            }
        }

        private void RunSession(Session s)
        {
            using (var port = NativePort.Open(s.Name))
            {
                var buffer = new byte[1024];
                var line = new StringBuilder(100);
                bool overflow = false;
                try
                {
                    lock (gate)
                    {
                        if (s != current || disposed) return;
                        s.Online = true;
                        s.OpenMs = Clock.ElapsedMilliseconds;
                        s.Message = "Nanoの起動を待っています。";
                    }
                    if (TraceHaptics)
                        WriteTrace("[HapticTx] host_ms,nano_ms,axes,imu_yaw_deg,tail_deg,applied_tail_deg,load_pp,left_percent,right_percent");
                    for (;;)
                    {
                        int count = port.Read(buffer);
                        byte[] command;
                        string trace;
                        lock (gate)
                        {
                            if (s != current || disposed) break;
                            long now = Clock.ElapsedMilliseconds;
                            for (int i = 0; i < count; i++)
                            {
                                byte b = buffer[i];
                                if (b == 10)
                                {
                                    if (!overflow && line.Length > 0) Receive(s, line.ToString(), now);
                                    line.Length = 0;
                                    overflow = false;
                                }
                                else if (b != 13)
                                {
                                    if (b < 32 || b > 126 || line.Length >= 160) overflow = true;
                                    else if (!overflow) line.Append((char)b);
                                }
                            }
                            command = NextCommand(s, now, out trace);
                            if (command == StartCommand)
                            {
                                // Keep arming and the UI's stop or disconnect request ordered.
                                port.Write(command);
                                command = null;
                            }
                        }
                        if (command != null) port.Write(command);
                        if (trace != null) WriteTrace(trace);
                        lock (gate)
                        {
                            if (s != current || disposed) break;
                            if (count < buffer.Length) Monitor.Wait(gate, 8);
                        }
                    }
                }
                finally
                {
                    bool stop;
                    lock (gate) stop = s.Paper || s.State != Drive.Off;
                    if (stop)
                        try { port.Write(StopCommand); } catch (IOException) { } catch (Win32Exception) { }
                }
            }
        }

        private static byte[] NextCommand(Session s, long now, out string trace)
        {
            trace = null;
            if (Driving(s.State))
            {
                var reason = DriveBlock(s, now);
                if (reason != null) StopDrive(s, reason, true);
            }
            if (s.State == Drive.Starting && now - s.SentMs >= 650) StopDrive(s, "Nanoから開始確認が届きませんでした。", true);
            if (s.State == Drive.StopPending)
            {
                s.State = Drive.Stopping;
                s.SentMs = now;
                return StopCommand;
            }
            if (s.State == Drive.Stopping && now - s.SentMs >= 1200)
                throw new IOException("停止確認が届きません。");
            if (s.ZeroQueued && (s.BootReady || now - s.OpenMs >= 2200))
            {
                s.ZeroQueued = false;
                s.ZeroSentMs = now;
                return ZeroCommand;
            }
            if (s.ZeroSentMs >= 0 && now - s.ZeroSentMs > 6500)
            {
                s.ZeroSentMs = -1;
                s.Message = "正面設定の応答がありません。静止してもう一度設定してください。";
            }
            if (!s.BootReady && !s.HasSample && s.ZeroSentMs < 0 && now - s.OpenMs >= 2200)
            {
                s.BootReady = true;
                s.Message = "Nanoの起動通知を確認できません。正面を設定して受信を確認してください。";
            }
            if (s.State == Drive.Requested)
            {
                s.State = Drive.Starting;
                s.SentMs = now;
                return StartCommand;
            }
            if (s.State != Drive.On || now < s.NextFrameMs) return null;
            s.NextFrameMs = now + PaperIntervalMs;
            // Paper Fig. 3, condition 1, combined with zero torque: the center is 25% on each side.
            float tail = s.TailAngle ?? s.Yaw;
            double angle = Math.Max(-MaxHapticAngle, Math.Min(MaxHapticAngle, tail));
            int left = (int)Math.Floor(25.0 * (1.0 + angle / 90.0) + 0.5);
            int right = (int)Math.Floor(25.0 * (1.0 - angle / 90.0) + 0.5);
            // Keep the load_pp column at zero for compatibility with the trace checker.
            if (TraceHaptics)
                trace = FormattableString.Invariant($"[HapticTx] {now},{s.SourceMs},{s.Axes},{s.Yaw:R},{tail:R},{angle:R},0,{left},{right}");
            return new[] { (byte)'t', (byte)(128 + left), (byte)(128 + right) };
        }

        private static void WriteTrace(string message) =>
            UnityEngine.Debug.LogFormat(UnityEngine.LogType.Log, UnityEngine.LogOption.NoStacktrace, null, "{0}", message);

        private static void Receive(Session s, string line, long now)
        {
            if (!line.StartsWith("#", StringComparison.Ordinal))
            {
                if (line == "ms,forward_deg,right_deg,left_turn_deg,axes") s.ZeroSentMs = -1;
                else ReceiveSample(s, line, now);
                return;
            }
            if (TraceHaptics && line.Length == 3 && line.StartsWith("#S", StringComparison.Ordinal))
                WriteTrace(FormattableString.Invariant($"[HapticState] {now},{line}"));
            else if (TraceHaptics && line.StartsWith("#P", StringComparison.Ordinal) &&
                     ushort.TryParse(line.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out ushort leftPulse))
                WriteTrace(FormattableString.Invariant($"[HapticD9] {now},{leftPulse}"));
            if (line.StartsWith("#BOOT", StringComparison.Ordinal) || line.StartsWith("# WHO_AM_I=", StringComparison.Ordinal))
            {
                RecordInterruption(s, "Nanoが再起動しました。");
                s.HasSample = s.Paper = s.BootReady = false;
                s.ZeroSentMs = -1;
                s.State = Drive.Off;
                s.OpenMs = now;
                s.Message = "Nanoが起動しました。正面を向いて静止してください。";
            }
            else if (line == "#SP") s.Paper = true;
            else if (line == "#M0" || line == "#M1" || line == "#M-" || line.StartsWith("# AK8963 ready", StringComparison.Ordinal) || line.StartsWith("# No ", StringComparison.Ordinal))
            {
                s.BootReady = true;
                s.Message = "Nanoに接続しました。正面を向いて静止し、0°を設定してください。";
            }
            else if (line == "#Z" || line.StartsWith("# Stand upright", StringComparison.Ordinal))
            {
                s.HasSample = false;
                s.ZeroSentMs = now;
                StopDrive(s, "正面を記録しています。約2秒、静止してください。");
            }
            else if (line == "#OK") { s.ZeroSentMs = -1; s.Message = "正面を記録しました。姿勢データを待っています。"; }
            else if (line == "#ZM" || line.StartsWith("# Motion detected", StringComparison.Ordinal) ||
                     line == "#EG" || line == "#ER" || line.StartsWith("# IMU data gap", StringComparison.Ordinal) ||
                     line.StartsWith("# IMU read error", StringComparison.Ordinal))
            {
                s.HasSample = false;
                s.ZeroSentMs = -1;
                if (line == "#EG" || line.StartsWith("# IMU data gap", StringComparison.Ordinal))
                    UnityEngine.Debug.Log("[Haptics] Nano reported an IMU data gap (#EG).");
                StopDrive(s, "姿勢の基準を確認できません。配線を確認し、静止して0°を設定してください。", true);
            }
            else if (line == "#S1")
            {
                var reason = DriveBlock(s, now);
                if (s.State == Drive.Starting && reason == null)
                {
                    s.State = Drive.On;
                    s.NextFrameMs = now;
                    s.Message = "触覚出力中";
                }
                else if (s.State == Drive.Starting) StopDrive(s, reason, true);
                else if (s.State != Drive.On)
                {
                    s.State = Drive.StopPending;
                    s.Message = "要求していない出力を停止します。";
                }
            }
            else if (line == "#SN" && s.State == Drive.On && s.Paper && DriveBlock(s, now) == null)
            {
                s.State = Drive.Recovering;
                // Some Nano versions report the stop before sending their first 6-axis sample.
                s.NineAxisRecoverySamples = s.Axes == 6 ? 0 : -1;
                s.Message = "9軸の復帰を待っています。復帰すると触覚を再開します。";
            }
            else if (line == "#S0" || line == "#SN" || line == "#SR" || line == "#SC")
            {
                if (line != "#S0" || Driving(s.State))
                {
                    s.Message = line == "#SC" ? "サーボの端点設定を確認してください。" :
                                line == "#SN" ? "Nanoが姿勢の異常を検出しました。" :
                                line == "#SR" ? "連動範囲を外れました。正面に戻ってください。" : "Nanoが触覚出力を停止しました。";
                    RecordInterruption(s, s.Message);
                }
                s.State = Drive.Off;
            }
            else if (line.StartsWith("#EINIT", StringComparison.Ordinal) || line.StartsWith("# MPU init failed", StringComparison.Ordinal))
            {
                s.BootReady = true;
                s.HasSample = false;
                StopDrive(s, "IMUを初期化できません。配線を確認してください。", true);
            }
        }

        private static void ReceiveSample(Session s, string line, long now)
        {
            if (s.ZeroQueued || s.ZeroSentMs >= 0) return;
            string[] f = line.Split(',');
            uint ms;
            float forward, right, leftYaw;
            var ci = CultureInfo.InvariantCulture;
            if (f.Length != 5 || (f[4] != "6" && f[4] != "9") ||
                !uint.TryParse(f[0], NumberStyles.None, ci, out ms) ||
                !ReadAngle(f[1], out forward) || !ReadAngle(f[2], out right) || !ReadAngle(f[3], out leftYaw)) return;
            if (s.HasSample)
            {
                uint elapsed = unchecked(ms - s.SourceMs);
                if (elapsed == 0 || elapsed > int.MaxValue) return;
                if (Driving(s.State) && (elapsed >= FreshMs || now - s.SampleMs >= FreshMs))
                    StopDrive(s, "Nanoの姿勢データが途切れました。", true);
            }
            int axes = f[4] == "9" ? 9 : 6;
            bool axesChanged = !s.HasSample || axes != s.Axes;
            s.HasSample = s.BootReady = true;
            s.SampleMs = now;
            s.SourceMs = ms;
            s.Forward = forward;
            s.Right = right;
            s.Yaw = -leftYaw;
            s.Axes = axes;
            if (axesChanged && s.State != Drive.Recovering)
            {
                if (axes == 9) s.Message = s.State == Drive.On ? "触覚出力中" : "9軸姿勢を受信中";
                else s.Message = s.State == Drive.On ? "6軸姿勢で触覚を継続中。旋回角にずれが出ることがあります。" : "6軸姿勢を受信中。旋回角は徐々にずれます。";
            }
            if (!Driving(s.State)) return;
            var reason = DriveBlock(s, now);
            if (reason != null)
            {
                StopDrive(s, reason, true);
                return;
            }
            if (s.State != Drive.Recovering) return;
            if (axes == 6) s.NineAxisRecoverySamples = 0;
            else if (s.NineAxisRecoverySamples < 0)
                StopDrive(s, "Nanoが姿勢の異常を検出しました。", true);
            else if (++s.NineAxisRecoverySamples >= NineAxisSamplesToResume)
            {
                s.State = Drive.Requested;
                s.Message = "9軸が復帰しました。Nanoの触覚再開を待っています。";
            }
        }

        private static bool ReadAngle(string text, out float value)
        {
            return float.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                       CultureInfo.InvariantCulture, out value) && Finite(value) && Math.Abs(value) <= 180f;
        }

        private sealed class NativePort : IDisposable
        {
            private readonly SafeFileHandle handle;
            private NativePort(SafeFileHandle handle) { this.handle = handle; }

            public static NativePort Open(string name)
            {
                var h = CreateFileW(@"\\.\" + name, 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) { int err = Marshal.GetLastWin32Error(); h.Dispose(); throw new Win32Exception(err); }
                try
                {
                    Dcb dcb = new Dcb { Length = (uint)Marshal.SizeOf(typeof(Dcb)) };
                    Check(GetCommState(h, ref dcb));
                    dcb.Baud = 115200;
                    dcb.Flags = 1; // binary, no flow control, DTR initially low
                    dcb.DataBits = 8;
                    dcb.Parity = dcb.StopBits = 0;
                    Check(SetCommState(h, ref dcb));
                    var timeouts = new CommTimeouts { ReadInterval = uint.MaxValue, WriteConstant = 100 };
                    Check(SetCommTimeouts(h, ref timeouts));
                    Check(PurgeComm(h, 0x000C));
                    Thread.Sleep(35);
                    Check(EscapeCommFunction(h, 5)); // SETDTR resets the classic Nano via its USB bridge.
                    return new NativePort(h);
                }
                catch { h.Dispose(); throw; }
            }

            public int Read(byte[] buffer)
            {
                uint count;
                Check(ReadFile(handle, buffer, (uint)buffer.Length, out count, IntPtr.Zero));
                return (int)count;
            }

            public void Write(byte[] buffer)
            {
                uint count;
                Check(WriteFile(handle, buffer, (uint)buffer.Length, out count, IntPtr.Zero));
                if (count != buffer.Length) throw new IOException("USB送信が途中で終了しました。");
            }

            public void Dispose() { handle.Dispose(); }
            private static void Check(bool ok) { if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error()); }

            [StructLayout(LayoutKind.Sequential)]
            private struct Dcb
            {
                public uint Length, Baud, Flags;
                public ushort Reserved, XonLimit, XoffLimit;
                public byte DataBits, Parity, StopBits, Xon, Xoff, Error, Eof, Event;
                public ushort Reserved1;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct CommTimeouts { public uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant; }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
            private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool GetCommState(SafeFileHandle h, ref Dcb state);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool SetCommState(SafeFileHandle h, ref Dcb state);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool SetCommTimeouts(SafeFileHandle h, ref CommTimeouts timeouts);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool PurgeComm(SafeFileHandle h, uint flags);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool EscapeCommFunction(SafeFileHandle h, uint function);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool ReadFile(SafeFileHandle h, [Out] byte[] data, uint size, out uint count, IntPtr overlapped);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool WriteFile(SafeFileHandle h, byte[] data, uint size, out uint count, IntPtr overlapped);
        }
    }
}
