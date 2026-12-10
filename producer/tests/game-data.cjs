'use strict';
// The game data folder is spelled Addons on Windows and addons in the Linux
// server package. The resolver must find either spelling and must still name
// the expected file when neither exists.
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const assert = require('node:assert/strict');
const {addonsDirectory, animationsFile} = require('../bake/lib/game-data.cjs');

const scratch = fs.mkdtempSync(path.join(os.tmpdir(), 'DrewskiGameDataTest-'));
const target = path.join(scratch, 'anims_f_data.pbo');
fs.writeFileSync(target, 'fixture');

function link(file) {
    try { fs.symlinkSync(target, file); }
    catch (error) { if (error.code !== 'EPERM') throw error; fs.copyFileSync(target, file); }
}
function game(name, addons) {
    const root = path.join(scratch, name);
    fs.mkdirSync(path.join(root, addons), {recursive:true});
    link(path.join(root, addons, 'anims_f_data.pbo'));
    return root;
}

try {
    const upper = game('windows-client', 'Addons');
    assert.equal(addonsDirectory(upper), path.join(upper, 'Addons'), 'Addons was not preferred');
    assert.equal(animationsFile(upper), path.join(upper, 'Addons', 'anims_f_data.pbo'));

    const lower = game('linux-server', 'addons');
    assert.equal(addonsDirectory(lower), path.join(lower, 'addons'), 'a lowercase addons folder was not found');
    assert.equal(animationsFile(lower), path.join(lower, 'addons', 'anims_f_data.pbo'));

    const mixed = game('mixed-case', 'AddOns');
    assert.equal(addonsDirectory(mixed), path.join(mixed, 'AddOns'), 'a mixed-case addons folder was not found');
    assert.equal(animationsFile(mixed), path.join(mixed, 'AddOns', 'anims_f_data.pbo'));

    const empty = path.join(scratch, 'no-addons');
    fs.mkdirSync(empty, {recursive:true});
    assert.equal(addonsDirectory(empty), path.join(empty, 'Addons'), 'a missing folder must name the documented path');
    assert.equal(animationsFile(empty), path.join(empty, 'Addons', 'anims_f_data.pbo'));

    const absent = path.join(scratch, 'not-installed');
    assert.equal(animationsFile(absent), path.join(absent, 'Addons', 'anims_f_data.pbo'), 'a missing install must not throw here');

    console.log('PASS: 5 addons folder cases, including the lowercase Linux server package.');
} finally {
    if (path.dirname(scratch) !== path.resolve(os.tmpdir()) || !/^DrewskiGameDataTest-[\w-]+$/.test(path.basename(scratch))) throw new Error('Unexpected scratch path');
    fs.rmSync(scratch, {recursive:true, force:true});
}
