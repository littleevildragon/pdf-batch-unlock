using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("PDF 批量解密")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]

internal static class Pdf
{
    private const string Library = "pdfium.dll";
    private const uint RemoveSecurity = 4;
    [DllImport(Library)] internal static extern void FPDF_InitLibrary();
    [DllImport(Library)] internal static extern void FPDF_DestroyLibrary();
    [DllImport(Library)] private static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, UIntPtr size, byte[] password);
    [DllImport(Library)] private static extern void FPDF_CloseDocument(IntPtr doc);
    [DllImport(Library)] private static extern uint FPDF_GetLastError();
    [DllImport(Library)] private static extern int FPDF_GetPageCount(IntPtr doc);
    [DllImport(Library)] private static extern int FPDF_GetSignatureCount(IntPtr doc);
    [DllImport(Library)] private static extern int FPDF_GetSecurityHandlerRevision(IntPtr doc);
    [DllImport(Library)] private static extern int FPDF_SaveAsCopy(IntPtr doc, ref Writer writer, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int WriteBlock(IntPtr writer, IntPtr source, uint size);
    [StructLayout(LayoutKind.Sequential)]
    private struct Writer
    {
        public int Version;
        public WriteBlock Write;
    }

    // The mapped view must stay alive until PDFium has closed the document.
    private static T Read<T>(string path, string password, Func<IntPtr, T> action)
    {
        using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Length == 0) throw new InvalidDataException("文件为空");
            using (var map = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read,
                HandleInheritability.None, true))
            using (var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
            {
                var data = view.SafeMemoryMappedViewHandle.DangerousGetHandle();
                byte[] key = Encoding.UTF8.GetBytes(password + "\0");
                IntPtr doc;
                try { doc = FPDF_LoadMemDocument64(data, (UIntPtr)stream.Length, key); }
                finally { Array.Clear(key, 0, key.Length); }
                if (doc == IntPtr.Zero)
                {
                    switch (FPDF_GetLastError())
                    {
                        case 4: throw new InvalidDataException("密码不正确");
                        case 5: throw new InvalidDataException("不支持此加密方式");
                        default: throw new InvalidDataException("文件损坏或格式不受支持");
                    }
                }
                try { return action(doc); }
                finally { FPDF_CloseDocument(doc); }
            }
        }
    }

    private static void WriteCopy(IntPtr doc, Stream output)
    {
        var buffer = new byte[65536];
        Exception failure = null;
        var writer = new Writer { Version = 1 };
        writer.Write = delegate(IntPtr self, IntPtr source, uint size)
        {
            if (failure != null) return 0;
            try
            {
                while (size > 0)
                {
                    int count = (int)Math.Min(size, (uint)buffer.Length);
                    Marshal.Copy(source, buffer, 0, count);
                    output.Write(buffer, 0, count);
                    source = IntPtr.Add(source, count);
                    size -= (uint)count;
                }
                return 1;
            }
            catch (Exception ex)
            {
                failure = ex;
                return 0;
            }
        };
        int saved = FPDF_SaveAsCopy(doc, ref writer, RemoveSecurity);
        GC.KeepAlive(writer.Write);
        if (failure != null) throw new IOException("写入失败，请检查磁盘空间和权限", failure);
        if (saved == 0) throw new IOException("无法生成副本");
    }

    internal static string Export(string input, string folder, string password)
    {
        if (String.IsNullOrEmpty(password)) throw new ArgumentException("请输入已知密码");
        string temp = null;
        try
        {
            int pages = Read(input, password, delegate(IntPtr doc)
            {
                if (FPDF_GetSecurityHandlerRevision(doc) < 0) return 0;
                if (FPDF_GetSignatureCount(doc) > 0)
                    throw new InvalidDataException("无法在保留数字签名的同时解密");
                int count = FPDF_GetPageCount(doc);
                if (count < 1) throw new InvalidDataException("无法读取页面");
                Directory.CreateDirectory(folder);
                string candidate = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".tmp");
                using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    temp = candidate;
                    WriteCopy(doc, stream);
                }
                return count;
            });
            if (pages == 0) return null;
            bool valid = Read(temp, "", doc => FPDF_GetSecurityHandlerRevision(doc) < 0 &&
                FPDF_GetPageCount(doc) == pages);
            if (!valid) throw new InvalidDataException("副本未通过解密或页数检查");

            string name = Path.GetFileNameWithoutExtension(input);
            for (int i = 1; ; i++)
            {
                string suffix = i == 1 ? "" : " (" + i + ")";
                string target = Path.Combine(folder, name + suffix + ".pdf");
                try
                {
                    File.Move(temp, target);
                    temp = null;
                    return target;
                }
                catch (IOException)
                {
                    if (!File.Exists(target) && !Directory.Exists(target)) throw;
                }
            }
        }
        finally
        {
            if (temp != null) File.Delete(temp);
        }
    }
}

