using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Threading;
using TomatoBiquga;

[assembly: System.Reflection.AssemblyTitle("小说下载器 · 轻便版")]
[assembly: System.Reflection.AssemblyVersion("2.3.0.0")]
static class Program
{
    [STAThread]
    static void Main()
    {
        Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
        bool first;
        using (var mutex = new System.Threading.Mutex(true, "Local\\NovelLite_" + Store.Hash(Environment.CurrentDirectory.ToUpperInvariant()), out first))
        {
            if (!first)
            {
                MessageBox.Show("此目录的下载器已经打开。");
                return;
            }

            try
            {
                Sources.Init();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Window());
            }
            catch (Exception ex)
            {
                AppLog.Error("启动", ex);
                MessageBox.Show(ex.Message + "\r\n\r\n如果此前使用过本程序，请先保留整个 data 文件夹。诊断日志（若可写）位于 data\\logs。", "无法启动 · 请完整解压到可写文件夹");
            }
            finally
            {
                Sources.Close();
            }
        }
    }
}

class Grid : ListView
{
    public static Color Alternate = Color.FromArgb(246, 249, 250);
    public Grid(string columns, int[] widths)
    {
        DoubleBuffered = true;
        Dock = DockStyle.Fill;
        FullRowSelect = true;
        View = View.Details;
        HideSelection = false;
        BorderStyle = BorderStyle.None;
        ShowItemToolTips = true;
        HeaderStyle = ColumnHeaderStyle.Nonclickable;
        SmallImageList = new ImageList
        {
            ImageSize = new Size(1, 34)
        };
        int n = 0;
        foreach (var s in columns.Split('|'))
            Columns.Add(s, widths[n++]);
        Resize += delegate
        {
            if (ClientSize.Width > 0)
                Columns[0].Width = Math.Max(165, ClientSize.Width - widths.Skip(1).Sum() - 24);
        };
    }

    public T Pick<T>()
        where T : class
    {
        return SelectedItems.Count == 0 ? null : SelectedItems[0].Tag as T;
    }

    public void Add(object value, params string[] cells)
    {
        var row = new ListViewItem(cells)
        {
            Tag = value,
            ToolTipText = String.Join("  ·  ", cells)
        };
        if (Items.Count % 2 == 1)
            row.BackColor = Alternate;
        Items.Add(row);
    }
}

