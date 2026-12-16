using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("WinNoDisk")]
[assembly: AssemblyDescription("Instala e reinstala o Windows sem pendrive")]

namespace WinNoDisk
{
    public class WinNoDiskForm : Form
    {
        #region Win32 P/Invoke & IOCTLs

        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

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

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFirmwareType(out int firmwareType);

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

        #region Models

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

            public Color GetCategoryColor()
            {
                if (IsGpt)
                {
                    string guid = GptTypeGuid.ToString().ToLowerInvariant();
                    if (guid == "c12a7328-f81f-11d2-ba4b-00a0c93ec93b") return Color.FromArgb(46, 204, 113); // EFI (Verde)
                    if (guid.StartsWith("e3c9e310") || guid.StartsWith("e3c9e316")) return Color.FromArgb(243, 156, 18); // MSR (Laranja)
                    if (guid == "de94bba4-06d1-4d40-a16a-bfd50179d6ac") return Color.FromArgb(155, 89, 182); // WinRE (Roxo)
                    if (guid == "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7") return Color.FromArgb(52, 152, 219); // Dados (Azul)
                    return Color.FromArgb(52, 73, 94);
                }
                else
                {
                    if (MbrBootable) return Color.FromArgb(46, 204, 113);
                    if (MbrType == 0x07) return Color.FromArgb(52, 152, 219);
                    if (MbrType == 0x0B || MbrType == 0x0C) return Color.FromArgb(26, 188, 156);
                    if (MbrType == 0x27) return Color.FromArgb(155, 89, 182);
                    return Color.FromArgb(52, 73, 94);
                }
            }

            public string GetFriendlyType()
            {
                if (IsGpt)
                {
                    string guid = GptTypeGuid.ToString().ToLowerInvariant();
                    switch (guid)
                    {
                        case "c12a7328-f81f-11d2-ba4b-00a0c93ec93b": return "EFI System (ESP)";
                        case "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7": return "Basic Data (Dados)";
                        case "de94bba4-06d1-4d40-a16a-bfd50179d6ac": return "Windows Recovery (WinRE)";
                        default:
                            if (guid.StartsWith("e3c9e310") || guid.StartsWith("e3c9e316")) return "Microsoft Reserved (MSR)";
                            return "GPT: " + GptTypeGuid.ToString();
                    }
                }
                else
                {
                    switch (MbrType)
                    {
                        case 0x07: return "NTFS / exFAT (0x07)";
                        case 0x0B: return "FAT32 CHS (0x0B)";
                        case 0x0C: return "FAT32 LBA (0x0C)";
                        case 0x27: return "WinRE Recovery (0x27)";
                        case 0xEE: return "GPT Protective MBR";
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
            public bool IsGpt { get; set; }
            public Guid GptDiskGuid { get; set; }
            public uint MbrSignature { get; set; }
            public string AccessWarning { get; set; }
            public List<PartitionInfo> Partitions { get; set; }

            public DiskInfo()
            {
                Partitions = new List<PartitionInfo>();
            }

            public override string ToString()
            {
                string name = string.Format("{0} {1}", Vendor, Product).Trim();
                if (string.IsNullOrEmpty(name)) name = "Dispositivo de Armazenamento";
                return string.Format("Disco {0}: {1} ({2}) [{3}]", DiskNumber, name, FormatBytes(TotalSizeBytes), BusType);
            }
        }

        public class WindowsEdition
        {
            public int Index { get; set; }
            public string Name { get; set; }
            public string Description { get; set; }
            public string Architecture { get; set; }
            public long SizeBytes { get; set; }

            public override string ToString()
            {
                string arch = string.IsNullOrEmpty(Architecture) ? "" : (" [" + Architecture + "]");
                string sz = SizeBytes > 0 ? (" - " + FormatBytes(SizeBytes)) : "";
                return string.Format("Índice {0}: {1}{2}{3}", Index, Name, arch, sz);
            }
        }

        #endregion

        #region Partition Bar Custom Control

        public class PartitionBarControl : Control
        {
            private DiskInfo _currentDisk;
            private PartitionInfo _hoveredPart;
            private PartitionInfo _selectedPart;
            private readonly ToolTip _toolTip;

            public event Action<PartitionInfo> PartitionSelected;

            public PartitionBarControl()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.UserPaint |
                         ControlStyles.ResizeRedraw, true);

                Height = 85;
                _toolTip = new ToolTip();
            }

            public void SetDisk(DiskInfo disk)
            {
                _currentDisk = disk;
                _selectedPart = null;
                _hoveredPart = null;
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                var part = HitTest(e.X);
                if (part != _hoveredPart)
                {
                    _hoveredPart = part;
                    Invalidate();

                    if (_hoveredPart != null)
                    {
                        string vol = "-";
                        if (_hoveredPart.Volumes.Count > 0)
                            vol = _hoveredPart.Volumes[0].DriveLetter;
                        _toolTip.SetToolTip(this, string.Format("#{0} {1}\nTamanho: {2}\nUnidade: {3}",
                            _hoveredPart.PartitionNumber, _hoveredPart.GetFriendlyType(),
                            FormatBytes(_hoveredPart.PartitionLength), vol));
                    }
                    else
                    {
                        _toolTip.Hide(this);
                    }
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                _hoveredPart = null;
                _toolTip.Hide(this);
                Invalidate();
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                var part = HitTest(e.X);
                _selectedPart = part;
                Invalidate();

                if (PartitionSelected != null)
                    PartitionSelected(_selectedPart);
            }

            private PartitionInfo HitTest(int x)
            {
                if (_currentDisk == null) return null;

                int[] widths = GetPartitionWidths();
                int currentX = 4;
                for (int i = 0; i < widths.Length; i++)
                {
                    if (x >= currentX && x <= currentX + widths[i])
                        return _currentDisk.Partitions[i];
                    currentX += widths[i] + 2;
                }
                return null;
            }

            // Larguras proporcionais ao tamanho, com um mínimo legível. O espaço das partições pequenas
            // sai das grandes, para que todas caibam na barra.
            private int[] GetPartitionWidths()
            {
                var parts = _currentDisk.Partitions;
                var widths = new int[parts.Count];
                if (parts.Count == 0) return widths;

                int available = Math.Max(parts.Count, Width - 8 - 2 * (parts.Count - 1));
                int min = Math.Min(35, available / parts.Count);
                double totalSize = 0;
                foreach (var part in parts) totalSize += part.PartitionLength;
                totalSize = Math.Max(1, Math.Max(totalSize, _currentDisk.TotalSizeBytes)); // o tamanho do disco pode vir zerado

                int used = 0;
                for (int i = 0; i < widths.Length; i++)
                {
                    widths[i] = Math.Max(min, (int)(parts[i].PartitionLength / totalSize * available));
                    used += widths[i];
                }

                // Encolhe as maiores, na proporção do que têm acima do mínimo
                int excess = used - available;
                if (excess > 0)
                {
                    double shrinkable = used - (double)min * widths.Length;
                    for (int i = 0; i < widths.Length; i++)
                        widths[i] -= Math.Min(widths[i] - min, (int)Math.Ceiling(excess * (widths[i] - min) / shrinkable));
                }
                return widths;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                g.Clear(Color.FromArgb(24, 24, 37));

                if (_currentDisk == null)
                {
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    using (var brush = new SolidBrush(Color.FromArgb(140, 140, 170)))
                    {
                        g.DrawString("Selecione um disco para visualizar o layout", Font, brush, ClientRectangle, sf);
                    }
                    return;
                }

                if (_currentDisk.Partitions.Count == 0)
                {
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    using (var brush = new SolidBrush(Color.FromArgb(231, 76, 60)))
                    {
                        g.DrawString("Nenhuma partição identificada ou acesso restrito.", Font, brush, ClientRectangle, sf);
                    }
                    return;
                }

                int[] widths = GetPartitionWidths();
                int currentX = 4;
                int barY = 4;
                int barH = Height - 8;

                for (int i = 0; i < _currentDisk.Partitions.Count; i++)
                {
                    var p = _currentDisk.Partitions[i];
                    int partW = widths[i];

                    var rect = new Rectangle(currentX, barY, partW, barH);
                    Color baseColor = p.GetCategoryColor();

                    if (p == _hoveredPart || p == _selectedPart)
                        baseColor = ControlPaint.Light(baseColor, 0.25f);

                    using (var b = new SolidBrush(baseColor))
                    {
                        g.FillRectangle(b, rect);
                    }

                    Color borderColor = (p == _selectedPart) ? Color.White : Color.FromArgb(40, 40, 60);
                    using (var pen = new Pen(borderColor, (p == _selectedPart) ? 2 : 1))
                    {
                        g.DrawRectangle(pen, rect);
                    }

                    if (partW >= 30)
                    {
                        string drive = (p.Volumes.Count > 0) ? p.Volumes[0].DriveLetter : "";
                        string label = !string.IsNullOrEmpty(drive) ? drive : ("#" + p.PartitionNumber);

                        using (var fontBold = new Font("Segoe UI", 9f, FontStyle.Bold))
                        using (var fontSmall = new Font("Segoe UI", 7.5f, FontStyle.Regular))
                        using (var textBrush = new SolidBrush(Color.White))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        {
                            var titleRect = new Rectangle(rect.X, rect.Y + 8, rect.Width, 20);
                            g.DrawString(label, fontBold, textBrush, titleRect, sf);

                            if (partW >= 55)
                            {
                                var subRect = new Rectangle(rect.X, rect.Y + 28, rect.Width, 18);
                                g.DrawString(FormatBytes(p.PartitionLength), fontSmall, textBrush, subRect, sf);
                            }

                            if (partW >= 80)
                            {
                                var typeRect = new Rectangle(rect.X, rect.Y + 46, rect.Width, 18);
                                string shortType = p.GetFriendlyType();
                                if (shortType.Contains("("))
                                    shortType = shortType.Substring(0, shortType.IndexOf('(')).Trim();
                                g.DrawString(shortType, fontSmall, textBrush, typeRect, sf);
                            }
                        }
                    }

                    currentX += partW + 2;
                }
            }
        }

        #endregion

        #region Controls Declaration

        private TabControl _tabControl;
        private TabPage _tabInspector;
        private TabPage _tabInstall;

        // Header controls
        private Label _lblAdminStatus;
        private Button _btnAdminElevate;

        // Tab Inspector controls
        private ComboBox _cbDisks;
        private Button _btnRefresh;
        private Button _btnCleanDiskInspector;
        private Button _btnConvertInspector;
        private PartitionBarControl _partitionBar;
        private ListView _lvPartitions;
        private Label _lblDiskDetails;
        private List<DiskInfo> _loadedDisks;
        private List<VolumeMapping> _volumeMappings;

        // Tab Install controls
        private TextBox _txtIsoPath;
        private Button _btnBrowseIso;
        private ComboBox _cbEditions;
        private Label _lblIsoInfo;
        private ComboBox _cbTargetDisks;
        private Button _btnCleanDisk;
        private Button _btnConvertDisk;
        private ComboBox _cbTargetSystemPart;
        private ComboBox _cbTargetEspPart;
        private CheckBox _chkKeepOldWindows;
        private Label _lblInstallModeInfo;
        private Button _btnStartInstall;
        private ProgressBar _pbProgress;
        private RichTextBox _rtbLog;

        private string _mountedIsoPath = null;
        private string _discoveredInstallWimPath = null;
        private string _discoveredBootWimPath = null;
        private string _discoveredBootSdiPath = null;
        private BackgroundWorker _installWorker;
        private bool _busy; // há uma operação em andamento: interface travada e fechamento bloqueado

        private class InstallParameters
        {
            public WindowsEdition Edition;
            public DiskInfo TargetDisk;
            public PartitionInfo TargetSystemPart;
            public PartitionInfo TargetEspPart;
            public string TargetDriveLetter;
            public bool IsCurrentSystemDrive;
            public bool KeepOld;
            public string InstallImagePath;
            public string BootWimPath;
            public string BootSdiPath;
        }

        #endregion

        public WinNoDiskForm()
        {
            InitializeComponent();
            LoadDiskData();

            _diskWatch = new System.Windows.Forms.Timer { Interval = 1500 };
            _diskWatch.Tick += (s, e) => RefreshDisksInBackground();
            FormClosed += (s, e) => _diskWatch.Stop();
        }

        #region Atualização automática da lista de discos

        private const int WM_DEVICECHANGE = 0x0219;
        private System.Windows.Forms.Timer _diskWatch;
        private bool _disksLoaded;  // só a primeira carga escolhe um disco sozinha
        private int _diskListStamp; // muda quando a lista é refeita ou uma operação começa: descarta leituras antigas

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

        // O Windows avisa quando algo é conectado ou removido, em várias mensagens seguidas: espera assentarem.
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_DEVICECHANGE && _diskWatch != null)
            {
                _diskWatch.Stop();
                _diskWatch.Start();
            }
        }

        // A lista não pode mudar durante uma operação, com uma confirmação aberta ou enquanto o usuário escolhe um item
        private bool CanRefreshDisks()
        {
            return !_busy && IsWindowEnabled(Handle)
                && !_cbDisks.DroppedDown && !_cbTargetDisks.DroppedDown
                && !_cbTargetSystemPart.DroppedDown && !_cbTargetEspPart.DroppedDown;
        }

        private void RefreshDisksInBackground()
        {
            if (!CanRefreshDisks()) return; // o timer continua ligado e tenta de novo
            _diskWatch.Stop();

            int stamp = _diskListStamp;
            var reader = new Thread(() =>
            {
                try
                {
                    var mappings = DiscoverVolumeMappings();
                    var disks = ScanPhysicalDisks(mappings);
                    BeginInvoke(new Action(() =>
                    {
                        if (stamp != _diskListStamp || !CanRefreshDisks()) { _diskWatch.Start(); return; }
                        if (GetDiskListSignature(disks) == GetDiskListSignature(_loadedDisks)) return;

                        foreach (var d in disks)
                            if (!_loadedDisks.Exists(o => IsSameDevice(o, d))) LogText("Disco conectado: " + d);
                        foreach (var d in _loadedDisks)
                            if (!disks.Exists(o => IsSameDevice(o, d))) LogText("Disco desconectado: " + d);
                        ShowDisks(mappings, disks);
                    }));
                }
                catch { } // janela fechada ou disco removido no meio da leitura; o próximo aviso refaz
            });
            reader.IsBackground = true;
            reader.Start();
        }

        private static string GetDiskListSignature(List<DiskInfo> disks)
        {
            var sb = new StringBuilder();
            foreach (var disk in disks)
            {
                sb.Append(disk.DiskNumber).Append('=').Append(GetDiskIdentity(disk));
                foreach (var part in disk.Partitions)
                    foreach (var vol in part.Volumes)
                        sb.Append('|').Append(part.PartitionNumber).Append(vol.DriveLetter);
                sb.Append('\n');
            }
            return sb.ToString();
        }

