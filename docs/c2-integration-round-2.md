# C² 第二轮 · 跨班任课

管理员从当前学期的年级任课表进入科目编辑，可把不同年级的行政班加入同一份草稿，一次最多 64 项。同一班同一科目只能出现一次。预览列出原安排、新安排和成员权限变化。走班教学班继续使用原有流程。

## 服务端约定

年级方案的 `supportsTeachingBatches` 为真时开放跨班编辑。旧 KV 缺少该字段、回执表尚未迁移或不是当前学期时，保留逐班办理。上线时先迁移 KV，再更新服务，最后更新 Console。回退客户端时保留回执表。

以下路径相对于 `/api/v2/admin/schools/{schoolId}/current-term/teaching-batches`。

| 操作 | 约定 |
| --- | --- |
| POST `/preview` | 按草稿顺序返回每项的版本、冲突和成员权限变化。无需写入 |
| POST 根路径 | 同时提交学期、原顺序的条目、各项版本和一个请求编号。有冲突或版本变化时整批拒绝，重新核对后再确认 |
| GET `/receipts/{requestId}` | 当前学校的原提交管理员可查询。已生效的申请按原编号和原内容重放只返回已存结果。原编号换内容会被拒绝 |

任课、成员权限和回执在同一事务内写入。移除任课保留原教师的成员权限。草稿和客户端待核对编号仅在本次登录中保留，尚未确认时应先查询原回执。只有明确收到 `404 TEACHING_RECEIPT_NOT_FOUND` 才允许按原编号重试。普通 404、断网和超时均保留待核对状态。

## 联验

使用 [第一轮说明](c2-integration-round-1.md) 的隔离环境，在可交互 Windows 桌面上运行。年级方案流程还需同级 NPClassworks 的 Web 测试依赖和 Edge。

```powershell
foreach ($check in 'grade-teaching-plan-db', 'current-teaching', 'grade-teaching-plan') {
    node tests/live-kv.mjs $KvPath $PgBin "--$check"
    if ($LASTEXITCODE) { throw "联验失败 $check" }
}
```

- 数据库用例覆盖全退、同时提交、回执归属、同一班多学科的权限变更和 64 项边界。
- 新版组合覆盖跨年级草稿、保存时服务降级、成员变化、请求未抵达、写入后断线、回执查询暂不可用和最终恢复。核对仅有一份生效回执。
- 旧 KV 使用 `96e5dda` 同文件树，新 Console 应回退至逐班模式且批量写入为零。旧 Console 使用 `14ada07`，配新 KV 复查原年级方案和网页选班流程。
