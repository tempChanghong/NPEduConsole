import assert from 'node:assert/strict';
import {randomBytes, randomUUID} from 'node:crypto';
import {createServer, request} from 'node:http';
import {cp, mkdir, mkdtemp, rm, writeFile} from 'node:fs/promises';
import {basename, dirname, join, resolve} from 'node:path';

export async function verifyScreenDuty(options) {
  const evidence = resolve(options.evidence);
  await mkdir(evidence, {recursive: true});
  const stateRoot = await mkdtemp(join(evidence, 'native-state-'));
  try { await verify({...options, evidence, stateRoot}); }
  finally {
    if (dirname(resolve(stateRoot)) === evidence && basename(stateRoot).startsWith('native-state-'))
      await rm(stateRoot, {recursive: true, force: true});
  }
}

async function verify({prisma, origin, fixture, directory, evidence, runDesktop, runNative, stateRoot}) {
  const {school, term, pin, managerId} = fixture;
  const path = '/api/v2/admin/schools/' + school.id;
  const duty = path + '/screen-duty';
  const screenPath = '/api/v2/classroom-screens';
  async function api(url, {token, screenToken, method = 'GET', body, status = 200} = {}) {
    const reply = await fetch(origin + url, {method, headers: {'Content-Type': 'application/json',
      ...(token ? {Authorization: 'Bearer ' + token} : {}), ...(screenToken ? {'X-Classworks-Screen-Token': screenToken} : {})},
      body: body === undefined ? undefined : JSON.stringify(body)});
    const payload = await reply.json().catch(() => null);
    assert.equal(reply.status, status, url + ': ' + (payload?.code ?? reply.status));
    return payload?.data ?? payload;
  }
  const login = async username => (await api('/accounts/local/login', {method: 'POST',
    body: {schoolCode: school.code, username, password: pin}})).access_token;
  async function npep(url, {data, token, screenToken, status = 200, version = '0.1'} = {}) {
    const requestId = randomUUID();
    const reply = await fetch(origin + '/api/v2/npep' + url, {method: data ? 'POST' : 'GET',
      headers: {'Content-Type': 'application/json', 'X-NPEP-Version': version, 'X-Request-Id': requestId,
        ...(token ? {Authorization: 'Bearer ' + token} : {}), ...(screenToken ? {'X-Classworks-Screen-Token': screenToken} : {})},
      body: data ? JSON.stringify({requestId, ...data}) : undefined});
    const payload = await reply.json();
    assert.equal(reply.status, status, url + ': ' + (payload.error?.code ?? reply.status));
    return payload.data ?? payload.error;
  }
  const [admin, legacy] = await Promise.all([login('admin'), login('admin2')]);
  const grade = await prisma.grade.findFirstOrThrow({where: {termId: term.id, code: 'G2'}});
  const [seven, eight, nine] = await Promise.all([7, 8, 9].map(n => prisma.workspace.create({data: {
    termId: term.id, gradeId: grade.id, type: 'ADMIN_CLASS', code: 'DUTY-G2-' + n, name: '高二（' + n + '）班'
  }})));
  const subject = await prisma.subject.create({data: {schoolId: school.id, code: 'DUTY-MATH', name: '数学', category: 'CORE'}});
  await prisma.administrativeClassSubject.createMany({data: [seven.id, eight.id].map(id =>
    ({administrativeClassId: id, subjectId: subject.id, deliveryMode: 'ADMIN_CLASS'}))});
  const frontInit = await api(path + '/classroom-screen-accounts', {method: 'POST', token: admin, status: 201,
    body: {administrativeClassId: seven.id, name: '七班前屏', loginCode: 'duty-front', pin}});
  const makeBinding = (room, name) => prisma.classroomScreenBinding.create({data: {schoolId: school.id, administrativeClassId: room.id,
    name, tokenHash: randomBytes(32).toString('hex'), createdByAccountId: managerId, npepPrepared: true}});
  const [rear, peer] = await Promise.all([makeBinding(seven, '七班后屏'), makeBinding(nine, '机房备用屏')]);
  const archived = await prisma.academicTerm.create({data: {schoolId: school.id, name: '归档同码学期',
    academicYear: term.academicYear - 1, semester: term.semester, status: 'ARCHIVED'}});
  const original = await prisma.workspace.create({data: {termId: archived.id, code: seven.code, name: seven.name, type: 'ADMIN_CLASS'}});
  const history = await prisma.classroomScreenBinding.create({data: {schoolId: school.id, administrativeClassId: original.id,
    name: '归档七班后屏', deviceFingerprint: 'isolated-old-browser', tokenHash: randomBytes(32).toString('hex'), createdByAccountId: managerId}});
  const front = await prisma.classroomScreenBinding.update({where: {id: frontInit.id}, data: {npepPrepared: true}});
  const nativeFixture = join(directory, 'screen-duty-native.json'), nativeState = join(stateRoot, 'devices');
  const setScope = rearClass => writeFile(nativeFixture, JSON.stringify({kind: 'TERM_PREPARATION_DISPOSABLE_DATABASE',
    origin, adminToken: admin, schoolId: school.id, classId: seven.id, classIds: [seven.id, rearClass],
    bindingIds: [front.id, rear.id]}), {mode: 0o600});
  await setScope(seven.id);
  await runNative(['pair', nativeFixture, nativeState]);
  const priorRoot = join(stateRoot, 'rear-original');
  await mkdir(priorRoot);
  await cp(join(nativeState, 'device-2'), join(priorRoot, 'device-2'), {recursive: true});
  const device = async id => prisma.npepDevice.findFirstOrThrow({where: {screenBindingId: id, state: 'ACTIVE'}});
  const frontBefore = await device(front.id);
  const rearBefore = await device(rear.id);
  const desktopApi = id => api(duty + '?bindingId=' + id, {token: admin}).then(data => data.screens[0]);
  const binding = id => prisma.classroomScreenBinding.findUniqueOrThrow({where: {id}});
  const steps = [];
  let rearBanjianToken, frontBanjianToken, changedBanjianToken, allowMove = false, lost = null;
  let receiptReads = 0, movePosts = 0;
  let createRequestId = null, guardCreate = false, createAttempts = 0;
  let dropHistoryMove = false, historyReceipt = null, historyReads = 0, historyPosts = 0;
  let movedBanjianToken, nextBanjianToken, beforeLoginEdit, beforePinReset, pairingTicket, pinResetReportAt;
  const rearCode = 'DUTY-REAR', newCode = 'DUTY-REAR-RENAMED';
  const resetPin = pin === '384167' ? '384168' : '384167';
  const loginBanjian = async (row, code, password) => (await api(screenPath + '/login', {method: 'POST',
    body: {schoolCode: school.code, loginCode: code, pin: password, deviceFingerprint: row.deviceFingerprint}})).token;

  async function check(step) {
    switch (step) {
      case 'configured': {
        const row = await binding(rear.id);
        assert.equal(row.id, rear.id);
        assert.equal(row.administrativeClassId, seven.id);
        assert.equal(row.loginCode, rearCode);
        assert.equal(row.npepBindingRevision, rearBefore.bindingRevision);
        await runNative(['report-second', nativeFixture, nativeState]);
        rearBanjianToken = await loginBanjian({deviceFingerprint: randomUUID()}, rearCode, pin);
        const state = await desktopApi(rear.id);
        assert.equal(state.banjian.state, 'LOGIN_RECORDED');
        assert.ok(state.deviceBound && state.nativeScreenLoginAt);
        assert.equal(state.heartbeatAt, null);
        break;
      }
      case 'legacy-move': {
        await api(path + '/classroom-screens/' + peer.id, {method: 'PATCH', token: legacy, body: {administrativeClassId: eight.id}});
        break;
      }
      case 'stale-no-write': {
        assert.equal((await binding(rear.id)).administrativeClassId, seven.id);
        assert.equal((await binding(front.id)).administrativeClassId, seven.id);
        assert.equal((await binding(peer.id)).administrativeClassId, eight.id);
        allowMove = true;
        break;
      }
      case 'moved': {
        assert.ok(lost && movePosts === 1 && receiptReads === 1);
        assert.equal(lost.bindingId, rear.id);
        assert.equal((await binding(front.id)).administrativeClassId, seven.id);
        assert.equal((await binding(rear.id)).administrativeClassId, eight.id);
        assert.equal((await desktopApi(rear.id)).nativeState, 'REPAIR_REQUIRED');
        await api(screenPath + '/session', {screenToken: rearBanjianToken, status: 401});
        await api(screenPath + '/session', {screenToken: frontBanjianToken});
        await runNative(['invalidated-second', nativeFixture, priorRoot]);
        await runNative(['report-first', nativeFixture, nativeState]);
        const frontAfter = await device(front.id);
        assert.equal(frontAfter.credentialId, frontBefore.credentialId);
        assert.ok(frontAfter.lastReportedAt > frontBefore.lastReportedAt);
        await setScope(eight.id);
        beforeLoginEdit = await binding(rear.id);
        movedBanjianToken = await loginBanjian(beforeLoginEdit, rearCode, pin);
        break;
      }
      case 'unchanged-login': {
        const current = await binding(rear.id);
        assert.equal(current.loginCode, beforeLoginEdit.loginCode);
        assert.equal(current.credentialVersion, beforeLoginEdit.credentialVersion);
        assert.equal(current.npepBindingRevision, beforeLoginEdit.npepBindingRevision);
        await api(screenPath + '/session', {screenToken: movedBanjianToken});
        assert.equal(await prisma.classroomScreenManagementReceipt.count({where: {schoolId: school.id,
          result: {path: ['action'], equals: 'CHANGE_LOGIN'}}}), 0);
        break;
      }
      case 'changed-login': {
        const current = await binding(rear.id);
        assert.equal(current.loginCode, newCode);
        assert.equal(current.credentialVersion, beforeLoginEdit.credentialVersion + 1);
        assert.equal(current.npepBindingRevision, beforeLoginEdit.npepBindingRevision);
        await api(screenPath + '/session', {screenToken: movedBanjianToken, status: 401});
        nextBanjianToken = await loginBanjian(current, newCode, pin);
        const route = '/schools/' + school.id + '/class-management/' + rear.id;
        const scope = await npep(route, {token: admin, version: '0.16'});
        await npep(route, {token: admin, version: '0.16', data: {expectedClassId: scope.classId,
          expectedRevision: scope.revision, expectedBindingRevision: scope.bindingRevision, expectedPairingRevision: scope.pairingRevision,
          requireUnpaired: true, enabled: true, secret: 'isolated-screen-duty-class-management'}});
        pairingTicket = await npep('/screen/pairing', {screenToken: nextBanjianToken, data: {}, status: 201});
        await runNative(['repair-second', nativeFixture, nativeState]);
        await runNative(['report-second', nativeFixture, nativeState]);
        beforePinReset = await device(rear.id);
        break;
      }
      case 'inactive': {
        assert.equal((await binding(rear.id)).isActive, false);
        assert.equal((await binding(front.id)).isActive, true);
        await api(screenPath + '/session', {screenToken: changedBanjianToken, status: 401});
        break;
      }
      case 'restored': {
        const restored = await api(screenPath + '/session', {screenToken: changedBanjianToken});
        assert.equal(restored.binding.id, rear.id);
        await runNative(['repair-second', nativeFixture, nativeState]);
        assert.equal((await desktopApi(rear.id)).nativeState, 'AWAITING_REPORT');
        await runNative(['report-second', nativeFixture, nativeState]);
        break;
      }
      case 'updated-pin': {
        const updated = await binding(rear.id);
        assert.equal(updated.loginCode, newCode);
        assert.equal(updated.name, '八班后屏');
        await api(screenPath + '/session', {screenToken: nextBanjianToken, status: 401});
        changedBanjianToken = await loginBanjian(updated, newCode, resetPin);
        await api(screenPath + '/session', {screenToken: changedBanjianToken});
        const {serverInstanceId, deploymentEpoch} = await npep('/info');
        const stalePairing = await npep('/pairings/claim', {status: 409, data: {serverInstanceId, deploymentEpoch,
          userCode: pairingTicket.userCode, installationId: randomUUID(), deviceName: '隔离验收候选机', appVersion: '1.1.10',
          pairingSecret: randomBytes(32).toString('base64url'), requestedCapabilities: ['device.status']}});
        assert.equal(stalePairing.code, 'PREAUTHORIZATION_CHANGED');
        await runNative(['report-second', nativeFixture, nativeState]);
        const afterPinReset = await device(rear.id);
        assert.equal(afterPinReset.credentialId, beforePinReset.credentialId);
        assert.ok(afterPinReset.lastReportedAt > beforePinReset.lastReportedAt);
        pinResetReportAt = afterPinReset.lastReportedAt;
        break;
      }
      case 'unbound': {
        const updated = await binding(rear.id);
        assert.equal(updated.deviceFingerprint, null);
        assert.equal((await desktopApi(rear.id)).banjian.state, 'CONFIGURED');
        await api(screenPath + '/session', {screenToken: changedBanjianToken, status: 401});
        await runNative(['report-second', nativeFixture, nativeState]);
        await api(screenPath + '/session', {screenToken: frontBanjianToken});
        guardCreate = true;
        break;
      }
      case 'create-unsent': {
        assert.equal(createAttempts, 1);
        assert.equal(receiptReads, 2);
        assert.equal(await prisma.classroomScreenBinding.count({where: {schoolId: school.id, loginCode: 'DUTY-EXTRA'}}), 0);
        break;
      }
      case 'another-created': {
        assert.equal(createAttempts, 2);
        const records = await prisma.classroomScreenBinding.findMany({where: {administrativeClassId: eight.id}});
        assert.deepEqual(records.map(row => row.id).filter(id => [rear.id, peer.id].includes(id)).sort(), [rear.id, peer.id].sort());
        assert.equal(records.length, 3);
        assert.ok(records.some(row => row.name === '八班新增屏' && row.loginCode.toLowerCase() === 'duty-extra' && row.id !== rear.id));
        break;
      }
      case 'rotate-during-handoff': {
        const extra = await prisma.classroomScreenBinding.findFirstOrThrow({where: {schoolId: school.id, loginCode: 'DUTY-EXTRA'}});
        const body = {action: 'RESET_PIN', bindingId: extra.id};
        const preview = await api(duty + '/preview', {token: legacy, method: 'POST', body});
        await api(duty, {token: legacy, method: 'POST', body: {...body, expectedVersion: preview.version,
          requestId: randomUUID(), pin: resetPin}});
        assert.ok((await binding(extra.id)).credentialVersion > extra.credentialVersion);
        break;
      }
      case 'archived-unbind': {
        const current = await binding(history.id);
        assert.equal(current.administrativeClassId, original.id);
        assert.equal(current.deviceFingerprint, null);
        assert.equal(current.credentialVersion, history.credentialVersion + 1);
        assert.equal(current.npepBindingRevision, history.npepBindingRevision);
        await api(screenPath + '/session', {screenToken: frontBanjianToken});
        await runNative(['report-first', nativeFixture, nativeState]);
        break;
      }
      case 'archived-restored': {
        const current = await binding(history.id);
        assert.equal(current.isActive, true);
        assert.equal(current.administrativeClassId, original.id);
        assert.equal((await desktopApi(history.id)).browserState, 'DISABLED');
        dropHistoryMove = true;
        break;
      }
      case 'archived-moved':
        assert.equal(historyPosts, 1);
        assert.equal(historyReads, 1);
        assert.equal((await binding(history.id)).administrativeClassId, eight.id);
        break;
      case 'other-scope-no-receipt':
        assert.equal(historyReads, 1);
        break;
      case 'own-history-receipt':
        assert.equal(historyReads, 2);
        assert.equal(historyPosts, 1);
        assert.equal((await binding(history.id)).administrativeClassId, eight.id);
        break;
      default: throw new Error('Unknown screen-duty fixture checkpoint');
    }
    steps.push(step);
  }

  const target = new URL(origin);
  const relay = createServer(async (req, res) => {
    if (req.method === 'POST' && req.url.startsWith('/__duty/')) {
      try { await check(req.url.slice('/__duty/'.length)); res.writeHead(204).end(); }
      catch (error) { console.error(error); res.writeHead(500).end(); }
      return;
    }
    if (req.method === 'GET' && req.url.startsWith(duty + '/receipts/')) {
      if (req.url.endsWith('/' + historyReceipt?.requestId)) {
        if (++historyReads === 1) { res.writeHead(503, {'Content-Type': 'application/json'}).end('{}'); return; }
      } else receiptReads++;
    }
    let createBody;
    if (guardCreate && req.method === 'POST' && req.url === duty) {
      const chunks = [];
      for await (const chunk of req) chunks.push(chunk);
      createBody = Buffer.concat(chunks);
      const {action, requestId} = JSON.parse(createBody);
      assert.equal(action, 'CREATE');
      if (++createAttempts === 1) { createRequestId = requestId; res.destroy(); return; }
      assert.equal(requestId, createRequestId);
      guardCreate = false;
    }
    const upstream = request(new URL(req.url, target), {method: req.method, headers: {...req.headers, host: target.host}}, reply => {
      if (!(allowMove && !lost || dropHistoryMove) || req.method !== 'POST' || req.url !== duty || reply.statusCode !== 200) {
        res.writeHead(reply.statusCode, reply.headers); reply.pipe(res); return;
      }
      const chunks = [];
      reply.on('data', chunk => chunks.push(chunk));
      reply.on('end', () => {
        const body = Buffer.concat(chunks), result = JSON.parse(body).data;
        if (dropHistoryMove && result?.action === 'MOVE' && result.bindingId === history.id) {
          dropHistoryMove = false; historyReceipt = result; historyPosts++; res.destroy(); return;
        }
        if (result?.action === 'MOVE') { lost = result; movePosts++; res.destroy(); return; }
        res.writeHead(reply.statusCode, reply.headers); res.end(body);
      });
    });
    upstream.on('error', () => res.destroy());
    if (createBody) upstream.end(createBody);
    else req.pipe(upstream);
  });
  await new Promise((ok, fail) => relay.once('error', fail).listen(0, '127.0.0.1', ok));
  try {
    const access = join(directory, 'screen-duty-desktop.json');
    await writeFile(access, JSON.stringify({origin: 'http://127.0.0.1:' + relay.address().port, schoolCode: school.code,
      schoolId: school.id, pin, resetPin, frontId: front.id, rearId: rear.id, sevenId: seven.id, eightId: eight.id,
      archivedId: archived.id, originalClassId: original.id, historicalBindingId: history.id, allowWrites: true}), {mode: 0o600});
    frontBanjianToken = await loginBanjian({deviceFingerprint: randomUUID()}, 'duty-front', pin);
    await runDesktop(['--live-screen-duty', access, evidence]);
    assert.equal(steps.length, 18);
    assert.equal(await prisma.classroomScreenCommand.count({where: {screenBindingId: {in: [front.id, rear.id]}}}), 0);
    assert.equal(steps.at(-1), 'own-history-receipt');
    const replacement = await loginBanjian({deviceFingerprint: randomUUID()}, newCode, resetPin);
    const session = await api(screenPath + '/session', {screenToken: replacement});
    assert.equal(session.binding.id, rear.id);
    await api(screenPath + '/session', {screenToken: changedBanjianToken, status: 401});
    assert.equal((await desktopApi(rear.id)).banjian.state, 'LOGIN_RECORDED');
    const [finalFront, finalRear] = await Promise.all([device(front.id), device(rear.id)]);
    await writeFile(join(evidence, 'screen-duty-cross-end.json'), JSON.stringify({passed: true, steps,
      screens: {
        front: {bindingId: front.id, originalClassId: seven.id, finalClassId: finalFront.administrativeClassId,
          originalReportAt: frontBefore.lastReportedAt, finalReportAt: finalFront.lastReportedAt},
        rear: {bindingId: rear.id, originalClassId: seven.id, finalClassId: finalRear.administrativeClassId,
          originalReportAt: rearBefore.lastReportedAt, finalReportAt: finalRear.lastReportedAt}
      },
      nativeFrontOriginalCredential: true, nativeRearOldCredentialRejected: true, moveWrites: movePosts, receiptReads,
      afterPinReset: {oldPairingCodeRejected: true, originalNativeCredentialReportedAt: pinResetReportAt},
      createAttemptsWithSameId: createAttempts,
      historical: {archiveId: archived.id, originalClassId: original.id, matchedCode: original.code, activeClassId: seven.id,
        bindingId: history.id, destinationClassId: eight.id, requestId: historyReceipt?.requestId, writes: historyPosts, reads: historyReads}}, null, 2));
    console.log('PASS: Windows Console, Banjian login protocol, DPAPI native dual-screen credential checks.');
  } finally {
    relay.closeAllConnections();
    await new Promise(resolve => relay.close(resolve));
  }
}
