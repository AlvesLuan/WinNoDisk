// WinNoDisk - Native Win32 C++ Implementation (Read-Only Disk & Partition Inspector)
// Baseado no fluxo de engenharia reversa do WinToHDD (EnumDisk.cpp, DiskTypeWin32.cpp, DiskAndPartPublic.cpp)

#define UNICODE
#define _UNICODE
#include <windows.h>
#include <winioctl.h>
#include <stdio.h>
#include <vector>
#include <string>

#pragma comment(lib, "kernel32.lib")

// Estrutura para armazenar informações de volume
struct VolumeMapping {
    std::wstring driveLetter;
    DWORD diskNumber;
    LONGLONG startingOffset;
    LONGLONG extentLength;
    std::wstring label;
    std::wstring fileSystem;
    ULONGLONG totalBytes;
    ULONGLONG freeBytes;
};

// Conversão de BusType para texto legível
const wchar_t* GetBusTypeName(STORAGE_BUS_TYPE busType) {
    switch (busType) {
        case BusTypeScsi: return L"SCSI";
        case BusTypeAtapi: return L"ATAPI";
        case BusTypeAta: return L"ATA";
        case BusType1394: return L"1394 (FireWire)";
        case BusTypeSsa: return L"SSA";
        case BusTypeFibre: return L"Fibre Channel";
        case BusTypeUsb: return L"USB";
        case BusTypeRAID: return L"RAID";
        case BusTypeiScsi: return L"iSCSI";
        case BusTypeSas: return L"SAS";
        case BusTypeSata: return L"SATA";
        case BusTypeSd: return L"SD";
        case BusTypeMmc: return L"MMC";
        case BusTypeVirtual: return L"Virtual";
        case BusTypeFileBackedVirtual: return L"FileBackedVirtual";
        case BusTypeSpaces: return L"Storage Spaces";
        case BusTypeNvme: return L"NVMe";
        case BusTypeSCM: return L"SCM";
        case BusTypeUfs: return L"UFS";
        default: return L"Desconhecido";
    }
}

// Formatação amigável de bytes
void FormatBytes(LONGLONG bytes, wchar_t* outBuf, size_t bufSize) {
    if (bytes <= 0) {
        swprintf_s(outBuf, bufSize, L"0 B");
        return;
    }
    const wchar_t* units[] = { L"B", L"KB", L"MB", L"GB", L"TB", L"PB" };
    int i = 0;
    double dbl = (double)bytes;
    while (dbl >= 1024.0 && i < 5) {
        dbl /= 1024.0;
        i++;
    }
    swprintf_s(outBuf, bufSize, L"%.2f %s", dbl, units[i]);
}

// Mapeamento de volumes (IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS)
std::vector<VolumeMapping> DiscoverVolumes() {
    std::vector<VolumeMapping> mappings;
    DWORD drivesMask = GetLogicalDrives();

    for (int i = 0; i < 26; i++) {
        if (drivesMask & (1 << i)) {
            wchar_t letter[4] = { (wchar_t)(L'A' + i), L':', L'\\', L'\0' };
            wchar_t volDevice[16];
            swprintf_s(volDevice, L"\\\\.\\%c:", L'A' + i);

            HANDLE hVol = CreateFileW(volDevice, 0, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                      NULL, OPEN_EXISTING, 0, NULL);
            if (hVol != INVALID_HANDLE_VALUE) {
                BYTE buf[1024];
                DWORD bytesReturned = 0;
                if (DeviceIoControl(hVol, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS,
                                    NULL, 0, buf, sizeof(buf), &bytesReturned, NULL)) {
                    VOLUME_DISK_EXTENTS* vde = (VOLUME_DISK_EXTENTS*)buf;
                    for (DWORD e = 0; e < vde->NumberOfDiskExtents; e++) {
                        VolumeMapping vm;
                        vm.driveLetter = std::wstring(1, (wchar_t)(L'A' + i)) + L":";
                        vm.diskNumber = vde->Extents[e].DiskNumber;
                        vm.startingOffset = vde->Extents[e].StartingOffset.QuadPart;
                        vm.extentLength = vde->Extents[e].ExtentLength.QuadPart;

                        wchar_t volName[260] = {0};
                        wchar_t fsName[260] = {0};
                        if (GetVolumeInformationW(letter, volName, 260, NULL, NULL, NULL, fsName, 260)) {
                            vm.label = volName;
                            vm.fileSystem = fsName;
                        }

                        ULARGE_INTEGER freeBytes, totalBytes, totalFree;
                        if (GetDiskFreeSpaceExW(letter, &freeBytes, &totalBytes, &totalFree)) {
                            vm.totalBytes = totalBytes.QuadPart;
                            vm.freeBytes = freeBytes.QuadPart;
                        } else {
                            vm.totalBytes = 0;
                            vm.freeBytes = 0;
                        }

                        mappings.push_back(vm);
                    }
                }
                CloseHandle(hVol);
            }
        }
    }
    return mappings;
}

