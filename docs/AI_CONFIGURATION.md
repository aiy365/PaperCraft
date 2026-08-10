# PaperCraft AI / OCR 配置与调试指南

PaperCraft 不绑定、代售或转售任何 OCR / AI 服务，也没有会员、积分、接口抽成或隐藏收费。图片排版和打印不需要配置 AI；智能功能由使用者自行选择本地或云端服务，第三方产生的费用只与对应服务商有关。

这份说明也面向 Codex 等 AI 助手。你可以在 PaperCraft 的“设置 → AI 配置”点击“复制脱敏配置”，把摘要粘贴给 AI，让它帮助核对协议、地址、模型能力和测试顺序。摘要不会包含 API Key、腾讯云密钥、票据正文或真实账套路径。

## 先选对工作链路

| 你点击的功能 | 实际链路 | 对模型的要求 |
| --- | --- | --- |
| 生成报销明细 | 槽位可见图片 → 图片整理主用（失败后才用备用）→ PaperCraft JSON | 两个角色都必须明确支持图片输入与结构化 JSON |
| OCR 整理 | 已有 OCR 文字 → OCR 文字整理 → PaperCraft JSON | 纯文本模型即可，不需要视觉能力 |
| 仅 OCR | “仅 OCR”连接；留空时使用传统 OCR | AI 连接必须支持图片；传统 OCR 使用 Windows 或腾讯云配置 |

“接口兼容 OpenAI 或 Anthropic”只说明请求格式兼容，不代表模型一定能看图片。必须以服务商当前官方文档中该模型、该端点的能力为准。

PaperCraft 不再根据模型名称猜测能力。每个 AI 连接都必须显式勾选“支持图片输入”；没有声明的连接仍可整理 OCR 文字，但“生成报销明细”和视觉 OCR 会在请求发出前阻止它上传图片。这个勾选代表使用者已经核对官方文档并完成读图测试，不是 PaperCraft 对第三方模型的永久保证。

### 关于 MiniMax Anthropic 兼容接口

MiniMax 当前官方 Anthropic 兼容接口文档明确将 `image` 和 `document` 输入列为不支持。因此它可以在“OCR 整理”中处理已经识别出的文字，但不应作为“生成报销明细”的直接读图主用 / 备用连接，也不应标记为视觉 OCR。模型名称同样应以控制台和当前官方模型列表为准，不要仅凭旧预设猜测。

## 连接与任务是两件事

- “连接列表”只保存服务商、协议、Base URL、模型、Key 和能力声明；一个连接可以被多个任务复用。
- “按任务选择连接”决定各按钮实际调用谁。先建立连接，再分配任务，不要把“主用”写进连接名称。
- 图片整理主用、图片整理备用和仅 OCR 的下拉框只显示已勾选“支持图片输入”的连接。
- OCR 文字整理可以选择任意连接；选择 MiniMax 等纯文本模型不会把图片发送给它。
- 仅 OCR 留空表示使用“传统 OCR”页里选中的 Windows / 腾讯云 OCR，并不是功能失效。

## 推荐组合

### 方案 A：视觉模型直接整理

- 图片整理主用：推荐 `qwen3.7-plus` 等明确支持图片输入和结构化输出的视觉模型。
- 图片整理备用：可使用 `qwen3.6-flash` 等成本更低的视觉模型。
- 仅 OCR：可选；选择视觉 OCR 模型，或留空改用传统 OCR。
- OCR 文字整理：可使用 MiniMax 等稳定文本模型。
- 适合手机付款页、订单详情、截图和多槽位去重。

截至本文更新时，阿里云公开视觉模型表明确列出 `qwen3.7-plus`、`qwen3.6-plus`、`qwen3.6-flash` 和 Qwen3-VL 系列。不要把名称相近但未列入视觉模型表的模型（例如公开资料无法确认的 `qwen3.7-flash`）直接标记为支持图片；专属 MaaS 别名也必须以对应工作空间的模型卡和实测为准。

