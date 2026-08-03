# 纸匠 PaperCraft

纸匠是一款面向 Windows 的本地图片 / PDF 排版打印工具。

它把素材导入、等分排版、真实纸张预览、OCR 识别、AI 报销条目整理和打印集中在一条简洁工作流中，适合票据、证件、二维码、标签及日常办公资料。

![纸匠 PaperCraft v0.1.0 主界面](docs/images/papercraft-main-v0.1.0.png)

## 主要特性

- 支持 JPG、PNG、WebP、BMP、TIFF、剪贴板图片和按页导入 PDF。
- 支持 A4、A5、自定义毫米纸张、横竖方向、页边距和槽间距。
- 可从纸张上、下、左、右增减槽位，已有素材按原顺序紧凑重排。
- 可拖动编辑区的黑色分隔线，单独调整当前页相邻槽位的比例。
- 可拖动所选槽位的四条裁切虚线，非破坏性去除图片无用边缘；辅助线不会进入打印、PDF 或 OCR。
- 图片默认完整等比显示且不裁切，也支持填满裁切、源 DPI 和左右旋转。
- 支持拖入、粘贴、连续双击重复放置同一素材、拖动换位、页面插入 / 删除 / 移动、撤销与重做。
- 双击槽位分隔线可恢复等分，双击裁切虚线可恢复完整图片。
- 素材卡片可仅从工程移除，或通过内联二次确认将原文件移入 Windows 回收站；PDF 会按同一源文件处理全部页面。
- 素材可直接打开源文件对应的 Windows Shell 原生右键菜单。
- 使用版本化 `.pcraft` 工程保存版式、素材副本、OCR 文本和 AI 输出。
- 动态读取 Windows 打印驱动的纸张与双面能力，记住上次打印机，默认单面。
- 支持 Windows 本地 OCR、腾讯云票据 OCR 与高精度通用 OCR。
- 支持 Anthropic Messages、OpenAI Chat Completions、OpenAI Responses 及兼容服务。
- 可将 OCR 内容整理为可编辑、可复制的报销文本。
- 可从 OCR/AI 结果生成报销条目，独立编号，套打预印报销单，并将证据图片按编号归档到本地台账。
- 报销管理按整张报销单展示（每单 1–5 项）：可按编号、日期、费用内容和本单金额搜索；双击即可在当前窗口编辑整单明细，重打、标记“已报销”和“已销账”都会作用于整单，不创建新条目；支持确认后的硬删除，编号序列不会回退。
- AI 生成完成后会自动整理到报销草稿；只有手动修改 OCR/AI 文本后，才需要点击“重新整理”。
- 历史 Excel 可通过迁移工具导入为独立 `history.json` 查重索引；原 Excel 只读不改，迁移前会自动备份当前台账并输出审计报告。
- 报销单套打使用空白单据上的可拖动内容格定位字段，再以 1–6 / A–F 正交格网分别校准横、纵打印偏差；不引入旋转或斜切。
- 出具报销单前会按本地台账查重，拦截确定重复或高度疑似重复的报销条目。
- 打印任务成功提交后，可选择将符合条件的源文件移入 Windows 回收站。

## 下载与使用

1. 从 [Releases](https://github.com/aiy365/PaperCraft/releases/latest) 下载 `PaperCraft-win-x64-*.zip`。
2. 解压到任意本地目录。
3. 运行 `PaperCraft.exe`。
4. 导入图片或 PDF，调整纸张、方向和槽位。
5. 按需识别、整理并选择打印机提交任务。

程序为自包含便携版，目标电脑不需要另行安装 .NET Runtime。

如需使用腾讯云 OCR 或 AI，请先在“连接设置”中填写自己的连接信息并运行测试。发布包不包含作者或用户的任何连接配置。

历史台账迁移完成后，查重索引位于 `C:\证件\纸匠报销归档\history.json`。它只用于识别过去已经报销的交易，不占用纸匠新的 `n` 编号；低置信度历史条目只会产生提示，不会静默阻止报销。

> 当前版本尚未进行商业代码签名，Windows 可能显示 SmartScreen 提示。请只从本仓库 Releases 下载，并核对 Release 中的 SHA-256。

## 隐私与安全

- 工程、缓存和设置默认保存在本机。
- OCR 与 AI 仅在用户主动点击识别或连接测试时调用。
- API Key 和腾讯云凭据使用 Windows DPAPI 按当前用户加密。
- 日志不默认记录票据正文，也不保存明文密钥。
- 源文件回收仅在整个打印任务成功提交 Windows 队列后执行。
- 网络路径、部分打印的 PDF 或不支持回收站的文件不会退化为永久删除。
- 仓库忽略 `.pcraft`、`settings.json`、`.env`、恢复文件、日志和发布产物。
- 打包脚本发现设置、工程、源码、日志或密钥文件类型时会直接终止。

## 系统要求

- Windows 10 22H2 或 Windows 11（x64）
- x64 处理器
- 已正确安装的 Windows 打印机驱动
- 云端 OCR / AI 功能需要网络连接及相应服务商账户

## 从源码构建

需要 Windows 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
dotnet restore PaperCraft.slnx
dotnet build PaperCraft.slnx -c Release --no-restore
dotnet test PaperCraft.slnx -c Release --no-build --no-restore
```

生成 Windows x64 自包含便携包：

```powershell
.\scripts\package-portable.ps1 -Version 0.2.1
```

解决方案保持三层：

- `src/PaperCraft.App`：WPF 界面与 Windows、OCR、AI、打印适配。
- `src/PaperCraft.Core`：毫米布局、分页、工程包和源文件处理规则。
- `tests/PaperCraft.Tests`：布局、渲染、打印票据、OCR、AI 与编辑流程测试。

## 已知边界

- 目前仅支持 Windows x64。
- 不支持加密 PDF、云同步或自动提交财务系统。
- 双面方式、纸张能力和最终输出取决于打印机驱动。
- 单色打印机使用半色调网点表现灰阶；出现粗网纹时，可从打印区打开原生驱动设置并尝试系统半色调。
- 云端 OCR / AI 费用由使用者配置的服务商账户承担。
- “已提交 Windows 打印队列”不等于打印机已经物理出纸。

## 鸣谢

纸匠的产品灵感之一来自 [发票闪印 PrintPDF](https://printpdf.github.io/)。在开发纸匠之前，作者长期使用 PrintPDF 处理日常发票打印；它对真实办公痛点的专注和便捷体验，为作者的实际工作带来了许多帮助，也启发了纸匠继续探索更通用的图片 / PDF 排版与打印工作流。在此向 PrintPDF 的开发者致以诚挚感谢。

纸匠选择开源发布，并非意在取代已有工具，而是希望从真实工作场景出发，多提供一种解决问题的思路，也期待这些探索能给有相似需求的使用者和开发者带来一点启发。

## 许可证

本项目使用 [MIT License](LICENSE)。
