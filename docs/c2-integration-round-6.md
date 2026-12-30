# C² 第六轮联合验收与试点清单

**结论**　隔离联测通过，可以准备小范围设备试点。安装升级、学校现场的 Host 与班笺联动仍待验收。本轮未操作生产数据库、推送、合并或发布。

## 联测基线

| Console | NPClassworksKV | NPClassworks | 任课流程结果 |
| --- | --- | --- | --- |
| 旧版 `14ada07` | `8500958` | `bfdde3c` | 逐班操作、选班变更与回读通过 |
| `a722892` 加本轮修复 | 旧版 `96e5dda` | `a2c0e70` | 未声明批量能力，逐班操作通过，未提交批量请求 |
| `a722892` 加本轮修复 | `8500958` | `a2c0e70` | 跨年级预览、冲突零写入、提交丢响应后查询原回执通过 |

三种组合都运行 Windows 桌面、Edge 学生选班和独立 PostgreSQL。旧 Console 仅在测试副本替换临时目录权限设置，保留原产品代码。网站策略验证使用 NPEduTools `31d1bfb`。矩阵覆盖任课链路，其余专项在新版本组合运行。

## 回归结果

- 在本机按 [Windows PR 工作流](../.github/workflows/windows-checks.yml) 构建 Release 解决方案和三个测试项目，执行 18 项快检。另测交互桌面导航和设备列表布局。工作流仅自动运行快检，隔离联测需单独执行。
- 任课 PostgreSQL 专项通过 85 项，无跳过。新增同库升级检查，在旧结构上新服务不开放批量，迁移后开放，旧服务仍能读取两班新任课。再次执行迁移并重放原编号后，回执内容不变且只有一条。此项直接调用两个版本的服务模块，未演练生产流量切换。
- 联测发现设备页返回后，按终端名搜索仍使用初始班级索引。现按学校、学期与班级匹配更新设备检索文字，保留已有查询。覆盖先输入再返回、设备第 1 或第 2 页失败、禁止误配对、仅已停用筛选、切校后迟到响应与键盘焦点。
- 总览、值守、作业设置、账号、设备换机与现场处置、网站与课堂策略、自习回执、班笺策略协商及回读通过。旧网页大屏登录返回 410，原生班笺登录和 Tools 配对分别记录。
- 本地 Windows x64 测试包 `0.1.16-test.c2`，安装器文件版本 `0.1.16.5`。ZIP 长度与 SHA-256 符合清单，安装器 SHA-256 符合随附校验文件。安装生命周期检查程序已编译，未执行安装。

## 复测入口

使用交互式 Windows、.NET 10、Node.js 24、PowerShell 7、Edge、PostgreSQL 17。两个 KV 工作副本各自安装依赖并生成 Prisma 客户端，分别准备同级的 `NPClassworks` 目录及依赖。用 `git rev-parse --short HEAD` 核对各仓库。设置独立可写的临时目录，保留脱敏结果，避免上传包含会话信息的原始日志。

在 Console 根目录按环境填写 `$Kv`、`$OldKv`、`$PgBin`、`$Tools` 的绝对路径。每个模式使用独立的本地测试库。复测旧客户端时，在旧版副本中单独运行新 KV 的 `--grade-teaching-plan`，Windows 临时目录若遇到旧版权限命令失败，移植本轮的 `Protect-KvFixture.ps1` 及其调用。

~~~powershell
$env:NpepToolsCheckout = $env:NPEduToolsCheckout = $Tools
function Invoke-ConsoleFixture([string]$Root, [string]$Mode, [string[]]$Options = @()) {
    node tests/live-kv.mjs $Root $PgBin "--$Mode" @Options
    if ($LASTEXITCODE -ne 0) { throw "Console fixture failed ($Mode)" }
}
Invoke-ConsoleFixture $Kv teaching-rollout-db @($OldKv)
Invoke-ConsoleFixture $OldKv grade-teaching-plan
foreach ($mode in @(
    'grade-teaching-plan', 'grade-teaching-plan-db', 'current-teaching',
    'school-overview', 'screen-duty', 'homework-settings', 'screen-replacement',
    'desktop-oauth', 'management-accounts', 'device-operation-recovery', 'device-field-actions',
    'website-policy', 'classroom-action-policy', 'policy-compatibility', 'study-editor-receipt',
    'study-banjian-policy-capability', 'study-banjian-policy-projection'
)) { Invoke-ConsoleFixture $Kv $mode }
~~~

## 试点顺序与停止条件

1. 先在试点环境备份，执行增量迁移，部署兼容 KV。核对旧客户端逐班任课和新客户端能力。若能力与结构不符、出现重复写入或旧客户端读不到已写结果，停止推广。
2. 在独立 Windows 标准用户环境验证全新安装、覆盖升级、设置保留、卸载与重装。用真实 Host 和班笺验证配对、前后屏切换、换机、断网重连、回执时效及旧网页入口退役。若旧设备证据串到新设备或离线被判定成功，停止推广。
3. 小范围启用 Console。跨班待核对编号仅在本次登录中保留。遇到超时先在原会话查回执，只有明确的 `404 TEACHING_RECEIPT_NOT_FOUND` 才按原编号重试。若已退出，先逐班核对任课和操作记录，避免重复提交。
4. 异常时暂停新客户端分发，优先回退客户端并复核已写数据。保留新增表、业务记录与回执，不执行删表回滚。试点通过后再决定扩大范围。