internal sealed class MainWindow : Form
{
    private readonly Color teal = Color.FromArgb(0, 109, 100);
    private readonly Color muted = Color.FromArgb(76, 94, 104);
    private readonly ListView files = new ListView();
    private readonly TextBox password = new TextBox();
    private readonly TextBox folder = new TextBox();
    private readonly CheckBox reveal = new CheckBox();
    private readonly Label status;
    private readonly Label empty;
    private readonly ProgressBar progress = new ProgressBar();
    private readonly Button run;
    private readonly Button open;
    private readonly List<Control> inputs = new List<Control>();
    private bool busy;
    private bool customFolder;

    private Label Caption(string text, int x, int y, int w, int h, Color color)
    {
        var label = new Label { Text = text, ForeColor = color, TextAlign = ContentAlignment.MiddleLeft };
        label.SetBounds(x, y, w, h);
        Controls.Add(label);
        return label;
    }

    private Button MakeButton(string text, int x, int y, int width, EventHandler click)
    {
        var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = Color.White,
            ForeColor = teal, Cursor = Cursors.Hand };
        button.FlatAppearance.BorderColor = Color.FromArgb(188, 208, 210);
        button.SetBounds(x, y, width, 36);
        button.Click += click;
        inputs.Add(button);
        Controls.Add(button);
        return button;
    }

    internal MainWindow()
    {
        Text = "PDF 批量解密";
        Font = new Font("Microsoft YaHei UI", 10F);
        ForeColor = Color.FromArgb(23, 49, 58);
        BackColor = Color.FromArgb(245, 249, 249);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 548);
        var heading = Caption("PDF 批量解密", 24, 16, 320, 42, ForeColor);
        heading.Font = new Font(Font.FontFamily, 18F, FontStyle.Bold);
        Caption("拖入 PDF 或文件夹，使用同一密码批量生成副本。原文件保留。", 26, 58, 670, 26, muted);
        MakeButton("添加 PDF", 26, 99, 110, ChooseFiles);
        MakeButton("添加文件夹", 146, 99, 116, delegate { ChooseFolder(true); });
        MakeButton("移除选中", 524, 99, 106, delegate { RemoveItems(false); });
        MakeButton("清空列表", 640, 99, 94, delegate { RemoveItems(true); });

        files.SetBounds(26, 146, 708, 180);
        files.View = View.Details;
        files.FullRowSelect = true;
        files.ShowItemToolTips = true;
        files.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        files.BorderStyle = BorderStyle.FixedSingle;
        files.Columns.Add("文件名", 396);
        files.Columns.Add("处理结果", 284);
        files.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Delete && !busy) RemoveItems(false);
        };
        Controls.Add(files);
        empty = Caption("将文件拖到这里", 42, 205, 670, 62, muted);
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.BackColor = Color.White;
        empty.BringToFront();
        foreach (Control control in new Control[] { this, files, empty })
        {
            control.AllowDrop = true;
            control.DragEnter += delegate(object sender, DragEventArgs e)
            {
                if (!busy && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            control.DragDrop += delegate(object sender, DragEventArgs e)
            {
                if (!busy) AddPaths((string[])e.Data.GetData(DataFormats.FileDrop));
            };
        }

        Caption("打开密码", 26, 341, 94, 34, ForeColor);
        password.SetBounds(124, 345, 490, 30);
        password.UseSystemPasswordChar = true;
        reveal.SetBounds(630, 342, 104, 32);
        reveal.Text = "显示密码";
        reveal.CheckedChanged += delegate { password.UseSystemPasswordChar = !reveal.Checked; };
        Caption("输出位置", 26, 389, 94, 34, ForeColor);
        folder.SetBounds(124, 393, 490, 30);
        folder.ReadOnly = true;
        folder.BackColor = Color.White;
        MakeButton("更改位置", 630, 387, 104, delegate { ChooseFolder(false); });
        progress.SetBounds(26, 441, 708, 7);
        Controls.AddRange(new Control[] { password, reveal, folder, progress });
        inputs.AddRange(new Control[] { password, reveal });
        status = Caption("等待添加文件", 26, 464, 404, 58, muted);
        open = MakeButton("打开文件夹", 438, 475, 126, OpenFolder);
        open.Enabled = false;
        run = MakeButton("开始解密", 577, 475, 157, RunBatch);
        run.BackColor = teal;
        run.ForeColor = Color.White;
        run.FlatAppearance.BorderSize = 0;
        AcceptButton = run;
        FormClosing += delegate(object sender, FormClosingEventArgs e)
        {
            if (busy && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                status.Text = "正在保存，请在处理结束后关闭。";
            }
        };
    }

    private void ChooseFiles(object sender, EventArgs e)
    {
        using (var dialog = new OpenFileDialog { Filter = "PDF 文件|*.pdf", Multiselect = true })
            if (dialog.ShowDialog(this) == DialogResult.OK) AddPaths(dialog.FileNames);
    }

    private void ChooseFolder(bool input)
    {
        using (var dialog = new FolderBrowserDialog { Description = input ?
            "添加所选文件夹中的 PDF，不含子文件夹" : "选择免密码副本保存位置", ShowNewFolderButton = !input })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (input) AddPaths(new[] { dialog.SelectedPath });
            else
            {
                customFolder = true;
                folder.Text = dialog.SelectedPath;
                open.Enabled = true;
            }
        }
    }

    private void OpenFolder(object sender, EventArgs e)
    {
        try
        {
            if (!Directory.Exists(folder.Text)) throw new IOException("文件夹不存在。");
            Process.Start(new ProcessStartInfo(folder.Text) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法打开文件夹"); }
    }

    internal void AddPaths(string[] paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ListViewItem row in files.Items) seen.Add((string)row.Tag);
        int before = seen.Count;
        foreach (string path in paths)
        {
            try
            {
                var entries = Directory.Exists(path) ? Directory.GetFiles(path, "*.pdf") : new[] { path };
                foreach (string entry in entries)
                {
                    string full = Path.GetFullPath(entry);
                    if (!String.Equals(Path.GetExtension(full), ".pdf", StringComparison.OrdinalIgnoreCase)
                        || !File.Exists(full) || !seen.Add(full)) continue;
                    var row = new ListViewItem(Path.GetFileName(full)) { Tag = full, ToolTipText = full };
                    row.SubItems.Add("待处理");
                    files.Items.Add(row);
                }
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法添加文件"); }
        }
        RefreshList();
        if (before == seen.Count) status.Text = "未发现可添加的新 PDF";
        else password.Focus();
    }

    private void RemoveItems(bool all)
    {
        for (int i = files.Items.Count - 1; i >= 0; i--)
            if (all || files.Items[i].Selected) files.Items.RemoveAt(i);
        if (all) { customFolder = false; password.Clear(); reveal.Checked = false; }
        RefreshList();
    }

    private void RefreshList()
    {
        progress.Value = 0;
        empty.Visible = files.Items.Count == 0;
        if (!customFolder)
            folder.Text = files.Items.Count == 0 ? "" :
                Path.Combine(Path.GetDirectoryName((string)files.Items[0].Tag), "免密码副本");
        open.Enabled = Directory.Exists(folder.Text);
        status.Text = files.Items.Count == 0 ? "等待添加文件" : "已添加 " + files.Items.Count + " 个文件";
    }

    private async void RunBatch(object sender, EventArgs e)
    {
        if (busy) return;
        if (files.Items.Count == 0) { ChooseFiles(sender, e); return; }
        if (password.TextLength == 0) { status.Text = "请输入文件的打开密码"; password.Focus(); return; }
        string key = password.Text;
        string destination = folder.Text;
        password.Clear();
        reveal.Checked = false;
        busy = true;
        foreach (var control in inputs) control.Enabled = false;
        progress.Value = 0;
        progress.Maximum = files.Items.Count;
        int success = 0, skipped = 0, failed = 0;
        try
        {
            foreach (ListViewItem row in files.Items)
            {
                string path = (string)row.Tag;
                row.EnsureVisible();
                row.ForeColor = muted;
                row.SubItems[1].Text = "正在验证并解密…";
                status.Text = String.Format("正在处理 {0} / {1}", row.Index + 1, files.Items.Count);
                try
                {
                    string result = await Task.Run(() => Pdf.Export(path, destination, key));
                    if (result == null)
                    {
                        skipped++;
                        row.SubItems[1].Text = "已跳过 · 未加密";
                        row.ToolTipText = path;
                    }
                    else
                    {
                        success++;
                        row.ForeColor = teal;
                        row.SubItems[1].Text = "已保存 · " + Path.GetFileName(result);
                        row.ToolTipText = result;
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    row.ForeColor = Color.FromArgb(164, 60, 37);
                    row.SubItems[1].Text = ex.Message;
                    row.ToolTipText = path + Environment.NewLine + ex.Message;
                }
                progress.Value++;
            }
            status.Text = String.Format("成功 {0}　跳过 {1}　失败 {2}", success, skipped, failed);
        }
        finally
        {
            key = null;
            busy = false;
            foreach (var control in inputs) control.Enabled = true;
            open.Enabled = Directory.Exists(destination);
        }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try { Pdf.FPDF_InitLibrary(); }
        catch (Exception) { MessageBox.Show("请完整解压程序，确保 pdfium.dll 和程序位于同一个文件夹。", "无法加载 PDF 组件"); return; }
        try
        {
            var window = new MainWindow();
            if (args.Length > 0) window.AddPaths(args);
            Application.Run(window);
        }
        finally { Pdf.FPDF_DestroyLibrary(); }
    }
}
