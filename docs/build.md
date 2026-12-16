# 构建与测试 · Build and test

在 Windows x64 的项目根目录运行以下命令。Use a clean checkout on Windows x64 with .NET Framework 4.8 and the Framework C# compiler.

```powershell
.\build.cmd
.\build.cmd test
.\test\Tests.exe
.\test\Tests.exe invalid-shelf
.\scripts\package.ps1 -LiteOnly -Smoke
```

Tests create isolated directories under test/runs. The smoke test opens and closes a window in a Chinese path containing spaces. Omit -Smoke on a headless runner. To repeat packaging, use a fresh -Output directory.

For both editions, put the [pinned upstream Windows binary](https://github.com/zhongbai2333/Tomato-Novel-Downloader/releases/tag/v2.4.15) and its [license](https://github.com/zhongbai2333/Tomato-Novel-Downloader/blob/v2.4.15/LICENSE) in fanqie-core as TomatoNovelDownloader.exe and LICENSE-upstream.txt. Use the original bytes. Run `./scripts/package.ps1 -Smoke -Output dist-full`. The script verifies both hashes and checks the archive file lists. Release files are uploaded separately after review.

发布完整版时按 NOTICE.md 的版本准备核心和原始许可，去掉 -LiteOnly。发布前检查双包校验值，勿提交 data、下载内容和运行日志。更换书源或网络环境后可单独运行 `test\Tests.exe ordinary` 与 `test\Tests.exe fan` 联网检查公开样本。后者需要核心。

## v2.2.0 验证范围 · Coverage

Windows x64 local build, offline and corruption recovery checks, two-chapter online samples for both sources, synthetic backup restoration and both launch tests. Separate hardware, clean OS images, USB file systems, full disks, sudden power loss and long downloads remain unverified.

## v2.3.0

Local checks included a synthetic 5,000-chapter archive, byte-identical TXT export, backup restoration, missing TXT handling, tamper detection, mixed batch results, and two public-domain chapter samples per source. Physical USB media, power loss and full disks remain untested.
