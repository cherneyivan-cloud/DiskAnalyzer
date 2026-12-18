// DiskAnalyzer GUI — главное окно приложения (WinForms, C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DiskAnalyzerGui
{
    public class MainForm : Form
    {
        private static readonly Color HeaderBg = Color.FromArgb(24, 48, 79);
        private static readonly Color BarBg = Color.FromArgb(246, 248, 251);
        private static readonly Color PrimaryBlue = Color.FromArgb(0, 120, 215);
        private static readonly Color PrimaryBlueHover = Color.FromArgb(35, 142, 230);
        private static readonly Color DangerRed = Color.FromArgb(190, 45, 32);
        private static readonly Color DangerRedHover = Color.FromArgb(212, 62, 48);
        private static readonly Color SecondaryBack = Color.FromArgb(228, 234, 243);
        private static readonly Color SecondaryFore = Color.FromArgb(25, 45, 75);
        private static readonly Color SecondaryHover = Color.FromArgb(210, 222, 238);
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private static readonly string[] BrowseHeaders = { "Папка", "Размер", "Доля", "Файлов", "Изменён" };
        private static readonly string[] TopHeaders = { "Папка", "Размер", "Доля", "Файлов", "Изменён", "Путь" };
        private static readonly string[] FileHeaders = { "Файл", "Размер", "Изменён", "Папка" };
        private static readonly string[] DuplicateHeaders = { "Файл", "Размер", "Статус", "CRC32", "Изменён", "Папка" };
        private static readonly string[] CleanupHeaders = { "Название", "Категория", "Размер", "Файлов", "Изменён", "Папка" };

        private readonly bool _isAdmin;

        // Заголовок
        private ComboBox cmbPath;
        private FlatButton btnBrowse;
        private FlatButton btnAnalyze;
        private FlatButton btnStop;
        private ProgressBar pbScan;
        private Label lblScanStatus;
        private List<VolumeInfo> _volumes = new List<VolumeInfo>();
        private List<string> _driveRoots = new List<string>();
        private bool _suppressDriveEvent;

        // Вкладки
        private TabControl tabs;
        private TabPage tabOverview, tabBrowse, tabTopDirs, tabFiles, tabDuplicates, tabCleanup;

        // Обзор
        private Label lblOverview;
        private TextBox txtOverview;

        // Каталоги
        private FlatButton btnBack, btnUp, btnOpenCurrent, btnCheckAll, btnUncheck, btnDeleteBrowse;
        private Label lblPath, lblFilter, lblBrowseSelected, lblBrowseInfo;
        private TextBox txtBrowseFilter;
        private BufferedListView lvBrowse;
        private ContextMenuStrip cmsBrowse;

        // Топ каталогов
        private Label lblSearch, lblMinSize, lblTopInfo, lblTopSelected, lblTopHint;
        private TextBox txtTopSearch;
        private ComboBox cmbMinSize;
        private FlatButton btnTopCheckAll, btnTopUncheck, btnDeleteTop;
        private BufferedListView lvTopDirs;
        private ContextMenuStrip cmsTop;

        // Файлы
        private Label lblFileFilter, lblFilesInfo;
        private TextBox txtFileFilter;
        private BufferedListView lvFiles;
        private ContextMenuStrip cmsFiles;

        // Дубликаты
        private FlatButton btnDupChooseFolders, btnDupScan, btnDupStop, btnDupCheckAll, btnDupUncheck, btnDupDelete;
        private TextBox txtDupFolders;
        private CheckBox chkDupExact;
        private Label lblDupFolders, lblDupInfo, lblDupSelected, lblDupNote;
        private BufferedListView lvDuplicates;
        private ContextMenuStrip cmsDuplicates;

        // Очистка
        private Label lblCleanupInfo, lblCleanupSelected, lblCleanupNote;
        private FlatButton btnCleanupRefresh, btnCleanupCheckSafe, btnCleanupUncheck, btnCleanupOpen, btnCleanupClear;
        private BufferedListView lvCleanup;
        private ContextMenuStrip cmsCleanup;

        // Статусная строка
        private StatusStrip status;
        private ToolStripStatusLabel lblStatusHint, lblStatusAdmin;

        // Состояние
        private ScanResult _result;
        private CancelFlag _scanCancel;
        private bool _scanning;
        private bool _closing;
        private bool _suppressCheckEvents;
        private bool _suppressFilterEvents;

        private DirNode _currentBrowse;
        private readonly List<DirNode> _browseHistory = new List<DirNode>();
        private string _browseFilter = "";
        private int _browseSortCol = 1;
        private bool _browseSortAsc = false;
        private List<DirNode> _visibleBrowseNodes = new List<DirNode>();

        private string _topQuery = "";
        private int _topSortCol = 1;
        private bool _topSortAsc = false;
        private List<DirNode> _visibleTopNodes = new List<DirNode>();

        private string _fileFilter = "";
        private int _fileSortCol = 1;
        private bool _fileSortAsc = false;

        private List<CleanupCandidate> _candidates = new List<CleanupCandidate>();
        private List<CleanupCandidate> _visibleCandidates = new List<CleanupCandidate>();
        private int _cleanupSortCol = 2;
        private bool _cleanupSortAsc = false;
        private bool _cleanupBusy;
        private bool _cleanupPending;
        private DateTime _cleanupUpdatedAt = DateTime.MinValue;

        // Состояние вкладки «Дубликаты»
        private readonly List<string> _dupFolders = new List<string>();
        private List<DuplicateGroup> _dupGroups = new List<DuplicateGroup>();
        private List<DuplicateFile> _dupRows = new List<DuplicateFile>();
        private bool _dupScanning;
        private CancelFlag _dupCancel;
        private int _dupSortCol = -1; // -1 — групповой порядок (оригинал, затем дубликаты)
        private bool _dupSortAsc = true;
        private long _dupTotalFiles;
        private long _dupTotalBytes;
        private int _dupErrorCount;

        private System.Windows.Forms.Timer _debounceTimer;
        private Action _debounceAction;

        public MainForm()
        {
            _isAdmin = IsAdmin();
            Text = "DiskAnalyzer — анализ дискового пространства и очистка";
            Font = new Font("Segoe UI", 9F);
            ClientSize = new Size(1280, 800);
            MinimumSize = new Size(1060, 680);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(243, 245, 248);
            KeyPreview = true;

            _debounceTimer = new System.Windows.Forms.Timer();
            _debounceTimer.Interval = 250;
            _debounceTimer.Tick += delegate
            {
                _debounceTimer.Stop();
                Action a = _debounceAction;
                _debounceAction = null;
                if (a != null) a();
            };

            InitDefaultDuplicateFolders();
            BuildUi();
            PopulateDrives();
            ShowInitialOverview();
            UpdateDupFoldersText();

            FormClosing += delegate
            {
                _closing = true;
                if (_scanCancel != null) _scanCancel.Value = true;
                if (_dupCancel != null) _dupCancel.Value = true;
            };
        }

        private static bool IsAdmin()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal pr = new WindowsPrincipal(id);
                return pr.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // =====================================================================
        // Построение интерфейса
        // =====================================================================

        private static TableLayoutPanel MakeRow(int height)
        {
            TableLayoutPanel row = new TableLayoutPanel();
            row.Dock = DockStyle.Fill;
            row.Margin = new Padding(0);
            row.Padding = new Padding(0);
            row.RowCount = 1;
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            row.ColumnCount = 0;
            return row;
        }

        private static void AddCell(TableLayoutPanel row, Control c, int width, bool percent, Padding margin)
        {
            int col = row.ColumnCount;
            row.ColumnCount = col + 1;
            row.ColumnStyles.Add(percent ? new ColumnStyle(SizeType.Percent, 100F) : new ColumnStyle(SizeType.Absolute, width));
            c.Dock = DockStyle.Fill;
            c.Margin = margin;
            row.Controls.Add(c, col, 0);
        }

        private static TableLayoutPanel MakeBar(int totalHeight, int[] rowHeights)
        {
            TableLayoutPanel bar = new TableLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.Margin = new Padding(0);
            bar.Padding = new Padding(10, 6, 10, 4);
            bar.BackColor = BarBg;
            bar.ColumnCount = 1;
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            bar.RowCount = rowHeights.Length;
            for (int i = 0; i < rowHeights.Length; i++) bar.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeights[i]));
            return bar;
        }

        private static Label MakeLabel(string text, bool bold, Color fore, ContentAlignment align, bool ellipsis)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = false;
            l.Font = new Font("Segoe UI", 9F, bold ? FontStyle.Bold : FontStyle.Regular);
            l.ForeColor = fore;
            l.TextAlign = align;
            l.AutoEllipsis = ellipsis;
            l.BackColor = Color.Transparent;
            return l;
        }

        private FlatButton MakePrimaryButton(string text)
        {
            FlatButton b = new FlatButton();
            b.Text = text;
            b.SetColors(PrimaryBlue, Color.White, PrimaryBlueHover);
            return b;
        }

        private FlatButton MakeDangerButton(string text)
        {
            FlatButton b = new FlatButton();
            b.Text = text;
            b.SetColors(DangerRed, Color.White, DangerRedHover);
            return b;
        }

        private FlatButton MakeSecondaryButton(string text)
        {
            FlatButton b = new FlatButton();
            b.Text = text;
            b.SetColors(SecondaryBack, SecondaryFore, SecondaryHover);
            return b;
        }

        private static ToolStripMenuItem MenuItem(string text, EventHandler onClick, bool bold, bool danger)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            if (bold) mi.Font = new Font(mi.Font, FontStyle.Bold);
            if (danger) mi.ForeColor = Color.FromArgb(180, 35, 25);
            mi.Click += onClick;
            return mi;
        }

        private static ContextMenuStrip MakeContextMenu(params ToolStripItem[] items)
        {
            ContextMenuStrip cms = new ContextMenuStrip();
            cms.Font = new Font("Segoe UI", 9F);
            cms.Items.AddRange(items);
            return cms;
        }

        private void BuildUi()
        {
            tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.Font = new Font("Segoe UI", 9.5F);
            tabs.Padding = new Point(14, 5);

            tabOverview = new TabPage("Обзор");
            tabBrowse = new TabPage("Каталоги");
            tabTopDirs = new TabPage("Топ каталогов");
            tabFiles = new TabPage("Крупнейшие файлы");
            tabDuplicates = new TabPage("Дубликаты");
            tabCleanup = new TabPage("Очистка");
            tabOverview.BackColor = Color.White;
            tabBrowse.BackColor = Color.White;
            tabTopDirs.BackColor = Color.White;
            tabFiles.BackColor = Color.White;
            tabDuplicates.BackColor = Color.White;
            tabCleanup.BackColor = Color.White;
            tabs.TabPages.Add(tabOverview);
            tabs.TabPages.Add(tabBrowse);
            tabs.TabPages.Add(tabTopDirs);
            tabs.TabPages.Add(tabFiles);
            tabs.TabPages.Add(tabDuplicates);
            tabs.TabPages.Add(tabCleanup);
            tabs.SelectedIndexChanged += tabs_SelectedIndexChanged;

            BuildOverviewTab();
            BuildBrowseTab();
            BuildTopTab();
            BuildFilesTab();
            BuildDuplicatesTab();
            BuildCleanupTab();

            // Статусная строка
            status = new StatusStrip();
            status.Dock = DockStyle.Bottom;
            status.SizingGrip = false;
            status.BackColor = Color.FromArgb(232, 236, 242);
            lblStatusHint = new ToolStripStatusLabel();
            lblStatusHint.Spring = true;
            lblStatusHint.TextAlign = ContentAlignment.MiddleLeft;
            lblStatusHint.Text = "Анализ только читает диск. Удаление — только по вашей команде, после подтверждения.";
            lblStatusAdmin = new ToolStripStatusLabel();
            lblStatusAdmin.Text = "Администратор: " + (_isAdmin ? "да" : "нет") + "   ·   v1.0";
            status.Items.Add(lblStatusHint);
            status.Items.Add(lblStatusAdmin);

            // Заголовок
            Panel header = BuildHeader();

            Controls.Add(tabs);
            Controls.Add(status);
            Controls.Add(header);

            UpdateStatusHint();
        }

        private Panel BuildHeader()
        {
            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 96;
            header.BackColor = HeaderBg;
            header.Padding = new Padding(0);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Margin = new Padding(0);
            root.Padding = new Padding(12, 8, 12, 6);
            root.BackColor = HeaderBg;
            root.ColumnCount = 1;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowCount = 2;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

            TableLayoutPanel row1 = MakeRow(38);
            Label lblDrive = MakeLabel("Диск или папка:", true, Color.FromArgb(222, 232, 246), ContentAlignment.MiddleLeft, false);
            AddCell(row1, lblDrive, 118, false, new Padding(0, 0, 6, 0));

            cmbPath = new ComboBox();
            cmbPath.Font = new Font("Segoe UI", 10F);
            cmbPath.DropDownStyle = ComboBoxStyle.DropDown;
            cmbPath.FlatStyle = FlatStyle.System;
            cmbPath.Margin = new Padding(0, 4, 8, 4);
            cmbPath.SelectedIndexChanged += cmbPath_SelectedIndexChanged;
            AddCell(row1, cmbPath, 0, true, new Padding(0, 4, 8, 4));

            btnBrowse = MakeSecondaryButton("Обзор...");
            btnBrowse.Click += btnBrowse_Click;
            AddCell(row1, btnBrowse, 92, false, new Padding(0, 3, 8, 3));

            btnAnalyze = MakePrimaryButton("Анализировать");
            btnAnalyze.Click += btnAnalyze_Click;
            AddCell(row1, btnAnalyze, 142, false, new Padding(0, 3, 8, 3));

            btnStop = new FlatButton();
            btnStop.Text = "Остановить";
            btnStop.SetColors(Color.FromArgb(96, 112, 134), Color.White, Color.FromArgb(118, 134, 156));
            btnStop.Enabled = false;
            btnStop.Click += btnStop_Click;
            AddCell(row1, btnStop, 100, false, new Padding(0, 3, 0, 3));

            TableLayoutPanel row2 = MakeRow(28);
            pbScan = new ProgressBar();
            pbScan.Style = ProgressBarStyle.Blocks;
            pbScan.MarqueeAnimationSpeed = 25;
            AddCell(row2, pbScan, 250, false, new Padding(0, 7, 10, 5));

            lblScanStatus = MakeLabel("Выберите диск или папку и нажмите «Анализировать»", false, Color.FromArgb(208, 222, 242), ContentAlignment.MiddleLeft, true);
            lblScanStatus.BackColor = Color.Transparent;
            AddCell(row2, lblScanStatus, 0, true, new Padding(0, 0, 0, 0));

            root.Controls.Add(row1, 0, 0);
            root.Controls.Add(row2, 0, 1);
            header.Controls.Add(root);

            Panel line = new Panel();
            line.Dock = DockStyle.Bottom;
            line.Height = 2;
            line.BackColor = PrimaryBlue;
            header.Controls.Add(line);
            return header;
        }

        private void BuildOverviewTab()
        {
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Margin = new Padding(0);
            layout.ColumnCount = 1;
            layout.RowCount = 2;
            layout.BackColor = Color.White;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            lblOverview = MakeLabel("", true, Color.FromArgb(24, 48, 79), ContentAlignment.MiddleLeft, false);
            lblOverview.Font = new Font("Segoe UI", 10.5F, FontStyle.Bold);
            lblOverview.BackColor = Color.FromArgb(240, 244, 250);
            lblOverview.Padding = new Padding(16, 0, 16, 0);
            lblOverview.Margin = new Padding(0);
            lblOverview.Dock = DockStyle.Fill;

            txtOverview = new TextBox();
            txtOverview.Multiline = true;
            txtOverview.ReadOnly = true;
            txtOverview.ScrollBars = ScrollBars.Both;
            txtOverview.WordWrap = false;
            txtOverview.Font = new Font("Consolas", 9.75F);
            txtOverview.BackColor = Color.White;
            txtOverview.BorderStyle = BorderStyle.None;
            txtOverview.Dock = DockStyle.Fill;
            txtOverview.Margin = new Padding(0);

            Panel txtWrap = new Panel();
            txtWrap.Dock = DockStyle.Fill;
            txtWrap.BackColor = Color.White;
            txtWrap.Padding = new Padding(18, 8, 12, 10);
            txtWrap.Controls.Add(txtOverview);

            layout.Controls.Add(lblOverview, 0, 0);
            layout.Controls.Add(txtWrap, 0, 1);
            tabOverview.Controls.Add(layout);
        }

        private void BuildBrowseTab()
        {
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Margin = new Padding(0);
            layout.ColumnCount = 1;
            layout.RowCount = 2;
            layout.BackColor = Color.White;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 114));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            TableLayoutPanel bar = MakeBar(114, new int[] { 36, 38, 26 });

            // Row 0: навигация
            TableLayoutPanel r0 = MakeRow(34);
            btnBack = MakeSecondaryButton("◀ Назад");
            btnBack.Click += delegate { GoBack(); };
            AddCell(r0, btnBack, 86, false, new Padding(0, 2, 6, 2));
            btnUp = MakeSecondaryButton("▲ Вверх");
            btnUp.Click += delegate { GoUp(); };
            AddCell(r0, btnUp, 86, false, new Padding(0, 2, 6, 2));
            btnOpenCurrent = MakeSecondaryButton("Открыть в Проводнике");
            btnOpenCurrent.Click += delegate
            {
                DirNode target = _currentBrowse;
                if (lvBrowse.SelectedItems.Count == 1)
                {
                    DirNode n = lvBrowse.SelectedItems[0].Tag as DirNode;
                    if (n != null) target = n;
                }
                if (target != null) ExplorerHelper.OpenFolder(target.FullPath);
            };
            ToolTip tip = new ToolTip();
            tip.SetToolTip(btnOpenCurrent, "Открыть выбранную папку (или текущую, если строка не выбрана) в Проводнике");
            AddCell(r0, btnOpenCurrent, 178, false, new Padding(0, 2, 10, 2));
            lblPath = MakeLabel("", true, Color.FromArgb(24, 48, 79), ContentAlignment.MiddleLeft, true);
            lblPath.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            AddCell(r0, lblPath, 0, true, new Padding(4, 0, 0, 0));

            // Row 1: фильтр и выбор
            TableLayoutPanel r1 = MakeRow(36);
            lblFilter = MakeLabel("Фильтр:", false, Color.FromArgb(70, 80, 95), ContentAlignment.MiddleLeft, false);
            AddCell(r1, lblFilter, 64, false, new Padding(0, 0, 2, 0));
            txtBrowseFilter = new TextBox();
            txtBrowseFilter.Dock = DockStyle.Fill;
            txtBrowseFilter.Margin = new Padding(0, 6, 8, 6);
            txtBrowseFilter.TextChanged += delegate
            {
                if (_suppressFilterEvents) return;
                _browseFilter = txtBrowseFilter.Text;
                PopulateBrowseList();
            };
            AddCell(r1, txtBrowseFilter, 230, false, new Padding(0, 4, 8, 4));
            SetCueBanner(txtBrowseFilter, "Фильтр по имени в текущей папке");
            btnCheckAll = MakeSecondaryButton("Выбрать все");
            tip.SetToolTip(btnCheckAll, "Отметить все папки, показанные в текущем списке");
            btnCheckAll.Click += delegate { CheckVisibleBrowse(); };
            AddCell(r1, btnCheckAll, 102, false, new Padding(0, 2, 6, 2));
            btnUncheck = MakeSecondaryButton("Снять выбор");
            tip.SetToolTip(btnUncheck, "Снять все отметки (во всех вкладках)");
            btnUncheck.Click += delegate { ClearAllChecks(); };
            AddCell(r1, btnUncheck, 112, false, new Padding(0, 2, 8, 2));
            lblBrowseSelected = MakeLabel("Выбрано: 0", true, Color.FromArgb(24, 48, 79), ContentAlignment.MiddleLeft, true);
            AddCell(r1, lblBrowseSelected, 0, true, new Padding(4, 0, 6, 0));
            btnDeleteBrowse = MakeDangerButton("Удалить выбранные");
            btnDeleteBrowse.Click += delegate { DeleteCheckedNodes(); };
            AddCell(r1, btnDeleteBrowse, 172, false, new Padding(0, 2, 0, 2));

            // Row 2: информация
            TableLayoutPanel r2 = MakeRow(24);
            lblBrowseInfo = MakeLabel("", false, Color.FromArgb(95, 105, 120), ContentAlignment.MiddleLeft, true);
            AddCell(r2, lblBrowseInfo, 0, true, new Padding(0, 0, 0, 0));

            bar.Controls.Add(r0, 0, 0);
            bar.Controls.Add(r1, 0, 1);
            bar.Controls.Add(r2, 0, 2);

            lvBrowse = new BufferedListView();
            lvBrowse.Dock = DockStyle.Fill;
            lvBrowse.View = View.Details;
            lvBrowse.FullRowSelect = true;
            lvBrowse.HideSelection = false;
            lvBrowse.CheckBoxes = true;
            lvBrowse.MultiSelect = true;
            lvBrowse.BorderStyle = BorderStyle.None;
            lvBrowse.BackColor = Color.White;
            lvBrowse.Font = new Font("Segoe UI", 9.5F);
            lvBrowse.Columns.Add(BrowseHeaders[0], 420, HorizontalAlignment.Left);
            lvBrowse.Columns.Add(BrowseHeaders[1], 105, HorizontalAlignment.Left);
            lvBrowse.Columns.Add(BrowseHeaders[2], 75, HorizontalAlignment.Left);
            lvBrowse.Columns.Add(BrowseHeaders[3], 90, HorizontalAlignment.Left);
            lvBrowse.Columns.Add(BrowseHeaders[4], 130, HorizontalAlignment.Left);
            lvBrowse.ColumnClick += lvBrowse_ColumnClick;
            lvBrowse.ItemChecked += lvBrowse_ItemChecked;
            lvBrowse.ItemActivate += delegate { DirNode n = GetFocusedNode(lvBrowse); if (n != null) NavigateTo(n, true); };
            lvBrowse.MouseDown += ListMouseDown;
            lvBrowse.Resize += delegate { FitColumn(lvBrowse, 0); };
            lvBrowse.SelectedIndexChanged += delegate { UpdateBrowseSelectionUi(); };

            cmsBrowse = MakeContextMenu(
                MenuItem("Открыть в Проводнике", delegate { DirNode n = GetFocusedNode(lvBrowse); if (n != null) ExplorerHelper.OpenFolder(n.FullPath); }, true, false),
                MenuItem("Перейти в папку", delegate { DirNode n = GetFocusedNode(lvBrowse); if (n != null) NavigateTo(n, true); }, false, false),
                new ToolStripSeparator(),
                MenuItem("Удалить папку...", delegate { DirNode n = GetFocusedNode(lvBrowse); if (n != null) DeleteNodesWithDialog(new List<DirNode>(new DirNode[] { n })); }, false, true),
                new ToolStripSeparator(),
                MenuItem("Копировать путь", delegate { DirNode n = GetFocusedNode(lvBrowse); if (n != null) CopyText(n.FullPath); }, false, false)
            );
            lvBrowse.ContextMenuStrip = cmsBrowse;

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(lvBrowse, 0, 1);
            tabBrowse.Controls.Add(layout);
        }

        private void BuildTopTab()
        {
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Margin = new Padding(0);
            layout.ColumnCount = 1;
            layout.RowCount = 2;
            layout.BackColor = Color.White;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 106));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            TableLayoutPanel bar = MakeBar(106, new int[] { 36, 38, 24 });

            TableLayoutPanel r0 = MakeRow(34);
            lblSearch = MakeLabel("Поиск:", false, Color.FromArgb(70, 80, 95), ContentAlignment.MiddleLeft, false);
            AddCell(r0, lblSearch, 58, false, new Padding(0, 0, 2, 0));
            txtTopSearch = new TextBox();
            txtTopSearch.Dock = DockStyle.Fill;
            txtTopSearch.Margin = new Padding(0, 4, 10, 4);
            txtTopSearch.TextChanged += delegate
            {
                if (_suppressFilterEvents) return;
                _topQuery = txtTopSearch.Text;
                SetDebounced(delegate { PopulateTopDirs(); });
            };
            AddCell(r0, txtTopSearch, 320, false, new Padding(0, 4, 10, 4));
            SetCueBanner(txtTopSearch, "Поиск папки по имени или пути (по всем каталогам)");
            lblMinSize = MakeLabel("Мин. размер:", false, Color.FromArgb(70, 80, 95), ContentAlignment.MiddleLeft, false);
            AddCell(r0, lblMinSize, 98, false, new Padding(0, 0, 2, 0));
            cmbMinSize = new ComboBox();
            cmbMinSize.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbMinSize.FlatStyle = FlatStyle.System;
            cmbMinSize.Items.AddRange(new object[] { "любой", "≥ 10 МБ", "≥ 100 МБ", "≥ 1 ГБ" });
            cmbMinSize.SelectedIndex = 0;
            cmbMinSize.Margin = new Padding(0, 4, 10, 4);
            cmbMinSize.SelectedIndexChanged += delegate { if (!_suppressFilterEvents) PopulateTopDirs(); };
            AddCell(r0, cmbMinSize, 112, false, new Padding(0, 4, 10, 4));
            lblTopInfo = MakeLabel("", false, Color.FromArgb(95, 105, 120), ContentAlignment.MiddleLeft, true);
            AddCell(r0, lblTopInfo, 0, true, new Padding(2, 0, 0, 0));

            TableLayoutPanel r1 = MakeRow(36);
            btnTopCheckAll = MakeSecondaryButton("Выбрать все");
            btnTopCheckAll.Click += delegate { CheckVisibleTop(); };
            AddCell(r1, btnTopCheckAll, 102, false, new Padding(0, 2, 6, 2));
            btnTopUncheck = MakeSecondaryButton("Снять выбор");
            btnTopUncheck.Click += delegate { ClearAllChecks(); };
            AddCell(r1, btnTopUncheck, 112, false, new Padding(0, 2, 8, 2));
            lblTopSelected = MakeLabel("Выбрано: 0", true, Color.FromArgb(24, 48, 79), ContentAlignment.MiddleLeft, true);
            AddCell(r1, lblTopSelected, 0, true, new Padding(4, 0, 6, 0));
            btnDeleteTop = MakeDangerButton("Удалить выбранные");
            btnDeleteTop.Click += delegate { DeleteCheckedNodes(); };
            AddCell(r1, btnDeleteTop, 172, false, new Padding(0, 2, 0, 2));

            TableLayoutPanel r2 = MakeRow(22);
            lblTopHint = MakeLabel("Флажок — выбрать папку для удаления · двойной щелчок — открыть в Проводнике · правый щелчок — другие действия", false, Color.FromArgb(110, 120, 135), ContentAlignment.MiddleLeft, true);
            AddCell(r2, lblTopHint, 0, true, new Padding(0, 0, 0, 0));

            bar.Controls.Add(r0, 0, 0);
            bar.Controls.Add(r1, 0, 1);
            bar.Controls.Add(r2, 0, 2);

            lvTopDirs = new BufferedListView();
            lvTopDirs.Dock = DockStyle.Fill;
            lvTopDirs.View = View.Details;
            lvTopDirs.FullRowSelect = true;
            lvTopDirs.HideSelection = false;
            lvTopDirs.CheckBoxes = true;
            lvTopDirs.MultiSelect = true;
            lvTopDirs.BorderStyle = BorderStyle.None;
            lvTopDirs.BackColor = Color.White;
            lvTopDirs.Font = new Font("Segoe UI", 9.5F);
            lvTopDirs.Columns.Add(TopHeaders[0], 230, HorizontalAlignment.Left);
            lvTopDirs.Columns.Add(TopHeaders[1], 105, HorizontalAlignment.Left);
            lvTopDirs.Columns.Add(TopHeaders[2], 75, HorizontalAlignment.Left);
            lvTopDirs.Columns.Add(TopHeaders[3], 90, HorizontalAlignment.Left);
            lvTopDirs.Columns.Add(TopHeaders[4], 130, HorizontalAlignment.Left);
            lvTopDirs.Columns.Add(TopHeaders[5], 560, HorizontalAlignment.Left);
            lvTopDirs.ColumnClick += lvTopDirs_ColumnClick;
            lvTopDirs.ItemChecked += lvTopDirs_ItemChecked;
            lvTopDirs.ItemActivate += delegate { DirNode n = GetFocusedNode(lvTopDirs); if (n != null) ExplorerHelper.OpenFolder(n.FullPath); };
            lvTopDirs.MouseDown += ListMouseDown;
            lvTopDirs.Resize += delegate { FitColumn(lvTopDirs, 5); };

            cmsTop = MakeContextMenu(
                MenuItem("Открыть в Проводнике", delegate { DirNode n = GetFocusedNode(lvTopDirs); if (n != null) ExplorerHelper.OpenFolder(n.FullPath); }, true, false),
                MenuItem("Перейти в папку", delegate
                {
                    DirNode n = GetFocusedNode(lvTopDirs);
                    if (n != null)
                    {
                        tabs.SelectedTab = tabBrowse;
                        NavigateTo(n, true);
                    }
                }, false, false),
                new ToolStripSeparator(),
                MenuItem("Удалить папку...", delegate { DirNode n = GetFocusedNode(lvTopDirs); if (n != null) DeleteNodesWithDialog(new List<DirNode>(new DirNode[] { n })); }, false, true),
                new ToolStripSeparator(),
                MenuItem("Копировать путь", delegate { DirNode n = GetFocusedNode(lvTopDirs); if (n != null) CopyText(n.FullPath); }, false, false)
            );
            lvTopDirs.ContextMenuStrip = cmsTop;

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(lvTopDirs, 0, 1);
            tabTopDirs.Controls.Add(layout);
        }

        private void BuildFilesTab()
        {
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Margin = new Padding(0);
            layout.ColumnCount = 1;
            layout.RowCount = 2;
            layout.BackColor = Color.White;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            TableLayoutPanel bar = MakeBar(48, new int[] { 38 });
            TableLayoutPanel r0 = MakeRow(38);
            lblFileFilter = MakeLabel("Фильтр:", false, Color.FromArgb(70, 80, 95), ContentAlignment.MiddleLeft, false);
            AddCell(r0, lblFileFilter, 64, false, new Padding(0, 0, 2, 0));
            txtFileFilter = new TextBox();
            txtFileFilter.Dock = DockStyle.Fill;
            txtFileFilter.TextChanged += delegate
            {
                if (_suppressFilterEvents) return;
                _fileFilter = txtFileFilter.Text;
                SetDebounced(delegate { PopulateFilesList(); });
            };
            AddCell(r0, txtFileFilter, 320, false, new Padding(0, 5, 10, 5));
            SetCueBanner(txtFileFilter, "Фильтр по имени или пути файла");
            lblFilesInfo = MakeLabel("", false, Color.FromArgb(95, 105, 120), ContentAlignment.MiddleLeft, true);
            AddCell(r0, lblFilesInfo, 0, true, new Padding(2, 0, 0, 0));
            bar.Controls.Add(r0, 0, 0);

            lvFiles = new BufferedListView();
            lvFiles.Dock = DockStyle.Fill;
            lvFiles.View = View.Details;
            lvFiles.FullRowSelect = true;
            lvFiles.HideSelection = false;
            lvFiles.CheckBoxes = false;
            lvFiles.MultiSelect = false;
            lvFiles.BorderStyle = BorderStyle.None;
            lvFiles.BackColor = Color.White;
            lvFiles.Font = new Font("Segoe UI", 9.5F);
            lvFiles.Columns.Add(FileHeaders[0], 320, HorizontalAlignment.Left);
            lvFiles.Columns.Add(FileHeaders[1], 105, HorizontalAlignment.Left);
            lvFiles.Columns.Add(FileHeaders[2], 135, HorizontalAlignment.Left);
            lvFiles.Columns.Add(FileHeaders[3], 520, HorizontalAlignment.Left);
            lvFiles.ColumnClick += lvFiles_ColumnClick;
            lvFiles.ItemActivate += delegate
            {
                FileEntry f = GetFocusedFile();
                if (f != null) ExplorerHelper.SelectFile(f.Path);
            };
            lvFiles.MouseDown += ListMouseDown;
            lvFiles.Resize += delegate { FitColumn(lvFiles, 3); };

            cmsFiles = MakeContextMenu(
                MenuItem("Показать файл в Проводнике", delegate { FileEntry f = GetFocusedFile(); if (f != null) ExplorerHelper.SelectFile(f.Path); }, true, false),
                MenuItem("Открыть папку в Проводнике", delegate { FileEntry f = GetFocusedFile(); if (f != null) ExplorerHelper.OpenFolder(f.DirectoryPath); }, false, false),
                new ToolStripSeparator(),
                MenuItem("Копировать путь", delegate { FileEntry f = GetFocusedFile(); if (f != null) CopyText(f.Path); }, false, false)
            );
            lvFiles.ContextMenuStrip = cmsFiles;

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(lvFiles, 0, 1);
            tabFiles.Controls.Add(layout);
        }

        // =====================================================================
        // Вкладка «Дубликаты»
        // =====================================================================

        private void BuildDuplicatesTab()
        {
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Margin = new Padding(0);
            layout.ColumnCount = 1;
            layout.RowCount = 3;
            layout.BackColor = Color.White;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 114));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));

            TableLayoutPanel bar = MakeBar(114, new int[] { 36, 40, 36 });

            // Row 0: папки и запуск поиска
            TableLayoutPanel r0 = MakeRow(34);
            lblDupFolders = MakeLabel("Папки:", false, Color.FromArgb(70, 80, 95), ContentAlignment.MiddleLeft, false);
            AddCell(r0, lblDupFolders, 52, false, new Padding(0, 0, 2, 0));
            txtDupFolders = new TextBox();
            txtDupFolders.ReadOnly = true;
            txtDupFolders.BackColor = Color.FromArgb(247, 249, 252);
            txtDupFolders.Dock = DockStyle.Fill;
            AddCell(r0, txtDupFolders, 0, true, new Padding(0, 5, 8, 5));
            btnDupChooseFolders = MakeSecondaryButton("Изменить папки...");
            btnDupChooseFolders.Click += delegate { ChooseDuplicateFolders(); };
            AddCell(r0, btnDupChooseFolders, 138, false, new Padding(0, 3, 8, 3));
            btnDupScan = MakePrimaryButton("Найти дубликаты");
            btnDupScan.Click += delegate { StartDuplicateScan(); };
            AddCell(r0, btnDupScan, 156, false, new Padding(0, 3, 8, 3));
            btnDupStop = new FlatButton();
            btnDupStop.Text = "Остановить";
            btnDupStop.SetColors(Color.FromArgb(96, 112, 134), Color.White, Color.FromArgb(118, 134, 156));
            btnDupStop.Enabled = false;
            btnDupStop.Click += delegate
            {
                if (_dupScanning && _dupCancel != null)
                {
                    _dupCancel.Value = true;
                    btnDupStop.Enabled = false;
                    lblDupInfo.Text = "Остановка поиска дубликатов...";
                }
            };
            AddCell(r0, btnDupStop, 100, false, new Padding(0, 3, 0, 3));

            // Row 1: способ сравнения и информация
            TableLayoutPanel r1 = MakeRow(38);
            chkDupExact = new CheckBox();
            chkDupExact.Text = "Побайтовая проверка после CRC32";
            chkDupExact.Checked = true;
            chkDupExact.AutoSize = false;
            chkDupExact.TextAlign = ContentAlignment.MiddleLeft;
            chkDupExact.BackColor = Color.Transparent;
            chkDupExact.Dock = DockStyle.Fill;
            AddCell(r1, chkDupExact, 300, false, new Padding(0, 0, 8, 0));
            ToolTip dupTip = new ToolTip();
            dupTip.SetToolTip(chkDupExact, "Сравнивает содержимое файлов с одинаковыми размером и CRC32 побайтово — исключает случайные совпадения контрольной суммы. Снимите флажок для ускорения (тогда остаётся CRC32).");
            lblDupInfo = MakeLabel("Выберите папки и нажмите «Найти дубликаты».", false, Color.FromArgb(95, 105, 120), ContentAlignment.MiddleLeft, true);
            AddCell(r1, lblDupInfo, 0, true, new Padding(2, 0, 0, 0));

            // Row 2: выбор и удаление
            TableLayoutPanel r2 = MakeRow(34);
            btnDupCheckAll = MakeSecondaryButton("Отметить дубликаты");
            btnDupCheckAll.Click += delegate { CheckAllDuplicates(); };
            dupTip.SetToolTip(btnDupCheckAll, "Отметить все дубликаты (все копии, кроме первого файла в каждой группе)");
            AddCell(r2, btnDupCheckAll, 168, false, new Padding(0, 2, 6, 2));
            btnDupUncheck = MakeSecondaryButton("Снять выбор");
            btnDupUncheck.Click += delegate { UncheckAllDuplicates(); };
            AddCell(r2, btnDupUncheck, 108, false, new Padding(0, 2, 8, 2));
            lblDupSelected = MakeLabel("Выбрано к удалению: 0", true, Color.FromArgb(24, 48, 79), ContentAlignment.MiddleLeft, true);
            AddCell(r2, lblDupSelected, 0, true, new Padding(4, 0, 6, 0));
            btnDupDelete = MakeDangerButton("Удалить выбранные");
            btnDupDelete.Click += delegate { DeleteCheckedDuplicates(); };
            AddCell(r2, btnDupDelete, 176, false, new Padding(0, 2, 0, 2));
            btnDupCheckAll.Enabled = false;
            btnDupUncheck.Enabled = false;
            btnDupDelete.Enabled = false;

            bar.Controls.Add(r0, 0, 0);
            bar.Controls.Add(r1, 0, 1);
            bar.Controls.Add(r2, 0, 2);

            lvDuplicates = new BufferedListView();
            lvDuplicates.Dock = DockStyle.Fill;
            lvDuplicates.View = View.Details;
            lvDuplicates.FullRowSelect = true;
            lvDuplicates.HideSelection = false;
            lvDuplicates.CheckBoxes = true;
            lvDuplicates.MultiSelect = true;
            lvDuplicates.BorderStyle = BorderStyle.None;
            lvDuplicates.BackColor = Color.White;
            lvDuplicates.Font = new Font("Segoe UI", 9.5F);
            lvDuplicates.Columns.Add(DuplicateHeaders[0], 300, HorizontalAlignment.Left);
            lvDuplicates.Columns.Add(DuplicateHeaders[1], 100, HorizontalAlignment.Left);
            lvDuplicates.Columns.Add(DuplicateHeaders[2], 150, HorizontalAlignment.Left);
            lvDuplicates.Columns.Add(DuplicateHeaders[3], 85, HorizontalAlignment.Left);
            lvDuplicates.Columns.Add(DuplicateHeaders[4], 130, HorizontalAlignment.Left);
            lvDuplicates.Columns.Add(DuplicateHeaders[5], 400, HorizontalAlignment.Left);
            lvDuplicates.ColumnClick += lvDuplicates_ColumnClick;
            lvDuplicates.ItemChecked += lvDuplicates_ItemChecked;
            lvDuplicates.SelectedIndexChanged += delegate { UpdateDuplicateNote(); };
            lvDuplicates.ItemActivate += delegate { DuplicateFile df = GetFocusedDuplicate(); if (df != null) ExplorerHelper.SelectFile(df.Path); };
            lvDuplicates.MouseDown += ListMouseDown;
            lvDuplicates.Resize += delegate { FitColumn(lvDuplicates, 5); };

            cmsDuplicates = MakeContextMenu(
                MenuItem("Открыть папку в Проводнике", delegate { DuplicateFile df = GetFocusedDuplicate(); if (df != null) ExplorerHelper.OpenFolder(df.DirectoryPath); }, true, false),
                MenuItem("Показать файл в Проводнике", delegate { DuplicateFile df = GetFocusedDuplicate(); if (df != null) ExplorerHelper.SelectFile(df.Path); }, false, false),
                MenuItem("Показать оригинал в Проводнике", delegate
                {
                    DuplicateFile df = GetFocusedDuplicate();
                    if (df == null) return;
                    DuplicateGroup g = GetDuplicateGroup(df);
                    if (g != null && g.Files.Count > 0) ExplorerHelper.SelectFile(g.Files[0].Path); else ExplorerHelper.SelectFile(df.Path);
                }, false, false),
                MenuItem("Копировать путь", delegate { DuplicateFile df = GetFocusedDuplicate(); if (df != null) CopyText(df.Path); }, false, false),
                new ToolStripSeparator(),
                MenuItem("Удалить файл...", delegate { DuplicateFile df = GetFocusedDuplicate(); if (df != null) DeleteDuplicateFiles(new List<DuplicateFile>(new DuplicateFile[] { df })); }, false, true)
            );
            lvDuplicates.ContextMenuStrip = cmsDuplicates;

            lblDupNote = MakeLabel("Отмечаются все дубликаты, кроме первого файла (оригинала) в каждой группе. Оригинал: имя без «(n)», затем меньший номер «(n)», затем самый старый по дате изменения. Проверьте список и нажмите «Удалить выбранные».", false, Color.FromArgb(80, 92, 108), ContentAlignment.MiddleLeft, true);
            lblDupNote.BackColor = Color.FromArgb(244, 247, 251);
            lblDupNote.Padding = new Padding(12, 4, 12, 4);
            lblDupNote.Margin = new Padding(0);
            lblDupNote.Dock = DockStyle.Fill;

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(lvDuplicates, 0, 1);
            layout.Controls.Add(lblDupNote, 0, 2);
            tabDuplicates.Controls.Add(layout);
        }

        private void InitDefaultDuplicateFolders()
        {
            _dupFolders.Clear();
            try
            {
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string downloads = Path.Combine(profile, "Downloads");
                if (Directory.Exists(downloads)) _dupFolders.Add(ScanEngine.NormalizePath(downloads));
                string tg = Path.Combine(downloads, "Telegram Desktop");
                if (Directory.Exists(tg)) _dupFolders.Add(ScanEngine.NormalizePath(tg));
            }
            catch { }
        }

        private void UpdateDupFoldersText()
        {
            if (txtDupFolders == null) return;
            if (_dupFolders.Count == 0) txtDupFolders.Text = "(папки не выбраны — нажмите «Изменить папки...»)";
            else txtDupFolders.Text = string.Join("; ", _dupFolders.ToArray());
        }

        private void ChooseDuplicateFolders()
        {
            if (_dupScanning) return;
            using (FolderListDialog dlg = new FolderListDialog(_dupFolders))
            {
                dlg.ShowDialog(this);
                if (dlg.DialogResult != DialogResult.OK) return;
                List<string> result = new List<string>();
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < dlg.ResultFolders.Count; i++)
                {
                    string p;
                    try { p = ScanEngine.NormalizePath(dlg.ResultFolders[i]); } catch { continue; }
                    if (p.Length == 0) continue;
                    if (seen.Add(p.TrimEnd('\\'))) result.Add(p);
                }
                _dupFolders.Clear();
                _dupFolders.AddRange(result);
                UpdateDupFoldersText();
            }
        }

        private void StartDuplicateScan()
        {
            if (_dupScanning) return;
            if (_dupFolders.Count == 0)
            {
                MessageBox.Show(this, "Не выбрано ни одной папки для поиска дубликатов. Нажмите «Изменить папки...» и добавьте папки (например, Загрузки и Telegram Desktop).", "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            List<string> roots = new List<string>(_dupFolders);
            bool exact = chkDupExact.Checked;
            CancelFlag cancel = new CancelFlag();
            _dupCancel = cancel;
            _dupScanning = true;
            btnDupScan.Enabled = false;
            btnDupScan.Text = "Поиск...";
            btnDupStop.Enabled = true;
            btnDupChooseFolders.Enabled = false;
            chkDupExact.Enabled = false;
            lblDupInfo.Text = "Поиск дубликатов: сканирование папок...";
            UpdateDuplicateSelection();
            Thread t = new Thread(delegate()
            {
                DuplicateScanOutcome res = null;
                Exception err = null;
                try
                {
                    res = DuplicateFinder.FindDuplicates(roots, exact, delegate(DuplicateScanProgress p)
                    {
                        RunOnUi(delegate
                        {
                            if (!_dupScanning || !object.ReferenceEquals(_dupCancel, cancel)) return;
                            string path = p.CurrentPath ?? "";
                            if (path.Length > 70) path = "..." + path.Substring(path.Length - 67);
                            if (p.Phase == "files")
                                lblDupInfo.Text = "Сканирование папок: файлов " + Fmt.Num(p.TotalFiles) + " · " + Fmt.Bytes(p.TotalBytes) + "   " + path;
                            else if (p.Phase == "hash")
                                lblDupInfo.Text = "CRC32: " + Fmt.Num(p.ProcessedFiles) + " из " + Fmt.Num(p.CandidateFiles) + " файлов-кандидатов · прочитано " + Fmt.Bytes(p.BytesRead) + "   " + path;
                            else
                                lblDupInfo.Text = "Побайтовая проверка: кандидатов " + Fmt.Num(p.CandidateFiles) + " · прочитано " + Fmt.Bytes(p.BytesRead) + "   " + path;
                        });
                    }, cancel);
                }
                catch (Exception ex) { err = ex; }
                RunOnUi(delegate
                {
                    if (!object.ReferenceEquals(_dupCancel, cancel)) return;
                    OnDuplicateScanFinished(res, err);
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OnDuplicateScanFinished(DuplicateScanOutcome res, Exception err)
        {
            _dupScanning = false;
            btnDupScan.Text = "Найти дубликаты";
            btnDupStop.Enabled = false;
            chkDupExact.Enabled = true;
            if (err != null)
            {
                lblDupInfo.Text = "Ошибка поиска дубликатов: " + Fmt.CleanMessage(err);
                MessageBox.Show(this, "Ошибка поиска дубликатов:\n" + err.Message, "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Error);
                UpdateDuplicateSelection();
                return;
            }
            if (res == null || res.Cancelled)
            {
                lblDupInfo.Text = "Поиск дубликатов остановлен пользователем. Прежние результаты сохранены.";
                UpdateDuplicateSelection();
                return;
            }
            _dupGroups = res.Groups;
            _dupTotalFiles = res.TotalFiles;
            _dupTotalBytes = res.TotalBytes;
            _dupErrorCount = res.ErrorCount;
            _dupSortCol = -1;
            _dupSortAsc = true;
            RebuildDuplicateRows();
            PopulateDuplicateList();
            UpdateDuplicateInfoText();
        }

        private void UpdateDuplicateInfoText()
        {
            if (lblDupInfo == null) return;
            long dupCount = 0, waste = 0;
            for (int i = 0; i < _dupGroups.Count; i++)
            {
                DuplicateGroup g = _dupGroups[i];
                dupCount += Math.Max(0, g.Files.Count - 1);
                waste += g.WastedBytes;
            }
            string s = "Файлов просмотрено: " + Fmt.Num(_dupTotalFiles) + " (" + Fmt.Bytes(_dupTotalBytes) + ") · групп дубликатов: " + Fmt.Num(_dupGroups.Count) + " · дубликатов: " + Fmt.Num(dupCount) + " · можно освободить: " + Fmt.Bytes(waste);
            if (_dupRows.Count > 5000) s += " · показаны первые 5 000 строк";
            if (_dupErrorCount > 0) s += " · ошибок чтения: " + Fmt.Num(_dupErrorCount);
            lblDupInfo.Text = s;
        }

        private void RebuildDuplicateRows()
        {
            _dupRows = new List<DuplicateFile>();
            for (int i = 0; i < _dupGroups.Count; i++)
            {
                DuplicateGroup g = _dupGroups[i];
                for (int f = 0; f < g.Files.Count; f++) _dupRows.Add(g.Files[f]);
            }
            if (_dupSortCol >= 0)
            {
                int col = _dupSortCol;
                bool asc = _dupSortAsc;
                _dupRows.Sort(delegate(DuplicateFile a, DuplicateFile b)
                {
                    int c;
                    switch (col)
                    {
                        case 0: c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
                        case 1: c = a.Size.CompareTo(b.Size); break;
                        case 2: c = (a.IsOriginal ? 0 : 1).CompareTo(b.IsOriginal ? 0 : 1); break;
                        case 3: c = a.Crc32.CompareTo(b.Crc32); break;
                        case 4: c = a.LastWrite.CompareTo(b.LastWrite); break;
                        default: c = string.Compare(a.DirectoryPath, b.DirectoryPath, StringComparison.OrdinalIgnoreCase); break;
                    }
                    if (c == 0) c = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
                    return asc ? c : -c;
                });
            }
            else
            {
                _dupRows.Sort(delegate(DuplicateFile a, DuplicateFile b)
                {
                    int c = a.GroupId.CompareTo(b.GroupId);
                    if (c != 0) return c;
                    int ao = a.IsOriginal ? 0 : 1;
                    int bo = b.IsOriginal ? 0 : 1;
                    if (ao != bo) return ao.CompareTo(bo);
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });
            }
        }

        private void PopulateDuplicateList()
        {
            _suppressCheckEvents = true;
            lvDuplicates.BeginUpdate();
            try
            {
                lvDuplicates.Items.Clear();
                int limit = Math.Min(_dupRows.Count, 5000);
                for (int i = 0; i < limit; i++)
                {
                    DuplicateFile df = _dupRows[i];
                    ListViewItem item = new ListViewItem(df.Name);
                    item.SubItems.Add(Fmt.Bytes(df.Size).PadLeft(9));
                    item.SubItems.Add(df.IsOriginal ? "Оригинал (оставить)" : "Дубликат");
                    item.SubItems.Add(DuplicateFinder.FormatCrc(df.Crc32));
                    item.SubItems.Add(Fmt.Date(df.LastWrite));
                    item.SubItems.Add(df.DirectoryPath);
                    item.Tag = df;
                    item.ForeColor = df.IsOriginal ? Color.FromArgb(22, 110, 62) : Color.FromArgb(25, 40, 60);
                    item.Checked = df.Checked;
                    lvDuplicates.Items.Add(item);
                }
            }
            finally { _suppressCheckEvents = false; lvDuplicates.EndUpdate(); }
            if (_dupSortCol >= 0)
            {
                UpdateSortGlyphs(lvDuplicates, _dupSortCol, _dupSortAsc, DuplicateHeaders);
            }
            else
            {
                for (int i = 0; i < DuplicateHeaders.Length && i < lvDuplicates.Columns.Count; i++) lvDuplicates.Columns[i].Text = DuplicateHeaders[i];
            }
            FitColumn(lvDuplicates, 5);
            UpdateDuplicateSelection();
            UpdateDuplicateNote();
        }

        private void lvDuplicates_ColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (_dupSortCol == e.Column) _dupSortAsc = !_dupSortAsc;
            else
            {
                _dupSortCol = e.Column;
                _dupSortAsc = !(e.Column == 1 || e.Column == 4);
            }
            RebuildDuplicateRows();
            PopulateDuplicateList();
        }

        private void lvDuplicates_ItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (_suppressCheckEvents) return;
            DuplicateFile df = e.Item.Tag as DuplicateFile;
            if (df != null) df.Checked = e.Item.Checked;
            UpdateDuplicateSelection();
        }

        private void UpdateDuplicateSelection()
        {
            if (lblDupSelected == null) return;
            long bytes = 0;
            int count = 0;
            for (int i = 0; i < _dupGroups.Count; i++)
            {
                DuplicateGroup g = _dupGroups[i];
                for (int f = 0; f < g.Files.Count; f++)
                {
                    if (g.Files[f].Checked) { count++; bytes += g.Files[f].Size; }
                }
            }
            lblDupSelected.Text = "Выбрано к удалению: " + Fmt.Num(count) + (count > 0 ? " · " + Fmt.Bytes(bytes) : "");
            bool hasGroups = _dupGroups.Count > 0;
            btnDupDelete.Enabled = !_dupScanning && count > 0;
            btnDupCheckAll.Enabled = !_dupScanning && hasGroups;
            btnDupUncheck.Enabled = !_dupScanning && hasGroups;
            btnDupScan.Enabled = !_dupScanning;
            btnDupChooseFolders.Enabled = !_dupScanning;
        }

        private void SyncDuplicateCheckboxes()
        {
            _suppressCheckEvents = true;
            try
            {
                for (int i = 0; i < lvDuplicates.Items.Count; i++)
                {
                    DuplicateFile df = lvDuplicates.Items[i].Tag as DuplicateFile;
                    if (df != null) lvDuplicates.Items[i].Checked = df.Checked;
                }
            }
            finally { _suppressCheckEvents = false; }
        }

        private void CheckAllDuplicates()
        {
            for (int i = 0; i < _dupGroups.Count; i++)
            {
                DuplicateGroup g = _dupGroups[i];
                for (int f = 0; f < g.Files.Count; f++) g.Files[f].Checked = !g.Files[f].IsOriginal;
            }
            SyncDuplicateCheckboxes();
            UpdateDuplicateSelection();
        }

        private void UncheckAllDuplicates()
        {
            for (int i = 0; i < _dupGroups.Count; i++)
            {
                DuplicateGroup g = _dupGroups[i];
                for (int f = 0; f < g.Files.Count; f++) g.Files[f].Checked = false;
            }
            SyncDuplicateCheckboxes();
            UpdateDuplicateSelection();
        }

        private DuplicateFile GetFocusedDuplicate()
        {
            if (lvDuplicates.FocusedItem != null)
            {
                DuplicateFile df = lvDuplicates.FocusedItem.Tag as DuplicateFile;
                if (df != null) return df;
            }
            if (lvDuplicates.SelectedItems.Count > 0) return lvDuplicates.SelectedItems[0].Tag as DuplicateFile;
            return null;
        }

        private DuplicateGroup GetDuplicateGroup(DuplicateFile df)
        {
            if (df == null) return null;
            if (df.GroupId >= 0 && df.GroupId < _dupGroups.Count) return _dupGroups[df.GroupId];
            return null;
        }

        private void UpdateDuplicateNote()
        {
            if (lblDupNote == null) return;
            if (lvDuplicates != null && lvDuplicates.SelectedItems.Count > 0)
            {
                DuplicateFile df = lvDuplicates.SelectedItems[0].Tag as DuplicateFile;
                if (df != null)
                {
                    DuplicateGroup g = GetDuplicateGroup(df);
                    if (df.IsOriginal)
                    {
                        lblDupNote.Text = "Оригинал (оставлен): " + df.Path + " — размер " + Fmt.Bytes(df.Size) + ", CRC32 " + DuplicateFinder.FormatCrc(df.Crc32) + ", файлов в группе: " + (g != null ? g.Files.Count : 1) + ".";
                        return;
                    }
                    string orig = (g != null && g.Files.Count > 0) ? g.Files[0].Path : "?";
                    lblDupNote.Text = "Дубликат: " + df.Path + " совпадает с оригиналом " + orig + " (размер " + Fmt.Bytes(df.Size) + ", CRC32 " + DuplicateFinder.FormatCrc(df.Crc32) + (g != null && g.ExactVerified ? ", побайтовая проверка пройдена" : ", без побайтовой проверки") + ").";
                    return;
                }
            }
            lblDupNote.Text = "Отмечаются все дубликаты, кроме первого файла (оригинала) в каждой группе. Оригинал: имя без «(n)», затем меньший номер «(n)», затем самый старый по дате изменения. Проверьте список и нажмите «Удалить выбранные».";
        }

        private void DeleteCheckedDuplicates()
        {
            if (_dupScanning) return;
            List<DuplicateFile> sel = new List<DuplicateFile>();
            for (int i = 0; i < _dupGroups.Count; i++)
            {
                DuplicateGroup g = _dupGroups[i];
                for (int f = 0; f < g.Files.Count; f++) if (g.Files[f].Checked) sel.Add(g.Files[f]);
            }
            if (sel.Count == 0) return;
            DeleteDuplicateFiles(sel);
        }

        private void DeleteDuplicateFiles(List<DuplicateFile> requested)
        {
            if (_dupScanning) return;
            List<DuplicateFile> targets = new List<DuplicateFile>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < requested.Count; i++)
            {
                DuplicateFile f = requested[i];
                if (f == null) continue;
                if (!File.Exists(f.Path)) continue;
                if (!seen.Add(f.Path)) continue;
                targets.Add(f);
            }
            if (targets.Count == 0)
            {
                MessageBox.Show(this, "Выбранные файлы уже отсутствуют на диске.", "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            List<DeleteItem> items = new List<DeleteItem>();
            long totalBytes = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                items.Add(new DeleteItem(targets[i].Path, targets[i].Size));
                totalBytes += targets[i].Size;
            }

            DeleteMode mode;
            using (DeleteDialog dlg = new DeleteDialog(DeleteTargetKind.Files, items, totalBytes, targets.Count))
            {
                dlg.ShowDialog(this);
                mode = dlg.SelectedMode;
            }
            if (mode == DeleteMode.Cancel) return;

            bool permanent = (mode == DeleteMode.Permanent);
            ProgressForm pf = new ProgressForm(permanent ? "Удаление файлов" : "Удаление файлов в корзину", "Удаление: 0 из " + targets.Count, true);
            DeleteOutcome outcome = null;
            Exception workerError = null;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    List<string> paths = new List<string>();
                    for (int i = 0; i < targets.Count; i++) paths.Add(targets[i].Path);
                    Action<int, int> onItem = delegate(int cur, int total)
                    {
                        pf.PostStatus((permanent ? "Удаление файла " : "Перемещение в корзину: ") + cur + " из " + total);
                    };
                    Action<string> onStatus = delegate(string p) { pf.PostDetail(p); };
                    Func<bool> cancel = delegate { return pf.CancelRequested; };
                    if (permanent) outcome = DeleteEngine.DeleteFilesPermanent(paths, cancel, onItem, onStatus);
                    else outcome = DeleteEngine.RecycleFiles(paths, cancel, onItem, onStatus);
                }
                catch (Exception ex) { workerError = ex; }
                pf.CloseFromWorker();
            });
            worker.IsBackground = true;
            pf.Shown += delegate { worker.Start(); };
            pf.ShowDialog(this);

            if (workerError != null)
                MessageBox.Show(this, "Ошибка операции:\n" + workerError.Message, "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (outcome == null) outcome = new DeleteOutcome();

            long freed = 0;
            int removed = 0;
            List<string> detail = new List<string>();
            for (int i = 0; i < targets.Count; i++)
            {
                DuplicateFile f = targets[i];
                if (!File.Exists(f.Path))
                {
                    removed++;
                    freed += f.Size;
                    if (detail.Count < 60) detail.Add(Fmt.Bytes(f.Size).PadLeft(10) + "   " + f.Path);
                }
            }
            UpdateDuplicateGroupsAfterDeletion();
            UpdateDuplicateInfoText();

            bool hasProblems = outcome.Errors > 0 || outcome.Cancelled;
            string summary;
            if (permanent)
                summary = "Удаление файлов завершено: " + (outcome.Cancelled ? "операция прервана пользователем · " : "") + "освобождено " + Fmt.Bytes(freed) + " · файлов удалено: " + Fmt.Num(removed) + " из " + Fmt.Num(targets.Count) + (outcome.Errors > 0 ? " · ошибок: " + Fmt.Num(outcome.Errors) : " · ошибок нет");
            else
                summary = "Перемещение файлов в корзину завершено: " + (outcome.Cancelled ? "операция прервана пользователем · " : "") + "перемещено " + Fmt.Bytes(freed) + " · файлов: " + Fmt.Num(removed) + " из " + Fmt.Num(targets.Count) + (outcome.Errors > 0 ? " · ошибок: " + Fmt.Num(outcome.Errors) : " · ошибок нет") + "\r\nМесто освободится после очистки корзины.";

            List<string> lines = new List<string>();
            if (detail.Count > 0)
            {
                lines.Add(permanent ? "Удалённые файлы:" : "Файлы, перемещённые в корзину:");
                lines.AddRange(detail);
                if (removed > detail.Count) lines.Add("... ещё " + Fmt.Num(removed - detail.Count) + " файлов");
                lines.Add("");
            }
            if (outcome.Cancelled) lines.Add("Операция прервана пользователем: часть файлов не обработана.");
            if (outcome.Errors > 0)
            {
                lines.Add("ОШИБКИ (" + Fmt.Num(outcome.Errors) + "):");
                int lim = Math.Min(outcome.ErrorList.Count, 100);
                for (int i = 0; i < lim; i++) lines.Add("  " + outcome.ErrorList[i].Path + "\r\n      " + outcome.ErrorList[i].Message);
                if (outcome.Errors > lim) lines.Add("  ... ещё " + Fmt.Num(outcome.Errors - lim) + " ошибок");
            }
            else if (!outcome.Cancelled)
            {
                lines.Add("Ошибок нет.");
            }

            using (TextReportDialog dlg = new TextReportDialog("Результат удаления файлов", summary, string.Join("\r\n", lines.ToArray()), hasProblems))
                dlg.ShowDialog(this);
        }

        private void UpdateDuplicateGroupsAfterDeletion()
        {
            Dictionary<string, bool> oldChecked = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _dupGroups.Count; i++)
            {
                DuplicateGroup g = _dupGroups[i];
                for (int f = 0; f < g.Files.Count; f++) oldChecked[g.Files[f].Path] = g.Files[f].Checked;
            }
            List<DuplicateGroup> kept = new List<DuplicateGroup>();
            for (int i = 0; i < _dupGroups.Count; i++)
            {
                DuplicateGroup g = _dupGroups[i];
                List<DuplicateFile> alive = new List<DuplicateFile>();
                for (int f = 0; f < g.Files.Count; f++)
                {
                    if (File.Exists(g.Files[f].Path)) alive.Add(g.Files[f]);
                }
                if (alive.Count < 2) continue;
                alive.Sort(DuplicateFinder.CompareForOriginal);
                g.WastedBytes = 0;
                for (int f = 0; f < alive.Count; f++)
                {
                    DuplicateFile df = alive[f];
                    df.IsOriginal = (f == 0);
                    bool wasChecked;
                    oldChecked.TryGetValue(df.Path, out wasChecked);
                    df.Checked = (f == 0) ? false : wasChecked;
                    if (f > 0) g.WastedBytes += df.Size;
                }
                g.Files = alive;
                kept.Add(g);
            }
            kept.Sort(delegate(DuplicateGroup a, DuplicateGroup b)
            {
                int c = b.WastedBytes.CompareTo(a.WastedBytes);
                if (c != 0) return c;
                return string.Compare(a.Files[0].Name, b.Files[0].Name, StringComparison.OrdinalIgnoreCase);
            });
            for (int i = 0; i < kept.Count; i++)
            {
                kept[i].Id = i;
                for (int f = 0; f < kept[i].Files.Count; f++) kept[i].Files[f].GroupId = i;
            }
            _dupGroups = kept;
            RebuildDuplicateRows();
            PopulateDuplicateList();
        }

        private void BuildCleanupTab()
        {
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Margin = new Padding(0);
            layout.ColumnCount = 1;
            layout.RowCount = 3;
            layout.BackColor = Color.White;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));

            TableLayoutPanel bar = MakeBar(86, new int[] { 30, 40 });

            TableLayoutPanel r0 = MakeRow(28);
            lblCleanupInfo = MakeLabel("Оценка кандидатов на очистку...", true, Color.FromArgb(24, 48, 79), ContentAlignment.MiddleLeft, true);
            AddCell(r0, lblCleanupInfo, 0, true, new Padding(0, 0, 0, 0));

            TableLayoutPanel r1 = MakeRow(38);
            btnCleanupRefresh = MakeSecondaryButton("Обновить оценку");
            btnCleanupRefresh.Click += delegate { RequestCleanupRefresh(); };
            AddCell(r1, btnCleanupRefresh, 132, false, new Padding(0, 3, 6, 3));
            btnCleanupCheckSafe = MakeSecondaryButton("Отметить безопасные");
            ToolTip tip = new ToolTip();
            tip.SetToolTip(btnCleanupCheckSafe, "Отметить все безопасные папки кэшей и временных файлов (категория «Безопасно»)");
            btnCleanupCheckSafe.Click += delegate { CheckSafeCandidates(); };
            AddCell(r1, btnCleanupCheckSafe, 164, false, new Padding(0, 3, 6, 3));
            btnCleanupUncheck = MakeSecondaryButton("Снять выбор");
            btnCleanupUncheck.Click += delegate { UncheckAllCandidates(); };
            AddCell(r1, btnCleanupUncheck, 106, false, new Padding(0, 3, 8, 3));
            btnCleanupOpen = MakeSecondaryButton("Открыть в Проводнике");
            tip.SetToolTip(btnCleanupOpen, "Открыть выбранную в списке папку в Проводнике");
            btnCleanupOpen.Click += delegate
            {
                if (lvCleanup.SelectedItems.Count > 0)
                {
                    CleanupCandidate c = lvCleanup.SelectedItems[0].Tag as CleanupCandidate;
                    if (c != null) ExplorerHelper.OpenFolder(c.Path);
                }
            };
            AddCell(r1, btnCleanupOpen, 174, false, new Padding(0, 3, 8, 3));
            lblCleanupSelected = MakeLabel("Выбрано: 0", true, Color.FromArgb(24, 48, 79), ContentAlignment.MiddleLeft, true);
            AddCell(r1, lblCleanupSelected, 0, true, new Padding(4, 0, 6, 0));
            btnCleanupClear = MakeDangerButton("Очистить выбранные");
            btnCleanupClear.Click += delegate { ClearCheckedCandidates(); };
            AddCell(r1, btnCleanupClear, 178, false, new Padding(0, 3, 0, 3));

            bar.Controls.Add(r0, 0, 0);
            bar.Controls.Add(r1, 0, 1);

            lvCleanup = new BufferedListView();
            lvCleanup.Dock = DockStyle.Fill;
            lvCleanup.View = View.Details;
            lvCleanup.FullRowSelect = true;
            lvCleanup.HideSelection = false;
            lvCleanup.CheckBoxes = true;
            lvCleanup.MultiSelect = true;
            lvCleanup.BorderStyle = BorderStyle.None;
            lvCleanup.BackColor = Color.White;
            lvCleanup.Font = new Font("Segoe UI", 9.5F);
            lvCleanup.Columns.Add(CleanupHeaders[0], 300, HorizontalAlignment.Left);
            lvCleanup.Columns.Add(CleanupHeaders[1], 130, HorizontalAlignment.Left);
            lvCleanup.Columns.Add(CleanupHeaders[2], 105, HorizontalAlignment.Left);
            lvCleanup.Columns.Add(CleanupHeaders[3], 90, HorizontalAlignment.Left);
            lvCleanup.Columns.Add(CleanupHeaders[4], 130, HorizontalAlignment.Left);
            lvCleanup.Columns.Add(CleanupHeaders[5], 440, HorizontalAlignment.Left);
            lvCleanup.ColumnClick += lvCleanup_ColumnClick;
            lvCleanup.ItemChecked += lvCleanup_ItemChecked;
            lvCleanup.SelectedIndexChanged += delegate { UpdateCleanupSelection(); };
            lvCleanup.ItemActivate += delegate
            {
                CleanupCandidate c = GetFocusedCandidate();
                if (c != null) ExplorerHelper.OpenFolder(c.Path);
            };
            lvCleanup.MouseDown += ListMouseDown;
            lvCleanup.Resize += delegate { FitColumn(lvCleanup, 5); };

            cmsCleanup = MakeContextMenu(
                MenuItem("Открыть в Проводнике", delegate { CleanupCandidate c = GetFocusedCandidate(); if (c != null) ExplorerHelper.OpenFolder(c.Path); }, true, false),
                MenuItem("Копировать путь", delegate { CleanupCandidate c = GetFocusedCandidate(); if (c != null) CopyText(c.Path); }, false, false),
                new ToolStripSeparator(),
                MenuItem("Очистить содержимое...", delegate
                {
                    CleanupCandidate c = GetFocusedCandidate();
                    if (c != null) ClearCandidates(new List<CleanupCandidate>(new CleanupCandidate[] { c }));
                }, false, true)
            );
            lvCleanup.ContextMenuStrip = cmsCleanup;

            lblCleanupNote = MakeLabel("Отметьте флажками папки кэшей и временных файлов и нажмите «Очистить выбранные». Удаляется содержимое папок, сами папки сохраняются.", false, Color.FromArgb(80, 92, 108), ContentAlignment.MiddleLeft, true);
            lblCleanupNote.BackColor = Color.FromArgb(244, 247, 251);
            lblCleanupNote.Padding = new Padding(12, 4, 12, 4);
            lblCleanupNote.Margin = new Padding(0);
            lblCleanupNote.Dock = DockStyle.Fill;

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(lvCleanup, 0, 1);
            layout.Controls.Add(lblCleanupNote, 0, 2);
            tabCleanup.Controls.Add(layout);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private static void SetCueBanner(TextBox tb, string text)
        {
            try
            {
                // EM_SETCUEBANNER = 0x1501
                tb.HandleCreated += delegate { SendMessage(tb.Handle, 0x1501, (IntPtr)1, text); };
            }
            catch { }
        }

        private void SetDebounced(Action action)
        {
            _debounceAction = action;
            _debounceTimer.Stop();
            _debounceTimer.Start();
        }

        private void CopyText(string text)
        {
            try { Clipboard.SetText(text ?? ""); } catch { }
        }

        private void RunOnUi(Action action)
        {
            try
            {
                if (IsDisposed || Disposing) return;
                if (InvokeRequired) BeginInvoke(action); else action();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        // =====================================================================
        // Верхняя панель: выбор диска и запуск анализа
        // =====================================================================

        private void PopulateDrives()
        {
            _volumes = ScanEngine.GetVolumes();
            _driveRoots.Clear();
            _suppressDriveEvent = true;
            cmbPath.Items.Clear();
            for (int i = 0; i < _volumes.Count; i++)
            {
                VolumeInfo v = _volumes[i];
                _driveRoots.Add(v.Root);
                cmbPath.Items.Add(v.Name + "  —  свободно " + Fmt.Bytes(v.FreeBytes) + " из " + Fmt.Bytes(v.TotalBytes));
            }
            string sysRoot = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + "\\";
            cmbPath.Text = Directory.Exists(sysRoot) ? sysRoot : (_volumes.Count > 0 ? _volumes[0].Root : "C:\\");
            _suppressDriveEvent = false;
        }

        private void cmbPath_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_suppressDriveEvent) return;
            int idx = cmbPath.SelectedIndex;
            if (idx >= 0 && idx < _driveRoots.Count)
            {
                _suppressDriveEvent = true;
                cmbPath.Text = _driveRoots[idx];
                _suppressDriveEvent = false;
            }
        }

        private void btnBrowse_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Выберите диск или папку для анализа";
                dlg.ShowNewFolderButton = false;
                string cur = null;
                try { cur = ScanEngine.NormalizePath(cmbPath.Text); } catch { }
                if (!string.IsNullOrEmpty(cur) && Directory.Exists(cur)) dlg.SelectedPath = cur;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _suppressDriveEvent = true;
                    cmbPath.Text = dlg.SelectedPath;
                    _suppressDriveEvent = false;
                }
            }
        }

        private string ResolveInputPath(out string error)
        {
            error = null;
            string text = (cmbPath.Text ?? "").Trim();
            if (text.Length == 0) { error = "Укажите диск или папку для анализа."; return null; }
            int idx = cmbPath.SelectedIndex;
            if (idx >= 0 && idx < _driveRoots.Count && string.Equals(cmbPath.Items[idx].ToString(), text, StringComparison.Ordinal)) return _driveRoots[idx];
            for (int i = 0; i < _driveRoots.Count; i++)
            {
                if (string.Equals(cmbPath.Items[i].ToString(), text, StringComparison.Ordinal)) return _driveRoots[i];
            }
            string full;
            try { full = ScanEngine.NormalizePath(text); }
            catch { error = "Некорректный путь: " + text; return null; }
            if (!Directory.Exists(full)) { error = "Папка не найдена: " + full; return null; }
            return full;
        }

        private void btnAnalyze_Click(object sender, EventArgs e)
        {
            if (_scanning) return;
            string error;
            string root = ResolveInputPath(out error);
            if (root == null)
            {
                MessageBox.Show(this, error, "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            StartScan(root);
        }

        private void btnStop_Click(object sender, EventArgs e)
        {
            if (_scanning && _scanCancel != null)
            {
                _scanCancel.Value = true;
                btnStop.Enabled = false;
                lblScanStatus.Text = "Остановка сканирования...";
            }
        }

        private void SetScanUi(bool scanning)
        {
            _scanning = scanning;
            btnAnalyze.Enabled = !scanning;
            btnAnalyze.Text = scanning ? "Анализ..." : "Анализировать";
            btnStop.Enabled = scanning;
            btnBrowse.Enabled = !scanning;
            cmbPath.Enabled = !scanning;
            if (scanning)
            {
                pbScan.Style = ProgressBarStyle.Marquee;
                pbScan.MarqueeAnimationSpeed = 25;
            }
            else
            {
                pbScan.Style = ProgressBarStyle.Blocks;
                pbScan.Value = 0;
            }
        }

        private void StartScan(string root)
        {
            CancelFlag cancel = new CancelFlag();
            _scanCancel = cancel;
            SetScanUi(true);
            _suppressDriveEvent = true;
            cmbPath.Text = root;
            _suppressDriveEvent = false;
            lblScanStatus.Text = "Сканирование " + root + "...";
            Thread t = new Thread(delegate()
            {
                ScanResult res = null;
                try
                {
                    res = ScanEngine.Scan(root, 2000, delegate(ScanProgressInfo p)
                    {
                        RunOnUi(delegate
                        {
                            if (!_scanning || !object.ReferenceEquals(_scanCancel, cancel)) return;
                            string cur = p.CurrentPath ?? "";
                            if (cur.Length > 62) cur = "..." + cur.Substring(cur.Length - 59);
                            lblScanStatus.Text = "Сканирование: файлов " + Fmt.Num(p.Files) + " · каталогов " + Fmt.Num(p.Dirs) + " · " + Fmt.Bytes(p.Bytes) + "   " + cur;
                        });
                    }, cancel);
                }
                catch (Exception ex)
                {
                    RunOnUi(delegate
                    {
                        if (!object.ReferenceEquals(_scanCancel, cancel)) return;
                        SetScanUi(false);
                        lblScanStatus.Text = "Ошибка сканирования: " + Fmt.CleanMessage(ex);
                        MessageBox.Show(this, "Ошибка сканирования:\n" + ex.Message, "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    });
                    return;
                }
                RunOnUi(delegate
                {
                    if (!object.ReferenceEquals(_scanCancel, cancel)) return;
                    OnScanFinished(res);
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OnScanFinished(ScanResult res)
        {
            SetScanUi(false);
            if (res == null || res.Cancelled)
            {
                lblScanStatus.Text = "Сканирование остановлено пользователем. Прежние результаты сохранены.";
                return;
            }
            if (res.Root == null)
            {
                lblScanStatus.Text = "Не удалось просканировать каталог.";
                MessageBox.Show(this, "Не удалось просканировать каталог:\n" + string.Join("\n", res.ErrorSamples.ToArray()), "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _result = res;
            _currentBrowse = res.Root;
            _browseHistory.Clear();
            _visibleBrowseNodes.Clear();
            _visibleTopNodes.Clear();
            _visibleCandidates.Clear();
            _browseFilter = "";
            _topQuery = "";
            _fileFilter = "";
            _suppressFilterEvents = true;
            try
            {
                txtBrowseFilter.Text = "";
                txtTopSearch.Text = "";
                txtFileFilter.Text = "";
                cmbMinSize.SelectedIndex = 0;
            }
            finally { _suppressFilterEvents = false; }

            // на всякий случай сбрасываем отметки кандидатов (дерево новое)
            for (int i = 0; i < _candidates.Count; i++) _candidates[i].Checked = false;

            lblScanStatus.Text = "Готово за " + res.DurationSeconds.ToString("0.0", Inv) + " с: " + Fmt.Bytes(res.TotalSize) + " · файлов " + Fmt.Num(res.TotalFiles) + " · каталогов " + Fmt.Num(res.TotalDirs) + (res.Errors > 0 ? " · ошибок доступа: " + Fmt.Num(res.Errors) : "");
            BuildOverview();
            EnsureBrowseNodeValid();
            PopulateBrowseList();
            PopulateTopDirs();
            PopulateFilesList();
            UpdateSelectionLabels();
            if (_candidates.Count > 0 && lvCleanup.Items.Count > 0) PopulateCleanupList();
            RequestCleanupRefresh();
        }

        private void tabs_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateStatusHint();
            if (_result == null) return;
            TabPage page = tabs.SelectedTab;
            if (page == tabBrowse) { EnsureBrowseNodeValid(); PopulateBrowseList(); }
            else if (page == tabTopDirs) PopulateTopDirs();
            else if (page == tabFiles) PopulateFilesList();
            else if (page == tabCleanup)
            {
                // Оценка кандидатов запускается лениво — при первом открытии вкладки.
                if (_cleanupBusy) { UpdateCleanupInfoText(); UpdateCleanupSelection(); }
                else if (_candidates.Count == 0 && _cleanupUpdatedAt.Year < 2000) RequestCleanupRefresh();
                else PopulateCleanupList();
            }
            else if (page == tabOverview) { /* текст уже актуален */ }
        }

        private void UpdateStatusHint()
        {
            if (lblStatusHint == null) return;
            TabPage page = tabs.SelectedTab;
            if (page == tabBrowse)
                lblStatusHint.Text = "Каталоги: двойной щелчок — перейти в папку · флажок — выбрать для удаления · правый щелчок — открыть в Проводнике или удалить.";
            else if (page == tabTopDirs)
                lblStatusHint.Text = "Топ каталогов: поиск по всем папкам · флажок — выбрать · двойной щелчок — открыть папку в Проводнике.";
            else if (page == tabFiles)
                lblStatusHint.Text = "Крупнейшие файлы: двойной щелчок — показать файл в Проводнике · правый щелчок — открыть папку.";
            else if (page == tabDuplicates)
                lblStatusHint.Text = "Дубликаты: поиск по размеру, CRC32 и побайтовой проверке. Отмечены все копии, кроме первого файла; проверьте и нажмите «Удалить выбранные».";
            else if (page == tabCleanup)
                lblStatusHint.Text = "Очистка: отметьте папки кэшей/временных файлов и нажмите «Очистить выбранные». Содержимое удаляется, сами папки сохраняются.";
            else if (page == tabOverview)
                lblStatusHint.Text = "Обзор результатов: итоги сканирования, крупнейшие категории, типы файлов, возраст и ошибки доступа.";
            else
                lblStatusHint.Text = "Анализ только читает диск. Удаление — только по вашей команде, после подтверждения.";
        }

        // =====================================================================
        // Вспомогательные функции списков
        // =====================================================================

        private void FitColumn(ListView lv, int index)
        {
            if (lv == null || lv.Columns.Count <= index) return;
            int sum = 0;
            for (int i = 0; i < lv.Columns.Count; i++) if (i != index) sum += lv.Columns[i].Width;
            int w = lv.ClientSize.Width - sum - SystemInformation.VerticalScrollBarWidth - 10;
            if (w < 160) w = 160;
            if (lv.Columns[index].Width != w) lv.Columns[index].Width = w;
        }

        private static void UpdateSortGlyphs(ListView lv, int col, bool asc, string[] headers)
        {
            for (int i = 0; i < headers.Length && i < lv.Columns.Count; i++)
                lv.Columns[i].Text = headers[i] + (i == col ? (asc ? "  ▲" : "  ▼") : "");
        }

        private static DirNode GetFocusedNode(ListView lv)
        {
            if (lv.FocusedItem != null)
            {
                DirNode n = lv.FocusedItem.Tag as DirNode;
                if (n != null) return n;
            }
            if (lv.SelectedItems.Count > 0) return lv.SelectedItems[0].Tag as DirNode;
            return null;
        }

        private FileEntry GetFocusedFile()
        {
            if (lvFiles.FocusedItem != null)
            {
                FileEntry f = lvFiles.FocusedItem.Tag as FileEntry;
                if (f != null) return f;
            }
            if (lvFiles.SelectedItems.Count > 0) return lvFiles.SelectedItems[0].Tag as FileEntry;
            return null;
        }

        private CleanupCandidate GetFocusedCandidate()
        {
            if (lvCleanup.FocusedItem != null)
            {
                CleanupCandidate c = lvCleanup.FocusedItem.Tag as CleanupCandidate;
                if (c != null) return c;
            }
            if (lvCleanup.SelectedItems.Count > 0) return lvCleanup.SelectedItems[0].Tag as CleanupCandidate;
            return null;
        }

        private void ListMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            ListView lv = sender as ListView;
            if (lv == null) return;
            ListViewHitTestInfo hit = lv.HitTest(e.Location);
            if (hit.Item != null)
            {
                lv.SelectedItems.Clear();
                hit.Item.Selected = true;
                hit.Item.Focused = true;
            }
        }

        // =====================================================================
        // Обзор
        // =====================================================================

        private void ShowInitialOverview()
        {
            lblOverview.Text = "Анализ дискового пространства ещё не выполнялся";
            txtOverview.Text =
                "Как пользоваться:\r\n\r\n" +
                "  1. Выберите диск в списке или укажите папку (кнопка «Обзор...»).\r\n" +
                "  2. Нажмите «Анализировать» — программа построит дерево каталогов с размерами.\r\n" +
                "  3. Вкладка «Каталоги» — переход по папкам, открытие в Проводнике, удаление выбранных папок\r\n" +
                "     по одной (правый щелчок → «Удалить папку...») или пакетно (флажки → «Удалить выбранные»).\r\n" +
                "  4. Вкладка «Топ каталогов» — поиск по всем найденным каталогам, фильтр по минимальному размеру,\r\n" +
                "     пакетное удаление отмеченных папок.\r\n" +
                "  5. Вкладка «Крупнейшие файлы» — самые большие файлы с переходом к ним в Проводнике.\r\n" +
                "  6. Вкладка «Дубликаты» — поиск одинаковых файлов по размеру, CRC32 и побайтовой проверке\r\n" +
                "     (по умолчанию в «Загрузках» и Telegram Desktop); отмечаются все копии, кроме первой.\r\n" +
                "  7. Вкладка «Очистка» — папки временных файлов и кэшей; можно отметить и очистить содержимое.\r\n\r\n" +
                "Анализ только читает диск и ничего не изменяет.\r\n" +
                "Удаление выполняется только по вашей команде: в диалоге подтверждения можно выбрать\r\n" +
                "«В корзину» (можно восстановить) или «Удалить безвозвратно» (место освобождается сразу).\r\n" +
                "Занятые файлы и файлы без прав доступа будут пропущены — после операции появится отчёт.\r\n\r\n" +
                "Вкладка «Очистка» оценивается автоматически при первом открытии (или по кнопке «Обновить оценку»).\r\n";
            txtOverview.Select(0, 0);
            BuildBrowseEmptyLabels();
        }

        private void BuildBrowseEmptyLabels()
        {
            lblPath.Text = "Анализ ещё не выполнялся";
            lblBrowseInfo.Text = "";
            lblTopInfo.Text = "Анализ ещё не выполнялся.";
            lblFilesInfo.Text = "Анализ ещё не выполнялся.";
            lblBrowseSelected.Text = "Выбрано: 0";
            lblTopSelected.Text = "Выбрано: 0";
            btnBack.Enabled = false;
            btnUp.Enabled = false;
            btnOpenCurrent.Enabled = false;
            UpdateSelectionLabels();
            UpdateCleanupSelection();
        }

        private void GetCleanupSums(out long safeBytes, out int safeCount, out long cautionBytes, out int cautionCount)
        {
            safeBytes = 0; safeCount = 0; cautionBytes = 0; cautionCount = 0;
            for (int i = 0; i < _candidates.Count; i++)
            {
                CleanupCandidate c = _candidates[i];
                if (!c.Exists || c.Size <= 0) continue;
                if (c.Category == "Safe") { safeBytes += c.Size; safeCount++; }
                else { cautionBytes += c.Size; cautionCount++; }
            }
        }

        private void BuildOverview()
        {
            ScanResult res = _result;
            if (res == null || res.Root == null) { ShowInitialOverview(); return; }

            double dur = res.DurationSeconds;
            lblOverview.Text = res.RootPath + "   ·   " + Fmt.Bytes(res.TotalSize) + "   ·   файлов: " + Fmt.Num(res.TotalFiles) + "   ·   каталогов: " + Fmt.Num(res.TotalDirs) + "   ·   " + dur.ToString("0.0", Inv) + " с";

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("ИТОГИ СКАНИРОВАНИЯ");
            sb.AppendLine("  Каталог:                           " + res.RootPath);
            sb.AppendLine("  Общий размер (логически):          " + Fmt.Bytes(res.TotalSize) + "   (жёсткие ссылки учитываются по каждому пути)");
            sb.AppendLine("  Файлов:                            " + Fmt.Num(res.TotalFiles));
            sb.AppendLine("  Каталогов:                         " + Fmt.Num(res.TotalDirs));
            sb.AppendLine("  Время сканирования:                " + dur.ToString("0.0", Inv) + " с   (" + res.FinishedAt.ToString("dd.MM.yyyy HH:mm:ss", Inv) + ")");
            sb.AppendLine("  Пропущено ссылок (reparse points): " + Fmt.Num(res.ReparseSkipped) + "   ·   ошибок доступа/чтения: " + Fmt.Num(res.Errors));
            sb.AppendLine();

            sb.AppendLine("ЛОКАЛЬНЫЕ ДИСКИ");
            List<VolumeInfo> vols = res.Volumes != null && res.Volumes.Count > 0 ? res.Volumes : ScanEngine.GetVolumes();
            for (int i = 0; i < vols.Count; i++)
            {
                VolumeInfo v = vols[i];
                sb.AppendLine("  " + v.Name.PadRight(4) + " " + v.Format.PadRight(6) + " всего " + Fmt.Bytes(v.TotalBytes).PadLeft(9) + "   занято " + Fmt.Bytes(v.UsedBytes).PadLeft(9) + "   свободно " + Fmt.Bytes(v.FreeBytes).PadLeft(9) + " (" + v.FreePercent.ToString("0.0", Inv) + "%)");
            }
            sb.AppendLine();

            sb.AppendLine("КРУПНЕЙШИЕ КАТЕГОРИИ (каталоги верхнего уровня)");
            List<DirNode> top = new List<DirNode>(res.Root.Children);
            SortDirs(top, 1, false);
            int shown = Math.Min(top.Count, 15);
            long rootBytes = res.TotalSize > 0 ? res.TotalSize : 1;
            for (int i = 0; i < shown; i++)
            {
                DirNode n = top[i];
                double pct = 100.0 * n.Size / rootBytes;
                sb.AppendLine("  " + (i + 1).ToString().PadLeft(2) + ".  " + Fmt.Bytes(n.Size).PadLeft(9) + "  " + pct.ToString("0.0", Inv).PadLeft(5) + "%  " + n.FullPath + "   ·   файлов: " + Fmt.Num(n.FileCount));
            }
            if (top.Count > shown)
            {
                long restBytes = 0;
                for (int i = shown; i < top.Count; i++) restBytes += top[i].Size;
                sb.AppendLine("  ... ещё " + Fmt.Num(top.Count - shown) + " каталогов на сумму " + Fmt.Bytes(restBytes));
            }
            sb.AppendLine();

            sb.AppendLine("РАСПРЕДЕЛЕНИЕ ПО ТИПАМ ФАЙЛОВ (топ-15 по размеру)");
            int extShown = Math.Min(res.Extensions.Count, 15);
            for (int i = 0; i < extShown; i++)
            {
                ExtStat e = res.Extensions[i];
                double pct = 100.0 * e.Size / rootBytes;
                sb.AppendLine("  " + Fmt.Ext(e.Extension).PadRight(20) + Fmt.Bytes(e.Size).PadLeft(10) + "  " + pct.ToString("0.0", Inv).PadLeft(5) + "%   файлов: " + Fmt.Num(e.Count));
            }
            sb.AppendLine();

            sb.AppendLine("ВОЗРАСТ ФАЙЛОВ (по дате изменения)");
            for (int i = 0; i < 5; i++)
            {
                double pct = 100.0 * res.AgeSize[i] / rootBytes;
                sb.AppendLine("  " + ScanResult.AgeLabels[i].PadRight(20) + Fmt.Bytes(res.AgeSize[i]).PadLeft(10) + "  " + pct.ToString("0.0", Inv).PadLeft(5) + "%   файлов: " + Fmt.Num(res.AgeCount[i]));
            }
            sb.AppendLine();

            long safeBytes, cautionBytes; int safeCount, cautionCount;
            GetCleanupSums(out safeBytes, out safeCount, out cautionBytes, out cautionCount);
            sb.AppendLine("ОЧИСТКА (подробно — на вкладке «Очистка»)");
            if (_candidates.Count == 0)
                sb.AppendLine("  Оценка кандидатов ещё не выполнена или не найдено ни одной папки кэшей/временных файлов.");
            else
                sb.AppendLine("  Безопасно: " + Fmt.Bytes(safeBytes) + " (" + Fmt.Num(safeCount) + " папок)   ·   осторожно: " + Fmt.Bytes(cautionBytes) + " (" + Fmt.Num(cautionCount) + " папок)   ·   обновлено: " + (_cleanupUpdatedAt.Year > 2000 ? _cleanupUpdatedAt.ToString("HH:mm:ss") : "—"));
            sb.AppendLine();

            sb.AppendLine("ЧТО МОЖНО СДЕЛАТЬ ДАЛЬШЕ");
            sb.AppendLine("  • «Каталоги»          — перейти в папку (двойной щелчок), открыть в Проводнике, удалить выбранные папки.");
            sb.AppendLine("  • «Топ каталогов»     — поиск по всем каталогам, фильтр по размеру, пакетное удаление отмеченных.");
            sb.AppendLine("  • «Крупнейшие файлы»  — самые большие файлы; двойной щелчок — показать в Проводнике.");
            sb.AppendLine("  • «Дубликаты»         — одинаковые файлы по размеру, CRC32 и побайтовой проверке; копии, кроме первой, отмечены.");
            sb.AppendLine("  • «Очистка»           — временные файлы и кэши; отметить и очистить содержимое папок.");
            if (res.Errors > 0 && res.ErrorSamples.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("НЕДОСТУПНЫЕ ПУТИ (показаны первые " + Math.Min(10, res.ErrorSamples.Count) + " из " + Fmt.Num(res.Errors) + " ошибок)");
                int lim = Math.Min(10, res.ErrorSamples.Count);
                for (int i = 0; i < lim; i++) sb.AppendLine("  " + res.ErrorSamples[i]);
            }

            int scroll = txtOverview.SelectionStart;
            txtOverview.Text = sb.ToString();
            try { txtOverview.SelectionStart = Math.Min(scroll, txtOverview.TextLength); txtOverview.SelectionLength = 0; } catch { }
        }

        // =====================================================================
        // Сортировка
        // =====================================================================

        private static int CompareDirs(DirNode a, DirNode b, int col)
        {
            int c;
            switch (col)
            {
                case 0: c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
                case 3: c = a.FileCount.CompareTo(b.FileCount); break;
                case 4: c = a.LastWrite.CompareTo(b.LastWrite); break;
                case 5: c = string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase); break;
                default: c = a.Size.CompareTo(b.Size); break;
            }
            if (c == 0) c = string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase);
            return c;
        }

        private static void SortDirs(List<DirNode> list, int col, bool asc)
        {
            list.Sort(delegate(DirNode a, DirNode b)
            {
                int c = CompareDirs(a, b, col);
                return asc ? c : -c;
            });
        }

        private static void SortFiles(List<FileEntry> list, int col, bool asc)
        {
            list.Sort(delegate(FileEntry a, FileEntry b)
            {
                int c;
                switch (col)
                {
                    case 0: c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
                    case 2: c = a.LastWrite.CompareTo(b.LastWrite); break;
                    case 3: c = string.Compare(a.DirectoryPath, b.DirectoryPath, StringComparison.OrdinalIgnoreCase); break;
                    default: c = a.Size.CompareTo(b.Size); break;
                }
                if (c == 0) c = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
                return asc ? c : -c;
            });
        }

        private static void SortCandidates(List<CleanupCandidate> list, int col, bool asc)
        {
            list.Sort(delegate(CleanupCandidate a, CleanupCandidate b)
            {
                int c;
                switch (col)
                {
                    case 0: c = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase); break;
                    case 1: c = (a.Category == "Safe" ? 0 : 1).CompareTo(b.Category == "Safe" ? 0 : 1); break;
                    case 3: c = a.Files.CompareTo(b.Files); break;
                    case 4: c = a.LastWrite.CompareTo(b.LastWrite); break;
                    case 5: c = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase); break;
                    default: c = a.Size.CompareTo(b.Size); break;
                }
                if (c == 0) c = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
                return asc ? c : -c;
            });
        }

        // =====================================================================
        // Вкладка «Каталоги»
        // =====================================================================

        private void NavigateTo(DirNode node, bool addHistory)
        {
            if (node == null || _result == null) return;
            if (addHistory && _currentBrowse != null && !object.ReferenceEquals(_currentBrowse, node)) _browseHistory.Add(_currentBrowse);
            _currentBrowse = node;
            if (tabs.SelectedTab != tabBrowse) tabs.SelectedTab = tabBrowse; else PopulateBrowseList();
        }

        private void GoBack()
        {
            if (_result == null) return;
            while (_browseHistory.Count > 0)
            {
                DirNode prev = _browseHistory[_browseHistory.Count - 1];
                _browseHistory.RemoveAt(_browseHistory.Count - 1);
                if (ScanEngine.IsAttached(prev, _result.Root) && Directory.Exists(prev.FullPath))
                {
                    _currentBrowse = prev;
                    PopulateBrowseList();
                    return;
                }
            }
            PopulateBrowseList();
        }

        private void GoUp()
        {
            if (_result == null || _currentBrowse == null) return;
            if (_currentBrowse.Parent != null) NavigateTo(_currentBrowse.Parent, true);
        }

        private void EnsureBrowseNodeValid()
        {
            if (_result == null || _result.Root == null) { _currentBrowse = null; return; }
            if (_currentBrowse == null) { _currentBrowse = _result.Root; return; }
            DirNode c = _currentBrowse;
            while (c != null && !(ScanEngine.IsAttached(c, _result.Root) && Directory.Exists(c.FullPath))) c = c.Parent;
            if (c == null) c = _result.Root;
            _currentBrowse = c;
            _browseHistory.RemoveAll(delegate(DirNode h) { return !(ScanEngine.IsAttached(h, _result.Root) && Directory.Exists(h.FullPath)); });
        }

        private void PopulateBrowseList()
        {
            _visibleBrowseNodes.Clear();
            if (_result == null || _currentBrowse == null)
            {
                _suppressCheckEvents = true;
                lvBrowse.BeginUpdate();
                try { lvBrowse.Items.Clear(); } finally { _suppressCheckEvents = false; lvBrowse.EndUpdate(); }
                lblPath.Text = "Анализ ещё не выполнялся";
                lblBrowseInfo.Text = "";
                btnBack.Enabled = false;
                btnUp.Enabled = false;
                btnOpenCurrent.Enabled = false;
                UpdateSelectionLabels();
                return;
            }

            DirNode current = _currentBrowse;
            lblPath.Text = current.FullPath + (current.Parent == null ? "   (корень анализа)" : "");

            string filter = (_browseFilter ?? "").Trim();
            List<DirNode> nodes = new List<DirNode>();
            for (int i = 0; i < current.Children.Count; i++)
            {
                DirNode c = current.Children[i];
                if (filter.Length == 0 || c.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 || c.FullPath.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) nodes.Add(c);
            }
            SortDirs(nodes, _browseSortCol, _browseSortAsc);

            int limit = Math.Min(nodes.Count, 5000);
            long rootBytes = _result.TotalSize > 0 ? _result.TotalSize : 1;
            _suppressCheckEvents = true;
            lvBrowse.BeginUpdate();
            try
            {
                lvBrowse.Items.Clear();
                for (int i = 0; i < limit; i++)
                {
                    DirNode n = nodes[i];
                    ListViewItem item = new ListViewItem(n.Name);
                    item.SubItems.Add(Fmt.Bytes(n.Size).PadLeft(9));
                    item.SubItems.Add((100.0 * n.Size / rootBytes).ToString("0.0", Inv) + "%");
                    item.SubItems.Add(Fmt.Num(n.FileCount).PadLeft(10));
                    item.SubItems.Add(Fmt.Date(n.LastWrite));
                    item.Tag = n;
                    item.Checked = n.Checked;
                    lvBrowse.Items.Add(item);
                    _visibleBrowseNodes.Add(n);
                }
            }
            finally { _suppressCheckEvents = false; lvBrowse.EndUpdate(); }

            string info = "Подпапок: " + Fmt.Num(current.Children.Count);
            if (filter.Length > 0) info += " (показано: " + Fmt.Num(nodes.Count) + ")";
            if (nodes.Count > limit) info += " · показаны первые " + Fmt.Num(limit) + " — уточните фильтр";
            info += "   ·   всего в папке: " + Fmt.Bytes(current.Size) + "   ·   файлов: " + Fmt.Num(current.FileCount) + "   ·   изменена: " + Fmt.Date(current.LastWrite);
            if (current.Children.Count == 0) info += "   ·   подпапок нет (файлы — на вкладке «Крупнейшие файлы»)";
            lblBrowseInfo.Text = info;
            UpdateSortGlyphs(lvBrowse, _browseSortCol, _browseSortAsc, BrowseHeaders);
            btnBack.Enabled = _browseHistory.Count > 0;
            btnUp.Enabled = current.Parent != null;
            btnOpenCurrent.Enabled = true;
            UpdateSelectionLabels();
        }

        private void lvBrowse_ColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (e.Column == _browseSortCol) _browseSortAsc = !_browseSortAsc;
            else
            {
                _browseSortCol = e.Column;
                _browseSortAsc = !(e.Column == 1 || e.Column == 2 || e.Column == 3);
            }
            PopulateBrowseList();
        }

        private void lvBrowse_ItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (_suppressCheckEvents) return;
            DirNode n = e.Item.Tag as DirNode;
            if (n != null) n.Checked = e.Item.Checked;
            UpdateSelectionLabels();
        }

        private void UpdateBrowseSelectionUi()
        {
            btnOpenCurrent.Enabled = _currentBrowse != null;
        }

        private void CheckVisibleBrowse()
        {
            for (int i = 0; i < _visibleBrowseNodes.Count; i++) _visibleBrowseNodes[i].Checked = true;
            PopulateBrowseList();
        }

        // =====================================================================
        // Вкладка «Топ каталогов»
        // =====================================================================

        private long GetMinSizeBytes()
        {
            switch (cmbMinSize.SelectedIndex)
            {
                case 1: return 10L * 1024 * 1024;
                case 2: return 100L * 1024 * 1024;
                case 3: return 1024L * 1024 * 1024;
                default: return 0;
            }
        }

        private void PopulateTopDirs()
        {
            _visibleTopNodes.Clear();
            if (_result == null)
            {
                _suppressCheckEvents = true;
                lvTopDirs.BeginUpdate();
                try { lvTopDirs.Items.Clear(); } finally { _suppressCheckEvents = false; lvTopDirs.EndUpdate(); }
                lblTopInfo.Text = "Анализ ещё не выполнялся.";
                UpdateSelectionLabels();
                return;
            }

            string q = (_topQuery ?? "").Trim();
            long minSize = GetMinSizeBytes();
            bool hasFilter = q.Length > 0 || minSize > 0;
            List<DirNode> all = _result.AllDirs;
            List<DirNode> matches = new List<DirNode>();
            for (int i = 0; i < all.Count; i++)
            {
                DirNode n = all[i];
                if (n.Size < minSize) continue;
                if (q.Length > 0 && n.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && n.FullPath.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                matches.Add(n);
            }
            SortDirs(matches, _topSortCol, _topSortAsc);
            int limit = Math.Min(matches.Count, 1000);
            long rootBytes = _result.TotalSize > 0 ? _result.TotalSize : 1;

            _suppressCheckEvents = true;
            lvTopDirs.BeginUpdate();
            try
            {
                lvTopDirs.Items.Clear();
                for (int i = 0; i < limit; i++)
                {
                    DirNode n = matches[i];
                    ListViewItem item = new ListViewItem(n.Name);
                    item.SubItems.Add(Fmt.Bytes(n.Size).PadLeft(9));
                    item.SubItems.Add((100.0 * n.Size / rootBytes).ToString("0.0", Inv) + "%");
                    item.SubItems.Add(Fmt.Num(n.FileCount).PadLeft(10));
                    item.SubItems.Add(Fmt.Date(n.LastWrite));
                    item.SubItems.Add(n.FullPath);
                    item.Tag = n;
                    item.Checked = n.Checked;
                    lvTopDirs.Items.Add(item);
                    _visibleTopNodes.Add(n);
                }
            }
            finally { _suppressCheckEvents = false; lvTopDirs.EndUpdate(); }

            if (matches.Count == 0)
                lblTopInfo.Text = _result.AllDirs.Count == 0 ? "В выбранном каталоге нет подпапок." : "Ничего не найдено — измените запрос или минимальный размер.";
            else
            {
                string info = (hasFilter ? "Найдено папок: " : "Крупнейшие папки: ") + Fmt.Num(matches.Count) + " из " + Fmt.Num(_result.AllDirs.Count) + " · показано: " + Fmt.Num(limit);
                if (matches.Count > limit) info += " · сузьте поиск или увеличьте мин. размер, чтобы увидеть остальные";
                lblTopInfo.Text = info;
            }
            UpdateSortGlyphs(lvTopDirs, _topSortCol, _topSortAsc, TopHeaders);
            UpdateSelectionLabels();
        }

        private void lvTopDirs_ColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (e.Column == _topSortCol) _topSortAsc = !_topSortAsc;
            else
            {
                _topSortCol = e.Column;
                _topSortAsc = !(e.Column == 1 || e.Column == 2 || e.Column == 3);
            }
            PopulateTopDirs();
        }

        private void lvTopDirs_ItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (_suppressCheckEvents) return;
            DirNode n = e.Item.Tag as DirNode;
            if (n != null) n.Checked = e.Item.Checked;
            UpdateSelectionLabels();
        }

        private void CheckVisibleTop()
        {
            for (int i = 0; i < _visibleTopNodes.Count; i++) _visibleTopNodes[i].Checked = true;
            PopulateTopDirs();
        }

        // =====================================================================
        // Вкладка «Крупнейшие файлы»
        // =====================================================================

        private void PopulateFilesList()
        {
            if (_result == null)
            {
                lvFiles.BeginUpdate();
                try { lvFiles.Items.Clear(); } finally { lvFiles.EndUpdate(); }
                lblFilesInfo.Text = "Анализ ещё не выполнялся.";
                return;
            }
            string q = (_fileFilter ?? "").Trim();
            List<FileEntry> matches = new List<FileEntry>();
            for (int i = 0; i < _result.TopFiles.Count; i++)
            {
                FileEntry f = _result.TopFiles[i];
                if (q.Length == 0 || f.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || f.Path.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) matches.Add(f);
            }
            SortFiles(matches, _fileSortCol, _fileSortAsc);
            int limit = Math.Min(matches.Count, 2000);
            lvFiles.BeginUpdate();
            try
            {
                lvFiles.Items.Clear();
                for (int i = 0; i < limit; i++)
                {
                    FileEntry f = matches[i];
                    ListViewItem item = new ListViewItem(f.Name);
                    item.SubItems.Add(Fmt.Bytes(f.Size).PadLeft(9));
                    item.SubItems.Add(Fmt.Date(f.LastWrite));
                    item.SubItems.Add(f.DirectoryPath);
                    item.Tag = f;
                    lvFiles.Items.Add(item);
                }
            }
            finally { lvFiles.EndUpdate(); }
            lblFilesInfo.Text = "Показано: " + Fmt.Num(limit) + " из " + Fmt.Num(matches.Count) + (q.Length > 0 ? " найденных" : " крупнейших") + "   ·   всего файлов в просканированной области: " + Fmt.Num(_result.TotalFiles);
            UpdateSortGlyphs(lvFiles, _fileSortCol, _fileSortAsc, FileHeaders);
        }

        private void lvFiles_ColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (e.Column == _fileSortCol) _fileSortAsc = !_fileSortAsc;
            else
            {
                _fileSortCol = e.Column;
                _fileSortAsc = !(e.Column == 1 || e.Column == 2);
            }
            PopulateFilesList();
        }

        // =====================================================================
        // Выбор папок (общий для «Каталоги» и «Топ каталогов»)
        // =====================================================================

        private List<DirNode> GetCheckedTopMost()
        {
            List<DirNode> result = new List<DirNode>();
            if (_result == null) return result;
            List<DirNode> all = _result.AllDirs;
            for (int i = 0; i < all.Count; i++)
            {
                DirNode n = all[i];
                if (!n.Checked) continue;
                bool ancestorChecked = false;
                for (DirNode p = n.Parent; p != null; p = p.Parent)
                {
                    if (p.Checked) { ancestorChecked = true; break; }
                }
                if (!ancestorChecked) result.Add(n);
            }
            return result;
        }

        private void UpdateSelectionLabels()
        {
            List<DirNode> sel = GetCheckedTopMost();
            long bytes = 0;
            for (int i = 0; i < sel.Count; i++) bytes += sel[i].Size;
            string text = "Выбрано: " + Fmt.Num(sel.Count) + (sel.Count > 0 ? " · " + Fmt.Bytes(bytes) : "");
            if (lblBrowseSelected != null) lblBrowseSelected.Text = text;
            if (lblTopSelected != null) lblTopSelected.Text = text;
            if (btnDeleteBrowse != null) btnDeleteBrowse.Enabled = sel.Count > 0;
            if (btnDeleteTop != null) btnDeleteTop.Enabled = sel.Count > 0;
        }

        private void ClearAllChecks()
        {
            if (_result != null)
            {
                for (int i = 0; i < _result.AllDirs.Count; i++) _result.AllDirs[i].Checked = false;
            }
            if (tabs.SelectedTab == tabBrowse) PopulateBrowseList();
            else if (tabs.SelectedTab == tabTopDirs) PopulateTopDirs();
            else { UpdateSelectionLabels(); }
            // чтобы отметки не «застыли» на неактивной вкладке, обновим и её при следующем показе (tabs_SelectedIndexChanged)
            if (tabs.SelectedTab == tabBrowse) { /* Top обновится при переключении */ }
        }

        private void DeleteCheckedNodes()
        {
            List<DirNode> sel = GetCheckedTopMost();
            if (sel.Count == 0) return;
            DeleteNodesWithDialog(sel);
        }

        // =====================================================================
        // Удаление папок
        // =====================================================================

        private void DeleteNodesWithDialog(List<DirNode> requested)
        {
            if (_result == null || requested == null || requested.Count == 0) return;

            // Оставляем только существующие, привязанные к дереву и не корневые папки;
            // убираем вложенные, если выбран их родитель.
            HashSet<DirNode> set = new HashSet<DirNode>();
            for (int i = 0; i < requested.Count; i++)
            {
                DirNode n = requested[i];
                if (n == null || n.Parent == null) continue;
                if (!ScanEngine.IsAttached(n, _result.Root)) continue;
                if (!Directory.Exists(n.FullPath)) continue;
                set.Add(n);
            }
            List<DirNode> targets = new List<DirNode>();
            foreach (DirNode n in set)
            {
                bool covered = false;
                for (DirNode p = n.Parent; p != null; p = p.Parent)
                {
                    if (set.Contains(p)) { covered = true; break; }
                }
                if (!covered) targets.Add(n);
            }
            targets.Sort(delegate(DirNode a, DirNode b) { return a.Depth.CompareTo(b.Depth); });

            if (targets.Count == 0)
            {
                MessageBox.Show(this, "Выбранные папки уже отсутствуют на диске. Выполните анализ заново.", "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            List<DeleteItem> items = new List<DeleteItem>();
            long totalBytes = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                items.Add(new DeleteItem(targets[i].FullPath, targets[i].Size));
                totalBytes += targets[i].Size;
            }

            DeleteMode mode;
            using (DeleteDialog dlg = new DeleteDialog(false, items, totalBytes, 0))
            {
                dlg.ShowDialog(this);
                mode = dlg.SelectedMode;
            }
            if (mode == DeleteMode.Cancel) return;

            bool permanent = (mode == DeleteMode.Permanent);
            ProgressForm pf = new ProgressForm(permanent ? "Удаление папок" : "Удаление папок в корзину", "Удаление: 0 из " + targets.Count, true);
            DeleteOutcome outcome = null;
            Exception workerError = null;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    List<string> paths = new List<string>();
                    for (int i = 0; i < targets.Count; i++) paths.Add(targets[i].FullPath);
                    Action<int, int> onItem = delegate(int cur, int total)
                    {
                        pf.PostStatus((permanent ? "Удаление папки " : "Перемещение в корзину: ") + cur + " из " + total);
                    };
                    Action<string> onStatus = delegate(string p) { pf.PostDetail(p); };
                    Func<bool> cancel = delegate { return pf.CancelRequested; };
                    if (permanent) outcome = DeleteEngine.DeleteDirectoriesPermanent(paths, cancel, onItem, onStatus);
                    else outcome = DeleteEngine.RecycleDirectories(paths, cancel, onItem, onStatus);
                }
                catch (Exception ex) { workerError = ex; }
                pf.CloseFromWorker();
            });
            worker.IsBackground = true;
            pf.Shown += delegate { worker.Start(); };
            pf.ShowDialog(this);

            if (workerError != null)
                MessageBox.Show(this, "Ошибка операции:\n" + workerError.Message, "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (outcome == null) outcome = new DeleteOutcome();
            ApplyNodeDeletionResults(targets, mode, outcome);
        }

        private void ApplyNodeRemaining(DirNode node, bool exists, long remSize, long remFiles, long remDirs, DateTime remLw)
        {
            DirNode parent = node.Parent;
            if (!exists)
            {
                long ds = node.Size, df = node.FileCount, dd = node.DirCount + 1;
                node.Checked = false;
                if (parent != null)
                {
                    parent.Children.Remove(node);
                    for (DirNode a = parent; a != null; a = a.Parent)
                    {
                        a.Size = Math.Max(0, a.Size - ds);
                        a.FileCount = Math.Max(0, a.FileCount - df);
                        a.DirCount = Math.Max(0, a.DirCount - dd);
                    }
                }
                else
                {
                    node.Children.Clear();
                    node.Size = 0; node.FileCount = 0; node.DirCount = 0;
                }
                node.Size = 0; node.FileCount = 0; node.DirCount = 0;
            }
            else
            {
                long ds = node.Size - remSize;
                long df = node.FileCount - remFiles;
                node.Size = remSize;
                node.FileCount = remFiles;
                node.DirCount = remDirs;
                node.LastWrite = remLw;
                for (DirNode a = parent; a != null; a = a.Parent)
                {
                    a.Size = Math.Max(0, a.Size - ds);
                    a.FileCount = Math.Max(0, a.FileCount - df);
                    if (remLw > a.LastWrite) a.LastWrite = remLw;
                }
            }
        }

        private void FinalizeModelAfterChanges()
        {
            if (_result == null || _result.Root == null) return;
            _result.AllDirs = ScanEngine.RebuildAllDirs(_result.Root);
            _result.TotalSize = _result.Root.Size;
            _result.TotalFiles = _result.Root.FileCount;
            _result.TotalDirs = _result.Root.DirCount;
            _result.TopFiles.RemoveAll(delegate(FileEntry f) { return !File.Exists(f.Path); });
        }

        private void RefreshAllViews()
        {
            BuildOverview();
            if (_result != null)
            {
                EnsureBrowseNodeValid();
                PopulateBrowseList();
                PopulateTopDirs();
                PopulateFilesList();
            }
            UpdateSelectionLabels();
            if (_candidates.Count > 0) PopulateCleanupList();
        }

        private void ApplyNodeDeletionResults(List<DirNode> targets, DeleteMode mode, DeleteOutcome outcome)
        {
            long bytesMoved = 0;
            int removedCount = 0;
            List<string> lines = new List<string>();
            for (int i = 0; i < targets.Count; i++)
            {
                DirNode n = targets[i];
                long before = n.Size;
                long remSize, remFiles, remDirs; DateTime remLw;
                bool exists = ScanEngine.MeasureFolder(n.FullPath, out remSize, out remFiles, out remDirs, out remLw);
                if (!exists) removedCount++;
                long delta = Math.Max(0, before - remSize);
                bytesMoved += delta;
                ApplyNodeRemaining(n, exists, remSize, remFiles, remDirs, remLw);
                string status = !exists ? "удалено полностью" : ("осталось " + Fmt.Bytes(remSize) + ", файлов: " + Fmt.Num(remFiles));
                lines.Add(Fmt.Bytes(delta).PadLeft(10) + "   " + n.FullPath + "\r\n              → " + status);
            }
            FinalizeModelAfterChanges();
            RefreshAllViews();

            bool hasProblems = outcome.Errors > 0 || outcome.Cancelled;
            string summary;
            if (mode == DeleteMode.Permanent)
                summary = "Удаление завершено: " + (outcome.Cancelled ? "операция прервана пользователем · " : "") + "освобождено " + Fmt.Bytes(bytesMoved) + " · папок удалено полностью: " + Fmt.Num(removedCount) + " из " + Fmt.Num(targets.Count) + (outcome.Errors > 0 ? " · ошибок: " + Fmt.Num(outcome.Errors) : " · ошибок нет");
            else
                summary = "Перемещение в корзину завершено: " + (outcome.Cancelled ? "операция прервана пользователем · " : "") + "перемещено " + Fmt.Bytes(bytesMoved) + " · папок: " + Fmt.Num(removedCount) + " из " + Fmt.Num(targets.Count) + (outcome.Errors > 0 ? " · ошибок: " + Fmt.Num(outcome.Errors) : " · ошибок нет") + "\r\nМесто освободится после очистки корзины.";
            lines.Add("");
            if (outcome.Cancelled) lines.Add("Операция прервана пользователем: часть папок не обработана.");
            if (outcome.Errors > 0)
            {
                lines.Add("ОШИБКИ (" + Fmt.Num(outcome.Errors) + "):");
                int lim = Math.Min(outcome.ErrorList.Count, 100);
                for (int i = 0; i < lim; i++) lines.Add("  " + outcome.ErrorList[i].Path + "\r\n      " + outcome.ErrorList[i].Message);
                if (outcome.Errors > lim) lines.Add("  ... ещё " + Fmt.Num(outcome.Errors - lim) + " ошибок");
            }
            else if (!outcome.Cancelled)
            {
                lines.Add(mode == DeleteMode.Permanent ? "Ошибок нет — все выбранные папки удалены." : "Ошибок нет — все выбранные папки перемещены в корзину.");
            }

            using (TextReportDialog dlg = new TextReportDialog("Результат удаления", summary, string.Join("\r\n", lines.ToArray()), hasProblems))
                dlg.ShowDialog(this);
        }

        // =====================================================================
        // Вкладка «Очистка»
        // =====================================================================

        private void RequestCleanupRefresh()
        {
            if (_closing || IsDisposed) return;
            if (_cleanupBusy) { _cleanupPending = true; return; }
            StartCleanupRefresh();
        }

        private void StartCleanupRefresh()
        {
            if (_closing || IsDisposed) return;
            _cleanupBusy = true;
            _cleanupPending = false;
            UpdateCleanupInfoText();
            UpdateCleanupSelection();
            Thread t = new Thread(delegate()
            {
                List<CleanupCandidate> list = null;
                Exception err = null;
                try
                {
                    list = CleanupEngine.BuildCandidates();
                    for (int i = 0; i < list.Count; i++) CleanupEngine.Measure(list[i]);
                }
                catch (Exception ex) { err = ex; }
                RunOnUi(delegate { OnCleanupMeasured(list, err); });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OnCleanupMeasured(List<CleanupCandidate> list, Exception err)
        {
            _cleanupBusy = false;
            _cleanupUpdatedAt = DateTime.Now;
            if (err != null)
            {
                lblCleanupInfo.Text = "Не удалось оценить кандидатов на очистку: " + Fmt.CleanMessage(err);
            }
            else if (list != null && !_closing)
            {
                Dictionary<string, bool> checkedMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < _candidates.Count; i++) if (_candidates[i].Checked) checkedMap[_candidates[i].Path] = true;
                for (int i = 0; i < list.Count; i++)
                {
                    bool was;
                    if (checkedMap.TryGetValue(list[i].Path, out was)) list[i].Checked = was;
                }
                _candidates = list;
                PopulateCleanupList();
                if (_result != null) BuildOverview();
            }
            UpdateCleanupSelection();
            if (_cleanupPending && !_closing)
            {
                _cleanupPending = false;
                RequestCleanupRefresh();
            }
        }

        private void UpdateCleanupInfoText()
        {
            if (lblCleanupInfo == null) return;
            long safeBytes, cautionBytes; int safeCount, cautionCount;
            GetCleanupSums(out safeBytes, out safeCount, out cautionBytes, out cautionCount);
            string baseText = "Безопасно: " + Fmt.Bytes(safeBytes) + " (" + Fmt.Num(safeCount) + " папок)   ·   Осторожно: " + Fmt.Bytes(cautionBytes) + " (" + Fmt.Num(cautionCount) + " папок)";
            if (_cleanupUpdatedAt.Year > 2000) baseText += "   ·   обновлено: " + _cleanupUpdatedAt.ToString("HH:mm:ss");
            if (_cleanupBusy) baseText += _candidates.Count == 0 ? "   ·   идёт оценка..." : "   ·   обновление...";
            lblCleanupInfo.Text = baseText;
        }

        private void PopulateCleanupList()
        {
            _visibleCandidates.Clear();
            _suppressCheckEvents = true;
            lvCleanup.BeginUpdate();
            try
            {
                lvCleanup.Items.Clear();
                List<CleanupCandidate> nodes = new List<CleanupCandidate>();
                for (int i = 0; i < _candidates.Count; i++)
                {
                    CleanupCandidate c = _candidates[i];
                    if (c.Exists && (c.Size > 0 || c.Files > 0 || !c.Checked)) nodes.Add(c);
                }
                SortCandidates(nodes, _cleanupSortCol, _cleanupSortAsc);
                for (int i = 0; i < nodes.Count; i++)
                {
                    CleanupCandidate c = nodes[i];
                    string catText = c.Category == "Safe" ? "Безопасно" : "Осторожно";
                    if (c.NeedsAdmin) catText += " (админ)";
                    ListViewItem item = new ListViewItem(c.Title);
                    item.SubItems.Add(catText);
                    item.SubItems.Add(Fmt.Bytes(c.Size).PadLeft(9));
                    item.SubItems.Add(Fmt.Num(c.Files).PadLeft(8));
                    item.SubItems.Add(Fmt.Date(c.LastWrite));
                    item.SubItems.Add(c.Path);
                    item.Tag = c;
                    item.ForeColor = c.Category == "Safe" ? Color.FromArgb(25, 40, 60) : Color.FromArgb(150, 85, 0);
                    item.Checked = c.Checked;
                    lvCleanup.Items.Add(item);
                    _visibleCandidates.Add(c);
                }
            }
            finally { _suppressCheckEvents = false; lvCleanup.EndUpdate(); }
            UpdateSortGlyphs(lvCleanup, _cleanupSortCol, _cleanupSortAsc, CleanupHeaders);
            FitColumn(lvCleanup, 5);
            UpdateCleanupInfoText();
            UpdateCleanupSelection();
        }

        private void lvCleanup_ColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (e.Column == _cleanupSortCol) _cleanupSortAsc = !_cleanupSortAsc;
            else
            {
                _cleanupSortCol = e.Column;
                _cleanupSortAsc = !(e.Column == 2 || e.Column == 3);
            }
            PopulateCleanupList();
        }

        private void lvCleanup_ItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (_suppressCheckEvents) return;
            CleanupCandidate c = e.Item.Tag as CleanupCandidate;
            if (c != null) c.Checked = e.Item.Checked;
            UpdateCleanupSelection();
        }

        private void UpdateCleanupSelection()
        {
            if (lblCleanupSelected == null) return;
            int count = 0;
            long bytes = 0;
            for (int i = 0; i < _candidates.Count; i++)
            {
                CleanupCandidate c = _candidates[i];
                if (c.Exists && c.Checked) { count++; bytes += c.Size; }
            }
            lblCleanupSelected.Text = "Выбрано: " + Fmt.Num(count) + (count > 0 ? " · " + Fmt.Bytes(bytes) : "");
            if (btnCleanupRefresh != null) btnCleanupRefresh.Enabled = !_cleanupBusy;
            if (btnCleanupCheckSafe != null) btnCleanupCheckSafe.Enabled = !_cleanupBusy && _candidates.Count > 0;
            if (btnCleanupUncheck != null) btnCleanupUncheck.Enabled = !_cleanupBusy && _candidates.Count > 0;
            if (btnCleanupClear != null) btnCleanupClear.Enabled = !_cleanupBusy && count > 0;
            if (btnCleanupOpen != null) btnCleanupOpen.Enabled = lvCleanup != null && lvCleanup.SelectedItems.Count > 0;
            if (lblCleanupNote != null)
            {
                if (lvCleanup != null && lvCleanup.SelectedItems.Count > 0)
                {
                    CleanupCandidate c = lvCleanup.SelectedItems[0].Tag as CleanupCandidate;
                    if (c != null)
                    {
                        string prefix = (c.Category == "Safe" ? "Безопасно" : "Осторожно") + (c.NeedsAdmin ? " · нужны права администратора" : "");
                        lblCleanupNote.Text = prefix + " · " + c.Title + " — " + c.Note;
                        return;
                    }
                }
                lblCleanupNote.Text = "Отметьте флажками папки кэшей и временных файлов и нажмите «Очистить выбранные». Удаляется содержимое папок, сами папки сохраняются.";
            }
        }

        private void CheckSafeCandidates()
        {
            for (int i = 0; i < _candidates.Count; i++)
            {
                CleanupCandidate c = _candidates[i];
                c.Checked = (c.Category == "Safe" && c.Exists && c.Size > 0);
            }
            SyncCleanupCheckboxes();
            UpdateCleanupSelection();
        }

        private void UncheckAllCandidates()
        {
            for (int i = 0; i < _candidates.Count; i++) _candidates[i].Checked = false;
            SyncCleanupCheckboxes();
            UpdateCleanupSelection();
        }

        private void SyncCleanupCheckboxes()
        {
            _suppressCheckEvents = true;
            try
            {
                for (int i = 0; i < lvCleanup.Items.Count; i++)
                {
                    CleanupCandidate c = lvCleanup.Items[i].Tag as CleanupCandidate;
                    if (c != null) lvCleanup.Items[i].Checked = c.Checked;
                }
            }
            finally { _suppressCheckEvents = false; }
        }

        private void ClearCheckedCandidates()
        {
            List<CleanupCandidate> sel = new List<CleanupCandidate>();
            for (int i = 0; i < _candidates.Count; i++)
            {
                CleanupCandidate c = _candidates[i];
                if (c.Checked && c.Exists && c.Size > 0) sel.Add(c);
            }
            UpdateCleanupSelection();
            if (sel.Count == 0) return;
            ClearCandidates(sel);
        }

        private void ClearCandidates(List<CleanupCandidate> requested)
        {
            if (_cleanupBusy) return;
            List<CleanupCandidate> targets = new List<CleanupCandidate>();
            for (int i = 0; i < requested.Count; i++)
            {
                CleanupCandidate c = requested[i];
                if (c != null && c.Exists && c.Size > 0) targets.Add(c);
            }
            if (targets.Count == 0) { UpdateCleanupSelection(); return; }
            List<DeleteItem> items = new List<DeleteItem>();
            long totalBytes = 0, totalFiles = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                items.Add(new DeleteItem(targets[i].Path, targets[i].Size));
                totalBytes += targets[i].Size;
                totalFiles += targets[i].Files;
            }
            DeleteMode mode;
            using (DeleteDialog dlg = new DeleteDialog(true, items, totalBytes, totalFiles))
            {
                dlg.ShowDialog(this);
                mode = dlg.SelectedMode;
            }
            if (mode == DeleteMode.Cancel) return;

            bool permanent = (mode == DeleteMode.Permanent);
            ProgressForm pf = new ProgressForm(permanent ? "Очистка содержимого папок" : "Очистка содержимого папок (в корзину)", "Очистка: 0 из " + targets.Count, true);
            DeleteOutcome outcome = null;
            Exception workerError = null;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    List<string> roots = new List<string>();
                    for (int i = 0; i < targets.Count; i++) roots.Add(targets[i].Path);
                    Action<int, int> onItem = delegate(int cur, int total)
                    {
                        pf.PostStatus((permanent ? "Очистка папки " : "Очистка в корзину: ") + cur + " из " + total);
                    };
                    Action<string> onStatus = delegate(string p) { pf.PostDetail(p); };
                    Func<bool> cancel = delegate { return pf.CancelRequested; };
                    if (permanent) outcome = DeleteEngine.ClearContentsPermanent(roots, cancel, onItem, onStatus);
                    else outcome = DeleteEngine.ClearContentsRecycle(roots, cancel, onItem, onStatus);
                }
                catch (Exception ex) { workerError = ex; }
                pf.CloseFromWorker();
            });
            worker.IsBackground = true;
            pf.Shown += delegate { worker.Start(); };
            pf.ShowDialog(this);

            if (workerError != null)
                MessageBox.Show(this, "Ошибка операции:\n" + workerError.Message, "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (outcome == null) outcome = new DeleteOutcome();
            ApplyCleanupResults(targets, mode, outcome);
        }

        private void UpdateModelAfterCleanup(string path)
        {
            if (_result == null || _result.Root == null) return;
            DirNode node = ScanEngine.FindByPath(path, _result.Root, _result.AllDirs);
            if (node == null) return;
            long remSize, remFiles, remDirs; DateTime remLw;
            bool exists = ScanEngine.MeasureFolder(node.FullPath, out remSize, out remFiles, out remDirs, out remLw);
            ApplyNodeRemaining(node, exists, remSize, remFiles, remDirs, remLw);
        }

        private void ApplyCleanupResults(List<CleanupCandidate> targets, DeleteMode mode, DeleteOutcome outcome)
        {
            long freed = 0;
            int cleared = 0;
            List<string> lines = new List<string>();
            for (int i = 0; i < targets.Count; i++)
            {
                CleanupCandidate c = targets[i];
                long before = c.Size;
                CleanupEngine.Measure(c);
                long delta = Math.Max(0, before - c.Size);
                freed += delta;
                if (c.Size == 0) { c.Checked = false; cleared++; }
                lines.Add(Fmt.Bytes(delta).PadLeft(10) + "   " + c.Title + "\r\n              " + c.Path + "\r\n              осталось: " + Fmt.Bytes(c.Size) + ", файлов: " + Fmt.Num(c.Files));
                UpdateModelAfterCleanup(c.Path);
            }
            if (_result != null)
            {
                FinalizeModelAfterChanges();
                RefreshAllViews();
            }
            else
            {
                PopulateCleanupList();
            }

            bool hasProblems = outcome.Errors > 0 || outcome.Cancelled;
            string summary;
            if (mode == DeleteMode.Permanent)
                summary = "Очистка завершена: " + (outcome.Cancelled ? "операция прервана пользователем · " : "") + "освобождено " + Fmt.Bytes(freed) + " · папок очищено полностью: " + Fmt.Num(cleared) + " из " + Fmt.Num(targets.Count) + (outcome.Errors > 0 ? " · ошибок: " + Fmt.Num(outcome.Errors) : " · ошибок нет");
            else
                summary = "Очистка в корзину завершена: " + (outcome.Cancelled ? "операция прервана пользователем · " : "") + "перемещено в корзину " + Fmt.Bytes(freed) + " · папок очищено полностью: " + Fmt.Num(cleared) + " из " + Fmt.Num(targets.Count) + (outcome.Errors > 0 ? " · ошибок: " + Fmt.Num(outcome.Errors) : " · ошибок нет") + "\r\nМесто освободится после очистки корзины.";
            lines.Add("");
            if (outcome.Cancelled) lines.Add("Операция прервана пользователем: часть папок не обработана.");
            if (outcome.Errors > 0)
            {
                lines.Add("ОШИБКИ (" + Fmt.Num(outcome.Errors) + "):");
                int lim = Math.Min(outcome.ErrorList.Count, 100);
                for (int i = 0; i < lim; i++) lines.Add("  " + outcome.ErrorList[i].Path + "\r\n      " + outcome.ErrorList[i].Message);
                if (outcome.Errors > lim) lines.Add("  ... ещё " + Fmt.Num(outcome.Errors - lim) + " ошибок (занятые файлы пропущены)");
            }
            else if (!outcome.Cancelled)
            {
                lines.Add("Ошибок нет.");
            }
            lines.Add("");
            lines.Add("Оценка кандидатов обновлена; при необходимости нажмите «Обновить оценку».");

            using (TextReportDialog dlg = new TextReportDialog("Результат очистки", summary, string.Join("\r\n", lines.ToArray()), hasProblems))
                dlg.ShowDialog(this);
        }
    }
}
