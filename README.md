# 小说下载器 · Novel Downloader

> **v3.0 独立便携版本已归档：** 下载见 [v3.0.0 Release](https://github.com/George01230123/novel-downloader/releases/tag/v3.0.0)，源码见 [versions/v3.0](versions/v3.0)。保留原验收构建，“稳定候选版”为其原始窗口/文件名。根目录继续保留 v2.3 开发线；两者功能和缓存格式不同，请使用独立目录，不覆盖旧书架或 v2.3 压缩归档。以下根目录说明仍针对 v2.3。

我想要的下载器很简单。搜到书，挑几章，存成一个能直接打开的 TXT。换电脑时，把文件夹一起拷走，没下完的书还能接着下。

[下载 Windows 版](https://github.com/George01230123/novel-downloader/releases/latest) · [English](#english) · [反馈问题](https://github.com/George01230123/novel-downloader/issues)

## 选哪个包？

| 下载文件名里找 | 支持的书源 | 适合谁 |
| --- | --- | --- |
| **Portable** | 笔尖中文、番茄小说 | 拿不准就选这个。番茄组件已经放好了，用到时才会启动。 |
| **Lite** | 笔尖中文 | 只用笔尖中文，想少带点东西。 |

两个版本都能续传、追更、校验缓存和备份。Lite 里原有的番茄书架记录会保留。

![Lite 版书架，使用示例数据 / Lite bookshelf with sample entries](https://raw.githubusercontent.com/George01230123/novel-downloader/main/docs/shelf.png)

## 这次更新了什么？

在书架按 **F5** 批量检查，**Esc** 停止。勾选“仅有更新”只影响列表显示，“下载全部新增”会处理整个书架里查到更新的书。右键可跳过某本书，或重新关联内容没改过的 TXT。

新任务可以自选命名方式和分类目录。搜索框支持一次粘贴最多 20 条书籍链接，每行一条。按 **Ctrl + F** 聚焦搜索或筛选。右上角可以选深色模式。

拷贝大书库前，可以选中已完成的书，点 **存储与迁移 → 归档选中书**。校验通过后，章节散文件会合并为一个 ZIP，摘要另存。新章节可以继续下载。旧版读不了新归档，请保留原始备份。

新版迁移和续传 ZIP 会逐项校验。用“恢复到新目录”选择自己可信的备份，确认后会在指定位置新建文件夹。缺失或外部 TXT 会列出。旧 ZIP 请手动解压。跨版本升级请在新目录使用旧数据副本，别用旧迁移包覆盖新程序。

## 第一次用

1. 在 Releases 的 Assets 里选带 Windows-x64 的 ZIP，完整解压到能写入的目录。双击 `小说下载器.exe`。
2. 选书源，输入书名或书籍链接，双击结果看目录。想先试试的话，勾选“指定范围”，下两章就够了。
3. 在“下载任务”里打开 TXT。默认保存在旁边的 `下载` 文件夹，编码为 UTF-8 BOM。手动改过的 TXT 会保留，更新时另存一份。

读连载的话，在“我的书架”点“检查更新”。这一步只看目录，想接着下再点“下载新增”。中途要走，点“停止并保留”，等任务停下来再退出。

适用于 Windows 10 1903+ / 11 x64，使用系统的 .NET Framework 4.8。无需安装 Python、Java 或 .NET SDK。网络请求优先使用系统 curl，部分请求可回退到 .NET。搜索和下载需要联网，书源可能变动。程序未签名。

## 换电脑时怎么带走？

最简单的办法是退出程序，把整个文件夹复制过去。自己建的 `藏书\科幻` 这类子目录也会跟着走。保存在别处的 TXT 要单独复制，旧的绝对路径在使用前会请你确认。

也可以打开 **我的书架 → 存储与迁移**。

| 选项 | 带走什么 | 到新电脑后 |
| --- | --- | --- |
| 仅书架 | 书目和范围、进度记录 | 用“导入旧书架”读 JSON。只导入书目信息，需重新选范围。 |
| 续传备份 | 书架、设置、章节缓存、番茄数据和恢复文件 | 将 ZIP 解压进一份全新解压的对应版本旁，让 data 与 EXE 同级。TXT 另带。 |
| 便携迁移包 | 续传备份、当前程序和书架登记的内部 TXT | 解压到空目录，双击运行。 |

迁移包不会收集已移出书架的文件、旧的另存副本或外部 TXT。想全部带走，请复制整个文件夹和外部书库。先在新位置核对好，再处理旧副本。备份含私人数据，请勿上传到 Issues。

**从 1.x 升级**时先解压到新目录。用“导入旧书架”选择旧版 `书架.json` 的副本。旧缓存、任务进度和路径不会导入。2.x 用户请先备份，在新目录用数据副本试用。

缺章时先点“校验缓存”，再用“继续 / 重试”修复。校验只能发现本地文件变化。清理已导出章节的缓存会保留 TXT，以后追更可能需要重新下载。别直接删 `data`，书架也在里面。

## English

I wanted to save a few chapters as plain text and pick up where I left off on another PC. The app keeps its bookshelf next to the executable, so moving it can be as simple as copying a folder.

[Download for Windows](https://github.com/George01230123/novel-downloader/releases/latest) · [Report an issue](https://github.com/George01230123/novel-downloader/issues)

**Portable** includes Bijian Chinese and Fanqie. **Lite** is the smaller, Bijian-only build. Both have the same bookshelf, resume and backup tools. The interface is in Chinese.

1. Extract the entire Windows x64 ZIP to a writable folder and open `小说下载器.exe`. Windows 10 1903+ or 11 x64 with .NET Framework 4.8 is required. No developer tools are needed. The builds are unsigned.
2. Choose a source, search by title or paste a supported book link. Double-click a result to see its chapters. Choose a range with **指定范围**, then click **加入下载**. Look in `下载` for a UTF-8 TXT file.
3. To pause, click **停止并保留** and wait for the task to stop. Resume with **继续 / 重试**. On the bookshelf, **检查更新** checks the chapter list and **下载新增** fetches new chapters.

Press **F5** on the shelf to check all eligible books and **Esc** to stop. The update filter only affects the list. **下载全部新增** queues all detected updates. Right-click a book to skip it or reconnect an unchanged TXT. You can also choose a filename pattern, folder grouping and dark mode.

To reduce file count, select a finished book and use **存储与迁移 → 归档选中书**. Keep your old backup since older builds cannot read archived chapters. **恢复到新目录** verifies v2.3 backup files and restores them into a new folder. Only open backups you trust. Extract older ZIPs manually.

**Moving to another PC?** Close the app and copy the folder, including `data`. Copy external files separately. Under **我的书架 → 存储与迁移**, choose **便携迁移包** for a ZIP with the app, resume data and current in-folder TXT files tracked by the shelf. Extract into an empty folder. Older copies and removed books are excluded.

**续传备份** saves resume data only. Extract it beside a fresh copy of the app. **仅书架** exports a reading list. Importing it or a v1 bookshelf via **导入旧书架** brings back book details only. Back up your files before upgrading. Keep backups and reading history private.

Search and downloads need internet access. Sources may change. Local checksums detect damaged cache files but cannot verify the original text.

## 开发与许可 · Development and license

Windows 上运行 `build.cmd` 生成 `app\NovelLite.exe`。运行 `build.cmd test` 编译测试，再运行 `test\Tests.exe` 和 `test\Tests.exe invalid-shelf`。测试使用独立目录。

Run `build.cmd` on Windows with the .NET Framework C# compiler. Use `./scripts/package.ps1 -LiteOnly` in PowerShell to build, test and package Lite. See [build notes](https://github.com/George01230123/novel-downloader/blob/main/docs/build.md) for Portable.

仅下载有权保存的内容。请遵守来源站点的使用规则。项目不提供小说正文，不支持登录或付费内容。

Only download material you have permission to save. Respect each source’s terms. No books are bundled. See [LICENSE](LICENSE) and [NOTICE](NOTICE.md) for the app and the separate Fanqie component.
