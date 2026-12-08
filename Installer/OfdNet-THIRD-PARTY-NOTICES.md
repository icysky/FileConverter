# 第三方组件与许可证声明

本项目（ofdrwNet）自身以 **Apache License 2.0** 发布，全文见 [LICENSE](LICENSE)。

本项目是 [ofdrw](https://gitee.com/ofdrw/ofdrw)（Apache License 2.0）的 .NET 移植。
上游归属声明与修改说明见 [NOTICE](NOTICE)。迁移基线为上游 **2.5.3**；上游 Java 源码
**不随本仓库分发**，如需核对请自行从上游仓库获取。

以下组件随源码或二进制产物分发，各自保留原许可证。分发本项目的源码包、NuGet 包或
安装包时，必须同时附上对应的许可证全文与版权声明。

## 运行时依赖

| 组件 | 版本 | 许可证 | 用途 | 许可证全文 |
|---|---|---|---|---|
| BouncyCastle.Cryptography | 2.7.0 | MIT | SM2/SM3、X.509、PKCS#10/#12、CMS/GB/T 35275 | `THIRD-PARTY-LICENSES/BouncyCastle-Cryptography-LICENSE.md` |
| SkiaSharp | 3.119.0 | MIT | 字体度量（`Ofd.Font`） | `THIRD-PARTY-LICENSES/SkiaSharp-LICENSE.txt` |
| SkiaSharp.NativeAssets.Win32 | 3.119.0 | MIT（含 Skia 及其他原生依赖，见随包声明） | Windows 原生二进制 | `THIRD-PARTY-LICENSES/SkiaSharp-THIRD-PARTY-NOTICES.txt` |
| JBig2Decoder.NETStandard | 1.5.2 | MIT（NuGet 元数据）；原始 JPedal 实现为 BSD-3-Clause | JBIG2 解码（`Ofd.Reader.Tools.ImageUtils.ReadJb2`） | `THIRD-PARTY-LICENSES/JBig2Decoder-LICENSE.txt` |
| PDFsharp | 6.2.4 | MIT | OFD→PDF 矢量输出（`Ofd.Conversion.Pdf`） | `THIRD-PARTY-LICENSES/PDFsharp-LICENSE.txt` |
| PdfPig | 0.1.15 | Apache License 2.0 | PDF→OFD 解析（`Ofd.Conversion.Pdf`） | `THIRD-PARTY-LICENSES/PdfPig-LICENSE.txt` |
| Microsoft.Extensions.Logging.Abstractions | 8.0.3 | MIT | PDFsharp 依赖 | 见 NuGet 包内声明 |
| System.Security.Cryptography.Pkcs | 8.0.1 | MIT | PDFsharp 依赖 | 见 NuGet 包内声明 |

> PDFsharp 6.2.4 为 Core build（无 Windows GDI 依赖，原生 `net10.0` 目标），
> 项目地址 <https://github.com/empira/PDFsharp>。它只用于写出 PDF，不承担 OFD 解析。
> PdfPig 0.1.15 为纯托管 PDF 解析库（`net8.0` 目标可在 .NET 10 上运行），
> 项目地址 <https://github.com/UglyToad/PdfPig>；其 NuGet 包对 `net8.0` 无额外依赖。

> JBig2Decoder.NETStandard 为独立 .NET 移植（作者 nicholsab，项目地址
> <https://github.com/nicholsab/JBig2Decoder.NETStandard>），无其他依赖。
> 其 NuGet 元数据声明 MIT，源码 LICENSE 同时保留原始 JPedal JBig2Decoder 的
> BSD-3-Clause 条款；再分发时需同时保留该许可证全文与版权声明。

> SkiaSharp 的 NuGet 包内含原生 Skia 及其第三方依赖，`SkiaSharp-THIRD-PARTY-NOTICES.txt`
> 为官方随包声明（约 140 KB），发布二进制时必须一并保留。

## 内置字体

### Noto Serif SC（Regular / Bold）

- 文件：`src/Ofd.Font/Assets/NotoSerif/NotoSerifSC-Regular.ttf`、`NotoSerifSC-Bold.ttf`
- 版权：Copyright © 2017-2023 Adobe (http://www.adobe.com/)
- 许可证：SIL Open Font License 1.1，全文见 `src/Ofd.Font/Assets/NotoSerif/OFL.txt`
- 允许随软件打包、嵌入和再分发；字体本身不得单独售卖；不得使用保留字体名发布修改版。

### FangSong_GB2312（不得公开分发）

- 文件：`src/Ofd.Font/Assets/FangSong/FangSong_GB2312.ttf`
- 字体内嵌声明：`(C) Copyright GreatWall Computer Co. 1994`，
  `Trademark of GreatWall Co., Beijing`
- **该字体为商业字体，未附带任何再分发许可。** 不得提交到公开 GitHub 仓库，
  不得放入 NuGet 包、安装包或对外交付物。
- **当前状态：已从 Git 索引移除**（`git rm --cached`），本地文件不会被删除，
  可用于本地构建与测试；`.gitignore` 已忽略 `src/Ofd.Font/Assets/FangSong/*.ttf`，
  防止误提交。
- 需要该字体的使用者请自行获取已授权副本，说明见
  [src/Ofd.Font/Assets/FangSong/README.md](src/Ofd.Font/Assets/FangSong/README.md)。

移除后的替代方案（任选其一）：

1. 使用者自备已授权的仿宋字体，放到 `Assets/FangSong/`（本地开发推荐）；
2. 改用可自由分发的仿宋字体（如 FandolFang，需遵守其 GPL + 字体例外条款），
   并同步调整 `Ofd.Font/BuiltinFonts.cs` 与相关 golden 基线；
3. 仅使用已内置的 Noto Serif SC（OFL）。

字体缺失时 `BuiltinFonts.FangSong()` 返回 `null`，排版会回退到系统仿宋/宋体；
依赖内置仿宋的测试需要相应跳过或改用其他字体。

## 测试与开发依赖（不随产品分发）

| 组件 | 版本 | 许可证 |
|---|---|---|
| Microsoft.NET.Test.Sdk | 17.12.0 | MIT |
| xunit | 2.9.2 | Apache License 2.0 |
| xunit.runner.visualstudio | 3.0.2 | Apache License 2.0 |

## 测试数据

`tests/Ofd.Tests/TestData/` 下的 `real-*.ofd`、`java-*.ofd` 等样本来自 ofdrw
测试资源（Apache License 2.0），仅用于兼容性与结构对拍测试。
`jbig2-example.jb2` 来自 JBig2Decoder.NETStandard 测试资源（MIT/BSD-3-Clause），
仅用于 JBIG2 解码回归测试。
`TestData/pdf/` 下的 `helloworld.pdf`、`chineseDir.pdf`、`path_unstd.pdf` 取自
ofdrw-converter 测试资源（Apache License 2.0），仅用于 PDF→OFD 导入回归测试。
样本中可能嵌入第三方字体或印章图片，对外再分发前请自行确认其权利状态。

## 商标

`OFDRW`、`ofdrw` 为上游项目名称；本项目仅以“ofdrw 的 .NET 移植”方式描述来源，
不使用其名称暗示官方认可或背书。Apache License 2.0 第 6 条不授予商标许可。