partial class Window : Form
{
    static Color Ink = Color.FromArgb(25, 46, 60), Teal = Color.FromArgb(0, 112, 103), Soft = Color.FromArgb(231, 242, 241);
    readonly List<Job> jobs = Store.Load();
    readonly Panel stage = new Panel
    {
        Dock = DockStyle.Fill
    };
    readonly Label info = new Label
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true,
        ForeColor = Color.FromArgb(64, 88, 101)
    };
    readonly Button[] nav = new Button[3];
    readonly Panel[] pages = new Panel[3];
    int page;
    int busy;
    readonly Grid results = new Grid("书名|作者|来源|目录", new[] { 300, 175, 130, 100 });
    readonly Grid tasks = new Grid("书名|来源|本次目标|已保存|状态", new[] { 270, 105, 120, 105, 240 });
    readonly Grid shelf = new Grid("书名|作者|来源|全书章节|状态", new[] { 265, 130, 105, 100, 215 });
    readonly TextBox query = new TextBox
    {
        Width = 370
    }, filter = new TextBox
    {
        Width = 200
    };
    readonly ComboBox source = Combo("笔尖中文", "番茄小说"), speed = Combo("稳定 · 2", "标准 · 4", "快速 · 6");
    readonly CheckBox range = new CheckBox
    {
        Text = "指定范围",
        AutoSize = true,
        Margin = new Padding(4, 9, 4, 0)
    };
    readonly NumericUpDown start = Number(1), end = Number(100);
    readonly Label folderText = Caption(460), count = Caption(300);
    Button search;
    string folder = "下载";
    Job active;
    bool closing;
    static NumericUpDown Number(int v)
    {
        return new NumericUpDown
        {
            Minimum = 1,
            Maximum = 999999,
            Value = v,
            Width = 91,
            Enabled = false
        };
    }

    static Label Caption(int w)
    {
        return new Label
        {
            Width = w,
            Height = 36,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        };
    }

    static Label LabelOf(string s, int w)
    {
        var l = Caption(w);
        l.Text = s;
        return l;
    }

    static ComboBox Combo(params string[] ss)
    {
        var c = new ComboBox
        {
            Width = 122,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        c.Items.AddRange(ss);
        c.SelectedIndex = 0;
        return c;
    }

    static Button Btn(string s, int w, Action action, bool key = false)
    {
        var b = new Button
        {
            Text = s,
            Width = w,
            Height = 36,
            FlatStyle = FlatStyle.Flat,
            BackColor = key ? Teal : Soft,
            ForeColor = key ? Color.White : Ink,
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 0, 8, 0)
        };
        b.FlatAppearance.BorderSize = 0;
        b.Click += delegate
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                AppLog.Error("界面操作", e);
                Warn(e.Message);
            }
        };
        return b;
    }

    static FlowLayoutPanel Row(params Control[] cs)
    {
        var r = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0)
        };
        foreach (var c in cs)
        {
            if (c is TextBoxBase || c is ComboBox || c is NumericUpDown)
                c.Margin = new Padding(0, 4, 10, 0);
            r.Controls.Add(c);
        }

        return r;
    }

    static TableLayoutPanel Stack(params Control[] cs)
    {
        var t = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = cs.Length,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < cs.Length; i++)
        {
            var c = cs[i];
            t.RowStyles.Add(c is TextBoxBase || c is Grid || c is Panel && !(c is FlowLayoutPanel) ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, c is Label ? 36 : 52));
            c.Margin = Padding.Empty;
            t.Controls.Add(c, 0, i);
        }

        return t;
    }

    public Window()
    {
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Text = "小说下载器   /   2.3.0 " + (Portable.HasCore ? "Portable" : "Lite");
        Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1000, 644);
        MinimumSize = new Size(940, 540);
        BackColor = Color.White;
        ForeColor = Ink;
        Padding = new Padding(24, 14, 24, 10);
        foreach (var j in jobs)
            if (j.State == "等待中" || j.State.Contains("下载中") || j.State == "正在导出" || j.State == "校验缓存" || j.State == "读取目录" || j.State == "停止中")
                j.State = "已停止 · 可继续";
        var brand = LabelOf("小说下载器", 144);
        brand.Font = new Font(Font.FontFamily, 15, FontStyle.Bold);
        nav[0] = Btn("搜索下载", 114, () => ShowPage(0));
        nav[1] = Btn("下载任务", 130, () => ShowPage(1));
        nav[2] = Btn("我的书架", 120, () => ShowPage(2));
        Preferences();
        foreach (var job in jobs)
        {
            Portable.Normalize(job);
            Store.RecoverCleanup(job);
        }

        if (jobs.Any(job => job.State == "清理中断 · 已核对缓存"))
        {
            Store.Save(jobs);
            foreach (var recovered in jobs.Where(job => job.State == "清理中断 · 已核对缓存" && !job.Legacy && job.Target != null && Portable.Local(Store.ChapterFolder(job)) && File.Exists(Path.Combine(Store.ChapterFolder(job), "cleanup.pending"))))
                File.Delete(Path.Combine(Store.ChapterFolder(recovered), "cleanup.pending"));
        }

        if (!Portable.HasCore)
        {
            source.Items.RemoveAt(1);
            source.Enabled = false;
        }

        speed.SelectedIndex = 1;
        if (File.Exists("data/options.txt"))
        {
            var a = File.ReadAllLines("data/options.txt");
            if (a.Length == 3)
            {
                int i;
                try
                {
                    if (!String.IsNullOrWhiteSpace(a[0]))
                        folder = PortableFolder(a[0]);
                }
                catch (ArgumentException)
                {
                }

                if (int.TryParse(a[1], out i) && i >= 0 && i < source.Items.Count)
                    source.SelectedIndex = i;
                if (int.TryParse(a[2], out i) && i >= 0 && i < speed.Items.Count)
                    speed.SelectedIndex = i;
            }
        }

        speed.SelectedIndexChanged += delegate
        {
            Options();
        };
        source.SelectedIndexChanged += delegate
        {
            Options();
        };
        Runner.Workers = 2 + 2 * speed.SelectedIndex;
        search = Btn("搜索", 95, Search, true);
        query.KeyDown += delegate (object o, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                search.PerformClick();
            }
        };
        range.CheckedChanged += delegate
        {
            start.Enabled = end.Enabled = range.Checked;
        };
        results.DoubleClick += delegate
        {
            Catalog();
        };
        results.SelectedIndexChanged += delegate
        {
            Summary();
        };
        var intro = LabelOf(!Portable.HasCore ? "Lite 版支持笔尖中文。需要番茄小说时，请使用 Portable 完整包。" : "输入书名、番茄书籍 ID 或书籍链接。按住 Ctrl / Shift 可多选，双击查看目录。", 840);
        pages[0] = Stack(Row(query, source, search, Btn("查看目录", 106, Catalog)), intro, results, Row(LabelOf("新任务命名", 105), naming, LabelOf("分类目录", 96), grouping, Btn("检查程序更新", 140, () => System.Diagnostics.Process.Start("https://github.com/George01230123/novel-downloader/releases/latest"))), Row(count, range, start, LabelOf("至", 32), end, Btn("加入下载", 130, Enqueue, true)), Row(LabelOf("保存到", 68), folderText, Btn("更改目录", 110, PickFolder), Btn("打开目录", 110, () => OpenFolder(folder))));
        pages[1] = Stack(Row(Btn("继续 / 重试", 124, () => Resume(tasks), true), Btn("停止并保留", 122, Stop), Btn("打开文件", 110, () => Open(tasks)), Btn("清理已完成", 126, ClearFinished), Btn("校验缓存", 110, Audit), Btn("打开日志", 104, OpenLogs)), tasks, Row(LabelOf("双击查看详情和重复位置。继续 / 重试可校验并修复缓存；清理不删除书架和文件。", 815)));
        pages[2] = Stack(Row(filter, Btn("检查更新", 103, CheckUpdates), Btn("下载新增", 103, () => Expand(false), true), Btn("补齐全书", 103, () => Expand(true)), Btn("导入旧书架", 120, Import)), Row(Btn("全部检查", 115, Batch), Btn("下载全部新增", 140, QueueNew, true), onlyNew, order, LabelOf("右键书名可跳过追更或关联 TXT", 310)), shelf, Row(Btn("打开文件", 105, () => Open(shelf)), Btn("打开目录", 105, () =>
        {
            var j = shelf.Pick<Job>();
            if (j != null)
                OpenFolder(j.Folder);
        }), Btn("继续原范围", 120, () => Resume(shelf)), Btn("移出书架", 108, Remove), Btn("查看目录", 105, () => Catalog(shelf.Pick<Job>())), Btn("存储与迁移", 135, Manage)));
        filter.TextChanged += delegate
        {
            RefreshLists();
        };
        shelf.DoubleClick += delegate
        {
            Open(shelf);
        };
        tasks.DoubleClick += delegate
        {
            var j = tasks.Pick<Job>();
            if (j != null)
                MessageBox.Show(j.State + "\n" + j.FileName, j.Book.Title);
        };
        foreach (var p in pages)
            stage.Controls.Add(p);
        Controls.Add(Stack(Row(brand, nav[0], nav[1], nav[2], LabelOf("  笔尖并发", 84), speed, theme), stage, info));
        Appearance();
        var timer = new System.Windows.Forms.Timer
        {
            Interval = 450
        };
        timer.Tick += delegate
        {
            if (active != null)
                Progress();
        };
        timer.Start();
        FormClosed += delegate
        {
            timer.Dispose();
        };
        FormClosing += delegate (object o, FormClosingEventArgs e)
        {
            if (active != null || busy > 0)
            {
                e.Cancel = true;
                closing = true;
                if (active != null)
                    active.Stop = true;
                Note("正在保存进度，等待当前请求结束后退出…");
            }
            else if (!Save())
                e.Cancel = true;
        };
        ShowPage(0);
        Summary();
        Note(Portable.HasCore ? "就绪   ·   TXT 格式   /   选择笔尖中文时不启动番茄核心" : "就绪   ·   Lite   /   UTF-8 TXT");
        Shown += delegate
        {
            query.Focus();
            if (Store.RecoveredFromBackup)
                Warn("已从 data/books.json.bak 恢复书架。若存在损坏的主文件，会在下次成功保存时转存到 data/recovery；请确认书架后再继续使用。");
        };
    }

    void Options()
    {
        Runner.Workers = 2 + speed.SelectedIndex * 2;
        try
        {
            Store.Atomic("data/options.txt", folder + "\n" + source.SelectedIndex + "\n" + speed.SelectedIndex);
        }
        catch (Exception ex)
        {
            AppLog.Error("保存设置", ex);
            Note("设置保存失败：" + ex.Message);
        }

        Summary();
    }

    void PickFolder()
    {
        using (var dlg = new FolderBrowserDialog
        {
            Description = "为新任务选择输出文件夹",
            SelectedPath = Path.GetFullPath(folder)
        })
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                folder = PortableFolder(dlg.SelectedPath);
                Options();
            }
    }

    readonly HashSet<string> confirmed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static string PortableFolder(string path)
    {
        return Portable.Relative(path);
    }

    bool ConfirmFolder(Job j)
    {
        if (Portable.Local(j.Folder))
            return true;
        if (Directory.Exists(j.Folder))
        {
            if (confirmed.Contains(j.Folder))
                return true;
            var answer = MessageBox.Show("《" + j.Book.Title + "》保存位置：\n" + j.Folder + "\n是否继续写入该位置？选“否”重新选择，取消则暂停。", "确认旧任务或外部目录", MessageBoxButtons.YesNoCancel);
            if (answer == DialogResult.Cancel)
                return false;
            if (answer == DialogResult.Yes)
            {
                confirmed.Add(j.Folder);
                return true;
            }
        }

        using (var picker = new FolderBrowserDialog
        {
            Description = "原位置不可用或需要更换。请选择保存目录；取消则暂停，原文件不动。"
        })
        {
            if (picker.ShowDialog() != DialogResult.OK)
                return false;
            j.Folder = PortableFolder(picker.SelectedPath);
            confirmed.Add(j.Folder);
            j.FileName = null;
            j.Digest = null;
            return true;
        }
    }

    void ShowPage(int n)
    {
        page = n;
        for (int i = 0; i < 3; i++)
        {
            nav[i].BackColor = i == n ? Teal : Soft;
            nav[i].ForeColor = i == n ? Color.White : Ink;
            pages[i].Visible = i == n;
        }

        RefreshLists();
    }

    void Note(string s)
    {
        info.Text = s;
    }

    static void Warn(string s)
    {
        MessageBox.Show(s, "小说下载器", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    bool Save()
    {
        try
        {
            Store.Save(jobs);
            return true;
        }
        catch (Exception e)
        {
            AppLog.Error("保存任务进度", e);
            Warn("无法保存进度：" + e.Message);
            return false;
        }
    }

    void OpenLogs()
    {
        var path = AppLog.Latest();
        if (String.IsNullOrEmpty(path))
        {
            Note("当前没有错误日志。");
            return;
        }

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = Path.GetFullPath(path), UseShellExecute = true });
    }

    void Summary()
    {
        folderText.Text = Path.GetFullPath(folder);
        count.Text = String.Format("{0} 条结果   /   已选 {1} 本   ·   {2}", results.Items.Count, results.SelectedItems.Count, range.Checked ? "选段" : "默认全本");
    }

    void Finish()
    {
        if (closing && active == null && busy == 0)
            BeginInvoke(new Action(Close));
    }

    static void OpenFolder(string path)
    {
        Store.EnsureFolder(path);
        System.Diagnostics.Process.Start(Path.GetFullPath(path));
    }

    void Open(Grid g)
    {
        var j = g.Pick<Job>();
        if (j == null || !File.Exists(j.FileName) || !j.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            Warn("未找到本版导出的 TXT。旧书架仅导入书籍信息。");
            return;
        }

        System.Diagnostics.Process.Start(Path.GetFullPath(j.FileName));
    }
}

