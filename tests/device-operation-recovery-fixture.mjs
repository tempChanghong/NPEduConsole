import assert from 'node:assert/strict';
import {randomBytes, randomUUID} from 'node:crypto';
import {spawn} from 'node:child_process';
import {createServer, request as upstreamRequest} from 'node:http';
import {writeFile, rm} from 'node:fs/promises';
import {join} from 'node:path';

export async function verifyDeviceOperationRecovery({prisma, origin, directory, fixture, assembly}) {
  const old = await prisma.npepDevice.findUniqueOrThrow({where: {id: fixture.devices[0]}});
  const school = fixture.school;
  const binding = old.screenBindingId;
  const root = '/api/v2/npep';
  const scoped = `${root}/schools/${school.id}`;
  const replacements = `${scoped}/screen-bindings/${binding}/replacements`;
  const softwarePath = `${scoped}/devices/${old.id}/software-update`;
  const token = () => randomBytes(32).toString('base64url');
  const classSecret = token();

  async function login(username) {
    const response = await fetch(origin + '/accounts/local/login', {method: 'POST', headers: {'Content-Type': 'application/json'},
      body: JSON.stringify({schoolCode: school.code, username, password: fixture.pin}), signal: AbortSignal.timeout(10000)});
    assert.equal(response.status, 200);
    return (await response.json()).data.access_token;
  }
  async function call(path, {bearer, version = '0.16', body, status = 200} = {}) {
    const id = randomUUID();
    const response = await fetch(origin + path, {method: body ? 'POST' : 'GET', signal: AbortSignal.timeout(10000),
      headers: {'Content-Type': 'application/json', 'X-NPEP-Version': version, 'X-Request-Id': id,
        ...(bearer ? {Authorization: 'Bearer ' + bearer} : {})},
      ...(body ? {body: JSON.stringify({requestId: id, ...body})} : {})});
    const envelope = await response.json();
    assert.equal(response.status, status, `${path}: ${envelope.error?.code}`);
    return envelope.data;
  }
  const admin = await login('admin');
  const anotherAdmin = await login('admin2');
  const managementPath = `${scoped}/class-management/${binding}`;
  const access = await call(managementPath, {bearer: admin});
  await call(managementPath, {bearer: admin, body: {enabled: true, secret: classSecret, expectedRevision: access.revision,
    expectedClassId: access.classId, expectedBindingRevision: access.bindingRevision, expectedPairingRevision: access.pairingRevision}});
  const pairingSecret = token();
  const pair = await call(root + '/pairings/replacement', {status: 201, body: {...fixture.identity, installationId: randomUUID(),
    deviceName: '隔离换机候选', appVersion: '1.1.15', pairingSecret, requestedCapabilities: ['device.status'], screenBindingId: binding, secret: classSecret}});
  const original = {software: null, replacement: null};
  const posts = [], reads = [];
  let phase = 'prepare';
  const destination = new URL(origin);
  const relay = createServer((req, res) => {
    const path = req.url.split('?')[0];
    const forSoftware = path.startsWith(scoped + '/devices/') && path.includes('/software-update');
    const forReplacement = path.startsWith(replacements + '/');
    const write = req.method === 'POST' && (forSoftware && path.endsWith('/software-update') ? 'software' :
      forReplacement && (path.endsWith('/approve') || path.endsWith('/reject')) ? 'replacement' : null);
    const lookup = req.method === 'GET' && (forSoftware || forReplacement) && path.includes('/receipts/');
    if (lookup) reads.push({phase, id: path.split('/').at(-1)});
    if (lookup && phase === 'prepare') { res.writeHead(503).end(); return; }
    if (write) posts.push({phase, write});
    const outgoing = upstreamRequest({hostname: '127.0.0.1', port: destination.port, method: req.method, path: req.url,
      headers: {...req.headers, host: destination.host}}, upstream => {
      if (write && phase === 'prepare' && upstream.statusCode === 200) {
        original[write] = req.headers['x-request-id'];
        upstream.once('end', () => res.writeHead(503).end());
        upstream.resume();
        return;
      }
      res.writeHead(upstream.statusCode, upstream.headers);
      upstream.pipe(res);
    });
    outgoing.on('error', () => res.destroy());
    req.pipe(outgoing);
  });
  await new Promise((resolve, reject) => relay.once('error', reject).listen(0, '127.0.0.1', resolve));
  const workerInput = join(directory, 'desktop.json');
  const profile = join(directory, 'device-operation-profile');
  const workerOrigin = `http://127.0.0.1:${relay.address().port}`;
  try {
    await runWorker('prepare', 'admin', old.id, true);
    assert.ok(original.software && original.replacement && original.software !== original.replacement);
    phase = 'other';
    await runWorker('other', 'admin2', old.id);
    assert.equal(reads.filter(row => row.phase === 'other').length, 0, 'the other administrator must not load private original IDs');

    // A real second operation and device activation change both current projections before the original actor returns.
    const software = await call(softwarePath, {bearer: anotherAdmin, version: '0.18'});
    await call(softwarePath, {bearer: anotherAdmin, version: '0.18', body: {action: 'WITHDRAW_INVITATION',
      expectedRevision: software.revision, enrollmentId: software.enrollmentId, bindingId: binding, bindingRevision: old.bindingRevision}});
    const claimant = `npepp1.${pair.pairingId}.${pairingSecret}`;
    const pairingPath = `${root}/pairings/${pair.pairingId}`;
    const approval = await call(pairingPath, {bearer: claimant, version: '0.1'});
    const successor = await call(pairingPath + '/confirm', {bearer: claimant, version: '0.1', status: 201,
      body: {...fixture.identity, approvalId: approval.approvalId, credentialId: randomUUID(), deviceSecret: token()}});
    assert.notEqual(successor.deviceId, old.id);
    assert.equal((await prisma.npepDevice.findUniqueOrThrow({where: {id: old.id}})).state, 'REVOKED');

    phase = 'recover';
    await runWorker('recover', 'admin', successor.deviceId);
    assert.deepEqual(posts, [{phase: 'prepare', write: 'software'}, {phase: 'prepare', write: 'replacement'}]);
    assert.deepEqual(new Set(reads.filter(row => row.phase === 'recover').map(row => row.id)),
      new Set([original.software, original.replacement]));
    const logs = await prisma.npepAudit.findMany({where: {schoolId: school.id, actorId: fixture.managerId,
      action: {in: ['SOFTWARE_UPDATE_ENROLL', 'REPLACEMENT_APPROVED']}}, select: {action: true}});
    assert.deepEqual(logs.map(row => row.action).sort(), ['REPLACEMENT_APPROVED', 'SOFTWARE_UPDATE_ENROLL']);
    const review = await prisma.npepPairing.findUniqueOrThrow({where: {id: pair.pairingId}});
    assert.equal(review.approvalRequestId, original.replacement);
    assert.equal(review.state, 'ACTIVATED');
    console.log('PASS C04/C05 real Console processes + KV/PG: killed after two commits, isolated another account, later revision and handover, recovered both exact original receipts by GET only.');
  } finally {
    relay.closeAllConnections();
    await new Promise(resolve => relay.close(resolve));
    await rm(workerInput, {force: true});
  }

  async function runWorker(mode, username, deviceId, interrupt = false) {
    await writeFile(workerInput, JSON.stringify({origin: workerOrigin, schoolId: school.id, schoolCode: school.code,
      password: fixture.pin, username, deviceId, binding, pairingId: pair.pairingId, profile, original}), {mode: 0o600});
    await new Promise((resolve, reject) => {
      const worker = spawn('dotnet', [assembly, '--live-device-operation-worker', workerInput, mode],
        {windowsHide: true, stdio: ['ignore', 'pipe', 'inherit']});
      let interrupted = false, output = '';
      const deadline = setTimeout(() => { worker.kill(); reject(new Error(`Console ${mode} worker timed out.`)); }, 38000);
      worker.stdout.on('data', data => {
        process.stdout.write(data);
        output += data.toString();
        if (interrupt && !interrupted && output.includes('DEVICE_OPERATIONS_READY')) {
          interrupted = true;
          worker.kill();
        }
      });
      worker.once('error', error => { clearTimeout(deadline); reject(error); });
      worker.once('close', code => {
        clearTimeout(deadline);
        if (interrupt ? interrupted : code === 0) resolve();
        else reject(new Error(`Console ${mode} worker exited with ${code}.`));
      });
    });
  }
}
