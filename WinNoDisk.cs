using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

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
                if (_currentDisk == null || _currentDisk.Partitions.Count == 0 || _currentDisk.TotalSizeBytes <= 0)
                    return null;

                int availableWidth = Width - 8;
                long totalSize = _currentDisk.TotalSizeBytes;
                int currentX = 4;

                for (int i = 0; i < _currentDisk.Partitions.Count; i++)
                {
                    if (currentX >= Width - 4) break;

                    var p = _currentDisk.Partitions[i];
                    int partW = (int)((double)p.PartitionLength / totalSize * availableWidth);
                    if (partW < 35) partW = 35;

                    if (currentX + partW > Width - 4)
                        partW = Math.Max(10, (Width - 4) - currentX);

                    if (x >= currentX && x <= currentX + partW)
                        return p;

                    currentX += partW + 2;
                }

                return null;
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

                int availableWidth = Width - 8;
                long totalSize = _currentDisk.TotalSizeBytes;
                if (totalSize <= 0) totalSize = 1;

                int currentX = 4;
                int barY = 4;
                int barH = Height - 8;

                for (int i = 0; i < _currentDisk.Partitions.Count; i++)
                {
                    if (currentX >= Width - 4) break;

                    var p = _currentDisk.Partitions[i];
                    int partW = (int)((double)p.PartitionLength / totalSize * availableWidth);
                    if (partW < 35) partW = 35;

                    if (currentX + partW > Width - 4)
                        partW = Math.Max(10, (Width - 4) - currentX);

                    if (partW <= 0) break;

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

        private string _mountedIsoDriveLetter = null;
        private string _discoveredInstallWimPath = null;
        private string _discoveredBootWimPath = null;
        private string _discoveredBootSdiPath = null;
        private BackgroundWorker _installWorker;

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
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Unmount ISO if mounted
            if (!string.IsNullOrEmpty(_mountedIsoDriveLetter) && !string.IsNullOrEmpty(_txtIsoPath.Text))
            {
                DismountIso(_txtIsoPath.Text.Trim());
            }
            base.OnFormClosing(e);
        }

        private void InitializeComponent()
        {
            Text = "WinNoDisk - Inspetor e Instalador Autônomo de Windows";
            Width = 1000;
            Height = 720;
            StartPosition = FormStartPosition.CenterScreen;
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

            _tabInstall = new TabPage("💿 Reinstalar Windows (PreOS)");
            _tabInstall.BackColor = Color.FromArgb(30, 30, 46);
            _tabInstall.Padding = new Padding(15);
            _tabControl.TabPages.Add(_tabInstall);

            _tabInspector = new TabPage("🔍 Inspetor de Discos");
            _tabInspector.BackColor = Color.FromArgb(30, 30, 46);
            _tabInspector.Padding = new Padding(15);
            _tabControl.TabPages.Add(_tabInspector);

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
            _cbEditions.Items.Clear();
            _lblIsoInfo.Text = "Analisando imagem...";
            _lblIsoInfo.ForeColor = Color.Yellow;
            Cursor = Cursors.WaitCursor;

            new Thread(() =>
            {
                string ext = Path.GetExtension(imagePath).ToLowerInvariant();
                string wimToInspect = null;

                if (ext == ".iso")
                {
                    // Dismount any prior
                    if (!string.IsNullOrEmpty(_mountedIsoDriveLetter))
                    {
                        DismountIso(imagePath);
                    }

                    string driveLetter = MountIso(imagePath);
                    if (string.IsNullOrEmpty(driveLetter))
                    {
                        Invoke(new Action(() =>
                        {
                            _lblIsoInfo.Text = "Erro ao montar arquivo ISO no Windows.";
                            _lblIsoInfo.ForeColor = Color.Red;
                            Cursor = Cursors.Default;
                        }));
                        return;
                    }

                    _mountedIsoDriveLetter = driveLetter;
                    string sourcesDir = Path.Combine(driveLetter, "sources");
                    string candidateWim = Path.Combine(sourcesDir, "install.wim");
                    string candidateEsd = Path.Combine(sourcesDir, "install.esd");

                    if (File.Exists(candidateWim))
                        _discoveredInstallWimPath = candidateWim;
                    else if (File.Exists(candidateEsd))
                        _discoveredInstallWimPath = candidateEsd;

                    string bootWim = Path.Combine(sourcesDir, "boot.wim");
                    if (File.Exists(bootWim)) _discoveredBootWimPath = bootWim;

                    string bootSdi = Path.Combine(driveLetter, "boot", "boot.sdi");
                    if (File.Exists(bootSdi)) _discoveredBootSdiPath = bootSdi;

                    wimToInspect = _discoveredInstallWimPath;
                }
                else if (ext == ".wim" || ext == ".esd")
                {
                    _discoveredInstallWimPath = imagePath;
                    wimToInspect = imagePath;
                }

                if (string.IsNullOrEmpty(wimToInspect) || !File.Exists(wimToInspect))
                {
                    Invoke(new Action(() =>
                    {
                        _lblIsoInfo.Text = "Não foi localizado install.wim ou install.esd na imagem selecionada.";
                        _lblIsoInfo.ForeColor = Color.Red;
                        Cursor = Cursors.Default;
                    }));
                    return;
                }

                List<WindowsEdition> editions = QueryWimEditions(wimToInspect);

                Invoke(new Action(() =>
                {
                    _cbEditions.Items.Clear();
                    foreach (var ed in editions)
                    {
                        _cbEditions.Items.Add(ed);
                    }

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
                    Cursor = Cursors.Default;
                }));
            }).Start();
        }

        private string MountIso(string isoPath)
        {
            try
            {
                string safePath = isoPath.Replace("'", "''");
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = string.Format("-NoProfile -Command \"$img = Get-DiskImage -ImagePath '{0}' -ErrorAction SilentlyContinue; if (-not $img -or -not $img.Attached) { $img = Mount-DiskImage -ImagePath '{0}' -StorageType ISO -PassThru }; ($img | Get-Volume).DriveLetter + ':'\"", safePath),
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
            _mountedIsoDriveLetter = null;
        }

        private List<WindowsEdition> QueryWimEditions(string wimPath)
        {
            var list = new List<WindowsEdition>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "dism.exe",
                    Arguments = string.Format("/Get-WimInfo /WimFile:\"{0}\"", wimPath),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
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
                _lblInstallModeInfo.Text = "Selecione a partição destino para determinar o modo.";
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
                    p.KeepOld ? "Preservar arquivos em Windows.old (Recomendado)" : "Instalação Limpa"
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
                    p.KeepOld ? "Preservar dados anteriores em Windows.old" : "Instalação Limpa"
                );
            }

            if (MessageBox.Show(confirmMsg, "Confirmação de Instalação", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            _btnStartInstall.Enabled = false;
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
                _btnStartInstall.Enabled = true;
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

            if (p.IsCurrentSystemDrive)
            {
                // ==========================================
                // MODO 1: REINSTALAÇÃO PREOS (DISCO ATUAL C:)
                // ==========================================
                worker.ReportProgress(5, "[1/5] Validando imagens de origem para o ambiente PreOS...");

                string preOsDir = @"C:\$WinNoDisk$";
                if (!Directory.Exists(preOsDir))
                    Directory.CreateDirectory(preOsDir);

                if (string.IsNullOrEmpty(p.BootWimPath) || !File.Exists(p.BootWimPath))
                    throw new Exception("Arquivo boot.wim (WinPE) não encontrado na ISO.");

                if (string.IsNullOrEmpty(p.BootSdiPath) || !File.Exists(p.BootSdiPath))
                    throw new Exception("Arquivo boot.sdi não encontrado na ISO.");

                // 2. Copy boot.sdi
                worker.ReportProgress(10, "[2/5] Copiando boot.sdi...");
                string targetBootSdi = Path.Combine(preOsDir, "boot.sdi");
                File.Copy(p.BootSdiPath, targetBootSdi, true);

                // 3. Copy boot.wim with progress
                worker.ReportProgress(15, "[2/5] Copiando WinPE boot.wim para PreOS...");
                string targetBootWim = Path.Combine(preOsDir, "boot.wim");
                CopyFileWithProgress(p.BootWimPath, targetBootWim, worker, 15, 30, "Copiando boot.wim");

                // 4. Copy install image (wim/esd) with progress
                string installFileName = Path.GetFileName(p.InstallImagePath);
                string targetInstallImg = Path.Combine(preOsDir, installFileName);
                worker.ReportProgress(30, string.Format("[2/5] Copiando imagem do Windows ({0}) para {1}...", installFileName, preOsDir));

                if (!File.Exists(targetInstallImg) || new FileInfo(targetInstallImg).Length != new FileInfo(p.InstallImagePath).Length)
                {
                    CopyFileWithProgress(p.InstallImagePath, targetInstallImg, worker, 30, 65, "Copiando " + installFileName);
                }
                else
                {
                    worker.ReportProgress(65, string.Format("Imagem {0} já existe no destino. Cópia ignorada.", installFileName));
                }

                // 5. Generate RunInstall.cmd
                worker.ReportProgress(68, "[3/5] Gerando script de instalação autônoma RunInstall.cmd...");
                string installScriptPath = Path.Combine(preOsDir, "RunInstall.cmd");

                var scriptBuilder = new StringBuilder();
                scriptBuilder.AppendLine("@echo off");
                scriptBuilder.AppendLine("title WinNoDisk - Instalador Autonomo PreOS");
                scriptBuilder.AppendLine("color 1F");
                scriptBuilder.AppendLine("echo ===============================================================================");
                scriptBuilder.AppendLine("echo   WinNoDisk - Instalador Autonomo de Windows (Ambiente PreOS)");
                scriptBuilder.AppendLine("echo ===============================================================================");
                scriptBuilder.AppendLine("echo.");
                scriptBuilder.AppendLine("set TARGET_DRIVE=%1");
                scriptBuilder.AppendLine("if \"%TARGET_DRIVE%\"==\"\" (");
                scriptBuilder.AppendLine("    for %%d in (C D E F G H I J K L M N) do (");
                scriptBuilder.AppendLine(string.Format("        if exist %%d:\\$WinNoDisk$\\{0} set TARGET_DRIVE=%%d:", installFileName));
                scriptBuilder.AppendLine("    )");
                scriptBuilder.AppendLine(")");
                scriptBuilder.AppendLine("if \"%TARGET_DRIVE%\"==\"\" (");
                scriptBuilder.AppendLine("    echo [ERRO] Nao foi possivel localizar o diretorio $WinNoDisk$ em nenhuma unidade!");
                scriptBuilder.AppendLine("    echo Abrindo prompt de comando...");
                scriptBuilder.AppendLine("    cmd.exe");
                scriptBuilder.AppendLine("    goto :eof");
                scriptBuilder.AppendLine(")");
                scriptBuilder.AppendLine("echo Unidade identificada: %TARGET_DRIVE%");
                scriptBuilder.AppendLine("echo.");

                if (p.KeepOld)
                {
                    scriptBuilder.AppendLine("echo [1/3] Preservando instalacao anterior em %TARGET_DRIVE%\\Windows.old...");
                    scriptBuilder.AppendLine("if not exist %TARGET_DRIVE%\\Windows.old mkdir %TARGET_DRIVE%\\Windows.old");
                    scriptBuilder.AppendLine("if exist \"%TARGET_DRIVE%\\Windows\" move \"%TARGET_DRIVE%\\Windows\" \"%TARGET_DRIVE%\\Windows.old\\\" >nul 2>&1");
                    scriptBuilder.AppendLine("if exist \"%TARGET_DRIVE%\\Program Files\" move \"%TARGET_DRIVE%\\Program Files\" \"%TARGET_DRIVE%\\Windows.old\\\" >nul 2>&1");
                    scriptBuilder.AppendLine("if exist \"%TARGET_DRIVE%\\Program Files (x86)\" move \"%TARGET_DRIVE%\\Program Files (x86)\" \"%TARGET_DRIVE%\\Windows.old\\\" >nul 2>&1");
                    scriptBuilder.AppendLine("if exist \"%TARGET_DRIVE%\\Users\" move \"%TARGET_DRIVE%\\Users\" \"%TARGET_DRIVE%\\Windows.old\\\" >nul 2>&1");
                    scriptBuilder.AppendLine("if exist \"%TARGET_DRIVE%\\ProgramData\" move \"%TARGET_DRIVE%\\ProgramData\" \"%TARGET_DRIVE%\\Windows.old\\\" >nul 2>&1");
                }
                else
                {
                    scriptBuilder.AppendLine("echo [1/3] Limpando pastas antigas do sistema...");
                    scriptBuilder.AppendLine("if exist \"%TARGET_DRIVE%\\Windows\" rd /s /q \"%TARGET_DRIVE%\\Windows\" >nul 2>&1");
                    scriptBuilder.AppendLine("if exist \"%TARGET_DRIVE%\\Program Files\" rd /s /q \"%TARGET_DRIVE%\\Program Files\" >nul 2>&1");
                    scriptBuilder.AppendLine("if exist \"%TARGET_DRIVE%\\Program Files (x86)\" rd /s /q \"%TARGET_DRIVE%\\Program Files (x86)\" >nul 2>&1");
                }

                scriptBuilder.AppendLine("echo [2/3] Aplicando imagem do Windows com DISM (Aguarde)...");
                scriptBuilder.AppendLine(string.Format("dism.exe /Apply-Image /ImageFile:\"%TARGET_DRIVE%\\$WinNoDisk$\\{0}\" /Index:{1} /ApplyDir:%TARGET_DRIVE%\\", installFileName, p.Edition.Index));
                scriptBuilder.AppendLine("if %ERRORLEVEL% neq 0 (");
                scriptBuilder.AppendLine("    echo [ERRO] Falha na aplicacao da imagem DISM.");
                scriptBuilder.AppendLine("    pause");
                scriptBuilder.AppendLine("    goto :eof");
                scriptBuilder.AppendLine(")");

                scriptBuilder.AppendLine("echo [3/3] Registrando BCD e Bootloader...");
                scriptBuilder.AppendLine("%TARGET_DRIVE%\\Windows\\System32\\bcdboot.exe %TARGET_DRIVE%\\Windows /f ALL");

                scriptBuilder.AppendLine("echo.");
                scriptBuilder.AppendLine("echo ===============================================================================");
                scriptBuilder.AppendLine("echo   Instalacao concluida com sucesso! Liberando espaco e reiniciando...");
                scriptBuilder.AppendLine("echo ===============================================================================");
                scriptBuilder.AppendLine(string.Format("del /f /q \"%TARGET_DRIVE%\\$WinNoDisk$\\{0}\" >nul 2>&1", installFileName));
                scriptBuilder.AppendLine("del /f /q \"%TARGET_DRIVE%\\$WinNoDisk$\\boot.wim\" >nul 2>&1");
                scriptBuilder.AppendLine("del /f /q \"%TARGET_DRIVE%\\$WinNoDisk$\\boot.sdi\" >nul 2>&1");
                scriptBuilder.AppendLine("echo Reiniciando em 5 segundos...");
                scriptBuilder.AppendLine("timeout /t 5 >nul");
                scriptBuilder.AppendLine("wpeutil reboot");

                File.WriteAllText(installScriptPath, scriptBuilder.ToString(), Encoding.Default);

                // 6. Inject startnet into boot.wim using DISM
                worker.ReportProgress(72, "[4/5] Injetando inicializador de instalação no boot.wim...");
                InjectPreOsTrigger(targetBootWim, preOsDir, worker);

                // 7. Configure BCD
                worker.ReportProgress(90, "[5/5] Registrando entrada única temporária no BCD com bcdedit...");
                ConfigureBcdRamdisk(preOsDir, "C:");

                worker.ReportProgress(100, "[CONCLUÍDO] Todos os componentes do PreOS estão configurados no disco local.");
            }
            else
            {
                // ==========================================
                // MODO 2: INSTALAÇÃO DIRETA (DISCO SECUNDÁRIO)
                // ==========================================
                if (string.IsNullOrEmpty(p.TargetDriveLetter))
                    throw new Exception("A partição destino selecionada não possui uma letra de unidade atribuída.");

                worker.ReportProgress(5, string.Format("[1/3] Preparando unidade de destino {0}...", p.TargetDriveLetter));

                if (p.KeepOld)
                {
                    worker.ReportProgress(10, string.Format("Preservando arquivos anteriores em {0}\\Windows.old...", p.TargetDriveLetter));
                    string oldDir = Path.Combine(p.TargetDriveLetter, "Windows.old");
                    if (!Directory.Exists(oldDir)) Directory.CreateDirectory(oldDir);

                    MoveDirectoryIfExists(Path.Combine(p.TargetDriveLetter, "Windows"), Path.Combine(oldDir, "Windows"));
                    MoveDirectoryIfExists(Path.Combine(p.TargetDriveLetter, "Program Files"), Path.Combine(oldDir, "Program Files"));
                    MoveDirectoryIfExists(Path.Combine(p.TargetDriveLetter, "Program Files (x86)"), Path.Combine(oldDir, "Program Files (x86)"));
                    MoveDirectoryIfExists(Path.Combine(p.TargetDriveLetter, "Users"), Path.Combine(oldDir, "Users"));
                    MoveDirectoryIfExists(Path.Combine(p.TargetDriveLetter, "ProgramData"), Path.Combine(oldDir, "ProgramData"));
                }
                else
                {
                    worker.ReportProgress(10, string.Format("Limpando arquivos da pasta do sistema em {0}...", p.TargetDriveLetter));
                    DeleteDirectoryIfExists(Path.Combine(p.TargetDriveLetter, "Windows"));
                    DeleteDirectoryIfExists(Path.Combine(p.TargetDriveLetter, "Program Files"));
                    DeleteDirectoryIfExists(Path.Combine(p.TargetDriveLetter, "Program Files (x86)"));
                }

                worker.ReportProgress(20, string.Format("[2/3] Aplicando imagem {0} na unidade {1} com DISM...", p.Edition.Name, p.TargetDriveLetter));
                string targetDir = p.TargetDriveLetter.TrimEnd('\\') + "\\";
                string dismArgs = string.Format("/Apply-Image /ImageFile:\"{0}\" /Index:{1} /ApplyDir:{2}",
                    p.InstallImagePath, p.Edition.Index, targetDir);
                RunDismWithProgress(dismArgs, worker, 20, 85);

                worker.ReportProgress(88, string.Format("[3/3] Registrando inicializador de boot com bcdboot na partição {0}...", p.TargetDriveLetter));
                bool bcdSuccess = false;
                if (p.TargetDisk != null && p.TargetDisk.IsGpt && p.TargetEspPart != null)
                {
                    string espLetter = (p.TargetEspPart.Volumes.Count > 0) ? p.TargetEspPart.Volumes[0].DriveLetter : null;
                    bool tempAssigned = false;
                    if (string.IsNullOrEmpty(espLetter))
                    {
                        string dpScript = Path.Combine(Path.GetTempPath(), string.Format("assign_esp_{0}.txt", Guid.NewGuid().ToString("N").Substring(0, 6)));
                        File.WriteAllText(dpScript, string.Format("select disk {0}\nselect partition {1}\nassign letter=S\n", p.TargetDisk.DiskNumber, p.TargetEspPart.PartitionNumber));
                        RunCommand("diskpart.exe", string.Format("/s \"{0}\"", dpScript));
                        try { File.Delete(dpScript); } catch { }
                        espLetter = "S:";
                        tempAssigned = true;
                    }

                    string bcdArgs = string.Format("\"{0}\\Windows\" /s {1} /f ALL", p.TargetDriveLetter, espLetter);
                    string bcdOut = RunCommand("bcdboot.exe", bcdArgs);
                    if (bcdOut.IndexOf("success", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        bcdOut.IndexOf("com êxito", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        bcdOut.IndexOf("sucesso", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        bcdSuccess = true;
                    }

                    if (tempAssigned)
                    {
                        string dpScript = Path.Combine(Path.GetTempPath(), string.Format("remove_esp_{0}.txt", Guid.NewGuid().ToString("N").Substring(0, 6)));
                        File.WriteAllText(dpScript, string.Format("select disk {0}\nselect partition {1}\nremove letter=S\n", p.TargetDisk.DiskNumber, p.TargetEspPart.PartitionNumber));
                        RunCommand("diskpart.exe", string.Format("/s \"{0}\"", dpScript));
                        try { File.Delete(dpScript); } catch { }
                    }
                }

                if (!bcdSuccess)
                {
                    string bcdbootArgs = string.Format("\"{0}\\Windows\" /f ALL", p.TargetDriveLetter);
                    RunCommand("bcdboot.exe", bcdbootArgs);
                }

                worker.ReportProgress(100, string.Format("[CONCLUÍDO] Windows instalado com sucesso em {0} sem reiniciar a máquina!", p.TargetDriveLetter));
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
            var psi = new ProcessStartInfo
            {
                FileName = "dism.exe",
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var proc = Process.Start(psi))
            {
                string line;
                while ((line = proc.StandardOutput.ReadLine()) != null)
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
                        worker.ReportProgress(startPercent, line.Trim());
                    }
                }
                proc.WaitForExit();
                if (proc.ExitCode != 0)
                {
                    string err = proc.StandardError.ReadToEnd();
                    throw new Exception(string.Format("DISM finalizou com erro {0}: {1}", proc.ExitCode, err));
                }
            }
        }

        private void InjectPreOsTrigger(string bootWimPath, string workDir, BackgroundWorker worker)
        {
            string mountDir = Path.Combine(workDir, "mount");
            if (!Directory.Exists(mountDir)) Directory.CreateDirectory(mountDir);

            bool isMounted = false;
            try
            {
                worker.ReportProgress(73, "Executando DISM /Cleanup-Wim e preparando montagem...");
                RunCommand("dism.exe", "/Cleanup-Wim");

                worker.ReportProgress(76, "Montando boot.wim (DISM /Mount-Wim)...");
                string mountOutput = RunCommand("dism.exe", string.Format("/Mount-Wim /WimFile:\"{0}\" /Index:1 /MountDir:\"{1}\"", bootWimPath, mountDir));

                string system32Dir = Path.Combine(mountDir, "Windows", "System32");
                if (!Directory.Exists(system32Dir))
                {
                    throw new Exception("Falha ao montar boot.wim com DISM:\n" + mountOutput);
                }
                isMounted = true;

                string startnetPath = Path.Combine(system32Dir, "startnet.cmd");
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

                File.WriteAllText(startnetPath, sb.ToString(), Encoding.Default);

                worker.ReportProgress(84, "Salvando alterações e desmontando WinPE (DISM /Unmount-Wim /Commit)...");
                string unmountOutput = RunCommand("dism.exe", string.Format("/Unmount-Wim /MountDir:\"{0}\" /Commit", mountDir));
                isMounted = false;
            }
            finally
            {
                if (isMounted)
                {
                    try { RunCommand("dism.exe", string.Format("/Unmount-Wim /MountDir:\"{0}\" /Discard", mountDir)); } catch { }
                }
                try { Directory.Delete(mountDir, true); } catch { }
            }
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

        private void ConfigureBcdRamdisk(string workDir, string stagingDrive)
        {
            stagingDrive = stagingDrive.TrimEnd('\\');

            // 1. Create ramdiskoptions (ignore if already exists)
            RunCommand("bcdedit.exe", "/create {ramdiskoptions} /d \"WinNoDisk Ramdisk\"");
            RunCommand("bcdedit.exe", string.Format("/set {{ramdiskoptions}} ramdisksdidevice partition={0}", stagingDrive));
            RunCommand("bcdedit.exe", "/set {ramdiskoptions} ramdisksdipath \\$WinNoDisk$\\boot.sdi");

            // 2. Create osloader entry
            string createOutput = RunCommand("bcdedit.exe", "/create /d \"WinNoDisk PreOS Reinstall\" /application osloader");
            var match = Regex.Match(createOutput, @"\{[0-9a-fA-F\-]{36}\}");
            if (!match.Success)
                throw new Exception("Falha ao criar entrada de bootloader no BCD: " + createOutput);

            string guid = match.Value;

            // Detect EFI vs Legacy BIOS correctly via firmware type
            bool isEfi = IsUefiEnvironment();
            string winloadPath = isEfi ? @"\Windows\system32\winload.efi" : @"\Windows\system32\winload.exe";

            // 3. Configure bootloader properties
            RunCommand("bcdedit.exe", string.Format("/set {0} device ramdisk=[{1}]\\$WinNoDisk$\\boot.wim,{{ramdiskoptions}}", guid, stagingDrive));
            RunCommand("bcdedit.exe", string.Format("/set {0} osdevice ramdisk=[{1}]\\$WinNoDisk$\\boot.wim,{{ramdiskoptions}}", guid, stagingDrive));
            RunCommand("bcdedit.exe", string.Format("/set {0} path {1}", guid, winloadPath));
            RunCommand("bcdedit.exe", string.Format("/set {0} systemroot \\Windows", guid));
            RunCommand("bcdedit.exe", string.Format("/set {0} winpe yes", guid));
            RunCommand("bcdedit.exe", string.Format("/set {0} detecthal yes", guid));

            // 4. Set as bootsequence (boot once only!)
            RunCommand("bcdedit.exe", string.Format("/bootsequence {0}", guid));
        }

        private static void MoveDirectoryIfExists(string source, string destination)
        {
            try
            {
                if (Directory.Exists(source))
                {
                    if (Directory.Exists(destination))
                    {
                        Directory.Delete(destination, true);
                    }
                    Directory.Move(source, destination);
                }
            }
            catch { }
        }

        private static void DeleteDirectoryIfExists(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
            catch { }
        }

        private string RunCommand(string exe, string args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var proc = Process.Start(psi))
            {
                string output = proc.StandardOutput.ReadToEnd() + "\n" + proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                return output;
            }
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
            Cursor = Cursors.WaitCursor;
            if (_btnCleanDisk != null) _btnCleanDisk.Enabled = false;
            if (_btnCleanDiskInspector != null) _btnCleanDiskInspector.Enabled = false;

            LogText("\n=======================================================");
            LogText(string.Format("Iniciando limpeza e preparação do Disco {0} via Diskpart...", disk.DiskNumber));
            LogText("=======================================================");

            new Thread(() =>
            {
                try
                {
                    string scriptFile = Path.Combine(Path.GetTempPath(), string.Format("win_nodisk_clean_{0}_{1}.txt", disk.DiskNumber, Guid.NewGuid().ToString("N").Substring(0, 8)));
                    var sb = new StringBuilder();
                    sb.AppendLine(string.Format("select disk {0}", disk.DiskNumber));
                    sb.AppendLine("online disk noerr");
                    sb.AppendLine("attributes disk clear readonly noerr");
                    sb.AppendLine("clean");
                    sb.AppendLine("convert gpt");
                    sb.AppendLine("create partition efi size=100");
                    sb.AppendLine("format quick fs=fat32 label=\"ESP\"");
                    sb.AppendLine("create partition msr size=16 noerr");
                    sb.AppendLine("create partition primary");
                    sb.AppendLine("format quick fs=ntfs label=\"Windows\"");
                    sb.AppendLine("assign");

                    File.WriteAllText(scriptFile, sb.ToString(), Encoding.ASCII);

                    string output = RunCommand("diskpart.exe", string.Format("/s \"{0}\"", scriptFile));

                    try { File.Delete(scriptFile); } catch { }

                    Invoke(new Action(() =>
                    {
                        Cursor = Cursors.Default;
                        if (_btnCleanDisk != null) _btnCleanDisk.Enabled = true;
                        if (_btnCleanDiskInspector != null) _btnCleanDiskInspector.Enabled = true;

                        LogText("Saída do Diskpart:\n" + output.Trim());

                        bool success = output.IndexOf("DiskPart succeeded", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       output.IndexOf("com êxito", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       output.IndexOf("formatou com êxito o volume", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (success)
                        {
                            LogText(string.Format("Disco {0} limpo, convertido para GPT e particionado com sucesso!", disk.DiskNumber));
                            MessageBox.Show(
                                string.Format(
                                    "O Disco {0} foi completamente limpo e preparado com sucesso!\n\n" +
                                    "Estrutura criada:\n" +
                                    "• Tabela de Partições: GPT\n" +
                                    "• Partição 1: EFI System Partition (100 MB FAT32)\n" +
                                    "• Partição 2: Microsoft Reserved (16 MB MSR)\n" +
                                    "• Partição 3: Windows (NTFS com letra de unidade atribuída)\n\n" +
                                    "O disco está 100% pronto para receber a instalação do Windows!",
                                    disk.DiskNumber),
                                "Limpeza Concluída com Sucesso",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }
                        else
                        {
                            LogText("[AVISO] O comando Diskpart foi executado, mas retornos inesperados foram detectados. Verifique o log.");
                            MessageBox.Show(
                                "O comando foi executado. Verifique os detalhes retornados pelo Diskpart:\n\n" + output,
                                "Resultado da Operação",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                        }

                        // Recarregar os discos em ambas as abas
                        LoadDiskData();
                    }));
                }
                catch (Exception ex)
                {
                    Invoke(new Action(() =>
                    {
                        Cursor = Cursors.Default;
                        if (_btnCleanDisk != null) _btnCleanDisk.Enabled = true;
                        if (_btnCleanDiskInspector != null) _btnCleanDiskInspector.Enabled = true;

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
            Cursor = Cursors.WaitCursor;
            if (_btnConvertDisk != null) _btnConvertDisk.Enabled = false;
            if (_btnConvertInspector != null) _btnConvertInspector.Enabled = false;
            if (_btnCleanDisk != null) _btnCleanDisk.Enabled = false;
            if (_btnCleanDiskInspector != null) _btnCleanDiskInspector.Enabled = false;

            LogText("\n=======================================================");
            LogText(string.Format("Iniciando conversão do Disco {0} para {1} via Diskpart...", disk.DiskNumber, targetStyle));
            LogText("=======================================================");

            new Thread(() =>
            {
                try
                {
                    string scriptFile = Path.Combine(Path.GetTempPath(), string.Format("win_nodisk_convert_{0}_{1}.txt", disk.DiskNumber, Guid.NewGuid().ToString("N").Substring(0, 8)));
                    var sb = new StringBuilder();
                    sb.AppendLine(string.Format("select disk {0}", disk.DiskNumber));
                    sb.AppendLine("online disk noerr");
                    sb.AppendLine("attributes disk clear readonly noerr");
                    sb.AppendLine("clean");

                    if (targetStyle.Equals("GPT", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine("convert gpt");
                        if (autoPartition)
                        {
                            sb.AppendLine("create partition efi size=100");
                            sb.AppendLine("format quick fs=fat32 label=\"ESP\"");
                            sb.AppendLine("create partition msr size=16 noerr");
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

                    File.WriteAllText(scriptFile, sb.ToString(), Encoding.ASCII);

                    string output = RunCommand("diskpart.exe", string.Format("/s \"{0}\"", scriptFile));

                    try { File.Delete(scriptFile); } catch { }

                    Invoke(new Action(() =>
                    {
                        Cursor = Cursors.Default;
                        if (_btnConvertDisk != null) _btnConvertDisk.Enabled = true;
                        if (_btnConvertInspector != null) _btnConvertInspector.Enabled = true;
                        if (_btnCleanDisk != null) _btnCleanDisk.Enabled = true;
                        if (_btnCleanDiskInspector != null) _btnCleanDiskInspector.Enabled = true;

                        LogText("Saída do Diskpart:\n" + output.Trim());

                        bool success = output.IndexOf("DiskPart succeeded", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       output.IndexOf("com êxito", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       output.IndexOf("converteu com êxito", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (success)
                        {
                            LogText(string.Format("Disco {0} convertido para {1} com sucesso!", disk.DiskNumber, targetStyle));
                            string partMsg = autoPartition
                                ? (targetStyle == "GPT"
                                    ? "\n\nEstrutura de partições criada:\n• Partição 1: EFI System Partition (100 MB FAT32)\n• Partição 2: MSR (16 MB)\n• Partição 3: Windows (NTFS com letra de unidade)"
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
                            LogText("[AVISO] O Diskpart retornou avisos. Verifique a saída no log.");
                            MessageBox.Show("Comando executado. Detalhes:\n\n" + output, "Resultado", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }

                        // Recarregar os discos
                        LoadDiskData();
                    }));
                }
                catch (Exception ex)
                {
                    Invoke(new Action(() =>
                    {
                        Cursor = Cursors.Default;
                        if (_btnConvertDisk != null) _btnConvertDisk.Enabled = true;
                        if (_btnConvertInspector != null) _btnConvertInspector.Enabled = true;
                        if (_btnCleanDisk != null) _btnCleanDisk.Enabled = true;
                        if (_btnCleanDiskInspector != null) _btnCleanDiskInspector.Enabled = true;

                        LogText("[ERRO CRÍTICO] Falha na conversão: " + ex.Message);
                        MessageBox.Show("Falha ao converter disco: " + ex.Message, "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }));
                }
            }).Start();
        }

        private void ExecuteMbr2Gpt(DiskInfo disk)
        {
            Cursor = Cursors.WaitCursor;
            if (_btnConvertDisk != null) _btnConvertDisk.Enabled = false;
            if (_btnConvertInspector != null) _btnConvertInspector.Enabled = false;

            LogText("\n=======================================================");
            LogText(string.Format("Iniciando MBR2GPT no Disco do Sistema {0}...", disk.DiskNumber));
            LogText("=======================================================");

            new Thread(() =>
            {
                try
                {
                    string output = RunCommand("mbr2gpt.exe", string.Format("/convert /disk:{0} /allowFullOS", disk.DiskNumber));

                    Invoke(new Action(() =>
                    {
                        Cursor = Cursors.Default;
                        if (_btnConvertDisk != null) _btnConvertDisk.Enabled = true;
                        if (_btnConvertInspector != null) _btnConvertInspector.Enabled = true;

                        LogText("Saída do MBR2GPT:\n" + output.Trim());

                        if (output.IndexOf("Conversion completed successfully", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            output.IndexOf("sucesso", StringComparison.OrdinalIgnoreCase) >= 0)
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
                            LogText("[AVISO] Verifique a saída do MBR2GPT acima.");
                            MessageBox.Show("Resultado do MBR2GPT:\n\n" + output, "MBR2GPT", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }

                        LoadDiskData();
                    }));
                }
                catch (Exception ex)
                {
                    Invoke(new Action(() =>
                    {
                        Cursor = Cursors.Default;
                        if (_btnConvertDisk != null) _btnConvertDisk.Enabled = true;
                        if (_btnConvertInspector != null) _btnConvertInspector.Enabled = true;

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
                _volumeMappings = DiscoverVolumeMappings();
                _loadedDisks = ScanPhysicalDisks(_volumeMappings);

                _cbDisks.Items.Clear();
                _cbTargetDisks.Items.Clear();

                foreach (var d in _loadedDisks)
                {
                    _cbDisks.Items.Add(d);
                    _cbTargetDisks.Items.Add(d);
                }

                if (_cbDisks.Items.Count > 0)
                {
                    _cbDisks.SelectedIndex = 0;
                    _cbTargetDisks.SelectedIndex = 0;
                }
            }
            finally
            {
                Cursor = Cursors.Default;
            }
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
