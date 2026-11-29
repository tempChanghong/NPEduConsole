import assert from 'node:assert/strict';
import {randomBytes, randomUUID} from 'node:crypto';
import {mkdir, readFile, writeFile} from 'node:fs/promises';
import {join, resolve} from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';

export async function verifyCredentialProgress({prisma, origin, directory, fixture, runNative, runConsole}) {
  const {school, term, managerId, classes} = fixture;
  const {gradeId} = await prisma.workspace.findUniqueOrThrow({where: {id: classes[0]}, select: {gradeId: true}});
  const {id: classId} = await prisma.workspace.create({data: {termId: term.id, gradeId, type: 'ADMIN_CLASS',
    name: '凭据联验班', code: 'CR-PROGRESS'}});
  const root = '/api/v2/npep/schools/' + school.id;
  const policy = root + '/classroom-action-policy';
  const progressPath = root + '/classroom-credential-progress/';
  const evidence = resolve(process.env.NP_CREDENTIAL_PROGRESS_EVIDENCE || '.artifacts/classroom-credential-progress');
  await mkdir(evidence, {recursive: true});
  const login = await fetch(origin + '/accounts/local/login', {method: 'POST', headers: {'Content-Type': 'application/json'},
    body: JSON.stringify({schoolCode: school.code, username: 'admin', password: fixture.pin})});
  assert.equal(login.status, 200);
  const bearer = (await login.json()).data.access_token;
  async function call(path, value, version = '0.16', wanted = 200) {
    const id = value?.requestId ?? randomUUID();
    const response = await fetch(origin + path, {method: value ? 'POST' : 'GET', signal: AbortSignal.timeout(15000),
      headers: {Authorization: 'Bearer ' + bearer, 'Content-Type': 'application/json', 'X-NPEP-Version': version, 'X-Request-Id': id,
        'X-NPEP-Classroom-Action-Policy': '2', 'X-NPEP-Classroom-Action-Inheritance': '1',
        'X-NPEP-Manual-Study-Policy': '1', 'X-NPEP-Manual-Recording-Policy': '1'},
      ...(value ? {body: JSON.stringify({requestId: id, ...value})} : {})});
    const envelope = await response.json();
    assert.equal(response.status, wanted, path + ' ' + JSON.stringify(envelope.error));
    return envelope.data;
  }
  const makeScreen = name => prisma.classroomScreenBinding.create({data: {name, schoolId: school.id, administrativeClassId: classId,
    tokenHash: randomBytes(32).toString('hex'), createdByAccountId: managerId}});
  async function pair(binding, role) {
    const profile = join(directory, 'native-' + role);
    const file = join(directory, role + '-native.json');
    const output = join(directory, role + '-pair.json');
    const native = async (phase, extra = {}) => {
      await writeFile(file, JSON.stringify({kind: 'DEVICE_CONNECTIONS_DISPOSABLE_DATABASE', origin, schoolId: school.id,
        classId, bindingId: binding.id, deviceName: binding.name, classApply: false, output, ...extra}));
      await runNative(['device-connections', phase, file, profile]);
    };
    await native('begin');
    const {pairingId} = JSON.parse(await readFile(output, 'utf8'));
    await call(root + '/pairings/' + pairingId + '/approve', {screenBindingId: binding.id, capabilities: ['device.status']}, '0.1');
    await native('confirm');
    const device = await prisma.npepDevice.findFirstOrThrow({where: {screenBindingId: binding.id, state: 'ACTIVE'}});
    return {binding, device, native};
  }
  const front = await pair(await makeScreen('前屏'), 'front');
  const rear = await pair(await makeScreen('后屏'), 'rear');
  const management = root + '/class-management/' + front.binding.id;
  async function rotate(expectedRevision) {
    const requestId = randomUUID();
    const receipt = await call(management, {requestId, expectedRevision, enabled: false, secret: randomBytes(20).toString('hex')});
    assert.equal(receipt.revision, expectedRevision + 1);
    return {requestId, revision: receipt.revision};
  }
  async function change(operation, extra = {}) {
    const requestId = randomUUID();
    const draft = {termId: term.id, scopeKind: 'CLASS', scopeId: classId,
      operation, actions: null, usbKey: null, keyId: null, ...extra};
    const shown = await call(policy + '/preview', {change: draft});
    assert.ok(shown.canApply);
    return call(policy, {requestId, change: draft, expectedVersion: shown.version});
  }
  async function read(receipt) {
    const result = await call(progressPath + receipt.requestId);
    assert.equal(result.requestId, receipt.requestId);
    return result;
  }
  function states(result) {
    return Object.fromEntries(result.screens.map(row => [row.bindingName, row.status]));
  }
  async function startHost(screen, credential) {
    const scope = await call(policy + '/scope/' + term.id + '/CLASS/' + classId);
    const expectedPolicy = scope.rooms[0].before.policyId;
    const observed = join(directory, randomUUID() + '.observed');
    const job = screen.native('credential-progress', {expectedVersion: credential.revision, policyId: expectedPolicy, observed});
    let failure;
    job.catch(error => { failure = error; });
    for (let retry = 0; retry < 500; retry++) {
      if (failure) throw failure;
      const [row] = await prisma.$queryRaw`SELECT data FROM "NpepEquipmentInventory" WHERE "deviceId"=${screen.device.id}::uuid`;
      if (row?.data.credentialReceipt?.appliedRevision === credential.revision &&
          row.data.credentialReceipt.targetRevision === credential.revision && row.data.credentialReceipt.error === null &&
          row.data.actionPolicyReceipt?.policyId === expectedPolicy && row.data.actionPolicyReceipt.error === null) {
        return async () => {
          await writeFile(observed, 'verified from real PostgreSQL');
          await job;
        };
      }
      await delay(100);
    }
    await job;
    assert.fail('No current Host proof for ' + screen.binding.name);
  }
  const host = async (screen, credential) => (await startHost(screen, credential))();
  const initial = await rotate(0);
  const key = {keyId: randomUUID(), mediaHash: randomBytes(32).toString('hex'), secretHash: randomBytes(32).toString('hex'), label: '受控试验钥匙'};
  await change('REGISTER_USB', {usbKey: key});
  await change('SET_POLICY', {actions: {stopScheduledMonitoring: {mode: 'VERIFY', factor: 'USB'}, exitBackground: {mode: 'ALLOW', factor: null}}});
  await host(front, initial);
  await host(rear, initial);
  const lost = await change('REVOKE_USB', {keyId: key.keyId});
  const rotated = await rotate(initial.revision);
  const consoleArgs = join(directory, 'credential-console.json');
  async function desktop(width, usb, password) {
    await writeFile(consoleArgs, JSON.stringify({origin, schoolId: school.id, schoolCode: school.code, pin: fixture.pin, width,
      usb, password}));
    await runConsole(['--live-classroom-credential-progress', consoleArgs, evidence]);
  }
  const releaseFront = await startHost(front, rotated);
  let offlineUsb, offlinePassword;
  try {
    offlineUsb = await read(lost);
    offlinePassword = await read(rotated);
    assert.deepEqual(states(offlineUsb), {'前屏': 'APPLIED', '后屏': 'WAITING'});
    assert.deepEqual(states(offlinePassword), {'前屏': 'APPLIED', '后屏': 'WAITING'});
    await desktop(840, offlineUsb, offlinePassword);
    console.log('PASS front Host online throughout Windows lookup, offline rear remains waiting for both operations.');
  } finally { await releaseFront(); }
  await host(rear, rotated);
  const bothUsb = await read(lost), bothPassword = await read(rotated);
  assert.deepEqual(states(bothUsb), {'前屏': 'APPLIED', '后屏': 'APPLIED'});
  assert.deepEqual(states(bothPassword), {'前屏': 'APPLIED', '后屏': 'APPLIED'});
  const next = await rotate(rotated.revision);
  const latest = await rotate(next.revision);
  await host(front, latest);
  const superseded = await read(next);
  assert.deepEqual(states(superseded), {'前屏': 'SUPERSEDED', '后屏': 'WAITING'});
  await host(rear, latest);
  // Rebind the original slot in the fixture. Its old, previously positive
  // PostgreSQL observation intentionally remains present after the replacement.
  await prisma.npepDevice.update({where: {id: rear.device.id}, data: {state: 'REVOKED'}});
  await prisma.classroomScreenBinding.update({where: {id: rear.binding.id}, data: {npepBindingRevision: {increment: 1}}});
  const changedUsb = await read(lost), changedPassword = await read(next);
  assert.deepEqual(states(changedUsb), {'前屏': 'APPLIED', '后屏': 'REBOUND'});
  assert.deepEqual(states(changedPassword), {'前屏': 'SUPERSEDED', '后屏': 'REBOUND'});
  assert.equal(changedPassword.screens.find(screen => screen.bindingName === '后屏').observedAt, null);
  const fresh = await pair(await makeScreen('后续新增屏'), 'new');
  await host(fresh, latest);
  assert.deepEqual(states(await read(next)), states(changedPassword));
  const legacyId = randomUUID();
  const [saved] = await prisma.$queryRaw`SELECT data FROM "NpepManagementRequest" WHERE "schoolId"=${school.id} AND "requestId"=${lost.requestId}::uuid`;
  delete saved.data.progress;
  saved.data.result.requestId = legacyId;
  await prisma.$executeRaw`INSERT INTO "NpepManagementRequest" ("schoolId","requestId",data)
    VALUES (${school.id},${legacyId}::uuid,${JSON.stringify(saved.data)}::jsonb)`;
  const legacy = await read({requestId: legacyId});
  assert.equal(legacy.hasSnapshot, false);
  assert.deepEqual(legacy.screens, []);
  await call(progressPath + randomUUID(), undefined, '0.16', 404);
  // A new Windows Console process with no selected screen opens the same IDs.
  await desktop(1140, changedUsb, changedPassword);
  await writeFile(join(evidence, 'result.json'), JSON.stringify({offlineUsb, offlinePassword, bothUsb, bothPassword,
    superseded, changedUsb, changedPassword, legacy}, null, 2));
  console.log('PASS classroom credential progress on native Windows Host, Console and isolated loopback KV/PostgreSQL.');
}
