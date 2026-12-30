import assert from 'node:assert/strict';
import {randomUUID} from 'node:crypto';
import {join} from 'node:path';
import {pathToFileURL} from 'node:url';

// live-kv starts an empty loopback cluster with the previous migration set.
// Keep both service versions connected across the upgrade, without reverting DDL.
export async function verifyTeachingRollout({prisma, fixture, fromKv, previous, upgrade}) {
  const legacy = path => import(pathToFileURL(join(previous, path)).href);
  const {prisma: oldDb} = await legacy('utils/prisma.js');
  try {
    const {getGradeTeachingPlan: oldPlan} = await legacy('services/gradeTeachingPlanReadService.js');
    const {getGradeTeachingPlan: newPlan} = await fromKv('services/gradeTeachingPlanReadService.js');
    const {previewTeachingBatch, commitTeachingBatch, getTeachingBatchReceipt} =
      await fromKv('services/currentTeachingAssignmentsService.js');
    const {school, term, managerId, classes} = fixture;
    const actor = {schoolId: school.id, managerAccountId: managerId};
    const subject = await oldDb.subject.create({data: {schoolId: school.id, code: 'MATH', name: '数学'}});
    const teacher = await oldDb.account.findFirstOrThrow({where: {localUsername: 'viewer'}});
    const rooms = await oldDb.workspace.findMany({where: {id: {in: classes.slice(0, 2)}}});
    assert.equal(rooms.length, 2);
    const query = {...actor, termId: term.id, gradeId: rooms[0].gradeId, subjectId: subject.id};
    await oldDb.administrativeClassSubject.createMany({data: rooms.map(room => ({
      administrativeClassId: room.id, subjectId: subject.id, deliveryMode: 'ADMIN_CLASS',
    }))});
    const before = await oldPlan(query);
    assert.equal(before.supportsTeachingBatches, undefined);
    assert.equal((await newPlan(query)).supportsTeachingBatches, false);
    upgrade();
    assert.deepEqual(await oldPlan(query), before);
    assert.equal((await newPlan(query)).supportsTeachingBatches, true);

    const items = rooms.map(room => ({gradeId: room.gradeId, classId: room.id, subjectId: subject.id,
      action: 'ASSIGN', position: 'PRIMARY', accountId: teacher.id}));
    const {rows} = await previewTeachingBatch({...actor, input: {termId: term.id, items}});
    const requestId = randomUUID();
    const input = {termId: term.id, requestId, items: items.map((item, i) => ({...item, version: rows[i].version}))};
    const applied = await commitTeachingBatch({...actor, input});
    assert.equal(applied.state, 'APPLIED');
    // A rolled-back reader must see the committed business data without knowing the receipt table.
    const legacyView = await oldPlan(query);
    for (const room of rooms) {
      const {assignments} = legacyView.classes.find(row => row.id === room.id);
      assert.deepEqual(assignments.map(row => row.accountId), [teacher.id]);
    }
    upgrade();
    assert.deepEqual(await getTeachingBatchReceipt({...actor, requestId}), applied);
    assert.deepEqual(await commitTeachingBatch({...actor, input}), applied);
    assert.equal(await prisma.teachingBatchReceipt.count(), 1);
    assert.deepEqual(await oldPlan(query), legacyView);
    console.log('PASS: old and new readers across migration, preserved assignments and original batch receipt.');
  } finally {
    await oldDb.$disconnect();
  }
}
