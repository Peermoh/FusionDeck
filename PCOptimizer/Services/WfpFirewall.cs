using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PCOptimizer.Services;

/// <summary>
/// Strict mode done the way simplewall does it: filters added straight to the Windows Filtering Platform (the engine
/// underneath Windows Firewall), plus a subscription to WFP's "connection dropped" events so the Allow / Block popup
/// appears the moment a blocked app tries to connect – no audit log, no polling.
///   • our own provider + sublayer ("PC Optimizer");
///   • a HARD block-all filter for outgoing connections (IPv4 + IPv6) at weight 0;
///   • loopback and every allowed program get a permit filter at a higher weight (soft, so your Windows Firewall
///     block rules still win).
/// Filters are persistent: they stay in force while PC Optimizer is closed, and are removed when strict mode is turned off.
/// Struct layouts below are the x64 layouts from fwpmtypes.h.
/// </summary>
public static class WfpFirewall
{
    // ---------- GUIDs ----------
    private static readonly Guid ProviderKey = new("7c1d4c2e-3a5b-4f7e-9b61-2f0a8d5e9c01");
    private static readonly Guid SubLayerKey = new("7c1d4c2e-3a5b-4f7e-9b61-2f0a8d5e9c02");
    private static readonly Guid LayerConnectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82"); // FWPM_LAYER_ALE_AUTH_CONNECT_V4
    private static readonly Guid LayerConnectV6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4"); // FWPM_LAYER_ALE_AUTH_CONNECT_V6
    private static readonly Guid CondAppId = new("d78e1e87-8644-4ea5-9437-d809ecefc971");      // FWPM_CONDITION_ALE_APP_ID
    private static readonly Guid CondFlags = new("632ce23b-5167-435c-86d7-e903684aa80c");      // FWPM_CONDITION_FLAGS
    private static readonly Guid[] Layers = { LayerConnectV4, LayerConnectV6 };

    private const uint RPC_C_AUTHN_WINNT = 10;
    private const uint ACTION_BLOCK = 0x1001, ACTION_PERMIT = 0x1002;
    private const uint FILTER_FLAG_PERSISTENT = 0x1, FILTER_FLAG_CLEAR_ACTION_RIGHT = 0x8;
    private const uint FWP_UINT8 = 1, FWP_UINT32 = 3, FWP_BYTE_BLOB_TYPE = 12;
    private const uint MATCH_EQUAL = 0, MATCH_FLAGS_ALL_SET = 6;
    private const uint FLAG_IS_LOOPBACK = 0x1;
    private const uint E_ALREADY_EXISTS = 0x80320009, E_FILTER_NOT_FOUND = 0x80320003, E_NOT_FOUND_PROVIDER = 0x80320005, E_NOT_FOUND_SUBLAYER = 0x80320007;
    private const int NET_EVENT_TYPE_CLASSIFY_DROP = 3;

