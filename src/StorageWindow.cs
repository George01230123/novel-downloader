using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using TomatoBiquga;

partial class Window
{
    void Manage()
    {
        if (active != null || busy != 0 || closing)
        {
            Note("请等当前任务结束后再管理存储。");
            return;
        }

        if (!Save())
            return;
        var selected = shelf.Pick<Job>();
        using (var dialog = new Form
        {
            Text = "存储与迁移",
            ClientSize = new Size(610, 505),
            Font = Font,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            AutoScaleMode = AutoScaleMode.Dpi
        })
        {
            var summary = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.White
            };
            var diagnostics = String.Format("Novel Downloader {0} · {1} · {2}\r\nWindows {3} · CLR {4} · curl {5} · 书架写入正常", Application.ProductVersion, Portable.HasCore ? "Portable" : "Lite", Environment.Is64BitProcess ? "x64" : "x86", Environment.OSVersion.Version, Environment.Version, Http.CurlAvailable ? "可用" : "未发现");
            bool running = false;
            dialog.FormClosing += (sender, e) =>
            {
                if (running)
                    e.Cancel = true;
            };
            Action<Func<string>> run = async operation =>
            {
                if (running)
                    return;
                running = true;
                summary.Text = "正在处理，请稍候…";
                try
                {
                    var result = await Task.Run(operation);
                    summary.Text = diagnostics + "\r\n" + result;
                }
                catch (Exception ex)
                {
                    summary.Text = ex.Message;
                }
                finally
                {
                    running = false;
                }
            };
            Action report = () => run(() =>
            {
                var lines = jobs.Where(j => !Portable.Local(j.Folder) || (!String.IsNullOrEmpty(j.FileName) && !Portable.Local(j.FileName))).Select(j => "外部目录 · " + j.Book.Title + "  " + j.Folder).ToArray();
                var text = "\r\n外部路径 " + lines.Length + " 本，迁移前请单独复制这些 TXT。\r\n";
                foreach (var item in new[]
                {
                    "chapters 章节缓存",
                    "tomato 番茄数据",
                    "cache 目录缓存",
                    "tmp 临时文件",
                    "logs 日志",
                    "recovery 恢复文件"
                })
                {
                    var parts = item.Split(' ');
                    text += String.Format("{0,-10}   {1:N2} MiB\r\n", parts[1], Portable.Files("data/" + parts[0]).Sum(p => new FileInfo(p).Length) / 1048576d);
                }

                text += String.Format("已登记本地 TXT   {0:N2} MiB\r\n", jobs.Select(j => j.FileName).Where(p => Portable.Local(p) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).Sum(p => new FileInfo(p).Length) / 1048576d);
                return text + String.Join("\r\n", lines);
            });
            Action<int> backup = mode =>
            {
                if (running)
                    return;
                using (var d = new SaveFileDialog
                {
                    FileName = new[]
                    {
                        "书架.json",
                        "续传备份.zip",
                        "便携迁移.zip"
                    }[mode],
                    Filter = mode == 0 ? "JSON|*.json" : "ZIP|*.zip",
                    RestoreDirectory = true
                })
                {
                    if (d.ShowDialog(dialog) != DialogResult.OK)
                        return;
                    var path = d.FileName;
                    if (File.Exists(path))
                    {
                        Warn("为保护旧备份，请使用新的文件名。");
                        return;
                    }

                    run(() =>
                    {
                        Sources.Close();
                        var skipped = Portable.Backup(path, jobs, mode);
                        return "已保存到 " + path + "\r\n备份包含私人信息，请妥善保管。\r\n" + skipped;
                    });
                }
            };
            Action clear = () =>
            {
                if (running)
                    return;
                if (selected == null)
                {
                    Warn("请先在书架选中一本已完成的书。");
                    return;
                }

                if (MessageBox.Show(dialog, "清理《" + selected.Book.Title + "》本次导出的章节缓存？TXT 会保留，以后更新可能需要重新下载。", "清理选中书籍", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    run(() =>
                    {
                        Portable.ClearBook(selected);
                        Store.Save(jobs);
                        File.Delete(Path.Combine(Store.ChapterFolder(selected), "cleanup.pending"));
                        return "已清理本次范围的章节缓存，原 TXT 已保留。";
                    });
            };
            Action<bool> restore = extract =>
            {
                if (running)
                    return;
                using (var d = new OpenFileDialog
                {
                    Filter = "ZIP|*.zip",
                    RestoreDirectory = true
                })
                {
                    if (d.ShowDialog(dialog) != DialogResult.OK)
                        return;
                    var file = d.FileName;
                    run(() =>
                    {
                        var result = Portable.Verify(file, null);
                        if (!extract)
                            return result;
                        string target = null;
                        dialog.Invoke(new Action(() =>
                        {
                            if (MessageBox.Show(dialog, result + "\n仅恢复自己创建的可信备份。继续选择位置？", "恢复到新文件夹", MessageBoxButtons.YesNo) != DialogResult.Yes)
                                return;
                            using (var picker = new FolderBrowserDialog
                            {
                                Description = "选择父目录，将自动新建恢复文件夹"
                            })
                                if (picker.ShowDialog(dialog) == DialogResult.OK)
                                    target = Path.Combine(picker.SelectedPath, "小说恢复-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                        }));
                        if (target == null)
                            return "已取消恢复";
                        return Portable.Verify(file, target) + "\r\n已恢复至 " + target;
                    });
                }
            };
            dialog.Controls.Add(Stack(summary, Row(Btn("归档选中书", 130, () =>
            {
                if (selected == null)
                {
                    Warn("请先在书架选择一本已完成的书。");
                    return;
                }

                run(() => "已合并 " + Store.Compact(selected) + " 个章节文件。");
            }), Btn("校验备份", 110, () => restore(false)), Btn("恢复到新目录", 140, () => restore(true)), Btn("便携自检", 115, () => run(() =>
            {
                var lines = new System.Collections.Generic.List<string>();
                foreach (var j in jobs)
                {
                    if (!Portable.Local(j.Folder))
                        lines.Add("外部目录 · " + j.Book.Title);
                    if (!String.IsNullOrEmpty(j.FileName) && !File.Exists(j.FileName))
                        lines.Add("TXT 缺失 · " + j.Book.Title);
                    if (!j.Legacy && j.Target != null)
                    {
                        var gaps = j.Missing();
                        if (gaps.Length > 0)
                            lines.Add(j.Book.Title + " · 缺失或异常 " + gaps.Length + " 章");
                    }
                }

                return "已检查 " + jobs.Count + " 本 · " + lines.Count + " 项提示\r\n" + String.Join("\r\n", lines);
            }))), LabelOf("迁移包包含当前程序、续传数据和书架登记的内部 TXT。外部文件请另存。", 570), Row(Btn("仅书架", 110, () => backup(0)), Btn("续传备份", 120, () => backup(1)), Btn("便携迁移包", 140, () => backup(2), true), Btn("复制诊断", 110, () => Clipboard.SetText(diagnostics))), Row(Btn("刷新", 85, report), Btn("打开数据目录", 138, () => OpenFolder("data")), Btn("清理旧临时文件", 150, () => run(() => "已清理 " + Portable.Clean() + " 个超过一天的网络临时文件。")), Btn("清理选中书缓存", 155, clear))));
            Colors(dialog, Ink.R > 150);
            dialog.Shown += delegate
            {
                report();
            };
            dialog.ShowDialog(this);
            RefreshLists();
        }
    }
}
