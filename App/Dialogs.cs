// DiskAnalyzer GUI — диалоги и вспомогательные элементы управления.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace DiskAnalyzerGui
{
    // Плоская кнопка с собственными цветами (обычное/наведение/отключено).
    public class FlatButton : Button
    {
        private Color normalBack = Color.FromArgb(228, 234, 243);
        private Color normalFore = Color.FromArgb(25, 45, 75);
        private Color hoverBack = Color.FromArgb(210, 222, 238);
        private Color pressedBack = Color.FromArgb(196, 212, 232);
        private Color disabledBack = Color.FromArgb(230, 233, 238);
        private Color disabledFore = Color.FromArgb(160, 165, 175);

        public FlatButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            BackColor = normalBack;
            ForeColor = normalFore;
            FlatAppearance.MouseOverBackColor = hoverBack;
            FlatAppearance.MouseDownBackColor = pressedBack;
            EnabledChanged += delegate { ApplyState(); };
            ApplyState();
        }

        public void SetColors(Color back, Color fore, Color hover)
        {
            normalBack = back;
            normalFore = fore;
            hoverBack = hover;
            pressedBack = ControlPaint.Dark(back, 0.06f);
            ApplyState();
        }

        private void ApplyState()
        {
            if (Enabled)
            {
                BackColor = normalBack;
                ForeColor = normalFore;
                FlatAppearance.MouseOverBackColor = hoverBack;
                FlatAppearance.MouseDownBackColor = pressedBack;
                Cursor = Cursors.Hand;
            }
            else
            {
                BackColor = disabledBack;
                ForeColor = disabledFore;
                FlatAppearance.MouseOverBackColor = disabledBack;
                FlatAppearance.MouseDownBackColor = disabledBack;
                Cursor = Cursors.Default;
            }
        }
    }

    public class BufferedListView : ListView
    {
        public BufferedListView()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }
    }

    public enum DeleteTargetKind
    {
        Folders,
        CleanupContents,
        Files
    }

    public class DeleteDialog : Form
    {
        private DeleteMode chosen = DeleteMode.Cancel;
        private Button btnRecycle;
        private Button btnPermanent;
        private Button btnCancel;

        public DeleteDialog(bool cleanupMode, IList<DeleteItem> items, long totalBytes, long totalFiles)
            : this(cleanupMode ? DeleteTargetKind.CleanupContents : DeleteTargetKind.Folders, items, totalBytes, totalFiles)
        {
        }

        public DeleteDialog(DeleteTargetKind kind, IList<DeleteItem> items, long totalBytes, long totalFiles)
        {
            bool cleanupMode = (kind == DeleteTargetKind.CleanupContents);
            bool filesMode = (kind == DeleteTargetKind.Files);
            Text = filesMode ? "Удаление файлов" : (cleanupMode ? "Очистка содержимого папок" : "Удаление папок");
            Font = new Font("Segoe UI", 9.5F);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(660, 440);
            BackColor = Color.White;

            Label title = new Label();
            title.AutoSize = false;
            title.Bounds = new Rectangle(20, 14, 620, 28);
            title.Font = new Font("Segoe UI", 12.5F, FontStyle.Bold);
            title.ForeColor = cleanupMode ? Color.FromArgb(0, 102, 153) : Color.FromArgb(170, 30, 20);
            if (cleanupMode) title.Text = "Очистить содержимое выбранных папок?";
            else if (filesMode) title.Text = items.Count == 1 ? "Удалить выбранный файл?" : "Удалить выбранные файлы?";
            else title.Text = items.Count == 1 ? "Удалить выбранную папку?" : "Удалить выбранные папки?";
            Controls.Add(title);

            Label summary = new Label();
            summary.AutoSize = false;
            summary.Bounds = new Rectangle(20, 46, 620, 24);
            summary.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            string s = (filesMode ? "Файлов: " : "Папок: ") + Fmt.Num(items.Count) + "   ·   суммарный размер: " + Fmt.Bytes(totalBytes);
            if (cleanupMode) s += "   ·   файлов: " + Fmt.Num(totalFiles);
            summary.Text = s;
            Controls.Add(summary);

            TextBox details = new TextBox();
            details.Multiline = true;
            details.ReadOnly = true;
            details.ScrollBars = ScrollBars.Vertical;
            details.WordWrap = false;
            details.BackColor = Color.FromArgb(247, 249, 252);
            details.BorderStyle = BorderStyle.FixedSingle;
            details.Font = new Font("Consolas", 9.5F);
            details.Bounds = new Rectangle(20, 80, 620, 200);
            details.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            List<string> lines = new List<string>();
            int max = Math.Min(items.Count, 200);
            for (int i = 0; i < max; i++)
            {
                string sizeText = Fmt.Bytes(items[i].Size);
                lines.Add(sizeText.PadLeft(10) + "   " + items[i].Path);
            }
            if (items.Count > max) lines.Add("... ещё " + Fmt.Num(items.Count - max) + " (см. список на вкладке)");
            details.Text = string.Join("\r\n", lines.ToArray());
            details.Select(0, 0);
            Controls.Add(details);

            Label info = new Label();
            info.AutoSize = false;
            info.Bounds = new Rectangle(20, 290, 620, 84);
            info.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            info.ForeColor = Color.FromArgb(70, 70, 70);
            string infoText;
            if (cleanupMode) infoText = "Будет удалено содержимое выбранных папок; сами папки останутся на месте.\r\n";
            else if (filesMode) infoText = "Файлы будут удалены (каждый файл целиком).\r\n";
            else infoText = "Папки будут удалены вместе со всем содержимым.\r\n";
            infoText += "«В корзину» — можно восстановить; место освободится после очистки корзины. «Удалить безвозвратно» — сразу освобождает место.\r\n";
            infoText += "Занятые файлы и файлы без прав доступа могут быть пропущены — после операции будет показан отчёт.";
            info.Text = infoText;
            Controls.Add(info);

            btnRecycle = new Button();
            btnRecycle.Text = "В корзину";
            btnRecycle.Bounds = new Rectangle(170, 390, 140, 34);
            btnRecycle.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            btnRecycle.FlatStyle = FlatStyle.Flat;
            btnRecycle.FlatAppearance.BorderSize = 0;
            btnRecycle.BackColor = Color.FromArgb(0, 120, 215);
            btnRecycle.ForeColor = Color.White;
            btnRecycle.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnRecycle.Cursor = Cursors.Hand;
            btnRecycle.Click += delegate
            {
                chosen = DeleteMode.RecycleBin;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnRecycle);

            btnPermanent = new Button();
            btnPermanent.Text = "Удалить безвозвратно";
            btnPermanent.Bounds = new Rectangle(325, 390, 185, 34);
            btnPermanent.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            btnPermanent.FlatStyle = FlatStyle.Flat;
            btnPermanent.FlatAppearance.BorderSize = 0;
            btnPermanent.BackColor = Color.FromArgb(190, 45, 32);
            btnPermanent.ForeColor = Color.White;
            btnPermanent.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnPermanent.Cursor = Cursors.Hand;
            btnPermanent.Click += delegate
            {
                chosen = DeleteMode.Permanent;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnPermanent);

            btnCancel = new Button();
            btnCancel.Text = "Отмена";
            btnCancel.Bounds = new Rectangle(525, 390, 115, 34);
            btnCancel.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            btnCancel.DialogResult = DialogResult.Cancel;
            btnCancel.Click += delegate
            {
                chosen = DeleteMode.Cancel;
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(btnCancel);

            AcceptButton = btnRecycle;
            CancelButton = btnCancel;
        }

        public DeleteMode SelectedMode
        {
            get { return DialogResult == DialogResult.OK ? chosen : DeleteMode.Cancel; }
        }
    }

    // Модальное окно с индикатором хода длительной операции.
    // Работает в паре с фоновым потоком: поток выполняет работу и в конце
    // вызывает CloseFromWorker(). Отмена запрашивается через CancelRequested.
    public class ProgressForm : Form
    {
        private Label lblStatus;
        private Label lblDetail;
        private Button btnCancel;
        private volatile bool cancelRequested;
        private Stopwatch throttle = Stopwatch.StartNew();

        public bool CancelRequested { get { return cancelRequested; } }

        public ProgressForm(string title, string initialStatus, bool canCancel)
        {
            Text = title;
            Font = new Font("Segoe UI", 9.5F);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ControlBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(620, 165);
            BackColor = Color.White;

            lblStatus = new Label();
            lblStatus.AutoSize = false;
            lblStatus.Bounds = new Rectangle(20, 16, 580, 26);
            lblStatus.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            lblStatus.Text = initialStatus;
            lblStatus.AutoEllipsis = true;
            Controls.Add(lblStatus);

            lblDetail = new Label();
            lblDetail.AutoSize = false;
            lblDetail.Bounds = new Rectangle(20, 46, 580, 22);
            lblDetail.ForeColor = Color.FromArgb(100, 100, 100);
            lblDetail.AutoEllipsis = true;
            lblDetail.Text = "";
            Controls.Add(lblDetail);

            ProgressBar bar = new ProgressBar();
            bar.Style = ProgressBarStyle.Marquee;
            bar.MarqueeAnimationSpeed = 25;
            bar.Bounds = new Rectangle(20, 78, 580, 18);
            Controls.Add(bar);

            btnCancel = new Button();
            btnCancel.Text = "Отмена";
            btnCancel.Bounds = new Rectangle(495, 118, 105, 30);
            btnCancel.Visible = canCancel;
            btnCancel.Enabled = canCancel;
            btnCancel.Click += delegate
            {
                cancelRequested = true;
                btnCancel.Enabled = false;
                btnCancel.Text = "Отмена...";
            };
            Controls.Add(btnCancel);
        }

        private void PostToUi(Action action)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
            }
            catch { }
        }

        public void PostStatus(string text)
        {
            if (InvokeRequired)
            {
                PostToUi(delegate { if (!IsDisposed) lblStatus.Text = text; });
            }
            else if (!IsDisposed)
            {
                lblStatus.Text = text;
            }
        }

        public void PostDetail(string text)
        {
            if (throttle.ElapsedMilliseconds < 80) return;
            throttle.Restart();
            string t = text ?? "";
            if (t.Length > 100) t = "..." + t.Substring(t.Length - 97);
            PostToUi(delegate { if (!IsDisposed) lblDetail.Text = t; });
        }

        public void CloseFromWorker()
        {
            PostToUi(delegate { Close(); });
        }
    }

    public class TextReportDialog : Form
    {
        public TextReportDialog(string title, string summary, string details, bool errorStyle)
        {
            Text = title;
            Font = new Font("Segoe UI", 9.5F);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 480);
            MinimumSize = new Size(520, 320);
            BackColor = Color.White;

            Label lblSummary = new Label();
            lblSummary.AutoSize = false;
            lblSummary.Bounds = new Rectangle(16, 12, 728, 58);
            lblSummary.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            lblSummary.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            lblSummary.ForeColor = errorStyle ? Color.FromArgb(170, 60, 20) : Color.FromArgb(20, 90, 50);
            lblSummary.Text = summary;
            lblSummary.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblSummary);

            TextBox txt = new TextBox();
            txt.Multiline = true;
            txt.ReadOnly = true;
            txt.ScrollBars = ScrollBars.Both;
            txt.WordWrap = false;
            txt.BackColor = Color.FromArgb(248, 249, 251);
            txt.BorderStyle = BorderStyle.FixedSingle;
            txt.Font = new Font("Consolas", 9.5F);
            txt.Bounds = new Rectangle(16, 76, 728, 350);
            txt.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            txt.Text = details ?? "";
            txt.Select(0, 0);
            Controls.Add(txt);

            Button btnOk = new Button();
            btnOk.Text = "Закрыть";
            btnOk.Bounds = new Rectangle(654, 438, 90, 30);
            btnOk.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnOk.DialogResult = DialogResult.OK;
            btnOk.Click += delegate { Close(); };
            Controls.Add(btnOk);
            AcceptButton = btnOk;
            CancelButton = btnOk;
        }
    }

    // Диалог выбора списка папок для поиска дубликатов.
    public class FolderListDialog : Form
    {
        public List<string> ResultFolders = new List<string>();
        private ListBox lst;
        private Button btnAdd;
        private Button btnRemove;
        private Button btnOk;
        private Button btnCancel;

        public FolderListDialog(IList<string> initial)
        {
            Text = "Папки для поиска дубликатов";
            Font = new Font("Segoe UI", 9.5F);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(640, 380);
            BackColor = Color.White;

            Label info = new Label();
            info.AutoSize = false;
            info.Bounds = new Rectangle(16, 12, 608, 42);
            info.ForeColor = Color.FromArgb(80, 90, 105);
            info.Text = "Поиск дубликатов выполняется рекурсивно во всех вложенных папках. Если добавить и родительскую, и вложенную папку, вложенная будет объединена с родительской.";
            Controls.Add(info);

            lst = new ListBox();
            lst.Bounds = new Rectangle(16, 58, 608, 236);
            lst.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lst.Font = new Font("Segoe UI", 9.5F);
            lst.IntegralHeight = false;
            lst.HorizontalScrollbar = true;
            for (int i = 0; i < initial.Count; i++) if (!string.IsNullOrEmpty(initial[i])) lst.Items.Add(initial[i]);
            Controls.Add(lst);

            btnAdd = new Button();
            btnAdd.Text = "Добавить папку...";
            btnAdd.Bounds = new Rectangle(16, 330, 150, 32);
            btnAdd.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            btnAdd.Click += delegate
            {
                using (FolderBrowserDialog dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "Выберите папку для поиска дубликатов (например, Загрузки или Telegram Desktop)";
                    dlg.ShowNewFolderButton = false;
                    if (lst.SelectedIndex >= 0 && lst.SelectedIndex < lst.Items.Count)
                    {
                        string cur = lst.Items[lst.SelectedIndex].ToString();
                        if (Directory.Exists(cur)) dlg.SelectedPath = cur;
                    }
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    string path;
                    try { path = ScanEngine.NormalizePath(dlg.SelectedPath); }
                    catch { path = dlg.SelectedPath; }
                    if (string.IsNullOrEmpty(path)) return;
                    for (int i = 0; i < lst.Items.Count; i++)
                    {
                        if (string.Equals(lst.Items[i].ToString().TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        {
                            lst.SelectedIndex = i;
                            return;
                        }
                    }
                    lst.Items.Add(path);
                    lst.SelectedIndex = lst.Items.Count - 1;
                }
            };
            Controls.Add(btnAdd);

            btnRemove = new Button();
            btnRemove.Text = "Убрать";
            btnRemove.Bounds = new Rectangle(176, 330, 100, 32);
            btnRemove.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            btnRemove.Click += delegate
            {
                int idx = lst.SelectedIndex;
                if (idx >= 0 && idx < lst.Items.Count) lst.Items.RemoveAt(idx);
                if (lst.Items.Count > 0) lst.SelectedIndex = Math.Min(idx, lst.Items.Count - 1);
            };
            Controls.Add(btnRemove);

            btnOk = new Button();
            btnOk.Text = "OK";
            btnOk.Bounds = new Rectangle(432, 330, 90, 32);
            btnOk.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            btnOk.DialogResult = DialogResult.OK;
            btnOk.Click += delegate
            {
                ResultFolders = new List<string>();
                for (int i = 0; i < lst.Items.Count; i++)
                {
                    string s = lst.Items[i].ToString();
                    if (!string.IsNullOrEmpty(s)) ResultFolders.Add(s);
                }
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnOk);

            btnCancel = new Button();
            btnCancel.Text = "Отмена";
            btnCancel.Bounds = new Rectangle(530, 330, 94, 32);
            btnCancel.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            btnCancel.DialogResult = DialogResult.Cancel;
            btnCancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(btnCancel);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }
    }
}
