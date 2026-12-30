using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace MaxaBackup.Core.Health;

/// <summary>
/// The Virtual Disk Service of Windows: the only place that tells the state of a mirror on dynamic disks in every
/// language of Windows. The order of the methods is that of [MS-VDS], Appendix A. On purpose only the questions are
/// declared: the methods that change or delete disks and volumes come after them and are left out.
/// </summary>
internal static class VirtualDiskService
{
    public sealed record Volume(int Type, int Status, int Health, ulong Size, string Name);

    [SupportedOSPlatform("windows")]
    public static List<Volume> Volumes()
    {
        var found = new List<Volume>();
        var loader = (IVdsServiceLoader)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9C38ED61-D565-4728-AEEE-C80952F0ECDE"), throwOnError: true)!)!;
        try
        {
            loader.LoadService(null, out var service);
            try
            {
                Marshal.ThrowExceptionForHR(service.WaitForServiceReady());
                service.QueryProviders(1 /* software providers */, out var providers);
                foreach (var provider in Each<IVdsSwProvider>(providers))
                {
                    provider.QueryPacks(out var packs);
                    foreach (var pack in Each<IVdsPack>(packs))
                    {
                        pack.QueryVolumes(out var volumes);
                        foreach (var volume in Each<IVdsVolume>(volumes))
                        {
                            volume.GetProperties(out var p);
                            try { found.Add(new Volume(p.Type, p.Status, p.Health, p.Size, Marshal.PtrToStringUni(p.Name) ?? "")); }
                            finally { Marshal.FreeCoTaskMem(p.Name); }
                        }
                    }
                }
            }
            finally { Marshal.FinalReleaseComObject(service); }
        }
        finally { Marshal.FinalReleaseComObject(loader); }
        return found;
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<T> Each<T>(IEnumVdsObject all) where T : class
    {
        try
        {
            while (all.Next(1, out var one, out var fetched) >= 0 && fetched == 1 && one is not null)
            {
                try { if (one is T wanted) yield return wanted; }
                finally { Marshal.ReleaseComObject(one); }
            }
        }
        finally { Marshal.ReleaseComObject(all); }
    }

    /// <summary>VDS_VOLUME_STATUS and VDS_HEALTH in our words.</summary>
    public static ArrayState State(int status, int health) => (status, health) switch
    {
        (5, _) => ArrayState.Failed,
        (_, 1) => ArrayState.Good,
        (_, 2 or 3) => ArrayState.Rebuilding,
        (_, 5 or 6 or 7 or 9 or 10 or 11) => ArrayState.Degraded,
        (_, 4 or 8) => ArrayState.Failed,
        _ => ArrayState.Unknown,
    };

    /// <summary>"\\?\Volume{…}\" and "\\?\GLOBALROOT\Device\HarddiskVolume3" are the same volume when the first leads to the second.</summary>
    [SupportedOSPlatform("windows")]
    public static bool SameDevice(string volume, string device) => Device(volume) is { Length: > 0 } mine && device.EndsWith(mine, StringComparison.OrdinalIgnoreCase);

    /// <summary>"\Device\HarddiskVolume3" of a volume; empty when Windows does not know it.</summary>
    [SupportedOSPlatform("windows")]
    public static string Device(string volume)
    {
        var target = new StringBuilder(512);
        return QueryDosDevice(volume.Replace(@"\\?\", "").TrimEnd('\\'), target, target.Capacity) == 0 ? "" : target.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string name, StringBuilder target, int size);

    /// <summary>VDS_VOLUME_PROP</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct VolumeProperties
    {
        public Guid Id;
        public int Type, Status, Health, Transition;
        public ulong Size;
        public uint Flags;
        public int RecommendedFileSystem;
        public IntPtr Name;
    }

    [ComImport, Guid("e0393303-90d4-4a97-ab71-e9b671ee2729"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVdsServiceLoader
    {
        void LoadService([MarshalAs(UnmanagedType.LPWStr)] string? machine, out IVdsService service);
    }

    [ComImport, Guid("0818a8ef-9ba9-40d8-a6f9-e22833cc771e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVdsService
    {
        [PreserveSig] int IsServiceReady();
        [PreserveSig] int WaitForServiceReady();
        void GetProperties(IntPtr notUsed);
        void QueryProviders(uint masks, out IEnumVdsObject providers);
    }

    [ComImport, Guid("118610b7-8d94-4030-b5b8-500889788e4e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumVdsObject
    {
        [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.IUnknown)] out object? one, out uint fetched);
    }

    [ComImport, Guid("9aa58360-ce33-4f92-b658-ed24b14425b8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVdsSwProvider
    {
        void QueryPacks(out IEnumVdsObject packs);
    }

    [ComImport, Guid("3b69d7f5-9d94-4648-91ca-79939ba263bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVdsPack
    {
        void GetProperties(IntPtr notUsed);
        void GetProvider(IntPtr notUsed);
        void QueryVolumes(out IEnumVdsObject volumes);
    }

    [ComImport, Guid("88306bb2-e71f-478c-86a2-79da200a0f11"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVdsVolume
    {
        void GetProperties(out VolumeProperties properties);
    }
}
