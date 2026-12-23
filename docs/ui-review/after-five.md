# NPEduConsole 五轮重构后 UI 复审

2026-12-21 · Windows 桌面版 · 基于本地五轮改动后的工作区，基线提交 `5d6e7f8`。本次复审沿用[综合校务、教务与设备并重的导航规划](../prototypes/console-navigation/README.md)。由 Codex 追踪入口并运行界面检查，agy CLI 使用 Helium 两次复核调用关系和优先级。

## 第二十轮跟进

[系统与审计复审修正](round20-system-followup.md)逐项对应[第十九轮复审](round19-review.md)的八个问题，覆盖窄屏移交、登录方式重试、操作记录和备份状态。

## 第十九轮跟进

[系统与审计、操作记录、学校移交与服务状态](round19-system.md)区分服务器筛选和已加载记录查找，分开显示请求结果与设备回执、迁入预览与写入回执，以及检查失败与数据库不可用。

## 第十八轮跟进

[岗位安排、师资核对与教师批量分配](round18-staff.md) 增加同名班级定位和岗位变更对照，师资提醒支持组合查找。教师表与完整师资方案分别核对范围、差异和回执。

## 第十七轮跟进

[人员与权限、教师目录与账号管理](round17-people.md) 支持按任课与岗位组合查找，保留同名教师的短账号与返回位置。学校角色与教学空间分开核对，筛选隐藏账号时清空相关操作和临时 PIN。

## 第十六轮跟进

[学校自习、周历与大屏放映](round16-study.md) 按班级和日期对照日常与考试时段，明确独立设置的影响，补齐学生页预览与逐屏核对。

## 第十五轮跟进

[教室设备、大屏目录与设备详情](round15-devices.md) 支持按班查看、同班切屏和直接核对现场短码，记录窄窗、双屏与 204 台目录的回归结果。

## 第十四轮跟进

[任课分配、年级教学安排和跨班草稿](round14-teaching.md) 补齐同一启用学期内跨年级、跨科目的一次核对和保存，记录客户端入口、回执、冲突处理与服务端迁移。

## 第十三轮跟进

[教务管理、班级目录与班级详情](round13-academics.md) 增加年级任课表，分开班级日常操作与全校教务，记录缺岗判断和原页返回行为。

## 第十二轮跟进

2026-12-22　主窗口采用 C² 顶栏与可收起导航。学校总览支持按年级查看班级、分别核对网页值守和客户端上报，并在原窗口办理待办。[查看实现与截图](round12-shell-overview.md)

## 第十一轮跟进

2026-12-22　C² 视觉规范已用于客户端的共用控件、深浅主题和高对比度模式。详见[字体、颜色、控件与桌面验证](round11-design-system.md)。

## 第十轮跟进

