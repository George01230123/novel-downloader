using System;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Collections.Generic;

partial class Window
{
    readonly ComboBox theme = Combo("浅色", "深色", "跟随系统");
    const string LayoutFile = "data/window.v1";
    static bool DarkWindows()
    {
        try
        {
            return (int)Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0;
        }
        catch
        {
            return false;
        }
    }

    void Colors(Control root, bool dark)
    {
        var bg = dark ? Color.FromArgb(29, 38, 46) : Color.White;
        root.BackColor = bg;
        root.ForeColor = Ink;
        foreach (Control item in root.Controls)
        {
            if (item is Button)
            {
                bool key = item.BackColor == Teal;
                item.BackColor = key ? Teal : Soft;
                item.ForeColor = key ? Color.White : Ink;
            }
            else if (item is Panel)
                Colors(item, dark);
            else
            {
                item.BackColor = bg;
                item.ForeColor = Ink;
                var grid = item as Grid;
                if (grid != null)
                    foreach (ListViewItem row in grid.Items)
                        row.BackColor = row.Index % 2 == 0 ? bg : Grid.Alternate;
            }
        }
    }

    void ApplyColors()
    {
        var dark = theme.SelectedIndex == 1 || theme.SelectedIndex == 2 && DarkWindows();
        Ink = dark ? Color.FromArgb(229, 240, 245) : Color.FromArgb(25, 46, 60);
        Soft = dark ? Color.FromArgb(47, 69, 77) : Color.FromArgb(231, 242, 241);
        Grid.Alternate = dark ? Color.FromArgb(36, 48, 58) : Color.FromArgb(246, 249, 250);
        Colors(this, dark);
    }

    void Appearance()
    {
        theme.Width = 104;
        var cols = new[]
        {
            results,
            tasks,
            shelf
        }.SelectMany(g => g.Columns.Cast<ColumnHeader>()).ToArray();
        try
        {
            if (File.Exists(LayoutFile))
            {
                var a = File.ReadAllLines(LayoutFile).Select(int.Parse).ToArray();
                if (a.Length == 5 + cols.Length)
                {
                    if (a[0] >= 0 && a[0] <= 2)
                        theme.SelectedIndex = a[0];
                    var rect = new Rectangle(a[1], a[2], a[3], a[4]);
                    if (Screen.AllScreens.Any(s => s.WorkingArea.Contains(rect)) && rect.Width >= MinimumSize.Width && rect.Height >= MinimumSize.Height)
                    {
                        StartPosition = FormStartPosition.Manual;
                        Bounds = rect;
                    }

                    for (int i = 0; i < cols.Length; i++)
                        if (a[5 + i] >= 40 && a[5 + i] <= 1500)
                            cols[i].Width = a[5 + i];
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("窗口布局", ex);
        }

        ApplyColors();
        theme.SelectedIndexChanged += delegate
        {
            ApplyColors();
        };
        FormClosed += delegate
        {
            try
            {
                var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                Store.Atomic(LayoutFile, String.Join("\n", new[] { theme.SelectedIndex, r.X, r.Y, r.Width, r.Height }.Concat(cols.Select(c => c.Width))));
            }
            catch (Exception ex)
            {
                AppLog.Error("保存窗口布局", ex);
            }
        };
    }
}
