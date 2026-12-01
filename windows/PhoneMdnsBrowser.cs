using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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