2026-12-21 单窗口迁移完成。第五轮复审的 22 处 `ShowDialog` 调用，第九轮结束时剩 8 处，本轮全部清除。现在应用只有 `MainWindow` 继承 `Window`。下方独立窗口清单记录第五轮基线，已移除的分支可在基线提交中查阅。[实施与验证记录](../prototypes/console-navigation/README.md#第十轮实现与回归范围)

- 教师账号、教师分配、岗位交接和任课都在原窗口办理。待核对请求按原编号恢复。师资核对完成交接后，窄窗会滚动到下一条选中的提醒并恢复键盘焦点。
- 整班授课规则与年级教学安排沿用同一套返回、草稿与回执处理。子页加载失败会移除该页，重新显示原页。
- 系统选文件、浏览器登录及身份核验保留。旧服务器缺少学科或邮箱分配接口时，可主动转到网页办理。

[分配后继续任课](evidence/round10-teaching.png) · [年级安排草稿](evidence/round10-draft.png) · [整班规则回执](evidence/round10-receipt.png) · [交接后定位提醒](evidence/round10-focus.png)

## 第九轮跟进

2026-12-21 清单 05、06 已迁入主窗口。学期操作、回执和大屏安排共用一条返回路径。应用源码中的 `ShowDialog` 调用由 10 处降至 8 处。下方清单保留第五轮复审时的基线。[实施与验证记录](../prototypes/console-navigation/README.md#第九轮实现与回归范围)

[核对归档](evidence/round9-archive.png) · [强制启用](evidence/round9-force.png) · [待安排筛选](evidence/round9-queue.png) · [选择班级](evidence/round9-placement.png) · [恢复安排回执](evidence/round9-recovery.png) · [返回启用回执](evidence/round9-return.png)

## 第八轮跟进

2026-12-21 教师访问核对、粘贴教师表、补填 PIN 和撤回归档邀请已移入主窗口，清单 02、03、11、12、13 对应的 `ShowDialog` 调用已移除，应用源码中还剩 10 处。历史任课先显示原学期的只读摘要，选择「更正安排」才进入归档编辑。下方清单和问题描述保留五轮复审时的基线。[实施与验证记录](../prototypes/console-navigation/README.md#第八轮实现与回归范围)

[移除直接访问](evidence/round8-access.png) · [补办访问](evidence/round8-repair.png) · [历史任课](evidence/round8-history.png) · [撤回归档邀请](evidence/round8-revoke.png) · [粘贴教师表](evidence/round8-paste.png) · [补填 PIN](evidence/round8-retry.png)

## 第七轮跟进

2026-12-21 已将清单 01 和 07 的建班、年级编辑移入主窗口。批量回执、学生名单与科目配置沿用同一条返回路径。应用源码中 `ShowDialog` 调用由 17 处降至 15 处。下一步建议处理教师访问、历史任课和粘贴取消保护。[实施与验证记录](../prototypes/console-navigation/README.md#第七轮实现与回归范围)

[新建班级](evidence/round7-create.png) · [年级冲突核对](evidence/round7-grade.png) · [100 行预览](evidence/round7-preview.png) · [开班结果](evidence/round7-receipt.png) · [窄窗粘贴名单](evidence/round7-import.png)

## 第六轮跟进

2026-12-21 已完成本报告第一条迁移路径。班级 › 配置授课科目 › 新建学科实测保持一个主窗口。批量开班入口复用原建班窗口，不再叠加科目窗口。清单中的 04、08、09、10、15 五处独立调用已移除，14 的科目配置路径已改用内页。应用中仍有 17 处 `ShowDialog` 调用，包括其他流程和备用分支。[实施与验证记录](../prototypes/console-navigation/README.md#第六轮实现与回归范围)

[配置与筛选](evidence/round6-filter.png) · [新建全校学科](evidence/round6-create.png) · [窄窗任课对照](evidence/round6-teaching.png) · [页内授课预设](evidence/round6-preset.png)

以下保留第五轮结束时的审查结论、调用数量及原有截图。部分代码位置已随迁移改变。

## 结论与改造顺序

**优先把「配置授课科目 → 新建学科 → 分配任课」留在主窗口。** 同一个学科目录，从全校教务进入已是内页，从班级配置进入却会再开一扇窗口。用户还要分清两次保存各自影响全校还是班级。这条路最适合先改，也能验证后续建班和学期切换需要的返回机制。

| 优先级 | 要解决的用户问题 | 建议交付顺序 |
| --- | --- | --- |
| P1 | 配置科目时最多实测三个窗口并存，进入任课又换窗口 | ① 班级科目、学科目录与任课连成一条路径，顺带收进授课预设 |
| P1 | 从目录建班、从指定学期维护年级都离开主窗口 | ② 新建班级、年级编辑、批量开班与名单衔接 |
| P1 | 教师访问修复与历史任课仍分流到独立窗口，粘贴操作取消后存在迟到结果风险 | ③ 统一教师访问与历史任课入口，处理粘贴、补填 PIN 和撤回邀请。粘贴取消保护可先单独修 |
| P1 | 切换学期后，处理待安排大屏可能再叠一层窗口 | ④ 把学期操作回执和大屏安排一起迁移，先补测试，避免丢掉原回执 |
| P2 | 小窗对比表断行、搜索只到栏目、同类操作名称不统一 | 随对应页面修复，保留常用入口 |
| P3 | 同一页面仍能由不同窗口装载，维护时容易漏测 | 新路径通过验收后，按实际调用方逐个退役旧分支 |

P1 按操作中断程度、涉及范围及出错后恢复成本评估。没有使用频率统计，也没有复现数据丢失或权限越界。建议保留总览中教务和设备的并列位置、主窗口内的自习周历、系统与审计内页，以及总览办理后返回原待办的行为。

## 实测记录

Windows 隔离桌面运行 Release 客户端，使用本地模拟学校和测试账号。下列尺寸为应用记录的窗口尺寸。720 × 480 指主窗口大小，无法据此认定桌面边界发生裁切。

| 操作 | 同时可见的业务窗口，含主窗口 | 截图 |
| --- | --- | --- |
| 选中高一（1）班 | 主窗口 720 × 480 | [班级目录](evidence/a-class-origin.png) |
| 点「配置授课科目」 | 主窗口 → 配置授课科目 720 × 510 | [批量配置](evidence/b-subjects.png) |
| 点「新建学科」 | 主窗口 → 配置授课科目 → 学科目录 720 × 480 | [新建学科](evidence/c-catalog.png) |
| 逐层返回 | 回到主窗口，焦点先回「新建学科」，再回「配置授课科目」 | 返回前后班级目录截图逐字节一致 |
| 点「新建班级」 | 主窗口 → 新建行政班 530 × 660，关闭后回到一个窗口 | [新建行政班](evidence/e-create.png) |

**实测窗口轨迹**　应用窗口数量随操作从 1 → 2 → 3 → 2 → 1 变化。迁移后的目标是全程只有一个应用窗口，返回仍恢复上一步的选择、滚动与键盘焦点。

| 选班 | 勾选班级与学科 | 临时新建全校学科 |
| --- | --- | --- |
| ![班级目录](evidence/a-class-origin.png) | ![配置授课科目](evidence/b-subjects.png) | ![新建学科](evidence/c-catalog.png) |

## 四条需要完整迁移的路径

### ① 配置授课科目与任课

- **当前行为**　[班级入口](../../src/NPEduConsole.App/MainWindow.SubjectSetup.cs#L14)与[任课缺科目入口](../../src/NPEduConsole.App/TeachingView.axaml.cs#L151)都能打开配置页。点击[新建学科](../../src/NPEduConsole.App/SubjectSetupView.axaml.cs#L467)或[打开学科目录](../../src/NPEduConsole.App/SubjectSetupView.axaml.cs#L497)时，传入的父窗口为配置窗口，触发[独立窗口分支](../../src/NPEduConsole.App/SchoolWorkspacePage.cs#L25)。[全校教务入口](../../src/NPEduConsole.App/MainWindow.SchoolSubjects.cs#L17)则直接在主窗口内显示。
- **容易混淆的两件事**　在配置页开目录会叠窗。保存后选择继续任课时，配置窗口先关闭，才会[另开任课窗口](../../src/NPEduConsole.App/SubjectSetupFlow.cs#L27)。两者需要分别改掉。
- **建议交互**　班级目录 → 配置授课科目 → 新建学科。返回时保留原勾选，定位到新学科，班级规则仍需预览并确认。学科页标注「全校共用」，用「创建并返回」和「返回科目配置」替代「创建并返回开科」和「返回开科」。保存后提示「学科已加入全校目录。请确认哪些班级开设这门课。」从任课页补科目时，完成后回原任课页并定位学科，避免重复打开任课页。
- **验收**　分别从班级、无科目的任课页和全校教务进入。验证取消、创建成功、重名、旧服务不支持、保存结果待核对。原有跨班选择、已排除的冲突行和已确认的学科在仍有效时保留，目录改变后重新校验预览。待核对请求按会话、学校、学期和班级隔离，同一请求不得重复提交。

### ② 建班与维护年级

- **当前行为**　[班级目录](../../src/NPEduConsole.App/MainWindow.ClassCreation.cs#L61)、[总览](../../src/NPEduConsole.App/MainWindow.SchoolOverview.cs#L117)、[开学配置](../../src/NPEduConsole.App/MainWindow.SchoolOpening.cs#L67)、[建校后的首班](../../src/NPEduConsole.App/MainWindow.SchoolTransfer.cs#L109)共用建班流程。[指定学期的班级管理](../../src/NPEduConsole.App/TermClassManagementView.axaml.cs#L268)还会独立打开建班或年级编辑窗口。实测建班窗口高出主窗口 180。
- **建议交互**　主窗口内保留学校、目标学期和年级。先显示班名、代码和学生选班设置，把新建年级、改名和批量开班放在年级选择旁，按需展开。窄窗只滚动表单，底部始终可见「返回」和「创建并录入名单」。从指定学期进入时沿用该学期允许的操作。
- **验收**　建班成功按[返回的班级 ID 进入名单](../../src/NPEduConsole.App/MainWindow.ClassCreation.cs#L102)。名单加载失败时提供重试，不能提示重新建班。验证重复代码、同名班、单班和批量提交回执、学期变化、刷新失败、取消录名单以及返回来源页的筛选和焦点。

### ③ 教师访问、历史任课与短操作

- **当前行为**　总览的[修复访问](../../src/NPEduConsole.App/MainWindow.SchoolOverview.cs#L65)和教师目录的[定向访问操作](../../src/NPEduConsole.App/TeacherAllocationView.Directory.cs#L233)共用独立窗口。目录中[查看历史任课](../../src/NPEduConsole.App/TeacherAllocationView.Directory.cs#L220)仍走窗口，[当前学期继续分配](../../src/NPEduConsole.App/MainWindow.TeacherAllocation.cs#L30)已经走内页。
- **建议交互**　修复或撤销前在当前页展示教师、具体教学空间、对应学期、影响和原请求状态。复杂核对进入内页，简单确认在对应行展开。历史任课复用现有任课内页，保留归档限制及原有更正权限。返回后更新对应教师或总览待办。
- **验收**　同名教师、同一教师多个空间、权限失效、待核对操作重开、用户取消均不得误改对象。原请求标识和待核对状态继续有效。归档入口不得带出当前学期的编辑权限。

| 适合就地办理的操作 | 当前问题 | 改法和验收 |
| --- | --- | --- |
| [授课方式预设](../../src/NPEduConsole.App/ClassSubjectRulesView.Review.cs#L346) | 为填写草稿打开宽 410 的固定窗口 | 在规则表上方展开，主操作写「填入草稿」。取消保留原草稿，预设不自动提交 |
| [从 Excel 粘贴教师](../../src/NPEduConsole.App/TeacherAllocationView.Tables.cs#L388) | 560 × 240 窗口内放说明、错误和按钮。等待读取时可取消，返回后只检查父页是否关闭 | 在导入表上方显示列顺序和错误。取消、关闭或重新打开后，旧读取结果必须失效。用延迟剪贴板模拟先取消再返回，断言表格未变。该风险来自代码检查，尚未动态复现 |
| [重试时补填初始 PIN](../../src/NPEduConsole.App/TeacherAllocationView.Retry.cs#L15) | 原请求重试又开一个输入窗口 | 仅在个人 PIN 模式、非归档更正且确有新账号需要时展开。只补所需账号，取消清空输入，不写入长期草稿，沿用原请求 |
| [撤回归档邀请](../../src/NPEduConsole.App/TeacherAllocationView.ArchivedInvitations.cs#L21) | 单条确认打开独立窗口 | 原行展开核对邮箱、角色和影响。保留默认聚焦取消、Esc 取消、明确点击撤回和完成后回焦，避免误撤同名对象 |

### ④ 学期切换与大屏安排

- **代码追踪**　[学期状态操作](../../src/NPEduConsole.App/TermPreparationView.Status.cs#L146)打开学期窗口。若回执仍属本轮、启用学期匹配、大屏待安排且未被有意保留或替代，[回执中的操作](../../src/NPEduConsole.App/TermStatusView.axaml.cs)还能再开[安排窗口](../../src/NPEduConsole.App/MainWindow.TermScreenPlacement.cs#L19)。这条叠窗路径尚未在本轮实机演练。
- **建议交互**　学期管理 → 核对变更 → 操作回执 → 为这台大屏安排班级 → 返回同一回执。保留原大屏行、待办筛选、已处理数量和下一项。由[总览](../../src/NPEduConsole.App/MainWindow.SchoolOverview.cs#L124)、[开学配置](../../src/NPEduConsole.App/MainWindow.SchoolOpening.cs#L103)或[网页值守](../../src/NPEduConsole.App/MainWindow.ScreenDuty.cs#L45)进入时各回原处。
- **验收**　按学期、操作轮次和大屏绑定 ID 定位。提交中禁止重复写入。校验旧回执、绑定被替换、刻意保留、跨校同名大屏、写入后断线和权限变化。原回执失效时重新核对，不能沿用过期目标。

## 其他 UI 改进

| 优先级 | 问题与依据 | 建议与通过条件 |
| --- | --- | --- |
| P2 | [任课预览](../../src/NPEduConsole.App/TeachingView.axaml#L117)在 720 宽窗口仍并排显示班级、当前任课和提交后结果。示例中「主讲」被拆成两行 | 空间不足时每班一组，班名下分两行列出「当前」「提交后」，姓名和任课身份优先完整显示，账号放在下一行。用长姓名、多个教师、冲突和无变更行验收 |
| P2 | [搜索别名](../../src/NPEduConsole.App/MainWindow.Shell.cs#L236)能匹配「设备配对」「座位图」「自习报告」，[打开结果](../../src/NPEduConsole.App/MainWindow.Shell.cs#L414)仅到设备目录或自习周历 | 配对直接进入「接入与配对」。座位图、报告先选择班级或场次，已有明确上下文时沿用。若当前权限只能到上级，结果中提前说明下一步。保留审计、迁移和状态现有直达能力 |
| P2 | [班级详情](../../src/NPEduConsole.App/MainWindow.axaml#L441)同时有「任课分配」「配置授课科目」「整班授课规则」，[全校教务](../../src/NPEduConsole.App/MainWindow.axaml#L725)另有「学科目录」「按班分配任课」 | 任课分配保留一级快捷入口。其余操作按范围标明「本班授课规则」「批量配置授课科目」「全校学科目录」。从班级进入默认选本班，跨班提交前显示班级数 |
| P2 | [班级详情的四个文字操作](../../src/NPEduConsole.App/MainWindow.axaml#L450)排在一起，[最小高度为 30](../../src/NPEduConsole.App/Styles/ClassWorkspace.axaml#L51)，上方主要操作为 50。加长标签后还可能换行 | 窄窗改成两列，点击区域高度先试 40–44。保留「班主任」「年级组长」的独立入口。验证触控命中、键盘焦点和大字号换行，避免挤压下方大屏入口 |
| P2 | [班级目录](evidence/a-class-origin.png)用「新建班级」，[建班页](evidence/e-create.png)改称「新建行政班」。学科操作还在用「开科」 | 在需要区分走班教学班时明确写「行政班」。同一条路径标题、返回按钮、成功提示使用一致名称。页面退出用「返回」，放弃编辑用「取消」，写入动作点明结果 |
| P3 | [全校教务](../../src/NPEduConsole.App/MainWindow.axaml#L719)与人员、自习等一级区域都有相同任务入口 | 保留跨区捷径并指向同一页。由班级发起时携带班级，由全校发起时允许选择范围。返回时恢复来处，避免不同入口各自维护一份选择 |

![720 宽任课预览，右列主讲断行](evidence/teaching-720.png)

## 独立窗口调用清单

第五轮复审时，应用项目共 82 个 AXAML 文件，含根目录 74 个和 Styles 目录 8 个。追踪 C# 调用方时找到 13 个继承 Window 的类型，包含主窗口，另有 5 处动态构造窗口。按打开位置统计共 **22 处 ShowDialog 调用**。同一窗口类型可从多处打开，同一调用点也可能服务多种表单。下表每行对应一处调用，分组依据是触发入口，不代表弹窗发生次数。

| 编号 | 调用点 | 触发条件和处理建议 |
| --- | --- | --- |
| 01 | [建班](../../src/NPEduConsole.App/MainWindow.ClassCreation.cs#L61) | 目录、总览、开学、首班共用。改为主窗口内页 |
| 02 | [总览修复教师访问](../../src/NPEduConsole.App/MainWindow.SchoolOverview.cs#L69) | 待办指向指定对象。与 03 共用访问核对页 |
| 03 | [教师目录访问操作](../../src/NPEduConsole.App/TeacherAllocationView.Directory.cs#L238) | 指定空间或待核对请求。返回教师原位置 |
| 04 | [任课窗口](../../src/NPEduConsole.App/MainWindow.Teaching.cs#L27) | 归档学期查看历史任课，或师资配置传入独立父窗口。普通任课已用内页 |
| 05 | [大屏安排](../../src/NPEduConsole.App/MainWindow.TermScreenPlacement.cs#L19) | 可从主窗口直达，也可由 06 叠加打开 |
| 06 | [学期状态与回执](../../src/NPEduConsole.App/TermPreparationView.Status.cs#L157) | 启用、归档等学期状态操作及回执。与 05 共同迁移 |
| 07 | [指定学期的班级管理](../../src/NPEduConsole.App/TermClassManagementView.axaml.cs#L343) | 建班与编辑年级共用一个打开位置，两个表单都要覆盖 |
| 08 | [批量配置授课科目](../../src/NPEduConsole.App/SubjectSetupFlow.cs#L27) | 已实测。进入目录还会走 14 |
| 09 | [配置后继续任课](../../src/NPEduConsole.App/SubjectSetupFlow.cs#L32) | 08 关闭后有下一步目标才打开。改为回原页或转任课内页 |
| 10 | [授课方式预设](../../src/NPEduConsole.App/ClassSubjectRulesView.Review.cs#L333) | 表单内展开 |
| 11 | [粘贴教师数据](../../src/NPEduConsole.App/TeacherAllocationView.Tables.cs#L411) | 导入区内展开，补取消保护 |
| 12 | [重试补填 PIN](../../src/NPEduConsole.App/TeacherAllocationView.Retry.cs#L101) | 在待核对请求内临时填写 |
| 13 | [撤回归档邀请](../../src/NPEduConsole.App/TeacherAllocationView.ArchivedInvitations.cs#L49) | 行内确认 |
| 14 | [共用页面的独立窗口分支](../../src/NPEduConsole.App/SchoolWorkspacePage.cs) | 父级不是主窗口时触发。已实测 08 → 14，不能先删 |
| 15 | [任课页打开教师表单](../../src/NPEduConsole.App/TeachingView.axaml.cs#L488) | 任课仍在独立窗口中时可触发。主窗口已有内页 |
| 16 | [教师编辑转分配](../../src/NPEduConsole.App/TeacherAccountEditor.axaml.cs#L382) | 独立窗口中的编辑器才走此分支。主窗口走教师分配内页 |
| 17 | 分配窗口恢复待核对请求 | 独立分配窗口已移除。保留[主窗口恢复入口](../../src/NPEduConsole.App/MainWindow.TeacherAllocation.cs) |
| 18 | [整班规则转年级安排](../../src/NPEduConsole.App/ClassSubjectRulesView.Review.cs#L217) | 缺少 OpenConflict 回调。主窗口[已提供](../../src/NPEduConsole.App/MainWindow.GradeTeachingPlan.cs#L35) |
| 19 | [年级安排转整班规则](../../src/NPEduConsole.App/GradeTeachingPlanView.Term.cs#L270) | 缺少 OpenClassRules 回调。从整班规则反向进入时按钮还会隐藏，避免循环 |
| 20 | [师资核对转年级安排](../../src/NPEduConsole.App/StaffReviewView.axaml.cs#L321) | 非主窗口宿主的备用路径 |
| 21 | [教师职责转教师表单](../../src/NPEduConsole.App/StaffResponsibilitiesView.axaml.cs#L290) | 非主窗口宿主的备用路径 |
| 22 | [教师目录编辑](../../src/NPEduConsole.App/TeacherAccountsView.axaml.cs#L358) | 缺少 OpenEditor 回调。[人员主入口](../../src/NPEduConsole.App/MainWindow.TeacherAccounts.cs#L41)已提供 |

01–09 为完整业务流程，10–13 为短操作，14–17 由独立父窗口继续触发，18–22 为待核实使用方的备用路径。最后五项没有按日常必现弹窗计入优先级。第十轮已检查测试工程及嵌套调用，并移除剩余分支。

**保留系统交互**　[导入文件](../../src/NPEduConsole.App/OrganizationImportView.axaml.cs#L256)、[选择导出位置](../../src/NPEduConsole.App/SchoolTransferExportView.axaml.cs#L142)、[浏览器登录](../../src/NPEduConsole.App/SchoolAdminBrowser.cs#L35)和[迁移身份核验](../../src/NPEduConsole.App/SchoolTransferExportView.axaml.cs#L114)继续使用系统能力。取消或验证结束后回到原任务。不要为追求单窗口把身份验证移到自制表单。

## 共用验收与验证边界

建议复用[主窗口已有页面栈](../../src/NPEduConsole.App/MainWindow.AcademicWorkspace.cs#L18)和[离开检查](../../src/NPEduConsole.App/MainWindow.AcademicWorkspace.cs#L54)。每迁一条业务路径就给该路径增加窗口数量断言，避免等所有功能改完才发现嵌套弹窗回归。

- [ ] **窗口和导航**　从总览、目录、搜索与指定学期入口分别进入。应用业务窗口始终为 1。Esc 和返回每次只退一步，焦点回原按钮，原对象、筛选、分页与滚动位置可恢复。
- [ ] **草稿和写入**　下层页面有未保存内容时，从上层切换栏目、学校或学期要能回到需处理的草稿。正在提交时禁止重复操作，结果未知时沿用原请求核对。登出后迟到响应不得写回。
- [ ] **触控、键盘与显示**　720 × 480、999 与 1000 宽切换、1160 × 780，浅色和深色，100%、125%、150% 缩放。验证长学校名、长学科名、空状态和多行错误。Tab 顺序与视觉顺序一致，主要操作始终可达。
- [ ] **兼容路径**　从正常入口和旧入口分别验证成功、取消、无权限及服务异常。确认没有产品或测试调用方后再移除单独的窗口类与回调。

**本轮已执行**　使用 [ClassCreationDesktop](../../tests/NPEduConsole.ClassCreationDesktop/) 的隔离副本，在导航场景补充模拟学科目录响应、窗口计数与焦点断言。Windows 的 `navigation` 和 `shell` 两个场景通过，覆盖主导航、跨区返回、部分权限与切校、建班回执及失败恢复。抽查总览、班级、设备、人员、自习、任课和系统区截图。新增探测只用于本次审查，未写入仓库测试工程。

**仍待验证**　上方清单是后续改造的验收目标。未逐一操作全部 22 个分支，未使用真实校务数据或实际大屏，未完成多缩放比例及触控实机验收。未改动客户端业务代码。
