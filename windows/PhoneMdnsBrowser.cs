using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class PhoneMdnsBrowser
{
    private const int DnsRequestPending = 9506;
    private const int DnsFreeRecordList = 1;
    private const ushort TypeA = 1;
    private const ushort TypePtr = 12;
    private const ushort TypeSrv = 33;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DnsServiceBrowseRequest
    {
        public uint Version;
        public uint InterfaceIndex;
        public string QueryName;
        public IntPtr BrowseCallback;
        public IntPtr QueryContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsServiceCancel
    {
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DnsQueryResult
    {
        public uint Version;
        public int QueryStatus;
        public ulong QueryOptions;
        public IntPtr QueryRecords;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DnsRecordHeader
    {
        public IntPtr Next;
        public string Name;
        public ushort Type;
        public ushort DataLength;
        public uint Flags;
        public uint Ttl;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DnsSrvData
    {
        public string NameTarget;
        public ushort Priority;
        public ushort Weight;
        public ushort Port;
        public ushort Pad;
    }

    private delegate void BrowseCallbackV2(IntPtr queryContext, IntPtr queryResults);

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode)]
    private static extern int DnsServiceBrowse(ref DnsServiceBrowseRequest request, ref DnsServiceCancel cancel);

    [DllImport("dnsapi.dll")]
    private static extern int DnsServiceBrowseCancel(ref DnsServiceCancel cancel);

    [DllImport("dnsapi.dll")]
    private static extern void DnsRecordListFree(IntPtr recordList, int freeType);

    public static string[] FindAdbEndpoints(uint interfaceIndex, string serial, int waitMs = 1600)
    {
        if (interfaceIndex == 0 || string.IsNullOrWhiteSpace(serial))
            return Array.Empty<string>();

        string prefix = "adb-" + serial + "-";
        var sync = new object();
        var instances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var srvs = new Dictionary<string, (string Host, int Port)>(StringComparer.OrdinalIgnoreCase);
        var hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var matched = new List<string>();
        var matchedSet = new HashSet<string>(StringComparer.Ordinal);
        using var done = new ManualResetEventSlim(false);
        int headerSize = Marshal.SizeOf<DnsRecordHeader>();
        bool cancelled = false;

        void TryResolveLocked()
        {
            foreach (string instance in instances)
            {
                if (!srvs.TryGetValue(instance, out var srv)) continue;
                if (srv.Port < 1 || srv.Port > 65535 || string.IsNullOrEmpty(srv.Host)) continue;
                if (!hosts.TryGetValue(srv.Host, out string ip)) continue;
                string endpoint = ip + ":" + srv.Port;
                if (matchedSet.Add(endpoint))
                    matched.Add(endpoint);
            }
            if (matched.Count > 0)
                done.Set();
        }

        BrowseCallbackV2 callback = (_, resultPtr) =>
        {
            if (resultPtr == IntPtr.Zero) return;
            DnsQueryResult result;
            try { result = Marshal.PtrToStructure<DnsQueryResult>(resultPtr); }
            catch { return; }

            IntPtr recordPtr = result.QueryRecords;
            try
            {
                if (recordPtr == IntPtr.Zero) return;
                lock (sync)
                {
                    if (cancelled) return;
                    while (recordPtr != IntPtr.Zero)
                    {
                        var header = Marshal.PtrToStructure<DnsRecordHeader>(recordPtr);
                        IntPtr dataPtr = IntPtr.Add(recordPtr, headerSize);
                        if (header.Type == TypePtr && header.Ttl > 0)
                        {
                            IntPtr namePtr = Marshal.ReadIntPtr(dataPtr);
                            string ptrName = Marshal.PtrToStringUni(namePtr);
                            if (!string.IsNullOrEmpty(ptrName) && IsMatchingInstance(ptrName, prefix))
                                instances.Add(TrimTrailingDot(ptrName));
                        }
                        else if (header.Type == TypeSrv && header.Ttl > 0 && !string.IsNullOrEmpty(header.Name))
                        {
                            string srvName = TrimTrailingDot(header.Name);
                            if (IsMatchingInstance(srvName, prefix))
                            {
                                var srv = Marshal.PtrToStructure<DnsSrvData>(dataPtr);
                                if (!string.IsNullOrEmpty(srv.NameTarget) && srv.Port > 0)
                                {
                                    instances.Add(srvName);
                                    srvs[srvName] = (TrimTrailingDot(srv.NameTarget), srv.Port);
                                }
                            }
                        }
                        else if (header.Type == TypeA && header.Ttl > 0 && !string.IsNullOrEmpty(header.Name))
                        {
                            uint rawIp = (uint)Marshal.ReadInt32(dataPtr);
                            byte[] bytes = BitConverter.GetBytes(rawIp);
                            string ip = $"{bytes[0]}.{bytes[1]}.{bytes[2]}.{bytes[3]}";
                            hosts[TrimTrailingDot(header.Name)] = ip;
                        }
                        recordPtr = header.Next;
                    }
                    TryResolveLocked();
                }
            }
            finally
            {
                if (result.QueryRecords != IntPtr.Zero)
                    DnsRecordListFree(result.QueryRecords, DnsFreeRecordList);
            }
        };

        var request = new DnsServiceBrowseRequest
        {
            Version = 2,
            InterfaceIndex = interfaceIndex,
            QueryName = "_adb-tls-connect._tcp.local",
            BrowseCallback = Marshal.GetFunctionPointerForDelegate(callback),
            QueryContext = IntPtr.Zero
        };
        var cancel = new DnsServiceCancel();
        int status = DnsServiceBrowse(ref request, ref cancel);
        if (status == DnsRequestPending || status == 0)
        {
            try
            {
                done.Wait(Math.Max(200, waitMs));
            }
            finally
            {
                lock (sync) { cancelled = true; }
                DnsServiceBrowseCancel(ref cancel);
            }
        }
        GC.KeepAlive(callback);
        lock (sync)
        {
            return matched.ToArray();
        }
    }

    // RFC 6762 PTR query for _adb-tls-connect._tcp.local with QU (unicast response, 0x8001) bit set.
    private static readonly byte[] AdbPtrQueryQu =
    {
        0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        16, (byte)'_', (byte)'a', (byte)'d', (byte)'b', (byte)'-', (byte)'t', (byte)'l', (byte)'s',
        (byte)'-', (byte)'c', (byte)'o', (byte)'n', (byte)'n', (byte)'e', (byte)'c', (byte)'t',
        4, (byte)'_', (byte)'t', (byte)'c', (byte)'p',
        5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l',
        0x00, 0x00, 0x0C, 0x80, 0x01
    };

    public static string[] FindAdbEndpointsUnicast(string localIp, string[] targetIps, string serial, int waitMs = 900)
    {
        if (string.IsNullOrWhiteSpace(localIp) || targetIps == null || targetIps.Length == 0 || string.IsNullOrWhiteSpace(serial))
            return Array.Empty<string>();
        if (!IPAddress.TryParse(localIp, out IPAddress bindIp) || bindIp.AddressFamily != AddressFamily.InterNetwork)
            return Array.Empty<string>();

        string prefix = "adb-" + serial + "-";
        var matched = new List<string>();
        var matchedSet = new HashSet<string>(StringComparer.Ordinal);
        int deadlineMs = Math.Max(150, waitMs);

        using var udp = new UdpClient(new IPEndPoint(bindIp, 0));
        try { udp.Client.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } // SIO_UDP_CONNRESET = false
        catch { }
        udp.Client.SendTimeout = 200;
        udp.Client.ReceiveTimeout = 80;
        var sw = Stopwatch.StartNew();

        void DrainAvailable()
        {
            while (udp.Available > 0)
            {
                try
                {
                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] packet = udp.Receive(ref remote);
                    ParseMdnsResponse(packet, remote.Address, prefix, matched, matchedSet);
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { }
                catch { break; }
            }
        }

        int sent = 0;
        foreach (string rawTarget in targetIps)
        {
            if (string.IsNullOrWhiteSpace(rawTarget)) continue;
            if (!IPAddress.TryParse(rawTarget, out IPAddress targetIp) || targetIp.AddressFamily != AddressFamily.InterNetwork) continue;
            if (targetIp.Equals(bindIp)) continue;
            try { udp.Send(AdbPtrQueryQu, AdbPtrQueryQu.Length, new IPEndPoint(targetIp, 5353)); }
            catch { }
            sent++;
            if ((sent & 31) == 0)
            {
                DrainAvailable();
                if (matched.Count > 0) return matched.ToArray();
            }
        }

        while (matched.Count == 0 && sw.ElapsedMilliseconds < deadlineMs)
        {
            int remaining = deadlineMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0) break;
            try
            {
                udp.Client.ReceiveTimeout = Math.Min(120, Math.Max(20, remaining));
                var remote = new IPEndPoint(IPAddress.Any, 0);
                byte[] packet = udp.Receive(ref remote);
                ParseMdnsResponse(packet, remote.Address, prefix, matched, matchedSet);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut || ex.SocketErrorCode == SocketError.ConnectionReset) { }
            catch { break; }
        }
        return matched.ToArray();
    }

    private static void ParseMdnsResponse(byte[] packet, IPAddress senderIp, string prefix,
        List<string> matched, HashSet<string> matchedSet)
    {
        if (packet == null || packet.Length < 12) return;
        if ((packet[2] & 0x80) == 0) return; // Must be a DNS response (QR=1).
        int qdCount = ReadUInt16(packet, 4);
        int anCount = ReadUInt16(packet, 6);
        int nsCount = ReadUInt16(packet, 8);
        int arCount = ReadUInt16(packet, 10);
        int pos = 12;

        for (int i = 0; i < qdCount; i++)
        {
            if (ReadDnsName(packet, ref pos) == null || pos + 4 > packet.Length) return;
            pos += 4;
        }

        var instances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var srvs = new Dictionary<string, (string Host, int Port)>(StringComparer.OrdinalIgnoreCase);
        var hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int totalRecords = anCount + nsCount + arCount;
        for (int i = 0; i < totalRecords; i++)
        {
            string name = ReadDnsName(packet, ref pos);
            if (name == null || pos + 10 > packet.Length) break;
            ushort type = ReadUInt16(packet, pos);
            uint ttl = ReadUInt32(packet, pos + 4);
            int rdLen = ReadUInt16(packet, pos + 8);
            int rdataStart = pos + 10;
            int nextPos = rdataStart + rdLen;
            if (nextPos > packet.Length) break;

            if (ttl > 0)
            {
                if (type == TypePtr)
                {
                    int p = rdataStart;
                    string ptrName = ReadDnsName(packet, ref p);
                    if (!string.IsNullOrEmpty(ptrName) && IsMatchingInstance(ptrName, prefix))
                        instances.Add(TrimTrailingDot(ptrName));
                }
                else if (type == TypeSrv && rdLen >= 6)
                {
                    string srvName = TrimTrailingDot(name);
                    if (IsMatchingInstance(srvName, prefix))
                    {
                        ushort port = ReadUInt16(packet, rdataStart + 4);
                        int p = rdataStart + 6;
                        string hostName = ReadDnsName(packet, ref p);
                        if (port > 0 && !string.IsNullOrEmpty(hostName))
                        {
                            instances.Add(srvName);
                            srvs[srvName] = (TrimTrailingDot(hostName), port);
                        }
                    }
                }
                else if (type == TypeA && rdLen == 4)
                {
                    string ip = $"{packet[rdataStart]}.{packet[rdataStart + 1]}.{packet[rdataStart + 2]}.{packet[rdataStart + 3]}";
                    hosts[TrimTrailingDot(name)] = ip;
                }
            }
            pos = nextPos;
        }

        foreach (string instance in instances)
        {
            if (!srvs.TryGetValue(instance, out var srv) || srv.Port < 1 || srv.Port > 65535) continue;
            if (!hosts.TryGetValue(srv.Host, out string ip) || string.IsNullOrEmpty(ip))
                ip = senderIp != null && senderIp.AddressFamily == AddressFamily.InterNetwork ? senderIp.ToString() : null;
            if (string.IsNullOrEmpty(ip)) continue;
            string endpoint = ip + ":" + srv.Port;
            if (matchedSet.Add(endpoint))
                matched.Add(endpoint);
        }
    }

    private static ushort ReadUInt16(byte[] buf, int offset) =>
        (ushort)((buf[offset] << 8) | buf[offset + 1]);

    private static uint ReadUInt32(byte[] buf, int offset) =>
        ((uint)buf[offset] << 24) | ((uint)buf[offset + 1] << 16) | ((uint)buf[offset + 2] << 8) | buf[offset + 3];

    private static string ReadDnsName(byte[] buf, ref int offset)
    {
        var sb = new StringBuilder(64);
        int pos = offset;
        int endPos = -1;
        int jumps = 0;
        while (pos < buf.Length)
        {
            byte len = buf[pos];
            if (len == 0)
            {
                if (endPos < 0) endPos = pos + 1;
                offset = endPos;
                return sb.ToString();
            }
            if ((len & 0xC0) == 0xC0)
            {
                if (pos + 1 >= buf.Length) return null;
                int ptr = ((len & 0x3F) << 8) | buf[pos + 1];
                if (ptr >= buf.Length || ++jumps > 16) return null;
                if (endPos < 0) endPos = pos + 2;
                pos = ptr;
                continue;
            }
            pos++;
            if (pos + len > buf.Length) return null;
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.UTF8.GetString(buf, pos, len));
            pos += len;
        }
        return null;
    }

    private static string TrimTrailingDot(string name) =>
        name.EndsWith(".", StringComparison.Ordinal) ? name.Substring(0, name.Length - 1) : name;

    private static bool IsMatchingInstance(string fqdn, string prefix)
    {
        if (!fqdn.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        int dot = fqdn.IndexOf('.');
        return dot > prefix.Length;
    }
}