    // ---------- fwpuclnt.dll ----------
    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] private static extern uint FwpmEngineOpen0(string? server, uint authn, IntPtr authId, IntPtr session, out IntPtr engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineClose0(IntPtr engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineSetOption0(IntPtr engine, uint option, IntPtr value);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionBegin0(IntPtr engine, uint flags);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionCommit0(IntPtr engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionAbort0(IntPtr engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmProviderAdd0(IntPtr engine, IntPtr provider, IntPtr sd);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmProviderDeleteByKey0(IntPtr engine, ref Guid key);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmSubLayerAdd0(IntPtr engine, IntPtr subLayer, IntPtr sd);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmSubLayerDeleteByKey0(IntPtr engine, ref Guid key);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterAdd0(IntPtr engine, IntPtr filter, IntPtr sd, out ulong id);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterDeleteByKey0(IntPtr engine, ref Guid key);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterGetByKey0(IntPtr engine, ref Guid key, out IntPtr filter);
    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] private static extern uint FwpmGetAppIdFromFileName0(string file, out IntPtr appId);
    [DllImport("fwpuclnt.dll")] private static extern void FwpmFreeMemory0(ref IntPtr p);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmNetEventSubscribe0(IntPtr engine, IntPtr subscription, NetEventCallback cb, IntPtr ctx, out IntPtr handle);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmNetEventUnsubscribe0(IntPtr engine, IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void NetEventCallback(IntPtr context, IntPtr netEvent);

    private static readonly object Lock = new();
    private static IntPtr _engine, _sub;
    private static NetEventCallback? _cb; // kept alive while subscribed
    private static readonly HashSet<ulong> BlockIds = new();
    private static Action<string, string, string, string, int>? _onBlocked;

    public static string Hex(uint code) => "0x" + code.ToString("X8");

    // ---------- unmanaged memory helper ----------
    private sealed class Mem : IDisposable
    {
        private readonly List<IntPtr> _all = new();
        public IntPtr Zeroed(int size)
        {
            var p = Marshal.AllocHGlobal(size);
            Marshal.Copy(new byte[size], 0, p, size);
            _all.Add(p); return p;
        }
        public IntPtr Str(string s) { var p = Marshal.StringToHGlobalUni(s); _all.Add(p); return p; }
        public IntPtr GuidPtr(Guid g) { var p = Zeroed(16); WriteGuid(p, 0, g); return p; }
        public IntPtr Blob(byte[] data)
        {
            var d = Zeroed(data.Length); Marshal.Copy(data, 0, d, data.Length);
            var b = Zeroed(16); Marshal.WriteInt32(b, 0, data.Length); Marshal.WriteIntPtr(b, 8, d);
            return b;
        }
        public void Dispose() { foreach (var p in _all) Marshal.FreeHGlobal(p); _all.Clear(); }
    }

    private static void WriteGuid(IntPtr p, int off, Guid g) => Marshal.Copy(g.ToByteArray(), 0, p + off, 16);

    // ---------- engine ----------
    private static uint Open()
    {
        if (_engine != IntPtr.Zero) return 0;
        return FwpmEngineOpen0(null, RPC_C_AUTHN_WINNT, IntPtr.Zero, IntPtr.Zero, out _engine);
    }

    private static void Close()
    {
        if (_engine == IntPtr.Zero) return;
        FwpmEngineClose0(_engine); _engine = IntPtr.Zero;
    }

    private static uint EnsureProvider(Mem m)
    {
        // FWPM_PROVIDER0: key 0, displayData 16/24, flags 32, providerData 40/48, serviceName 56 → 64
        var prov = m.Zeroed(64);
        WriteGuid(prov, 0, ProviderKey);
        Marshal.WriteIntPtr(prov, 16, m.Str("PC Optimizer"));
        Marshal.WriteIntPtr(prov, 24, m.Str("PC Optimizer App Firewall (strict mode)"));
        Marshal.WriteInt32(prov, 32, 1); // FWPM_PROVIDER_FLAG_PERSISTENT
        uint r = FwpmProviderAdd0(_engine, prov, IntPtr.Zero);
        if (r != 0 && r != E_ALREADY_EXISTS) return r;

        // FWPM_SUBLAYER0: key 0, displayData 16/24, flags 32, providerKey* 40, providerData 48/56, weight(UINT16) 64 → 72
        var sl = m.Zeroed(72);
        WriteGuid(sl, 0, SubLayerKey);
        Marshal.WriteIntPtr(sl, 16, m.Str("PC Optimizer"));
        Marshal.WriteIntPtr(sl, 24, m.Str("PC Optimizer App Firewall filters"));
        Marshal.WriteInt32(sl, 32, 1); // FWPM_SUBLAYER_FLAG_PERSISTENT
        Marshal.WriteIntPtr(sl, 40, m.GuidPtr(ProviderKey));
        Marshal.WriteInt16(sl, 64, unchecked((short)0x8000));
        r = FwpmSubLayerAdd0(_engine, sl, IntPtr.Zero);
        return r == E_ALREADY_EXISTS ? 0 : r;
    }

    /// <summary>One condition = FWPM_FILTER_CONDITION0 (40 bytes): fieldKey 0, matchType 16, value.type 24, value 32.</summary>
    private record Cond(Guid Field, uint Match, uint Type, IntPtr Ptr, uint U32);

    private static uint AddFilter(Mem m, Guid key, string name, Guid layer, byte weight, uint action, bool hard, Cond[] conds, out ulong id)
    {
        id = 0;
        var k = key; FwpmFilterDeleteByKey0(_engine, ref k); // replace if it's already there
        IntPtr cp = IntPtr.Zero;
        if (conds.Length > 0)
        {
            cp = m.Zeroed(40 * conds.Length);
            for (int i = 0; i < conds.Length; i++)
            {
                var c = cp + 40 * i;
                WriteGuid(c, 0, conds[i].Field);
                Marshal.WriteInt32(c, 16, (int)conds[i].Match);
                Marshal.WriteInt32(c, 24, (int)conds[i].Type);
                if (conds[i].Ptr != IntPtr.Zero) Marshal.WriteIntPtr(c, 32, conds[i].Ptr);
                else Marshal.WriteInt32(c, 32, (int)conds[i].U32);
            }
        }
        // FWPM_FILTER0 (200 bytes): key 0, displayData 16/24, flags 32, providerKey* 40, providerData 48/56, layerKey 64,
        // subLayerKey 80, weight 96/104, numFilterConditions 112, filterCondition* 120, action.type 128, action.guid 132,
        // providerContextKey 152, reserved 168, filterId 176, effectiveWeight 184/192
        var f = m.Zeroed(200);
        WriteGuid(f, 0, key);
        Marshal.WriteIntPtr(f, 16, m.Str(name));
        Marshal.WriteInt32(f, 32, (int)(FILTER_FLAG_PERSISTENT | (hard ? FILTER_FLAG_CLEAR_ACTION_RIGHT : 0)));
        Marshal.WriteIntPtr(f, 40, m.GuidPtr(ProviderKey));
        WriteGuid(f, 64, layer);
        WriteGuid(f, 80, SubLayerKey);
        Marshal.WriteInt32(f, 96, (int)FWP_UINT8);
        Marshal.WriteByte(f, 104, weight);
        Marshal.WriteInt32(f, 112, conds.Length);
        Marshal.WriteIntPtr(f, 120, cp);
        Marshal.WriteInt32(f, 128, (int)action);
        return FwpmFilterAdd0(_engine, f, IntPtr.Zero, out id);
    }

    /// <summary>Same input → same filter key, so a program's filters can be found and removed again.</summary>
    private static Guid Key(string kind, string path, int layer)
    {
        var h = SHA256.HashData(Encoding.UTF8.GetBytes($"pcopt|{kind}|{layer}|{path.ToLowerInvariant()}"));
        return new Guid(h[..16]);
    }

    /// <summary>WFP's app id for a program: its \device\… path (the kernel's own traffic is "System").</summary>
    private static byte[]? AppId(string path)
    {
        if (path.Equals("System", StringComparison.OrdinalIgnoreCase))
            return Encoding.Unicode.GetBytes("System\0");
        if (!File.Exists(path)) return null;
        if (FwpmGetAppIdFromFileName0(path, out var blob) != 0 || blob == IntPtr.Zero) return null;
        try
        {
            int size = Marshal.ReadInt32(blob, 0);
            var data = Marshal.ReadIntPtr(blob, 8);
            var bytes = new byte[size];
            Marshal.Copy(data, bytes, 0, size);
            return bytes;
        }
        finally { FwpmFreeMemory0(ref blob); }
    }

    private static uint PermitLocked(Mem m, string path)
    {
        var id = AppId(path);
        if (id == null) return 0; // program not there (uninstalled) – nothing to allow
        var blob = m.Blob(id);
        for (int i = 0; i < Layers.Length; i++)
        {
            uint r = AddFilter(m, Key("permit", path, i), "PC Optimizer Allow " + Path.GetFileName(path), Layers[i], 10, ACTION_PERMIT, false,
                new[] { new Cond(CondAppId, MATCH_EQUAL, FWP_BYTE_BLOB_TYPE, blob, 0) }, out _);
            if (r != 0) return r;
        }
        Remember(path);
        return 0;
    }

    private static void Remember(string path)
    {
        var list = AppSettings.Current.WfpPaths;
        if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
    }

    // ---------- public API ----------

    /// <summary>Turns strict mode on: block-all + permits. Returns null on success, or what went wrong.</summary>
    public static string? EnableStrict(IEnumerable<string> allowed)
    {
        lock (Lock)
        {
            uint r = Open();
            if (r != 0) return "couldn't open the Windows Filtering Platform (" + Hex(r) + ")";
            using var m = new Mem();
            r = FwpmTransactionBegin0(_engine, 0);
            if (r != 0) return "couldn't start a WFP transaction (" + Hex(r) + ")";
            try
            {
                r = EnsureProvider(m);
                if (r != 0) throw new WfpException("provider/sublayer", r);
                // loopback (127.0.0.1 / ::1) always allowed
                for (int i = 0; i < Layers.Length; i++)
                {
                    r = AddFilter(m, Key("loopback", "", i), "PC Optimizer Allow loopback", Layers[i], 12, ACTION_PERMIT, false,
                        new[] { new Cond(CondFlags, MATCH_FLAGS_ALL_SET, FWP_UINT32, IntPtr.Zero, FLAG_IS_LOOPBACK) }, out _);
                    if (r != 0) throw new WfpException("loopback filter", r);
                }
                foreach (var p in allowed.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    r = PermitLocked(m, p);
                    if (r != 0) throw new WfpException("allow filter for " + Path.GetFileName(p), r);
                }
                var ids = new List<ulong>();
                for (int i = 0; i < Layers.Length; i++)
                {
                    r = AddFilter(m, Key("blockall", "", i), "PC Optimizer Block everything else (strict mode)", Layers[i], 0, ACTION_BLOCK, true,
                        Array.Empty<Cond>(), out var id);
                    if (r != 0) throw new WfpException("block-all filter", r);
                    ids.Add(id);
                }
                r = FwpmTransactionCommit0(_engine);
                if (r != 0) throw new WfpException("commit", r);
                lock (BlockIds) { BlockIds.Clear(); foreach (var id in ids) BlockIds.Add(id); }
                AppSettings.Current.Save();
                return null;
            }
            catch (WfpException ex)
            {
                FwpmTransactionAbort0(_engine);
                return ex.Message;
            }
        }
    }

    private sealed class WfpException : Exception
    {
        public WfpException(string what, uint code) : base($"WFP refused the {what} ({Hex(code)})") { }
    }

    /// <summary>Allow one program (strict mode).</summary>
    public static bool Permit(string path)
    {
        lock (Lock)
        {
            if (Open() != 0) return false;
            using var m = new Mem();
            bool ok = PermitLocked(m, path) == 0;
            AppSettings.Current.Save();
            return ok;
        }
    }

    /// <summary>Take one program's allow away again (strict mode).</summary>
    public static void Unpermit(string path)
    {
        lock (Lock)
        {
            if (Open() != 0) return;
            for (int i = 0; i < Layers.Length; i++) { var k = Key("permit", path, i); FwpmFilterDeleteByKey0(_engine, ref k); }
            AppSettings.Current.WfpPaths.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
            AppSettings.Current.Save();
        }
    }

    /// <summary>Removes every filter, the sublayer and the provider. Returns null on success.</summary>
    public static string? RemoveAll()
    {
        lock (Lock)
        {
            StopWatchingLocked();
            uint r = Open();
            if (r != 0) return "couldn't open the Windows Filtering Platform (" + Hex(r) + ")";
            for (int i = 0; i < Layers.Length; i++)
            {
                foreach (var kind in new[] { "blockall", "loopback" }) { var k = Key(kind, "", i); FwpmFilterDeleteByKey0(_engine, ref k); }
                foreach (var p in AppSettings.Current.WfpPaths) { var k = Key("permit", p, i); FwpmFilterDeleteByKey0(_engine, ref k); }
            }
            AppSettings.Current.WfpPaths.Clear();
            AppSettings.Current.Save();
            var sl = SubLayerKey; r = FwpmSubLayerDeleteByKey0(_engine, ref sl);
            var pk = ProviderKey; uint r2 = FwpmProviderDeleteByKey0(_engine, ref pk);
            lock (BlockIds) BlockIds.Clear();
            Close();
            bool slOk = r == 0 || r == E_NOT_FOUND_SUBLAYER, pOk = r2 == 0 || r2 == E_NOT_FOUND_PROVIDER;
            return slOk && pOk ? null : $"some PC Optimizer filters are still in WFP (sublayer {Hex(r)}, provider {Hex(r2)})";
        }
    }

    /// <summary>Are our block-all filters in place?</summary>
    public static bool Active()
    {
        lock (Lock)
        {
            if (Open() != 0) return false;
            var k = Key("blockall", "", 0);
            if (FwpmFilterGetByKey0(_engine, ref k, out var f) != 0 || f == IntPtr.Zero) return false;
            FwpmFreeMemory0(ref f);
            return true;
        }
    }

    // ---------- instant "connection blocked" events ----------

    /// <summary>Calls onBlocked(path, source, destIp, destPort, protocol) – on a WFP thread – each time our block-all
    /// filter drops a connection. Returns null on success.</summary>
    public static string? StartWatching(Action<string, string, string, string, int> onBlocked)
    {
        lock (Lock)
        {
            if (_sub != IntPtr.Zero) return null;
            uint r = Open();
            if (r != 0) return "couldn't open the Windows Filtering Platform (" + Hex(r) + ")";
            // which filter ids are ours (the filters are persistent, so look them up)
            var ids = new List<ulong>();
            for (int i = 0; i < Layers.Length; i++)
            {
                var k = Key("blockall", "", i);
                if (FwpmFilterGetByKey0(_engine, ref k, out var f) == 0 && f != IntPtr.Zero)
                {
                    ids.Add(unchecked((ulong)Marshal.ReadInt64(f, 176)));
                    FwpmFreeMemory0(ref f);
                }
            }
            if (ids.Count == 0) return "strict-mode filters are missing";
            lock (BlockIds) { BlockIds.Clear(); foreach (var id in ids) BlockIds.Add(id); }
            using var m = new Mem();
            // FWPM_ENGINE_COLLECT_NET_EVENTS (option 0) = 1   (FWP_VALUE0: type 0, value 8)
            var v = m.Zeroed(16);
            Marshal.WriteInt32(v, 0, (int)FWP_UINT32);
            Marshal.WriteInt32(v, 8, 1);
            FwpmEngineSetOption0(_engine, 0, v);
            // FWPM_NET_EVENT_SUBSCRIPTION0: enumTemplate* 0 (NULL = every event), flags 8, sessionKey 12 → 32
            var subs = m.Zeroed(32);
            _onBlocked = onBlocked;
            _cb = OnEvent;
            r = FwpmNetEventSubscribe0(_engine, subs, _cb, IntPtr.Zero, out _sub);
            if (r != 0) { _sub = IntPtr.Zero; _cb = null; return "couldn't subscribe to WFP events (" + Hex(r) + ")"; }
            return null;
        }
    }

    public static void StopWatching() { lock (Lock) StopWatchingLocked(); }

    private static void StopWatchingLocked()
    {
        if (_sub != IntPtr.Zero && _engine != IntPtr.Zero) FwpmNetEventUnsubscribe0(_engine, _sub);
        _sub = IntPtr.Zero;
        _cb = null;
        _onBlocked = null;
    }

    /// <summary>FWPM_NET_EVENT1 (x64): header 0..144 (flags 8, ipVersion 12, ipProtocol 16, localAddr 20, remoteAddr 36,
    /// localPort 52, remotePort 54, appId.size 64, appId.data 72), type 144, classifyDrop* 152 (filterId at 0).</summary>
    private static void OnEvent(IntPtr ctx, IntPtr e)
    {
        try
        {
            if (e == IntPtr.Zero || _onBlocked is not { } cb) return;
            if (Marshal.ReadInt32(e, 144) != NET_EVENT_TYPE_CLASSIFY_DROP) return;
            int ipVer = Marshal.ReadInt32(e, 12);
            if (ipVer is not (0 or 1)) return; // not a layout we understand – ignore rather than guess
            var drop = Marshal.ReadIntPtr(e, 152);
            if (drop == IntPtr.Zero || (drop.ToInt64() & 7) != 0) return;
            ulong filterId = unchecked((ulong)Marshal.ReadInt64(drop, 0));
            lock (BlockIds) if (!BlockIds.Contains(filterId)) return; // dropped by something else (Windows Firewall, your block rules…)

            int appSize = Marshal.ReadInt32(e, 64);
            var appData = Marshal.ReadIntPtr(e, 72);
            if (appSize <= 0 || appSize > 4096 || appData == IntPtr.Zero) return;
            var appId = Marshal.PtrToStringUni(appData, appSize / 2).TrimEnd('\0');

            int proto = Marshal.ReadByte(e, 16);
            int lport = (ushort)Marshal.ReadInt16(e, 52), rport = (ushort)Marshal.ReadInt16(e, 54);
            IPAddress local, remote;
            if (ipVer == 0)
            {
                // IPv4 addresses are in host byte order
                local = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(e, 20)).Reverse().ToArray());
                remote = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(e, 36)).Reverse().ToArray());
            }
            else
            {
                var b = new byte[16];
                Marshal.Copy(e + 20, b, 0, 16); local = new IPAddress(b);
                b = new byte[16];
                Marshal.Copy(e + 36, b, 0, 16); remote = new IPAddress(b);
            }
            string src = ipVer == 0 ? $"{local}:{lport}" : $"[{local}]:{lport}";
            cb(appId, src, remote.ToString(), rport.ToString(), proto);
        }
        catch { /* never let an exception escape into WFP's thread */ }
    }
}