### 方案 B：OCR 后交给文本模型整理

- 传统 OCR：腾讯云高精度通用 OCR、票据 OCR，或 Windows 本地 OCR。
- AI：MiniMax 等可靠文本模型。
- 操作：先点“仅 OCR”，人工检查文字，再点“OCR 整理”。
- 优点是每一步都可核对；缺点是需要两步，OCR 漏字会传递到整理结果。

### 方案 C：完全本地

- Windows 本地 OCR。
- 本机或局域网 OpenAI 兼容模型，可不填 Key（仅当服务端确实不校验）。
- 不向公网发送票据，但识别质量取决于本地语言包和模型。

## AI 配置字段

| 字段 | 怎样填写 | 常见错误 |
| --- | --- | --- |
| 名称 | 便于自己识别，例如“Qwen 视觉主用” | 把模型名和用途混在一起，之后难以判断角色 |
| 协议 | 按服务商文档选择 Anthropic Messages、OpenAI Chat Completions 或 OpenAI Responses | 只看品牌，不看实际端点协议 |
| Base URL | 填服务根路径；PaperCraft 会按协议补 `/v1/messages`、`/chat/completions` 或 `/responses` | 把完整接口重复填写两次，或漏掉服务商要求的版本路径 |
| 模型 | 填控制台显示的精确模型 ID | 使用宣传名称、旧型号或自己猜出的名称 |
| 输入能力 | 仅在官方文档明确支持图片，并完成读图测试后勾选 | 因为端点“兼容 OpenAI / Anthropic”就勾选 |
| 结构化输出 | Qwen 等兼容接口通常选 `JSON Object`；OpenAI / Claude 直连且明确支持严格 Schema 时选 `JSON Schema`；不支持传输层约束时选“仅提示词约束” | 向不支持 Schema 的兼容端点强行发送严格参数，导致 400 |
| API Key | 在 PaperCraft 内填写；保存后由 Windows DPAPI 按当前用户加密 | 把 Key 粘贴到聊天、截图、Issue 或 Git 仓库 |
| 超时 | 建议从 90 秒开始；大图或推理模型可适当增加 | 太短导致图片上传后还未返回就超时 |
| 温度 | 报销整理建议 `0` | 较高温度会增加字段格式漂移 |
| 输出长度 | 建议至少 4096 Token | 多张凭证时过短造成 JSON 截断 |
| 默认提示词 | 优先保留 PaperCraft JSON v2 协议；自定义时必须保留必填字段和纯 JSON 约束 | 让模型输出 Markdown、解释文字或不兼容字段 |

## PaperCraft JSON 协议

根元素必须是含 `entries` 数组的 JSON 对象：

```json
{
  "entries": [
    {
      "date": "260725",
      "summary": "ChatGPT Plus 成品号 260725",
      "amount": 16.23,
      "source": "第 2 页 · 槽位 1",
      "attachments": 1,
      "paymentTime": "2026-07-25 16:55:33",
      "merchant": "商户名称",
      "orderNumber": "订单号"
    }
  ]
}
```

PaperCraft 会再次校验 JSON，而不是直接信任模型：

- `date` 必须能规范成六位 `YYMMDD`；
- `summary` 必须包含费用内容和日期；
- `amount` 必须是大于零的数字；
- `source` 必须是实际页码 / 槽位，或明确写“人工录入”；
- `attachments` 必须是大于零的整数；
- 空结果必须返回 `{"entries":[]}`；
- JSON 外不能附加 Markdown、标题或解释。

默认提示词已经覆盖跨槽位去重、未支付 / 退款排除、金额日期格式、来源槽位和查重元数据。除非业务规则确实不同，否则无需整段替换。自定义提示词不会因为缺少内置标记而被自动覆盖。

## 安全配置步骤

