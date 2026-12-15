# WinNoDisk - Inspetor e Gerenciador de Discos e Partições

**WinNoDisk** é uma implementação limpa e autônoma desenvolvida a partir da engenharia reversa do fluxo de detecção de discos e partições do **WinToHDD** (analisado via Ghidra/REA).

O projeto disponibiliza duas versões prontas para uso:
1. **Aplicativo Principal (`WinNoDisk.exe`):** Interface visual moderna (Dark Theme) com mapa interativo proporcional de partições (estilo `CDiskLayoutCtrl` do WinToHDD / Gerenciador de Discos), seletor de discos com detecção de barramento (NVMe, SATA, USB), grade detalhada, assistente de reinstalação PreOS e botão de elevação UAC.
2. **Utilitário de Terminal (`WinNoDisk-Terminal.exe`):** Utilitário complementar rápido de linha de comando para diagnósticos, scripts e automação.

---

## 🖥️ Como Testar Agora Mesmo

Ambos os programas já estão compilados e prontos para teste na pasta:
📂 `C:\Users\Luan\.gemini\antigravity-ide\scratch\WinNoDisk\`

### Opção 1: Aplicativo Principal (Interface Gráfica)
Basta dar um duplo clique ou executar pelo terminal:
```cmd
WinNoDisk.exe
```
* **O que você verá:**
  - Seletor suspenso com todos os discos físicos encontrados.
  - Cartão de detalhes do disco (Fabricante, Modelo, Barramento NVMe/SATA/USB, Capacidade em GB/bytes, Setor físico, MBR/GPT).
  - **Barra Visual Proporcional de Partições:** Partições coloridas por tipo (Verde = EFI/ESP, Laranja = MSR, Azul = Dados/Windows C:, Roxo = WinRE Recovery). Passe o mouse para ver o balão explicativo ou clique para focar na tabela.
  - Tabela completa de partições com offsets, tamanhos, sistemas de arquivos, letras de unidade mapeadas e espaço livre.
  - Assistente completo de reinstalação autônoma do Windows (PreOS Ramdisk ou implantação direta).
  - Botão de elevação UAC ("Executar como Administrador") caso seja aberto como usuário comum.

### Opção 2: Linha de Comando (CLI)
Abra o prompt como Administrador e execute:
```cmd
WinNoDisk-Terminal.exe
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

## 💿 Funcionalidades do Instalador Autônomo

O WinNoDisk possui agora a aba **"💿 Reinstalar Windows (PreOS)"** com assistente em 3 etapas:

1. **Seleção e Inspeção de Imagem (ISO / WIM / ESD):**
   - Monta a ISO e extrai automaticamente a lista de edições (Home, Pro, Enterprise), arquitetura e tamanho via DISM.
2. **Seleção de Disco e Partições de Destino:**
   - Detecta automaticamente se o destino é o disco `C:` atual (modo PreOS Ramdisk) ou um disco secundário (modo Implantação Direta).
   - Suporte à preservação de arquivos em `Windows.old` ou instalação limpa.
3. **⚠️ Botão "Limpar HD" com Confirmação Tripla de Segurança:**
   - Permite zerar completamente um disco secundário selecionado sem precisar usar pendrive ou o Gerenciador de Discos (`diskmgmt.msc`).
   - **Proteção do Sistema Operacional:** O WinNoDisk bloqueia automaticamente e de forma irrecusável qualquer tentativa de limpar o disco que contém o Windows ativo (`C:`).
   - **Confirmação Tripla Modal:** Exige 3 janelas de diálogo consecutivas e independentes (cada janela fecha antes da próxima abrir):
     1. *Aviso Extremo:* Detalhes do disco, capacidade e perda total de partições.
     2. *Perda Irreversível:* Alerta crítico em vermelho confirmando que os dados não poderão ser recuperados.
     3. *Confirmação Definitiva:* Confirmação final para disparar o comando.
   - **Preparação Automática para Windows:** Executa o `diskpart` com `clean`, converte para `GPT`, cria a partição `EFI` (100MB FAT32), `MSR` (16MB) e `Primary` (NTFS com letra atribuída), deixando o disco 100% pronto para a instalação imediata!