        #endregion

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Fechar no meio de uma instalação ou limpeza deixaria o disco pela metade
            if (_busy && e.CloseReason != CloseReason.TaskManagerClosing)
            {
                e.Cancel = true;
                base.OnFormClosing(e);
                if (e.CloseReason == CloseReason.UserClosing)
                    MessageBox.Show("Há uma operação em andamento. Aguarde o término antes de fechar o WinNoDisk.",
                        "Operação em Andamento", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Unmount ISO if mounted
            if (_mountedIsoPath != null)
            {
                DismountIso(_mountedIsoPath);
                _mountedIsoPath = null;
            }
            base.OnFormClosing(e);
        }

        private void InitializeComponent()
        {
            Text = "WinNoDisk " + Application.ProductVersion + " - Inspetor e Instalador Autônomo de Windows";
            ClientSize = new Size(984, 740);
            MinimumSize = new Size(960, 480);
            StartPosition = FormStartPosition.CenterScreen;
            using (Stream icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("WinNoDisk.ico"))
            {
                if (icon != null) Icon = new Icon(icon);
            }
            BackColor = Color.FromArgb(30, 30, 46);
            ForeColor = Color.FromArgb(220, 220, 245);
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            // 1. Top Header
            var headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 65,
                BackColor = Color.FromArgb(24, 24, 37),
                Padding = new Padding(15, 10, 15, 10)
            };

            var lblTitle = new Label
            {
                Text = "WinNoDisk",
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 210, 255),
                AutoSize = true,
                Location = new Point(15, 8)
            };

            var lblSubtitle = new Label
            {
                Text = "Instalação e Reinstalação de Windows sem Pendrive (PreOS / Ramdisk)",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(160, 160, 190),
                AutoSize = true,
                Location = new Point(17, 38)
            };

            _lblAdminStatus = new Label
            {
                AutoSize = true,
                Location = new Point(500, 22),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };

            _btnAdminElevate = new Button
            {
                Text = "Executar como Administrador",
                Size = new Size(210, 32),
                Location = new Point(720, 16),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(230, 126, 34),
                ForeColor = Color.White,
                Cursor = Cursors.Hand,
                Visible = false
            };
            _btnAdminElevate.FlatAppearance.BorderSize = 0;
            _btnAdminElevate.Click += (s, e) => RestartAsAdmin();

            headerPanel.Controls.Add(lblTitle);
            headerPanel.Controls.Add(lblSubtitle);
            headerPanel.Controls.Add(_lblAdminStatus);
            headerPanel.Controls.Add(_btnAdminElevate);
            Controls.Add(headerPanel);

