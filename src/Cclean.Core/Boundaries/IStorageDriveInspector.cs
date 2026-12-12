namespace Cclean.Boundaries;

public enum StorageBusKind
{
    Unknown = 0,
    Scsi = 1,
    Atapi = 2,
    Ata = 3,
    Ieee1394 = 4,
    Ssa = 5,
    Fibre = 6,
    Usb = 7,
    Raid = 8,
    IScsi = 9,
    Sas = 10,
    Sata = 11,
    Sd = 12,
    Mmc = 13,
    Virtual = 14,
    FileBackedVirtual = 15,
    Spaces = 16,
    Nvme = 17,
    Scm = 18,
    Ufs = 19
}

public sealed record StorageDriveDescriptor(
    string DriveRoot,
    DriveType DriveType,
    StorageBusKind BusKind,
    long TotalBytes,
    long FreeBytes,
    bool IsReady);

public interface IStorageDriveInspector
{
    IReadOnlyList<StorageDriveDescriptor> GetDrives();
}
