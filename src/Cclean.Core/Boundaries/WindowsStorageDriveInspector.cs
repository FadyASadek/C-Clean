using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Cclean.Safety;
using Microsoft.Win32.SafeHandles;

namespace Cclean.Boundaries;

public sealed class WindowsStorageDriveInspector : IStorageDriveInspector
{
    private const uint IoctlStorageQueryProperty = 0x002D1400u;
    private const uint StorageDevicePropertyId = 0u;
    private const uint PropertyStandardQueryType = 0u;
    private const int DescriptorBufferBytes = 512;
    private const int BusTypeByteOffset = 28;
    private const uint MinimumDescriptorBytes = BusTypeByteOffset + sizeof(uint);

    public IReadOnlyList<StorageDriveDescriptor> GetDrives()
    {
        DriveInfo[] systemDrives = DriveInfo.GetDrives();
        List<StorageDriveDescriptor> descriptors = new(systemDrives.Length);

        foreach (DriveInfo drive in systemDrives)
        {
            if (TryDescribeDrive(drive, out StorageDriveDescriptor? descriptor))
            {
                descriptors.Add(descriptor!);
            }
        }

        return descriptors;
    }

    private static bool TryDescribeDrive(DriveInfo drive, out StorageDriveDescriptor? descriptor)
    {
        if (!TryNormalizeDriveRoot(drive.Name, out string driveRoot))
        {
            descriptor = null;
            return false;
        }

        DriveType driveType = drive.DriveType;
        if (!drive.IsReady)
        {
            descriptor = new StorageDriveDescriptor(driveRoot, driveType, StorageBusKind.Unknown, 0L, 0L, IsReady: false);
            return true;
        }

        descriptor = BuildReadyDriveDescriptor(drive, driveRoot, driveType);
        return true;
    }

    private static StorageDriveDescriptor BuildReadyDriveDescriptor(
        DriveInfo drive,
        string driveRoot,
        DriveType driveType)
    {
        try
        {
            long totalBytes = Math.Max(0L, drive.TotalSize);
            long freeBytes = Math.Max(0L, drive.AvailableFreeSpace);
            StorageBusKind busKind = QueryStorageBusKind(driveRoot);
            return new StorageDriveDescriptor(driveRoot, driveType, busKind, totalBytes, freeBytes, IsReady: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new StorageDriveDescriptor(driveRoot, driveType, StorageBusKind.Unknown, 0L, 0L, IsReady: false);
        }
    }

    private static bool TryNormalizeDriveRoot(string rawName, out string driveRoot)
    {
        try
        {
            driveRoot = PathNormalization.NormalizeDriveRoot(rawName);
            return true;
        }
        catch (InvalidDataException)
        {
            driveRoot = string.Empty;
            return false;
        }
    }

    private static StorageBusKind QueryStorageBusKind(string driveRoot)
    {
        string devicePath = $@"\\.\{char.ToUpperInvariant(driveRoot[0])}:";
        using SafeFileHandle deviceHandle = NativePathMethods.CreateFileW(
            devicePath,
            dwDesiredAccess: 0u,
            NativePathMethods.FileShareRead | NativePathMethods.FileShareWrite,
            IntPtr.Zero,
            NativePathMethods.OpenExisting,
            0u,
            IntPtr.Zero);

        if (deviceHandle.IsInvalid)
        {
            return StorageBusKind.Unknown;
        }

        return QueryBusKindFromHandle(deviceHandle);
    }

    private static StorageBusKind QueryBusKindFromHandle(SafeFileHandle deviceHandle)
    {
        StoragePropertyQuery query = new()
        {
            PropertyId = StorageDevicePropertyId,
            QueryType = PropertyStandardQueryType,
            AdditionalParameters = 0u
        };

        byte[] descriptorBuffer = new byte[DescriptorBufferBytes];
        bool queried = DeviceIoControl(
            deviceHandle,
            IoctlStorageQueryProperty,
            ref query,
            (uint)Marshal.SizeOf<StoragePropertyQuery>(),
            descriptorBuffer,
            (uint)descriptorBuffer.Length,
            out uint bytesReturned,
            IntPtr.Zero);

        return queried ? ParseBusKind(descriptorBuffer, bytesReturned) : StorageBusKind.Unknown;
    }

    private static StorageBusKind ParseBusKind(byte[] descriptorBuffer, uint bytesReturned)
    {
        if (bytesReturned < MinimumDescriptorBytes)
        {
            return StorageBusKind.Unknown;
        }

        // STORAGE_DEVICE_DESCRIPTOR.BusType sits at offset 28 after Version(4), Size(4),
        // DeviceType(1), DeviceTypeModifier(1), RemovableMedia(1), CommandQueueing(1), and four 4-byte offsets.
        uint rawBusType = BinaryPrimitives.ReadUInt32LittleEndian(
            descriptorBuffer.AsSpan(BusTypeByteOffset, sizeof(uint)));
        return rawBusType <= (uint)StorageBusKind.Ufs
            ? (StorageBusKind)rawBusType
            : StorageBusKind.Unknown;
    }

    // Win32 STORAGE_PROPERTY_QUERY: PropertyId(4) + QueryType(4) + AdditionalParameters[1] padded to 12 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public uint PropertyId;
        public uint QueryType;
        public uint AdditionalParameters;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref StoragePropertyQuery lpInBuffer,
        uint nInBufferSize,
        [Out] byte[] lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);
}