1. 在“设置 → AI 配置”填写协议、Base URL 和模型，最后在软件内输入 Key。
2. 在页面上方“按任务选择连接”分别设置图片整理主用、图片整理备用、OCR 文字整理和仅 OCR。直接读图的三个角色必须确认支持图片。
3. 保存设置。
4. 到“连接诊断”先运行 AI 连接测试。该测试只能证明鉴权和文本请求可用，不能证明模型能看图。
5. 核对官方模型能力，勾选“支持图片输入”，再使用不含敏感信息的样图运行 AI 读图测试。摘要必须与图片真实内容一致，仅返回合法 JSON 不算通过。
6. 再运行 OCR → AI 完整链路测试，确认 JSON 可被 PaperCraft 接受。
7. 最后才用真实凭证。任何付费调用都只应由用户明确点击触发。

## 把配置交给 Codex 检查

在设置页点击“复制脱敏配置”，然后对 Codex 说：

> 请只依据服务商当前官方文档检查下面的 PaperCraft 配置。确认协议、Base URL、模型名、图片输入和 JSON 能力；给出需要修改的具体字段与测试顺序。不要索取或回显 API Key，不要替我执行付费测试或切换角色。

AI 助手应遵守以下边界：

- 不读取、索取、记录或回显任何 API Key、Secret ID、Secret Key 或安全令牌；
- 不要求上传 `settings.json`、账套数据库、真实票据或包含个人信息的截图；
- 不在未经用户确认时执行付费测试、切换主用连接或改变数据发送对象；
- 必须优先核对服务商当前官方文档，不能仅凭模型名称猜测视觉能力；
- 只输出字段级修改建议、风险和可复现的测试步骤。

## 常见故障

| 现象 | 优先检查 |
| --- | --- |
| 401 / 403 | Key 类型是否与计费方案、区域和端点匹配；不要把订阅 Key 当按量 API Key |
| 404 | Base URL 是否已包含不应重复的接口路径；模型 ID 是否真实存在 |
| 400 / unsupported image | 当前端点或模型不支持图片；改用视觉模型，或先 OCR 再整理 |
| 429 | 配额、套餐、并发或速率限制；等待后再由用户明确重试 |
| 超时 | 增加超时、减少图片体积，确认网络和服务状态 |
| 返回说明文字或 Markdown | 温度设为 0，保留 JSON-only 提示词，确认端点支持 JSON 模式 |
| JSON 正确但内容像猜的 | 高度怀疑模型没有收到或不支持图片；立即停用该直接读图连接 |
| 金额变成 1 | 模型把附件张数当金额；检查 JSON 字段类型和提示词，PaperCraft 应拒绝零金额或不合格对象 |

## 隐私说明

- 设置和账套默认保存在本机；发布包不包含作者或用户的连接配置。
- Key 与腾讯云凭据使用 Windows DPAPI 按当前用户加密。
- “复制脱敏配置”不复制密钥值、默认提示词正文、票据正文或真实账套路径。
- 不要把 `settings.json`、数据库、日志原件或真实凭证提交到公开 Issue。
- 云端识别会把用户主动选择的图片或文字发送给所选服务商，使用前应自行确认其隐私政策和数据保留规则。

## 相关官方文档

- [MiniMax Anthropic API 兼容说明](https://platform.minimaxi.com/docs/api-reference/text-anthropic-api)
- [MiniMax 文本生成与当前模型](https://platform.minimaxi.com/docs/guides/text-generation)
- [MiniMax API 常见问题与密钥安全](https://platform.minimaxi.com/docs/faq/about-apis)
- [阿里云百炼视觉模型与结构化输出能力](https://help.aliyun.com/zh/model-studio/vision-model/)
- [阿里云百炼 JSON 结构化输出](https://help.aliyun.com/zh/model-studio/qwen-structured-output)
- [OpenAI 模型输入与 Structured Outputs](https://developers.openai.com/api/docs/models/compare)
- [Claude Vision](https://platform.claude.com/docs/en/build-with-claude/vision)
- [Claude Structured Outputs](https://platform.claude.com/docs/en/build-with-claude/structured-outputs)
