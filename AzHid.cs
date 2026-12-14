using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public class AzHid : IDisposable
{
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr e, IntPtr h, int flags);
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid g; public int flags; public IntPtr r; }
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr di, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA d);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int req, IntPtr dev);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", SetLastError = true)] static extern SafeFileHandle CreateFileW([MarshalAs(UnmanagedType.LPWStr)] string n, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIoEx(SafeFileHandle h, IntPtr o);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort n1, n2, n3, n4, n5, n6, n7, n8, n9, n10;
    }
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ref HIDP_CAPS c);

    public static List<string> Paths(string match)
    {
        var list = new List<string>();
        Guid g; HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT|DEVICEINTERFACE
        try
        {
            for (int i = 0; ; i++)
            {
                var d = new SP_DEVICE_INTERFACE_DATA(); d.cbSize = Marshal.SizeOf(d);
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                int req; SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                IntPtr buf = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetailW(set, ref d, buf, req, out req, IntPtr.Zero))
                    {
                        string p = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                        if (p.ToLowerInvariant().Contains(match.ToLowerInvariant())) list.Add(p);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    SafeFileHandle h; FileStream fs;
    public int InLen, OutLen; public ushort UsagePage, Usage; public string Path;
    public int TimeoutMs = 400;

    public AzHid(string path)
    {
        Path = path;
        h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero); // RW, share RW, OPEN_EXISTING, OVERLAPPED
        if (h.IsInvalid) throw new IOException("open failed err=" + Marshal.GetLastWin32Error() + " " + path);
        IntPtr pp;
        if (HidD_GetPreparsedData(h, out pp))
        {
            var c = new HIDP_CAPS(); HidP_GetCaps(pp, ref c); HidD_FreePreparsedData(pp);
            InLen = c.InputReportByteLength; OutLen = c.OutputReportByteLength; UsagePage = c.UsagePage; Usage = c.Usage;
        }
        fs = new FileStream(h, FileAccess.ReadWrite, 1, true);
    }

    public byte[] ReadOne(int timeoutMs)
    {
        if (InLen <= 0) return null;
        byte[] b = new byte[InLen];
        IAsyncResult ar = fs.BeginRead(b, 0, InLen, null, null);
        if (ar.AsyncWaitHandle.WaitOne(timeoutMs)) { int n = fs.EndRead(ar); return n > 0 ? b : null; }
        CancelIoEx(h, IntPtr.Zero);
        try { fs.EndRead(ar); } catch { }
        return null;
    }

    public void Drain() { for (int i = 0; i < 16; i++) if (ReadOne(5) == null) break; }

    public int WriteTimeoutMs = 1000;
    public void WriteRaw(byte[] pkt)
    {
        byte[] b = new byte[OutLen];
        Array.Copy(pkt, b, Math.Min(pkt.Length, OutLen));
        IAsyncResult ar = fs.BeginWrite(b, 0, OutLen, null, null);
        if (!ar.AsyncWaitHandle.WaitOne(WriteTimeoutMs))
        {
            CancelIoEx(h, IntPtr.Zero);
            try { fs.EndWrite(ar); } catch { }
            throw new IOException("write timed out");
        }
        fs.EndWrite(ar);
    }

    public byte[] Xfer(byte[] pkt)
    {
        Drain();
        WriteRaw(pkt);
        return ReadOne(TimeoutMs);
    }

    // no drain: for streaming frames where every packet is acked in order
    public byte[] XferFast(byte[] pkt)
    {
        WriteRaw(pkt);
        return ReadOne(TimeoutMs);
    }

    public static byte[] Hex(string s)
    {
        var parts = s.Trim().Split(new char[] { ' ', ',', '-' }, StringSplitOptions.RemoveEmptyEntries);
        var b = new byte[parts.Length];
        for (int i = 0; i < parts.Length; i++) b[i] = Convert.ToByte(parts[i], 16);
        return b;
    }

    public static string ToHex(byte[] b, int n)
    {
        if (b == null) return "(no reply)";
        var sb = new StringBuilder();
        for (int i = 0; i < Math.Min(n, b.Length); i++) sb.Append(b[i].ToString("X2")).Append(' ');
        return sb.ToString().TrimEnd();
    }

    public void Dispose() { try { fs.Dispose(); } catch { } try { h.Dispose(); } catch { } }
}
