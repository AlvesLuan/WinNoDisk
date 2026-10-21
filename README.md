# WinNoDisk - Inspetor e Gerenciador de Discos e Partições

**WinNoDisk** é uma implementação limpa e autônoma desenvolvida a partir da engenharia reversa do fluxo de detecção de discos e partições do **WinToHDD** (analisado via Ghidra/REA).

O projeto disponibiliza duas versões prontas para uso:
1. **Versão Gráfica (`WinNoDiskGUI.exe`):** Interface visual moderna (Dark Theme) com mapa interativo proporcional de partições (estilo `CDiskLayoutCtrl` do WinToHDD / Gerenciador de Discos), seletor de discos com detecção de barramento (NVMe, SATA, USB), grade detalhada e botão de elevação UAC.
2. **Versão Terminal (`WinNoDisk.exe`):** Utilitário rápido de linha de comando para diagnósticos, scripts e automação.

---

## 🖥️ Como Testar Agora Mesmo

Ambos os programas já estão compilados e prontos para teste na pasta:
📂 `C:\Users\Luan\.gemini\antigravity-ide\scratch\WinNoDisk\`

### Opção 1: Interface Gráfica (GUI)
Basta dar um duplo clique ou executar pelo terminal:
```cmd
WinNoDiskGUI.exe
```
* **O que você verá:**
  - Seletor suspenso com todos os discos físicos encontrados.
  - Cartão de detalhes do disco (Fabricante, Modelo, Barramento NVMe/SATA/USB, Capacidade em GB/bytes, Setor físico, MBR/GPT).
  - **Barra Visual Proporcional de Partições:** Partições coloridas por tipo (Verde = EFI/ESP, Laranja = MSR, Azul = Dados/Windows C:, Roxo = WinRE Recovery). Passe o mouse para ver o balão explicativo ou clique para focar na tabela.
  - Tabela completa de partições com offsets, tamanhos, sistemas de arquivos, letras de unidade mapeadas e espaço livre.
  - Botão de elevação UAC ("Executar como Administrador") caso seja aberto como usuário comum.

### Opção 2: Linha de Comando (CLI)
```cmd
WinNoDisk.exe
```

---

## 🛠️ Arquitetura do Fluxo de Detecção

O programa implementa fielmente o fluxo de baixo nível do WinToHDD:

1. **Enumeração de Volumes Lógicos:**
   - Itera as unidades do sistema (`GetDrives()`).
   - Abre o volume via `CreateFileW` (`\\.\C:`) com acesso de consulta (`0`).
   - Dispara `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` (`0x00560000`).
   - Mapeia o número do disco físico (`DiskNumber`), offset inicial e tamanho em bytes de cada volume.
2. **Varredura de Discos Físicos (0 a 63):**
   - Tenta abrir `\\.\PhysicalDrive%d` via `CreateFileW`.
3. **Propriedades de Barramento e Dispositivo:**
   - Dispara `IOCTL_STORAGE_QUERY_PROPERTY` (`0x002D1400`) para obter o `STORAGE_DEVICE_DESCRIPTOR`.
   - Identifica o `BusType` (NVMe, SATA, USB, SCSI, ATA, etc.) e a flag `RemovableMedia`.
   - Lê fabricante (`VendorId`), modelo (`ProductId`), revisão de firmware e número de série.
4. **Geometria e Capacidade Física:**
   - Envia `IOCTL_DISK_GET_DRIVE_GEOMETRY_EX` (`0x000700A0`) ou fallback para `IOCTL_DISK_GET_DRIVE_GEOMETRY` (`0x00070000`).
   - Obtém tamanho total em bytes, tamanho do setor (512B / 4096B), setores por trilha e cilindros.
5. **Setor de Boot (LBA 0):**
   - Lê os 512 bytes iniciais para validar a assinatura `0x55, 0xAA`.
   - Valida se a primeira partição possui o identificador `0xEE` (indicador de Protective MBR de discos GPT).
6. **Leitura da Tabela de Partições:**
   - Envia `IOCTL_DISK_GET_DRIVE_LAYOUT_EX` (`0x00070050`) com redimensionamento dinâmico de buffer (`ERROR_INSUFFICIENT_BUFFER`).
   - Distingue discos **GPT** (`PartitionStyle == 1`) de **MBR** (`PartitionStyle == 0`).
   - Mapeia GUIDs conhecidos de partição (ESP, MSR, WinRE, Dados Básicos).
7. **Correlação Volume -> Partição:**
   - Cruza os offsets dos volumes com as partições físicas detectadas.

---

## 🔨 Como Recompilar

Nenhum software externo ou SDK pesado precisa ser instalado; o Windows já inclui o compilador C# nativo (`csc.exe` do .NET Framework 4.8).

Para recompilar ambas as versões:
```cmd
build.bat
```

---

## 🔒 Segurança Garantida
Os binários operam **100% em modo somente-leitura**. Nenhuma chamada de escrita (`WriteFile`), alteração de setor, modificação de MBR/GPT ou formatação de volume é executada.
