using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("WinNoDisk Terminal")]
[assembly: AssemblyDescription("Mostra discos e partições pela linha de comando")]

namespace WinNoDisk
{
    public class Program
    {
        #region Win32 API Definitions

        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

        private const uint IOCTL_DISK_GET_DRIVE_GEOMETRY = 0x00070000;
        private const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
        private const uint IOCTL_DISK_GET_DRIVE_LAYOUT_EX = 0x00070050;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        private const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;

        private const int ERROR_INSUFFICIENT_BUFFER = 122;
        private const int ERROR_MORE_DATA = 234;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            IntPtr lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(
            SafeFileHandle hFile,
            byte[] lpBuffer,
            uint nNumberOfBytesToRead,
            out uint lpNumberOfBytesRead,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetVolumeInformation(
            string lpRootPathName,
            StringBuilder lpVolumeNameBuffer,
            int nVolumeNameSize,
            out uint lpVolumeSerialNumber,
            out uint lpMaximumComponentLength,
            out uint lpFileSystemFlags,
            StringBuilder lpFileSystemNameBuffer,
            int nFileSystemNameSize);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetDiskFreeSpaceEx(
            string lpDirectoryName,
            out ulong lpFreeBytesAvailable,
            out ulong lpTotalNumberOfBytes,
            out ulong lpTotalNumberOfFreeBytes);

        public enum STORAGE_BUS_TYPE
        {
            BusTypeUnknown = 0,
            BusTypeScsi = 1,
            BusTypeAtapi = 2,
            BusTypeAta = 3,
            BusType1394 = 4,
            BusTypeSsa = 5,
            BusTypeFibre = 6,
            BusTypeUsb = 7,
            BusTypeRAID = 8,
            BusTypeiScsi = 9,
            BusTypeSas = 10,
            BusTypeSata = 11,
            BusTypeSd = 12,
            BusTypeMmc = 13,
            BusTypeVirtual = 14,
            BusTypeFileBackedVirtual = 15,
            BusTypeSpaces = 16,
            BusTypeNvme = 17,
            BusTypeSCM = 18,
            BusTypeUfs = 19,
            BusTypeMax = 20
        }

        #endregion

        #region Data Models

        public class VolumeMapping
        {
            public string DriveLetter { get; set; }
            public int DiskNumber { get; set; }
            public long StartingOffset { get; set; }
            public long ExtentLength { get; set; }
            public string Label { get; set; }
            public string FileSystem { get; set; }
            public ulong TotalBytes { get; set; }
            public ulong FreeBytes { get; set; }
        }

        public class PartitionInfo
        {
            public int PartitionNumber { get; set; }
            public long StartingOffset { get; set; }
            public long PartitionLength { get; set; }
            public bool IsGpt { get; set; }
            public byte MbrType { get; set; }
            public bool MbrBootable { get; set; }
            public Guid GptTypeGuid { get; set; }
            public Guid GptIdGuid { get; set; }
            public string GptName { get; set; }
            public ulong GptAttributes { get; set; }
            public List<VolumeMapping> Volumes { get; set; }

            public PartitionInfo()
            {
                Volumes = new List<VolumeMapping>();
            }

            public string GetFriendlyType()
            {
                if (IsGpt)
                {
                    string guidStr = GptTypeGuid.ToString().ToLowerInvariant();
                    switch (guidStr)
                    {
                        case "c12a7328-f81f-11d2-ba4b-00a0c93ec93b":
                            return "EFI System (ESP)";
                        case "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7":
                            return "Basic Data (Dados)";
                        case "e3c9e310-0b5c-4db8-817d-f92df029ec1e":
                            return "Microsoft Reserved (MSR)";
                        case "de94bba4-06d1-4d40-a16a-bfd50179d6ac":
                            return "Windows Recovery (WinRE)";
                        case "5808c8aa-7e8f-42e0-85d2-e1e90434cfb3":
                            return "LDM Metadata";
                        case "af9b60a0-1431-4f62-bc68-3311714a69ad":
                            return "LDM Data";
                        default:
                            return "GUID: " + GptTypeGuid.ToString();
                    }
                }
                else
                {
                    switch (MbrType)
                    {
                        case 0x07: return "NTFS / exFAT (0x07)";
                        case 0x0B: return "FAT32 CHS (0x0B)";
                        case 0x0C: return "FAT32 LBA (0x0C)";
                        case 0x0E: return "FAT16 LBA (0x0E)";
                        case 0x0F: return "Extended LBA (0x0F)";
                        case 0x05: return "Extended CHS (0x05)";
                        case 0x27: return "WinRE Recovery (0x27)";
                        case 0xEE: return "GPT Protective MBR (0xEE)";
                        case 0xEF: return "EFI System MBR (0xEF)";
                        default: return string.Format("Tipo 0x{0:X2}", MbrType);
                    }
                }
            }
        }

        public class DiskInfo
        {
            public int DiskNumber { get; set; }
            public string DevicePath { get; set; }
            public string Vendor { get; set; }
            public string Product { get; set; }
            public string Revision { get; set; }
            public string SerialNumber { get; set; }
            public STORAGE_BUS_TYPE BusType { get; set; }
            public bool IsRemovable { get; set; }
            public long TotalSizeBytes { get; set; }
            public uint BytesPerSector { get; set; }
            public uint SectorsPerTrack { get; set; }
            public uint TracksPerCylinder { get; set; }
            public long Cylinders { get; set; }
            public bool HasValidLba0Signature { get; set; }
            public bool HasProtectiveMbr { get; set; }
            public bool IsGpt { get; set; }
            public Guid GptDiskGuid { get; set; }
            public uint MbrSignature { get; set; }
            public List<PartitionInfo> Partitions { get; set; }
            public string AccessWarning { get; set; }

            public DiskInfo()
            {
                Partitions = new List<PartitionInfo>();
            }
        }

        #endregion

        public static void Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            if (!IsRunningAsAdmin())
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = Process.GetCurrentProcess().MainModule.FileName,
                        UseShellExecute = true,
                        Verb = "runas",
                        Arguments = (args != null && args.Length > 0) ? string.Join(" ", args) : ""
                    };
                    Process.Start(psi);
                    return;
                }
                catch
                {
                    PrintColored("\n[ACESSO NEGADO] O WinNoDisk EXIGE privilégios de Administrador para ser executado.", ConsoleColor.Red);
                    PrintColored("A solicitação de elevação UAC foi recusada ou falhou. Execute o terminal como Administrador.\n", ConsoleColor.Yellow);
                    return;
                }
            }

            PrintBanner();

            Console.WriteLine("Escaneando volumes do Windows para mapeamento de discos...");
            List<VolumeMapping> volumeMappings = DiscoverVolumeMappings();
            Console.WriteLine("Volumes mapeados: {0}\n", volumeMappings.Count);

            Console.WriteLine("Iniciando escaneamento de discos físicos (0 a 63)...");
            List<DiskInfo> disks = ScanPhysicalDisks(volumeMappings);

            if (disks.Count == 0)
            {
                PrintColored("Nenhum disco físico foi detectado ou acessível.", ConsoleColor.Red);
                return;
            }

            PrintColored(string.Format("\n=== {0} DISCO(S) IDENTIFICADO(S) ===\n", disks.Count), ConsoleColor.Green);

            foreach (var disk in disks)
            {
                RenderDiskSummary(disk);
            }

            PrintFooter();
        }

        private static void PrintBanner()
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine(@"===============================================================================");
            var version = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                Assembly.GetExecutingAssembly(), typeof(AssemblyInformationalVersionAttribute));
            Console.WriteLine("   WinNoDisk - Inspetor de Discos, Partições e Barramento " + version.InformationalVersion);
            Console.WriteLine(@"   Engenharia Reversa & Implementação Limpa (Baseado no fluxo do WinToHDD)");
            Console.WriteLine(@"===============================================================================");
            Console.ResetColor();
            Console.WriteLine();
        }

        private static void PrintFooter()
        {
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine("-------------------------------------------------------------------------------");
            Console.WriteLine("WinNoDisk: Operação somente leitura concluída com sucesso.");
            Console.WriteLine("Nenhum dado foi alterado ou escrito em qualquer dispositivo.");
            Console.ResetColor();
        }

        private static bool IsRunningAsAdmin()
        {
            try
            {
                WindowsIdentity identity = WindowsIdentity.GetCurrent();
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        #region Volume Discovery (IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS)

        private static List<VolumeMapping> DiscoverVolumeMappings()
        {
            var list = new List<VolumeMapping>();
            DriveInfo[] drives = DriveInfo.GetDrives();

            foreach (var drive in drives)
            {
                string letter = drive.Name.TrimEnd('\\'); // ex: "C:"
                string volumePath = @"\\.\" + letter;

                using (SafeFileHandle hVol = CreateFile(
                    volumePath,
                    0, // 0 = Query access
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero))
                {
                    if (hVol.IsInvalid)
                        continue;

                    int bufSize = 2048;
                    IntPtr pBuf = Marshal.AllocHGlobal(bufSize);
                    try
                    {
                        uint bytesReturned;
                        bool ok = DeviceIoControl(
                            hVol,
                            IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS,
                            IntPtr.Zero,
                            0,
                            pBuf,
                            (uint)bufSize,
                            out bytesReturned,
                            IntPtr.Zero);

                        if (ok && bytesReturned >= 8)
                        {
                            int numberOfExtents = Marshal.ReadInt32(pBuf, 0);
                            for (int i = 0; i < numberOfExtents; i++)
                            {
                                int extentOffset = 8 + (i * 24);
                                if (extentOffset + 24 <= bytesReturned)
                                {
                                    int diskNum = Marshal.ReadInt32(pBuf, extentOffset);
                                    long startOffset = Marshal.ReadInt64(pBuf, extentOffset + 8);
                                    long extentLen = Marshal.ReadInt64(pBuf, extentOffset + 16);

                                    var vm = new VolumeMapping
                                    {
                                        DriveLetter = letter,
                                        DiskNumber = diskNum,
                                        StartingOffset = startOffset,
                                        ExtentLength = extentLen,
                                        Label = "",
                                        FileSystem = ""
                                    };

                                    // Get Volume details
                                    try
                                    {
                                        var volNameBuf = new StringBuilder(260);
                                        var fsNameBuf = new StringBuilder(260);
                                        uint serial, maxLen, flags;
                                        if (GetVolumeInformation(drive.Name, volNameBuf, volNameBuf.Capacity,
                                            out serial, out maxLen, out flags, fsNameBuf, fsNameBuf.Capacity))
                                        {
                                            vm.Label = volNameBuf.ToString();
                                            vm.FileSystem = fsNameBuf.ToString();
                                        }

                                        ulong freeBytes, totalBytes, totalFree;
                                        if (GetDiskFreeSpaceEx(drive.Name, out freeBytes, out totalBytes, out totalFree))
                                        {
                                            vm.TotalBytes = totalBytes;
                                            vm.FreeBytes = freeBytes;
                                        }
                                    }
                                    catch { }

                                    list.Add(vm);
                                }
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pBuf);
                    }
                }
            }

            return list;
        }

        #endregion

        #region Physical Disk Scanner (0 to 63)

        private static List<DiskInfo> ScanPhysicalDisks(List<VolumeMapping> volumeMappings)
        {
            var results = new List<DiskInfo>();

            for (int diskIndex = 0; diskIndex < 64; diskIndex++)
            {
                string devicePath = string.Format(@"\\.\PhysicalDrive{0}", diskIndex);

                // Try opening with GENERIC_READ first
                SafeFileHandle hDisk = CreateFile(
                    devicePath,
                    GENERIC_READ,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero);

                string warning = null;

                if (hDisk.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 5) // ERROR_ACCESS_DENIED
                    {
                        // Fallback to query access (0) for non-admin storage property queries
                        hDisk = CreateFile(
                            devicePath,
                            0,
                            FILE_SHARE_READ | FILE_SHARE_WRITE,
                            IntPtr.Zero,
                            OPEN_EXISTING,
                            0,
                            IntPtr.Zero);

                        warning = "Acesso de Leitura Restrito (Execute como Administrador para layout de partições)";
                    }
                    else
                    {
                        // Disk doesn't exist
                        continue;
                    }
                }

                if (hDisk.IsInvalid)
                    continue;

                using (hDisk)
                {
                    var info = new DiskInfo
                    {
                        DiskNumber = diskIndex,
                        DevicePath = devicePath,
                        AccessWarning = warning
                    };

                    // 1. Query Storage Properties (BusType, Vendor, Product, Removable)
                    QueryStorageProperties(hDisk, info);

                    // 2. Query Geometry & Total Size
                    QueryGeometry(hDisk, info);

                    // 3. Check LBA 0 (Sector 0) if readable
                    if (string.IsNullOrEmpty(warning))
                    {
                        CheckLba0(hDisk, info);
                    }

                    // 4. Query Drive Layout (Partitions MBR / GPT)
                    QueryDriveLayout(hDisk, info);

                    // 5. Correlate with discovered Volume Mappings
                    CorrelateVolumes(info, volumeMappings);

                    results.Add(info);
                }
            }

            return results;
        }

        private static void QueryStorageProperties(SafeFileHandle hDisk, DiskInfo info)
        {
            // STORAGE_PROPERTY_QUERY
            int querySize = 12;
            IntPtr pQuery = Marshal.AllocHGlobal(querySize);
            Marshal.WriteInt32(pQuery, 0, 0); // StorageDeviceProperty = 0
            Marshal.WriteInt32(pQuery, 4, 0); // PropertyStandardQuery = 0
            Marshal.WriteInt32(pQuery, 8, 0);

            int outBufferSize = 16384;
            IntPtr pOut = Marshal.AllocHGlobal(outBufferSize);

            try
            {
                uint bytesReturned;
                bool ok = DeviceIoControl(
                    hDisk,
                    IOCTL_STORAGE_QUERY_PROPERTY,
                    pQuery,
                    (uint)querySize,
                    pOut,
                    (uint)outBufferSize,
                    out bytesReturned,
                    IntPtr.Zero);

                if (ok && bytesReturned >= 32)
                {
                    byte removableByte = Marshal.ReadByte(pOut, 10);
                    info.IsRemovable = (removableByte != 0);

                    uint vendorOffset = (uint)Marshal.ReadInt32(pOut, 12);
                    uint productOffset = (uint)Marshal.ReadInt32(pOut, 16);
                    uint revOffset = (uint)Marshal.ReadInt32(pOut, 20);
                    uint serialOffset = (uint)Marshal.ReadInt32(pOut, 24);
                    int busTypeVal = Marshal.ReadInt32(pOut, 28);

                    if (Enum.IsDefined(typeof(STORAGE_BUS_TYPE), busTypeVal))
                        info.BusType = (STORAGE_BUS_TYPE)busTypeVal;
                    else
                        info.BusType = STORAGE_BUS_TYPE.BusTypeUnknown;

                    info.Vendor = ReadAsciiStringAtOffset(pOut, vendorOffset, bytesReturned);
                    info.Product = ReadAsciiStringAtOffset(pOut, productOffset, bytesReturned);
                    info.Revision = ReadAsciiStringAtOffset(pOut, revOffset, bytesReturned);
                    info.SerialNumber = ReadAsciiStringAtOffset(pOut, serialOffset, bytesReturned);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pQuery);
                Marshal.FreeHGlobal(pOut);
            }
        }

        private static string ReadAsciiStringAtOffset(IntPtr basePtr, uint offset, uint maxLen)
        {
            if (offset == 0 || offset >= maxLen)
                return "";

            IntPtr strPtr = new IntPtr(basePtr.ToInt64() + offset);
            string s = Marshal.PtrToStringAnsi(strPtr);
            return s != null ? s.Trim() : "";
        }

        private static void QueryGeometry(SafeFileHandle hDisk, DiskInfo info)
        {
            // First try IOCTL_DISK_GET_DRIVE_GEOMETRY_EX (0x700A0)
            int geomExSize = 256;
            IntPtr pGeomEx = Marshal.AllocHGlobal(geomExSize);
            try
            {
                uint bytesReturned;
                bool ok = DeviceIoControl(
                    hDisk,
                    IOCTL_DISK_GET_DRIVE_GEOMETRY_EX,
                    IntPtr.Zero,
                    0,
                    pGeomEx,
                    (uint)geomExSize,
                    out bytesReturned,
                    IntPtr.Zero);

                if (ok && bytesReturned >= 32)
                {
                    // DISK_GEOMETRY is 24 bytes, then DiskSize is at offset 24 (8 bytes)
                    info.Cylinders = Marshal.ReadInt64(pGeomEx, 0);
                    info.TracksPerCylinder = (uint)Marshal.ReadInt32(pGeomEx, 12);
                    info.SectorsPerTrack = (uint)Marshal.ReadInt32(pGeomEx, 16);
                    info.BytesPerSector = (uint)Marshal.ReadInt32(pGeomEx, 20);
                    info.TotalSizeBytes = Marshal.ReadInt64(pGeomEx, 24);
                    return;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pGeomEx);
            }

            // Fallback to IOCTL_DISK_GET_DRIVE_GEOMETRY (0x70000)
            int geomSize = 24;
            IntPtr pGeom = Marshal.AllocHGlobal(geomSize);
            try
            {
                uint bytesReturned;
                bool ok = DeviceIoControl(
                    hDisk,
                    IOCTL_DISK_GET_DRIVE_GEOMETRY,
                    IntPtr.Zero,
                    0,
                    pGeom,
                    (uint)geomSize,
                    out bytesReturned,
                    IntPtr.Zero);

                if (ok && bytesReturned >= 24)
                {
                    info.Cylinders = Marshal.ReadInt64(pGeom, 0);
                    info.TracksPerCylinder = (uint)Marshal.ReadInt32(pGeom, 12);
                    info.SectorsPerTrack = (uint)Marshal.ReadInt32(pGeom, 16);
                    info.BytesPerSector = (uint)Marshal.ReadInt32(pGeom, 20);
                    info.TotalSizeBytes = info.Cylinders * info.TracksPerCylinder * info.SectorsPerTrack * info.BytesPerSector;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pGeom);
            }
        }

        private static void CheckLba0(SafeFileHandle hDisk, DiskInfo info)
        {
            byte[] sector0 = new byte[512];
            uint read;
            if (ReadFile(hDisk, sector0, 512, out read, IntPtr.Zero) && read == 512)
            {
                // Verify 0x55, 0xAA boot signature
                if (sector0[510] == 0x55 && sector0[511] == 0xAA)
                {
                    info.HasValidLba0Signature = true;

                    // Check partition 1 type byte at offset 0x1C2 (446 + 4)
                    byte part1Type = sector0[0x1C2];
                    if (part1Type == 0xEE)
                    {
                        info.HasProtectiveMbr = true;
                    }
                }
            }
        }

        private static void QueryDriveLayout(SafeFileHandle hDisk, DiskInfo info)
        {
            int bufSize = 4096;
            IntPtr pLayout = Marshal.AllocHGlobal(bufSize);

            try
            {
                uint bytesReturned = 0;
                bool ok = false;

                // Dynamically grow buffer as observed in WinToHDD decompilation
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    ok = DeviceIoControl(
                        hDisk,
                        IOCTL_DISK_GET_DRIVE_LAYOUT_EX,
                        IntPtr.Zero,
                        0,
                        pLayout,
                        (uint)bufSize,
                        out bytesReturned,
                        IntPtr.Zero);

                    if (ok)
                        break;

                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_INSUFFICIENT_BUFFER || err == ERROR_MORE_DATA)
                    {
                        bufSize *= 2;
                        Marshal.FreeHGlobal(pLayout);
                        pLayout = Marshal.AllocHGlobal(bufSize);
                    }
                    else
                    {
                        break;
                    }
                }

                if (!ok || bytesReturned < 48)
                    return;

                uint partitionStyle = (uint)Marshal.ReadInt32(pLayout, 0); // 0 = MBR, 1 = GPT
                uint partitionCount = (uint)Marshal.ReadInt32(pLayout, 4);

                info.IsGpt = (partitionStyle == 1);

                if (info.IsGpt)
                {
                    byte[] guidBytes = new byte[16];
                    Marshal.Copy(new IntPtr(pLayout.ToInt64() + 8), guidBytes, 0, 16);
                    info.GptDiskGuid = new Guid(guidBytes);
                }
                else
                {
                    info.MbrSignature = (uint)Marshal.ReadInt32(pLayout, 8);
                }

                int partitionEntryOffset = 48; // Standard 64-bit alignment for PartitionEntry[0]
                int partitionStructSize = 144;

                for (int i = 0; i < partitionCount; i++)
                {
                    int currentOffset = partitionEntryOffset + (i * partitionStructSize);
                    if (currentOffset + partitionStructSize > bytesReturned)
                        break;

                    uint partStyle = (uint)Marshal.ReadInt32(pLayout, currentOffset);
                    long startOffset = Marshal.ReadInt64(pLayout, currentOffset + 8);
                    long length = Marshal.ReadInt64(pLayout, currentOffset + 16);
                    int partNumber = Marshal.ReadInt32(pLayout, currentOffset + 24);

                    // Ignore zero-length unused table slots
                    if (length <= 0)
                        continue;

                    var p = new PartitionInfo
                    {
                        PartitionNumber = partNumber,
                        StartingOffset = startOffset,
                        PartitionLength = length,
                        IsGpt = (partStyle == 1)
                    };

                    if (p.IsGpt)
                    {
                        // GPT Union at currentOffset + 32
                        byte[] typeBytes = new byte[16];
                        Marshal.Copy(new IntPtr(pLayout.ToInt64() + currentOffset + 32), typeBytes, 0, 16);
                        p.GptTypeGuid = new Guid(typeBytes);

                        byte[] idBytes = new byte[16];
                        Marshal.Copy(new IntPtr(pLayout.ToInt64() + currentOffset + 48), idBytes, 0, 16);
                        p.GptIdGuid = new Guid(idBytes);

                        p.GptAttributes = (ulong)Marshal.ReadInt64(pLayout, currentOffset + 64);

                        // Partition Name (WCHAR[36] at currentOffset + 72)
                        IntPtr namePtr = new IntPtr(pLayout.ToInt64() + currentOffset + 72);
                        p.GptName = Marshal.PtrToStringUni(namePtr, 36).TrimEnd('\0');
                    }
                    else
                    {
                        // MBR Union at currentOffset + 32
                        p.MbrType = Marshal.ReadByte(pLayout, currentOffset + 32);
                        p.MbrBootable = (Marshal.ReadByte(pLayout, currentOffset + 33) != 0);
                    }

                    info.Partitions.Add(p);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pLayout);
            }
        }

        private static void CorrelateVolumes(DiskInfo disk, List<VolumeMapping> volumeMappings)
        {
            foreach (var vm in volumeMappings)
            {
                if (vm.DiskNumber != disk.DiskNumber)
                    continue;

                // Match partition by offset containment
                bool matched = false;
                foreach (var part in disk.Partitions)
                {
                    if (vm.StartingOffset >= part.StartingOffset &&
                        vm.StartingOffset < (part.StartingOffset + part.PartitionLength))
                    {
                        part.Volumes.Add(vm);
                        matched = true;
                        break;
                    }
                }

                if (!matched && disk.Partitions.Count > 0)
                {
                    // Fallback to first partition if only 1 exists
                    if (disk.Partitions.Count == 1)
                    {
                        disk.Partitions[0].Volumes.Add(vm);
                    }
                }
            }
        }

        #endregion

        #region Console Rendering Helpers

        private static void RenderDiskSummary(DiskInfo disk)
        {
            Console.ForegroundColor = ConsoleColor.White;
            string title = string.Format("DISCO FÍSICO #{0} : {1}", disk.DiskNumber, disk.DevicePath);
            Console.WriteLine(title);
            Console.WriteLine(new string('=', title.Length));
            Console.ResetColor();

            string modelDesc = string.Format("{0} {1}", disk.Vendor, disk.Product).Trim();
            if (string.IsNullOrEmpty(modelDesc))
                modelDesc = "Dispositivo de Armazenamento Genérico";

            Console.WriteLine("  * Modelo/Descrição : {0} (Rev: {1})", modelDesc, string.IsNullOrEmpty(disk.Revision) ? "N/A" : disk.Revision);
            if (!string.IsNullOrEmpty(disk.SerialNumber))
                Console.WriteLine("  * Número de Série  : {0}", disk.SerialNumber);
            Console.WriteLine("  * Barramento (Bus) : {0} | Removível: {1}", disk.BusType, disk.IsRemovable ? "SIM (USB/SD/Mídia)" : "NÃO (Fixo)");
            Console.WriteLine("  * Capacidade Total : {0} ({1:N0} bytes)", FormatBytes(disk.TotalSizeBytes), disk.TotalSizeBytes);
            Console.WriteLine("  * Geometria Fís.   : Setor: {0} bytes | Setores/Trilha: {1} | Trilhas/Cilindro: {2}",
                disk.BytesPerSector, disk.SectorsPerTrack, disk.TracksPerCylinder);

            if (disk.HasValidLba0Signature)
            {
                Console.Write("  * Assinatura MBR   : 0x55AA Válida");
                if (disk.HasProtectiveMbr)
                    Console.Write(" | Protective MBR (0xEE) Detectado");
                Console.WriteLine();
            }

            string tableStyle = disk.IsGpt ? "GPT (GUID Partition Table)" : "MBR (Master Boot Record)";
            Console.Write("  * Tabela Partições : ");
            PrintColored(tableStyle, ConsoleColor.Cyan, false);

            if (disk.IsGpt)
            {
                Console.WriteLine(" [GUID: {0}]", disk.GptDiskGuid);
            }
            else if (disk.MbrSignature != 0)
            {
                Console.WriteLine(" [Assinatura: 0x{0:X8}]", disk.MbrSignature);
            }
            else
            {
                Console.WriteLine();
            }

            if (!string.IsNullOrEmpty(disk.AccessWarning))
            {
                PrintColored("  ! AVISO: " + disk.AccessWarning, ConsoleColor.Yellow);
            }

            Console.WriteLine();

            if (disk.Partitions.Count == 0)
            {
                Console.WriteLine("    [Nenhuma partição identificada ou acesso restrito]");
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.DarkCyan;
                Console.WriteLine("    {0,-4} {1,-26} {2,-12} {3,-14} {4,-18} {5}",
                    "#", "Tipo de Partição", "Tamanho", "Offset Inicial", "Volume / Letra", "Detalhes / Rótulo");
                Console.WriteLine("    " + new string('-', 88));
                Console.ResetColor();

                foreach (var part in disk.Partitions)
                {
                    string volumesStr = "-";
                    string labelStr = "";

                    if (part.Volumes.Count > 0)
                    {
                        var vols = new List<string>();
                        var details = new List<string>();
                        foreach (var v in part.Volumes)
                        {
                            vols.Add(v.DriveLetter);
                            string det = string.Format("{0} [{1}] Livre: {2}/{3}",
                                string.IsNullOrEmpty(v.Label) ? "SemNome" : v.Label,
                                string.IsNullOrEmpty(v.FileSystem) ? "?" : v.FileSystem,
                                FormatBytes((long)v.FreeBytes),
                                FormatBytes((long)v.TotalBytes));
                            details.Add(det);
                        }
                        volumesStr = string.Join(", ", vols.ToArray());
                        labelStr = string.Join(" | ", details.ToArray());
                    }

                    if (part.IsGpt && !string.IsNullOrEmpty(part.GptName) && string.IsNullOrEmpty(labelStr))
                    {
                        labelStr = "Nome GPT: " + part.GptName;
                    }

                    if (!part.IsGpt && part.MbrBootable)
                    {
                        labelStr = "[BOOT ATIVA] " + labelStr;
                    }

                    Console.WriteLine("    {0,-4} {1,-26} {2,-12} {3,-14} {4,-18} {5}",
                        part.PartitionNumber,
                        part.GetFriendlyType(),
                        FormatBytes(part.PartitionLength),
                        FormatBytes(part.StartingOffset),
                        volumesStr,
                        labelStr);
                }
            }

            Console.WriteLine("\n");
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = { "B", "KB", "MB", "GB", "TB", "PB" };
            int i = 0;
            double dbl = bytes;
            while (dbl >= 1024.0 && i < units.Length - 1)
            {
                dbl /= 1024.0;
                i++;
            }
            return string.Format("{0:0.##} {1}", dbl, units[i]);
        }

        private static void PrintColored(string text, ConsoleColor color, bool newLine = true)
        {
            Console.ForegroundColor = color;
            if (newLine)
                Console.WriteLine(text);
            else
                Console.Write(text);
            Console.ResetColor();
        }

        #endregion
    }
}
