# PDF 批量解密 · PDF Batch Unlock

一个 Windows 桌面小工具。复习时，同一门课的多份 PDF 往往共用一个打开密码。把它们拖进窗口，输入一次已知密码，就能批量保存免密码副本。文件处理在本机完成。

**[从点击按钮到保存文件，分块读懂 C# 源码](walkthrough.md)** · [查看完整源码](PdfBatchUnlock.cs)

## 使用

1. 运行 `dist\PdfBatchUnlock.exe`，拖入 PDF 或文件夹。文件夹只读取当前层。
2. 输入这批文件共用的打开密码。默认输出到第一份文件旁的「免密码副本」，也可以更改位置。
3. 点击「开始解密」。完成后点击「打开文件夹」查看结果。

| 遇到的情况 | 程序的处理 |
| --- | --- |
| 密码正确，副本可免密打开且页数一致 | 保存到输出目录，保留原件 |
| 目标文件名已存在 | 自动尝试 `讲义 (2).pdf`、`讲义 (3).pdf` 等 |
| 文件未加密 | 跳过 |
| 密码错误、文件损坏或加密文件带有数字签名 | 在对应行报告失败，继续处理下一份 |

只处理有权解密的文档。工具需要已知密码。副本验证覆盖加密状态和页数，复杂表单、注释等内容请对照原件检查。

## 从源码构建

在 64 位 Windows 上使用 PowerShell 7 和 .NET Framework 4.8 的 C# 编译器。在项目根目录运行以下命令。

```powershell
pwsh -NoProfile -File .\build.ps1
.\dist\PdfBatchUnlock.exe
```

首次构建从 PyPI 下载固定版本的 Windows x64 包，核对 SHA-256，提取 PDFium 和第三方许可，再调用系统的 `csc.exe`。后续构建优先使用已校验的缓存。无需安装 Python。移动程序时请保留整个 `dist` 文件夹。

## 代码结构

| 文件 | 适合从哪里开始读 |
| --- | --- |
| [PdfBatchUnlock.cs](PdfBatchUnlock.cs) | 从文件末尾的 `Main` 进入窗口，沿 `RunBatch → Pdf.Export` 跟踪一次操作 |
| [walkthrough.md](walkthrough.md) | 用三份文件推演循环、异常和回调，有练习及答案 |
| [build.ps1](build.ps1) | 下载依赖、校验文件和编译程序 |

界面使用 C# 与 Windows Forms。PDF 读写由 PDFium 完成，使用 [pypdfium2 5.13.0](https://pypi.org/project/pypdfium2/5.13.0/) 提供的 Windows x64 二进制文件。构建脚本会把对应的第三方许可放进 `dist/licenses`。
