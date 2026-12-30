# C² 单窗口集成第一轮

本轮从 Console 主线 `14ada07` 建立集成分支，合入单窗口版 `ff1df83`。联验使用 NPClassworksKV 主线 `96e5dda` 的文件树（本地等价提交 `0cbdf8d`），网站策略 Host 使用 NPEduTools `b27b04b`。未包含另一个 KV 工作区尚未提交的跨班任课实现。

## 功能对照与取舍

| 使用场景 | 主线保留项 | C² 保留项 | 合并后的验收要点 |
| --- | --- | --- | --- |
| 登录与选校 | 浏览器发现、登录失败恢复、服务状态 | 单窗口会话和导航 | 失败后可以重试，矮窗口可滚动访问导航 |
| 班级与设备 | 分阶段读取目录、选择与加载恢复 | 分区、筛选、班级和大屏详情 | 多台设备不隐式选中第一台，键盘和触控均可显式选择 |
| 换机与软件维护 | 设备操作记录、原请求查询与轮询 | 设备工作区和处理入口 | 服务端已写入而客户端中断后，新进程用原编号查结果 |
| 课堂策略 | 版本协商、按账号和学校保存申请、逐屏回执时效 | 班级和大屏上下文、内嵌策略页 | 身份查询期间防重复发布和离开，预留成功后才写 U 盘，写盘失败释放预留 |
| 网站策略 | KV 错误码、原回执查询和分时规则兼容 | 就地预览、返回原页面 | 身份核对或本地登记失败时不提交，保留草稿。重开页面只核对已恢复的编号 |
| 自习排程与展示 | 编辑回执、课程组来源、展示刷新恢复 | 教务页内打开和返回 | 不同编辑器不得代为提交，回到原编辑器核对。离开展示页时结束刷新 |
| 年级与任课 | 单班读写、变更校验和回执 | 年级方案、任课入口与跨班界面 | 仅当目录返回 `supportsTeachingBatches: true` 才开放跨班。字段缺失时按班保存，避免发出不受支持的请求 |

## 回归入口

Windows 下先构建 Release 解决方案与 `tests` 下的 ClassCreationDesktop、StudyBanjianDesktop 和 Smoke 三个项目。主线检查和待核对存储检查见 [Windows 工作流](../.github/workflows/windows-checks.yml)。单窗口导航另在可交互桌面运行，指定独立的截图目录。

```powershell
dotnet build NPEduConsole.slnx -c Release
foreach ($name in 'ClassCreationDesktop', 'StudyBanjianDesktop', 'Smoke') {
    dotnet build "tests/NPEduConsole.$name" -c Release
    if ($LASTEXITCODE) { throw "构建失败 $name" }
}
dotnet tests/NPEduConsole.ClassCreationDesktop/bin/Release/net10.0/NPEduConsole.ClassCreationDesktop.dll --shell-navigation $EvidenceDir
```

联验使用独立源码副本、本机 PostgreSQL 17 和测试用户。将 `$KvPath` 指向已安装依赖的隔离 KV 副本，`$PgBin` 指向 PostgreSQL 的 bin 目录。网站策略用例需要同级的 NPEduTools 源码。

```powershell
foreach ($check in 'website-policy', 'study-editor-receipt', 'device-operation-recovery', 'policy-compatibility', 'grade-teaching-plan') {
    node tests/live-kv.mjs $KvPath $PgBin "--$check"
    if ($LASTEXITCODE) { throw "联验失败 $check" }
}
```

年级方案联验应观察到单班回退，且批量写入次数为零。跨班事务、冲突和重复提交由下一轮配合 KV 迁移单独验证。以上检查不覆盖学校现场网络、实体 U 盘、教室设备部署和安装升级。
