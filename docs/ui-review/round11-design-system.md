# 第十一轮 · C² 全局视觉规范

2026-12-22 · NPEduConsole Windows 客户端。沿用[交互原型](../prototypes/console-c2/README.md)的海军蓝、青绿色和文字层级。保留单窗口导航、校务与设备并列的总览结构、现有权限和操作回执。原型里的楼层图、任课表和周历留给后续页面设计。

[学校总览 · 浅色](evidence/round11-overview-light.png)　[窄窗总览 · 深色](evidence/round11-overview-dark.png)　[班级目录](evidence/round11-classes.png)　[教室设备](evidence/round11-devices.png)　[窄窗核对](evidence/round11-rules.png)

## 颜色与层次

| 用途 | 资源 | 浅色 | 深色 |
| --- | --- | --- | --- |
| 工作区底色 | CanvasBrush | #F2F6F8 | #0D141E |
| 侧栏与标题栏 | SidebarBrush、FrameBrush | #FBFDFD | #101924 |
| 卡片、弹层 | SurfaceBrush | #FFFFFF | #15202E |
| 次按钮 | RaisedBrush | #F0F5F7 | #1A293A |
| 输入框底色与边界 | FieldBrush、FieldEdgeBrush | #F0F5F7、#768C99 | #101B29、#647F99 |
| 正文与说明 | InkBrush、MutedBrush | #142D3B、#546A79 | #EEF4FC、#A4B5C9 |
| 主操作底色与文字 | AccentButtonBackground、AccentButtonForeground | #006D63、#FFFFFF | #5DE1C9、#052E2B |

普通主题下按不透明颜色计算，正文对卡片的对比度为 14.30 和 14.85，主按钮文字对底色为 6.24 和 9.13，输入框边界对框内底色为 3.20 和 4.16。错误、提醒和成功分别使用 Error、Warning 和 Success 资源，保留可读的状态文字。

- 在 [ConsoleApplication.axaml](../../src/NPEduConsole.App/ConsoleApplication.axaml) 定义语义颜色。页面通过 DynamicResource 引用，避免固定颜色影响切换主题。
- [ConsoleControlPalette.cs](../../src/NPEduConsole.App/ConsoleControlPalette.cs) 将模板内部状态接入同一组资源。更新 Avalonia 时应核对模板引用的资源名，尤其是日历、下拉框和弹层。
- [高对比度](../../src/NPEduConsole.App/ConsoleHighContrast.cs) 跟随系统窗口、文字与选中颜色。列表加强选中轮廓，页签与下拉选项使用系统选中色，去掉选择器阴影。退出后恢复原主题。

## 字体与字号

英文和数字使用 Inter 4.1，数字启用等宽特性。中文按内置 MiSans 4.009、系统 MiSans、Microsoft YaHei UI 的顺序回退。日志和代码优先用 Cascadia Mono、Consolas。字号均为设备无关像素，AXAML 和动态生成的内容共用 [ConsoleType](../../src/NPEduConsole.App/ConsoleType.cs)。

| 用途 | 名称与字号 |
| --- | --- |
| 页面与主数字 | PageTitle 24、Display 29 |
| 标题与强调 | Heading 20、Section 17、Emphasis 16 |
| 正文与紧凑表格 | Body 15、CompactBody 14 |
| 补充说明、标签与紧凑标记 | Secondary 13、Caption 12、CompactCaption 11 |

[Inter](../../src/NPEduConsole.App/Assets/Fonts/Inter/SOURCE.md) 四个字重随源码提供。[MiSans](../../src/NPEduConsole.App/Assets/Fonts/MiSans/SOURCE.md) 使用未修改的 Regular 和 Semibold，归档与解压后的字体分别校验 SHA-256。Windows 打包脚本启用内置字体并检查两份许可文件。首次打包若无归档会从上游获取。离线打包可将已核对的 MiSans.zip 放在仓库的 `.artifacts/misans-4.009/` 下，或将环境变量 `MiSansArchive` 设为归档绝对路径。

普通开发构建检测到归档就内置，缺少归档时使用系统中文字体。可传 `-p:EmbedMiSans=false` 测试回退，或传 `-p:EmbedMiSans=true` 要求内置。校验失败时排查来源，勿跳过校验。

## 控件

[浅色样例](evidence/round11-controls-light.png)　[深色样例](evidence/round11-controls-dark.png)　[高对比度黑底](evidence/round11-contrast-dark.png)　[高对比度白底](evidence/round11-contrast-light.png)

- 主要提交操作用 `action accent`，次按钮用 `action`。当前导航和行选择使用浅底与标记，避免与提交操作混淆。分别检查悬停、按下、禁用及键盘焦点。
- 常规操作按钮和单行输入框最小高度 40，按钮和输入框圆角 9，列表项 10，浮层 12，卡片 16。复选框保留方形，单选框保留圆形，输入控件保留原有文本编辑、输入法和验证能力。
- 窄窗优先收紧行间距与说明文字。整班规则在 840 × 480、150% 缩放下同时显示两条来源的保留班级。设备目录清除筛选时回到列表开头，从详情返回仍保持原位置。

## 验证记录

- Release 构建通过。Windows 隔离桌面运行 ShellPickerDesktop 的 `--window-frame`、`--verify` 和 ClassCreationDesktop 的默认场景、`--shell-navigation`、`--device-directory-layout`。覆盖四套配色、实际字形、键盘选择、建班、跨区返回和 204 条设备目录。高对比度使用应用内测试配色，未改动宿主系统设置。
- 本地 KV、临时 PostgreSQL 与 Edge 运行 `--class-rules`、`--grade-teaching-plan`、`--staff-review`、`--teacher-allocation`，四项均通过。教师分配首次并行验证在系统文件对话框返回时超时，单独复跑通过。整班规则在调整紧凑排版后通过原视口断言。
- 内置构建字形为 Inter 和 MiSans，关闭内置后为 Inter 和 Microsoft YaHei UI。本地 win-x64 自包含 ZIP 已检查许可文件和字体封装。未安装或对外发布，未连接生产学校、实体大屏或 Windows 10 虚拟机。
