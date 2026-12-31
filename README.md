# TarStamp

在 Windows 上把文件夹打成一个带时间戳的 TAR 文件，保存到原文件夹旁边。默认写完就回读校验，也能在另一台电脑上单独检查归档。全程在本机运行，无压缩、无上传。

**[下载 TarStamp.exe](https://github.com/ishtli/TarStamp/releases/latest/download/TarStamp.exe)**　·　[查看版本与校验值](https://github.com/ishtli/TarStamp/releases/latest)

Windows 10/11，目标运行环境为 .NET Framework 4.8。单文件程序，下载后直接运行。程序未做代码签名。

![TarStamp 打包界面](docs/window.png)

## 打包和复查

1. 打开程序，拖入一个文件夹，也可以点击「选择文件夹」。将文件夹拖到程序图标上也会预选路径。
2. 保持「打包后自动校验」勾选，点击「开始打包」。例如选中 `D:\资料\课程讲义`，就会在 `D:\资料` 下生成 `课程讲义_20261231-235959.tar`。时间取自点击打包时的本地时钟。遇到同名文件自动追加 `-02`、`-03` 等编号。
3. 完成后点击「打开所在位置」。把包复制到另一块盘后，拖入 TarStamp 或选择「校验已有包」，点击「开始校验」。这一步只读归档，不需要源目录，也不需要解压。
4. 需要节省时间时可取消自动校验。归档仍内嵌校验值，完成后界面会标明「未回读」。建议在删除源文件前对另一个盘上的副本再做一次校验。

## 校验范围

| 操作 | 检查内容 |
|---|---|
| 打包 | 扫描文件和空目录，估算空间，顺序写入 TAR，同时计算整包校验值。写入结束时核对长度。 |
| 默认自动校验 | 回读 TAR，对照本次扫描和读取的结果，核对路径、头部、字节数、每个文件的 SHA-256、结束标记和整包校验值。最后复查源目录的文件清单、大小和文件修改时间。 |
| 快速打包 | 省去回读和最后一次源目录复查。 |
| 校验已有包 | 重新计算整包校验值并比对，检测内容变动、截断和多余数据。只适用于带 TarStamp 标记的原始 TAR。 |

校验用于发现复制或存储错误。校验值跟文件一起保存，不能证明发布者身份。整个包未加密，持有文件的人可以读取内容。

## 解压

将归档解到空目录即可取回原文件夹。解压不依赖 TarStamp。示例使用 Windows PowerShell 和系统的 `tar.exe`。

```powershell
New-Item -ItemType Directory -Path .\Restored
tar.exe -xf '.\课程讲义_20261231-235959.tar' -C .\Restored
```

文件名采用 UTF-8。测试中，部分 Windows 环境的 `tar.exe` 会跳过含表情符号的文件名并报错。出现这类提示时，请换一个空目录，在支持 `System.Formats.Tar` 的 PowerShell 7 环境中使用下面的方式。只解压来源可信的归档。

```powershell
$archive = (Get-Item -LiteralPath '.\课程讲义_20261231-235959.tar').FullName
$target = (New-Item -ItemType Directory -Path .\RestoredUnicode).FullName
[System.Formats.Tar.TarFile]::ExtractToDirectory($archive, $target, $false)
```

## 保存范围和失败处理

- 每次选择一个普通文件夹，输出目录固定为其父目录。盘符根目录不适用。请先留出接近源文件总大小及 TAR 头部、填充所需的空间。
- 保留文件名、相对路径、最后修改时间、文件内容及空目录。隐藏文件、`.git` 和被忽略的文件也会打包。分享归档前请检查隐私内容。
- 文件夹应保持静止。数据库、虚拟机等需要一致性快照的应用请先停写。自动校验可以发现常见的并发变更，无法提供磁盘快照。
- 遇到无法读取的文件、符号链接、目录联接点或其他重解析点时会中止并给出提示。硬链接按各个路径保存普通文件。Windows ACL、备用数据流及特殊文件属性不在归档范围内。
- 先写入同一目录下唯一的 `.tarstamp-*.partial`，完成指定步骤才改名。正常取消或失败时清理临时文件。断电、强制结束进程等可能留下半成品。
- 同一块盘上的包仍会受到这块盘损坏的影响。重要资料请另存一份。

## 命令行

```powershell
.\TarStamp.exe pack 'D:\资料\课程讲义' | Out-Host
.\TarStamp.exe pack 'D:\资料\课程讲义' --fast | Out-Host
.\TarStamp.exe verify 'D:\资料\课程讲义_20261231-235959.tar' | Out-Host
$LASTEXITCODE
```

在 PowerShell 中通过管道等待图形程序退出。退出码 `0` 表示所选操作成功，`1` 表示打包或校验失败，`2` 表示参数有误。

## 构建和测试

在有 .NET Framework 4.8 编译器的 Windows 电脑上，进入源码根目录后执行以下命令。构建不需要下载 NuGet 依赖。可选的集成测试使用 Python 3.10 或更高版本及 Windows 的 `tar.exe`，只在临时目录中生成样例。

```powershell
.\build.ps1
python .\tests\test_archive.py
```

可执行文件生成在 `build\TarStamp.exe`。测试包括跨解包器核对、Unicode 和长路径、空目录、重复打包、独占文件、损坏及截断检测。

## 归档格式

使用 TAR 的 [PAX 扩展头](https://www.man7.org/linux/man-pages/man1/pax.1p.html)。根目录条目的 `comment` 记录为 `TarStamp-v1 SHA256=` 加 64 位小写十六进制值。计算时把这 64 个字符替换为 ASCII 数字 `0`，对整个文件做 SHA-256，最后写回计算结果。解包时无需生成额外的清单文件。普通工具对最终 TAR 直接计算出的 SHA-256 与此内嵌值不同。
