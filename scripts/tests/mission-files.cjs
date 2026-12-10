'use strict';
// Packer and recorder-installer parity. The fixture is written byte for byte
// and the recorder payload is repository data, so one PBO hash and one member
// list must hold on Windows and on Linux. No Arma install and no network.
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const {main, pack} = require('../mission-files.cjs');
const {openPbo} = require('../../producer/portable/lib/pbo-runtime.cjs');

// Golden values recorded from the first Linux run and re-checked on Windows.
const GOLDEN_SHA256 = '69382a310113d59319682ba96ed840772aa56f690f4ba42b32c4c90dbd60ca5a';
const GOLDEN_MEMBERS = [
    'bellum\\audit-grenades.sqf',
    'bellum\\config.sqf',
    'bellum\\delivery.sqf',
    'bellum\\grenade-catalog.sqf',
    'bellum\\grenades.sqf',
    'bellum\\init.sqf',
    'bellum\\local.sqf',
    'bellum\\native-log.sqf',
    'bellum\\remoteExec.hpp',
    'bellum\\replay-ace.sqf',
    'bellum\\replay-capture.sqf',
    'bellum\\replay-server.sqf',
    'bellum\\scenery.sqf',
    'bellum\\server.sqf',
    'bellum\\state-admission.sqf',
    'bellum\\status.sqf',
    'bellum\\terrain.sqf',
    'bellum\\vehicle-capture.sqf',
    'bellum\\wire.sqf',
    'extra\\deeper\\note.txt',
    'extra\\nested\\values.txt',
    'extra\\notes with space.txt',
    'init.sqf',
    'mission.sqm'
];

function fixture(area) {
    const mission = path.join(area, 'missions', 'Parity.Altis');
    fs.mkdirSync(path.join(mission, 'extra', 'deeper'), {recursive:true});
    fs.mkdirSync(path.join(mission, 'extra', 'nested'), {recursive:true});
    fs.writeFileSync(path.join(mission, 'mission.sqm'), 'version=12;\nclass Mission {};\n');
    fs.writeFileSync(path.join(mission, 'init.sqf'), 'if (!isServer) exitWith {};\n');
    fs.writeFileSync(path.join(mission, 'extra', 'deeper', 'note.txt'), 'nested member\n');
    fs.writeFileSync(path.join(mission, 'extra', 'nested', 'values.txt'), 'second nested member\n');
    fs.writeFileSync(path.join(mission, 'extra', 'notes with space.txt'), 'member name with a space\n');
    return mission;
}
function pboIn(directory) {
    const files = fs.readdirSync(directory).filter(name=>name.endsWith('.pbo'));
    assert.equal(files.length, 1, 'expected one PBO in '+directory);
    return path.join(directory, files[0]);
}
function sha256(file) {
    return crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
}

async function run() {
    const area = fs.mkdtempSync(path.join(os.tmpdir(), 'DrewskiPackerTest-'));
    try {
        const mission = fixture(area);
        const first = path.join(area, 'out-one');
        await main(['prepare', mission, first]);
        const pbo = pboIn(first);
        assert.equal(path.basename(pbo), 'Parity.Altis.pbo');
        assert.equal(sha256(pbo), GOLDEN_SHA256, 'PBO hash differs from the recorded cross-host value');
        assert.deepEqual(openPbo(pbo).map(entry=>entry.name), GOLDEN_MEMBERS, 'member order differs');
        console.log('PASS: packer produced the recorded member list and SHA-256.');

        const second = path.join(area, 'out-two');
        await main(['prepare', mission, second]);
        assert.equal(sha256(pboIn(second)), GOLDEN_SHA256, 'packing again changed the PBO');
        console.log('PASS: a second destination gave the same PBO.');

        fs.appendFileSync(path.join(mission, 'extra', 'deeper', 'note.txt'), 'edited\n');
        await assert.rejects(main(['prepare', mission, first]), /A different file already exists\. Choose another destination:/);
        console.log('PASS: a changed mission cannot overwrite a used destination.');

        const oversize = path.join(mission, 'extra', 'huge.bin');
        fs.closeSync(fs.openSync(oversize, 'w'));
        fs.truncateSync(oversize, 0x100000000);
        await assert.rejects(main(['prepare', mission, path.join(area, 'out-huge')]), /File exceeds the PBO member size limit: huge\.bin/);
        fs.rmSync(oversize);
        console.log('PASS: an oversized member is refused before writing.');

        const raced = fixture(path.join(area, 'raced'));
        const staged = path.join(area, 'raced.pbo.tmp');
        try {
            await assert.rejects(
                pack(raced, staged, async ()=>fs.appendFileSync(path.join(raced, 'init.sqf'), '// edited during packing\n')),
                /Mission changed while packing: init\.sqf/);
        } finally {
            fs.rmSync(staged, {force:true});
        }
        console.log('PASS: an edit during packing is reported, not packed.');
        return 0;
    } finally {
        if (path.dirname(area)!==path.resolve(os.tmpdir()) || !/^DrewskiPackerTest-[\w-]+$/.test(path.basename(area))) throw new Error('Unexpected scratch path');
        fs.rmSync(area, {recursive:true, force:true});
    }
}

run().then(code=>{process.exitCode=code;}, error=>{console.error('FAIL: '+error.message);process.exitCode=1;});