int wmain() {
    wprintf(L"===============================================================================\n");
    wprintf(L"   WinNoDisk - Inspetor Nativo C++ de Discos e Particoes v0.1\n");
    wprintf(L"   Engenharia Reversa & Implementacao Limpa (Fluxo WinToHDD)\n");
    wprintf(L"===============================================================================\n\n");

    std::vector<VolumeMapping> volumes = DiscoverVolumes();
    wprintf(L"Volumes mapeados no sistema: %zu\n\n", volumes.size());

    int disksFound = 0;

    for (int diskIndex = 0; diskIndex < 64; diskIndex++) {
        wchar_t devPath[64];
        swprintf_s(devPath, L"\\\\.\\PhysicalDrive%d", diskIndex);

        // 1. Abertura do dispositivo
        HANDLE hDisk = CreateFileW(devPath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                   NULL, OPEN_EXISTING, 0, NULL);
        bool restrictedAccess = false;
        if (hDisk == INVALID_HANDLE_VALUE) {
            if (GetLastError() == ERROR_ACCESS_DENIED) {
                // Fallback para acesso com direitos minimos de consulta
                hDisk = CreateFileW(devPath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                    NULL, OPEN_EXISTING, 0, NULL);
                restrictedAccess = true;
            } else {
                continue; // Disco nao existe
            }
        }

        if (hDisk == INVALID_HANDLE_VALUE)
            continue;

        disksFound++;
        wprintf(L"-------------------------------------------------------------------------------\n");
        wprintf(L"DISCO FISICO #%d : %s\n", diskIndex, devPath);
        wprintf(L"-------------------------------------------------------------------------------\n");

        // 2. IOCTL_STORAGE_QUERY_PROPERTY (0x2D1400)
        STORAGE_PROPERTY_QUERY query = {};
        query.PropertyId = StorageDeviceProperty;
        query.QueryType = PropertyStandardQuery;

        BYTE descBuf[4096] = {};
        DWORD bytesReturned = 0;
        if (DeviceIoControl(hDisk, IOCTL_STORAGE_QUERY_PROPERTY, &query, sizeof(query),
                            descBuf, sizeof(descBuf), &bytesReturned, NULL)) {
            STORAGE_DEVICE_DESCRIPTOR* desc = (STORAGE_DEVICE_DESCRIPTOR*)descBuf;
            const char* vendor = (desc->VendorIdOffset && desc->VendorIdOffset < bytesReturned) ?
                                 (const char*)(descBuf + desc->VendorIdOffset) : "";
            const char* product = (desc->ProductIdOffset && desc->ProductIdOffset < bytesReturned) ?
                                  (const char*)(descBuf + desc->ProductIdOffset) : "";
            const char* rev = (desc->ProductRevisionOffset && desc->ProductRevisionOffset < bytesReturned) ?
                              (const char*)(descBuf + desc->ProductRevisionOffset) : "";

            wprintf(L"  * Modelo/Descricao : %S %S (Rev: %S)\n", vendor, product, rev);
            wprintf(L"  * Barramento (Bus) : %s | Removivel: %s\n",
                    GetBusTypeName(desc->BusType), desc->RemovableMedia ? L"SIM" : L"NAO (Fixo)");
        }

        // 3. IOCTL_DISK_GET_DRIVE_GEOMETRY_EX (0x700A0)
        BYTE geomBuf[256] = {};
        LONGLONG totalDiskSize = 0;
        if (DeviceIoControl(hDisk, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, NULL, 0,
                            geomBuf, sizeof(geomBuf), &bytesReturned, NULL)) {
            DISK_GEOMETRY_EX* geomEx = (DISK_GEOMETRY_EX*)geomBuf;
            totalDiskSize = geomEx->DiskSize.QuadPart;
            wchar_t sizeStr[64];
            FormatBytes(totalDiskSize, sizeStr, 64);
            wprintf(L"  * Capacidade Total : %s (%lld bytes)\n", sizeStr, totalDiskSize);
            wprintf(L"  * Setor Fisico     : %u bytes\n", geomEx->Geometry.BytesPerSector);
        }

        if (restrictedAccess) {
            wprintf(L"  ! AVISO: Executando sem privilegios de Administrador (layout de particoes restrito).\n\n");
            CloseHandle(hDisk);
            continue;
        }

        // 4. Setor 0 (LBA 0 - MBR)
        BYTE sector0[512] = {};
        DWORD bytesRead = 0;
        if (ReadFile(hDisk, sector0, 512, &bytesRead, NULL) && bytesRead == 512) {
            if (sector0[510] == 0x55 && sector0[511] == 0xAA) {
                wprintf(L"  * Assinatura MBR   : 0x55AA Valida");
                if (sector0[0x1C2] == 0xEE) {
                    wprintf(L" | Protective MBR (0xEE) Detectado");
                }
                wprintf(L"\n");
            }
        }

        // 5. IOCTL_DISK_GET_DRIVE_LAYOUT_EX (0x70050)
        DWORD layoutBufSize = 4096;
        BYTE* layoutBuf = (BYTE*)malloc(layoutBufSize);
        BOOL layoutOk = FALSE;

        for (int attempt = 0; attempt < 5; attempt++) {
            if (DeviceIoControl(hDisk, IOCTL_DISK_GET_DRIVE_LAYOUT_EX, NULL, 0,
                                layoutBuf, layoutBufSize, &bytesReturned, NULL)) {
                layoutOk = TRUE;
                break;
            }
            if (GetLastError() == ERROR_INSUFFICIENT_BUFFER || GetLastError() == ERROR_MORE_DATA) {
                layoutBufSize *= 2;
                layoutBuf = (BYTE*)realloc(layoutBuf, layoutBufSize);
            } else {
                break;
            }
        }

        if (layoutOk && bytesReturned >= 48) {
            DRIVE_LAYOUT_INFORMATION_EX* layout = (DRIVE_LAYOUT_INFORMATION_EX*)layoutBuf;
            bool isGpt = (layout->PartitionStyle == PARTITION_STYLE_GPT);
            wprintf(L"  * Tabela Particoes : %s\n", isGpt ? L"GPT (GUID Partition Table)" : L"MBR (Master Boot Record)");

            wprintf(L"\n    %-4s %-26s %-12s %-14s %-16s %s\n",
                    L"#", L"Tipo", L"Tamanho", L"Offset", L"Volume", L"Detalhes");
            wprintf(L"    ----------------------------------------------------------------------------------------\n");

            for (DWORD p = 0; p < layout->PartitionCount; p++) {
                PARTITION_INFORMATION_EX* part = &layout->PartitionEntry[p];
                if (part->PartitionLength.QuadPart <= 0) continue;

                wchar_t sizeStr[32], offsetStr[32];
                FormatBytes(part->PartitionLength.QuadPart, sizeStr, 32);
                FormatBytes(part->StartingOffset.QuadPart, offsetStr, 32);

                std::wstring partTypeName = L"Dados / Desconhecido";
                std::wstring volumeStr = L"-";
                std::wstring details = L"";

                if (isGpt) {
                    wchar_t guidStr[64];
                    StringFromGUID2(part->Gpt.PartitionType, guidStr, 64);
                    if (_wcsicmp(guidStr, L"{C12A7328-F81F-11D2-BA4B-00A0C93EC93B}") == 0)
                        partTypeName = L"EFI System (ESP)";
                    else if (_wcsicmp(guidStr, L"{EBD0A0A2-B9E5-4433-87C0-68B6B72699C7}") == 0)
                        partTypeName = L"Basic Data (Dados)";
                    else if (_wcsicmp(guidStr, L"{E3C9E310-0B5C-4DB8-817D-F92DF029EC1E}") == 0)
                        partTypeName = L"Microsoft Reserved (MSR)";
                    else if (_wcsicmp(guidStr, L"{DE94BBA4-06D1-4D40-A16A-BFD50179D6AC}") == 0)
                        partTypeName = L"Windows Recovery (WinRE)";

                    if (wcslen(part->Gpt.Name) > 0)
                        details = part->Gpt.Name;
                } else {
                    if (part->Mbr.PartitionType == 0x07) partTypeName = L"NTFS / exFAT (0x07)";
                    else if (part->Mbr.PartitionType == 0x0B || part->Mbr.PartitionType == 0x0C) partTypeName = L"FAT32";
                    if (part->Mbr.BootIndicator) details = L"[BOOT ATIVA]";
                }

                // Correlacao com volumes
                for (const auto& vm : volumes) {
                    if (vm.diskNumber == (DWORD)diskIndex) {
                        if (vm.startingOffset >= part->StartingOffset.QuadPart &&
                            vm.startingOffset < (part->StartingOffset.QuadPart + part->PartitionLength.QuadPart)) {
                            volumeStr = vm.driveLetter;
                            wchar_t freeStr[32], totalStr[32];
                            FormatBytes(vm.freeBytes, freeStr, 32);
                            FormatBytes(vm.totalBytes, totalStr, 32);
                            wchar_t detBuf[256];
                            swprintf_s(detBuf, L"%s [%s] Livre: %s/%s",
                                       vm.label.c_str(), vm.fileSystem.c_str(), freeStr, totalStr);
                            details = detBuf;
                            break;
                        }
                    }
                }

                wprintf(L"    %-4u %-26s %-12s %-14s %-16s %s\n",
                        part->PartitionNumber, partTypeName.c_str(), sizeStr, offsetStr,
                        volumeStr.c_str(), details.c_str());
            }
        }
        free(layoutBuf);
        CloseHandle(hDisk);
        wprintf(L"\n");
    }

    wprintf(L"Total de discos fisicos encontrados: %d\n", disksFound);
    return 0;
}