partial class Window
{
    void Search()
    {
        string term = query.Text.Trim();
        if (term.Length == 0)
        {
            Note("请先输入书名、番茄 ID 或支持的书籍链接。");
            query.Focus();
            return;
        }

        if (InterlockedCheck())
            return;
        Interlocked.Increment(ref busy);
        search.Enabled = false;
        results.Items.Clear();
        Note("正在查找… 不会启动尚未选择的来源。");
        int src = source.SelectedIndex;
        Task.Run(() =>
        {
            try
            {
                Sources.Init();
                var parts = term.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1 && (parts.Length > 20 || parts.Any(t => Sources.Link(t.Trim()) == null)))
                    throw new InvalidDataException("批量粘贴请每行一个有效链接，最多 20 条。");
                var found = new List<BookInfo>();
                foreach (var part in parts.Distinct())
                {
                    if (closing)
                        break;
                    if (found.Count > 0)
                        Thread.Sleep(600);
                    found.AddRange(Sources.Search(part.Trim(), src));
                }

                BeginInvoke(new Action(() =>
                {
                    foreach (var raw in found)
                    {
                        var b = raw;
                        var j = jobs.FirstOrDefault(x => x.Key == new Job { Book = b }.Key);
                        results.Add(j ?? new Job { Book = b }, b.Title, b.Author, Sources.Name(b), b.Chapters.Count > 0 ? b.Chapters.Count + " 章" : "双击加载目录");
                    }

                    Note(found.Count == 0 ? "没有找到结果。可切换来源或粘贴书籍链接。" : "找到 " + found.Count + " 条。双击查看目录。");
                    Summary();
                }));
            }
            catch (Exception ex)
            {
                AppLog.Error("搜索", ex);
                BeginInvoke(new Action(() => Note("搜索失败：" + ex.Message)));
            }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    search.Enabled = true;
                    Interlocked.Decrement(ref busy);
                    Finish();
                }));
            }
        });
    }

    bool InterlockedCheck()
    {
        return Interlocked.CompareExchange(ref busy, 0, 0) != 0;
    }

    Job ResultJob()
    {
        return results.Pick<Job>();
    }

    List<Job> Selected()
    {
        var a = new List<Job>();
        foreach (ListViewItem x in results.SelectedItems)
            if (x.Tag is Job)
                a.Add((Job)x.Tag);
        return a;
    }

    void Catalog()
    {
        Catalog(ResultJob());
    }

    void Catalog(Job j)
    {
        if (j == null)
            return;
        query.Text = j.Book.Url;
        if (j.Book.Chapters.Count == 0)
        {
            LoadCatalog(j);
            return;
        }

        ShowCatalog(j.Book);
    }

    void Enqueue()
    {
        var picked = Selected();
        if (picked.Count == 0)
        {
            var j = ResultJob();
            if (j != null)
                picked.Add(j);
        }

        if (picked.Count == 0)
        {
            Note("请先选择一本或多本小说。");
            return;
        }

        if (range.Checked && end.Value < start.Value)
        {
            Warn("结束章节不能小于起始章节。");
            return;
        }

        int added = 0;
        foreach (var item in picked)
        {
            var b = item.Book;
            var existing = jobs.FirstOrDefault(x => x.Key == new Job { Book = b }.Key);
            if (existing != null && !existing.Legacy)
            {
                Note("已在任务或书架中，未重复加入：" + b.Title);
                continue;
            }

            if (existing != null && MessageBox.Show("旧书架没有记录下载范围。现在明确建立新的" + (range.Checked ? "选定章节范围" : "全本") + "任务？旧文件不会覆盖。", b.Title, MessageBoxButtons.YesNo) != DialogResult.Yes)
                continue;
            var job = existing ?? new Job();
            job.Book = b;
            job.Naming = naming.SelectedIndex;
            job.Folder = PortableFolder(folder);
            job.GroupBy = grouping.SelectedIndex;
            job.State = "等待中";
            job.From = (int)start.Value;
            job.To = range.Checked ? (int)end.Value : 0;
            job.Full = !range.Checked;
            job.Legacy = false;
            job.Hidden = false;
            job.Extend = false;
            job.Target = null;
            job.Snapshot = null;
            job.FileName = null;
            job.Digest = null;
            job.Done = 0;
            if (b.Chapters.Count > 0)
            {
                try
                {
                    job.Plan(b, false);
                }
                catch (Exception ex)
                {
                    Warn(b.Title + "：" + ex.Message);
                    continue;
                }
            }

            if (existing == null)
                jobs.Add(job);
            added++;
        }

        Save();
        RefreshLists();
        if (added > 0)
        {
            ShowPage(1);
            Note("已加入 " + added + " 本。范围严格校验；不会静默扩大目标章节。");
            if (active == null)
                StartNext();
        }
    }

    void StartNext()
    {
        if (active != null || closing || batching)
            return;
        var j = jobs.FirstOrDefault(x => x.State == "等待中");
        if (j == null)
            return;
        if (!ConfirmFolder(j))
        {
            j.State = "已停止 · 请确认保存目录";
            Save();
            RefreshLists();
            Note(j.State);
            BeginInvoke(new Action(StartNext));
            return;
        }

        if (j.GroupBy != 0)
        {
            try
            {
                Store.EnsureFolder(j.Folder);
                var sub = Path.Combine(j.Folder, Store.Category(j.Book, j.GroupBy));
                if (Portable.Local(j.Folder) && !Portable.Local(sub))
                    throw new IOException("分类目录指向外部链接");
                Directory.CreateDirectory(sub);
                j.Folder = PortableFolder(sub);
                j.GroupBy = 0;
            }
            catch (Exception ex)
            {
                j.State = "目录创建失败 · " + ex.Message;
                Save();
                RefreshLists();
                BeginInvoke(new Action(StartNext));
                return;
            }
        }

        j.Hidden = false;
        active = j;
        j.NewCount = 0;
        j.Stop = false;
        j.StartedTicks = 0;
        Runner.Workers = 2 + 2 * speed.SelectedIndex;
        j.State = "读取目录";
        if (!Save())
        {
            active = null;
            j.State = "等待中";
            RefreshLists();
            return;
        }

        RefreshLists();
        BookInfo recent = null;
        if (j == checkedJob)
        {
            if (j.Extend && !j.Full && System.Diagnostics.Stopwatch.GetTimestamp() - checkedAt < 60L * System.Diagnostics.Stopwatch.Frequency)
                recent = checkedBook;
            checkedJob = null;
            checkedBook = null;
        }

        Task.Run(() =>
        {
            try
            {
                Runner.RunSite(j, a =>
                {
                    if (!IsDisposed)
                        Invoke(a);
                }, () => Store.Save(jobs), Sources.Get(j.Book), recent, () => MessageBox.Show("旧缓存无法用上次的 TXT 摘要核实。继续可能需要重新获取整个所选范围，旧缓存将在替换前备份。是否继续？", j.Book.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
            }
            catch (OperationCanceledException)
            {
                j.State = "已停止 · 可继续";
            }
            catch (Exception ex)
            {
                AppLog.Error("下载（" + j.State + "）", ex);
                j.State = "失败 · " + ex.Message;
            }
            finally
            {
                if (!IsDisposed)
                    BeginInvoke(new Action(() =>
                    {
                        active = null;
                        j.Stop = false;
                        bool saved = Save();
                        RefreshLists();
                        Note(j.Book.Title + "：" + j.State + (saved ? "" : " · 进度保存失败，队列已暂停"));
                        if (!saved)
                        {
                            closing = false;
                            return;
                        }

                        if (!closing)
                            StartNext();
                        else
                            Finish();
                    }));
            }
        });
    }

    internal static string ProgressText(Job j)
    {
        if (j.Stop)
            return "正在停止，已保存章节会保留…";
        long start = Interlocked.Read(ref j.StartedTicks);
        int done = j.Done;
        if (start == 0 || j.Target == null || j.Target.Length == 0)
            return j.State;
        double seconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) / (double)System.Diagnostics.Stopwatch.Frequency;
        string speed = seconds >= 1 && done > j.InitialDone ? String.Format(" · {0:0.0} 章/分", (done - j.InitialDone) * 60 / seconds) : "";
        if (seconds >= 3 && done > j.InitialDone && done < j.Target.Length)
            speed += String.Format(" · 约 {0:0} 秒", Math.Ceiling((j.Target.Length - done) * seconds / (done - j.InitialDone)));
        return String.Format("{0} / {1} 章 · {2}%", done, j.Target.Length, 100L * done / j.Target.Length) + speed + " · " + j.State;
    }

    void Progress()
    {
        if (active == null || IsDisposed || closing)
            return;
        var j = active;
        if (page == 1 || j.Stop)
            Note(j.Book.Title + "   ·   " + ProgressText(j));
        if (page != 1)
            return;
        foreach (ListViewItem row in tasks.Items)
            if (row.Tag == j)
            {
                string count = j.Done + " / " + (j.Target == null ? "—" : j.Target.Length.ToString());
                string state = j.Stop ? "正在停止…" : j.State;
                if (row.SubItems[3].Text != count)
                    row.SubItems[3].Text = count;
                if (row.SubItems[4].Text != state)
                    row.SubItems[4].Text = state;
                break;
            }
    }

    void Audit()
    {
        var j = tasks.Pick<Job>();
        if (j == null || j.Target == null || j.Legacy)
        {
            Note("请选中已有章节范围的任务。");
            return;
        }

        if (active != null || InterlockedCheck() || closing)
        {
            Note("请等待当前操作结束。");
            return;
        }

        string prior = j.State;
        active = j;
        j.Stop = false;
        j.StartedTicks = 0;
        j.State = "校验缓存";
        Note("正在本地校验，不联网、不改 TXT…");
        Task.Run(() =>
        {
            string result;
            int? count = null;
            try
            {
                Store.UpgradeLegacy(j);
                if (Store.Unindexed(j))
                    result = "旧缓存无法核实 · 请选继续 / 重试";
                else
                {
                    string review;
                    var gaps = Store.Scan(j, out review);
                    count = j.Target.Length - gaps.Length;
                    result = "本地校验 " + count + " / " + j.Target.Length + " 章";
                    if (gaps.Length > 0)
                        result += " · 缺失或损坏 " + gaps.Length + " 章，请继续 / 重试";
                    if (review != null)
                        result += " · " + review;
                }
            }
            catch (OperationCanceledException)
            {
                result = "已停止校验，未修改 TXT";
            }
            catch (Exception ex)
            {
                AppLog.Error("本地校验", ex);
                result = "校验失败：" + ex.Message;
            }

            BeginInvoke(new Action(() =>
            {
                active = null;
                j.Stop = false;
                j.State = prior;
                if (count.HasValue)
                {
                    j.Done = count.Value;
                    if (j.Done < j.Target.Length)
                        j.State = "缺 " + (j.Target.Length - j.Done) + " 章 · 请重试";
                }

                bool saved = Save();
                RefreshLists();
                Note(result + (saved ? "" : " · 状态保存失败"));
                if (closing)
                    Finish();
                else if (saved)
                    StartNext();
            }));
        });
    }

    void Stop()
    {
        if (active == null)
        {
            Note("当前没有正在运行的任务。");
            return;
        }

        active.Stop = true;
        Progress();
    }

    void Resume(Grid g)
    {
        var j = g.Pick<Job>();
        if (j == null)
        {
            j = jobs.FirstOrDefault(x => x.State.StartsWith("失败") || x.State.StartsWith("已停止") || x.State.Contains("缺 "));
        }

        if (j == null)
        {
            Note("请先从任务或书架选中一本可继续的小说。");
            return;
        }

        if (j.Legacy)
        {
            Warn("旧书架没有可靠的原下载范围记录。请选择搜索结果，明确指定范围后再下载。");
            return;
        }

        if (j == active)
        {
            Note("请等待当前任务结束。");
            return;
        }

        j.State = "等待中";
        j.Stop = false;
        if (!jobs.Contains(j))
            jobs.Add(j);
        Save();
        RefreshLists();
        ShowPage(1);
        StartNext();
    }

    void ClearFinished()
    {
        int n = 0;
        foreach (var j in jobs.Where(x => x != active && !x.Hidden && (x.State.StartsWith("全本完成") || x.State.StartsWith("所选范围完成") || x.State.StartsWith("新增章节完成"))))
        {
            j.Hidden = true;
            n++;
        }

        Save();
        RefreshLists();
        Note("清理了 " + n + " 条任务记录；书架、章节缓存及文件不变。");
    }

    void Expand(bool full)
    {
        var j = shelf.Pick<Job>();
        if (j == null)
        {
            Note("请在书架中选择一本小说。");
            return;
        }

        if (j.Legacy)
        {
            Warn("该旧记录的原范围未知。为避免误下载整本，请从搜索页选择来源、目录与范围后重新建立记录。");
            return;
        }

        if (j == active)
        {
            Note("请等待当前任务结束。");
            return;
        }

        string text = full ? "开始补齐全书吗？这会下载此前未选的章节。" : "检查并下载相对当前目录新增的章节吗？不会补历史漏章。";
        if (MessageBox.Show(text, j.Book.Title, MessageBoxButtons.YesNo) != DialogResult.Yes)
            return;
        j.Full = full;
        j.Extend = true;
        j.From = 1;
        j.To = 0;
        j.State = "等待中";
        if (!jobs.Contains(j))
            jobs.Add(j);
        Save();
        ShowPage(1);
        StartNext();
    }

    Job checkedJob;
    BookInfo checkedBook;
    long checkedAt;
    internal static int CountNew(string[] snapshot, BookInfo fresh)
    {
        if (snapshot == null || snapshot.Length == 0)
            throw new InvalidDataException("没有目录快照，请先继续原任务。");
        var ids = new HashSet<string>(fresh.Chapters.Select(c => c.Id));
        if (ids.Count != fresh.Chapters.Count || ids.Any(String.IsNullOrWhiteSpace) || !ids.IsSupersetOf(snapshot))
            throw new InvalidDataException("目录有重复、缺失或变动，请核对后再操作。");
        return ids.Count - snapshot.Length;
    }

    void CheckUpdates()
    {
        var j = shelf.Pick<Job>();
        if (j == null)
        {
            Note("选择一本书再检查更新；目前为逐本检查，避免并发触发站点限流。");
            return;
        }

        if (j.Legacy)
        {
            Warn("旧书架没有可靠的原下载范围记录。先重新建立下载任务，避免误判更新。");
            return;
        }

        if (j == active)
        {
            Note("请等待当前任务结束。");
            return;
        }

        if (InterlockedCheck() || j.State == "等待中")
        {
            Note("请等待当前目录请求或排队任务完成。");
            return;
        }

        if (j.Snapshot == null)
        {
            Note("请先继续原任务，获取目录后再检查。");
            return;
        }

        var seed = Sources.Link(j.Book.Url);
        if (seed == null)
        {
            Warn("无法识别书籍地址。");
            return;
        }

        seed.Title = j.Book.Title;
        seed.Author = j.Book.Author;
        var snapshot = j.Snapshot;
        checkedJob = null;
        checkedBook = null;
        Interlocked.Increment(ref busy);
        Note("正在检查目录，不下载正文…");
        Task.Run(() =>
        {
            try
            {
                var fresh = Sources.Load(seed, Sources.Get(seed));
                int added = CountNew(snapshot, fresh);
                BeginInvoke(new Action(() =>
                {
                    if (!jobs.Contains(j) || j == active || snapshot != j.Snapshot || closing)
                        return;
                    j.NewCount = added;
                    j.LastCheck = DateTime.UtcNow.Ticks;
                    RefreshLists();
                    foreach (ListViewItem row in shelf.Items)
                        if (row.Tag == j)
                            row.Selected = true;
                    checkedJob = j;
                    checkedBook = fresh;
                    checkedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    Note(j.Book.Title + (added == 0 ? "：暂无新增章节。" : "：新增 " + added + " 章，可点击“下载新增”。"));
                }));
            }
            catch (Exception ex)
            {
                AppLog.Error("检查更新", ex);
                BeginInvoke(new Action(() => Note("检查失败：" + ex.Message)));
            }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    Interlocked.Decrement(ref busy);
                    Finish();
                }));
            }
        });
    }

    void Remove()
    {
        var j = shelf.Pick<Job>();
        if (j == null)
            return;
        if (j == active)
        {
            Warn("正在下载的任务不能移出书架。");
            return;
        }

        if (MessageBox.Show("只移除书架与任务记录，不删除下载文件或缓存。继续？", j.Book.Title, MessageBoxButtons.YesNo) != DialogResult.Yes)
            return;
        jobs.Remove(j);
        Save();
        RefreshLists();
    }

    void Import()
    {
        using (var d = new OpenFileDialog
        {
            RestoreDirectory = true,
            Filter = "旧书架 (书架.json)|书架.json|JSON 文件 (*.json)|*.json"
        })
            if (d.ShowDialog() == DialogResult.OK)
            {
                try
                {
                    int raw = Store.Import(d.FileName, jobs);
                    Save();
                    RefreshLists();
                    Warn("读取 " + raw + " 条，当前书架 " + jobs.Count + " 条。只导入书名、作者和来源；历史范围未知，不会自动下载或沿用旧路径。");
                }
                catch (Exception ex)
                {
                    AppLog.Error("导入旧书架", ex);
                    Warn("导入失败：" + ex.Message);
                }
            }
    }

    void RefreshLists()
    {
        if (IsDisposed)
            return;
        int scroll = tasks.TopItem == null ? 0 : tasks.TopItem.Index;
        tasks.BeginUpdate();
        tasks.Items.Clear();
        foreach (var j in jobs.Where(x => !x.Hidden))
            tasks.Add(j, j.Book.Title, Sources.Name(j.Book), j.Target == null ? j.From + "–" + j.To : j.Target.Length + " 章", j.Done + " / " + (j.Target == null ? "—" : j.Target.Length.ToString()), j.State);
        if (tasks.Items.Count > 0 && scroll < tasks.Items.Count)
            tasks.Items[scroll].EnsureVisible();
        tasks.EndUpdate();
        shelf.BeginUpdate();
        shelf.Items.Clear();
        foreach (var j in Sorted().Where(x => x.Book != null && (filter.TextLength == 0 || x.Book.Title.IndexOf(filter.Text, StringComparison.OrdinalIgnoreCase) >= 0 || (x.Book.Author ?? "").IndexOf(filter.Text, StringComparison.OrdinalIgnoreCase) >= 0)))
        {
            string status = j.Legacy ? "旧记录 · 范围未知" : j.State;
            if (j.SkipUpdates)
                status = "跳过追更 · " + status;
            if (j.NewCount > 0)
                status = "新增 " + j.NewCount + " 章 · " + status;
            if (j.NewCount < 0)
                status = "检查失败 · " + status;
            shelf.Add(j, j.Book.Title, j.Book.Author, Sources.Name(j.Book), j.Total + " 章", status);
        }

        shelf.EndUpdate();
    }

    void LoadCatalog(Job selected)
    {
        if (InterlockedCheck())
        {
            Note("已有目录/搜索请求正在进行，请稍候。");
            return;
        }

        int index = results.SelectedIndices.Count == 0 ? -1 : results.SelectedIndices[0];
        Interlocked.Increment(ref busy);
        Note("正在读取 " + selected.Book.Title + " 的目录…");
        Task.Run(() =>
        {
            try
            {
                var loaded = Sources.Load(selected.Book, Sources.Get(selected.Book));
                BeginInvoke(new Action(() =>
                {
                    selected.Book = loaded;
                    selected.Total = loaded.Chapters.Count;
                    if (index >= 0 && index < results.Items.Count)
                    {
                        results.Items[index].Tag = selected;
                        results.Items[index].SubItems[3].Text = loaded.Chapters.Count + " 章";
                    }
                    else
                    {
                        results.Add(selected, loaded.Title, loaded.Author, Sources.Name(loaded), loaded.Chapters.Count + " 章");
                    }

                    RefreshLists();
                    Summary();
                    ShowCatalog(loaded);
                    Note("目录已加载，共 " + loaded.Chapters.Count + " 章。范围下载不会自动扩大。");
                }));
            }
            catch (Exception ex)
            {
                AppLog.Error("读取目录", ex);
                BeginInvoke(new Action(() => Note("读取目录失败：" + ex.Message)));
            }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    Interlocked.Decrement(ref busy);
                    Finish();
                }));
            }
        });
    }

    void ShowCatalog(BookInfo book)
    {
        var dialog = new Form
        {
            Text = book.Title + "  ·  " + book.Chapters.Count + " 章",
            Font = Font,
            Width = 620,
            Height = 640,
            MinimumSize = new Size(480, 420),
            StartPosition = FormStartPosition.CenterParent
        };
        var box = new ListBox
        {
            Dock = DockStyle.Fill,
            IntegralHeight = false,
            Font = new Font(Font.FontFamily, 10),
            BorderStyle = BorderStyle.None
        };
        foreach (var c in book.Chapters)
            box.Items.Add(c.Title);
        dialog.Controls.Add(box);
        dialog.Show(this);
    }
}
