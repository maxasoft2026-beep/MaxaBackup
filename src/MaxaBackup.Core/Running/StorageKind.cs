using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MaxaBackup.Core.Running;

/// <summary>What a drive letter really is (0.8.0). Windows calls some memory sticks "fixed" and some external disks "removable".</summary>
public enum StorageKind { Unknown, Internal, External, Flash, Network, Other }

public static class StorageProbe
{
    public static StorageKind Of(string root)
    {
        if (!OperatingSystem.IsWindows()) return StorageKind.Unknown;
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) return StorageKind.Network;
        if (root.Length < 2 || root[1] != ':') return StorageKind.Unknown;
        try
        {
            var letter = root[..2];
            var drive = new DriveInfo(letter);
            if (drive.DriveType == DriveType.Network) return StorageKind.Network;
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) return StorageKind.Other;
            // Google Drive, a mounted encrypted container and the like have a letter but no disk of Windows.
            var name = new StringBuilder(260);
            if (QueryDosDevice(letter, name, name.Capacity) == 0) return StorageKind.Unknown;
            if (!name.ToString().StartsWith(@"\Device\Harddisk", StringComparison.OrdinalIgnoreCase)) return StorageKind.Other;
            var (bus, removable, model) = Device(letter);
            return Judge(drive.DriveType == DriveType.Removable || removable, bus, model, drive.IsReady ? drive.TotalSize : 0, SeekPenalty(letter));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return StorageKind.Unknown; }
    }

    private const int Firewire = 4, Usb = 7, Card = 12, Mmc = 13, VirtualFile = 15;

    /// <param name="bus">STORAGE_BUS_TYPE; null when the volume does not say (a mirror or a pool of several disks).</param>
    /// <param name="seekPenalty">true: a disk that turns; null when not told, which is usual over USB.</param>
    internal static StorageKind Judge(bool removable, int? bus, string model, long size, bool? seekPenalty)
    {
        if (bus is VirtualFile or Firewire) return StorageKind.External;
        if (bus is not (Usb or Card or Mmc)) return removable ? StorageKind.Flash : StorageKind.Internal;
        if (bus is Mmc && !removable) return StorageKind.Internal; // the soldered memory of a small computer
        const long gb = 1_000_000_000;
        if (seekPenalty == true) return StorageKind.External;
        if (Sticks.Any(s => model.Contains(s, StringComparison.OrdinalIgnoreCase))) return StorageKind.Flash;
        // Without a clear name the size decides: big "removable" ones are disks, small "fixed" ones are sticks.
        return removable ? size > 1100 * gb ? StorageKind.External : StorageKind.Flash : size is > 0 and < 130 * gb ? StorageKind.Flash : StorageKind.External;
    }

    private static readonly string[] Sticks = { "flash", "datatraveler", "cruzer", "jetflash", "usb stick", "pendrive", "thumb" };

    private static SafeFileHandle Open(string letter) => CreateFile(@"\\.\" + letter, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);

    private static (int? Bus, bool Removable, string Model) Device(string letter)
    {
        using var handle = Open(letter);
        if (handle.IsInvalid) return (null, false, "");
        var answer = new byte[1024];
        // STORAGE_DEVICE_DESCRIPTOR: removable at 10, the texts at the offsets of 12 and 16, the bus at 28.
        if (!DeviceIoControl(handle, QueryProperty, new byte[12], 12, answer, answer.Length, out var got, IntPtr.Zero) || got < 32) return (null, false, "");
        string Text(int at)
        {
            var from = BitConverter.ToInt32(answer, at);
            if (from <= 0 || from >= got) return "";
            var end = Array.IndexOf(answer, (byte)0, from);
            return Encoding.ASCII.GetString(answer, from, (end < 0 ? got : end) - from).Trim();
        }
        return (BitConverter.ToInt32(answer, 28), answer[10] != 0, Text(12) + " " + Text(16));
    }

    private static bool? SeekPenalty(string letter)
    {
        using var handle = Open(letter);
        if (handle.IsInvalid) return null;
        var question = new byte[12];
        question[0] = 7; // StorageDeviceSeekPenaltyProperty
        var answer = new byte[12];
        return DeviceIoControl(handle, QueryProperty, question, 12, answer, 12, out var got, IntPtr.Zero) && got >= 9 ? answer[8] != 0 : null;
    }

    private const uint QueryProperty = 0x002D1400; // IOCTL_STORAGE_QUERY_PROPERTY

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int QueryDosDevice(string name, StringBuilder target, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
