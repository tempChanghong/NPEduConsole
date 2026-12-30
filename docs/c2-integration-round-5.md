# C² 第五轮 · 班级目录与日常教务

## 行为与边界

- 从全局搜索、设备目录、总览或年级任课表定位班级时，重新校验学校权限、启用学期和登记大屏。班级与大屏绑定核对通过后即可进入，设备数据在后台按每页 100 条补齐。刷新或切校取消旧读取，注销后的响应不能回填。
- 全部页核对通过后才显示可操作设备。任一页失败或游标、设备编号异常时，保留班级与登记大屏，提示失败页，刷新从第一页重读。绑定修订不符的屏显示待核对。明确撤权会清除学校范围。
- 按班分配任课及班主任选班只读取当前学期和班级结构。筛选年级后可用下方向键进入列表，搜索框按 Esc 清除筛选。批量移除草稿后焦点返回“重新核对”。
- 窄窗口的学校和学期入口保留完整提示。常规中文学期名在 720 DIP 宽度按学年和学期分行，超长名称可打开详情查看。

## 目录耗时

对照基线为 65ef66a。Windows Release 下用同一套 Avalonia Headless 窗口与本机 Kestrel 合成数据，每班一屏一设备。设备每页注入 70 毫秒延迟，其余请求各 10 毫秒。每组先预热 1 次，再测 20 次。表中为中位数 / P95，单位为毫秒。P95 取升序第 19 个样本。

| 设备数 | 路径 | 基线 | 第五轮 | 请求次数 |
| --- | --- | ---: | ---: | ---: |
| 101 | 导航至末班可操作 | 216.4 / 236.9 | 48.2 / 56.1 | 5 → 5 |
| 101 | 同次导航全部设备就绪 | 216.5 / 236.9 | 212.0 / 227.2 | 同上 |
| 101 | 任课选班 | 222.5 / 228.2 | 31.3 / 35.8 | 6 → 2 |
| 301 | 导航至末班可操作 | 359.9 / 375.2 | 35.3 / 39.3 | 7 → 7 |
| 301 | 同次导航全部设备就绪 | 359.9 / 375.2 | 353.4 / 366.9 | 同上 |
| 301 | 任课选班 | 376.0 / 382.3 | 31.5 / 32.9 | 8 → 2 |

导航从触发定位开始，到列表可见、启用且选中目标为止。完整目录检查每班设备均已关联。导航请求数含后台分页，表中两行是同一次操作。选班单独统计到列表加载完成。测试不含登录、首次进校、物理屏幕绘制和生产网络，样本间调度波动会影响结果。

## 复测

从 Console 仓库运行以下命令。对照旧版时仅移植基准入口与 ClassroomDirectoryBenchmark.cs，不移植产品代码。

~~~powershell
$project = 'tests/NPEduConsole.ClassCreationDesktop'
dotnet run -c Release --project $project -- --classroom-directory-benchmark
dotnet run -c Release --project $project -- --classroom-directory-loading
dotnet run -c Release --project $project -- --shell-navigation .artifacts/shell-navigation
dotnet run -c Release --project $project -- --device-directory-layout .artifacts/device-layout
dotnet run -c Release --project $project -- --shell-input-recovery
~~~

窗口导航覆盖 720、999、1000、1160 DIP，侧栏输入检查覆盖 125% 和 150% 模拟缩放。跨年级任课另用 tests/live-kv.mjs 的 --grade-teaching-plan 模式和隔离 KV 8500958、PostgreSQL 17、Edge 验证。此机 icacls 异常退出，联测副本用 PowerShell 设置并回读临时目录权限，仅授权当前用户和 SYSTEM。仓库的联测脚本保持原样。