4. **⚙️ Botão "Converter MBR/GPT":**
   - Disponível tanto no **Inspetor de Discos** quanto na **Etapa 2 do Instalador** (ao lado de Limpar HD).
   - **Conversão Inteligente Bidirecional:**
     - Se o disco for **MBR**, sugere conversão para **GPT** (padrão moderno UEFI, suporte a discos > 2 TB e até 128 partições).
     - Se o disco for **GPT**, sugere conversão para **MBR** (padrão legado BIOS, até 2 TB e 4 partições primárias).
   - **Proteção do Sistema e Suporte a MBR2GPT:**
     - Se o disco for o sistema ativo (`C:`) em GPT: bloqueia a conversão para MBR para evitar que o Windows deixe de inicializar.
     - Se o disco for o sistema ativo (`C:`) em MBR: oferece a conversão **não-destrutiva oficial via `mbr2gpt.exe /convert /disk:X /allowFullOS`**, permitindo migrar de BIOS Legado para UEFI sem formatar.
   - **Opção de Particionamento Automático (Discos Secundários):**
     - Permite escolher entre apenas converter a tabela (deixando espaço não-alocado) ou já criar a partição pronta formatada:
       - No padrão **GPT**: cria partição `EFI` (100MB FAT32) + `MSR` (16MB) + `Primary` (NTFS) com letra atribuída.
       - No padrão **MBR**: cria partição `Primary` (NTFS), marca como **Ativa/Bootável** e atribui letra de unidade.

---

## 🔒 Segurança e Integridade
- **Execução Obrigatória como Administrador:** Ambos os executáveis (`WinNoDisk.exe` e `WinNoDisk-Terminal.exe`) possuem o manifesto de aplicação incorporado (`src/app.manifest`) com `requestedExecutionLevel level="requireAdministrator"`. O Windows exibe nativamente o ícone de escudo do UAC e solicita elevação ao abrir. Se executado por atalhos ou scripts não-elevados, o método `Main()` intercepta e dispara automaticamente a elevação UAC (`runas`), impedindo a execução sem privilégios administrativos.
- A aba **🔍 Inspetor de Discos** opera em modo **somente-leitura** para auditoria.
- A limpeza de disco é estritamente restrita a discos secundários e exige **confirmação tripla** sequencial.
- A conversão de tabela de partição possui verificação de integridade, bloqueio do sistema ativo GPT e integração com a ferramenta oficial **MBR2GPT**.
- O disco do sistema ativo (`C:`) possui trava lógica inviolável de proteção contra formatação e corrupção acidental.

---

## Code signing policy

> **Status:** as versões atuais **ainda não são assinadas**. O projeto pretende se inscrever no programa gratuito da SignPath Foundation, e esta seção descreve como a assinatura vai funcionar se ele for aprovado.
>
> *Current releases are **not signed yet**. The project intends to apply to the SignPath Foundation program; this section describes the policy that will apply if it is accepted.*

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- **Origem dos arquivos / Build origin:** os executáveis das [Releases](https://github.com/AlvesLuan/WinNoDisk/releases) são compilados pelo [GitHub Actions](https://github.com/AlvesLuan/WinNoDisk/actions) a partir do código público deste repositório. *Release binaries are built by GitHub Actions from the public source code in this repository.*
- **Autor, revisor e aprovador / Author, reviewer and approver:** [AlvesLuan](https://github.com/AlvesLuan). Cada versão precisa de aprovação manual antes de ser assinada. *Every release requires manual approval before signing.*
- **Privacidade / Privacy:** o WinNoDisk não coleta nem envia dados. *This program will not transfer any information to other networked systems.*
- **Alterações no sistema / System changes:** o programa pode apagar discos, mudar partições e alterar a inicialização do Windows, sempre depois de pedir confirmação. *This program can erase disks, change partitions and modify the Windows boot configuration, always after asking for confirmation.*
