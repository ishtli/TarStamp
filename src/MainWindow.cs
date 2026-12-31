using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TarStamp
{
    internal sealed class MainWindow : Form
    {
        private static readonly Color Navy = Color.FromArgb(21, 47, 65);
        private static readonly Color Teal = Color.FromArgb(0, 114, 103);
        private static readonly Color Muted = Color.FromArgb(82, 103, 119);
        private static readonly Color Track = Color.FromArgb(228, 236, 239);
        private static readonly Color Paper = Color.FromArgb(246, 249, 250);
        private static readonly Color Red = Color.FromArgb(174, 56, 45);
        private static readonly Color Mint = Color.FromArgb(216, 245, 237);
        private readonly float scale;
        private readonly Font title, normal, bold, small, medium;
        private readonly KeyButton packMode, checkMode, browse, action, locate;
        private readonly CheckBox autoCheck;
        private bool inspecting, running, highlight, closeWhenDone, failed;
        private string selected = "", output = "", status = "", detail = "";
        private int percent;
        private CancellationTokenSource cancel;

        private sealed class KeyButton : Button
        {
            internal Color Face, Ink;
            private bool hover, pressed;
            internal KeyButton()
            {
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            }
            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color fill = !Enabled ? Track : pressed ? ControlPaint.Dark(Face, 0.08f) :
                    hover ? (Face == Teal ? Color.FromArgb(0, 92, 83) : Color.FromArgb(206, 228, 229)) : Face;
                using (GraphicsPath p = Artwork.Round(new RectangleF(0, 0, Width - 1, Height - 1), Height * 0.22f))
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? Ink : Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -5, -5), Ink, fill);
            }
        }

        private int Px(float value) { return (int)Math.Round(value * scale); }

        private Rectangle Box(int x, int y, int w, int h)
        {
            return new Rectangle(Px(x), Px(y), Px(w), Px(h));
        }

        private Font MakeFont(int size, bool heavy)
        {
            return new Font("Microsoft YaHei UI", size * scale,
                heavy ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private KeyButton AddButton(string label, Rectangle rect, Color face, Color text, Action run)
        {
            KeyButton button = new KeyButton { Text = label, Font = bold, Bounds = rect, Ink = text, Face = face };
            button.Click += delegate { run(); };
            Controls.Add(button);
            return button;
        }

        internal MainWindow(string initial)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            Text = "TarStamp  ·  文件夹打包与校验";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(Px(600), Px(452));
            BackColor = Paper;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            AllowDrop = true;
            title = MakeFont(23, true);
            medium = MakeFont(17, true);
            normal = MakeFont(14, false);
            bold = MakeFont(14, true);
            small = MakeFont(13, false);

            packMode = AddButton("打包文件夹", Box(31, 87, 267, 36), Navy, Color.White, () => Mode(false));
            checkMode = AddButton("校验已有包", Box(302, 87, 267, 36), Track, Muted, () => Mode(true));
            packMode.BackColor = checkMode.BackColor = Track;
            browse = AddButton("选择文件夹", Box(437, 175, 114, 38), Mint, Teal, Browse);
            browse.BackColor = Color.White;
            autoCheck = new CheckBox { Text = "打包后自动校验", Checked = true,
                Font = bold, ForeColor = Navy, Bounds = Box(30, 264, 185, 27), Cursor = Cursors.Hand };
            autoCheck.CheckedChanged += delegate { ClearResult(); };
            Controls.Add(autoCheck);
            locate = AddButton("打开所在位置", Box(27, 385, 147, 42), Track, Navy, Locate);
            action = AddButton("开始打包", Box(415, 384, 157, 44), Teal, Color.White, RunOrCancel);
            AcceptButton = action;
            DragEnter += DragOverFiles;
            DragOver += DragOverFiles;
            DragLeave += delegate { highlight = false; Invalidate(); };
            DragDrop += Dropped;
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (running)
                {
                    e.Cancel = true;
                    closeWhenDone = true;
                    cancel.Cancel();
                }
            };
            Mode(false);
            if (initial != null) Shown += delegate { SelectPath(initial); };
        }

        private void Mode(bool check)
        {
            if (running) return;
            if (inspecting != check) selected = "";
            inspecting = check;
            packMode.Face = check ? Track : Navy;
            checkMode.Face = check ? Navy : Track;
            packMode.Ink = check ? Muted : Color.White;
            checkMode.Ink = check ? Color.White : Muted;
            browse.Text = check ? "选择 TAR 包" : "选择文件夹";
            autoCheck.Visible = !check;
            ClearResult();
        }

        private void ClearResult()
        {
            failed = false;
            percent = 0;
            output = status = detail = "";
            locate.Visible = false;
            action.Text = inspecting ? "开始校验" : "开始打包";
            action.Enabled = selected.Length != 0;
            Invalidate(true);
        }

        private void Browse()
        {
            if (inspecting)
            {
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "选择 TarStamp 创建的 TAR";
                    dlg.Filter = "TAR 归档文件 (*.tar)|*.tar|所有文件 (*.*)|*.*";
                    if (dlg.ShowDialog(this) == DialogResult.OK) SelectPath(dlg.FileName);
                }
            }
            else
            {
                using (FolderBrowserDialog dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "选择要打包的文件夹，归档将生成在同一层目录。";
                    dlg.ShowNewFolderButton = false;
                    if (selected != "") dlg.SelectedPath = selected;
                    if (dlg.ShowDialog(this) == DialogResult.OK) SelectPath(dlg.SelectedPath);
                }
            }
        }

        private void SelectPath(string path)
        {
            bool file = File.Exists(path);
            if (!file && !Directory.Exists(path))
            {
                MessageBox.Show(this, "路径不存在或没有读取权限。", "TarStamp");
                return;
            }
            Mode(file);
            selected = Path.GetFullPath(path);
            ClearResult();
            action.Focus();
        }

        private void DragOverFiles(object sender, DragEventArgs e)
        {
            bool valid = !running && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effect = valid ? DragDropEffects.Copy : DragDropEffects.None;
            if (valid != highlight) { highlight = valid; Invalidate(); }
        }

        private void Dropped(object sender, DragEventArgs e)
        {
            highlight = false;
            Invalidate();
            if (running) return;
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null && paths.Length == 1) SelectPath(paths[0]);
            else MessageBox.Show(this, "每次请拖入一个文件夹或 TAR 文件。", "TarStamp");
        }

        private void Locate()
        {
            try
            {
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(explorer, "/select,\"" + output + "\"");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "TarStamp"); }
        }

        private static string SizeText(long bytes)
        {
            if (bytes < 1048576) return (bytes / 1024.0).ToString("0.0") + " KiB";
            if (bytes < 1073741824) return (bytes / 1048576.0).ToString("0.0") + " MiB";
            return (bytes / 1073741824.0).ToString("0.00") + " GiB";
        }

        private async void RunOrCancel()
        {
            if (running)
            {
                action.Enabled = false;
                action.Text = "正在取消";
                cancel.Cancel();
                return;
            }
            if (selected.Length == 0) return;
            ClearResult();
            running = true;
            browse.Enabled = autoCheck.Enabled = packMode.Enabled = checkMode.Enabled = false;
            action.Text = "取消";
            action.Face = Navy;
            bool check = autoCheck.Checked;
            DateTime start = DateTime.Now;
            cancel = new CancellationTokenSource();
            CancellationTokenSource current = cancel;
            try
            {
                Archive worker = new Archive(current.Token, (phase, name, value) =>
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!running || current != cancel) return;
                        status = phase;
                        detail = name;
                        percent = value;
                        Invalidate();
                    }));
                });
                Archive.Result r = await Task.Run(() => inspecting ?
                    worker.Verify(selected) : worker.Pack(selected, check, start));
                output = r.Path;
                percent = 100;
                status = inspecting ? "校验通过" : r.Verified ? "已打包并校验" : "已打包，未回读";
                status += "    " + (r.Files >= 0 ? r.Files.ToString("N0") + " 个文件  ·  " : "") + SizeText(r.Size);
                detail = Path.GetFileName(output);
                locate.Visible = true;
            }
            catch (OperationCanceledException)
            {
                status = "已取消";
                detail = "";
                percent = 0;
            }
            catch (Exception ex)
            {
                failed = true;
                status = inspecting ? "校验失败" : "打包失败";
                detail = ex.Message.Replace("\n", "  ");
                percent = 0;
                if (!closeWhenDone) MessageBox.Show(this, ex.Message, status, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                running = false;
                current.Dispose();
                browse.Enabled = autoCheck.Enabled = packMode.Enabled = checkMode.Enabled = action.Enabled = true;
                action.Text = inspecting ? "开始校验" : "开始打包";
                action.Face = Teal;
                Invalidate(true);
                if (closeWhenDone) Close();
            }
        }

        private void LabelAt(Graphics g, string text, Font font, Color color, Rectangle r, bool right = false)
        {
            TextRenderer.DrawText(g, text, font, r, color, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                (right ? TextFormatFlags.Right : TextFormatFlags.Left));
        }

        private void Fill(Graphics g, Color color, Rectangle rect, int radius)
        {
            using (SolidBrush b = new SolidBrush(color))
            using (GraphicsPath p = Artwork.Round(rect, Px(radius))) g.FillPath(b, p);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Artwork.Logo(g, Px(27), Px(20), Px(43));
            LabelAt(g, "TarStamp", title, Navy, Box(81, 19, 230, 43));
            LabelAt(g, "本地打包   /   TAR 无压缩", small, Muted, Box(320, 22, 251, 38), true);
            Fill(g, Track, Box(27, 83, 546, 44), 12);
            Rectangle drop = Box(28, 144, 544, 101);
            Fill(g, Color.White, drop, 12);
            using (GraphicsPath path = Artwork.Round(drop, Px(12)))
            using (Pen pen = new Pen(highlight ? Teal : Color.FromArgb(165, 187, 195), highlight ? Px(2) : Px(1)))
            {
                pen.DashStyle = DashStyle.Dash;
                g.DrawPath(pen, path);
            }
            string main = selected.Length == 0 ? (inspecting ? "拖入一个 TarStamp 归档" : "拖入一个文件夹") :
                inspecting ? Path.GetFileName(selected) : new DirectoryInfo(selected).Name;
            string hint = selected.Length == 0 ?
                (inspecting ? "无需原文件夹，无需解压" : "生成在原文件夹旁边，保留目录结构") : selected;
            LabelAt(g, main, medium, Navy, Box(49, 161, 373, 32));
            LabelAt(g, hint, small, Muted, Box(49, 195, 373, 27));
            if (inspecting)
                LabelAt(g, "检查 TarStamp 内嵌的 SHA-256，检测改动或截断。", normal, Muted, Box(30, 257, 540, 40));
            else
                LabelAt(g, autoCheck.Checked ? "回读每个文件并核对 SHA-256" : "只写入校验值，稍后可单独核验",
                    small, Muted, Box(213, 261, 358, 32), true);
            Color accent = failed ? Red : Teal;
            if (status.Length == 0)
            {
                string preview = inspecting ? "校验过程只读" : "文件名预览";
                string name = inspecting ? "仅支持 TarStamp 生成的 TAR 文件" :
                    (selected.Length == 0 ? "文件夹名" : new DirectoryInfo(selected).Name) +
                    "_" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".tar";
                LabelAt(g, preview, small, Muted, Box(30, 308, 530, 24));
                LabelAt(g, name, bold, Navy, Box(30, 334, 540, 28));
            }
            else
            {
                LabelAt(g, status, bold, accent, Box(30, 301, 420, 25));
                if (!failed) LabelAt(g, percent + "%", bold, accent, Box(455, 301, 115, 25), true);
                Fill(g, Track, Box(30, 332, 540, 5), 2);
                if (percent > 0) Fill(g, accent, Box(30, 332, Math.Max(5, 540 * percent / 100), 5), 2);
                LabelAt(g, detail, small, Muted, Box(30, 342, 540, 25));
            }
            if (!locate.Visible && !running)
                LabelAt(g, inspecting ? "保留原包，不写入文件" : "自动避开同名文件", small, Muted, Box(30, 386, 350, 40));
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (!running && Box(28, 144, 544, 101).Contains(e.Location)) Browse();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && title != null)
            {
                title.Dispose();
                normal.Dispose();
                bold.Dispose();
                small.Dispose();
                medium.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
