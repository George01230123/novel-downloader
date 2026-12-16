using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Collections.Generic;
using TomatoBiquga;

static partial class Store
{
    public static string ExportTitle(Job j)
    {
        var t = j.Book.Title;
        if (j.Naming == 1)
            t += " - " + j.Book.Author;
        if (j.Naming == 2)
            t = "《" + t + "》" + j.Book.Author;
        if (j.Naming == 3)
            t += " [" + Sources.Name(j.Book) + "]";
        return Segment(t);
    }

    static string Segment(string name)
    {
        var safe = Http.SafeFileName(name).Trim().TrimEnd('.', ' ');
        if (safe.Length == 0)
            return "未命名";
        return System.Text.RegularExpressions.Regex.IsMatch(safe, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "_" + safe : safe;
    }

    public static string Category(BookInfo b, int by)
    {
        return by == 1 ? Segment(b.Author) : by == 2 ? Sources.Name(b) : by == 3 ? Segment(b.Title) : "";
    }
}

partial class Window
{
    readonly ComboBox naming = Combo("书名", "书名 - 作者", "《书名》作者", "书名 [来源]"), grouping = Combo("不分类", "按作者", "按来源", "按书名"), order = Combo("原顺序", "按书名", "最近检查", "新增优先");
    readonly CheckBox onlyNew = new CheckBox
    {
        Text = "仅有更新",
        AutoSize = true,
        Margin = new Padding(2, 9, 4, 0)
    };
    bool batching, cancelBatch;
    void Preferences()
    {
        if (File.Exists("data/layout.v1"))
        {
            var saved = File.ReadAllLines("data/layout.v1");
            int a, b;
            if (saved.Length == 2 && int.TryParse(saved[0], out a) && int.TryParse(saved[1], out b) && a >= 0 && a <= 3 && b >= 0 && b <= 3)
            {
                naming.SelectedIndex = a;
                grouping.SelectedIndex = b;
            }
        }

        EventHandler save = delegate
        {
            try
            {
                Store.Atomic("data/layout.v1", naming.SelectedIndex + "\n" + grouping.SelectedIndex);
            }
            catch (Exception ex)
            {
                Warn(ex.Message);
            }
        };
        naming.SelectedIndexChanged += save;
        grouping.SelectedIndexChanged += save;
        onlyNew.CheckedChanged += delegate
        {
            RefreshLists();
        };
        order.SelectedIndexChanged += delegate
        {
            RefreshLists();
        };
        var menu = new ContextMenuStrip();
        menu.Items.Add("切换是否跳过批量追更", null, delegate
        {
            var j = shelf.Pick<Job>();
            if (j != null)
            {
                j.SkipUpdates = !j.SkipUpdates;
                j.NewCount = 0;
                Save();
                RefreshLists();
            }
        });
        menu.Items.Add("重新关联 TXT", null, delegate
        {
            Relink();
        });
        shelf.ContextMenuStrip = menu;
        shelf.MouseDown += (sender, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                var row = shelf.GetItemAt(e.X, e.Y);
                shelf.SelectedItems.Clear();
                if (row != null)
                    row.Selected = true;
            }
        };
        query.AllowDrop = true;
        query.DragEnter += (sender, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.UnicodeText))
                e.Effect = DragDropEffects.Copy;
        };
        query.DragDrop += (sender, e) =>
        {
            query.Text = Convert.ToString(e.Data.GetData(DataFormats.UnicodeText)).Trim();
        };
        query.KeyDown += (sender, e) =>
        {
            if (e.Control && e.KeyCode == Keys.V && Clipboard.ContainsText())
            {
                var txt = Clipboard.GetText().Trim();
                if (txt.Contains("\n"))
                {
                    query.Text = txt;
                    e.SuppressKeyPress = true;
                }
            }
        };
        KeyPreview = true;
        KeyDown += (sender, e) =>
        {
            if (e.Control && e.KeyCode == Keys.F)
            {
                if (page == 2)
                    filter.Focus();
                else
                {
                    ShowPage(0);
                    query.Focus();
                }

                e.SuppressKeyPress = true;
            }

            if (e.KeyCode == Keys.F5 && page == 2)
            {
                Batch();
                e.SuppressKeyPress = true;
            }

            if (e.Control && e.KeyCode == Keys.A && results.Focused)
            {
                foreach (ListViewItem row in results.Items)
                    row.Selected = true;
                e.SuppressKeyPress = true;
            }

            if (e.KeyCode == Keys.Delete && shelf.Focused)
                Remove();
            if (e.KeyCode == Keys.Escape && batching)
                cancelBatch = true;
        };
    }

    void Relink()
    {
        var j = shelf.Pick<Job>();
        if (j == null || j.Digest == null || active != null || busy != 0)
        {
            Note("请在空闲时选中一本已导出的书。");
            return;
        }

        using (var d = new OpenFileDialog
        {
            Filter = "TXT|*.txt",
            RestoreDirectory = true
        })
        {
            if (d.ShowDialog() != DialogResult.OK)
                return;
            if (!d.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || Store.Sum(d.FileName) != j.Digest)
            {
                Warn("内容与上次导出不同，未修改关联。");
                return;
            }

            if (MessageBox.Show("以后在这个位置更新《" + j.Book.Title + "》？\n" + d.FileName, "重新关联", MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
            j.FileName = Portable.Relative(d.FileName);
            j.Folder = Portable.Relative(Path.GetDirectoryName(d.FileName));
            Save();
        }
    }

    IEnumerable<Job> Sorted()
    {
        IEnumerable<Job> rows = jobs.Where(j => j.Book != null && (!onlyNew.Checked || j.NewCount > 0));
        if (order.SelectedIndex == 1)
            return rows.OrderBy(j => j.Book.Title);
        if (order.SelectedIndex == 2)
            return rows.OrderByDescending(j => j.LastCheck);
        if (order.SelectedIndex == 3)
            return rows.OrderByDescending(j => j.NewCount);
        return rows;
    }

    internal static bool Eligible(Job j)
    {
        return !j.SkipUpdates && !j.Legacy && j.Target != null && j.Snapshot != null && j.State != "等待中" && (j.Book.Site != "fanqie" || Portable.HasCore);
    }

    async void Batch()
    {
        if (batching)
        {
            cancelBatch = true;
            Note("等待本次请求结束后停止检查…");
            return;
        }

        if (active != null || busy != 0)
        {
            Note("请等待当前任务结束。");
            return;
        }

        var rows = jobs.Where(Eligible).ToArray();
        foreach (var j in jobs)
            j.NewCount = 0;
        batching = true;
        busy++;
        cancelBatch = false;
        int count = 0, failed = 0;
        try
        {
            foreach (var j in rows)
            {
                if (closing || cancelBatch)
                    break;
                if (!jobs.Contains(j) || !Eligible(j))
                    continue;
                var snapshot = j.Snapshot;
                Note("检查 " + (++count) + " / " + rows.Length + " · " + j.Book.Title + " · Esc 停止");
                try
                {
                    var seed = Sources.Link(j.Book.Url);
                    if (seed == null)
                        throw new InvalidDataException("地址无效");
                    seed.Title = j.Book.Title;
                    seed.Author = j.Book.Author;
                    int added = await Task.Run(() => CountNew(snapshot, Sources.Load(seed, Sources.Get(seed))));
                    if (j.Snapshot == snapshot && jobs.Contains(j))
                    {
                        j.NewCount = added;
                        j.LastCheck = DateTime.UtcNow.Ticks;
                    }
                }
                catch (Exception ex)
                {
                    j.NewCount = -1;
                    failed++;
                    AppLog.Error("批量检查", ex);
                }

                if (count < rows.Length)
                    await Task.Delay(800);
            }

            RefreshLists();
            if (Save())
                Note("检查 " + count + " 本 · 新增 " + jobs.Count(j => j.NewCount > 0) + " 本 " + jobs.Where(j => j.NewCount > 0).Sum(j => j.NewCount) + " 章 · 失败 " + failed + " 本 · 跳过或未查 " + Math.Max(0, jobs.Count - count) + " 本");
        }
        finally
        {
            busy--;
            batching = false;
            if (closing)
                Finish();
            else
                StartNext();
        }
    }

    void QueueNew()
    {
        if (active != null || busy != 0)
        {
            Note("请等待当前任务完成。");
            return;
        }

        var rows = jobs.Where(j => Eligible(j) && j.NewCount > 0).ToArray();
        if (rows.Length == 0)
        {
            Note("请先检查更新，暂无可加入的书。");
            return;
        }

        if (MessageBox.Show("加入整个书架中有新增的 " + rows.Length + " 本？将复查目录并补齐原选区内的缺章。", "批量追更", MessageBoxButtons.YesNo) != DialogResult.Yes)
            return;
        foreach (var j in rows)
        {
            j.Extend = true;
            j.Full = false;
            j.Hidden = false;
            j.NewCount = 0;
            j.State = "等待中";
        }

        if (Save())
        {
            ShowPage(1);
            StartNext();
        }
    }
}
