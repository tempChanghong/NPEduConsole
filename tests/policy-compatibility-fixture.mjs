import assert from 'node:assert/strict';
import {randomBytes, randomUUID} from 'node:crypto';
import {rm, writeFile} from 'node:fs/promises';
import {createServer, request as forward} from 'node:http';
import {join} from 'node:path';

export async function verifyPolicyCompatibility({prisma, origin, directory, fixture, runSmoke}) {
  const {school, term, classes, pin, identity, managerId, classroomBearer} = fixture;
  const [classId, neighborId] = classes;
  const room = await prisma.workspace.findUniqueOrThrow({where: {id: classId}});
  const front = await prisma.npepDevice.findUniqueOrThrow({where: {id: fixture.devices[0]}});
  const rear = await prisma.classroomScreenBinding.create({data: {
    schoolId: school.id, administrativeClassId: classId, name: '隔离后屏',
    tokenHash: randomBytes(32).toString('hex'), createdByAccountId: managerId,
  }});
  await prisma.npepDevice.create({data: {
    ...identity, id: randomUUID(), installationId: randomUUID(), credentialId: randomUUID(),
    schoolId: school.id, administrativeClassId: classId, screenBindingId: rear.id, bindingRevision: rear.npepBindingRevision,
    deviceName: '隔离后屏一体机', secretHash: randomBytes(32).toString('hex'),
    credentialExpiresAt: new Date(Date.now() + 3600000),
  }});

  const login = await fetch(origin + '/accounts/local/login', {method: 'POST', headers: {'Content-Type': 'application/json'},
    body: JSON.stringify({schoolCode: school.code, username: 'admin', password: pin}), signal: AbortSignal.timeout(10000)});
  assert.equal(login.status, 200);
  const token = (await login.json()).data.access_token;
  const root = '/api/v2/npep';
  const policy = `${root}/schools/${school.id}/classroom-action-policy`;
  async function call(path, {bearer = token, body, version = '0.16', schema = 6} = {}) {
    const requestId = randomUUID();
    const reply = await fetch(origin + path, {method: body ? 'POST' : 'GET', signal: AbortSignal.timeout(10000),
      headers: {Authorization: 'Bearer ' + bearer, 'Content-Type': 'application/json', 'X-NPEP-Version': version, 'X-Request-Id': requestId,
        'X-NPEP-Classroom-Action-Policy': '2', 'X-NPEP-Classroom-Action-Inheritance': '1',
        'X-NPEP-Manual-Study-Policy': '1', 'X-NPEP-Manual-Recording-Policy': '1',
        ...(schema === 6 ? {'X-NPEP-Managed-Uninstall-Policy': '1'} : {})},
      ...(body ? {body: JSON.stringify({requestId, ...body})} : {})});
    const envelope = await reply.json();
    assert.ok(reply.ok && envelope.requestId === requestId, `${path}: ${reply.status} ${envelope.error?.code ?? ''}`);
    return envelope.data;
  }
  const change = (scopeKind, scopeId, details) => ({termId: term.id, scopeKind, scopeId, operation: 'SET_POLICY',
    actions: null, usbKey: null, keyId: null, ...details});
  async function publish(draft) {
    const parsed = await call(policy + '/preview', {body: {change: draft}});
    assert.equal(parsed.canApply, true);
    await call(policy, {body: {change: draft, expectedVersion: parsed.version}});
  }
  const allow = {mode: 'ALLOW', factor: null};
  const deny = {mode: 'DENY', factor: null};
  await publish(change('GRADE', room.gradeId, {actions: {
    stopScheduledMonitoring: allow, exitBackground: deny, switchClassroomMode: null, startManualStudy: null,
    startManualRecording: null, uninstallTools: deny,
  }}));
  await publish(change('GRADE', room.gradeId, {operation: 'REGISTER_USB', usbKey: {
    keyId: randomUUID(), label: '隔离验证盘', mediaHash: randomBytes(32).toString('hex'),
    secretHash: randomBytes(32).toString('hex'),
  }}));
  await publish(change('CLASS', classId, {classActionOverrides: {
    stopScheduledMonitoring: null, exitBackground: null, switchClassroomMode: null, startManualStudy: null,
    startManualRecording: null, uninstallTools: {rule: {mode: 'VERIFY', factor: 'USB'}},
  }}));
  const runId = randomUUID();
  const opened = await call(root + '/device/sessions', {version: '0.1', bearer: classroomBearer,
    body: {...identity, runId, expectedStatusEpoch: 0}});
  const current = await call(root + '/device/school-management', {bearer: classroomBearer, schema: 5});
  const runtime = current.actionPolicy;
  assert.equal(runtime.source, 'GRADE');
  assert.equal(runtime.schemaVersion, 5);
  assert.equal(Object.hasOwn(runtime.actions, 'uninstallTools'), false);
  await call(root + '/device/school-management/receipt', {bearer: classroomBearer, schema: 5,
    body: {context: {identity: current.identity, runId, sessionId: opened.sessionId, statusEpoch: opened.statusEpoch},
      sequence: 1, microphones: [], cameras: [], unlocked: false, appliedRevision: 0, credentialRevision: 0,
      selectedMicrophoneId: null, selectedCameraId: null, error: null,
      actionPolicyReceipt: {schemaVersion: 5, policyId: runtime.policyId, revision: runtime.revision, error: null}}});

  const committedRequestId = randomUUID();
  const missingRequestId = randomUUID();
  const website = `${root}/schools/${school.id}/website-policy`;
  const writes = [], reads = [], accepted = [];
  let missingUnsent = true, unavailableLookup = true;
  const destination = new URL(origin);
  const relay = createServer((req, res) => {
    const writeId = req.method === 'POST' && req.url === website ? req.headers['x-request-id'] : null;
    if (writeId) writes.push(writeId);
    const readId = req.method === 'GET' && req.url.startsWith(website + '/receipts/') ? req.url.split('/').at(-1) : null;
    if (readId) reads.push(readId);
    if (writeId === missingRequestId && missingUnsent) {
      missingUnsent = false;
      req.resume();
      res.writeHead(502).end();
      return;
    }
    if (readId === committedRequestId && unavailableLookup) {
      unavailableLookup = false;
      res.writeHead(503).end();
      return;
    }
    const upstream = forward({hostname: '127.0.0.1', port: destination.port, path: req.url,
      method: req.method, headers: {...req.headers, host: destination.host}}, response => {
      if (writeId && response.statusCode === 200) accepted.push(writeId);
      if (writeId === committedRequestId && response.statusCode === 200) {
        response.once('end', () => res.writeHead(502).end());
        response.resume();
        return;
      }
      res.writeHead(response.statusCode, response.headers);
      response.pipe(res);
    });
    upstream.on('error', () => res.destroy());
    req.pipe(upstream);
  });
  await new Promise((resolve, reject) => relay.once('error', reject).listen(0, '127.0.0.1', resolve));
  const access = join(directory, 'policy-compatibility.json');
  try {
    await writeFile(access, JSON.stringify({origin: `http://127.0.0.1:${relay.address().port}`, schoolId: school.id, schoolCode: school.code,
      pin, termId: term.id, gradeId: room.gradeId, classId, neighborId, frontId: front.screenBindingId, rearId: rear.id,
      committedRequestId, missingRequestId}), {mode: 0o600});
    await runSmoke(access);
    assert.deepEqual(writes, [committedRequestId, missingRequestId, missingRequestId]);
    assert.deepEqual(reads, [committedRequestId, committedRequestId, missingRequestId, missingRequestId]);
    assert.deepEqual(accepted, [committedRequestId, missingRequestId]);
    for (const requestId of accepted) {
      const saved = await prisma.npepManagementRequest.findUniqueOrThrow({where: {schoolId_requestId: {schoolId: school.id, requestId}}});
      assert.equal(saved.data.actorId, managerId);
      assert.equal(saved.data.result.scopeId, classId);
      assert.equal(saved.data.result.requestId, requestId);
    }
    assert.equal(await prisma.npepAudit.count({where: {schoolId: school.id, action: 'WEBSITE_POLICY_UPDATED', objectId: classId}}), 2);
    assert.equal((await prisma.npepWebsitePolicyState.findUniqueOrThrow({where: {schoolId: school.id}})).revision, 2n);
    console.log('PASS C02 PostgreSQL: two unique writes and two audit entries; the committed original was read without resubmission.');
  } finally {
    relay.closeAllConnections();
    await new Promise(resolve => relay.close(resolve));
    await rm(access, {force: true});
  }
}