            // 2. Tab Control
            _tabControl = new TabControl
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10f, FontStyle.Regular),
                Padding = new Point(16, 8)
            };
            Controls.Add(_tabControl);
            _tabControl.BringToFront(); // o cabeçalho reserva seu espaço primeiro; as abas ocupam só o que sobra

            _tabInstall = new TabPage("💿 Reinstalar Windows (PreOS)");
            _tabInstall.BackColor = Color.FromArgb(30, 30, 46);
            _tabInstall.Padding = new Padding(15);
            _tabControl.TabPages.Add(_tabInstall);

            _tabInspector = new TabPage("🔍 Inspetor de Discos");
            _tabInspector.BackColor = Color.FromArgb(30, 30, 46);
            _tabInspector.Padding = new Padding(15);
            _tabControl.TabPages.Add(_tabInspector);

            // Tamanho para o qual as abas foram desenhadas: as âncoras dos controles são calculadas a partir dele
            _tabInspector.Size = new Size(890, 570);
            _tabInstall.Size = new Size(910, 620);
            _tabInstall.AutoScroll = true; // telas baixas

            SetupInspectorTab();
            SetupInstallTab();

            UpdateAdminStatus();
        }

        private void UpdateAdminStatus()
        {
            bool isAdmin = IsRunningAsAdmin();
            if (isAdmin)
            {
                _lblAdminStatus.Text = "Privilégio: Administrador (Acesso Total)";
                _lblAdminStatus.ForeColor = Color.FromArgb(46, 204, 113);
                _btnAdminElevate.Visible = false;
            }
            else
            {
                _lblAdminStatus.Text = "Privilégio: Usuário Comum (Necessário Admin para Reinstalar)";
                _lblAdminStatus.ForeColor = Color.FromArgb(241, 196, 15);
                _btnAdminElevate.Visible = true;
            }
        }

        #region Setup Inspector Tab

        private void SetupInspectorTab()
        {
            var lblSelect = new Label
            {
                Text = "Disco Físico Selecionado:",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Location = new Point(15, 10),
                AutoSize = true
            };
            _tabInspector.Controls.Add(lblSelect);

            _cbDisks = new ComboBox
            {
                Location = new Point(15, 35),
                Width = 430,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(40, 40, 60),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 10f)
            };
            _cbDisks.SelectedIndexChanged += OnDiskSelectionChanged;
            _tabInspector.Controls.Add(_cbDisks);

            _btnRefresh = new Button
            {
                Text = "Recarregar",
                Size = new Size(100, 30),
                Location = new Point(455, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(52, 152, 219),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            _btnRefresh.FlatAppearance.BorderSize = 0;
            _btnRefresh.Click += (s, e) => LoadDiskData();
            _tabInspector.Controls.Add(_btnRefresh);

            _btnCleanDiskInspector = new Button
            {
                Text = "⚠️ Limpar HD",
                Size = new Size(125, 30),
                Location = new Point(565, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(192, 57, 43),
                ForeColor = Color.White,
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            _btnCleanDiskInspector.FlatAppearance.BorderSize = 0;
            _btnCleanDiskInspector.Click += (s, e) => CleanSelectedDisk(_cbDisks.SelectedItem as DiskInfo);
            _tabInspector.Controls.Add(_btnCleanDiskInspector);

            _btnConvertInspector = new Button
            {
                Text = "⚙️ Converter MBR/GPT",
                Size = new Size(165, 30),
                Location = new Point(700, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(142, 68, 173),
                ForeColor = Color.White,
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            _btnConvertInspector.FlatAppearance.BorderSize = 0;
            _btnConvertInspector.Click += (s, e) => ConvertSelectedDisk(_cbDisks.SelectedItem as DiskInfo);
            _tabInspector.Controls.Add(_btnConvertInspector);

            _lblDiskDetails = new Label
            {
                Location = new Point(15, 75),
                Width = 860,
                Height = 65,
                BackColor = Color.FromArgb(37, 37, 56),
                Padding = new Padding(10),
                Font = new Font("Segoe UI", 9f),
                ForeColor = Color.FromArgb(200, 200, 230),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _tabInspector.Controls.Add(_lblDiskDetails);

            var lblLayout = new Label
            {
                Text = "Mapa Visual do Layout das Partições:",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Location = new Point(15, 150),
                AutoSize = true
            };
            _tabInspector.Controls.Add(lblLayout);

            _partitionBar = new PartitionBarControl
            {
                Location = new Point(15, 175),
                Width = 860,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _partitionBar.PartitionSelected += (part) =>
            {
                if (part == null) return;
                for (int i = 0; i < _lvPartitions.Items.Count; i++)
                {
                    if (_lvPartitions.Items[i].Text == part.PartitionNumber.ToString())
                    {
                        _lvPartitions.Items[i].Selected = true;
                        _lvPartitions.Items[i].EnsureVisible();
                        break;
                    }
                }
            };
            _tabInspector.Controls.Add(_partitionBar);

            var lblGrid = new Label
            {
                Text = "Lista Detalhada de Partições:",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Location = new Point(15, 270),
                AutoSize = true
            };
            _tabInspector.Controls.Add(lblGrid);

            _lvPartitions = new ListView
            {
                Location = new Point(15, 295),
                Width = 860,
                Height = 260,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                BackColor = Color.FromArgb(24, 24, 37),
                ForeColor = Color.White,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            _lvPartitions.Columns.Add("#", 45);
            _lvPartitions.Columns.Add("Tipo de Partição", 190);
            _lvPartitions.Columns.Add("Tamanho", 100);
            _lvPartitions.Columns.Add("Offset Inicial", 110);
            _lvPartitions.Columns.Add("Volume / Letra", 110);
            _lvPartitions.Columns.Add("Espaço Livre", 120);
            _lvPartitions.Columns.Add("Sistema de Arquivos", 120);
            _lvPartitions.Columns.Add("Rótulo / Nome", 150);

            _tabInspector.Controls.Add(_lvPartitions);
        }

        #endregion

        #region Setup Install Tab

        private void SetupInstallTab()
        {
            int top = 10;

            // Step 1: ISO Selection Card
            var pnlStep1 = CreateCardPanel("1. Imagem de Origem (ISO / WIM / ESD)", top, 140);
            _tabInstall.Controls.Add(pnlStep1);

            var lblIso = new Label { Text = "Arquivo de Imagem do Windows (.iso, .wim, .esd):", Location = new Point(15, 30), AutoSize = true };
            pnlStep1.Controls.Add(lblIso);

            _txtIsoPath = new TextBox
            {
                Location = new Point(15, 52),
                Width = 720,
                BackColor = Color.FromArgb(40, 40, 60),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f),
                ReadOnly = true
            };
            pnlStep1.Controls.Add(_txtIsoPath);

            _btnBrowseIso = new Button
            {
                Text = "Procurar...",
                Location = new Point(745, 50),
                Size = new Size(110, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(52, 152, 219),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            _btnBrowseIso.FlatAppearance.BorderSize = 0;
            _btnBrowseIso.Click += OnBrowseIsoClicked;
            pnlStep1.Controls.Add(_btnBrowseIso);

            var lblEdition = new Label { Text = "Edição do Windows a Instalar:", Location = new Point(15, 90), AutoSize = true };
            pnlStep1.Controls.Add(lblEdition);

            _cbEditions = new ComboBox
            {
                Location = new Point(230, 87),
                Width = 505,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(40, 40, 60),
                ForeColor = Color.White
            };
            pnlStep1.Controls.Add(_cbEditions);

            _lblIsoInfo = new Label
            {
                Text = "Nenhuma imagem carregada.",
                Location = new Point(230, 115),
                AutoSize = true,
                ForeColor = Color.FromArgb(140, 140, 170),
                Font = new Font("Segoe UI", 8.5f)
            };
            pnlStep1.Controls.Add(_lblIsoInfo);

            top += 150;

            // Step 2: Destination Disk Card
            var pnlStep2 = CreateCardPanel("2. Disco e Partições de Destino", top, 190);
            _tabInstall.Controls.Add(pnlStep2);

            var lblTargetDisk = new Label { Text = "Disco Destino:", Location = new Point(15, 35), AutoSize = true };
            pnlStep2.Controls.Add(lblTargetDisk);

            _cbTargetDisks = new ComboBox
            {
                Location = new Point(180, 32),
                Width = 370,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(40, 40, 60),
                ForeColor = Color.White
            };
            _cbTargetDisks.SelectedIndexChanged += OnTargetDiskChanged;
            pnlStep2.Controls.Add(_cbTargetDisks);

            _btnCleanDisk = new Button
            {
                Text = "⚠️ Limpar HD",
                Location = new Point(560, 31),
                Size = new Size(135, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(192, 57, 43),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnCleanDisk.FlatAppearance.BorderSize = 0;
            _btnCleanDisk.Click += (s, e) => CleanSelectedDisk(_cbTargetDisks.SelectedItem as DiskInfo);
            pnlStep2.Controls.Add(_btnCleanDisk);

            _btnConvertDisk = new Button
            {
                Text = "⚙️ Converter MBR/GPT",
                Location = new Point(705, 31),
                Size = new Size(150, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(142, 68, 173),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnConvertDisk.FlatAppearance.BorderSize = 0;
            _btnConvertDisk.Click += (s, e) => ConvertSelectedDisk(_cbTargetDisks.SelectedItem as DiskInfo);
            pnlStep2.Controls.Add(_btnConvertDisk);

            var lblTargetSys = new Label { Text = "Partição do Windows (C:):", Location = new Point(15, 70), AutoSize = true };
            pnlStep2.Controls.Add(lblTargetSys);

            _cbTargetSystemPart = new ComboBox
            {
                Location = new Point(180, 67),
                Width = 675,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(40, 40, 60),
                ForeColor = Color.White,
                DisplayMember = "Value"
            };
            _cbTargetSystemPart.SelectedIndexChanged += OnTargetSystemPartChanged;
            pnlStep2.Controls.Add(_cbTargetSystemPart);

            var lblTargetEsp = new Label { Text = "Partição de Boot (ESP):", Location = new Point(15, 105), AutoSize = true };
            pnlStep2.Controls.Add(lblTargetEsp);

            _cbTargetEspPart = new ComboBox
            {
                Location = new Point(180, 102),
                Width = 675,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(40, 40, 60),
                ForeColor = Color.White,
                DisplayMember = "Value"
            };
            pnlStep2.Controls.Add(_cbTargetEspPart);

            _chkKeepOldWindows = new CheckBox
            {
                Text = "Preservar instalação anterior e arquivos pessoais em Windows.old (Recomendado)",
                Location = new Point(180, 132),
                Checked = true,
                AutoSize = true,
                ForeColor = Color.FromArgb(46, 204, 113)
            };
            pnlStep2.Controls.Add(_chkKeepOldWindows);

            _lblInstallModeInfo = new Label
            {
                Text = "Selecione o disco e a partição para visualizar o modo de instalação.",
                Location = new Point(180, 158),
                AutoSize = true,
                ForeColor = Color.FromArgb(0, 210, 255),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            pnlStep2.Controls.Add(_lblInstallModeInfo);

            top += 205;

            // Step 3: Action & Progress Card
            var pnlStep3 = CreateCardPanel("3. Execução e Preparação do PreOS", top, 240);
            _tabInstall.Controls.Add(pnlStep3);

            _btnStartInstall = new Button
            {
                Text = "🚀 Preparar PreOS e Reiniciar para Instalação",
                Location = new Point(15, 30),
                Size = new Size(840, 42),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(46, 204, 113),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnStartInstall.FlatAppearance.BorderSize = 0;
            _btnStartInstall.Click += OnStartInstallClicked;
            pnlStep3.Controls.Add(_btnStartInstall);

            _pbProgress = new ProgressBar
            {
                Location = new Point(15, 80),
                Size = new Size(840, 18),
                Style = ProgressBarStyle.Continuous
            };
            pnlStep3.Controls.Add(_pbProgress);

            _rtbLog = new RichTextBox
            {
                Location = new Point(15, 105),
                Size = new Size(840, 120),
                BackColor = Color.FromArgb(20, 20, 30),
                ForeColor = Color.FromArgb(180, 220, 255),
                Font = new Font("Consolas", 9f),
                ReadOnly = true,
                BorderStyle = BorderStyle.None
            };
            pnlStep3.Controls.Add(_rtbLog);
        }

        private Panel CreateCardPanel(string title, int top, int height)
        {
            var pnl = new Panel
            {
                Location = new Point(15, top),
                Width = 880,
                Height = height,
                BackColor = Color.FromArgb(37, 37, 56),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            var lblTitle = new Label
            {
                Text = title,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 210, 255),
                Location = new Point(10, 6),
                AutoSize = true
            };
            pnl.Controls.Add(lblTitle);
            return pnl;
        }

        #endregion

        #region Install Logic & PreOS Preparation

        private void OnBrowseIsoClicked(object sender, EventArgs e)
        {
            using (var ofd = new OpenFileDialog())
            {
                ofd.Filter = "Imagens do Windows (*.iso;*.wim;*.esd)|*.iso;*.wim;*.esd|Arquivos ISO (*.iso)|*.iso|Arquivos WIM/ESD (*.wim;*.esd)|*.wim;*.esd|Todos os Arquivos (*.*)|*.*";
                ofd.Title = "Selecione a Imagem do Windows (ISO, WIM ou ESD)";

                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    _txtIsoPath.Text = ofd.FileName;
                    LoadImageDetails(ofd.FileName);
                }
            }
        }

        private void LoadImageDetails(string imagePath)
        {
            // Esquece a imagem anterior por completo: nada dela pode ser usado com a nova.
            _cbEditions.Items.Clear();
            _discoveredInstallWimPath = null;
            _discoveredBootWimPath = null;
            _discoveredBootSdiPath = null;
            string previousIso = _mountedIsoPath;
            _mountedIsoPath = null;

            _lblIsoInfo.Text = "Analisando imagem...";
            _lblIsoInfo.ForeColor = Color.Yellow;
            SetBusy(true);

            new Thread(() =>
            {
                string installPath = null, bootWimPath = null, bootSdiPath = null, mountedIso = null;
                string error = null;
                var editions = new List<WindowsEdition>();

                try
                {
                    if (previousIso != null) DismountIso(previousIso);

                    string ext = Path.GetExtension(imagePath).ToLowerInvariant();
                    if (ext == ".iso")
                    {
                        mountedIso = imagePath;
                        string root = MountIso(imagePath);
                        if (string.IsNullOrEmpty(root))
                        {
                            error = "Erro ao montar arquivo ISO no Windows.";
                        }
                        else
                        {
                            installPath = FirstExistingFile(Path.Combine(root, "sources", "install.wim"), Path.Combine(root, "sources", "install.esd"));
                            bootWimPath = FirstExistingFile(Path.Combine(root, "sources", "boot.wim"));
                            bootSdiPath = FirstExistingFile(Path.Combine(root, "boot", "boot.sdi"));
                        }
                    }
                    else if (ext == ".wim" || ext == ".esd")
                    {
                        installPath = FirstExistingFile(imagePath);
                    }

                    if (installPath != null)
                        editions = QueryWimEditions(installPath);
                    else if (error == null)
                        error = "Não foi localizado install.wim ou install.esd na imagem selecionada.";
                }
                catch (Exception ex)
                {
                    error = "Erro ao analisar a imagem: " + ex.Message;
                }

                Invoke(new Action(() =>
                {
                    _mountedIsoPath = mountedIso;
                    SetBusy(false);

                    if (error != null)
                    {
                        _lblIsoInfo.Text = error;
                        _lblIsoInfo.ForeColor = Color.Red;
                        return;
                    }

                    _discoveredInstallWimPath = installPath;
                    _discoveredBootWimPath = bootWimPath;
                    _discoveredBootSdiPath = bootSdiPath;
                    foreach (var ed in editions)
                        _cbEditions.Items.Add(ed);

                    if (_cbEditions.Items.Count > 0)
                    {
                        _cbEditions.SelectedIndex = 0;
                        _lblIsoInfo.Text = string.Format("Detectadas {0} edições no arquivo de instalação.", _cbEditions.Items.Count);
                        _lblIsoInfo.ForeColor = Color.FromArgb(46, 204, 113);
                    }
                    else
                    {
                        _lblIsoInfo.Text = "Nenhuma edição pôde ser listada (Execute como Administrador se necessário).";
                        _lblIsoInfo.ForeColor = Color.Orange;
                    }
                }));
            }).Start();
        }

        private static string FirstExistingFile(params string[] paths)
        {
            foreach (string path in paths)
            {
                if (File.Exists(path)) return path;
            }
            return null;
        }

        // Só uma operação por vez: trava tudo que poderia mexer no disco ou na imagem em uso.
        private void SetBusy(bool busy)
        {
            _busy = busy;
            _diskListStamp++;
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
            Control[] controls =
            {
                _btnBrowseIso, _cbEditions, _cbTargetDisks, _cbTargetSystemPart, _cbTargetEspPart, _chkKeepOldWindows,
                _btnStartInstall, _btnCleanDisk, _btnConvertDisk,
                _cbDisks, _btnRefresh, _btnCleanDiskInspector, _btnConvertInspector
            };
            foreach (var control in controls)
                control.Enabled = !busy;
        }

        private string MountIso(string isoPath)
        {
            try
            {
                string safePath = isoPath.Replace("'", "''");
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = string.Format("-NoProfile -Command \"$img = Get-DiskImage -ImagePath '{0}' -ErrorAction SilentlyContinue; if (-not $img -or -not $img.Attached) {{ $img = Mount-DiskImage -ImagePath '{0}' -StorageType ISO -PassThru }}; ($img | Get-Volume).DriveLetter + ':'\"", safePath),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };

                using (var proc = Process.Start(psi))
                {
                    string output = proc.StandardOutput.ReadToEnd().Trim();
                    proc.WaitForExit();
                    if (!string.IsNullOrEmpty(output) && output.Length >= 2 && output.Contains(":"))
                    {
                        return output.Substring(0, 2) + "\\";
                    }
                }
            }
            catch { }
            return null;
        }

        private void DismountIso(string isoPath)
        {
            try
            {
                string safePath = isoPath.Replace("'", "''");
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = string.Format("-NoProfile -Command \"Dismount-DiskImage -ImagePath '{0}' -ErrorAction SilentlyContinue\"", safePath),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    proc.WaitForExit();
                }
            }
            catch { }
        }

        private List<WindowsEdition> QueryWimEditions(string wimPath)
        {
            var list = new List<WindowsEdition>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "dism.exe",
                    Arguments = string.Format("/English /Get-WimInfo /WimFile:\"{0}\"", wimPath),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.GetEncoding((int)GetOEMCP()),
                    CreateNoWindow = true
                };

                using (var proc = Process.Start(psi))
                {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit();

                    string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    WindowsEdition current = null;

                    foreach (var rawLine in lines)
                    {
                        string line = rawLine.Trim();
                        var matchIdx = Regex.Match(line, @"^(?:Index|Índice)\s*:\s*(\d+)", RegexOptions.IgnoreCase);
                        if (matchIdx.Success)
                        {
                            if (current != null && current.Index > 0)
                                list.Add(current);
                            current = new WindowsEdition { Index = int.Parse(matchIdx.Groups[1].Value) };
                            continue;
                        }

                        if (current != null)
                        {
                            var matchName = Regex.Match(line, @"^(?:Name|Nome)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                            if (matchName.Success) current.Name = matchName.Groups[1].Value.Trim();

                            var matchDesc = Regex.Match(line, @"^(?:Description|Descrição)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                            if (matchDesc.Success) current.Description = matchDesc.Groups[1].Value.Trim();

                            var matchSize = Regex.Match(line, @"^(?:Size|Tamanho)\s*:\s*([\d\.,\s]+)", RegexOptions.IgnoreCase);
                            if (matchSize.Success)
                            {
                                string cleanNum = Regex.Replace(matchSize.Groups[1].Value, @"[^\d]", "");
                                long s;
                                if (long.TryParse(cleanNum, out s)) current.SizeBytes = s;
                            }

                            var matchArch = Regex.Match(line, @"^(?:Architecture|Arquitetura)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                            if (matchArch.Success) current.Architecture = matchArch.Groups[1].Value.Trim();
                        }
                    }

                    if (current != null && current.Index > 0)
                        list.Add(current);
                }
            }
            catch { }
            return list;
        }

        private void OnTargetDiskChanged(object sender, EventArgs e)
        {
            var disk = _cbTargetDisks.SelectedItem as DiskInfo;
            if (disk == null) return;

            _cbTargetSystemPart.Items.Clear();
            _cbTargetEspPart.Items.Clear();

            foreach (var part in disk.Partitions)
            {
                string volStr = (part.Volumes.Count > 0) ? (" [" + part.Volumes[0].DriveLetter + "]") : "";
                string itemText = string.Format("Partição {0} ({1}){2} - {3}",
                    part.PartitionNumber, FormatBytes(part.PartitionLength), volStr, part.GetFriendlyType());

                // System partitions (NTFS data partition)
                if (part.IsGpt)
                {
                    string guid = part.GptTypeGuid.ToString().ToLowerInvariant();
                    if (guid == "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7") // Basic Data
                    {
                        _cbTargetSystemPart.Items.Add(new KeyValuePair<PartitionInfo, string>(part, itemText));
                    }
                    else if (guid == "c12a7328-f81f-11d2-ba4b-00a0c93ec93b") // ESP
                    {
                        _cbTargetEspPart.Items.Add(new KeyValuePair<PartitionInfo, string>(part, itemText));
                    }
                }
                else
                {
                    if (part.MbrType == 0x07 || part.Volumes.Count > 0)
                        _cbTargetSystemPart.Items.Add(new KeyValuePair<PartitionInfo, string>(part, itemText));
                    if (part.MbrBootable || part.MbrType == 0xEF)
                        _cbTargetEspPart.Items.Add(new KeyValuePair<PartitionInfo, string>(part, itemText));
                }
            }

            // Defaults
            if (_cbTargetSystemPart.Items.Count > 0)
                _cbTargetSystemPart.SelectedIndex = 0;
            else
                UpdateInstallModeUI();

            if (_cbTargetEspPart.Items.Count > 0)
                _cbTargetEspPart.SelectedIndex = 0;
        }

        private void OnTargetSystemPartChanged(object sender, EventArgs e)
        {
            UpdateInstallModeUI();
        }

        private void UpdateInstallModeUI()
        {
            if (_cbTargetSystemPart.SelectedItem == null)
            {
                _lblInstallModeInfo.Text = _cbTargetDisks.SelectedItem == null
                    ? "Nenhum disco selecionado. Escolha o disco de destino."
                    : "Selecione a partição destino para determinar o modo.";
                _btnStartInstall.Text = "🚀 Instalar Windows";
                _lblInstallModeInfo.ForeColor = Color.FromArgb(241, 196, 15);
                return;
            }

            var kvp = (KeyValuePair<PartitionInfo, string>)_cbTargetSystemPart.SelectedItem;
            var part = kvp.Key;
            string sysDrive = Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\'); // "C:"
            bool isCurrentSystem = false;
            string targetLetter = null;

            if (part != null && part.Volumes.Count > 0)
            {
                targetLetter = part.Volumes[0].DriveLetter;
                if (targetLetter.Equals(sysDrive, StringComparison.OrdinalIgnoreCase))
                {
                    isCurrentSystem = true;
                }
            }

            if (isCurrentSystem)
            {
                _lblInstallModeInfo.Text = "Modo: Reinstalação no Disco C: Atual (PreOS WinPE Ramdisk). A máquina preparará o WinPE e solicitará reiniciar.";
                _lblInstallModeInfo.ForeColor = Color.FromArgb(0, 210, 255);
                _btnStartInstall.Text = "🚀 Preparar PreOS e Reiniciar para Instalação no Disco C:";
            }
            else
            {
                string displayLetter = !string.IsNullOrEmpty(targetLetter) ? targetLetter : ("#" + (part != null ? part.PartitionNumber.ToString() : "?"));
                _lblInstallModeInfo.Text = string.Format("Modo: Instalação Direta na Unidade {0}. O Windows será implantado diretamente agora sem reiniciar a máquina!", displayLetter);
                _lblInstallModeInfo.ForeColor = Color.FromArgb(46, 204, 113);
                _btnStartInstall.Text = string.Format("🚀 Instalar Windows Diretamente na Unidade {0} (Sem Reiniciar)", displayLetter);
            }
        }

        private const string CleanInstallWarning =
            "INSTALAÇÃO LIMPA\n\n" +
            "⚠️ Ao final, os programas, as contas e os arquivos pessoais (Área de Trabalho, Documentos, Downloads, Fotos...) " +
            "dessa unidade serão APAGADOS PARA SEMPRE. Outras pastas criadas na raiz da unidade são mantidas.";

        private void OnStartInstallClicked(object sender, EventArgs e)
        {
            if (!IsRunningAsAdmin())
            {
                MessageBox.Show("Esta operação exige privilégios de Administrador para manipular BCD e ferramentas de implantação.\n\nClique no botão 'Executar como Administrador' no topo da janela.",
                    "Permissão Necessária", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (_cbEditions.SelectedItem == null)
            {
                MessageBox.Show("Selecione primeiro um arquivo ISO válido e uma edição do Windows.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (_cbTargetDisks.SelectedItem == null || _cbTargetSystemPart.SelectedItem == null)
            {
                MessageBox.Show("Selecione o disco de destino e a partição do sistema.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var selectedEdition = _cbEditions.SelectedItem as WindowsEdition;
            var targetDisk = _cbTargetDisks.SelectedItem as DiskInfo;
            var sysKvp = (KeyValuePair<PartitionInfo, string>)_cbTargetSystemPart.SelectedItem;
            var targetSysPart = sysKvp.Key;

            PartitionInfo targetEspPart = null;
            if (_cbTargetEspPart.SelectedItem != null)
            {
                var espKvp = (KeyValuePair<PartitionInfo, string>)_cbTargetEspPart.SelectedItem;
                targetEspPart = espKvp.Key;
            }

            string sysDrive = Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\');
            string targetLetter = (targetSysPart.Volumes.Count > 0) ? targetSysPart.Volumes[0].DriveLetter : null;
            bool isCurrentSystem = !string.IsNullOrEmpty(targetLetter) && targetLetter.Equals(sysDrive, StringComparison.OrdinalIgnoreCase);

            var p = new InstallParameters
            {
                Edition = selectedEdition,
                TargetDisk = targetDisk,
                TargetSystemPart = targetSysPart,
                TargetEspPart = targetEspPart,
                TargetDriveLetter = targetLetter,
                IsCurrentSystemDrive = isCurrentSystem,
                KeepOld = _chkKeepOldWindows.Checked,
                InstallImagePath = _discoveredInstallWimPath,
                BootWimPath = _discoveredBootWimPath,
                BootSdiPath = _discoveredBootSdiPath
            };

            string confirmMsg;
            if (isCurrentSystem)
            {
                confirmMsg = string.Format(
                    "ATENÇÃO: Você está prestes a preparar a REINSTALAÇÃO do Windows no disco local ({0})!\n\n" +
                    "Edição: {1}\n" +
                    "Disco: {2}\n" +
                    "Modo: PreOS WinPE Ramdisk (Sem Pendrive)\n" +
                    "Opção: {3}\n\n" +
                    "O WinNoDisk criará o ambiente de boot em memória RAM e solicitará reiniciar para concluir a aplicação.\n\n" +
                    "Deseja prosseguir com a preparação?",
                    sysDrive,
                    selectedEdition.Name,
                    targetDisk.ToString(),
                    p.KeepOld ? "Preservar arquivos em Windows.old (Recomendado)" : CleanInstallWarning
                );
            }
            else
            {
                confirmMsg = string.Format(
                    "ATENÇÃO: Você está prestes a INSTALAR o Windows na unidade secundária ({0})!\n\n" +
                    "Edição: {1}\n" +
                    "Disco: {2}\n" +
                    "Modo: Implantação Direta no Windows Atual (Sem Reiniciar)\n" +
                    "Opção: {3}\n\n" +
                    "A partição {0} receberá os arquivos de sistema e o bootloader do Windows.\n\n" +
                    "Deseja iniciar a instalação agora?",
                    targetLetter ?? "Destino",
                    selectedEdition.Name,
                    targetDisk.ToString(),
                    p.KeepOld ? "Preservar dados anteriores em Windows.old" : CleanInstallWarning
                );
            }

            if (MessageBox.Show(confirmMsg, "Confirmação de Instalação", MessageBoxButtons.YesNo,
                    p.KeepOld ? MessageBoxIcon.Question : MessageBoxIcon.Warning,
                    p.KeepOld ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            SetBusy(true);
            _pbProgress.Value = 0;
            _rtbLog.Clear();

            _installWorker = new BackgroundWorker { WorkerReportsProgress = true };
            _installWorker.DoWork += InstallWorker_DoWork;
            _installWorker.ProgressChanged += (s, ev) =>
            {
                _pbProgress.Value = Math.Min(100, Math.Max(0, ev.ProgressPercentage));
                if (ev.UserState != null)
                {
                    _rtbLog.AppendText(ev.UserState.ToString() + "\n");
                    _rtbLog.ScrollToCaret();
                }
            };
            _installWorker.RunWorkerCompleted += (s, ev) =>
            {
                SetBusy(false);
                if (ev.Error != null)
                {
                    _rtbLog.AppendText("\n[ERRO CRÍTICO] " + ev.Error.Message + "\n");
                    MessageBox.Show("Falha durante o procedimento: " + ev.Error.Message, "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                else
                {
                    _pbProgress.Value = 100;
                    _rtbLog.AppendText("\n=======================================================\n");
                    _rtbLog.AppendText("Procedimento finalizado com sucesso!\n");
                    _rtbLog.AppendText("=======================================================\n");

                    if (p.IsCurrentSystemDrive)
                    {
                        var res = MessageBox.Show(
                            "O ambiente de instalação PreOS foi configurado com sucesso no disco local!\n\n" +
                            "Deseja REINICIAR O COMPUTADOR AGORA para iniciar a instalação autônoma no WinPE?",
                            "Instalação Pronta para Reboot",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question);

                        if (res == DialogResult.Yes)
                        {
                            Process.Start("shutdown.exe", "/r /t 5 /c \"Reiniciando para instalador WinNoDisk PreOS...\"");
                        }
                    }
                    else
                    {
                        MessageBox.Show(
                            string.Format("A instalação do Windows na unidade {0} foi concluída com sucesso!\n\nO bootloader UEFI/BIOS foi registrado. O disco está pronto para inicializar.", p.TargetDriveLetter),
                            "Instalação Concluída",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                }
            };

            _installWorker.RunWorkerAsync(p);
        }

        private void InstallWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            var worker = sender as BackgroundWorker;
            var p = e.Argument as InstallParameters;
            if (p == null) throw new Exception("Parâmetros de instalação ausentes.");

            if (string.IsNullOrEmpty(p.InstallImagePath) || !File.Exists(p.InstallImagePath))
                throw new Exception("Arquivo de imagem install.wim/install.esd não encontrado.");

            EnsureSameDisk(p.TargetDisk);

            if (p.IsCurrentSystemDrive)
                PreparePreOs(p, worker);
            else
                InstallDirect(p, worker);
        }

        // ==========================================
        // MODO 1: REINSTALAÇÃO PREOS (DISCO ATUAL)
        // ==========================================
        private void PreparePreOs(InstallParameters p, BackgroundWorker worker)
        {
            worker.ReportProgress(5, "[1/5] Validando origem, destino, BitLocker e espaço livre...");

            string targetDrive = p.TargetDriveLetter.TrimEnd('\\');
            string preOsDir = targetDrive + @"\$WinNoDisk$";

            if (string.IsNullOrEmpty(p.BootWimPath) || !File.Exists(p.BootWimPath))
                throw new Exception("Arquivo boot.wim (WinPE) não encontrado na ISO.");

            if (string.IsNullOrEmpty(p.BootSdiPath) || !File.Exists(p.BootSdiPath))
                throw new Exception("Arquivo boot.sdi não encontrado na ISO.");

            EnsureLetterMatchesPartition(targetDrive, p.TargetDisk, p.TargetSystemPart);
            EnsureBitLockerAllowsPreOs(targetDrive, worker);

            string installFileName = Path.GetFileName(p.InstallImagePath);
            string targetInstallImg = Path.Combine(preOsDir, installFileName);

            // Sobras de tentativas anteriores. A imagem nunca é reaproveitada: uma cópia corrompida tem o mesmo tamanho da boa.
            foreach (string leftover in Directory.GetDirectories(targetDrive + "\\", "WinNoDisk.falha*"))
            {
                if (!Regex.IsMatch(Path.GetFileName(leftover), @"^WinNoDisk\.falha(\.\d+)?$")) continue;
                worker.ReportProgress(6, "Apagando sobras de uma tentativa anterior em " + leftover + " (pode demorar)...");
                if (!DeleteTree(leftover)) worker.ReportProgress(6, "[AVISO] Parte das sobras continua em " + leftover);
            }
            if (File.Exists(targetInstallImg))
            {
                File.SetAttributes(targetInstallImg, FileAttributes.Normal);
                File.Delete(targetInstallImg);
            }

            long required = GetExpandedImageSize(p.Edition) + new FileInfo(p.BootWimPath).Length
                + new FileInfo(p.InstallImagePath).Length + 5 * OneGigabyte;
            EnsureFreeSpace(targetDrive, required);

            Directory.CreateDirectory(preOsDir);

            worker.ReportProgress(10, "[2/5] Copiando boot.sdi...");
            string targetBootSdi = Path.Combine(preOsDir, "boot.sdi");
            // Arquivos vindos da ISO são somente leitura; sem isto a segunda preparação falha.
            if (File.Exists(targetBootSdi)) File.SetAttributes(targetBootSdi, FileAttributes.Normal);
            File.Copy(p.BootSdiPath, targetBootSdi, true);
            File.SetAttributes(targetBootSdi, FileAttributes.Normal);

            worker.ReportProgress(15, "[2/5] Copiando WinPE boot.wim para PreOS...");
            string targetBootWim = Path.Combine(preOsDir, "boot.wim");
            CopyFileWithProgress(p.BootWimPath, targetBootWim, worker, 15, 30, "Copiando boot.wim");

            worker.ReportProgress(30, string.Format("[2/5] Copiando imagem do Windows ({0}) para {1}...", installFileName, preOsDir));
            CopyFileWithProgress(p.InstallImagePath, targetInstallImg, worker, 30, 65, "Copiando " + installFileName);

            worker.ReportProgress(68, "[3/5] Gerando script de instalação autônoma RunInstall.cmd...");
            File.WriteAllText(Path.Combine(preOsDir, "RunInstall.cmd"),
                BuildPreOsScript(installFileName, p.Edition.Index, p.KeepOld), Encoding.Default);

            worker.ReportProgress(72, "[4/5] Injetando inicializador de instalação no boot.wim...");
            InjectPreOsTrigger(targetBootWim, preOsDir, worker);

            worker.ReportProgress(90, "[5/5] Registrando entrada única temporária no BCD com bcdedit...");
            ConfigureBcdRamdisk(targetDrive);

            worker.ReportProgress(100, "[CONCLUÍDO] Todos os componentes do PreOS estão configurados no disco local.");
        }

        // As pastas antigas são sempre movidas (nunca apagadas) antes do DISM. Se algo falhar, voltam ao lugar.
        private static string BuildPreOsScript(string installFileName, int imageIndex, bool keepOld)
        {
            const string template = @"@echo off
title WinNoDisk - Instalador Autonomo PreOS
color 1F
echo ===============================================================================
echo   WinNoDisk - Instalador Autonomo de Windows (Ambiente PreOS)
echo ===============================================================================
echo.
set ""T=%~1""
if not ""%T%""=="""" goto unidade_ok
for %%d in (C D E F G H I J K L M N O P Q R S T U V W) do if exist ""%%d:\$WinNoDisk$\@IMAGEM@"" set ""T=%%d:""
if not ""%T%""=="""" goto unidade_ok
echo [ERRO] Nao foi possivel localizar a pasta $WinNoDisk$ em nenhuma unidade.
goto nada_alterado

:unidade_ok
echo Unidade identificada: %T%
set ""IMG=%T%\$WinNoDisk$\@IMAGEM@""
dism.exe /English /Get-ImageInfo /ImageFile:""%IMG%"" /Index:@INDICE@ >nul
if errorlevel 1 (
    echo [ERRO] A imagem do Windows nao pode ser lida.
    goto nada_alterado
)

echo [1/3] Movendo a instalacao anterior...
set ""OLD=%T%\Windows.old""
set N=0
:procurar_backup
if not exist ""%OLD%"" goto backup_ok
set /a N+=1
set ""OLD=%T%\Windows.old.%N%""
goto procurar_backup
:backup_ok
mkdir ""%OLD%""
if errorlevel 1 goto nada_alterado
@GUARDAR@
echo [2/3] Aplicando imagem do Windows com DISM (Aguarde)...
dism.exe /Apply-Image /ImageFile:""%IMG%"" /Index:@INDICE@ /ApplyDir:%T%\
if errorlevel 1 (
    echo [ERRO] Falha na aplicacao da imagem DISM.
    goto restaurar
)

rem Sem /s o bcdboot usa a particao de sistema do firmware; /f so e valido junto com /s.
echo [3/3] Registrando BCD e Bootloader...
""%T%\Windows\System32\bcdboot.exe"" %T%\Windows
if errorlevel 1 (
    echo [ERRO] Falha ao registrar o bootloader.
    goto restaurar
)

echo.
echo ===============================================================================
echo   Instalacao concluida com sucesso! Liberando espaco e reiniciando...
echo ===============================================================================
@FINALIZAR@
del /f /q ""%IMG%"" >nul 2>&1
del /f /q ""%T%\$WinNoDisk$\boot.wim"" >nul 2>&1
del /f /q ""%T%\$WinNoDisk$\boot.sdi"" >nul 2>&1
echo Reiniciando em 5 segundos...
ping -n 6 127.0.0.1 >nul 2>&1
wpeutil reboot
exit /b 0

:restaurar
echo.
echo Desfazendo: devolvendo a instalacao anterior ao lugar...
set ERRO_VOLTA=
set ""BAD=%T%\WinNoDisk.falha""
set N=0
:procurar_falha
if not exist ""%BAD%"" goto falha_ok
set /a N+=1
set ""BAD=%T%\WinNoDisk.falha.%N%""
goto procurar_falha
:falha_ok
mkdir ""%BAD%""
@VOLTAR@
rd ""%OLD%"" >nul 2>&1
if defined ERRO_VOLTA (
    echo [ERRO] Nem tudo voltou ao lugar. Seus arquivos continuam em %OLD%.
    echo Abrindo prompt de comando para recuperacao manual. Digite EXIT para reiniciar.
    cmd.exe
    wpeutil reboot
    exit /b 1
)
echo Apagando os restos da tentativa (pode demorar)...
call :apagar ""%BAD%""
if errorlevel 1 echo [AVISO] Parte dos restos ficou em %BAD%.
del /f /q ""%IMG%"" ""%T%\$WinNoDisk$\boot.wim"" ""%T%\$WinNoDisk$\boot.sdi"" >nul 2>&1
echo O Windows anterior foi restaurado. Pressione uma tecla para reiniciar.
pause >nul
wpeutil reboot
exit /b 1

:nada_alterado
echo Nada foi alterado no Windows atual.
echo Abrindo prompt de comando. Digite EXIT para reiniciar.
cmd.exe
wpeutil reboot
exit /b 1

:guardar
if not exist ""%T%\%~1"" exit /b 0
rem O move do cmd nao enxerga pastas ocultas, e ProgramData e sempre oculta.
attrib -h -s ""%T%\%~1"" >nul 2>&1
move ""%T%\%~1"" ""%OLD%\"" >nul
if exist ""%T%\%~1"" goto guardar_erro
if exist ""%OLD%\%~1"" exit /b 0
:guardar_erro
echo [ERRO] Nao foi possivel mover %T%\%~1
exit /b 1

:voltar
if not exist ""%OLD%\%~1"" goto voltar_fim
if exist ""%T%\%~1"" attrib -h -s ""%T%\%~1"" >nul 2>&1
if exist ""%T%\%~1"" move ""%T%\%~1"" ""%BAD%\"" >nul
if not exist ""%T%\%~1"" move ""%OLD%\%~1"" ""%T%\"" >nul
if exist ""%OLD%\%~1"" set ERRO_VOLTA=1
:voltar_fim
if /i ""%~1""==""ProgramData"" attrib +h ""%T%\%~1"" >nul 2>&1
exit /b 0

@APAGAR@";
            var store = new StringBuilder();
            var restore = new StringBuilder();
            foreach (string folder in WindowsFolders)
            {
                store.Append("call :guardar \"" + folder + "\"\nif errorlevel 1 goto restaurar\n");
                restore.Append("call :voltar \"" + folder + "\"\n");
            }

            string script = template.Replace("\r\n", "\n")
                .Replace("@GUARDAR@\n", store.ToString())
                .Replace("@VOLTAR@\n", restore.ToString())
                // "rd" sem /s só remove a pasta se ela estiver vazia
                .Replace("@FINALIZAR@", keepOld ? "rd \"%OLD%\" >nul 2>&1"
                    : "echo Apagando a instalacao anterior (pode demorar)...\ncall :apagar \"%OLD%\"\nif errorlevel 1 echo [AVISO] Parte da instalacao anterior ficou em %OLD%.")
                .Replace("@APAGAR@", DeleteTreeBatch.Replace("\r\n", "\n"))
                .Replace("@INDICE@", imageIndex.ToString())
                .Replace("@IMAGEM@", installFileName);
            return script.Replace("\n", "\r\n"); // o cmd.exe precisa de CRLF para achar os rótulos
        }

        // ==========================================
        // MODO 2: INSTALAÇÃO DIRETA (DISCO SECUNDÁRIO)
        // ==========================================
        private void InstallDirect(InstallParameters p, BackgroundWorker worker)
        {
            if (string.IsNullOrEmpty(p.TargetDriveLetter))
                throw new Exception("A partição destino selecionada não possui uma letra de unidade atribuída.");

            string drive = p.TargetDriveLetter.TrimEnd('\\');
            string root = drive + "\\"; // Path.Combine("E:", "x") devolveria "E:x", relativo à pasta atual de E:

            worker.ReportProgress(5, string.Format("[1/3] Validando unidade de destino {0}...", drive));

            // Tudo que pode impedir o disco de iniciar é checado antes de tocar em qualquer arquivo.
            PartitionInfo bootPart = FindBootPartition(p);
            EnsureLetterMatchesPartition(drive, p.TargetDisk, p.TargetSystemPart);
            EnsureFreeSpace(drive, GetExpandedImageSize(p.Edition) + 2 * OneGigabyte);

            worker.ReportProgress(10, string.Format("Movendo a instalação anterior em {0}...", drive));
            string backupDir = CreateUniqueDirectory(root + "Windows.old");
            var moved = new List<string>();
            try
            {
                foreach (string folder in WindowsFolders)
                {
                    if (!Directory.Exists(root + folder)) continue;
                    Directory.Move(root + folder, Path.Combine(backupDir, folder));
                    moved.Add(folder);
                }

                worker.ReportProgress(20, string.Format("[2/3] Aplicando imagem {0} na unidade {1} com DISM...", p.Edition.Name, drive));
                RunDismWithProgress(string.Format("/Apply-Image /ImageFile:\"{0}\" /Index:{1} /ApplyDir:{2}",
                    p.InstallImagePath, p.Edition.Index, root), worker, 20, 85);

                worker.ReportProgress(88, string.Format("[3/3] Gravando o bootloader no Disco {0}, partição {1}...", p.TargetDisk.DiskNumber, bootPart.PartitionNumber));
                InstallBootloader(drive, p.TargetDisk, bootPart, worker);
            }
            catch (Exception ex)
            {
                worker.ReportProgress(0, "Falha detectada. Devolvendo a instalação anterior ao lugar...");
                throw new Exception(ex.Message + "\n\n" + RestoreBackup(root, backupDir, moved), ex);
            }

            if (moved.Count == 0)
            {
                TryDeleteDirectory(backupDir, false);
            }
            else if (p.KeepOld)
            {
                worker.ReportProgress(95, "Instalação anterior preservada em " + backupDir);
            }
            else
            {
                worker.ReportProgress(95, "Apagando a instalação anterior (pode demorar)...");
                if (!DeleteTree(backupDir))
                    worker.ReportProgress(95, "[AVISO] Parte da instalação anterior não pôde ser apagada e ficou em " + backupDir);
            }

            worker.ReportProgress(100, string.Format("[CONCLUÍDO] Windows instalado com sucesso em {0} sem reiniciar a máquina!", drive));
        }

        private static PartitionInfo FindBootPartition(InstallParameters p)
        {
            if (p.TargetDisk.IsGpt)
            {
                if (p.TargetEspPart == null)
                    throw new Exception("O disco de destino não tem partição EFI (ESP), então não conseguiria iniciar o Windows. Nada foi alterado.");
                return p.TargetEspPart;
            }

            foreach (var part in p.TargetDisk.Partitions)
            {
                if (part.MbrBootable) return part;
            }
            throw new Exception("O disco MBR de destino não tem partição ativa, então não conseguiria iniciar o Windows. Marque uma partição como ativa e tente novamente. Nada foi alterado.");
        }

        // Sempre usa /s com a partição do disco de destino: sem /s o bcdboot altera o boot deste computador.
        private static void InstallBootloader(string windowsDrive, DiskInfo disk, PartitionInfo bootPart, BackgroundWorker worker)
        {
            string bootLetter = (bootPart.Volumes.Count > 0) ? bootPart.Volumes[0].DriveLetter : null;
            bool tempAssigned = false;
            try
            {
                if (string.IsNullOrEmpty(bootLetter))
                {
                    bootLetter = FindFreeDriveLetter();
                    RunDiskpartScript(string.Format("select disk {0}\r\nselect partition {1}\r\nassign letter={2}\r\n",
                        disk.DiskNumber, bootPart.PartitionNumber, bootLetter[0]), "atribuir letra à partição de boot");
                    tempAssigned = true;
                }

                EnsureLetterMatchesPartition(bootLetter, disk, bootPart);
                RunChecked("bcdboot.exe", string.Format("{0}\\Windows /s {1} /f ALL", windowsDrive, bootLetter), "gravar o bootloader");

                if (!disk.IsGpt)
                {
                    var bootsect = RunProcess("bootsect.exe", string.Format("/nt60 {0} /mbr", bootLetter));
                    if (bootsect.ExitCode != 0)
                        worker.ReportProgress(90, "[AVISO] O bootsect não atualizou o setor de boot. Se o disco não iniciar em modo BIOS, este é o motivo:\n" + bootsect.Output.Trim());
                }
            }
            finally
            {
                if (tempAssigned)
                {
                    try
                    {
                        RunDiskpartScript(string.Format("select disk {0}\r\nselect partition {1}\r\nremove letter={2}\r\n",
                            disk.DiskNumber, bootPart.PartitionNumber, bootLetter[0]), "remover letra temporária");
                    }
                    catch (Exception ex)
                    {
                        // Não é motivo para desfazer uma instalação que deu certo
                        worker.ReportProgress(90, "[AVISO] A letra temporária " + bootLetter + " continuou atribuída: " + ex.Message);
                    }
                }
            }
        }

        private void CopyFileWithProgress(string source, string destination, BackgroundWorker worker, int startPercent, int endPercent, string stageLabel)
        {
            const int bufferSize = 4 * 1024 * 1024; // 4 MB buffer
            byte[] buffer = new byte[bufferSize];

            using (var srcStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var destStream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long totalBytes = srcStream.Length;
                long copiedBytes = 0;
                int bytesRead;
                long lastReportTicks = 0;

                while ((bytesRead = srcStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    destStream.Write(buffer, 0, bytesRead);
                    copiedBytes += bytesRead;

                    long now = DateTime.UtcNow.Ticks;
                    if (now - lastReportTicks > 2500000 || copiedBytes == totalBytes)
                    {
                        lastReportTicks = now;
                        double fraction = (totalBytes > 0) ? ((double)copiedBytes / totalBytes) : 1.0;
                        int currentPercent = startPercent + (int)(fraction * (endPercent - startPercent));
                        string msg = string.Format("{0}: {1:0.0}% ({2} / {3})",
                            stageLabel,
                            fraction * 100,
                            FormatBytes(copiedBytes),
                            FormatBytes(totalBytes));
                        worker.ReportProgress(currentPercent, msg);
                    }
                }
            }
        }

        private void RunDismWithProgress(string args, BackgroundWorker worker, int startPercent, int endPercent)
        {
            var lastLines = new List<string>();
            var result = RunProcess("dism.exe", "/English " + args, line =>
            {
                var match = Regex.Match(line, @"\[\s*={0,}\s*([\d\.]+)%\s*={0,}\s*\]");
                if (match.Success)
                {
                    double pct;
                    if (double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out pct))
                    {
                        int currentProgress = startPercent + (int)((pct / 100.0) * (endPercent - startPercent));
                        worker.ReportProgress(currentProgress, string.Format("DISM: {0:0.0}% concluído", pct));
                    }
                }
                else if (!string.IsNullOrWhiteSpace(line) && !line.Contains("---") && !line.Contains("=="))
                {
                    lastLines.Add(line.Trim());
                    if (lastLines.Count > 6) lastLines.RemoveAt(0);
                    worker.ReportProgress(startPercent, line.Trim());
                }
            });

            // O DISM escreve a mensagem de erro na saída padrão
            if (result.ExitCode != 0)
                throw new Exception(string.Format("DISM finalizou com erro {0}:\n{1}", result.ExitCode, string.Join("\n", lastLines.ToArray())));
        }

        // Índice (1..n) da imagem que o boot.wim realmente inicia, lido do cabeçalho WIM.
        // Nas ISOs oficiais costuma ser 2 (Setup), e não 1 (WinPE).
        private static int ReadWimBootIndex(string wimPath)
        {
            using (var fs = new FileStream(wimPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(fs))
            {
                if (fs.Length < 208 || Encoding.ASCII.GetString(reader.ReadBytes(5)) != "MSWIM")
                    throw new Exception("O boot.wim da ISO não é um arquivo WIM válido.");
                fs.Position = 44; // dwImageCount
                uint imageCount = reader.ReadUInt32();
                fs.Position = 120; // dwBootIndex
                uint bootIndex = reader.ReadUInt32();
                if (bootIndex == 0 || bootIndex > imageCount)
                    throw new Exception("O boot.wim da ISO não tem uma imagem marcada como inicializável.");
                return (int)bootIndex;
            }
        }

        private static void InjectPreOsTrigger(string bootWimPath, string workDir, BackgroundWorker worker)
        {
            int bootIndex = ReadWimBootIndex(bootWimPath);
            string mountDir = Path.Combine(workDir, "mount");
            Directory.CreateDirectory(mountDir);

            bool isMounted = false;
            try
            {
                worker.ReportProgress(73, "Executando DISM /Cleanup-Wim e preparando montagem...");
                RunProcess("dism.exe", "/English /Cleanup-Wim");

                worker.ReportProgress(76, string.Format("Montando boot.wim, índice {0} (DISM /Mount-Wim)...", bootIndex));
                isMounted = true; // uma montagem parcial também precisa ser descartada
                RunChecked("dism.exe", string.Format("/English /Mount-Wim /WimFile:\"{0}\" /Index:{1} /MountDir:\"{2}\"", bootWimPath, bootIndex, mountDir), "montar o boot.wim");

                string system32Dir = Path.Combine(mountDir, "Windows", "System32");
                if (!Directory.Exists(system32Dir))
                    throw new Exception("O boot.wim foi montado, mas não contém Windows\\System32.");

                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("wpeinit");
                sb.AppendLine("echo =====================================================");
                sb.AppendLine("echo   Localizando script de instalacao do WinNoDisk...");
                sb.AppendLine("echo =====================================================");
                sb.AppendLine("for %%d in (C D E F G H I J K L M N O P Q R S T U V W) do (");
                sb.AppendLine("    if exist %%d:\\$WinNoDisk$\\RunInstall.cmd (");
                sb.AppendLine("        echo Encontrado em %%d:\\$WinNoDisk$\\RunInstall.cmd");
                sb.AppendLine("        call %%d:\\$WinNoDisk$\\RunInstall.cmd %%d:");
                sb.AppendLine("        goto :eof");
                sb.AppendLine("    )");
                sb.AppendLine(")");
                sb.AppendLine("echo Nao foi possivel encontrar o script. Abrindo CMD de suporte.");
                sb.AppendLine("cmd.exe");
                WriteSystemFile(Path.Combine(system32Dir, "startnet.cmd"), sb.ToString());

                // Sem este arquivo, a imagem de Setup abriria o setup.exe da Microsoft em vez do startnet.cmd.
                WriteSystemFile(Path.Combine(system32Dir, "winpeshl.ini"),
                    "[LaunchApps]\r\n%SYSTEMROOT%\\System32\\cmd.exe, /c %SYSTEMROOT%\\System32\\startnet.cmd\r\n");

                worker.ReportProgress(84, "Salvando alterações e desmontando WinPE (DISM /Unmount-Wim /Commit)...");
                RunChecked("dism.exe", string.Format("/English /Unmount-Wim /MountDir:\"{0}\" /Commit", mountDir), "salvar o boot.wim");
                isMounted = false;
            }
            finally
            {
                if (isMounted)
                {
                    try { RunProcess("dism.exe", string.Format("/English /Unmount-Wim /MountDir:\"{0}\" /Discard", mountDir)); } catch { }
                }
                TryDeleteDirectory(mountDir, false);
            }
        }

        // Arquivos de sistema da imagem pertencem ao TrustedInstaller; libera o acesso antes de sobrescrever.
        private static void WriteSystemFile(string path, string content)
        {
            if (File.Exists(path))
            {
                RunProcess("takeown.exe", string.Format("/f \"{0}\" /a", path));
                RunProcess("icacls.exe", string.Format("\"{0}\" /grant *S-1-5-32-544:F", path));
                File.SetAttributes(path, FileAttributes.Normal);
            }
            File.WriteAllText(path, content, Encoding.ASCII);
        }

        private static bool IsUefiEnvironment()
        {
            try
            {
                int fwType;
                if (GetFirmwareType(out fwType))
                {
                    if (fwType == 2) return true; // FirmwareTypeUefi
                    if (fwType == 1) return false; // FirmwareTypeBios
                }
            }
            catch { }

            string fwEnv = Environment.GetEnvironmentVariable("firmware_type");
            if (!string.IsNullOrEmpty(fwEnv))
            {
                return fwEnv.Equals("UEFI", StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        private static void ConfigureBcdRamdisk(string stagingDrive)
        {
            // 1. {ramdiskoptions} pode já existir; se a criação falhar por outro motivo, os /set abaixo acusam.
            RunProcess("bcdedit.exe", "/create {ramdiskoptions} /d \"WinNoDisk Ramdisk\"");
            RunChecked("bcdedit.exe", string.Format("/set {{ramdiskoptions}} ramdisksdidevice partition={0}", stagingDrive), "configurar o ramdisk no BCD");
            RunChecked("bcdedit.exe", "/set {ramdiskoptions} ramdisksdipath \\$WinNoDisk$\\boot.sdi", "configurar o ramdisk no BCD");

            // 2. Create osloader entry
            string createOutput = RunChecked("bcdedit.exe", "/create /d \"WinNoDisk PreOS Reinstall\" /application osloader", "criar a entrada de boot");
            var match = Regex.Match(createOutput, @"\{[0-9a-fA-F\-]{36}\}");
            if (!match.Success)
                throw new Exception("Falha ao criar entrada de bootloader no BCD: " + createOutput);

            string guid = match.Value;
            string winloadPath = IsUefiEnvironment() ? @"\Windows\system32\winload.efi" : @"\Windows\system32\winload.exe";
            string ramdisk = string.Format("ramdisk=[{0}]\\$WinNoDisk$\\boot.wim,{{ramdiskoptions}}", stagingDrive);

            try
            {
                // 3. Configure bootloader properties
                string[] settings =
                {
                    "device " + ramdisk,
                    "osdevice " + ramdisk,
                    "path " + winloadPath,
                    "systemroot \\Windows",
                    "winpe yes",
                    "detecthal yes"
                };
                foreach (string setting in settings)
                    RunChecked("bcdedit.exe", "/set " + guid + " " + setting, "configurar a entrada de boot");

                // 4. Set as bootsequence (boot once only!)
                RunChecked("bcdedit.exe", "/bootsequence " + guid, "agendar o boot do PreOS");
            }
            catch
            {
                try { RunProcess("bcdedit.exe", "/delete " + guid); } catch { }
                throw;
            }
        }

        private const long OneGigabyte = 1024L * 1024 * 1024;
        private static readonly string[] WindowsFolders = { "Windows", "Program Files", "Program Files (x86)", "Users", "ProgramData" };

        // Apaga uma pasta inteira, inclusive arquivos do TrustedInstaller. Usada aqui e no script do PreOS.
        // As junctions saem antes do icacls: ele poderia segui-las e mudar permissões fora da pasta.
        private const string DeleteTreeBatch = @":apagar
if not exist ""%~1"" exit /b 0
rd /s /q ""%~1"" >nul 2>&1
if not exist ""%~1"" exit /b 0
for /f ""delims="" %%l in ('dir /s /b /adl ""%~1"" 2^>nul') do rd ""%%l"" >nul 2>&1
dir /s /b /adl ""%~1"" >nul 2>&1
if not errorlevel 1 exit /b 1
icacls ""%~1"" /setowner *S-1-5-32-544 /T /C /L /Q >nul 2>&1
icacls ""%~1"" /grant *S-1-5-32-544:F /T /C /L /Q >nul 2>&1
rd /s /q ""%~1"" >nul 2>&1
if exist ""%~1"" exit /b 1
exit /b 0
";

        private static bool DeleteTree(string path)
        {
            string script = Path.Combine(Path.GetTempPath(), "winnodisk_" + Guid.NewGuid().ToString("N") + ".cmd");
            string content = "@echo off\r\ncall :apagar %1\r\nexit /b %errorlevel%\r\n" + DeleteTreeBatch;
            File.WriteAllText(script, content.Replace("\r\n", "\n").Replace("\n", "\r\n"), Encoding.ASCII);
            try
            {
                // O icacls herda os privilégios deste processo. No Windows eles vêm desligados até para o
                // administrador, e sem eles os arquivos do TrustedInstaller não podem ser apagados.
                SetDeletePrivileges(true);
                RunProcess("cmd.exe", string.Format("/d /c \"\"{0}\" \"{1}\"\"", script, path));
            }
            finally
            {
                SetDeletePrivileges(false);
                try { File.Delete(script); } catch { }
            }
            return !Directory.Exists(path);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct TokenPrivilege
        {
            public int Count;
            public long Luid;
            public int Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string system, string name, out long luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivilege state, int length, IntPtr previous, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private static void SetDeletePrivileges(bool enable)
        {
            const int TOKEN_QUERY = 0x8, TOKEN_ADJUST_PRIVILEGES = 0x20, SE_PRIVILEGE_ENABLED = 0x2;
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY | TOKEN_ADJUST_PRIVILEGES, out token)) return;
            try
            {
                foreach (string name in new[] { "SeTakeOwnershipPrivilege", "SeRestorePrivilege", "SeBackupPrivilege" })
                {
                    var state = new TokenPrivilege { Count = 1, Attributes = enable ? SE_PRIVILEGE_ENABLED : 0 };
                    if (LookupPrivilegeValue(null, name, out state.Luid))
                        AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
                }
            }
            finally { CloseHandle(token); }
        }

        private static string CreateUniqueDirectory(string basePath)
        {
            string path = basePath;
            for (int n = 1; Directory.Exists(path) || File.Exists(path); n++)
                path = basePath + "." + n;
            Directory.CreateDirectory(path);
            return path;
        }

        private static bool TryDeleteDirectory(string path, bool recursive)
        {
            try
            {
                Directory.Delete(path, recursive);
                return true;
            }
            catch { return false; }
        }

        // Devolve as pastas movidas. O que o DISM já tinha criado vai para WinNoDisk.falha e só é apagado se tudo voltou.
        private static string RestoreBackup(string root, string backupDir, List<string> moved)
        {
            var problems = new List<string>();
            string failedDir = null;
            foreach (string folder in moved)
            {
                try
                {
                    if (Directory.Exists(root + folder))
                    {
                        if (failedDir == null) failedDir = CreateUniqueDirectory(root + "WinNoDisk.falha");
                        Directory.Move(root + folder, Path.Combine(failedDir, folder));
                    }
                    Directory.Move(Path.Combine(backupDir, folder), root + folder);
                }
                catch (Exception ex) { problems.Add(folder + ": " + ex.Message); }
            }
            TryDeleteDirectory(backupDir, false); // só remove se estiver vazia

            if (problems.Count > 0)
                return "Nem tudo voltou ao lugar. Seus arquivos continuam em " + backupDir + ":\n" + string.Join("\n", problems.ToArray());
            string msg = "As pastas anteriores estão de volta ao lugar.";
            if (failedDir != null && !DeleteTree(failedDir)) msg += " Parte dos restos da tentativa ficou em " + failedDir + ".";
            return msg;
        }

        private static long GetExpandedImageSize(WindowsEdition edition)
        {
            return edition.SizeBytes > 0 ? edition.SizeBytes : 25 * OneGigabyte;
        }

        private static void EnsureFreeSpace(string drive, long required)
        {
            ulong free, total, totalFree;
            if (!GetDiskFreeSpaceEx(drive + "\\", out free, out total, out totalFree))
                throw new Exception("Não foi possível consultar o espaço livre em " + drive + ". Nada foi alterado.");
            if (free < (ulong)required)
                throw new Exception(string.Format("Espaço insuficiente em {0}: são necessários {1} livres e há {2}. Nada foi alterado.",
                    drive, FormatBytes(required), FormatBytes((long)free)));
        }

        // Confere se a letra ainda aponta para a partição escolhida (discos podem ter sido trocados).
        private static void EnsureLetterMatchesPartition(string letter, DiskInfo disk, PartitionInfo part)
        {
            foreach (var vm in DiscoverVolumeMappings())
            {
                if (vm.DriveLetter.Equals(letter.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) &&
                    vm.DiskNumber == disk.DiskNumber &&
                    vm.StartingOffset >= part.StartingOffset &&
                    vm.StartingOffset < part.StartingOffset + part.PartitionLength)
                    return;
            }
            throw new Exception(string.Format("A unidade {0} não corresponde à partição {1} do Disco {2}. Clique em 'Recarregar' e selecione o destino novamente.",
                letter, part.PartitionNumber, disk.DiskNumber));
        }

        // Com o BitLocker ativo, o WinPE não consegue ler a unidade. Suspenso, consegue.
        private static void EnsureBitLockerAllowsPreOs(string drive, BackgroundWorker worker)
        {
            int exitCode;
            try { exitCode = RunProcess("manage-bde.exe", "-status " + drive + " -p").ExitCode; }
            catch (Win32Exception) { return; } // BitLocker não existe nesta edição do Windows

            if (exitCode == 0) // -p: 0 = protegido, 1 = desprotegido ou suspenso
                throw new Exception(string.Format(
                    "A unidade {0} está protegida pelo BitLocker e o ambiente PreOS não conseguiria lê-la. Nada foi alterado.\n\n" +
                    "Guarde a chave de recuperação, suspenda a proteção com o comando abaixo e tente novamente:\n" +
                    "manage-bde -protectors -disable {0} -RebootCount 0", drive));
            if (exitCode != 1)
                worker.ReportProgress(6, "[AVISO] Não foi possível verificar o BitLocker em " + drive + ".");
        }

        private static string FindFreeDriveLetter()
        {
            var used = new List<char>();
            foreach (string d in Environment.GetLogicalDrives()) used.Add(char.ToUpperInvariant(d[0]));
            for (char c = 'Z'; c >= 'D'; c--)
            {
                if (!used.Contains(c)) return c + ":";
            }
            throw new Exception("Não há letra de unidade livre para acessar a partição de boot.");
        }

        // O diskpart para no primeiro erro e devolve código diferente de zero
        private static CommandResult RunDiskpart(string script)
        {
            string path = Path.Combine(Path.GetTempPath(), "winnodisk_" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(path, script, Encoding.ASCII);
            try { return RunProcess("diskpart.exe", string.Format("/s \"{0}\"", path)); }
            finally { try { File.Delete(path); } catch { } }
        }

        private static void RunDiskpartScript(string script, string action)
        {
            var result = RunDiskpart(script);
            if (result.ExitCode != 0)
                throw new Exception(string.Format("Falha ao {0} (diskpart, código {1}):\n{2}", action, result.ExitCode, result.Output.Trim()));
        }

        // Única porta de entrada para scripts que apagam um disco: confere tudo de novo no último instante.
        private static CommandResult RunDestructiveDiskpart(DiskInfo disk, string script)
        {
            DiskInfo current = EnsureSameDisk(disk);
            EnsureNotSystemDisk(current);
            return RunDiskpart(script);
        }

        // O Windows reaproveita os números de disco. Confere se o número ainda é do disco que o usuário viu na lista.
        private static DiskInfo EnsureSameDisk(DiskInfo expected)
        {
            DiskInfo current = ScanPhysicalDisks(DiscoverVolumeMappings()).Find(d => d.DiskNumber == expected.DiskNumber);
            if (current == null || GetDiskIdentity(current) != GetDiskIdentity(expected))
                throw new Exception(string.Format(
                    "O Disco {0} não é mais o mesmo que estava na lista (foi removido, trocado ou reparticionado). Nada foi alterado.\n\n" +
                    "Clique em 'Recarregar' no Inspetor de Discos e selecione o disco novamente.", expected.DiskNumber));
            return current;
        }

        private static string GetDiskIdentity(DiskInfo disk)
        {
            var sb = new StringBuilder();
            sb.AppendFormat("{0}|{1}|{2}|{3}|{4}|{5}", disk.Vendor, disk.Product, disk.SerialNumber, disk.BusType, disk.TotalSizeBytes, disk.IsGpt);
            if (disk.IsGpt) sb.AppendFormat("|{0}", disk.GptDiskGuid);
            else if (disk.Partitions.Count > 0) sb.AppendFormat("|{0:X8}", disk.MbrSignature);
            foreach (var part in disk.Partitions)
                sb.AppendFormat("|{0}:{1}+{2}", part.PartitionNumber, part.StartingOffset, part.PartitionLength);
            return sb.ToString();
        }

        private static void EnsureNotSystemDisk(DiskInfo disk)
        {
            string sysDrive = Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\');
            bool systemFound = false;
            foreach (var vm in DiscoverVolumeMappings())
            {
                if (!vm.DriveLetter.Equals(sysDrive, StringComparison.OrdinalIgnoreCase)) continue;
                systemFound = true;
                if (vm.DiskNumber == disk.DiskNumber)
                    throw new Exception(string.Format("O Disco {0} contém o Windows em execução ({1}) e não pode ser apagado.", disk.DiskNumber, sysDrive));
            }
            if (!systemFound)
                throw new Exception("Não foi possível descobrir em qual disco está o Windows em execução. Por segurança, nada foi alterado.");
        }

        private bool CheckDiskStillPresent(DiskInfo disk)
        {
            try
            {
                EnsureSameDisk(disk);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "O Disco Mudou", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                LoadDiskData();
                return false;
            }
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetOEMCP();

        private class CommandResult
        {
            public int ExitCode;
            public string Output;
        }

        // As ferramentas de console escrevem na página de código OEM (850 em pt-BR), não na ANSI.
        private static CommandResult RunProcess(string exe, string args, Action<string> onLine = null)
        {
            Encoding oem = Encoding.GetEncoding((int)GetOEMCP());
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = oem,
                StandardErrorEncoding = oem,
                CreateNoWindow = true
            };

            using (var proc = Process.Start(psi))
            {
                var error = new StringBuilder();
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) error.AppendLine(e.Data); };
                proc.BeginErrorReadLine();

                var output = new StringBuilder();
                string line;
                while ((line = proc.StandardOutput.ReadLine()) != null)
                {
                    output.AppendLine(line);
                    if (onLine != null) onLine(line);
                }
                proc.WaitForExit();
                return new CommandResult { ExitCode = proc.ExitCode, Output = output.ToString() + error.ToString() };
            }
        }

        private static string RunChecked(string exe, string args, string action)
        {
            var result = RunProcess(exe, args);
            if (result.ExitCode != 0)
                throw new Exception(string.Format("Falha ao {0} ({1}, código {2}):\n{3}", action, exe, result.ExitCode, result.Output.Trim()));
            return result.Output;
        }

        #region Disk Wipe & Partitioning Helpers (Triple Confirmation)

        private void CleanSelectedDisk(DiskInfo disk)
        {
            if (!IsRunningAsAdmin())
            {
                MessageBox.Show("A limpeza e preparação de disco exigem privilégios de Administrador.\n\nClique no botão 'Executar como Administrador' no topo da janela.",
                    "Permissão Necessária", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (disk == null)
            {
                MessageBox.Show("Por favor, selecione primeiro um disco na lista.", "Nenhum Disco Selecionado", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!CheckDiskStillPresent(disk)) return;

            // ==========================================
            // PROTEÇÃO CRÍTICA DO SISTEMA OPERACIONAL
            // ==========================================
            string sysDrive = Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\'); // e.g. "C:"
            bool isCurrentSystemDisk = false;

            foreach (var part in disk.Partitions)
            {
                foreach (var vol in part.Volumes)
                {
                    if (vol.DriveLetter.Equals(sysDrive, StringComparison.OrdinalIgnoreCase))
                    {
                        isCurrentSystemDisk = true;
                        break;
                    }
                }
                if (isCurrentSystemDisk) break;
            }

            if (!isCurrentSystemDisk && _volumeMappings != null)
            {
                foreach (var vm in _volumeMappings)
                {
                    if (vm.DiskNumber == disk.DiskNumber && vm.DriveLetter.Equals(sysDrive, StringComparison.OrdinalIgnoreCase))
                    {
                        isCurrentSystemDisk = true;
                        break;
                    }
                }
            }

            if (isCurrentSystemDisk)
            {
                MessageBox.Show(
                    string.Format(
                        "🛑 OPERAÇÃO BLOQUEADA POR SEGURANÇA MÁXIMA!\n\n" +
                        "O disco selecionado (Disco {0}) contém a partição do sistema operacional ativo ({1}).\n\n" +
                        "O WinNoDisk bloqueia terminantemente a limpeza do disco onde o Windows está rodando, pois isso causaria falha crítica imediata do computador.\n\n" +
                        "💡 Dica: Se você deseja reinstalar o Windows neste disco ({1}), não é necessário limpá-lo manualmente! Basta selecionar a ISO e usar o botão 'Preparar PreOS e Reiniciar' abaixo.",
                        disk.DiskNumber, sysDrive),
                    "Disco do Sistema Protegido",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Stop);
                return;
            }

            // ==========================================
            // CONFIRMAÇÃO 1 DE 3
            // ==========================================
            string msg1 = string.Format(
                "⚠️ ATENÇÃO EXTREMA - CONFIRMAÇÃO [1 de 3]:\n\n" +
                "Você solicitou a LIMPEZA TOTAL do seguinte disco:\n\n" +
                "  • Disco Físico: Disco {0}\n" +
                "  • Dispositivo: {1} {2}\n" +
                "  • Capacidade: {3}\n" +
                "  • Barramento: {4}\n" +
                "  • Partições atuais: {5} partição(ões)\n\n" +
                "Esta operação executará o comando 'clean' e APAGARÁ TODAS as partições, arquivos e dados deste disco!\n\n" +
                "Deseja iniciar o processo de confirmação? (Confirmação 1 de 3)",
                disk.DiskNumber,
                disk.Vendor,
                disk.Product,
                FormatBytes(disk.TotalSizeBytes),
                disk.BusType,
                disk.Partitions.Count
            );

            var res1 = MessageBox.Show(msg1, "Confirmação [1 de 3] - Atenção Extrema", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (res1 != DialogResult.Yes)
            {
                LogText("Operação de limpeza cancelada na confirmação 1.");
                return;
            }

            // ==========================================
            // CONFIRMAÇÃO 2 DE 3 (Janela anterior fecha, abre esta)
            // ==========================================
            string msg2 = string.Format(
                "🛑 PERDA IRREVERSÍVEL DE DADOS - CONFIRMAÇÃO [2 de 3]:\n\n" +
                "SEGUNDO AVISO DE SEGURANÇA:\n\n" +
                "Esta operação é 100% IRREVERSÍVEL!\n\n" +
                "Todos os dados gravados no Disco {0} ({1} {2}) serão PERDIDOS PERMANENTEMENTE e a tabela de partições será destruída.\n\n" +
                "Você verificou e tem ABSOLUTA CERTEZA de que escolheu o disco correto?\n\n" +
                "Deseja fechar esta janela e avançar para a confirmação final? (Confirmação 2 de 3)",
                disk.DiskNumber,
                disk.Vendor,
                disk.Product
            );

            var res2 = MessageBox.Show(msg2, "Confirmação [2 de 3] - Perda Irreversível de Dados", MessageBoxButtons.YesNo, MessageBoxIcon.Stop, MessageBoxDefaultButton.Button2);
            if (res2 != DialogResult.Yes)
            {
                LogText("Operação de limpeza cancelada na confirmação 2.");
                return;
            }

            // ==========================================
            // CONFIRMAÇÃO 3 DE 3 (Janela anterior fecha, abre esta)
            // ==========================================
            string msg3 = string.Format(
                "❓ CONFIRMAÇÃO FINAL DEFINITIVA - CONFIRMAÇÃO [3 de 3]:\n\n" +
                "ESTA É A SUA ÚLTIMA CHANCE DE DESISTIR!\n\n" +
                "Ao clicar em [SIM], o WinNoDisk executará a limpeza imediata do Disco {0}, convertendo-o para GPT e criando a partição EFI (100MB FAT32) + partição primária de sistema (NTFS) pronta para receber o Windows.\n\n" +
                "• Clique em [SIM] para EXECUTAR A LIMPEZA E FORMATAÇÃO AGORA.\n" +
                "• Clique em [NÃO] para ABORTAR e manter seus dados intactos.",
                disk.DiskNumber
            );

            var res3 = MessageBox.Show(msg3, "Confirmação [3 de 3] - Confirmação Definitiva", MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation, MessageBoxDefaultButton.Button2);
            if (res3 != DialogResult.Yes)
            {
                LogText("Operação de limpeza cancelada na confirmação final (3).");
                return;
            }

            // Executar limpeza e particionamento
            ExecuteDiskClean(disk);
        }

        private void ExecuteDiskClean(DiskInfo disk)
        {
            SetBusy(true);

            LogText("\n=======================================================");
            LogText(string.Format("Iniciando limpeza e preparação do Disco {0} via Diskpart...", disk.DiskNumber));
            LogText("=======================================================");

            new Thread(() =>
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine(string.Format("select disk {0}", disk.DiskNumber));
                    sb.AppendLine("online disk noerr");
                    sb.AppendLine("attributes disk clear readonly noerr");
                    sb.AppendLine("clean");
                    sb.AppendLine("convert gpt"); // já cria a partição reservada (MSR)
                    sb.AppendLine("create partition efi size=100");
                    sb.AppendLine("format quick fs=fat32 label=\"ESP\"");
                    sb.AppendLine("create partition primary");
                    sb.AppendLine("format quick fs=ntfs label=\"Windows\"");
                    sb.AppendLine("assign");

                    var result = RunDestructiveDiskpart(disk, sb.ToString());
                    string output = result.Output;

                    Invoke(new Action(() =>
                    {
                        SetBusy(false);

                        LogText("Saída do Diskpart:\n" + output.Trim());

                        bool success = result.ExitCode == 0;

                        if (success)
                        {
                            LogText(string.Format("Disco {0} limpo, convertido para GPT e particionado com sucesso!", disk.DiskNumber));
                            MessageBox.Show(
                                string.Format(
                                    "O Disco {0} foi completamente limpo e preparado com sucesso!\n\n" +
                                    "Estrutura criada:\n" +
                                    "• Tabela de Partições: GPT\n" +
                                    "• Partição 1: Microsoft Reserved (16 MB MSR)\n" +
                                    "• Partição 2: EFI System Partition (100 MB FAT32)\n" +
                                    "• Partição 3: Windows (NTFS com letra de unidade atribuída)\n\n" +
                                    "O disco está 100% pronto para receber a instalação do Windows!",
                                    disk.DiskNumber),
                                "Limpeza Concluída com Sucesso",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                        else
                        {
                            LogText(string.Format("[ERRO] O Diskpart parou com erro (código {0}). O disco pode ter ficado sem partições.", result.ExitCode));
                            MessageBox.Show(
                                "A preparação do disco NÃO foi concluída. O disco pode ter ficado sem partições.\n\nDetalhes do Diskpart:\n\n" + output,
                                "Falha na Preparação do Disco",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Error);
                        }

                        // Recarregar os discos em ambas as abas
                        LoadDiskData();
                    }));
                }
                catch (Exception ex)
                {
                    Invoke(new Action(() =>
                    {
                        SetBusy(false);

                        LogText("[ERRO CRÍTICO] Falha ao executar Diskpart: " + ex.Message);
                        MessageBox.Show("Falha ao executar limpeza do disco: " + ex.Message, "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }));
                }
            }).Start();
        }

        #region Disk Conversion Helpers (MBR / GPT)

        private void ConvertSelectedDisk(DiskInfo disk)
        {
            if (!IsRunningAsAdmin())
            {
                MessageBox.Show("A conversão da tabela de partições do disco exige privilégios de Administrador.\n\nClique no botão 'Executar como Administrador' no topo da janela.",
                    "Permissão Necessária", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (disk == null)
            {
                MessageBox.Show("Por favor, selecione primeiro um disco na lista.", "Nenhum Disco Selecionado", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!CheckDiskStillPresent(disk)) return;

            // ==========================================
            // VERIFICAÇÃO DO DISCO DO SISTEMA ATIVO
            // ==========================================
            string sysDrive = Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\'); // e.g. "C:"
            bool isCurrentSystemDisk = false;

            foreach (var part in disk.Partitions)
            {
                foreach (var vol in part.Volumes)
                {
                    if (vol.DriveLetter.Equals(sysDrive, StringComparison.OrdinalIgnoreCase))
                    {
                        isCurrentSystemDisk = true;
                        break;
                    }
                }
                if (isCurrentSystemDisk) break;
            }

            if (!isCurrentSystemDisk && _volumeMappings != null)
            {
                foreach (var vm in _volumeMappings)
                {
                    if (vm.DiskNumber == disk.DiskNumber && vm.DriveLetter.Equals(sysDrive, StringComparison.OrdinalIgnoreCase))
                    {
                        isCurrentSystemDisk = true;
                        break;
                    }
                }
            }

            if (isCurrentSystemDisk)
            {
                if (disk.IsGpt)
                {
                    MessageBox.Show(
                        string.Format(
                            "🛑 OPERAÇÃO BLOQUEADA POR SEGURANÇA!\n\n" +
                            "O disco selecionado (Disco {0}) contém a instalação atual do Windows em execução ({1}) em modo UEFI/GPT.\n\n" +
                            "Converter o disco do sistema ativo para MBR destruiria imediatamente os arquivos de inicialização do Windows e tornaria o computador inoperante.\n\n" +
                            "Por motivos de segurança, o WinNoDisk não permite converter o disco do sistema ativo para MBR.",
                            disk.DiskNumber, sysDrive),
                        "Disco do Sistema Ativo (GPT)",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Stop);
                    return;
                }
                else
                {
                    // Disco do sistema é MBR: oferecer MBR2GPT oficial não-destrutivo!
                    var mbr2gptPrompt = MessageBox.Show(
                        string.Format(
                            "DISCO DO SISTEMA ATIVO DETECTADO (MBR):\n\n" +
                            "O Disco {0} contém o Windows ativo ({1}) no padrão legado MBR.\n\n" +
                            "Deseja tentar a conversão NÃO-DESTRUTIVA para GPT utilizando o utilitário oficial da Microsoft (MBR2GPT)?\n\n" +
                            "• MBR2GPT preservará todos os seus arquivos, criará a partição EFI e converterá a tabela de partições.\n" +
                            "• Certifique-se de que sua placa-mãe suporta boot UEFI antes de prosseguir.\n\n" +
                            "Deseja iniciar a conversão do sistema via MBR2GPT?",
                            disk.DiskNumber, sysDrive),
                        "Conversão Não-Destrutiva MBR2GPT",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);

                    if (mbr2gptPrompt == DialogResult.Yes)
                    {
                        ExecuteMbr2Gpt(disk);
                    }
                    return;
                }
            }

            // ==========================================
            // DISCO SECUNDÁRIO / EXTERNO
            // ==========================================
            string currentStyle = disk.IsGpt ? "GPT" : "MBR";
            string targetStyle = disk.IsGpt ? "MBR" : "GPT";

            string descInfo = (targetStyle == "GPT")
                ? "• Vantagens do GPT: Padrão moderno (UEFI), suporta discos > 2 TB, até 128 partições, maior confiabilidade."
                : "• Características do MBR: Padrão legado (BIOS clássico), limitado a 2 TB e até 4 partições primárias.";

            string confirmMsg = string.Format(
                "CONVERSÃO DE DISCO: [{0} ➔ {1}]\n\n" +
                "Você selecionou para conversão o Disco {2}:\n" +
                "• Dispositivo: {3} {4}\n" +
                "• Capacidade: {5}\n" +
                "• Tabela Atual: {0}\n" +
                "• Tabela de Destino: {1}\n\n" +
                "{6}\n\n" +
                "⚠️ ATENÇÃO: Para converter a tabela de partições, as partições atuais serão limpas e o disco será reestruturado em {1}.\n\n" +
                "Deseja prosseguir com a conversão para {1}?",
                currentStyle, targetStyle, disk.DiskNumber, disk.Vendor, disk.Product, FormatBytes(disk.TotalSizeBytes), descInfo
            );

            var res1 = MessageBox.Show(confirmMsg, string.Format("Converter Disco {0} para {1}", disk.DiskNumber, targetStyle), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (res1 != DialogResult.Yes)
            {
                LogText("Conversão de disco cancelada pelo usuário.");
                return;
            }

            // Opção de particionamento automático
            string partPrompt = string.Format(
                "ESTRUTURA DE PARTIÇÕES:\n\n" +
                "Após converter o Disco {0} para {1}, deseja que o WinNoDisk crie automaticamente as partições formatadas prontas para uso?\n\n" +
                "• [SIM] = Converter para {1} e já criar partição formatada pronta (com letra de unidade)\n" +
                "• [NÃO] = Apenas converter para {1} (deixar o disco como espaço não-alocado vazio)\n" +
                "• [CANCELAR] = Abortar toda a operação",
                disk.DiskNumber, targetStyle
            );

            var resPart = MessageBox.Show(partPrompt, "Configuração de Partições", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (resPart == DialogResult.Cancel)
            {
                LogText("Operação de conversão abortada.");
                return;
            }

            bool autoPartition = (resPart == DialogResult.Yes);

            ExecuteDiskConversion(disk, targetStyle, autoPartition);
        }

        private void ExecuteDiskConversion(DiskInfo disk, string targetStyle, bool autoPartition)
        {
            SetBusy(true);

            LogText("\n=======================================================");
            LogText(string.Format("Iniciando conversão do Disco {0} para {1} via Diskpart...", disk.DiskNumber, targetStyle));
            LogText("=======================================================");

            new Thread(() =>
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine(string.Format("select disk {0}", disk.DiskNumber));
                    sb.AppendLine("online disk noerr");
                    sb.AppendLine("attributes disk clear readonly noerr");
                    sb.AppendLine("clean");

                    if (targetStyle.Equals("GPT", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine("convert gpt"); // já cria a partição reservada (MSR)
                        if (autoPartition)
                        {
                            sb.AppendLine("create partition efi size=100");
                            sb.AppendLine("format quick fs=fat32 label=\"ESP\"");
                            sb.AppendLine("create partition primary");
                            sb.AppendLine("format quick fs=ntfs label=\"Windows\"");
                            sb.AppendLine("assign");
                        }
                    }
                    else
                    {
                        sb.AppendLine("convert mbr");
                        if (autoPartition)
                        {
                            sb.AppendLine("create partition primary");
                            sb.AppendLine("format quick fs=ntfs label=\"Windows\"");
                            sb.AppendLine("active");
                            sb.AppendLine("assign");
                        }
                    }

                    var result = RunDestructiveDiskpart(disk, sb.ToString());
                    string output = result.Output;

                    Invoke(new Action(() =>
                    {
                        SetBusy(false);

                        LogText("Saída do Diskpart:\n" + output.Trim());

                        bool success = result.ExitCode == 0;

                        if (success)
                        {
                            LogText(string.Format("Disco {0} convertido para {1} com sucesso!", disk.DiskNumber, targetStyle));
                            string partMsg = autoPartition
                                ? (targetStyle == "GPT"
                                    ? "\n\nEstrutura de partições criada:\n• Partição 1: MSR (16 MB)\n• Partição 2: EFI System Partition (100 MB FAT32)\n• Partição 3: Windows (NTFS com letra de unidade)"
                                    : "\n\nEstrutura de partições criada:\n• Partição 1: Primária Ativa / Bootável (NTFS com letra de unidade)")
                                : "\n\nO disco foi convertido e mantido como espaço não-alocado (vazio).";

                            MessageBox.Show(
                                string.Format("O Disco {0} foi convertido para {1} com sucesso!{2}", disk.DiskNumber, targetStyle, partMsg),
                                "Conversão Concluída",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                        else
                        {
                            LogText(string.Format("[ERRO] O Diskpart parou com erro (código {0}). O disco pode ter ficado sem partições.", result.ExitCode));
                            MessageBox.Show("A conversão NÃO foi concluída. O disco pode ter ficado sem partições.\n\nDetalhes do Diskpart:\n\n" + output, "Falha na Conversão", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }

                        // Recarregar os discos
                        LoadDiskData();
                    }));
                }
                catch (Exception ex)
                {
                    Invoke(new Action(() =>
                    {
                        SetBusy(false);

                        LogText("[ERRO CRÍTICO] Falha na conversão: " + ex.Message);
                        MessageBox.Show("Falha ao converter disco: " + ex.Message, "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }));
                }
            }).Start();
        }

        private void ExecuteMbr2Gpt(DiskInfo disk)
        {
            SetBusy(true);

            LogText("\n=======================================================");
            LogText(string.Format("Iniciando MBR2GPT no Disco do Sistema {0}...", disk.DiskNumber));
            LogText("=======================================================");

            new Thread(() =>
            {
                try
                {
                    EnsureSameDisk(disk);
                    var result = RunProcess("mbr2gpt.exe", string.Format("/convert /disk:{0} /allowFullOS", disk.DiskNumber));
                    string output = result.Output;

                    Invoke(new Action(() =>
                    {
                        SetBusy(false);

                        LogText("Saída do MBR2GPT:\n" + output.Trim());

                        if (result.ExitCode == 0)
                        {
                            LogText("Conversão MBR2GPT concluída com sucesso!");
                            MessageBox.Show(
                                "A conversão do disco do sistema para GPT foi concluída com sucesso!\n\n" +
                                "IMPORTANTE: Antes de reiniciar, certifique-se de configurar a BIOS/Firmware da sua placa-mãe para o modo UEFI em vez de Legacy BIOS.",
                                "MBR2GPT Concluído",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                        else
                        {
                            LogText(string.Format("[ERRO] O MBR2GPT falhou (código {0}). Verifique a saída acima.", result.ExitCode));
                            MessageBox.Show("A conversão NÃO foi concluída:\n\n" + output, "MBR2GPT", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }

                        LoadDiskData();
                    }));
                }
                catch (Exception ex)
                {
                    Invoke(new Action(() =>
                    {
                        SetBusy(false);

                        LogText("[ERRO] Falha ao executar MBR2GPT: " + ex.Message);
                        MessageBox.Show("Erro ao executar MBR2GPT: " + ex.Message, "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }));
                }
            }).Start();
        }

        #endregion

        private void LogText(string text)
        {
            if (_rtbLog != null && !_rtbLog.IsDisposed)
            {
                if (_rtbLog.InvokeRequired)
                {
                    _rtbLog.Invoke(new Action(() => LogText(text)));
                    return;
                }
                _rtbLog.AppendText(text + "\n");
                _rtbLog.ScrollToCaret();
            }
        }

        #endregion

        #endregion

        #region Scanning & Inspector Helpers

        private void LoadDiskData()
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                var mappings = DiscoverVolumeMappings();
                ShowDisks(mappings, ScanPhysicalDisks(mappings));
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        // Refaz as listas mantendo o que o usuário escolheu. Se o disco escolhido sumiu, nada fica selecionado:
        // pular para o primeiro faria o próximo clique agir no disco do Windows.
        private void ShowDisks(List<VolumeMapping> mappings, List<DiskInfo> disks)
        {
            var inspectedDisk = _cbDisks.SelectedItem as DiskInfo;
            var targetDisk = _cbTargetDisks.SelectedItem as DiskInfo;
            var systemPart = GetSelectedPartition(_cbTargetSystemPart);
            var bootPart = GetSelectedPartition(_cbTargetEspPart);

            _volumeMappings = mappings;
            _loadedDisks = disks;
            _diskListStamp++;

            _cbDisks.Items.Clear();
            _cbTargetDisks.Items.Clear();
            foreach (var d in disks)
            {
                _cbDisks.Items.Add(d);
                _cbTargetDisks.Items.Add(d);
            }

            int first = (!_disksLoaded && disks.Count > 0) ? 0 : -1;
            _disksLoaded = true;
            _cbDisks.SelectedIndex = inspectedDisk != null ? disks.FindIndex(d => IsSameDevice(d, inspectedDisk)) : first;
            _cbTargetDisks.SelectedIndex = targetDisk != null ? disks.FindIndex(d => IsSameDevice(d, targetDisk)) : first;

            if (_cbDisks.SelectedIndex < 0)
            {
                _lblDiskDetails.Text = "Nenhum disco selecionado.";
                _partitionBar.SetDisk(null);
                _lvPartitions.Items.Clear();
            }

            var newTarget = _cbTargetDisks.SelectedItem as DiskInfo;
            if (newTarget == null)
            {
                _cbTargetSystemPart.Items.Clear();
                _cbTargetEspPart.Items.Clear();
                UpdateInstallModeUI();
            }
            else if (targetDisk != null && GetDiskIdentity(newTarget) == GetDiskIdentity(targetDisk))
            {
                SelectPartition(_cbTargetSystemPart, systemPart);
                SelectPartition(_cbTargetEspPart, bootPart);
            }
        }

        private static PartitionInfo GetSelectedPartition(ComboBox combo)
        {
            return combo.SelectedItem == null ? null : ((KeyValuePair<PartitionInfo, string>)combo.SelectedItem).Key;
        }

        private static void SelectPartition(ComboBox combo, PartitionInfo wanted)
        {
            if (wanted == null) return;
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (((KeyValuePair<PartitionInfo, string>)combo.Items[i]).Key.StartingOffset == wanted.StartingOffset)
                    combo.SelectedIndex = i;
            }
        }

        // A tabela de partições muda numa limpeza, então compara só o dispositivo
        private static bool IsSameDevice(DiskInfo a, DiskInfo b)
        {
            return a.DiskNumber == b.DiskNumber && a.Product == b.Product
                && a.SerialNumber == b.SerialNumber && a.TotalSizeBytes == b.TotalSizeBytes;
        }

        private void OnDiskSelectionChanged(object sender, EventArgs e)
        {
            var disk = _cbDisks.SelectedItem as DiskInfo;
            if (disk == null) return;

            string desc = string.Format(
                "Modelo: {0} {1} | Barramento: {2} | Mídia: {3}\n" +
                "Capacidade: {4} ({5:N0} bytes) | Setor Físico: {6} bytes\n" +
                "Tabela de Partições: {7} {8}",
                disk.Vendor, disk.Product, disk.BusType, disk.IsRemovable ? "Removível (USB/SD)" : "Fixa",
                FormatBytes(disk.TotalSizeBytes), disk.TotalSizeBytes, disk.BytesPerSector,
                disk.IsGpt ? "GPT" : "MBR",
                disk.IsGpt ? ("[GUID: " + disk.GptDiskGuid + "]") : ("[Assinatura: 0x" + disk.MbrSignature.ToString("X8") + "]")
            );

            if (!string.IsNullOrEmpty(disk.AccessWarning))
                desc += "\n" + disk.AccessWarning;

            _lblDiskDetails.Text = desc;
            _partitionBar.SetDisk(disk);

            _lvPartitions.Items.Clear();
            foreach (var part in disk.Partitions)
            {
                string vol = "-";
                string free = "-";
                string fs = "-";
                string label = part.GptName ?? "";

                if (part.Volumes.Count > 0)
                {
                    var v = part.Volumes[0];
                    vol = v.DriveLetter;
                    free = FormatBytes((long)v.FreeBytes);
                    fs = v.FileSystem;
                    if (!string.IsNullOrEmpty(v.Label))
                        label = v.Label;
                }

                var item = new ListViewItem(part.PartitionNumber.ToString());
                item.SubItems.Add(part.GetFriendlyType());
                item.SubItems.Add(FormatBytes(part.PartitionLength));
                item.SubItems.Add(FormatBytes(part.StartingOffset));
                item.SubItems.Add(vol);
                item.SubItems.Add(free);
                item.SubItems.Add(fs);
                item.SubItems.Add(label);

                _lvPartitions.Items.Add(item);
            }
        }

        private void RestartAsAdmin()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                Application.Exit();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Não foi possível solicitar elevação: " + ex.Message, "Erro UAC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static bool IsRunningAsAdmin()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal p = new WindowsPrincipal(id);
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static List<VolumeMapping> DiscoverVolumeMappings()
        {
            var list = new List<VolumeMapping>();
            DriveInfo[] drives = DriveInfo.GetDrives();

            foreach (var drive in drives)
            {
                string letter = drive.Name.TrimEnd('\\');
                string volumePath = @"\\.\" + letter;

                using (SafeFileHandle hVol = CreateFile(
                    volumePath,
                    0,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero))
                {
                    if (hVol.IsInvalid) continue;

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

                                    try
                                    {
                                        var volBuf = new StringBuilder(260);
                                        var fsBuf = new StringBuilder(260);
                                        uint s, m, f;
                                        if (GetVolumeInformation(drive.Name, volBuf, volBuf.Capacity, out s, out m, out f, fsBuf, fsBuf.Capacity))
                                        {
                                            vm.Label = volBuf.ToString();
                                            vm.FileSystem = fsBuf.ToString();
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

        private static List<DiskInfo> ScanPhysicalDisks(List<VolumeMapping> volumeMappings)
        {
            var results = new List<DiskInfo>();

            for (int diskIndex = 0; diskIndex < 64; diskIndex++)
            {
                string devicePath = string.Format(@"\\.\PhysicalDrive{0}", diskIndex);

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
                    if (Marshal.GetLastWin32Error() == 5)
                    {
                        hDisk = CreateFile(
                            devicePath,
                            0,
                            FILE_SHARE_READ | FILE_SHARE_WRITE,
                            IntPtr.Zero,
                            OPEN_EXISTING,
                            0,
                            IntPtr.Zero);
                        warning = "Acesso restrito (Execute como Administrador para layout de baixo nível)";
                    }
                    else continue;
                }

                if (hDisk.IsInvalid) continue;

                using (hDisk)
                {
                    var info = new DiskInfo
                    {
                        DiskNumber = diskIndex,
                        DevicePath = devicePath,
                        AccessWarning = warning
                    };

                    QueryStorageProperties(hDisk, info);
                    QueryGeometry(hDisk, info);
                    QueryDriveLayout(hDisk, info);
                    CorrelateVolumes(info, volumeMappings);

                    results.Add(info);
                }
            }

            return results;
        }

        private static void QueryStorageProperties(SafeFileHandle hDisk, DiskInfo info)
        {
            int querySize = 12;
            IntPtr pQuery = Marshal.AllocHGlobal(querySize);
            Marshal.WriteInt32(pQuery, 0, 0);
            Marshal.WriteInt32(pQuery, 4, 0);
            Marshal.WriteInt32(pQuery, 8, 0);

            int outBufferSize = 16384;
            IntPtr pOut = Marshal.AllocHGlobal(outBufferSize);
            try
            {
                uint bytesReturned;
                bool ok = DeviceIoControl(hDisk, IOCTL_STORAGE_QUERY_PROPERTY, pQuery, (uint)querySize,
                    pOut, (uint)outBufferSize, out bytesReturned, IntPtr.Zero);

                if (ok && bytesReturned >= 32)
                {
                    info.IsRemovable = (Marshal.ReadByte(pOut, 10) != 0);
                    uint vOff = (uint)Marshal.ReadInt32(pOut, 12);
                    uint pOff = (uint)Marshal.ReadInt32(pOut, 16);
                    uint rOff = (uint)Marshal.ReadInt32(pOut, 20);
                    uint sOff = (uint)Marshal.ReadInt32(pOut, 24);
                    int busVal = Marshal.ReadInt32(pOut, 28);

                    if (Enum.IsDefined(typeof(STORAGE_BUS_TYPE), busVal))
                        info.BusType = (STORAGE_BUS_TYPE)busVal;

                    info.Vendor = ReadAscii(pOut, vOff, bytesReturned);
                    info.Product = ReadAscii(pOut, pOff, bytesReturned);
                    info.Revision = ReadAscii(pOut, rOff, bytesReturned);
                    info.SerialNumber = ReadAscii(pOut, sOff, bytesReturned);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pQuery);
                Marshal.FreeHGlobal(pOut);
            }
        }

        private static string ReadAscii(IntPtr basePtr, uint offset, uint maxLen)
        {
            if (offset == 0 || offset >= maxLen) return "";
            IntPtr strPtr = new IntPtr(basePtr.ToInt64() + offset);
            string s = Marshal.PtrToStringAnsi(strPtr);
            return s != null ? s.Trim() : "";
        }

        private static void QueryGeometry(SafeFileHandle hDisk, DiskInfo info)
        {
            int size = 256;
            IntPtr pGeom = Marshal.AllocHGlobal(size);
            try
            {
                uint bytesReturned;
                if (DeviceIoControl(hDisk, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, IntPtr.Zero, 0, pGeom, (uint)size, out bytesReturned, IntPtr.Zero) && bytesReturned >= 32)
                {
                    info.BytesPerSector = (uint)Marshal.ReadInt32(pGeom, 20);
                    info.TotalSizeBytes = Marshal.ReadInt64(pGeom, 24);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pGeom);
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
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    ok = DeviceIoControl(hDisk, IOCTL_DISK_GET_DRIVE_LAYOUT_EX, IntPtr.Zero, 0, pLayout, (uint)bufSize, out bytesReturned, IntPtr.Zero);
                    if (ok) break;

                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_INSUFFICIENT_BUFFER || err == ERROR_MORE_DATA)
                    {
                        bufSize *= 2;
                        Marshal.FreeHGlobal(pLayout);
                        pLayout = Marshal.AllocHGlobal(bufSize);
                    }
                    else break;
                }

                if (!ok || bytesReturned < 48) return;

                uint style = (uint)Marshal.ReadInt32(pLayout, 0);
                uint count = (uint)Marshal.ReadInt32(pLayout, 4);
                info.IsGpt = (style == 1);

                if (info.IsGpt)
                {
                    byte[] gBytes = new byte[16];
                    Marshal.Copy(new IntPtr(pLayout.ToInt64() + 8), gBytes, 0, 16);
                    info.GptDiskGuid = new Guid(gBytes);
                }
                else
                {
                    info.MbrSignature = (uint)Marshal.ReadInt32(pLayout, 8);
                }

                int entryOffset = 48;
                int structSize = 144;
                for (int i = 0; i < count; i++)
                {
                    int off = entryOffset + (i * structSize);
                    if (off + structSize > bytesReturned) break;

                    uint pStyle = (uint)Marshal.ReadInt32(pLayout, off);
                    long start = Marshal.ReadInt64(pLayout, off + 8);
                    long len = Marshal.ReadInt64(pLayout, off + 16);
                    int num = Marshal.ReadInt32(pLayout, off + 24);

                    if (len <= 0) continue;

                    var p = new PartitionInfo
                    {
                        PartitionNumber = num,
                        StartingOffset = start,
                        PartitionLength = len,
                        IsGpt = (pStyle == 1)
                    };

                    if (p.IsGpt)
                    {
                        byte[] typeG = new byte[16];
                        Marshal.Copy(new IntPtr(pLayout.ToInt64() + off + 32), typeG, 0, 16);
                        p.GptTypeGuid = new Guid(typeG);

                        byte[] idG = new byte[16];
                        Marshal.Copy(new IntPtr(pLayout.ToInt64() + off + 48), idG, 0, 16);
                        p.GptIdGuid = new Guid(idG);

                        p.GptAttributes = (ulong)Marshal.ReadInt64(pLayout, off + 64);
                        IntPtr namePtr = new IntPtr(pLayout.ToInt64() + off + 72);
                        p.GptName = Marshal.PtrToStringUni(namePtr, 36).TrimEnd('\0');
                    }
                    else
                    {
                        p.MbrType = Marshal.ReadByte(pLayout, off + 32);
                        p.MbrBootable = (Marshal.ReadByte(pLayout, off + 33) != 0);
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
                if (vm.DiskNumber != disk.DiskNumber) continue;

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

                if (!matched && disk.Partitions.Count == 1)
                {
                    disk.Partitions[0].Volumes.Add(vm);
                }
            }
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

        #endregion

        [STAThread]
        public static void Main(string[] args)
        {
            if (!IsRunningAsAdmin())
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        UseShellExecute = true,
                        Verb = "runas",
                        Arguments = (args != null && args.Length > 0) ? string.Join(" ", args) : ""
                    };
                    Process.Start(psi);
                }
                catch (Win32Exception)
                {
                    MessageBox.Show(
                        "O WinNoDisk requer privilégios de Administrador para acessar discos físicos e gerenciar partições.\n\nO aplicativo não pode ser iniciado sem permissão administrativa.",
                        "Privilégio de Administrador Obrigatório",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        "Falha ao solicitar privilégios de Administrador:\n" + ex.Message,
                        "Erro UAC",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new WinNoDiskForm());
        }
    }
}
