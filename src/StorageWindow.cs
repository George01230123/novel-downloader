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
            ClientSize = new Size(580, 420),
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
                        Portable.Backup(path, jobs, mode);
                        return "已保存到 " + path + "\r\n备份包含私人信息，请妥善保管。";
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
                        return "已清理本次范围的章节缓存，原 TXT 已保留。";
                    });
            };
            dialog.Controls.Add(Stack(summary, LabelOf("迁移包包含当前程序、续传数据和书架登记的内部 TXT。外部文件请另存。", 570), Row(Btn("仅书架", 110, () => backup(0)), Btn("续传备份", 120, () => backup(1)), Btn("便携迁移包", 140, () => backup(2), true), Btn("复制诊断", 110, () => Clipboard.SetText(diagnostics))), Row(Btn("刷新", 85, report), Btn("打开数据目录", 138, () => OpenFolder("data")), Btn("清理旧临时文件", 150, () => run(() => "已清理 " + Portable.Clean() + " 个超过一天的网络临时文件。")), Btn("清理选中书缓存", 155, clear))));
            dialog.Shown += delegate
            {
                report();
            };
            dialog.ShowDialog(this);
            RefreshLists();
        }
    }
}
